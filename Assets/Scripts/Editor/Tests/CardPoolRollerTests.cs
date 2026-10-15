using System.Collections.Generic;
using NUnit.Framework;
using Game.Cards;
using Game.Core.Server;
using Game.Core.State;
using Game.Core.Util;
using UnityEngine;

namespace Game.Core.Tests
{
    /// <summary>
    /// The shop and the (eventual) keep-4-cut-4 draft both roll cards through
    /// CardPoolRoller: pool first, then rarity, then a random match — re-rolling
    /// both on an empty combo. These cover the classification, the reroll, and
    /// that the pool split lands roughly where the knobs say it should.
    /// </summary>
    public class CardPoolRollerTests
    {
        const string Hero = "mage_hero";

        private static GuyCardDefinition Guy(string id, Rarity rarity, Archetype[] arch, string[] heroes)
        {
            var def = ScriptableObject.CreateInstance<GuyCardDefinition>();
            def.CardId = id;
            def.Rarity = rarity;
            def.EnergyCost = 1;
            def.GoldCost = 10;
            def.BaseAttack = 1;
            def.BaseHealth = 1;
            if (arch != null) def.Archetypes = new List<Archetype>(arch);
            if (heroes != null) def.Heroes = new List<string>(heroes);
            return def;
        }

        /// A Mage hero player, matching how CommandResolver snapshots hero class
        /// onto the player at StartGame.
        private static Player MageHeroPlayer()
        {
            var player = new Player(0) { HeroId = Hero };
            player.Archetypes.Add(Archetype.Mage);
            return player;
        }

        /// A hero with two archetypes, for the exact-match archetype rule.
        private static Player TwoClassHeroPlayer()
        {
            var player = new Player(0) { HeroId = "duo_hero" };
            player.Archetypes.Add(Archetype.Mage);
            player.Archetypes.Add(Archetype.Tank);
            return player;
        }

        // ---------- classification ----------

        [Test]
        public void Classify_SignedToHero_IsCharacterPool()
        {
            var def = Guy("c", Rarity.Rare, new[] { Archetype.Tank }, new[] { Hero }); // off-class but signed
            Assert.AreEqual(CardPoolRoller.Pool.Character, CardPoolRoller.ClassifyForPlayer(def, MageHeroPlayer()));
        }

        [Test]
        public void Classify_SharedArchetype_IsArchetypePool()
        {
            var def = Guy("a", Rarity.Rare, new[] { Archetype.Mage }, null);
            Assert.AreEqual(CardPoolRoller.Pool.Archetype, CardPoolRoller.ClassifyForPlayer(def, MageHeroPlayer()));
        }

        [Test]
        public void Classify_NeutralOrColorlessCard_IsOfferedToEveryHero()
        {
            // No hero, no real archetype -> neutral: every hero can be offered it.
            var def = Guy("n", Rarity.Common, null, null);
            Assert.AreEqual(CardPoolRoller.Pool.Archetype, CardPoolRoller.ClassifyForPlayer(def, MageHeroPlayer()));
            Assert.AreEqual(CardPoolRoller.Pool.Archetype, CardPoolRoller.ClassifyForPlayer(def, TwoClassHeroPlayer()));
            // Colorless-only counts as "no class", so it's neutral too.
            var colorless = Guy("cl", Rarity.Common, new[] { Archetype.Colorless }, null);
            Assert.AreEqual(CardPoolRoller.Pool.Archetype, CardPoolRoller.ClassifyForPlayer(colorless, MageHeroPlayer()));
            // ...but never a token.
            var token = Guy("tk", Rarity.Common, new[] { Archetype.Colorless }, null);
            token.Tags = new List<string> { CardDefinition.TokenTag };
            Assert.IsNull(CardPoolRoller.ClassifyForPlayer(token, MageHeroPlayer()));
        }

        [Test]
        public void Classify_OffClassOrOtherHero_IsNotOfferable()
        {
            var offClass = Guy("t", Rarity.Rare, new[] { Archetype.Tank }, null);
            var otherHero = Guy("o", Rarity.Rare, new[] { Archetype.Mage }, new[] { "someone_else" });
            Assert.IsNull(CardPoolRoller.ClassifyForPlayer(offClass, MageHeroPlayer()), "off-class neutral-less card");
            // Signed to another hero -> exclusive to them, never offered here even
            // though it shares the Mage class.
            Assert.IsNull(CardPoolRoller.ClassifyForPlayer(otherHero, MageHeroPlayer()),
                "a card signed to another hero is off-limits");
        }

        [Test]
        public void Classify_SingleSharedArchetype_ExtraColorlessIgnored_IsArchetypePool()
        {
            // One real archetype the hero has, plus Colorless -> still a single match.
            var def = Guy("m", Rarity.Rare, new[] { Archetype.Mage, Archetype.Colorless }, null);
            Assert.AreEqual(CardPoolRoller.Pool.Archetype, CardPoolRoller.ClassifyForPlayer(def, MageHeroPlayer()));
        }

