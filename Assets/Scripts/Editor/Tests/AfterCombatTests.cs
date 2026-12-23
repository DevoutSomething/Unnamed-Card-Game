using System.Linq;
using NUnit.Framework;
using Game.Core.Augments;
using Game.Core.Abilities;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Lanes;
using Game.Core.Server;
using Game.Core.State;

namespace Game.Core.Tests
{
    /// <summary>
    /// "After each combat" means exactly that: once per combat, for BOTH players at
    /// the same moment, before anyone's next turn. Every AfterCombat effect in the
    /// game is counted here, so one that forgets the rule shows up.
    /// </summary>
    public class AfterCombatTests
    {
        [TearDown]
        public void Reset()
        {
            AbilityRuntime.Configure(null);
            AugmentCatalogRuntime.Configure(null);
        }

        private static void Configure(AbilityTrigger trigger, AbilityEffect effect, AbilityTarget target)
        {
            var db = new AbilityDatabase();
            db.Register(new AbilityDefinition
            {
                AbilityId = "tested", Trigger = trigger, Effect = effect, Target = target,
            });
            AbilityRuntime.Configure(db);
        }

        private static void Configure(AbilityEffect effect, AbilityTarget target) =>
            Configure(AbilityTrigger.AfterCombat, effect, target);

        /// <summary>A harmless 0-attack guy carrying the ability under test (X = 0
        /// carries it switched off).</summary>
        private static CardInstance Place(GameState state, int owner, int lane, int x = 1)
        {
            var card = new CardInstance
            {
                InstanceId = state.NextCardInstanceId++, DefinitionId = "tested_guy", OwnerId = owner,
                CurrentAttack = 0, CurrentHealth = 10, MaxHealth = 50,
            };
            card.Abilities.Add(new AbilityRef { Id = "tested", X = x });
            state.Lanes[lane].SublaneOf(owner).Place(card, 0);
            return card;
        }

        /// <summary>A match parked on the last slot before the first combat.</summary>
        private static GameState BeforeFirstCombat()
        {
            var state = new GameState(42);
            CommandResolver.Resolve(state, new StartGameCommand(0));
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            foreach (int id in new[] { 0, 1, 1 })
                CommandResolver.Resolve(state, new EndPhaseCommand(id));
            return state;
        }

        /// <summary>Everything an AfterCombat effect can move on its owner.</summary>
        private static (int health, int gold, int hand, int attack, int guy) Snapshot(
            GameState state, int player, CardInstance guy)
        {
            var p = state.Players[player];
            return (p.Health, p.Gold, p.cardsInHand.Count, guy.CurrentAttack, guy.CurrentHealth);
        }

        /// <summary>One combat with the ability at X, stopped on the turn after it.</summary>
        private static GameState FightOnce(int seat, int x, out CardInstance guy)
        {
            var state = BeforeFirstCombat();
            foreach (var p in state.Players) p.Health = 20;
            guy = Place(state, seat, 0, x);
            CommandResolver.Resolve(state, new EndPhaseCommand(0));
            return state;
        }

        [Test, Sequential]
        public void FiresAfterTheCombat_AndNotInAnyPhase(
            [Values(AbilityEffect.BuffStats,          // growth
                    AbilityEffect.Heal,               // regen
                    AbilityEffect.Heal,               // heroregen
                    AbilityEffect.GainGold,           // goldgen
                    AbilityEffect.StealGold,          // goldsteal
                    AbilityEffect.LoseHealth,         // bleed
                    AbilityEffect.DrawCardPayLife)]   // darkpact
            AbilityEffect effect,
            [Values(AbilityTarget.Self, AbilityTarget.Self, AbilityTarget.Owner, AbilityTarget.Owner,
                    AbilityTarget.Owner, AbilityTarget.Owner, AbilityTarget.Owner)]
            AbilityTarget target)
        {
            Configure(effect, target);
            for (int seat = 0; seat < 2; seat++)
            {
                // The income and the draw step happen either way, so what differs
                // from the same combat with X = 0 is the effect itself.
                var without = Snapshot(FightOnce(seat, 0, out var idle), seat, idle);
                var state = FightOnce(seat, 1, out var guy);
                var after = Snapshot(state, seat, guy);
                Assert.AreNotEqual(without, after, $"seat {seat}: it fired");

                foreach (int id in new[] { 1, 0, 0 })   // on to P0's guys, P0's spells, P1's spells
                {
                    CommandResolver.Resolve(state, new EndPhaseCommand(id));
                    Assert.AreEqual(SlotType.Action, state.CurrentSlotType);
                    Assert.AreEqual(after, Snapshot(state, seat, guy), $"slot {state.SlotIndex} is not a combat");
                }
            }
        }

