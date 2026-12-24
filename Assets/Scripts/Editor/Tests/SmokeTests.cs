using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Game.Cards;
using Game.Core.Abilities;
using Game.Core.Augments;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Heroes;
using Game.Core.MatchEvents;
using Game.Core.Packs;
using Game.Core.Server;
using Game.Core.State;
using Game.Net;

namespace Game.Core.Tests
{
    /// <summary>
    /// The smoke tests: "is the game still basically working?", in seconds. One
    /// short test per system, on the real cards, heroes and packs. Run them after
    /// every change (python tools/run_tests.py); everything finer belongs in the
    /// other suites, which run with these on every push.
    ///
    /// To make a test elsewhere part of this set, give it [Category("Smoke")].
    /// </summary>
    [Category("Smoke")]
    public class SmokeTests
    {
        private const string ImportHint = " (if only this fails: run Cards ▸ Pipeline ▸ Import All)";
        private CardDatabase _cards;

        // The same start-up the game does (GameController).
        [SetUp]
        public void LoadTheRealGame()
        {
            AbilityLoader.Bootstrap();
            HeroLoader.Bootstrap();
            AugmentLoader.Bootstrap();
            _cards = new CardDatabase();
            CardCatalogRuntime.Configure(_cards.All);
        }

        [TearDown]
        public void Reset()
        {
            MatchEventCatalog.Configure(null);
            CardCatalogRuntime.Configure(null);
            AugmentCatalogRuntime.Configure(null);
            HeroRuntime.Configure(null);
            AbilityRuntime.Configure(null);
        }

        // ---------- helpers ----------

        private static string[] HeroIds => HeroRuntime.Database.All.Select(h => h.HeroId).ToArray();

        private static GameState NewMatch(string hero0 = null, string hero1 = null, int seed = 42)
        {
            var state = new GameState(seed);
            CommandResolver.Resolve(state, new StartGameCommand(seed, new[] { hero0 ?? HeroIds[0], hero1 ?? HeroIds[1] }));
            return state;
        }

        /// Sends a command that must be accepted.
        private static List<GameEvent> Do(GameState state, Command cmd)
        {
            var events = CommandResolver.Resolve(state, cmd);
            var no = events.OfType<CommandRejectedEvent>().FirstOrDefault();
            Assert.IsNull(no, $"{cmd} was refused: {no?.Reason}");
            return events;
        }

        /// Puts a real card in a player's hand, with the energy to play it.
        private CardInstance Give(GameState state, int playerId, string cardId)
        {
            Assert.IsTrue(CardFactory.TryCreate(state, _cards.Get(cardId), playerId, out var card, out string error), error);
            state.Players[playerId].cardsInHand.Add(card);
            state.Players[playerId].CurrentEnergy = 10;
            return card;
        }

        /// Moves on, making the simplest choice, until the match stops on this slot.
        private static void WalkTo(GameState state, SlotType slot)
        {
            for (int i = 0; i < 200 && state.CurrentSlotType != slot; i++) Step(state, playCards: false);
            Assert.AreEqual(slot, state.CurrentSlotType);
        }

        /// One move of a very simple player, whatever the match is waiting for.
        private static void Step(GameState state, bool playCards)
        {
            foreach (var p in state.Players)
            {
                if (!p.HasPendingChoice) continue;
                if (p.HasPendingHandChoice) Do(state, new ChooseHandCardCommand(p.Id, p.cardsInHand[0].InstanceId));
                else if (p.PendingTutors > 0) Do(state, new ChooseTutorCardCommand(p.Id, p.Deck[0].InstanceId));
                else
                {
                    var lane = state.Lanes.First(l => l.SublaneOf(1 - p.Id).HasEmptySlot);
                    Do(state, new ChooseEnemySlotCommand(p.Id, lane.Position, lane.SublaneOf(1 - p.Id).FirstEmptySlot));
                }
                return;
            }

            switch (state.CurrentSlotType)
            {
                case SlotType.Action:
                    int who = state.ActivePlayerId;
                    if (playCards && TryPlaySomething(state, state.Players[who])) return;
                    Do(state, new EndPhaseCommand(who));
                    break;
                case SlotType.Augment:
                    var picker = state.Players.First(p => !p.AugmentPicked);
                    Do(state, new SelectAugmentCommand(picker.Id, picker.AugmentOffers[0]));
                    break;
                case SlotType.Shop:
                    var shopper = state.Players.First(p => !p.ShopReady);
                    var free = shopper.PackStock.Find(s => s.Free && s.CanBuy);
                    if (free != null)
                    {
                        Do(state, new BuyPackCommand(shopper.Id, free.PackId, free.SlotIndex));
                        KeepWholePack(state, shopper);
                    }
                    Do(state, new EndShopCommand(shopper.Id));
                    break;
                case SlotType.Event:
                    KeepWholePack(state, state.Players.First(p => p.OpenPack.Count > 0));
                    break;
                default:
                    Assert.Fail($"the match is stuck on {state.CurrentSlotType}");
                    break;
            }
        }

