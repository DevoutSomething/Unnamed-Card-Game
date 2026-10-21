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
    /// Bloodlust (OnAttack BuffAttack Self: +X attack per swing that dealt
    /// damage, Bloodthirsty Blade) and shared draw (OnPlay DrawCard BothPlayers:
    /// both players draw X, Storyteller). Plain CardInstances + hand-registered
    /// abilities, so no card assets are needed.
    /// </summary>
    public class BloodlustAndSharedDrawTests
    {
        [TearDown]
        public void Reset() => AbilityRuntime.Configure(null);

        private static void ConfigureAbilities()
        {
            var db = new AbilityDatabase();
            db.Register(new AbilityDefinition { AbilityId = "bloodlust", Trigger = AbilityTrigger.OnAttack,
                Effect = AbilityEffect.BuffAttack, Target = AbilityTarget.Self });
            db.Register(new AbilityDefinition { AbilityId = "shareddraw", Trigger = AbilityTrigger.OnPlay,
                Effect = AbilityEffect.DrawCard, Target = AbilityTarget.BothPlayers });
            db.Register(new AbilityDefinition { AbilityId = "doubletap", Trigger = AbilityTrigger.Passive,
                Effect = AbilityEffect.ExtraAttack, Target = AbilityTarget.Self });
            db.Register(new AbilityDefinition { AbilityId = "pierce", Trigger = AbilityTrigger.OnAttack,
                Effect = AbilityEffect.HitAllInLane, Target = AbilityTarget.EnemiesInLane });
            db.Register(new AbilityDefinition { AbilityId = "defend", Trigger = AbilityTrigger.OnDamaged,
                Effect = AbilityEffect.ReduceDamage, Target = AbilityTarget.Self });
            AbilityRuntime.Configure(db);
        }

        private static GameState NewState()
        {
            ConfigureAbilities();
            var state = new GameState(7);
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            return state;
        }

        private static CardInstance Make(GameState state, int owner, int attack, int health,
                                         params (string id, int x)[] abilities)
        {
            var card = new CardInstance
            {
                InstanceId = state.NextCardInstanceId++, DefinitionId = "vanilla_1", OwnerId = owner,
                CurrentAttack = attack, CurrentHealth = health, MaxHealth = health, CurrentCost = 0,
            };
            foreach (var (id, x) in abilities) card.Abilities.Add(new AbilityRef { Id = id, X = x });
            return card;
        }

        private static CardInstance Place(GameState state, int owner, int slot, int attack, int health,
                                          params (string id, int x)[] abilities)
        {
            var card = Make(state, owner, attack, health, abilities);
            state.Lanes[0].SublaneOf(owner).Place(card, slot);
            return card;
        }

        private static List<GameEvent> Fight(GameState state)
        {
            var events = new List<GameEvent>();
            CombatResolver.Resolve(state, events);
            return events;
        }

        [Test]
        public void Bloodlust_HittingAGuy_GainsAttackAfterTheFight([Values(0, 1)] int seat)
        {
            var state = NewState();
            var blade = Place(state, seat, 0, 2, 2, ("bloodlust", 1));
            var wall = Place(state, 1 - seat, 0, 0, 10);

            Fight(state);

            Assert.AreEqual(8, wall.CurrentHealth, "the hit itself used the old attack");
            Assert.AreEqual(3, blade.CurrentAttack);
            Assert.AreEqual(2, blade.CurrentHealth, "attack only");
        }

        [Test]
        public void Bloodlust_HittingTheHero_Counts()
        {
            var state = NewState();
            var blade = Place(state, 0, 0, 2, 2, ("bloodlust", 1));
            int before = state.Players[1].Health;

            Fight(state);

            Assert.AreEqual(before - 2, state.Players[1].Health);
            Assert.AreEqual(3, blade.CurrentAttack);
        }

        [Test]
        public void Bloodlust_GrowsAcrossCombats()
        {
            var state = NewState();
            var blade = Place(state, 0, 0, 2, 2, ("bloodlust", 1));
            int before = state.Players[1].Health;

            Fight(state);
            Fight(state);

            Assert.AreEqual(before - 2 - 3, state.Players[1].Health, "the second fight swings at 3");
            Assert.AreEqual(4, blade.CurrentAttack);
        }

        [Test]
        public void Bloodlust_ASwingArmourFullyAbsorbs_DoesNotCount()
        {
            var state = NewState();
            var blade = Place(state, 0, 0, 2, 2, ("bloodlust", 1));
            Place(state, 1, 0, 0, 10, ("defend", 5));

            Fight(state);

            Assert.AreEqual(2, blade.CurrentAttack);
        }

        [Test]
        public void Bloodlust_DyingInTheTrade_IsNotBuffed()
        {
            var state = NewState();
            var blade = Place(state, 0, 0, 2, 2, ("bloodlust", 1));
            Place(state, 1, 0, 5, 5);

            var events = Fight(state);

            Assert.IsFalse(events.OfType<CardBuffedEvent>().Any(e => e.CardInstanceId == blade.InstanceId),
                           "no buff onto a corpse");
        }

        [Test]
        public void Bloodlust_IsOncePerSwing_EvenWhenAPierceHitsSeveral()
        {
            var state = NewState();
            var blade = Place(state, 0, 0, 2, 2, ("bloodlust", 1), ("pierce", 1));
            Place(state, 1, 0, 0, 10);
            Place(state, 1, 1, 0, 10);

            Fight(state);

            Assert.AreEqual(3, blade.CurrentAttack);
        }

        [Test]
        public void Bloodlust_DoubleTap_GrowsBetweenRounds()
        {
            var state = NewState();
            var blade = Place(state, 0, 0, 2, 2, ("bloodlust", 1), ("doubletap", 1));
            var wall = Place(state, 1, 0, 0, 20);

            Fight(state);

            Assert.AreEqual(20 - 2 - 3, wall.CurrentHealth, "round 1 swings with round 0's gain");
            Assert.AreEqual(4, blade.CurrentAttack);
        }

        [Test]
        public void SharedDraw_OnPlay_BothPlayersDrawX()
        {
            ConfigureAbilities();
            var state = new GameState(7);
            CommandResolver.Resolve(state, new StartGameCommand(7));
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            var p0 = state.Players[0];
            var p1 = state.Players[1];
            var teller = Make(state, 0, 3, 3, ("shareddraw", 2));
            p0.cardsInHand.Add(teller);
            p0.CurrentEnergy = 9;
            int hand0 = p0.cardsInHand.Count, hand1 = p1.cardsInHand.Count;
            int deck0 = p0.Deck.Count, deck1 = p1.Deck.Count;

            var events = CommandResolver.Resolve(state, new PlayCardCommand(0, teller.InstanceId, LaneIndex: 0));

            Assert.IsFalse(events.OfType<CommandRejectedEvent>().Any());
            Assert.AreEqual(hand0 - 1 + 2, p0.cardsInHand.Count, "the Storyteller left, two came in");
            Assert.AreEqual(hand1 + 2, p1.cardsInHand.Count);
            Assert.AreEqual(deck0 - 2, p0.Deck.Count);
            Assert.AreEqual(deck1 - 2, p1.Deck.Count);
            var draws = events.OfType<CardDrawnEvent>().ToList();
            Assert.AreEqual(new[] { 0, 0, 1, 1 }, draws.Select(d => d.PlayerId).ToArray(), "the player first, then the enemy");
        }
    }
}
