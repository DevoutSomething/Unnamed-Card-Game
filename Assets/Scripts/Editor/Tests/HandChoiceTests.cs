using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Game.Core.Abilities;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Server;
using Game.Core.State;

namespace Game.Core.Tests
{
    /// <summary>
    /// Hand choices (ForceDiscard / ForceTopDeck) and the Trasher's pieces:
    /// trash (hero damage -> put a card back on top), bulk (+X/+X per enemy deck
    /// card, kept in step) and discard (on play -> enemy discards). Uses the
    /// vanilla test decks with abilities placed straight on instances, so no
    /// card assets are needed.
    /// </summary>
    public class HandChoiceTests
    {
        [TearDown]
        public void Reset() => AbilityRuntime.Configure(null);

        private static void ConfigureAbilities()
        {
            var db = new AbilityDatabase();
            db.Register(new AbilityDefinition { AbilityId = "trash_top", Trigger = AbilityTrigger.OnDamageHero,
                Effect = AbilityEffect.ForceTopDeck, Target = AbilityTarget.EnemyPlayer });
            db.Register(new AbilityDefinition { AbilityId = "trash_bottom", Trigger = AbilityTrigger.OnDamageHero,
                Effect = AbilityEffect.ForceBottomDeck, Target = AbilityTarget.EnemyPlayer });
            db.Register(new AbilityDefinition { AbilityId = "bulk", Trigger = AbilityTrigger.Passive,
                Effect = AbilityEffect.StatsPerEnemyDeckCard, Target = AbilityTarget.Self });
            db.Register(new AbilityDefinition { AbilityId = "discard", Trigger = AbilityTrigger.OnPlay,
                Effect = AbilityEffect.ForceDiscard, Target = AbilityTarget.EnemyPlayer });
            db.Register(new AbilityDefinition { AbilityId = "entomb", Trigger = AbilityTrigger.OnPlay,
                Effect = AbilityEffect.ForceBottomDeck, Target = AbilityTarget.BothPlayers });
            AbilityRuntime.Configure(db);
        }

        private static GameState NewGame()
        {
            ConfigureAbilities();
            var state = new GameState(7);
            CommandResolver.Resolve(state, new StartGameCommand(7));
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            return state;
        }

        private static CardInstance Guy(GameState state, int owner, int attack, int health, params (string id, int x)[] abilities)
        {
            var card = new CardInstance
            {
                InstanceId = state.NextCardInstanceId++, DefinitionId = "vanilla_1", OwnerId = owner,
                CurrentAttack = attack, CurrentHealth = health, MaxHealth = health, CurrentCost = 0,
            };
            foreach (var (id, x) in abilities) card.Abilities.Add(new AbilityRef { Id = id, X = x });
            return card;
        }

        private static List<GameEvent> Submit(GameState s, Command c) => CommandResolver.Resolve(s, c);
        private static bool Rejected(List<GameEvent> e) => e.OfType<CommandRejectedEvent>().Any();

        [Test]
        public void Discard_OnPlay_EnemyMustDiscardBeforeActing()
        {
            var state = NewGame();
            var p1 = state.Players[1];
            var discarder = Guy(state, 0, 1, 1, ("discard", 1));
            state.Players[0].cardsInHand.Add(discarder);
            state.Players[0].CurrentEnergy = 9;

            var events = Submit(state, new PlayCardCommand(0, discarder.InstanceId, LaneIndex: 0));
            Assert.AreEqual(1, p1.PendingDiscards);
            Assert.IsTrue(events.OfType<HandChoiceRequiredEvent>().Any(e => e.PlayerId == 1));

            Submit(state, new EndPhaseCommand(0));                       // now P2's turn
            Assert.IsTrue(Rejected(Submit(state, new EndPhaseCommand(1))), "P2 can't act until they discard");

            int hand = p1.cardsInHand.Count;
            var victim = p1.cardsInHand[0];
            var chose = Submit(state, new ChooseHandCardCommand(1, victim.InstanceId));
            Assert.AreEqual(hand - 1, p1.cardsInHand.Count);
            Assert.IsFalse(p1.Deck.Contains(victim), "discarded, not put back");
            Assert.AreEqual(1, chose.OfType<CardDiscardedEvent>().Count());
            Assert.IsFalse(Rejected(Submit(state, new EndPhaseCommand(1))), "free to act again");
        }

