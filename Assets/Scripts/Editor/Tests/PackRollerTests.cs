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
    /// PackRoller: the slot/filter engine behind packs v2. These build packs in
    /// code rather than going through PackCatalog, so they test the machinery
    /// itself and stay valid when the authored packs change.
    ///
    /// Design rules being pinned here (docs/MAKING_PACKS.md):
    ///   - no fallback chains; an unreachable rarity weight is dropped and
    ///     reported, and a slot matching nothing comes back empty and reported
    ///   - no duplicates within a pack unless asked
    ///   - linked slots roll once and share the card
    ///   - everything rolls through GameState.Rng
    /// </summary>
    public class PackRollerTests
    {
        private const string Hero = "roller_hero";

        [TearDown]
        public void Reset()
        {
            CardCatalogRuntime.Configure(null);
            HeroRuntime.Configure(new HeroDatabase());
        }

        // ---------- setup ----------

        private static GuyCardDefinition Guy(string id, Rarity rarity,
            Archetype archetype = Archetype.Mage, int energy = 1,
            string tribe = null, params string[] tags)
        {
            var def = ScriptableObject.CreateInstance<GuyCardDefinition>();
            def.CardId = id;
            def.DisplayName = id;
            def.EnergyCost = energy;
            def.BaseAttack = 1;
            def.BaseHealth = 1;
            def.Rarity = rarity;
            def.Archetypes = new List<Archetype> { archetype };
            def.Tribes = tribe == null ? new List<string>() : new List<string> { tribe };
            def.Tags = new List<string>(tags);
            return def;
        }

        /// A Mage/Healer hero and a catalog with something of every shape the
        /// filters care about.
        private static GameState NewState(int seed = 7)
        {
            var heroes = new HeroDatabase();
            heroes.Register(new HeroDefinition
            {
                HeroId = Hero,
                DisplayName = Hero,
                Archetypes = new List<Archetype> { Archetype.Mage, Archetype.Healer },
            });
            HeroRuntime.Configure(heroes);

            var defs = new List<CardDefinition>();
            for (int i = 0; i < 4; i++) defs.Add(Guy($"mage_common_{i}", Rarity.Common));
            for (int i = 0; i < 4; i++) defs.Add(Guy($"mage_rare_{i}", Rarity.Rare));
            for (int i = 0; i < 2; i++) defs.Add(Guy($"mage_epic_{i}", Rarity.Epic));
            defs.Add(Guy("mage_dragon_rare", Rarity.Rare, tribe: "dragon"));
            defs.Add(Guy("mage_big", Rarity.Rare, energy: 5));
            defs.Add(Guy("tank_common_0", Rarity.Common, Archetype.Tank));
            defs.Add(Guy("a_token", Rarity.Rare, Archetype.Colorless, tags: CardDefinition.TokenTag));
            CardCatalogRuntime.Configure(defs);

            var state = new GameState(seed);
            foreach (var player in state.Players)
            {
                player.HeroId = Hero;
                // HandleStartGame normally copies these off the hero. Without
                // them every hero_pool filter matches NOTHING, which makes
                // "never rolled an off-class card" pass by rolling no cards at
                // all - so set them here rather than silently testing nothing.
                player.Archetypes = new List<Archetype> { Archetype.Mage, Archetype.Healer };
            }
            return state;
        }

        private static PackDefinition PackOf(params PackSlot[] slots)
            => new PackDefinition { Id = "t", DisplayName = "T", Slots = slots.ToList() };

        private static PackSlot InClass(Dictionary<Rarity, int> weights = null)
            => new PackSlot { Filter = new CardFilter { HeroPool = true }, Weights = weights };

        private static List<string> Ids(RolledPack rolled)
            => rolled.AllCards().Select(c => c.CardId).ToList();

        // ---------- filters ----------

        [Test]
        public void HeroPool_NeverRollsAnOffClassCard()
        {
            var state = NewState();
            var pack = PackOf(InClass(), InClass(), InClass());
            for (int i = 0; i < 40; i++)
            {
                var ids = Ids(PackRoller.Roll(state, state.Players[0], pack));
                // Without this an empty pool would satisfy the loop below by
                // rolling nothing at all.
                Assert.AreEqual(3, ids.Count, "the pack must actually be full");
                foreach (string id in ids)
                    Assert.IsTrue(id.StartsWith("mage_"), $"rolled off-class '{id}'");
            }
        }

        [Test]
        public void Tokens_AreExcludedUnlessAsked()
        {
            var state = NewState();
            var open = PackOf(new PackSlot());        // no filter at all
            for (int i = 0; i < 40; i++)
                CollectionAssert.DoesNotContain(Ids(PackRoller.Roll(state, state.Players[0], open)), "a_token");

            var wantsTokens = PackOf(new PackSlot
            {
                Filter = new CardFilter { AllowTokens = true, CardIds = { "a_token" } },
            });
            CollectionAssert.Contains(Ids(PackRoller.Roll(state, state.Players[0], wantsTokens)), "a_token");
        }

        [Test]
        public void Filters_NarrowByTribeEnergyAndRarity()
        {
            var state = NewState();

            var dragons = PackOf(new PackSlot { Filter = new CardFilter { TribesAny = { "dragon" } } });
            Assert.AreEqual(new[] { "mage_dragon_rare" }, Ids(PackRoller.Roll(state, state.Players[0], dragons)));

            var cheap = PackOf(new PackSlot { Filter = new CardFilter { EnergyMax = 1, HeroPool = true } });
            for (int i = 0; i < 20; i++)
            {
                var ids = Ids(PackRoller.Roll(state, state.Players[0], cheap));
                Assert.AreEqual(1, ids.Count, "a cheap in-class card exists, so the slot must fill");
                CollectionAssert.DoesNotContain(ids, "mage_big");
            }

            var epics = PackOf(new PackSlot { Filter = new CardFilter { RarityAtLeast = Rarity.Epic } });
            for (int i = 0; i < 20; i++)
                foreach (string id in Ids(PackRoller.Roll(state, state.Players[0], epics)))
                    Assert.IsTrue(id.StartsWith("mage_epic_"), $"'{id}' is below Epic");
        }

        [Test]
        public void OnlyInDeck_AndAllowInDeck_ReadThePlayersDeck()
        {
            var state = NewState();
            var player = state.Players[0];
            player.Deck.Clear();
            Assert.IsTrue(CardFactory.TryCreate(state,
                CardCatalogRuntime.Pool.First(d => d.CardId == "mage_rare_0"), player.Id,
                out var owned, out _));
            player.Deck.Add(owned);

            var onlyOwned = PackOf(new PackSlot { Filter = new CardFilter { OnlyInDeck = true } });
            Assert.AreEqual(new[] { "mage_rare_0" }, Ids(PackRoller.Roll(state, player, onlyOwned)));

            var notOwned = PackOf(new PackSlot { Filter = new CardFilter { AllowInDeck = false } });
            for (int i = 0; i < 30; i++)
                CollectionAssert.DoesNotContain(Ids(PackRoller.Roll(state, player, notOwned)), "mage_rare_0");
        }

        // ---------- no fallbacks ----------

        [Test]
        public void UnreachableRarityWeight_IsDroppedAndReported()
        {
            var state = NewState();
            // Nothing Legendary exists at all, so that weight can never pay out.
            var pack = PackOf(InClass(new Dictionary<Rarity, int>
                { { Rarity.Common, 50 }, { Rarity.Legendary, 50 } }));

            var rolled = PackRoller.Roll(state, state.Players[0], pack);
            Assert.AreEqual(1, rolled.AllCards().Count, "the slot is still filled");
            Assert.IsTrue(rolled.Problems.Any(p => p.Contains("Legendary")),
                "the unreachable weight is reported");
        }

        [Test]
        public void SlotMatchingNothing_ComesBackEmpty_AndIsReported()
        {
            var state = NewState();
            var pack = PackOf(
                InClass(),
                new PackSlot { Filter = new CardFilter { TribesAll = { "nonexistent" } } });

            var rolled = PackRoller.Roll(state, state.Players[0], pack);
            Assert.AreEqual(1, rolled.AllCards().Count, "the good slot still delivers");
            Assert.AreEqual(0, rolled.Slots[1].Cards.Count, "the dead slot yields nothing");
            Assert.IsTrue(rolled.Problems.Any(p => p.Contains("matched no cards")));
        }

        // ---------- duplicates and links ----------

        [Test]
        public void Duplicates_AreOffByDefault_AndOptIn()
        {
            var state = NewState();
            // Two Epics exist, so three no-duplicate Epic slots can only fill two.
            var epic = new PackSlot { Filter = new CardFilter { RarityExact = Rarity.Epic } };
            var strict = PackOf(epic, epic, epic);
            var ids = Ids(PackRoller.Roll(state, state.Players[0], strict));
            Assert.AreEqual(2, ids.Count, "only two distinct Epics exist");
            CollectionAssert.AllItemsAreUnique(ids);

            var loose = new PackDefinition
            {
                Id = "t2", DisplayName = "T2", AllowDuplicates = true,
                Slots = { epic, epic, epic },
            };
            Assert.AreEqual(3, Ids(PackRoller.Roll(state, state.Players[0], loose)).Count);
        }

        [Test]
        public void LinkedSlots_RollOnce_AndShareTheCard()
        {
            var state = NewState();
            var linked = new PackSlot
            {
                Filter = new CardFilter { HeroPool = true },
                Link = "pair",
            };
            var pack = PackOf(linked, linked, InClass());

            for (int i = 0; i < 20; i++)
            {
                var rolled = PackRoller.Roll(state, state.Players[0], pack);
                Assert.AreEqual(rolled.Slots[0].Cards[0].CardId, rolled.Slots[1].Cards[0].CardId,
                    "linked slots show the same card");
                Assert.AreEqual(3, rolled.AllCards().Count);
            }
        }

        // ---------- keep modes ----------

        [Test]
        public void PickOneOf_DealsThatManyCandidates()
        {
            var state = NewState();
            var pack = PackOf(new PackSlot
            {
                Filter = new CardFilter { HeroPool = true },
                Keep = KeepMode.PickOne,
                KeepCount = 3,
            });
            Assert.AreEqual(3, pack.CardCount, "the pack shows three cards for one slot");
            var rolled = PackRoller.Roll(state, state.Players[0], pack);
            Assert.AreEqual(3, rolled.Slots[0].Cards.Count);
            CollectionAssert.AllItemsAreUnique(Ids(rolled));
        }

        // ---------- transmutes ----------

        [Test]
        public void SlotTransmute_AtCertainty_SwapsTheSlot()
        {
            var state = NewState();
            var pack = PackOf(new PackSlot
            {
                Filter = new CardFilter { HeroPool = true },
                Transmutes =
                {
                    new SlotTransmute
                    {
                        ChanceBp = 10000,   // certain, so the test has no flake in it
                        Into = new PackSlot { Filter = new CardFilter { RarityExact = Rarity.Epic } },
                    },
                },
            });

            for (int i = 0; i < 20; i++)
                foreach (string id in Ids(PackRoller.Roll(state, state.Players[0], pack)))
                    Assert.IsTrue(id.StartsWith("mage_epic_"), $"'{id}' is not from the transmuted slot");
        }

        [Test]
        public void NeverTransmutes_AtZeroChance()
        {
            var state = NewState();
            var pack = PackOf(new PackSlot
            {
                Filter = new CardFilter { RarityExact = Rarity.Common, HeroPool = true },
                Transmutes =
                {
                    new SlotTransmute
                    {
                        ChanceBp = 0,
                        Into = new PackSlot { Filter = new CardFilter { RarityExact = Rarity.Epic } },
                    },
                },
            });

            for (int i = 0; i < 20; i++)
            {
                var ids = Ids(PackRoller.Roll(state, state.Players[0], pack));
                Assert.AreEqual(1, ids.Count, "the slot must fill");
                foreach (string id in ids)
                    Assert.IsTrue(id.StartsWith("mage_common_"), $"'{id}' transmuted when it should not");
            }
        }

        // ---------- determinism ----------

        [Test]
        public void SameSeed_RollsTheSamePack()
        {
            var pack = PackOf(InClass(), InClass(), InClass(), InClass());

            var a = NewState(1234);
            var b = NewState(1234);
            var first = Ids(PackRoller.Roll(a, a.Players[0], pack));
            Assert.AreEqual(4, first.Count, "two empty packs would match trivially");
            Assert.AreEqual(first, Ids(PackRoller.Roll(b, b.Players[0], pack)),
                            "pack rolling must come only from GameState.Rng");
        }
    }
}