        [Test]
        public void Classify_SharedArchetypePlusOneHeroLacks_IsNotOfferable()
        {
            // Shares Mage, but also carries Tank which a Mage-only hero lacks -> off.
            var def = Guy("mt", Rarity.Rare, new[] { Archetype.Mage, Archetype.Tank }, null);
            Assert.IsNull(CardPoolRoller.ClassifyForPlayer(def, MageHeroPlayer()));
        }

        [Test]
        public void Classify_MultiArchetype_ExactMatch_IsArchetypePool()
        {
            // Exactly the two-class hero's archetype set -> offerable via exact match.
            var def = Guy("mt", Rarity.Rare, new[] { Archetype.Mage, Archetype.Tank }, null);
            Assert.AreEqual(CardPoolRoller.Pool.Archetype, CardPoolRoller.ClassifyForPlayer(def, TwoClassHeroPlayer()));
        }

        [Test]
        public void Classify_MultiArchetype_SupersetOfHero_IsNotOfferable()
        {
            // The two-class hero's archetypes plus one more -> not an exact match.
            var def = Guy("mth", Rarity.Rare, new[] { Archetype.Mage, Archetype.Tank, Archetype.Healer }, null);
            Assert.IsNull(CardPoolRoller.ClassifyForPlayer(def, TwoClassHeroPlayer()));
        }

        // ---------- rolling ----------

        [Test]
        public void RollOne_ReturnsNull_WhenCatalogEmptyOrNothingOfferable()
        {
            var rng = new GameRng(1);
            Assert.IsNull(CardPoolRoller.RollOne(rng, MageHeroPlayer(), new List<CardDefinition>()));

            var offClassOnly = new List<CardDefinition> { Guy("t", Rarity.Rare, new[] { Archetype.Tank }, null) };
            Assert.IsNull(CardPoolRoller.RollOne(rng, MageHeroPlayer(), offClassOnly),
                "a catalog of only off-class cards offers this hero nothing");
        }

        [Test]
        public void RollOne_NeverReturnsOffClassCards()
        {
            var catalog = new List<CardDefinition>
            {
                Guy("mage_0", Rarity.Rare, new[] { Archetype.Mage }, null),
                Guy("neutral_0", Rarity.Common, null, null),
                Guy("tank_0", Rarity.Rare, new[] { Archetype.Tank }, null),   // off-class
                Guy("tank_1", Rarity.Epic, new[] { Archetype.Tank }, null),   // off-class
            };
            var rng = new GameRng(7);
            var player = MageHeroPlayer();

            for (int i = 0; i < 500; i++)
            {
                var def = CardPoolRoller.RollOne(rng, player, catalog);
                Assert.IsNotNull(def);
                StringAssert.DoesNotStartWith("tank_", def.CardId, "off-class cards must never be rolled");
            }
        }

        [Test]
        public void RollOne_RerollsUntilItFindsCards_WhenTheEasyRaritiesAreEmpty()
        {
            // The only offerable cards sit in the least-likely rarity, so most
            // rarity rolls hit an empty combo. The reroll must still find them
            // every time rather than returning null.
            var catalog = new List<CardDefinition>
            {
                Guy("legend_0", Rarity.Legendary, new[] { Archetype.Mage }, null),
                Guy("legend_1", Rarity.Legendary, new[] { Archetype.Mage }, null),
            };
            var rng = new GameRng(3);
            var player = MageHeroPlayer();

            for (int i = 0; i < 300; i++)
            {
                var def = CardPoolRoller.RollOne(rng, player, catalog);
                Assert.IsNotNull(def, "reroll must reach the only (Archetype pool, Legendary) combo that has cards");
                StringAssert.StartsWith("legend_", def.CardId);
            }
        }

        [Test]
        public void RollOne_HonorsThePoolSplit_Roughly()
        {
            // Both pools stocked at Common rarity so the rarity die always has a
            // home; the pool the hit lands in is then an independent draw off the
            // Character/Archetype weights (50/30 -> ~62.5% / 37.5%). Seeded, so this
            // is deterministic, not flaky.
            var catalog = new List<CardDefinition>
            {
                Guy("char_0", Rarity.Common, null, new[] { Hero }),
                Guy("char_1", Rarity.Common, null, new[] { Hero }),
                Guy("arch_0", Rarity.Common, new[] { Archetype.Mage }, null),
                Guy("arch_1", Rarity.Common, new[] { Archetype.Mage }, null),
            };
            var rng = new GameRng(12345);
            var player = MageHeroPlayer();

            int character = 0, archetype = 0;
            const int n = 12000;
            for (int i = 0; i < n; i++)
            {
                var def = CardPoolRoller.RollOne(rng, player, catalog);
                if (def.CardId.StartsWith("char_")) character++;
                else archetype++;
            }

            Assert.AreEqual(0.625, character / (double)n, 0.05, "character pool ~62.5% of the two-pool split");
            Assert.AreEqual(0.375, archetype / (double)n, 0.05, "archetype pool ~37.5%");
        }
    }
}