        [Test]
        public void Entomb_OnPlay_BothPlayersPutACardOnTheBottom()
        {
            var state = NewGame();
            var p0 = state.Players[0];
            var p1 = state.Players[1];
            var warden = Guy(state, 0, 2, 3, ("entomb", 1));
            p0.cardsInHand.Add(warden);
            p0.CurrentEnergy = 9;

            var events = Submit(state, new PlayCardCommand(0, warden.InstanceId, LaneIndex: 0));
            Assert.AreEqual(1, p0.PendingBottomDecks, "the caster owes one too");
            Assert.AreEqual(1, p1.PendingBottomDecks);
            Assert.AreEqual(0, p0.PendingDiscards + p0.PendingTopDecks + p1.PendingDiscards + p1.PendingTopDecks);
            Assert.AreEqual(2, events.OfType<HandChoiceRequiredEvent>().Count());
            Assert.IsTrue(Rejected(Submit(state, new EndPhaseCommand(0))), "the caster picks before acting");

            foreach (var p in new[] { p0, p1 })
            {
                var chosen = p.cardsInHand[0];
                var chose = Submit(state, new ChooseHandCardCommand(p.Id, chosen.InstanceId));
                Assert.AreEqual(1, chose.OfType<CardPutOnBottomOfDeckEvent>().Count());
                Assert.AreSame(chosen, p.Deck.Last(), "it went to the bottom");
                Assert.IsFalse(p.HasPendingHandChoice);
            }
            Assert.IsFalse(Rejected(Submit(state, new EndPhaseCommand(0))), "free to act again");
        }

        [Test]
        public void Entomb_CasterWithAnEmptyHand_OnlyTheEnemyOwes()
        {
            var state = NewGame();
            var p0 = state.Players[0];
            p0.cardsInHand.Clear();
            var warden = Guy(state, 0, 2, 3, ("entomb", 1));
            p0.cardsInHand.Add(warden);
            p0.CurrentEnergy = 9;

            Submit(state, new PlayCardCommand(0, warden.InstanceId, LaneIndex: 0));
            Assert.AreEqual(0, p0.PendingBottomDecks, "the Warden itself left the hand; nothing to give up");
            Assert.AreEqual(1, state.Players[1].PendingBottomDecks);
            Assert.IsFalse(Rejected(Submit(state, new EndPhaseCommand(0))));
        }

        [Test]
        public void Trash_HeroDamage_PutsTheChosenCardOnTopOfTheirDeck()
        {
            var state = NewGame();
            var p1 = state.Players[1];
            state.Lanes[0].SublaneOf(0).Place(Guy(state, 0, 3, 5, ("trash_top", 1)), 0);   // unblocked lane

            foreach (int p in new[] { 0, 1, 1, 0 }) Submit(state, new EndPhaseCommand(p));   // -> combat
            Assert.AreEqual(1, p1.PendingTopDecks, "hit the hero -> owes a put-back");

            var chosen = p1.cardsInHand.Last();
            var events = Submit(state, new ChooseHandCardCommand(1, chosen.InstanceId));
            Assert.AreEqual(1, events.OfType<CardPutOnTopOfDeckEvent>().Count());
            // P2's turn starts right after the combat — after the choice — so its
            // draw takes it straight back: they lose the fresh card they would have drawn.
            int put = events.FindIndex(e => e is CardPutOnTopOfDeckEvent);
            int drew = events.FindIndex(e => e is CardDrawnEvent d && d.PlayerId == 1);
            Assert.Greater(drew, put, "put back first, then the draw");
            Assert.AreEqual(chosen.InstanceId, ((CardDrawnEvent)events[drew]).CardInstanceId);
            Assert.IsTrue(p1.cardsInHand.Contains(chosen));
        }

