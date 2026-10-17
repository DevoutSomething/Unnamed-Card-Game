using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Game.Cards;
using Game.Core.Heroes;
using Game.Core.Packs;
using Game.Core.Server;
using Game.Core.State;
using UnityEngine;

namespace Game.Core.Tests
{
    /// <summary>
    /// PackPricing: a pack costs what its contents are worth.
    ///
    ///     price = SUM( slotEV * realization(keep) * slot.Mult ) * markup, to the nearest 25
    ///
    /// The point of these is that the price MOVES with the cards — rebalance a
    /// card and every pack holding it reprices — and that the rules which make
    /// it move are the ones we meant.
    /// </summary>
    public class PackPricingTests
    {
        private const string Hero = "price_hero";

        [TearDown]
        public void Reset()
        {
            CardCatalogRuntime.Configure(null);
            HeroRuntime.Configure(new HeroDatabase());
        }

        private static GuyCardDefinition Guy(string id, Rarity rarity, int gold,
            Archetype archetype = Archetype.Mage)
        {
            var def = ScriptableObject.CreateInstance<GuyCardDefinition>();
            def.CardId = id;
            def.DisplayName = id;
            def.EnergyCost = 1;
            def.GoldCost = gold;
            def.BaseAttack = 1;
            def.BaseHealth = 1;
            def.Rarity = rarity;
            def.Archetypes = new List<Archetype> { archetype };
            return def;
        }

        /// Two commons at 100 and a single epic at 500, all in class.
        private static PackContext Setup(params CardDefinition[] extra)
        {
            var heroes = new HeroDatabase();
            heroes.Register(new HeroDefinition
            {
                HeroId = Hero, DisplayName = Hero,
                Archetypes = new List<Archetype> { Archetype.Mage },
            });
            HeroRuntime.Configure(heroes);

            var defs = new List<CardDefinition>
            {
                Guy("common_a", Rarity.Common, 100),
                Guy("common_b", Rarity.Common, 100),
                Guy("epic_a", Rarity.Epic, 500),
            };
            defs.AddRange(extra);
            CardCatalogRuntime.Configure(defs);

            var state = new GameState(1);
            var player = state.Players[0];
            player.HeroId = Hero;
            player.Archetypes = new List<Archetype> { Archetype.Mage };
            return new PackContext(state, player);
        }

        private static PackDefinition Pack(params PackSlot[] slots) =>
            new PackDefinition { Id = "p", DisplayName = "P", Slots = slots.ToList() };

        private static PackSlot Slot(Rarity? rarity = null, KeepMode keep = KeepMode.Any,
            int keepCount = 0, float mult = 1f) =>
            new PackSlot
            {
                Filter = new CardFilter { HeroPool = true, RarityExact = rarity },
                Keep = keep, KeepCount = keepCount, Mult = mult,
            };

        // ---------- the pieces ----------

        [Test]
        public void SlotEV_IsTheAverageGoldOfWhatItCanRoll()
        {
            var ctx = Setup();
            Assert.AreEqual(100f, PackPricing.SlotEV(Slot(Rarity.Common), ctx), 0.01f);
            Assert.AreEqual(500f, PackPricing.SlotEV(Slot(Rarity.Epic), ctx), 0.01f);
            // Unfiltered by rarity: the mean of all three.
            Assert.AreEqual(700f / 3f, PackPricing.SlotEV(Slot(), ctx), 0.01f);
        }

        [Test]
        public void SlotEV_WeightsByRarity_SoACommonSlotIsntPricedLikeAnEpicOne()
        {
            var ctx = Setup();
            var slot = Slot();
            slot.Weights = new Dictionary<Rarity, int>
                { { Rarity.Common, 90 }, { Rarity.Epic, 10 } };
            // 0.9*100 + 0.1*500 = 140
            Assert.AreEqual(140f, PackPricing.SlotEV(slot, ctx), 0.01f);
        }

        [Test]
        public void SlotEV_IgnoresAWeightNoCardCanSatisfy()
        {
            var ctx = Setup();
            var slot = Slot();
            slot.Weights = new Dictionary<Rarity, int>
                { { Rarity.Common, 50 }, { Rarity.Legendary, 50 } };
            // No Legendary exists, so that half of the table is not free value —
            // it simply never happens, and the slot is worth a Common.
            Assert.AreEqual(100f, PackPricing.SlotEV(slot, ctx), 0.01f);
        }

        [Test]
        public void SlotEV_IsZeroWhenNothingMatches()
        {
            var ctx = Setup();
            var dead = new PackSlot { Filter = new CardFilter { TribesAll = { "nonexistent" } } };
            Assert.AreEqual(0f, PackPricing.SlotEV(dead, ctx), 0.01f);
        }