        private static void KeepWholePack(GameState state, Player player) =>
            Do(state, new ResolvePackCommand(player.Id, player.OpenPack.Select(c => c.InstanceId).ToArray()));

        /// Tries each card on each lane and target; refusals are fine, that is the
        /// referee's job. True if one was played.
        private static bool TryPlaySomething(GameState state, Player player)
        {
            var guys = state.Lanes.SelectMany(l => l.P1.Slots.Concat(l.P2.Slots)).Where(c => c != null).ToList();
            foreach (var card in player.cardsInHand.Where(c => c.CurrentCost <= player.CurrentEnergy).ToList())
            {
                var tries = new List<PlayCardCommand>();
                for (int lane = 0; lane < state.Lanes.Length; lane++)
                    tries.Add(new PlayCardCommand(player.Id, card.InstanceId, lane));
                tries.Add(new PlayCardCommand(player.Id, card.InstanceId, 0, TargetPlayerId: 1 - player.Id));
                foreach (var guy in guys)
                    tries.Add(new PlayCardCommand(player.Id, card.InstanceId, 0, TargetCardInstanceId: guy.InstanceId));

                foreach (var attempt in tries)
                    if (!CommandResolver.Resolve(state, attempt).OfType<CommandRejectedEvent>().Any())
                        return true;
            }
            return false;
        }

        /// What must be true of any match, at any moment.
        private static void AssertSane(GameState state, string when)
        {
            foreach (var p in state.Players)
            {
                Assert.LessOrEqual(p.cardsInHand.Count, CommandResolver.MaxHandSize, $"hand size, {when}");
                Assert.GreaterOrEqual(p.CurrentEnergy, 0, $"energy, {when}");
                Assert.GreaterOrEqual(p.Gold, 0, $"gold, {when}");
            }
            var everyCard = state.Players.SelectMany(p => p.Deck.Concat(p.cardsInHand))
                .Concat(state.Lanes.SelectMany(l => l.P1.Slots.Concat(l.P2.Slots)).Where(c => c != null))
                .Select(c => c.InstanceId).ToList();
            CollectionAssert.AllItemsAreUnique(everyCard, $"a card is in two places, {when}");
        }

        // ---------- content ----------

        [Test]
        public void Content_LoadsAndFitsTogether()
        {
            Assert.IsNotEmpty(_cards.All, "no cards" + ImportHint);
            Assert.GreaterOrEqual(HeroIds.Length, 2, "no heroes" + ImportHint);
            Assert.IsTrue(AugmentCatalogRuntime.IsConfigured, "no augments" + ImportHint);

            foreach (var hero in HeroRuntime.Database.All)
                foreach (var (cardId, _) in hero.BaseDeck)
                    Assert.IsNotNull(_cards.Get(cardId), $"{hero.HeroId}'s deck wants '{cardId}'" + ImportHint);
            foreach (var card in _cards.All.OfType<GuyCardDefinition>())
                foreach (var ability in card.Abilities)
                    Assert.IsTrue(AbilityRuntime.Database.TryGet(ability.Id, out _),
                        $"{card.CardId} has unknown ability '{ability.Id}'" + ImportHint);
            foreach (var augment in AugmentCatalogRuntime.Pool)
                foreach (var ability in augment.Abilities)
                    Assert.IsTrue(AbilityRuntime.Database.TryGet(ability.Id, out _),
                        $"augment {augment.AugmentId} has unknown ability '{ability.Id}'" + ImportHint);
        }

        // ---------- a turn ----------

        [Test]
        public void Match_Starts()
        {
            var state = NewMatch();

            Assert.AreEqual(GameState.DefaultLaneCount, state.Lanes.Length);
            Assert.AreEqual((SlotType.Action, 0), (state.CurrentSlotType, state.ActivePlayerId));
            foreach (var p in state.Players)
            {
                Assert.AreEqual(4, p.cardsInHand.Count, "opening hand");
                Assert.IsNotEmpty(p.Deck);
                Assert.Greater(p.Health, 0);
            }
        }

        [Test]
        public void Draft_LeadsIntoTheMatch()
        {
            var state = new GameState(42);
            Do(state, new StartGameCommand(42, new[] { HeroIds[0], HeroIds[1] }, Draft: true));
            Assert.AreEqual(SlotType.Draft, state.CurrentSlotType);

            for (int i = 0; i < 50 && state.InDraft; i++)
            {
                var p = state.Players[state.DraftingPlayerId];
                int offer = p.DraftOffers[p.DraftIndex].InstanceId;
                if (p.DraftKeepsRemaining > 0) Do(state, new KeepDraftCardCommand(p.Id, offer));
                else Do(state, new CutDraftCardCommand(p.Id, offer));
            }

            Assert.AreEqual(SlotType.Action, state.CurrentSlotType);
        }