        [Test]
        public void Trash_CombatWaitsForTheChoice_ThenTheNextTurnStarts()
        {
            var state = NewGame();
            var p1 = state.Players[1];
            state.Lanes[0].SublaneOf(0).Place(Guy(state, 0, 3, 5, ("trash_top", 1)), 0);
            foreach (int p in new[] { 0, 1, 1, 0 }) Submit(state, new EndPhaseCommand(p));   // -> combat

            Assert.AreEqual(SlotType.Combat, state.CurrentSlotType, "parked on the combat step");
            Assert.IsTrue(state.AwaitingChoicesAfterCombat);
            Assert.IsTrue(p1.HandChoiceDeadlineUtc.HasValue, "the 15 s clock is running");
            Assert.IsTrue(Rejected(Submit(state, new EndPhaseCommand(1))), "nobody's turn until it's made");

            int hand = p1.cardsInHand.Count, deck = p1.Deck.Count, energyCap = p1.EnergyPerTurn;
            var chosen = p1.cardsInHand.First();
            var events = Submit(state, new ChooseHandCardCommand(1, chosen.InstanceId));

            Assert.IsFalse(state.AwaitingChoicesAfterCombat);
            Assert.AreEqual(SlotType.Action, state.CurrentSlotType, "on to the next turn");
            Assert.AreEqual(5, state.SlotIndex);
            Assert.IsNull(p1.HandChoiceDeadlineUtc);
            // The energy block (refill) and P2's turn-start draw waited for the choice.
            Assert.Greater(p1.EnergyPerTurn, energyCap, "energy grew only once the choice was made");
            Assert.AreEqual(1, events.OfType<CardDrawnEvent>().Count(e => e.PlayerId == 1));
            Assert.AreEqual(hand, p1.cardsInHand.Count, "one put back, one drawn");
            Assert.AreEqual(deck, p1.Deck.Count);
        }

        [Test]
        public void TrashBottom_ChoiceComesBeforeTheDraw_SoTheyDrawAFreshCard()
        {
            var state = NewGame();
            var p1 = state.Players[1];
            state.Lanes[0].SublaneOf(0).Place(Guy(state, 0, 3, 5, ("trash_bottom", 1)), 0);
            foreach (int p in new[] { 0, 1, 1, 0 }) Submit(state, new EndPhaseCommand(p));
            Assert.IsTrue(state.AwaitingChoicesAfterCombat);

            var top = p1.Deck[0];
            var chosen = p1.cardsInHand.First();
            Submit(state, new ChooseHandCardCommand(1, chosen.InstanceId));
            Assert.AreSame(chosen, p1.Deck[p1.Deck.Count - 1], "still on the bottom");
            Assert.IsTrue(p1.cardsInHand.Contains(top), "the draw took the old top card");
            Assert.IsFalse(p1.cardsInHand.Contains(chosen));
        }

        [Test]
        public void TimeRunsOut_ARandomCardIsChosen_AndTheGameMovesOn()
        {
            var state = NewGame();
            var p1 = state.Players[1];
            state.Lanes[0].SublaneOf(0).Place(Guy(state, 0, 3, 5, ("trash_top", 1)), 0);
            foreach (int p in new[] { 0, 1, 1, 0 }) Submit(state, new EndPhaseCommand(p));
            int hand = p1.cardsInHand.Count, deck = p1.Deck.Count;

            Submit(state, new ForceEndHandChoicesCommand());
            Assert.IsTrue(state.AwaitingChoicesAfterCombat, "not before the deadline");

            p1.HandChoiceDeadlineUtc = System.DateTime.UtcNow.AddSeconds(-1);
            var events = Submit(state, new ForceEndHandChoicesCommand());
            Assert.AreEqual(1, events.OfType<HandChoiceTimedOutEvent>().Count());
            Assert.AreEqual(1, events.OfType<CardPutOnTopOfDeckEvent>().Count(), "a random card went back");
            Assert.AreEqual(1, events.OfType<CardDrawnEvent>().Count(e => e.PlayerId == 1), "then P2's turn-start draw");
            Assert.AreEqual(hand, p1.cardsInHand.Count);
            Assert.AreEqual(deck, p1.Deck.Count);
            Assert.IsFalse(p1.HasPendingHandChoice);
            Assert.AreEqual(SlotType.Action, state.CurrentSlotType, "and the next turn started");
        }

