using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Game.Cards;
using Game.Core.Abilities;
using Game.Core.Augments;
using Game.Core.Packs;
using Game.Core.Server;
using Game.Core.State;
using UnityEngine;

namespace Game.Core.Tests
{
    /// <summary>
    /// The Lucky augment: better cards are X% more likely in every pack its owner
    /// opens, and the slot's lowest rarities pay for it (PackRoller.WeightsFor).
    /// </summary>
    public class LuckyTests
    {
        [SetUp]
        public void Configure()
        {
            var abilities = new AbilityDatabase();
            abilities.Register(new AbilityDefinition {
                AbilityId = "packluck", Trigger = AbilityTrigger.Passive,
                Effect = AbilityEffect.BoostPackOdds, Target = AbilityTarget.Owner });
            AbilityRuntime.Configure(abilities);

            var augments = new AugmentDatabase();
            augments.Register(new AugmentDefinition {
                AugmentId = "lucky", DisplayName = "Lucky", Description = "",
                Abilities = new List<AbilityRef> { new AbilityRef { Id = "packluck", X = 100 } } });
            // Not in the game: a second, weaker source of luck, to stack with it.
            augments.Register(new AugmentDefinition {
                AugmentId = "charm", DisplayName = "Charm", Description = "",
                Abilities = new List<AbilityRef> { new AbilityRef { Id = "packluck", X = 50 } } });
            AugmentCatalogRuntime.Configure(augments);
        }

        [TearDown]
        public void Reset()
        {
            CardCatalogRuntime.Configure(null);
            AugmentCatalogRuntime.Configure(null);
            AbilityRuntime.Configure(null);
        }

        private static Player LuckyPlayer()
        {
            var player = new Player(0);
            player.Augments.Add("lucky");
            return player;
        }

        private static PackSlot Slot(int common, int rare, int epic, int mythic, int legendary) => new PackSlot
        {
            Weights = new Dictionary<Rarity, int>
            {
                { Rarity.Common, common }, { Rarity.Rare, rare }, { Rarity.Epic, epic },
                { Rarity.Mythic, mythic }, { Rarity.Legendary, legendary },
            },
        };

        /// The odds in percent, Common to Legendary.
        private static float[] Odds(PackSlot slot, Player player)
        {
            var weights = PackRoller.WeightsFor(slot, player);
            float total = weights.Values.Sum();
            return new[] { Rarity.Common, Rarity.Rare, Rarity.Epic, Rarity.Mythic, Rarity.Legendary }
                .Select(r => weights.TryGetValue(r, out int w) ? w * 100f / total : 0f).ToArray();
        }

        private static void AssertOdds(float[] expected, PackSlot slot)
        {
            var got = Odds(slot, LuckyPlayer());
            for (int i = 0; i < expected.Length; i++)
                Assert.AreEqual(expected[i], got[i], 0.001f, $"rarity {i}: {string.Join("/", got)}");
        }

        [Test]
        public void Lucky_DoublesEveryBetterRarity_AndTheLowestPays() =>
            AssertOdds(new[] { 40f, 30f, 10f, 10f, 10f }, Slot(70, 15, 5, 5, 5));

        [Test]
        public void Lucky_OnceTheLowestIsUsedUp_TheNextLowestPays() =>
            // Legendary takes Common's 10, Mythic 20 of Rare's, and Epic gets the last 10 of it.
            AssertOdds(new[] { 0f, 0f, 40f, 40f, 20f }, Slot(10, 30, 30, 20, 10));

        [Test]
        public void Luck_StacksLinearly_OnTheBaseOdds()
        {
            var slot = Slot(80, 8, 4, 4, 4);
            var player = new Player(0);

            player.Augments.Add("lucky");
            Assert.AreEqual(8f, Odds(slot, player)[4], 0.001f, "+100% of 4");

            player.Augments.Add("charm");
            Assert.AreEqual(150, PackRoller.LuckOf(player));
            Assert.AreEqual(10f, Odds(slot, player)[4], 0.001f, "+150% of the base 4, not 8 x 1.5 = 12");

            player.Augments.Add("lucky");
            Assert.AreEqual(14f, Odds(slot, player)[4], 0.001f, "+250% of the base 4, not 4 x 2 x 1.5 x 2 = 24");
        }

        [Test]
        public void ShopOddsText_ShowsTheAdjustedOdds()
        {
            string Shown(Player player) => System.Text.RegularExpressions.Regex.Replace(
                Game.Client.View.ShopView.PackOddsText(PackCatalog.Get("legendary"), player), "<[^>]*>", "");

            Assert.AreEqual("4 cards  -  Rare 25%  Epic 50%  Mythic 18%  Legendary 7%", Shown(new Player(1)));
            Assert.AreEqual("4 cards  -  Epic 50%  Mythic 36%  Legendary 14%  (+100% luck)", Shown(LuckyPlayer()));
        }

        [Test]
        public void WithoutLucky_TheAuthoredWeightsAreUsedAsTheyAre()
        {
            var slot = Slot(70, 15, 5, 5, 5);
            Assert.AreSame(slot.Weights, PackRoller.WeightsFor(slot, new Player(1)));
        }

        [Test]
        public void Lucky_LeavesASlotWithoutOddsAlone() =>
            Assert.IsNull(PackRoller.WeightsFor(new PackSlot(), LuckyPlayer()));

        [Test]
        public void Lucky_NeverWritesToThePackItself()
        {
            var slot = Slot(70, 15, 5, 5, 5);
            PackRoller.WeightsFor(slot, LuckyPlayer());
            Assert.AreEqual(70, slot.Weights[Rarity.Common]);
            Assert.AreEqual(5, slot.Weights[Rarity.Legendary]);
        }

        [Test]
        public void Lucky_ShowsInRealPacks_ButNotInTheirPrice()
        {
            var cards = new List<CardDefinition>();
            foreach (Rarity rarity in System.Enum.GetValues(typeof(Rarity)))
                for (int i = 0; i < 6; i++)
                {
                    var guy = ScriptableObject.CreateInstance<GuyCardDefinition>();
                    guy.CardId = $"{rarity}_{i}";
                    guy.Rarity = rarity;
                    guy.GoldCost = 50 * ((int)rarity + 1);
                    guy.BaseAttack = guy.BaseHealth = 2;
                    cards.Add(guy);
                }
            CardCatalogRuntime.Configure(cards);

            var state = new GameState(7);
            var pack = PackCatalog.Get("legendary");
            int priceBefore = pack.PriceFor(state, state.Players[0]);

            int Legendaries(Player player)
            {
                int n = 0;
                for (int i = 0; i < 2000; i++)
                    n += PackRoller.Roll(state, player, pack).AllCards().Count(c => c.Rarity == Rarity.Legendary);
                return n;
            }
            int plain = Legendaries(state.Players[0]);
            state.Players[0].Augments.Add("lucky");
            int lucky = Legendaries(state.Players[0]);

            Assert.AreEqual(2f, lucky / (float)plain, 0.3f, $"{plain} -> {lucky}");
            Assert.AreEqual(priceBefore, pack.PriceFor(state, state.Players[0]), "luck isn't charged for");
        }
    }
}
