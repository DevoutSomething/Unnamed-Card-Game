using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Game.Cards;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Heroes;
using Game.Core.Server;
using Game.Core.State;
using UnityEngine;

namespace Game.Core.Tests
{
    /// <summary>
    /// The keep-4-cut-4 opening ceremony: a one-time, sequential (P0 then P1) draft
    /// that runs before the first turn. Cards are offered one at a time; keeps go
    /// into the deck (before it's dealt), cuts are discarded; a timer auto-keeps the
    /// rest. Draft only runs when StartGameCommand.Draft is set, so the default
    /// direct-resolver path (every other test) is untouched.
    /// </summary>
    public class DraftTests
    {
        [TearDown]
        public void Reset()
        {
            CardCatalogRuntime.Configure(null);
            HeroRuntime.Configure(new HeroDatabase());
        }

        // ---------- setup ----------

        private const string Hero = "drafthero";

        private static HeroDatabase HeroDb(string heroId, params Archetype[] archetypes)
        {
            var db = new HeroDatabase();
            db.Register(new HeroDefinition
            {
                HeroId = heroId,
                DisplayName = heroId,
                Archetypes = new List<Archetype>(archetypes),
            });
            return db;
        }

        /// <summary>A catalog of n distinct guys all signed to <see cref="Hero"/>, so
        /// every one is offerable to a Hero player (CardPoolRoller's Character pool).
        /// Rare, since the draft never offers a Common — a Common catalog would
        /// only ever exercise the safety-net fallback.</summary>
        private static void ConfigureHeroCatalog(int n, int commons = 0)
        {
            HeroRuntime.Configure(HeroDb(Hero));
            var cards = new List<CardDefinition>();
            for (int i = 0; i < n + commons; i++)
            {
                var guy = ScriptableObject.CreateInstance<GuyCardDefinition>();
                guy.CardId = $"draftguy_{i}";
                guy.DisplayName = $"draftguy_{i}";
                guy.EnergyCost = 0;
                guy.BaseAttack = 2;
                guy.BaseHealth = 2;
                guy.Rarity = i < n ? Rarity.Rare : Rarity.Common;
                guy.Heroes = new List<string> { Hero };
                cards.Add(guy);
            }
            CardCatalogRuntime.Configure(cards);
        }

        [Test]
        public void DraftOffers_AreNeverCommon()
        {
            ConfigureHeroCatalog(10, commons: 30);   // Commons outnumber Rares 3 to 1
            var state = new GameState(42);
            CommandResolver.Resolve(state, new StartGameCommand(0, new[] { Hero, Hero }, Draft: true));

            foreach (var p in state.Players)
            {
                Assert.AreEqual(8, p.DraftOffers.Count);
                foreach (var offer in p.DraftOffers)
                    Assert.AreEqual(Rarity.Rare,
                        CardCatalogRuntime.Pool.First(d => d.CardId == offer.DefinitionId).Rarity,
                        "the draft's floor is Rare: a Common is never offered");
            }
        }

        /// <summary>A plain 2/2 guy; signed to <paramref name="heroId"/> when given.</summary>
        private static GuyCardDefinition Guy(string id, string heroId = null)
        {
            var guy = ScriptableObject.CreateInstance<GuyCardDefinition>();
            guy.CardId = id;
            guy.DisplayName = id;
            guy.EnergyCost = 0;
            guy.BaseAttack = 2;
            guy.BaseHealth = 2;
            if (heroId != null) guy.Heroes = new List<string> { heroId };
            return guy;
        }

        private static GameState NewDraftGame(int seed = 42, int catalog = 16)
        {
            ConfigureHeroCatalog(catalog);
            var state = new GameState(seed);
            CommandResolver.Resolve(state, new StartGameCommand(0, new[] { Hero, Hero }, Draft: true));
            return state;
        }

        private static List<GameEvent> Submit(GameState state, Command cmd)
            => CommandResolver.Resolve(state, cmd);

        private static int CurrentOfferId(GameState state)
        {
            var p = state.Players[state.DraftingPlayerId];
            return p.DraftOffers[p.DraftIndex].InstanceId;
        }

        private static List<GameEvent> Keep(GameState s)
            => Submit(s, new KeepDraftCardCommand(s.DraftingPlayerId, CurrentOfferId(s)));

        private static List<GameEvent> Cut(GameState s)
            => Submit(s, new CutDraftCardCommand(s.DraftingPlayerId, CurrentOfferId(s)));

        /// <summary>Walk the current drafter through all their offers (keep while the
        /// budget lasts, then cut), stopping when the turn passes on or the draft ends.</summary>
        private static void DraftCurrentPlayerFully(GameState s)
        {
            int drafter = s.DraftingPlayerId;
            int guard = 100;
            while (s.InDraft && s.DraftingPlayerId == drafter && guard-- > 0)
            {
                var p = s.Players[drafter];
                if (p.DraftKeepsRemaining > 0) Keep(s);
                else Cut(s);
            }
        }

