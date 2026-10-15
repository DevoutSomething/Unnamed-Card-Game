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
    /// AddCardToDeck (Clutter): playing the guy shuffles fresh copies of a
    /// token card into the ENEMY's deck, and tokens never show up anywhere
    /// cards are rolled at random.
    /// </summary>
    public class ClutterTests
    {
        [TearDown]
        public void Reset()
        {
            CardCatalogRuntime.Configure(null);
            AbilityRuntime.Configure(null);
        }

        // ---------- builders ----------

        private static GuyCardDefinition Guy(string id, int cost, int attack, int health, params string[] tags)
        {
            var def = ScriptableObject.CreateInstance<GuyCardDefinition>();
            def.CardId = id;
            def.DisplayName = id;
            def.EnergyCost = cost;
            def.BaseAttack = attack;
            def.BaseHealth = health;
            def.Rarity = Rarity.Common;
            def.Archetypes = new List<Archetype> { Archetype.Mage };
            def.Tags = new List<string>(tags);
            return def;
        }

        /// The clutter keyword, registered the way abilities.json does.
        private static void ConfigureAbilities()
        {
            var db = new AbilityDatabase();
            db.Register(new AbilityDefinition {
                AbilityId = "clutter", Trigger = AbilityTrigger.OnPlay,
                Effect = AbilityEffect.AddCardToDeck, Target = AbilityTarget.EnemyPlayer,
                CardId = "clutter" });
            AbilityRuntime.Configure(db);
        }

        private static GameState NewGameWith(List<CardDefinition> catalog, CardDefinition toPlay,
                                             out CardInstance inHand)
        {
            CardCatalogRuntime.Configure(catalog);
            var state = new GameState(42);
            CommandResolver.Resolve(state, new StartGameCommand(0));
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;   // keep lane effects out of it

            var p0 = state.Players[0];
            p0.CurrentEnergy = 9;
            inHand = CardFactory.Create(state, toPlay, 0);
            p0.cardsInHand.Add(inHand);
            return state;
        }

        // ---------- tests ----------

        [Test]
        public void Clutterer_ShufflesOneClutterIntoEnemyDeck()
        {
            ConfigureAbilities();
            var clutter = Guy("clutter", cost: 2, attack: 0, health: 2, CardDefinition.TokenTag);
            var clutterer = Guy("clutterer", cost: 2, attack: 1, health: 2);
            clutterer.Abilities = new List<AbilityRef> { new AbilityRef { Id = "clutter", X = 1 } };

            var catalog = new List<CardDefinition> { clutter, clutterer, Guy("filler", 1, 1, 1) };
            var state = NewGameWith(catalog, clutterer, out var card);
            var p0 = state.Players[0];
            var p1 = state.Players[1];
            int ownDeckBefore = p0.Deck.Count;
            int enemyDeckBefore = p1.Deck.Count;

            var events = CommandResolver.Resolve(state, new PlayCardCommand(0, card.InstanceId, LaneIndex: 0));

            var added = events.OfType<CardAddedToDeckEvent>().Single();
            Assert.AreEqual(1, added.PlayerId, "it goes to the enemy");
            Assert.AreEqual("clutter", added.DefinitionId);
            Assert.AreEqual(enemyDeckBefore + 1, p1.Deck.Count, "enemy deck grew by one");
            Assert.AreEqual(ownDeckBefore, p0.Deck.Count, "own deck untouched");

            var planted = p1.Deck.Single(c => c.InstanceId == added.CardInstanceId);
            Assert.AreEqual(1, planted.OwnerId, "the enemy owns (and will play) it");
            Assert.AreEqual(2, planted.CurrentCost);
            Assert.AreEqual(0, planted.CurrentAttack);
            Assert.AreEqual(2, planted.CurrentHealth);
            Assert.IsEmpty(planted.Abilities, "Clutter has no abilities");
        }

        [Test]
        public void TrashSender_ShufflesTwoSeparateClutterIntoEnemyDeck()
        {
            ConfigureAbilities();
            var clutter = Guy("clutter", cost: 2, attack: 0, health: 2, CardDefinition.TokenTag);
            var trashSender = Guy("trash_sender", cost: 4, attack: 3, health: 4);
            trashSender.Abilities = new List<AbilityRef> { new AbilityRef { Id = "clutter", X = 2 } };

            var catalog = new List<CardDefinition> { clutter, trashSender, Guy("filler", 1, 1, 1) };
            var state = NewGameWith(catalog, trashSender, out var card);
            var p1 = state.Players[1];
            int enemyDeckBefore = p1.Deck.Count;

            var events = CommandResolver.Resolve(state, new PlayCardCommand(0, card.InstanceId, LaneIndex: 0));

            var added = events.OfType<CardAddedToDeckEvent>().ToList();
            Assert.AreEqual(2, added.Count, "x=2 adds two Clutter");
            Assert.AreNotEqual(added[0].CardInstanceId, added[1].CardInstanceId, "two distinct cards, not one twice");
            Assert.IsTrue(added.All(e => e.PlayerId == 1 && e.DefinitionId == "clutter"));
            Assert.AreEqual(enemyDeckBefore + 2, p1.Deck.Count, "enemy deck grew by two");
            Assert.AreEqual(2, p1.Deck.Count(c => c.DefinitionId == "clutter" && c.OwnerId == 1));
        }

        [Test]
        public void Tokens_AreNeverConjuredOrDealtOrOffered()
        {
            var clutter = Guy("clutter", cost: 2, attack: 0, health: 2, CardDefinition.TokenTag);

            Assert.IsFalse(new ConjureSpec { Count = 1 }.Matches(clutter), "conjure skips tokens");

            CardCatalogRuntime.Configure(new List<CardDefinition> { clutter, Guy("filler", 1, 1, 1) });
            var state = new GameState(42);
            CommandResolver.Resolve(state, new StartGameCommand(0));
            foreach (var player in state.Players)
            {
                Assert.IsFalse(player.Deck.Concat(player.cardsInHand).Any(c => c.DefinitionId == "clutter"),
                               "starter decks never deal tokens");
                Assert.IsNull(CardPoolRoller.ClassifyForPlayer(clutter, player), "shop/draft never offers tokens");
            }
        }
    }
}
