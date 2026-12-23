using System.Linq;
using NUnit.Framework;
using Game.Core.Augments;
using Game.Core.Abilities;
using Game.Core.Commands;
using Game.Core.Server;
using Game.Core.State;

namespace Game.Core.Tests
{
    /// <summary>
    /// "Start of your turn" means once after each combat, NOT once per phase. A
    /// player has two action slots between combats (guys, then spells); only the
    /// first one starts their turn. Every StartOfTurn effect in the game is
    /// counted here, so one that forgets the rule shows up.
    /// </summary>
    public class StartOfTurnTests
    {
        [TearDown]
        public void Reset()
        {
            AbilityRuntime.Configure(null);
            AugmentCatalogRuntime.Configure(null);
        }

        private static void Configure(AbilityEffect effect, AbilityTarget target)
        {
            var db = new AbilityDatabase();
            db.Register(new AbilityDefinition
            {
                AbilityId = "tested", Trigger = AbilityTrigger.StartOfTurn, Effect = effect, Target = target,
            });
            AbilityRuntime.Configure(db);
        }

        /// <summary>A harmless 0-attack guy carrying the ability under test.</summary>
        private static CardInstance Place(GameState state, int owner, int lane)
        {
            var card = new CardInstance
            {
                InstanceId = state.NextCardInstanceId++, DefinitionId = "tested_guy", OwnerId = owner,
                CurrentAttack = 0, CurrentHealth = 10, MaxHealth = 50,
            };
            card.Abilities.Add(new AbilityRef { Id = "tested", X = 1 });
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

        /// <summary>Everything a StartOfTurn effect can move on its owner.</summary>
        private static (int health, int gold, int hand, int guy) Snapshot(GameState state, int player, CardInstance guy)
        {
            var p = state.Players[player];
            return (p.Health, p.Gold, p.cardsInHand.Count, guy.CurrentHealth);
        }

        [TestCase(AbilityEffect.Heal, AbilityTarget.Self)]              // regen
        [TestCase(AbilityEffect.Heal, AbilityTarget.Owner)]             // heroregen
        [TestCase(AbilityEffect.GainGold, AbilityTarget.Owner)]         // goldgen
        [TestCase(AbilityEffect.StealGold, AbilityTarget.Owner)]        // goldsteal
        [TestCase(AbilityEffect.LoseHealth, AbilityTarget.Owner)]       // bleed
        [TestCase(AbilityEffect.DrawCardPayLife, AbilityTarget.Owner)]  // darkpact
        public void DoesNotFireAgainInTheOtherPhases(AbilityEffect effect, AbilityTarget target)
        {
            Configure(effect, target);
            var state = BeforeFirstCombat();
            foreach (var p in state.Players) p.Health = 20;
            var guy = Place(state, 1, 0);

            CommandResolver.Resolve(state, new EndPhaseCommand(0));   // combat, then P1's turn starts
            Assert.AreEqual(1, state.ActivePlayerId);
            Assert.IsTrue(state.IsMainActionSlot);
            var afterStart = Snapshot(state, 1, guy);

            foreach (int id in new[] { 1, 0, 0 })   // on to P0's guys, P0's spells, P1's spells
            {
                CommandResolver.Resolve(state, new EndPhaseCommand(id));
                Assert.AreEqual(SlotType.Action, state.CurrentSlotType);
                Assert.AreEqual(afterStart, Snapshot(state, 1, guy), $"slot {state.SlotIndex} is not a new turn");
            }
        }

        [Test]
        public void BothPlayersFireOnce_BetweenTwoCombats()
        {
            Configure(AbilityEffect.LoseHealth, AbilityTarget.Owner);
            // One augment to offer: with none, the interlude is skipped and the
            // next turn starts at once.
            var augments = new AugmentDatabase();
            augments.Register(new AugmentDefinition { AugmentId = "any" });
            AugmentCatalogRuntime.Configure(augments);
            var state = BeforeFirstCombat();
            state.RotationIndex = System.Array.IndexOf(Rotation.InterludeCycle, SlotType.Shop);   // an augment interlude with no augments loaded is skipped
            Place(state, 0, 0);
            Place(state, 1, 1);
            int[] start = state.Players.Select(p => p.Health).ToArray();

            foreach (int id in new[] { 0, 1, 0, 0, 1 })   // a combat, a full stretch, a combat
                CommandResolver.Resolve(state, new EndPhaseCommand(id));

            Assert.AreNotEqual(SlotType.Action, state.CurrentSlotType, "parked on the interlude");
            Assert.AreEqual(start[0] - 1, state.Players[0].Health);
            Assert.AreEqual(start[1] - 1, state.Players[1].Health);
        }
    }
}