        private static bool Rejected(List<GameEvent> events)
            => events.OfType<CommandRejectedEvent>().Any();

        // ---------- entering the draft ----------

        [Test]
        public void DraftEnabled_ParksInDraftBeforeTurnOne()
        {
            var state = NewDraftGame();

            Assert.IsTrue(state.InDraft, "match should park in the draft");
            Assert.AreEqual(SlotType.Draft, state.CurrentSlotType);
            Assert.AreEqual(0, state.DraftingPlayerId, "player 0 drafts first");
            Assert.IsTrue(state.DraftDeadlineUtc.HasValue, "a per-player timer is running");
        }

        [Test]
        public void DraftEnabled_OpeningHandsNotDealtYet()
        {
            var state = NewDraftGame();

            Assert.IsEmpty(state.Players[0].cardsInHand, "hands are dealt after the draft, not before");
            Assert.IsEmpty(state.Players[1].cardsInHand);
        }

        [Test]
        public void DraftStart_OffersEightCardsWithFullBudget()
        {
            var state = NewDraftGame();
            var p0 = state.Players[0];

            Assert.AreEqual(8, p0.DraftOffers.Count, "eight cards on offer");
            Assert.AreEqual(4, p0.DraftKeepsRemaining);
            Assert.AreEqual(4, p0.DraftCutsRemaining);
            Assert.AreEqual(0, p0.DraftIndex);
        }

        [Test]
        public void DraftOffers_AreDistinctCards()
        {
            var state = NewDraftGame(catalog: 16);
            var ids = state.Players[0].DraftOffers.Select(c => c.DefinitionId).ToList();

            Assert.AreEqual(ids.Count, ids.Distinct().Count(),
                "a healthy pool should offer distinct cards, not duplicates");
        }

        // ---------- keep / cut ----------

        [Test]
        public void Keep_AddsToDeckAndAdvances()
        {
            var state = NewDraftGame();
            var p0 = state.Players[0];
            int deckBefore = p0.Deck.Count;
            int keptId = CurrentOfferId(state);

            Keep(state);

            Assert.AreEqual(deckBefore + 1, p0.Deck.Count, "kept card joins the deck");
            Assert.IsTrue(p0.Deck.Any(c => c.InstanceId == keptId), "the exact kept card is in the deck");
            Assert.AreEqual(3, p0.DraftKeepsRemaining);
            Assert.AreEqual(4, p0.DraftCutsRemaining, "cutting budget untouched");
            Assert.AreEqual(1, p0.DraftIndex, "moved to the next card");
        }

        [Test]
        public void Cut_DiscardsAndAdvances()
        {
            var state = NewDraftGame();
            var p0 = state.Players[0];
            int deckBefore = p0.Deck.Count;
            int cutId = CurrentOfferId(state);

            Cut(state);

            Assert.AreEqual(deckBefore, p0.Deck.Count, "a cut never enters the deck");
            Assert.IsTrue(p0.DraftCut.Any(c => c.InstanceId == cutId), "the cut card shows in the cut list");
            Assert.AreEqual(4, p0.DraftKeepsRemaining, "keeping budget untouched");
            Assert.AreEqual(3, p0.DraftCutsRemaining);
            Assert.AreEqual(1, p0.DraftIndex);
        }

        [Test]
        public void Keep_RejectedOnceKeepBudgetSpent()
        {
            var state = NewDraftGame();
            var p0 = state.Players[0];
            for (int i = 0; i < 4; i++) Keep(state);   // spend all four keeps

            Assert.AreEqual(0, p0.DraftKeepsRemaining);
            int deckBefore = p0.Deck.Count;

            var events = Keep(state);   // a fifth keep is illegal

            Assert.IsTrue(Rejected(events), "keeping with no keeps left is rejected");
            Assert.AreEqual(deckBefore, p0.Deck.Count, "and changes nothing");
            Assert.AreEqual(4, p0.DraftIndex, "the card is still the one on offer");
        }

        [Test]
        public void Cut_RejectedOnceCutBudgetSpent()
        {
            var state = NewDraftGame();
            for (int i = 0; i < 4; i++) Cut(state);   // spend all four cuts

            var events = Cut(state);   // a fifth cut is illegal

            Assert.IsTrue(Rejected(events), "cutting with no cuts left is rejected");
            Assert.AreEqual(0, state.Players[0].DraftCutsRemaining);
        }

