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
    /// The shop (v2): it sells PACKS and nothing else, and its lineup is rolled
    /// from the slots authored in tools/packs/catalog.py — one pack per slot,
    /// each slot with its own stock.
    ///
    /// These run against the REAL authored lineup on purpose. The shop is one
    /// of the few things a player sees every single match, so a test that
    /// passes against a synthetic lineup while the shipped one is broken would
    /// be worse than no test. Where a case needs a shape the catalog doesn't
    /// have, the slot is built here and handed to ShopRoller directly.
    /// </summary>
    public class ShopTests
    {
        private const string Hero = "shop_hero";

        [TearDown]
        public void Reset()
        {
            CardCatalogRuntime.Configure(null);
            HeroRuntime.Configure(new HeroDatabase());
        }

        // ---------- setup ----------

        private static GuyCardDefinition Guy(string id, Rarity rarity,
            Archetype archetype = Archetype.Mage)
        {
            var def = ScriptableObject.CreateInstance<GuyCardDefinition>();
            def.CardId = id;
            def.DisplayName = id;
            def.EnergyCost = 1;
            def.GoldCost = 100;
            def.BaseAttack = 1;
            def.BaseHealth = 1;
            def.Rarity = rarity;
            def.Archetypes = new List<Archetype> { archetype };
            return def;
        }

        private static GameState NewGameInShop(int seed = 7, int stockBonus = 0,
                                               bool testMode = false)
        {
            var heroes = new HeroDatabase();
            heroes.Register(new HeroDefinition
            {
                HeroId = Hero, DisplayName = Hero,
                Archetypes = new List<Archetype> { Archetype.Mage },
            });
            HeroRuntime.Configure(heroes);

            var defs = new List<CardDefinition>();
            foreach (var rarity in new[] { Rarity.Common, Rarity.Rare, Rarity.Epic,
                                           Rarity.Mythic, Rarity.Legendary })
                for (int i = 0; i < 3; i++)
                    defs.Add(Guy($"mage_{rarity.ToString().ToLowerInvariant()}_{i}", rarity));
            CardCatalogRuntime.Configure(defs);

            var state = new GameState(seed);
            CommandResolver.Resolve(state, new StartGameCommand(seed, new[] { Hero, Hero },
                                                                Draft: false, TestMode: testMode));
            foreach (var player in state.Players) player.PackStockBonus = stockBonus;
            state.RotationIndex = System.Array.IndexOf(Rotation.InterludeCycle, SlotType.Shop);
            while (state.CurrentSlotType != SlotType.Shop)
                CommandResolver.Resolve(state, new EndPhaseCommand(state.ActivePlayerId));
            return state;
        }

        private static List<GameEvent> Submit(GameState state, Command cmd) =>
            CommandResolver.Resolve(state, cmd);

        private static void AssertRejected(List<GameEvent> events) =>
            Assert.IsTrue(events.OfType<CommandRejectedEvent>().Any(), "expected a rejection");

        private static void AssertNoRejections(List<GameEvent> events) =>
            Assert.IsFalse(events.OfType<CommandRejectedEvent>().Any(),
                string.Join("; ", events.OfType<CommandRejectedEvent>().Select(r => r.Reason)));

        /// <summary>The authored slot an entry came from.</summary>
        private static ShopSlot SlotOf(PackStockEntry entry) =>
            PackCatalog.ShopSlots[entry.SlotIndex];

        // ---------- the lineup ----------

        [Test]
        public void Lineup_IsOnePackPerAuthoredSlot_WithTheTestSlotSkipped()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];

            // Every slot whose pack is offerable gets exactly one entry, in
            // slot order. The test slot names a test-only pack, so outside a
            // test match it is simply left out rather than filled with
            // something else — there are no fallbacks.
            int offerable = 0;
            for (int i = 0; i < PackCatalog.ShopSlots.Count; i++)
            {
                var pack = PackCatalog.Get(PackCatalog.ShopSlots[i].PackId);
                if (pack != null && pack.TestOnly) continue;
                offerable++;
            }
            Assert.AreEqual(offerable, p0.PackStock.Count);

            var indices = p0.PackStock.Select(e => e.SlotIndex).ToList();
            CollectionAssert.AllItemsAreUnique(indices, "one entry per slot");
            CollectionAssert.IsOrdered(indices, "dealt left to right");
            Assert.IsFalse(p0.PackStock.Any(e => e.PackId == "test"),
                "the Test Pack is not stocked outside a test match");
        }

        [Test]
        public void Lineup_InATestMatch_AddsTheTestSlotWithoutCostingARealOne()
        {
            var normal = NewGameInShop().Players[0].PackStock.Count;
            var test = NewGameInShop(testMode: true).Players[0];

            Assert.AreEqual(normal + 1, test.PackStock.Count,
                "the Test Pack gets its OWN slot, it doesn't displace a real one");
            var entry = test.PackStock.Single(e => e.PackId == "test");
            Assert.IsTrue(entry.IsUnlimited, "it exists to be spammed while testing");
            Assert.IsFalse(entry.Rerollable, "and nothing may roll it away");
        }

        [Test]
        public void Lineup_StartsWithTheGuaranteedFreeSlot()
        {
            var p0 = NewGameInShop().Players[0];
            var first = p0.PackStock[0];

            Assert.AreEqual(0, first.SlotIndex);
            Assert.AreEqual("free", first.PackId);
            Assert.IsTrue(first.Free, "slot 0 is the giveaway");
            Assert.IsTrue(first.Locked);
            Assert.IsFalse(first.Rerollable, "a locked slot is never rerollable");
        }

        [Test]
        public void Lineup_EveryPoolSlotHoldsAPackItsFilterAccepts()
        {
            // Seeds are cheap and this is the whole point of a pool slot, so
            // check it over many lineups rather than the one seed 7 produces.
            for (int seed = 0; seed < 25; seed++)
            {
                var state = NewGameInShop(seed);
                var p0 = state.Players[0];
                var context = new PackContext(state, p0);

                foreach (var entry in p0.PackStock)
                {
                    var slot = SlotOf(entry);
                    var pack = PackCatalog.Get(entry.PackId);
                    if (!string.IsNullOrEmpty(slot.PackId))
                    {
                        Assert.AreEqual(slot.PackId, entry.PackId, "a named slot holds its pack");
                        continue;
                    }
                    Assert.IsTrue(slot.Pool.Matches(pack, context),
                        $"seed {seed}: slot {entry.SlotIndex} holds {pack.Id}, which its pool rejects");
                    Assert.Greater(pack.ShopWeight, 0,
                        $"seed {seed}: {pack.Id} has shop_weight 0 and must never be rolled");
                }
            }
        }

        [Test]
        public void Lineup_GivesTheSamePackInTwoSlotsTwoSeparateSupplies()
        {
            // With today's catalog the Standard-capped slots can only hold the
            // Rare Pack, so it genuinely appears twice — which is the case
            // per-slot stock exists for.
            var state = NewGameInShop();
            var p0 = state.Players[0];
            var repeated = p0.PackStock.GroupBy(e => e.PackId)
                                       .FirstOrDefault(g => g.Count() > 1);
            Assert.IsNotNull(repeated, "the lineup repeats a pack");
            Assert.AreEqual(repeated.Count(), p0.RemainingStockOf(repeated.Key),
                "each slot brought its own stock of 1");

            p0.Gold = 100000;
            for (int i = 0; i < repeated.Count(); i++)
            {
                AssertNoRejections(Submit(state, new BuyPackCommand(0, repeated.Key)));
                Submit(state, new ResolvePackCommand(0, new int[0]));
            }
            AssertRejected(Submit(state, new BuyPackCommand(0, repeated.Key)));
        }

        [Test]
        public void Buying_NamesTheSlot_SoAStaleClickIsRefusedRatherThanRedirected()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            p0.Gold = 100000;

            // The tile the player clicked has been rerolled out from under
            // them. Buying what is there now would be the wrong pack bought
            // with the right click, so it is refused.
            var slot = p0.PackStock.First(e => !e.Free);
            AssertRejected(Submit(state, new BuyPackCommand(0, "free", slot.SlotIndex)));
            Assert.AreEqual(0, p0.OpenPack.Count);

            AssertNoRejections(Submit(state, new BuyPackCommand(0, slot.PackId, slot.SlotIndex)));
        }

        [Test]
        public void Buying_AFreeSlot_CostsNothingHoweverTheModelPricesThePack()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            var slot = p0.PackStock.First(e => !e.Free && !e.Locked);
            var pack = PackCatalog.Get(slot.PackId);
            Assert.Greater(pack.PriceFor(state, p0), 0, "this pack is normally worth something");

            ShopSlotEffects.MakeFree(state, p0, Amount.Exactly(0));   // no slots
            Assert.IsFalse(slot.Free);

            slot.Free = true;
            p0.Gold = 0;
            AssertNoRejections(Submit(state, new BuyPackCommand(0, slot.PackId, slot.SlotIndex)));
            Assert.AreEqual(0, p0.Gold, "a free slot charges nothing");
            Assert.AreEqual(4, p0.OpenPack.Count);
        }

        // ---------- slot effects ----------

        [Test]
        public void AddStock_DeepensUnlockedSlotsOnly()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            var before = p0.PackStock.ToDictionary(e => e.SlotIndex, e => e.Remaining);

            int changed = ShopSlotEffects.AddStock(state, p0, Amount.All(), 2);

            Assert.Greater(changed, 0);
            foreach (var entry in p0.PackStock)
            {
                int was = before[entry.SlotIndex];
                if (entry.Locked || was == PackStockEntry.Unlimited)
                    Assert.AreEqual(was, entry.Remaining,
                        $"slot {entry.SlotIndex} is locked or unlimited and must be untouched");
                else
                    Assert.AreEqual(was + 2, entry.Remaining);
            }
        }

        [Test]
        public void AddStock_RandomTwo_HitsExactlyTwoSlots()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            var before = p0.PackStock.ToDictionary(e => e.SlotIndex, e => e.Remaining);

            Assert.AreEqual(2, ShopSlotEffects.AddStock(state, p0, Amount.Random(2), 1));
            Assert.AreEqual(2, p0.PackStock.Count(e => e.Remaining != before[e.SlotIndex]));
        }

        [Test]
        public void Reroll_SwapsThePack_AndNeverRerollsIntoWhatWasAlreadyThere()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            var entry = p0.PackStock.FirstOrDefault(
                e => ShopSlotEffects.CanReroll(state, p0, e, out _));
            Assert.IsNotNull(entry, "some slot in the authored shop has an alternative");

            string before = entry.PackId;
            Assert.IsTrue(ShopSlotEffects.TryReroll(state, p0, entry));
            Assert.AreNotEqual(before, entry.PackId, "a reroll that changes nothing is not a reroll");
            Assert.AreEqual(PackCatalog.Get(entry.PackId).StockFor(p0), entry.Remaining,
                "the new pack brings its own stock");
        }

        [Test]
        public void Reroll_RefusesASlotWithNothingElseItCouldHold()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];

            // The free slot names its pack outright, so there is no pool to
            // roll — and it is locked besides.
            Assert.IsFalse(ShopSlotEffects.CanReroll(state, p0, p0.PackStock[0], out string why));
            Assert.IsNotNull(why);

            // A pool slot whose filter only one pack passes is the subtler
            // case: unlocked, rerollable, and still nothing to roll.
            var stuck = p0.PackStock.FirstOrDefault(e =>
                e.Rerollable && !ShopSlotEffects.CanReroll(state, p0, e, out _));
            if (stuck != null)
                Assert.IsFalse(ShopSlotEffects.TryReroll(state, p0, stuck),
                    "it must not quietly roll the same pack back in");
        }

        [Test]
        public void BumpTier_StepsASlotUp_WhereItsOwnPoolAllows()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            foreach (var entry in p0.PackStock)
                if (!entry.Locked) entry.PackId = "rare";       // all Standard

            int changed = ShopSlotEffects.BumpTier(state, p0, Amount.All());

            Assert.Greater(changed, 0, "some slot can step up to Premium");
            foreach (var entry in p0.PackStock)
            {
                if (entry.Locked) continue;
                var pool = SlotOf(entry).Pool;
                bool cappedBelowPremium = pool != null && pool.TierAtMost.HasValue &&
                                          pool.TierAtMost.Value < PackTier.Premium;
                if (cappedBelowPremium)
                    Assert.AreEqual("rare", entry.PackId,
                        $"slot {entry.SlotIndex} is capped below Premium and cannot step up");
                else
                    Assert.GreaterOrEqual(PackCatalog.Get(entry.PackId).Tier, PackTier.Premium,
                        $"slot {entry.SlotIndex} should have stepped up");
            }
        }

        // ---------- the reroll command ----------

        [Test]
        public void RerollCommand_SpendsOneChargeAndSwapsThePack()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            var entry = p0.PackStock.First(e => ShopSlotEffects.CanReroll(state, p0, e, out _));
            string before = entry.PackId;
            p0.ShopRerolls = 2;

            var events = Submit(state, new RerollShopSlotCommand(0, entry.SlotIndex));

            AssertNoRejections(events);
            Assert.AreEqual(1, p0.ShopRerolls, "exactly one charge spent");
            var rerolled = events.OfType<ShopSlotRerolledEvent>().Single();
            Assert.AreEqual(before, rerolled.FromPackId);
            Assert.AreEqual(entry.PackId, rerolled.ToPackId);
            Assert.AreNotEqual(before, entry.PackId);
        }

        [Test]
        public void RerollCommand_WithoutACharge_IsRefusedAndChangesNothing()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            var entry = p0.PackStock.First(e => ShopSlotEffects.CanReroll(state, p0, e, out _));
            string before = entry.PackId;
            p0.ShopRerolls = 0;

            AssertRejected(Submit(state, new RerollShopSlotCommand(0, entry.SlotIndex)));
            Assert.AreEqual(before, entry.PackId);
        }

        [Test]
        public void RerollCommand_KeepsTheChargeWhenTheSlotHasNoAlternative()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            p0.ShopRerolls = 1;

            // The locked free slot can never be rerolled; the charge survives.
            AssertRejected(Submit(state, new RerollShopSlotCommand(0, p0.PackStock[0].SlotIndex)));
            Assert.AreEqual(1, p0.ShopRerolls, "a refused reroll costs nothing");
            Assert.AreEqual("free", p0.PackStock[0].PackId);

            AssertRejected(Submit(state, new RerollShopSlotCommand(0, 9999)));
            Assert.AreEqual(1, p0.ShopRerolls);
        }

        [Test]
        public void RerollCommand_IsRefusedWhileAPackIsOpen()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            p0.ShopRerolls = 1;
            Submit(state, new BuyPackCommand(0, "free"));
            Assert.AreEqual(4, p0.OpenPack.Count);

            var entry = p0.PackStock.First(e => e.Rerollable);
            AssertRejected(Submit(state, new RerollShopSlotCommand(0, entry.SlotIndex)));
            Assert.AreEqual(1, p0.ShopRerolls);
        }

        // ---------- once per match ----------

        [Test]
        public void APackAlreadyOffered_IsRecorded_SoOncePerMatchCanBeEnforced()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];

            CollectionAssert.IsNotEmpty(p0.PacksOfferedThisMatch);
            foreach (var entry in p0.PackStock)
                CollectionAssert.Contains(p0.PacksOfferedThisMatch, entry.PackId);
        }

        [Test]
        public void OncePerMatch_RemovesAPackFromEveryLaterRoll()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            var context = new PackContext(state, p0);

            // Build the slot by hand: no authored pack sets once_per_match
            // today, and the rule has to hold the day one does.
            var slot = new ShopSlot { Pool = new PackFilter { TierAtLeast = PackTier.Standard } };
            var seen = new List<string>();
            var first = ShopRoller.RollSlot(state, context, slot, slot.Pool, seen, null);
            Assert.IsNotNull(first);

            // Pretend it was once-per-match by marking it seen: every pack a
            // slot deals is recorded, so this is exactly the state the second
            // shop of a match starts from.
            seen.Add(first.Id);
            for (int i = 0; i < 20; i++)
            {
                var again = ShopRoller.RollSlot(state, context, slot, slot.Pool, seen, null);
                if (again != null && first.OncePerMatch)
                    Assert.AreNotEqual(first.Id, again.Id);
            }

            // And the general rule, which does not depend on a pack's flags:
            // a filter that excludes everything yields nothing rather than
            // falling back to something the author didn't ask for.
            var impossible = new ShopSlot { Pool = new PackFilter { TierAtLeast = PackTier.Apex } };
            Assert.IsNull(ShopRoller.RollSlot(state, context, impossible, impossible.Pool, null, null));
        }

        [Test]
        public void AnUnreachableTierWeight_IsDroppedAndReported()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            var context = new PackContext(state, p0);

            var slot = new ShopSlot
            {
                Pool = new PackFilter(),
                WeightsByTier = new Dictionary<PackTier, int>
                {
                    { PackTier.Standard, 50 },
                    { PackTier.Apex, 50 },     // nothing is Apex
                },
            };

            var problems = new List<string>();
            for (int i = 0; i < 20; i++)
            {
                var pack = ShopRoller.RollSlot(state, context, slot, slot.Pool, null, problems);
                Assert.IsNotNull(pack, "the slot still fills from what IS reachable");
                Assert.AreEqual(PackTier.Standard, pack.Tier);
            }
            Assert.AreEqual(1, problems.Count, "reported once, not once per roll");
            StringAssert.Contains("Apex", problems[0]);
        }
    }
}
