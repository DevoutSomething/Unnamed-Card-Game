using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Game.Cards;
using Game.Core.Abilities;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Server;
using Game.Core.State;
using UnityEngine;

namespace Game.Core.Tests
{
    /// <summary>
    /// Abilities that change what a card costs: spellcheapen (Spellbound Colossus —
    /// cheaper for each spell you cast while it's in hand, floor 0, reset if it
    /// goes back to the deck) and spelltax (Silence Imp — the enemy's spells cost
    /// +X while it's on the board, stacking).
    /// </summary>
    public class CostEffectTests
    {
        [SetUp]
        public void LoadRealVocabulary()
        {
            AbilityRuntime.Configure(AbilityLoader.Parse(
                System.IO.File.ReadAllText("Assets/GameData/abilities.json")));
        }

        [TearDown]
        public void Reset()
        {
            AbilityRuntime.Configure(null);
            CardCatalogRuntime.Configure(null);
        }

        // ---------- helpers ----------

        private static SpellCardDefinition Ping(int cost = 1)
        {
            var def = ScriptableObject.CreateInstance<SpellCardDefinition>();
            def.CardId = "ping";
            def.DisplayName = "ping";
            def.EnergyCost = cost;
            def.Target = SpellTarget.None;
            return def;
        }

        private static GuyCardDefinition Colossus()
        {
            var def = ScriptableObject.CreateInstance<GuyCardDefinition>();
            def.CardId = "colossus";
            def.DisplayName = "colossus";
            def.EnergyCost = 10;
            def.BaseAttack = 10;
            def.BaseHealth = 10;
            def.Abilities = new List<AbilityRef> { new AbilityRef { Id = "spellcheapen", X = 1 } };
            return def;
        }

        /// <summary>A match on P0's spell turn (slot 3) with plenty of energy.</summary>
        private static GameState NewGameOnP0SpellTurn()
        {
            CardCatalogRuntime.Configure(new List<CardDefinition> { Ping(), Colossus() });
            var state = new GameState(42);
            CommandResolver.Resolve(state, new StartGameCommand(0));
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            CommandResolver.Resolve(state, new EndPhaseCommand(0));
            CommandResolver.Resolve(state, new EndPhaseCommand(1));
            CommandResolver.Resolve(state, new EndPhaseCommand(1));
            Assert.AreEqual(0, state.ActivePlayerId);
            Assert.IsFalse(state.IsMainActionSlot, "expected P0's spell turn");
            state.Players[0].CurrentEnergy = 50;
            return state;
        }

        private static CardInstance ToHand(GameState state, CardDefinition def, int playerId)
        {
            var card = CardFactory.Create(state, def, playerId);
            state.Players[playerId].cardsInHand.Add(card);
            return card;
        }

        private static List<GameEvent> Cast(GameState state, CardInstance spell) =>
            CommandResolver.Resolve(state, new PlayCardCommand(0, spell.InstanceId, LaneIndex: -1));

        private static CardInstance Imp(GameState state, int ownerId, int lane) =>
            Aura(state, ownerId, lane, "spelltax");

        private static CardInstance Familiar(GameState state, int ownerId, int lane) =>
            Aura(state, ownerId, lane, "spellfocus");

        private static CardInstance Aura(GameState state, int ownerId, int lane, string abilityId)
        {
            var card = new CardInstance
            {
                InstanceId = state.NextCardInstanceId++, DefinitionId = abilityId, OwnerId = ownerId,
                CurrentAttack = 1, CurrentHealth = 1, MaxHealth = 1,
            };
            card.Abilities.Add(new AbilityRef { Id = abilityId, X = 1 });
            state.Lanes[lane].SublaneOf(ownerId).Place(card, 0);
            return card;
        }

        /// <summary>Any command at all runs the continuous pass.</summary>
        private static void Settle(GameState state) =>
            CommandResolver.Resolve(state, new ChooseHandCardCommand(0, -1));

        // ---------- spellcheapen ----------

        [Test]
        public void Spellcheapen_EachSpellYouCast_MakesItOneCheaper()
        {
            var state = NewGameOnP0SpellTurn();
            var colossus = ToHand(state, Colossus(), 0);

            for (int i = 0; i < 3; i++) Cast(state, ToHand(state, Ping(), 0));

            Assert.AreEqual(7, colossus.CurrentCost);
        }

        [Test]
        public void Spellcheapen_StopsAtZero()
        {
            var state = NewGameOnP0SpellTurn();
            var colossus = ToHand(state, Colossus(), 0);

            for (int i = 0; i < 12; i++) Cast(state, ToHand(state, Ping(), 0));

            Assert.AreEqual(0, colossus.CurrentCost, "free after 10 spells, never negative");
            Assert.AreEqual(10, colossus.HandDiscount, "only what was actually taken off is remembered");
        }