        [Test]
        public void Keep_RejectedFromTheWrongPlayer()
        {
            var state = NewDraftGame();   // player 0 is drafting

            var events = Submit(state, new KeepDraftCardCommand(1, CurrentOfferId(state)));

            Assert.IsTrue(Rejected(events), "player 1 can't act during player 0's draft turn");
        }

        [Test]
        public void Keep_RejectedForAStaleCardReference()
        {
            var state = NewDraftGame();

            var events = Submit(state, new KeepDraftCardCommand(0, 999999));

            Assert.IsTrue(Rejected(events), "a keep must name the card actually on offer");
        }

        // ---------- sequencing: P0 then P1, then the match ----------

        [Test]
        public void FinishingPlayerZero_HandsTheDraftToPlayerOne()
        {
            var state = NewDraftGame();

            DraftCurrentPlayerFully(state);

            Assert.IsTrue(state.InDraft, "still drafting — player 1 hasn't gone yet");
            Assert.AreEqual(1, state.DraftingPlayerId, "the draft passes to player 1");
            Assert.IsTrue(state.Players[0].DraftReady);
        }

        [Test]
        public void BothPlayersDone_StartsTheMatch()
        {
            var state = NewDraftGame();

            DraftCurrentPlayerFully(state);   // player 0
            DraftCurrentPlayerFully(state);   // player 1

            Assert.IsFalse(state.InDraft, "the ceremony is over");
            Assert.AreEqual(SlotType.Action, state.CurrentSlotType, "turn 1 has begun");
            Assert.AreEqual(0, state.ActivePlayerId, "on player 0's opening action");
            Assert.AreEqual(4, state.Players[0].cardsInHand.Count, "opening hand dealt");
            Assert.AreEqual(4, state.Players[1].cardsInHand.Count);
        }

        [Test]
        public void KeptCards_EndUpInTheDeckOrHand_CutsDoNot()
        {
            var state = NewDraftGame();

            // Base deck is DeckSize (10); a full run keeps exactly 4 and cuts 4, so
            // every player ends with 14 cards across deck+hand and no more.
            DraftCurrentPlayerFully(state);
            DraftCurrentPlayerFully(state);

            foreach (var p in state.Players)
                Assert.AreEqual(14, p.Deck.Count + p.cardsInHand.Count,
                    "10 base + 4 kept; the 4 cuts were discarded");
        }

        // ---------- timer ----------

        [Test]
        public void Timeout_AutoKeepsTheNextCardsAndMovesOn()
        {
            var state = NewDraftGame();
            Keep(state);   // one deliberate keep (3 keeps left), 7 cards remain

            // Force the current drafter's window closed.
            state.DraftDeadlineUtc = System.DateTime.UtcNow.AddSeconds(-1);
            Submit(state, new ForceEndDraftCommand());

            var p0 = state.Players[0];
            Assert.AreEqual(0, p0.DraftKeepsRemaining, "the remaining keeps were auto-spent");
            Assert.AreEqual(14, p0.Deck.Count, "10 base + 4 kept total (1 manual + 3 auto)");
            Assert.AreEqual(1, state.DraftingPlayerId, "and the draft moved on to player 1");
        }

        [Test]
        public void ForceEndDraft_IsANoOpBeforeTheDeadline()
        {
            var state = NewDraftGame();
            int indexBefore = state.Players[0].DraftIndex;

            Submit(state, new ForceEndDraftCommand());   // deadline is ~60s out

            Assert.AreEqual(0, state.DraftingPlayerId, "still player 0's turn");
            Assert.AreEqual(indexBefore, state.Players[0].DraftIndex, "nothing auto-resolved");
        }

        // ---------- simultaneous (online) ----------

        private static GameState NewSimultaneousDraftGame(int seed = 42, int catalog = 16)
        {
            ConfigureHeroCatalog(catalog);
            var state = new GameState(seed);
            CommandResolver.Resolve(state, new StartGameCommand(0, new[] { Hero, Hero }, Draft: true,
                                                                SimultaneousDraft: true));
            return state;
        }

        private static List<GameEvent> Decide(GameState s, int playerId)
        {
            var p = s.Players[playerId];
            int id = p.DraftOffers[p.DraftIndex].InstanceId;
            return p.DraftKeepsRemaining > 0
                ? Submit(s, new KeepDraftCardCommand(playerId, id))
                : Submit(s, new CutDraftCardCommand(playerId, id));
        }

        [Test]
        public void Simultaneous_BothPlayersCanPickAtOnce()
        {
            var state = NewSimultaneousDraftGame();

            Assert.IsFalse(Rejected(Decide(state, 1)), "player 1 needn't wait for player 0");
            Assert.IsFalse(Rejected(Decide(state, 0)));
            Assert.IsFalse(Rejected(Decide(state, 1)));
            Assert.AreEqual(1, state.Players[0].DraftIndex);
            Assert.AreEqual(2, state.Players[1].DraftIndex);
        }