        [Test]
        public void BothPlayersFire_BeforeTheNextTurnOrInterlude()
        {
            Configure(AbilityEffect.LoseHealth, AbilityTarget.Owner);
            // One augment to offer: with none, the interlude is skipped and the
            // next turn starts at once.
            var augments = new AugmentDatabase();
            augments.Register(new AugmentDefinition { AugmentId = "any" });
            AugmentCatalogRuntime.Configure(augments);
            var state = BeforeFirstCombat();
            Place(state, 0, 0);
            Place(state, 1, 1);
            int[] start = state.Players.Select(p => p.Health).ToArray();

            CommandResolver.Resolve(state, new EndPhaseCommand(0));   // the first combat
            foreach (var p in state.Players)
                Assert.AreEqual(start[p.Id] - 1, p.Health, $"P{p.Id} after one combat");

            foreach (int id in new[] { 1, 0, 0, 1 })   // a full stretch, then the second combat
                CommandResolver.Resolve(state, new EndPhaseCommand(id));

            Assert.AreEqual(SlotType.Augment, state.CurrentSlotType, "parked on the interlude");
            foreach (var p in state.Players)
                Assert.AreEqual(start[p.Id] - 2, p.Health, $"P{p.Id} after two: it doesn't wait for the next turn");
        }

        [Test]
        public void LethalForBothPlayers_IsADraw()
        {
            Configure(AbilityEffect.LoseHealth, AbilityTarget.Owner);
            var state = BeforeFirstCombat();
            foreach (var p in state.Players)
            {
                p.Health = 1;
                Place(state, p.Id, p.Id);
            }

            var events = CommandResolver.Resolve(state, new EndPhaseCommand(0));

            Assert.IsTrue(state.IsGameOver);
            Assert.AreEqual(-1, events.OfType<GameEndedEvent>().Single().WinnerId);
        }

        [Test]
        public void AGuyTheVentKills_StillPaysForTheCombatItSurvived()
        {
            Configure(AbilityEffect.GainGold, AbilityTarget.Owner);
            var state = BeforeFirstCombat();
            var vent = LaneCatalog.Get("volcanic");
            state.Lanes[0].LaneTypeId = vent.Id;
            var guy = Place(state, 0, 0);
            guy.CurrentHealth = vent.DamageAllOnEnergyReset;
            int gold = state.Players[0].Gold;

            CommandResolver.Resolve(state, new EndPhaseCommand(0));

            Assert.IsNull(state.FindCardInLanes(guy.InstanceId));
            Assert.AreEqual(gold + CommandResolver.RoundIncomeFor(0) + 1, state.Players[0].Gold);
        }

        [Test]
        public void TheVentsDamage_IsReducedByArmour()
        {
            Configure(AbilityTrigger.OnDamaged, AbilityEffect.ReduceDamage, AbilityTarget.Self);
            var state = BeforeFirstCombat();
            var vent = LaneCatalog.Get("volcanic");
            int burn = vent.DamageAllOnEnergyReset;
            state.Lanes[0].LaneTypeId = vent.Id;
            var light = Place(state, 0, 0, x: 1);
            var heavy = Place(state, 1, 0, x: burn);

            var events = CommandResolver.Resolve(state, new EndPhaseCommand(0));

            Assert.AreEqual(10 - (burn - 1), light.CurrentHealth);
            Assert.AreEqual(10, heavy.CurrentHealth);
            Assert.IsFalse(events.OfType<CardDamagedEvent>().Any(e => e.CardInstanceId == heavy.InstanceId),
                           "fully absorbed damage is not a hit at all");
        }
    }
}