        [Test]
        public void Spellcheapen_TheOpponentsSpellsDontCount()
        {
            var state = NewGameOnP0SpellTurn();
            var theirs = ToHand(state, Colossus(), 1);

            Cast(state, ToHand(state, Ping(), 0));

            Assert.AreEqual(10, theirs.CurrentCost, "only YOUR spells discount it");
        }

        [Test]
        public void Spellcheapen_ResetsWhenItGoesBackToTheDeck()
        {
            var state = NewGameOnP0SpellTurn();
            var p0 = state.Players[0];
            var colossus = ToHand(state, Colossus(), 0);
            for (int i = 0; i < 4; i++) Cast(state, ToHand(state, Ping(), 0));
            Assert.AreEqual(6, colossus.CurrentCost);

            p0.cardsInHand.Remove(colossus);   // what Trash/Entomb do
            p0.Deck.Insert(0, colossus);
            Settle(state);

            Assert.AreEqual(10, colossus.CurrentCost, "back to full price");
            Assert.AreEqual(0, colossus.HandDiscount);
        }

        // ---------- spelltax ----------

        [Test]
        public void Spelltax_RaisesOnlyTheEnemysSpells_WhileOnTheBoard_AndStacks()
        {
            var state = NewGameOnP0SpellTurn();
            var mySpell = ToHand(state, Ping(), 0);
            var theirSpell = ToHand(state, Ping(), 1);
            var theirGuy = ToHand(state, Colossus(), 1);

            var imp = Imp(state, 0, 0);
            Settle(state);
            Assert.AreEqual(2, theirSpell.CurrentCost, "+1 with one Imp out");
            Assert.AreEqual(1, mySpell.CurrentCost, "the Imp's owner pays nothing extra");
            Assert.AreEqual(10, theirGuy.CurrentCost, "guys aren't spells");

            Imp(state, 0, 1);
            Settle(state);
            Assert.AreEqual(3, theirSpell.CurrentCost, "two Imps: +2");

            imp.CurrentHealth = 0;
            state.Lanes[0].SublaneOf(0).Slots[0] = null;
            Settle(state);
            Assert.AreEqual(2, theirSpell.CurrentCost, "one died: back to +1");
        }

        // ---------- spellfocus ----------

        [Test]
        public void Spellfocus_LowersOnlyYourSpells_FloorZero_AndComesBackExactly()
        {
            var state = NewGameOnP0SpellTurn();
            var two = ToHand(state, Ping(cost: 2), 0);
            var one = ToHand(state, Ping(cost: 1), 0);
            var theirs = ToHand(state, Ping(cost: 2), 1);

            var f1 = Familiar(state, 0, 0);
            var f2 = Familiar(state, 0, 1);
            Settle(state);
            Assert.AreEqual(0, two.CurrentCost, "two Familiars: 2 - 2");
            Assert.AreEqual(0, one.CurrentCost, "1 - 2 stops at 0");
            Assert.AreEqual(2, theirs.CurrentCost, "the opponent's spells are untouched");

            f2.CurrentHealth = 0;
            state.Lanes[1].SublaneOf(0).Slots[0] = null;
            Settle(state);
            Assert.AreEqual(1, two.CurrentCost);
            Assert.AreEqual(0, one.CurrentCost);

            f1.CurrentHealth = 0;
            state.Lanes[0].SublaneOf(0).Slots[0] = null;
            Settle(state);
            Assert.AreEqual(2, two.CurrentCost, "back to its printed cost");
            Assert.AreEqual(1, one.CurrentCost, "the floor didn't lose track of the 1");
        }

        [Test]
        public void Spellfocus_AndAnEnemySpelltax_CancelOut()
        {
            var state = NewGameOnP0SpellTurn();
            var spell = ToHand(state, Ping(cost: 1), 0);

            Familiar(state, 0, 0);
            Imp(state, 1, 1);
            Settle(state);

            Assert.AreEqual(1, spell.CurrentCost, "-1 and +1");
        }

        [Test]
        public void Spelltax_IsPaid_AndRefusesASpellYouCantNowAfford()
        {
            var state = NewGameOnP0SpellTurn();
            var p0 = state.Players[0];
            var spell = ToHand(state, Ping(), 0);
            Imp(state, 1, 0);   // the ENEMY's Imp taxes P0
            Settle(state);
            Assert.AreEqual(2, spell.CurrentCost);

            p0.CurrentEnergy = 1;
            Assert.IsTrue(Cast(state, spell).OfType<CommandRejectedEvent>().Any(), "1 energy can't pay 2");

            p0.CurrentEnergy = 2;
            Assert.IsFalse(Cast(state, spell).OfType<CommandRejectedEvent>().Any());
            Assert.AreEqual(0, p0.CurrentEnergy, "paid the taxed price");
        }
    }
}