        [Test]
        public void Realization_FollowsTheKeepMode()
        {
            Assert.AreEqual(1.00f, PackPricing.Realization(Slot(keep: KeepMode.Auto)), 0.001f);
            Assert.AreEqual(0.75f, PackPricing.Realization(Slot(keep: KeepMode.Any)), 0.001f);
            Assert.AreEqual(0.60f, PackPricing.Realization(
                Slot(keep: KeepMode.Exactly, keepCount: 1)), 0.001f);
            // Best-of-3 is worth more than one random card.
            Assert.Greater(PackPricing.Realization(Slot(keep: KeepMode.PickOne, keepCount: 3)), 1f);
            Assert.Greater(PackPricing.Realization(Slot(keep: KeepMode.PickOne, keepCount: 4)),
                           PackPricing.Realization(Slot(keep: KeepMode.PickOne, keepCount: 3)));
        }

        [Test]
        public void Round_SnapsToTwentyFive_AndNeverGoesNegative()
        {
            Assert.AreEqual(100, PackPricing.Round(98f));
            Assert.AreEqual(100, PackPricing.Round(102f));
            Assert.AreEqual(125, PackPricing.Round(113f));
            Assert.AreEqual(0, PackPricing.Round(0f));
            Assert.AreEqual(0, PackPricing.Round(-50f));
            Assert.AreEqual(25, PackPricing.Round(13f));
        }

        // ---------- the whole price ----------

        [Test]
        public void Price_IsTheSumOfItsSlots()
        {
            var ctx = Setup();
            // 4 Common slots at 100, KeepAny (0.75) = 300.
            var pack = Pack(Slot(Rarity.Common), Slot(Rarity.Common),
                            Slot(Rarity.Common), Slot(Rarity.Common));
            Assert.AreEqual(300, PackPricing.PriceFor(pack, ctx));
        }

        [Test]
        public void Price_FollowsTheCards_SoRebalancingRepricesEveryPack()
        {
            var ctx = Setup();
            var pack = Pack(Slot(Rarity.Common), Slot(Rarity.Common));
            int before = PackPricing.PriceFor(pack, ctx);

            // Double what those commons are worth; the pack must follow.
            foreach (var def in CardCatalogRuntime.Pool)
                if (def.Rarity == Rarity.Common) def.GoldCost = 200;

            Assert.AreEqual(before * 2, PackPricing.PriceFor(pack, ctx),
                "a pack is priced from the cards, not from a number someone typed");
        }

        [Test]
        public void Price_RespondsToKeepModeAndMultipliersAndMarkup()
        {
            var ctx = Setup();
            int keepAny = PackPricing.PriceFor(Pack(Slot(Rarity.Common)), ctx);
            int auto = PackPricing.PriceFor(Pack(Slot(Rarity.Common, KeepMode.Auto)), ctx);
            Assert.Greater(auto, keepAny, "you keep all of an Auto slot, so it is worth more");

            var doubled = Pack(Slot(Rarity.Common, mult: 2f));
            Assert.AreEqual(keepAny * 2, PackPricing.PriceFor(doubled, ctx));

            var marked = Pack(Slot(Rarity.Common));
            marked.Markup = 2f;
            Assert.AreEqual(keepAny * 2, PackPricing.PriceFor(marked, ctx));
        }

        [Test]
        public void Price_PinnedByAnOverride_IgnoresTheModel()
        {
            var ctx = Setup();
            var pack = Pack(Slot(Rarity.Epic));
            pack.PriceOverride = 0;
            Assert.AreEqual(0, PackPricing.PriceFor(pack, ctx),
                "the free pack stays free however valuable its contents are");
        }

        [Test]
        public void Price_IsPerHero_WhenASlotUsesTheHeroPool()
        {
            // A second hero with no Mage cards at all: the same in-class slot is
            // worth nothing to them, and the price has to say so.
            var ctx = Setup();
            var heroes = new HeroDatabase();
            heroes.Register(new HeroDefinition
            {
                HeroId = Hero, DisplayName = Hero,
                Archetypes = new List<Archetype> { Archetype.Mage },
            });
            heroes.Register(new HeroDefinition
            {
                HeroId = "tank_hero", DisplayName = "tank_hero",
                Archetypes = new List<Archetype> { Archetype.Tank },
            });
            HeroRuntime.Configure(heroes);

            var poor = new Player(1)
            {
                HeroId = "tank_hero",
                Archetypes = new List<Archetype> { Archetype.Tank },
            };
            var poorCtx = new PackContext(ctx.State, poor);

            var pack = Pack(Slot(Rarity.Common));
            Assert.Greater(PackPricing.PriceFor(pack, ctx), 0);
            Assert.AreEqual(0, PackPricing.PriceFor(pack, poorCtx),
                "a hero who can pull nothing from this slot is not charged for it");
        }

        [Test]
        public void Explain_NamesTheSlotThatMatchesNothing()
        {
            var ctx = Setup();
            var pack = Pack(Slot(Rarity.Common),
                            new PackSlot { Filter = new CardFilter { TribesAll = { "nope" } } });
            var rows = PackPricing.Explain(pack, ctx);
            Assert.AreEqual(2, rows.Count);
            Assert.IsNull(rows[0].Problem);
            Assert.IsNotNull(rows[1].Problem, "a dead filter must be called out");
            Assert.AreEqual(0, rows[1].MatchCount);
        }
    }
}
