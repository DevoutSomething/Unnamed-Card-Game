using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Game.Cards;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Server;
using Game.Core.State;
using Game.Net;
using UnityEngine;

namespace Game.Core.Tests
{
    /// <summary>The four-lane board, and spells that move one of your guys to a slot
    /// you pick (Shadow Step).</summary>
    public class ShadowStepTests
    {
        [TearDown]
        public void Reset() => CardCatalogRuntime.Configure(null);

        /// <summary>A match parked on P0's spell turn, all lanes plain, holding Shadow Step.</summary>
        private static GameState OnSpellTurn(out CardInstance spell)
        {
            var step = ScriptableObject.CreateInstance<SpellCardDefinition>();
            step.CardId = step.DisplayName = "step";
            step.EnergyCost = 2;
            step.Target = SpellTarget.FriendlyGuy;
            step.MoveTarget = true;
            step.DrawCount = 1;
            var defs = new List<CardDefinition> { step };
            for (int i = 0; i < 10; i++)
            {
                var guy = ScriptableObject.CreateInstance<GuyCardDefinition>();
                guy.CardId = guy.DisplayName = $"guy_{i}";
                guy.BaseAttack = guy.BaseHealth = 2;
                defs.Add(guy);
            }
            CardCatalogRuntime.Configure(defs);

            var state = new GameState(42);
            CommandResolver.Resolve(state, new StartGameCommand(0));
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            foreach (int p in new[] { 0, 1, 1 }) CommandResolver.Resolve(state, new EndPhaseCommand(p));

            var p0 = state.Players[0];
            p0.CurrentEnergy = 10;
            p0.cardsInHand.Clear();
            spell = CardFactory.Create(state, step, 0);
            p0.cardsInHand.Add(spell);
            return state;
        }

        private static CardInstance Place(GameState state, int owner, int lane, int slot, int attack = 2, int health = 2)
        {
            var card = new CardInstance
            {
                InstanceId = state.NextCardInstanceId++, DefinitionId = "guy_0", OwnerId = owner,
                CurrentAttack = attack, CurrentHealth = health, MaxHealth = health,
            };
            state.Lanes[lane].SublaneOf(owner).Place(card, slot);
            return card;
        }

        private static List<GameEvent> Cast(GameState state, CardInstance spell, CardInstance target, int lane, int slot) =>
            CommandResolver.Resolve(state, new PlayCardCommand(
                0, spell.InstanceId, lane, slot, TargetCardInstanceId: target.InstanceId));

        private static bool Rejected(List<GameEvent> events) => events.OfType<CommandRejectedEvent>().Any();

        [Test]
        public void AMatchHasFourLanes() => Assert.AreEqual(4, new GameState(1).Lanes.Length);

        [Test]
        public void MovesTheGuyToThePickedSlot_AndDraws()
        {
            var state = OnSpellTurn(out var spell);
            var guy = Place(state, 0, 0, 0);
            int deck = state.Players[0].Deck.Count;

            var events = Cast(state, spell, guy, lane: 3, slot: 1);

            Assert.IsFalse(Rejected(events));
            Assert.IsNull(state.Lanes[0].P1.Slots[0], "not in two places");
            Assert.AreSame(guy, state.Lanes[3].P1.Slots[1]);
            var move = events.OfType<CardMovedEvent>().Single();
            Assert.AreEqual((0, 0, 3, 1), (move.FromLane, move.FromSlot, move.ToLane, move.ToSlot));
            Assert.AreEqual(1, state.Players[0].cardsInHand.Count, "the spell is gone, one card drawn");
            Assert.AreEqual(deck - 1, state.Players[0].Deck.Count);
            Assert.AreEqual(8, state.Players[0].CurrentEnergy);
        }

        [Test]
        public void FrontToBackOfTheSameLane_IsAMove()
        {
            var state = OnSpellTurn(out var spell);
            state.Lanes[1].LaneTypeId = "bulwark";
            var guy = Place(state, 0, 1, 0);

            Assert.IsFalse(Rejected(Cast(state, spell, guy, lane: 1, slot: 1)));

            Assert.AreSame(guy, state.Lanes[1].P1.Slots[1]);
            Assert.AreEqual(2, guy.CurrentHealth, "same lane: its bonus isn't handed out again");
        }

