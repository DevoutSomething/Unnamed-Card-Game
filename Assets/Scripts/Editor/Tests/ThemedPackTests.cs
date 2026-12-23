using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Game.Cards;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Heroes;
using Game.Core.Packs;
using Game.Core.Server;
using Game.Core.State;
using UnityEngine;

namespace Game.Core.Tests
{
    /// <summary>
    /// The themed packs (Cheap, All-Rare, Spell, Tribal, Big Cards) and the
    /// one-tribe rule behind the Tribal Pack. These use the REAL authored packs
    /// against a made-up set of cards, so what is pinned is the promise on each
    /// pack's label rather than today's card list.
    /// </summary>
    public class ThemedPackTests
    {
        private const string Hero = "themed_hero";
        private const string OtherHero = "other_hero";
        private const int Opens = 60;

        [TearDown]
        public void Reset()
        {
            CardCatalogRuntime.Configure(null);
            HeroRuntime.Configure(new HeroDatabase());
        }

        // ---------- setup ----------

        private static T Card<T>(string id, Rarity rarity, int energy = 1, int gold = 100,
            string tribe = null, string signedTo = null) where T : CardDefinition
        {
            var def = ScriptableObject.CreateInstance<T>();
            def.CardId = id;
            def.DisplayName = id;
            def.EnergyCost = energy;
            def.GoldCost = gold;
            def.Rarity = rarity;
            def.Archetypes = new List<Archetype> { Archetype.Mage };
            def.Heroes = signedTo == null ? new List<string>() : new List<string> { signedTo };
            def.Tribes = tribe == null ? new List<string>() : new List<string> { tribe };
            if (def is GuyCardDefinition guy) { guy.BaseAttack = 1; guy.BaseHealth = 1; }
            return def;
        }

        /// Cheap guys and spells of every rarity, a few big guys, two full
        /// tribes, one tribe too small to fill a pack and one belonging to
        /// another hero.
        private static List<CardDefinition> Cards()
        {
            var defs = new List<CardDefinition>();
            foreach (var rarity in new[] { Rarity.Common, Rarity.Rare, Rarity.Epic, Rarity.Mythic, Rarity.Legendary })
            {
                for (int i = 0; i < 5; i++) defs.Add(Card<GuyCardDefinition>($"guy_{rarity}_{i}", rarity));
                for (int i = 0; i < 2; i++) defs.Add(Card<SpellCardDefinition>($"spell_{rarity}_{i}", rarity));
                if (rarity != Rarity.Common)
                    defs.Add(Card<GuyCardDefinition>($"big_{rarity}", rarity, energy: 5 + (int)rarity));
            }
            for (int i = 0; i < 4; i++) defs.Add(Card<GuyCardDefinition>($"dragon_{i}", Rarity.Rare, gold: 200, tribe: "dragon"));
            for (int i = 0; i < 3; i++) defs.Add(Card<GuyCardDefinition>($"fish_{i}", Rarity.Common, gold: 40, tribe: "fish"));
            for (int i = 0; i < 2; i++) defs.Add(Card<GuyCardDefinition>($"robot_{i}", Rarity.Common, tribe: "robot"));
            for (int i = 0; i < 5; i++) defs.Add(Card<GuyCardDefinition>($"elf_{i}", Rarity.Common, tribe: "elf", signedTo: OtherHero));
            return defs;
        }

        private static GameState NewGameInShop(int seed = 7, List<CardDefinition> cards = null)
        {
            var heroes = new HeroDatabase();
            foreach (string id in new[] { Hero, OtherHero })
                heroes.Register(new HeroDefinition
                {
                    HeroId = id, DisplayName = id,
                    Archetypes = new List<Archetype> { Archetype.Mage, Archetype.Healer },
                });
            HeroRuntime.Configure(heroes);
            CardCatalogRuntime.Configure(cards ?? Cards());

            var state = new GameState(seed);
            CommandResolver.Resolve(state, new StartGameCommand(seed, new[] { Hero, OtherHero }, Draft: false));
            state.RotationIndex = System.Array.IndexOf(Rotation.InterludeCycle, SlotType.Shop);
            while (state.CurrentSlotType != SlotType.Shop)
                CommandResolver.Resolve(state, new EndPhaseCommand(state.ActivePlayerId));
            return state;
        }

        /// Opens one authored pack over and over, checking it is full each time.
        private static List<List<CardDefinition>> OpenMany(string packId, int cardsPerPack)
        {
            var state = NewGameInShop();
            var opened = new List<List<CardDefinition>>();
            for (int i = 0; i < Opens; i++)
            {
                var rolled = PackRoller.Roll(state, state.Players[0], PackCatalog.Get(packId));
                Assert.AreEqual(cardsPerPack, rolled.AllCards().Count, $"{packId} must be full");
                CollectionAssert.IsEmpty(rolled.Problems, packId);
                opened.Add(rolled.AllCards());
            }
            return opened;
        }

        // ---------- what each label promises ----------

        [Test]
        public void BigCardsPack_OnlyHoldsCardsCostingFiveOrMore()
        {
            foreach (var card in OpenMany("big", 3).SelectMany(p => p))
                Assert.GreaterOrEqual(card.EnergyCost, 5, card.CardId);
        }

        [Test]
        public void SpellPack_OnlyHoldsSpells()
        {
            foreach (var card in OpenMany("spell", 4).SelectMany(p => p))
                Assert.IsInstanceOf<SpellCardDefinition>(card, card.CardId);
        }

        [Test]
        public void AllRarePack_OnlyHoldsRares()
        {
            foreach (var card in OpenMany("all_rare", 4).SelectMany(p => p))
                Assert.AreEqual(Rarity.Rare, card.Rarity, card.CardId);
        }