        [Test]
        public void Guy_IsPlayedIntoALane_AndPaidFor()
        {
            var state = NewMatch();
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            var guy = Give(state, 0, "bandit_01");

            Do(state, new PlayCardCommand(0, guy.InstanceId, 3));

            Assert.AreEqual(guy.InstanceId, state.Lanes[3].SublaneOf(0).Slots[0]?.InstanceId, "in the last lane");
            Assert.AreEqual(10 - guy.CurrentCost, state.Players[0].CurrentEnergy);
        }

        [Test]
        public void Spell_HitsTheEnemyHero()
        {
            var state = NewMatch();
            foreach (int p in new[] { 0, 1, 1 }) Do(state, new EndPhaseCommand(p));   // P0's spell slot
            var zap = Give(state, 0, "zap_01");
            int before = state.Players[1].Health;

            Do(state, new PlayCardCommand(0, zap.InstanceId, 0, TargetPlayerId: 1));

            Assert.Less(state.Players[1].Health, before);
        }

        [Test]
        public void Combat_AnUnblockedGuyHitsTheHero_AndTheBlockRefills()
        {
            var state = NewMatch();
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            Do(state, new PlayCardCommand(0, Give(state, 0, "bandit_01").InstanceId, 0));
            int health = state.Players[1].Health, gold = state.Players[1].Gold, energy = state.Players[1].EnergyPerTurn;

            foreach (int p in new[] { 0, 1, 1, 0 }) Do(state, new EndPhaseCommand(p));

            Assert.Less(state.Players[1].Health, health);
            Assert.Greater(state.Players[1].Gold, gold, "income");
            Assert.AreEqual(energy + 1, state.Players[1].EnergyPerTurn);
        }

        // ---------- between rotations ----------

        [Test]
        public void Augment_CanBePicked()
        {
            var state = NewMatch();
            WalkTo(state, SlotType.Augment);

            foreach (var p in state.Players) Do(state, new SelectAugmentCommand(p.Id, p.AugmentOffers[0]));

            foreach (var p in state.Players) Assert.AreEqual(1, p.Augments.Count);
            Assert.AreEqual(SlotType.Action, state.CurrentSlotType);
        }

        [Test]
        public void Shop_TheFreePackOpens_AndItsCardsJoinTheDeck()
        {
            var state = NewMatch();
            WalkTo(state, SlotType.Shop);
            var p0 = state.Players[0];
            int deck = p0.Deck.Count, gold = p0.Gold;

            var free = p0.PackStock.Find(s => s.Free);
            Do(state, new BuyPackCommand(0, free.PackId, free.SlotIndex));
            int cards = p0.OpenPack.Count;
            KeepWholePack(state, p0);

            Assert.Greater(cards, 0);
            Assert.AreEqual((deck + cards, gold), (p0.Deck.Count, p0.Gold));
        }

        [Test]
        public void EveryPack_OpensForEveryHero()
        {
            foreach (string hero in HeroIds)
            {
                var state = NewMatch(hero, hero);
                foreach (var pack in PackCatalog.All.Where(p => PackRoller.CanOpen(p, new PackContext(state, state.Players[0]))))
                    Assert.IsNotEmpty(PackRoller.Roll(state, state.Players[0], pack).AllCards(), $"{pack.Id} for {hero}");
            }
        }

        [Test]
        public void EveryEvent_Resolves_AndTheMatchMovesOn()
        {
            foreach (var matchEvent in MatchEventCatalog.All.ToList())
            {
                MatchEventCatalog.Configure(new[] { matchEvent });
                var state = NewMatch();
                state.RotationIndex = Array.IndexOf(Rotation.InterludeCycle, SlotType.Event);
                int rotation = state.RotationIndex;
                for (int i = 0; i < 50 && state.RotationIndex == rotation; i++) Step(state, playCards: false);
                Assert.AreEqual(rotation + 1, state.RotationIndex, matchEvent.Id);
            }
        }

        // ---------- whole matches ----------

        [Test]
        public void EveryHero_PlaysAWholeMatch()
        {
            var heroes = HeroIds;
            for (int h = 0; h < heroes.Length; h++)
            {
                string who = $"{heroes[h]} v {heroes[(h + 1) % heroes.Length]}";
                var state = NewMatch(heroes[h], heroes[(h + 1) % heroes.Length], seed: 100 + h);
                int step = 0;
                // Eight rotations go round every kind of interlude twice.
                for (; step < 3000 && !state.IsGameOver && state.RotationIndex < 8; step++)
                {
                    Step(state, playCards: true);
                    AssertSane(state, $"{who}, step {step}, rotation {state.RotationIndex}");
                }
                Assert.Less(step, 3000, $"{who} never finished: stuck on {state.CurrentSlotType}");
            }
        }

        [Test]
        public void State_SurvivesTheTripToTheOtherPlayer()
        {
            var state = NewMatch();
            for (int i = 0; i < 40; i++) Step(state, playCards: true);

            string sent = NetJson.Serialize(state);

            Assert.AreEqual(sent, NetJson.Serialize(NetJson.Deserialize<GameState>(sent)));
        }
    }
}