        [Test]
        public void TrashBottom_HeroDamage_PutsTheChosenCardOnTheBottom()
        {
            var state = NewGame();
            var p1 = state.Players[1];
            state.Lanes[0].SublaneOf(0).Place(Guy(state, 0, 3, 5, ("trash_bottom", 1)), 0);
            foreach (int p in new[] { 0, 1, 1, 0 }) Submit(state, new EndPhaseCommand(p));
            Assert.AreEqual(1, p1.PendingBottomDecks);
            Assert.AreEqual("bottom", p1.NextHandChoice);

            var chosen = p1.cardsInHand.First();
            var events = Submit(state, new ChooseHandCardCommand(1, chosen.InstanceId));
            Assert.AreSame(chosen, p1.Deck[p1.Deck.Count - 1], "on the BOTTOM: drawn last");
            Assert.AreEqual(1, events.OfType<CardPutOnBottomOfDeckEvent>().Count());
            Assert.IsFalse(p1.HasPendingHandChoice);
        }

        [Test]
        public void SeveralKindsOwed_ResolveDiscardThenTopThenBottom()
        {
            var state = NewGame();
            var p1 = state.Players[1];
            p1.PendingDiscards = 1;
            p1.PendingTopDecks = 1;
            p1.PendingBottomDecks = 1;
            var a = p1.cardsInHand[0]; var b = p1.cardsInHand[1]; var c = p1.cardsInHand[2];

            Assert.AreEqual("discard", p1.NextHandChoice);
            Submit(state, new ChooseHandCardCommand(1, a.InstanceId));
            Assert.IsFalse(p1.Deck.Contains(a), "first: discarded");
            Assert.AreEqual("top", p1.NextHandChoice);
            Submit(state, new ChooseHandCardCommand(1, b.InstanceId));
            Assert.AreSame(b, p1.Deck[0], "second: on top");
            Assert.AreEqual("bottom", p1.NextHandChoice);
            Submit(state, new ChooseHandCardCommand(1, c.InstanceId));
            Assert.AreSame(c, p1.Deck[p1.Deck.Count - 1], "third: on the bottom");
            Assert.IsNull(p1.NextHandChoice);
        }

        [Test]
        public void Trash_DoesNothing_WhenBlocked()
        {
            var state = NewGame();
            state.Lanes[0].SublaneOf(0).Place(Guy(state, 0, 1, 5, ("trash_top", 1)), 0);
            state.Lanes[0].SublaneOf(1).Place(Guy(state, 1, 0, 50), 0);              // a wall in the way
            foreach (int p in new[] { 0, 1, 1, 0 }) Submit(state, new EndPhaseCommand(p));
            Assert.IsFalse(state.Players[1].HasPendingHandChoice, "no hero damage, no trash");
        }

        [Test]
        public void Bulk_TracksTheEnemyDeckUpAndDown_AndLosingItNeverKills()
        {
            var state = NewGame();
            var enemyDeck = state.Players[1].Deck;
            var bulky = Guy(state, 0, 1, 1, ("bulk", 1));
            state.Lanes[0].SublaneOf(0).Place(bulky, 0);

            Submit(state, new ChooseHandCardCommand(0, -1));   // any command re-syncs (this one is rejected)
            Assert.AreEqual(1 + enemyDeck.Count, bulky.CurrentAttack);
            Assert.AreEqual(1 + enemyDeck.Count, bulky.MaxHealth);

            bulky.CurrentHealth = 2;                            // badly hurt
            int before = enemyDeck.Count;
            enemyDeck.RemoveRange(0, enemyDeck.Count);          // enemy deck empties
            Submit(state, new ChooseHandCardCommand(0, -1));
            Assert.AreEqual(1, bulky.CurrentAttack, $"bonus of {before} taken back off");
            Assert.Greater(bulky.CurrentHealth, 0, "losing the bonus never kills");
        }

        [Test]
        public void OwedChoices_AreTrimmedToTheHand_SoNobodyGetsStuck()
        {
            var state = NewGame();
            var p1 = state.Players[1];
            p1.PendingDiscards = 3;
            p1.cardsInHand.Clear();
            Submit(state, new ChooseHandCardCommand(1, -1));
            Assert.IsFalse(p1.HasPendingHandChoice, "nothing to discard -> nothing owed");
        }
    }
}