        [Test]
        public void Simultaneous_MatchStartsOnlyWhenBothAreDone()
        {
            var state = NewSimultaneousDraftGame();
            var deadline = state.DraftDeadlineUtc;

            for (int i = 0; i < 8; i++) Decide(state, 1);
            Assert.IsTrue(state.Players[1].DraftReady);
            Assert.IsTrue(state.InDraft, "player 0 is still picking");
            Assert.AreEqual(deadline, state.DraftDeadlineUtc, "the shared timer doesn't restart");
            int lastOffer = state.Players[1].DraftOffers[7].InstanceId;
            Assert.IsTrue(Rejected(Submit(state, new KeepDraftCardCommand(1, lastOffer))),
                "a finished player has nothing left to decide");

            for (int i = 0; i < 8; i++) Decide(state, 0);
            Assert.IsFalse(state.InDraft, "both done: the match begins");
            Assert.AreEqual(14, state.Players[0].Deck.Count + state.Players[0].cardsInHand.Count);
            Assert.AreEqual(14, state.Players[1].Deck.Count + state.Players[1].cardsInHand.Count);
        }

        [Test]
        public void Simultaneous_TimeoutFinishesEveryoneStillPicking()
        {
            var state = NewSimultaneousDraftGame();
            Decide(state, 0);
            Decide(state, 1);

            state.DraftDeadlineUtc = System.DateTime.UtcNow.AddSeconds(-1);
            Submit(state, new ForceEndDraftCommand());

            Assert.IsFalse(state.InDraft, "one shared timer: both auto-finished, the match begins");
        }

        // ---------- backward compatibility / degenerate pools ----------

        [Test]
        public void DraftDisabled_StartsStraightIntoTurnOne()
        {
            ConfigureHeroCatalog(16);
            var state = new GameState(42);

            CommandResolver.Resolve(state, new StartGameCommand(0));   // Draft defaults false

            Assert.IsFalse(state.InDraft);
            Assert.AreEqual(SlotType.Action, state.CurrentSlotType);
            Assert.AreEqual(4, state.Players[0].cardsInHand.Count, "dealt immediately, no ceremony");
        }

        [Test]
        public void DraftEnabledButNothingToOffer_StillStartsTheMatch()
        {
            CardCatalogRuntime.Configure(null);   // empty pool -> no offers for anyone
            var state = new GameState(42);

            CommandResolver.Resolve(state, new StartGameCommand(0, null, Draft: true));

            Assert.IsFalse(state.InDraft, "an empty ceremony can't strand the match");
            Assert.AreEqual(SlotType.Action, state.CurrentSlotType);
            Assert.AreEqual(4, state.Players[0].cardsInHand.Count);
        }

        [Test]
        public void DraftWithoutHeroPicks_StillOffersEightCards()
        {
            // The lobby bug: "Local Match" without ever opening Select Hero sent no
            // heroes, so no card counted as offerable and the ceremony silently
            // skipped. A draft with no hero picks must still run for real.
            var cards = new List<CardDefinition>();
            for (int i = 0; i < 16; i++) cards.Add(Guy($"free_{i}"));
            CardCatalogRuntime.Configure(cards);
            var state = new GameState(42);

            CommandResolver.Resolve(state, new StartGameCommand(0, null, Draft: true));

            Assert.IsTrue(state.InDraft, "the ceremony runs");
            foreach (var p in state.Players)
            {
                Assert.AreEqual(8, p.DraftOffers.Count, $"P{p.Id} gets a full set of offers");
                Assert.AreEqual(8, p.DraftOffers.Select(c => c.DefinitionId).Distinct().Count(),
                    "distinct cards when the pool allows");
            }
        }

        [Test]
        public void FallbackOffers_NeverLeakAnotherHerosSignedCards()
        {
            var cards = new List<CardDefinition>();
            for (int i = 0; i < 4; i++) cards.Add(Guy($"free_{i}"));
            for (int i = 0; i < 12; i++) cards.Add(Guy($"signed_{i}", heroId: "someone_else"));
            CardCatalogRuntime.Configure(cards);
            var state = new GameState(42);

            CommandResolver.Resolve(state, new StartGameCommand(0, null, Draft: true));

            foreach (var p in state.Players)
            {
                Assert.AreEqual(8, p.DraftOffers.Count, "a thin pool repeats to fill the keep/cut budget");
                foreach (var offer in p.DraftOffers)
                    StringAssert.StartsWith("free_", offer.DefinitionId,
                        "a card signed to another hero stays exclusive to that hero");
            }
        }
    }
}
