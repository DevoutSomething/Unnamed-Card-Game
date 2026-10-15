using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Game.Core.Abilities;
using Game.Core.Events;
using Game.Core.Server;
using Game.Core.State;

namespace Game.Core.Tests
{
    /// <summary>
    /// Combat is simultaneous for the whole lane: no seat or row ever hits first,
    /// and nobody is removed until every swing in the lane has landed. Each scenario is
    /// also run with the seats swapped — the outcome must mirror exactly.
    /// Plain CardInstances + hand-registered abilities, so no card assets needed.
    /// </summary>
    public class CombatSimultaneityTests
    {
        [TearDown]
        public void Reset() => AbilityRuntime.Configure(null);

        private static void ConfigureAbilities()
        {
            var db = new AbilityDatabase();
            db.Register(new AbilityDefinition { AbilityId = "doubletap", Trigger = AbilityTrigger.Passive,
                Effect = AbilityEffect.ExtraAttack, Target = AbilityTarget.Self });
            db.Register(new AbilityDefinition { AbilityId = "thorns", Trigger = AbilityTrigger.OnDamaged,
                Effect = AbilityEffect.DealDamage, Target = AbilityTarget.Attacker });
            AbilityRuntime.Configure(db);
        }

        private static GameState NewState()
        {
            ConfigureAbilities();
            var state = new GameState(7);
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            return state;
        }

        private static CardInstance Place(GameState state, int owner, int slot, int attack, int health,
                                          params (string id, int x)[] abilities)
        {
            var card = new CardInstance
            {
                InstanceId = state.NextCardInstanceId++, DefinitionId = "vanilla_1", OwnerId = owner,
                CurrentAttack = attack, CurrentHealth = health, MaxHealth = health,
            };
            foreach (var (id, x) in abilities) card.Abilities.Add(new AbilityRef { Id = id, X = x });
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
        public void WholeLane_EverySwingLandsBeforeAnyoneDies([Values(0, 1)] int seat)
        {
            var state = NewState();
            int other = 1 - seat;
            var myFront = Place(state, seat, 0, 1, 1);      // dies to their front...
            var myBack = Place(state, seat, 1, 4, 10);      // ...but my back still swings
            var theirFront = Place(state, other, 0, 3, 3);
            var theirBack = Place(state, other, 1, 2, 10);  // their back swings too

            var events = Fight(state);

            var swings = events.OfType<CardAttackedEvent>().ToList();
            Assert.AreEqual(4, swings.Count, "all four guys swing");
            Assert.IsTrue(swings.All(s => s.Wave == 0), "one round, all together");
            Assert.Greater(events.FindIndex(e => e is CardDiedEvent), events.FindLastIndex(e => e is CardAttackedEvent),
                           "nobody is removed until every swing has landed");
            Assert.AreEqual(0, myFront.CurrentHealth, "3 + 2 from both of theirs");
            Assert.AreEqual(0, theirFront.CurrentHealth, "1 + 4 from both of mine — my dying front still counted");
            Assert.AreEqual(10, myBack.CurrentHealth, "backs aim at the front-most guy, not each other");
            Assert.AreEqual(10, theirBack.CurrentHealth);
        }

        [Test]
        public void BackGuy_HitsTheFrontItSawAtTheStart_EvenIfThatFrontIsDying([Values(0, 1)] int seat)
        {
            var state = NewState();
            int other = 1 - seat;
            Place(state, seat, 0, 5, 10);                   // kills their front...
            Place(state, seat, 1, 3, 10);                   // ...and the back's swing goes into it too
            Place(state, other, 0, 0, 2);
            var theirBack = Place(state, other, 1, 0, 10);

            Fight(state);

            Assert.IsNull(state.Lanes[0].SublaneOf(other).Slots[0], "their front died");
            Assert.AreEqual(10, theirBack.CurrentHealth, "everyone picked targets before anything died");
        }

        [Test]
        public void ExtraSwings_GoInRounds_SoADoubleTapperGetsNoFreeHit([Values(0, 1)] int seat)
        {
            var state = NewState();
            int other = 1 - seat;
            Place(state, seat, 0, 2, 2, ("doubletap", 1));
            Place(state, other, 0, 2, 2);               // trades with it in round 1
            var wall = Place(state, other, 1, 0, 10);   // the double tapper's 2nd swing would land here

            Fight(state);

            Assert.AreEqual(10, wall.CurrentHealth,
                "both fronts die in round 1, so there's no round 2 — the old order let one seat finish first");
        }

        [Test]
        public void Thorns_TheVictimStillHitsBackAtItsOwnTarget([Values(0, 1)] int seat)
        {
            var state = NewState();
            int other = 1 - seat;
            Place(state, seat, 0, 3, 3);                       // dies to thorns on its own swing...
            var behind = Place(state, seat, 1, 0, 10);         // ...and must NOT soak the counterswing
            Place(state, other, 0, 3, 5, ("thorns", 3));

            Fight(state);

            Assert.AreEqual(10, behind.CurrentHealth,
                "the counterswing was aimed at the front guy before anything landed");
        }

        [Test]
        public void Trade_SwingsShareAWave_AndComeBeforeTheirDeaths()
        {
            var state = NewState();
            Place(state, 0, 0, 3, 3);
            Place(state, 1, 0, 3, 3);

            var events = Fight(state);

            var swings = events.OfType<CardAttackedEvent>().ToList();
            Assert.AreEqual(2, swings.Count);
            Assert.IsTrue(swings.All(s => s.Wave == 0 && s.LaneIndex == 0), "one volley");
            Assert.Greater(events.FindIndex(e => e is CardDiedEvent),
                           events.FindLastIndex(e => e is CardAttackedEvent));
            Assert.AreEqual(2, events.OfType<CardDiedEvent>().Count(), "a clean trade");
        }
    }
}