        [Test]
        public void CheapPack_IsTheFreePackWithBetterOdds()
        {
            var free = PackCatalog.Get("free");
            var cheap = PackCatalog.Get("cheap");
            Assert.AreEqual(free.CardCount, cheap.CardCount, "same size");

            float Share(PackDefinition pack, Rarity rarity) =>
                pack.Slots[0].Weights[rarity] / (float)pack.Slots[0].Weights.Values.Sum();
            Assert.Less(Share(cheap, Rarity.Common), Share(free, Rarity.Common), "fewer Commons");
            foreach (var better in new[] { Rarity.Rare, Rarity.Epic, Rarity.Mythic, Rarity.Legendary })
                Assert.Greater(Share(cheap, better), Share(free, better), $"more {better}");
        }

        [Test]
        public void CheapPack_CostsFiftyGold_WheneverTheShopRollsIt()
        {
            int shops = 0;
            for (int seed = 0; seed < 20; seed++)
            {
                var state = NewGameInShop(seed);
                var p0 = state.Players[0];
                var slot = p0.PackStock.SingleOrDefault(e => e.PackId == "cheap");
                if (slot == null) continue;    // it takes its turn like the others
                shops++;
                p0.Gold = 50;

                var events = CommandResolver.Resolve(state, new BuyPackCommand(0, "cheap", slot.SlotIndex));

                Assert.IsFalse(events.OfType<CommandRejectedEvent>().Any());
                Assert.AreEqual(0, p0.Gold, "it costs exactly 50");
                Assert.AreEqual(4, p0.OpenPack.Count);
            }
            Assert.Greater(shops, 0, "it is in the rotation");
            Assert.Less(shops, 20, "but not in every shop");
        }

        // ---------- the tribal pack ----------

        [Test]
        public void TribalPack_HoldsOneTribe_AndEveryBigEnoughTribeComesUp()
        {
            var seen = new HashSet<string>();
            foreach (var pack in OpenMany("tribal", 3))
            {
                var tribes = pack.SelectMany(c => c.Tribes).Distinct().ToList();
                Assert.AreEqual(1, tribes.Count, "one tribe per pack");
                Assert.IsTrue(pack.All(c => c.HasTribe(tribes[0])), "and every card is in it");
                CollectionAssert.AllItemsAreUnique(pack.Select(c => c.CardId));
                seen.Add(tribes[0]);
            }
            // Robots can't fill a pack, and elves belong to the other hero.
            CollectionAssert.AreEquivalent(new[] { "dragon", "fish" }, seen);
        }

        [Test]
        public void TribalPack_TellsWhichTribeItRolled()
        {
            var state = NewGameInShop();
            var rolled = PackRoller.Roll(state, state.Players[0], PackCatalog.Get("tribal"));
            Assert.IsTrue(rolled.AllCards().All(c => c.HasTribe(rolled.Tribe)));
            Assert.IsNull(PackRoller.Roll(state, state.Players[0], PackCatalog.Get("free")).Tribe);
        }

        [Test]
        public void TribalPack_UsesTheHerosOwnTribes()
        {
            var state = NewGameInShop();
            var pack = PackCatalog.Get("tribal");
            List<string> Tribes(int player) =>
                PackRoller.TribesFor(pack, new PackContext(state, state.Players[player]));

            CollectionAssert.AreEqual(new[] { "dragon", "fish" }, Tribes(0));
            CollectionAssert.AreEqual(new[] { "dragon", "elf", "fish" }, Tribes(1));
        }

        [Test]
        public void TribalPack_CostsTheAverageOfItsTribes()
        {
            // 3 cards kept at 75%: dragons 3 x 200 x .75 = 450, fish 3 x 40 x .75
            // = 90, so a coin flip between them is worth 270, rounded to 275.
            var state = NewGameInShop();
            Assert.AreEqual(275, PackCatalog.Get("tribal").PriceFor(state, state.Players[0]));

            float explained = PackPricing.Explain(PackCatalog.Get("tribal"),
                new PackContext(state, state.Players[0])).Sum(row => row.Value);
            Assert.AreEqual(270f, explained, 0.01f, "the dev panel shows the same number");
        }

        [Test]
        public void APackWithNothingForThisHero_IsNeverPutInTheShop()
        {
            // No tribes, no spells and nothing big: three packs with no cards.
            var plain = Cards().Where(c => c is GuyCardDefinition && c.Tribes.Count == 0 && c.EnergyCost < 5).ToList();
            var offered = new HashSet<string>();
            for (int seed = 0; seed < 25; seed++)
                foreach (var entry in NewGameInShop(seed, plain).Players[0].PackStock)
                    offered.Add(entry.PackId);
            CollectionAssert.IsNotSubsetOf(new[] { "tribal" }, offered);
            CollectionAssert.IsNotSubsetOf(new[] { "spell" }, offered);
            CollectionAssert.IsNotSubsetOf(new[] { "big" }, offered);
            CollectionAssert.Contains(offered, "all_rare");
        }

        [Test]
        public void EveryPaidPack_TurnsUpInTheRotation_FourDifferentOnesAtATime()
        {
            var offered = new HashSet<string>();
            for (int seed = 0; seed < 40; seed++)
            {
                var ids = NewGameInShop(seed).Players[0].PackStock.Select(e => e.PackId).ToList();
                Assert.AreEqual(5, ids.Count, "the free pack and four others");
                CollectionAssert.AllItemsAreUnique(ids, $"seed {seed}");
                offered.UnionWith(ids);
            }
            CollectionAssert.IsSubsetOf(new[] { "cheap", "all_rare", "spell", "tribal", "big", "rare", "legendary" }, offered);
        }
    }
}