        [Test]
        public void LaneModifiers_AreHandedBackAndTaken()
        {
            var state = OnSpellTurn(out var spell);
            state.Lanes[1].LaneTypeId = "bulwark";     // +0/+2
            state.Lanes[2].LaneTypeId = "withering";   // -1/-1
            var guy = Place(state, 0, 1, 0, attack: 3, health: 5);

            Cast(state, spell, guy, lane: 2, slot: 0);

            Assert.AreEqual((2, 2), (guy.CurrentAttack, guy.CurrentHealth), "3/5 loses the +2, then takes -1/-1");
        }

        [Test]
        public void AWitheringLaneCanKillIt_AndTheCardIsStillDrawn()
        {
            var state = OnSpellTurn(out var spell);
            state.Lanes[2].LaneTypeId = "withering";
            var guy = Place(state, 0, 0, 0, attack: 1, health: 1);

            Cast(state, spell, guy, lane: 2, slot: 0);

            Assert.IsNull(state.FindCardInLanes(guy.InstanceId));
            Assert.AreEqual(1, state.Players[0].cardsInHand.Count);
        }

        [Test]
        public void ABadSlotOrTarget_IsRefusedForFree()
        {
            var state = OnSpellTurn(out var spell);
            var guy = Place(state, 0, 0, 0);
            Place(state, 0, 1, 0);
            var enemy = Place(state, 1, 2, 0);

            // No slot, taken (by another guy, by itself), and off the board.
            foreach (var (lane, slot) in new[] { (-1, -1), (1, -1), (1, 0), (0, 0), (4, 0), (1, 2) })
                Assert.IsTrue(Rejected(Cast(state, spell, guy, lane, slot)), $"lane {lane} slot {slot}");
            Assert.IsTrue(Rejected(Cast(state, spell, enemy, 3, 0)), "the enemy's guy");
            Assert.IsTrue(Rejected(CommandResolver.Resolve(state,
                new PlayCardCommand(0, spell.InstanceId, 3, 0, TargetPlayerId: 0))), "a hero");

            Assert.AreEqual(10, state.Players[0].CurrentEnergy);
            CollectionAssert.Contains(state.Players[0].cardsInHand, spell);
            Assert.AreSame(guy, state.Lanes[0].P1.Slots[0]);
            Assert.AreSame(enemy, state.Lanes[2].P2.Slots[0]);
        }

        /// <summary>The guest only ever sees JSON: the picked slot has to survive the
        /// trip to the host, and the moved guy the trip back.</summary>
        [Test]
        public void SurvivesTheWire()
        {
            var state = OnSpellTurn(out var spell);
            var guy = Place(state, 0, 0, 0);
            Command sent = new PlayCardCommand(0, spell.InstanceId, 3, 1, TargetCardInstanceId: guy.InstanceId);

            CommandResolver.Resolve(state, NetJson.Deserialize<Command>(NetJson.Serialize(sent)));
            var guest = NetJson.Deserialize<GameState>(NetJson.Serialize(state));

            Assert.AreEqual(4, guest.Lanes.Length);
            Assert.AreEqual(guy.InstanceId, guest.Lanes[3].P1.Slots[1].InstanceId);
            Assert.AreEqual(NetJson.Serialize(state), NetJson.Serialize(guest));
        }

        [Test]
        public void ImportedCard_IsRight()
        {
            const string why = "run Cards ▸ Pipeline ▸ Import All";
            var step = Resources.Load<SpellCardDefinition>("Cards/shadow_step_01");
            Assert.IsNotNull(step, why);
            Assert.AreEqual((2, 1), (step.EnergyCost, step.DrawCount), why);
            Assert.IsTrue(step.MovesTarget, why);
            CollectionAssert.AreEqual(new[] { Archetype.Assassin }, step.Archetypes);
        }
    }
}
