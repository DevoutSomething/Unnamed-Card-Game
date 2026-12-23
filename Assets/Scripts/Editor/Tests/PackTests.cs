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
    /// Shop card packs: buy one, it opens 4 cards from your classes, keep any of
    /// them (or none). The free pack is once per shop visit; paid packs repeat.
    /// </summary>
    public class PackTests
    {
        private const string Hero = "pack_hero";

        [TearDown]
        public void Reset()
        {
            CardCatalogRuntime.Configure(null);
            HeroRuntime.Configure(new HeroDatabase());
        }

        // ---------- setup ----------

        /// Gold per rarity, because packs are MODEL-PRICED: cards worth nothing
        /// make every pack free, and a test about charging would then pass by
        /// charging zero.
        private static int GoldFor(Rarity rarity) => rarity switch
        {
            Rarity.Common => 50,
            Rarity.Rare => 100,
            Rarity.Epic => 200,
            Rarity.Mythic => 400,
            Rarity.Legendary => 800,
            _ => 50,
        };

        private static GuyCardDefinition Guy(string id, Rarity rarity, Archetype archetype = Archetype.Mage)
        {
            var def = ScriptableObject.CreateInstance<GuyCardDefinition>();
            def.CardId = id;
            def.DisplayName = id;
            def.EnergyCost = 1;
            def.GoldCost = GoldFor(rarity);
            def.BaseAttack = 1;
            def.BaseHealth = 1;
            def.Rarity = rarity;
            def.Archetypes = new List<Archetype> { archetype };
            return def;
        }

        /// A Mage hero; Mage commons/rares/epics plus off-class Tank cards that
        /// a pack must never roll.
        /// <param name="stockBonus">Set on both players BEFORE the shop opens,
        /// since pack stock is dealt on shop entry.</param>
        /// <param name="testMode">Must be set through StartGameCommand, not poked
        /// onto the state afterwards, as a real match does it.</param>
        private static GameState NewGameInShop(int seed = 42, int stockBonus = 0,
                                               bool testMode = false)
        {
            var heroes = new HeroDatabase();
            heroes.Register(new HeroDefinition
            {
                HeroId = Hero, DisplayName = Hero,
                Archetypes = new List<Archetype> { Archetype.Mage, Archetype.Healer },
            });
            HeroRuntime.Configure(heroes);

            var defs = new List<CardDefinition>();
            for (int i = 0; i < 4; i++) defs.Add(Guy($"mage_common_{i}", Rarity.Common));
            for (int i = 0; i < 4; i++) defs.Add(Guy($"mage_rare_{i}", Rarity.Rare));
            for (int i = 0; i < 2; i++) defs.Add(Guy($"mage_epic_{i}", Rarity.Epic));
            for (int i = 0; i < 4; i++) defs.Add(Guy($"tank_{i}", Rarity.Rare, Archetype.Tank));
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

        /// Puts a pack on the shelf by hand, because the lineup is rolled: a
        /// test about buying the Rare Pack can't rely on the shop having one.
        private static void Shelve(Player player, string packId, int stock) =>
            player.PackStock.Add(new PackStockEntry { SlotIndex = 99, PackId = packId, Remaining = stock });

        private static List<GameEvent> Submit(GameState state, Command cmd) => CommandResolver.Resolve(state, cmd);

        private static void AssertRejected(List<GameEvent> events) =>
            Assert.IsTrue(events.OfType<CommandRejectedEvent>().Any(), "expected a rejection");

        private static void AssertNoRejections(List<GameEvent> events) =>
            Assert.IsFalse(events.OfType<CommandRejectedEvent>().Any(),
                string.Join("; ", events.OfType<CommandRejectedEvent>().Select(r => r.Reason)));

        // ---------- tests ----------

        [Test]
        public void FreePack_OpensFourClassCards_ForNoGold()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            int gold = p0.Gold;

            var events = Submit(state, new BuyPackCommand(0, PackCatalog.Get("free").Id));

            AssertNoRejections(events);
            Assert.AreEqual(gold, p0.Gold, "free");
            Assert.AreEqual(4, p0.OpenPack.Count, "4 cards shown");
            Assert.IsTrue(p0.OpenPack.All(c => c.DefinitionId.StartsWith("mage_")), "only your classes");
            Assert.AreEqual(PackCatalog.Get("free").Id, p0.OpenPackId);
            Assert.AreEqual(1, events.OfType<PackOpenedEvent>().Count());
        }

        [Test]
        public void FreePack_IsOncePerShopVisit()
        {
            var state = NewGameInShop();
            Submit(state, new BuyPackCommand(0, PackCatalog.Get("free").Id));
            Submit(state, new ResolvePackCommand(0, new int[0]));

            AssertRejected(Submit(state, new BuyPackCommand(0, PackCatalog.Get("free").Id)));
            Assert.AreEqual(0, state.Players[0].OpenPack.Count);
        }

        [Test]
        public void PackStockBonus_AddsStockToEveryLimitedSlot()
        {
            // A pack's Stock is what one shop slot starts with; anything that
            // raises the player's PackStockBonus (a spell, a guy, an augment,
            // a tag) stocks every limited slot deeper without the pack itself
            // changing. Unlimited slots ignore it.
            var state = NewGameInShop(stockBonus: 1);
            var p0 = state.Players[0];

            Assert.IsNotEmpty(p0.PackStock, "the shop dealt a lineup");
            foreach (var entry in p0.PackStock)
            {
                var pack = PackCatalog.Get(entry.PackId);
                if (pack.Stock == PackStockEntry.Unlimited)
                    Assert.IsTrue(entry.IsUnlimited,
                        $"{pack.Id}: an unlimited slot ignores the bonus");
                else
                    Assert.AreEqual(pack.Stock + 1, entry.Remaining,
                        $"{pack.Id}: the pack's own stock plus the bonus");
            }
            Assert.AreEqual(2, p0.RemainingStockOf("free"), "1 from the pack + 1 bonus");

            AssertNoRejections(Submit(state, new BuyPackCommand(0, PackCatalog.Get("free").Id)));
            Submit(state, new ResolvePackCommand(0, new int[0]));
            Assert.AreEqual(1, p0.RemainingStockOf("free"), "one taken");

            AssertNoRejections(Submit(state, new BuyPackCommand(0, PackCatalog.Get("free").Id)));
            Submit(state, new ResolvePackCommand(0, new int[0]));
            Assert.AreEqual(0, p0.RemainingStockOf("free"), "sold out");

            AssertRejected(Submit(state, new BuyPackCommand(0, PackCatalog.Get("free").Id)));
        }

        [Test]
        public void StockIsPerSlot_SoTheSamePackInTwoSlotsCanBeBoughtTwice()
        {
            // The point of per-slot stock: a slot's supply belongs to the slot,
            // not to the pack's identity. The shop rolls lineups that can
            // repeat a pack; this is the behaviour that relies on.
            var state = NewGameInShop();
            var p0 = state.Players[0];
            p0.PackStock.Add(new PackStockEntry
            {
                SlotIndex = 99, PackId = "free", Remaining = 1, Free = true,
            });
            Assert.AreEqual(2, p0.RemainingStockOf("free"), "two slots, one each");

            AssertNoRejections(Submit(state, new BuyPackCommand(0, PackCatalog.Get("free").Id)));
            Submit(state, new ResolvePackCommand(0, new int[0]));
            AssertNoRejections(Submit(state, new BuyPackCommand(0, PackCatalog.Get("free").Id)));
            Submit(state, new ResolvePackCommand(0, new int[0]));

            AssertRejected(Submit(state, new BuyPackCommand(0, PackCatalog.Get("free").Id)));
        }

        [Test]
        public void RarePack_ChargesItsPrice_AndCanBeBoughtRepeatedly()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            p0.PackStock.RemoveAll(e => e.PackId == "rare");   // the roll may have dealt one too
            Shelve(p0, "rare", 5);
            // The price the RESOLVER will charge: packs are model-priced per
            // hero, so the global PackDefinition.GoldCost is a different number.
            int price = PackCatalog.Get("rare").PriceFor(state, p0);
            Assert.Greater(price, 0, "a model-priced pack needs cards worth something");
            int change = price / 2;
            p0.Gold = price * 2 + change;      // enough for two, not three

            AssertNoRejections(Submit(state, new BuyPackCommand(0, PackCatalog.Get("rare").Id)));
            Assert.AreEqual(price + change, p0.Gold);
            Submit(state, new ResolvePackCommand(0, new int[0]));

            AssertNoRejections(Submit(state, new BuyPackCommand(0, PackCatalog.Get("rare").Id)));
            Assert.AreEqual(change, p0.Gold);
            Submit(state, new ResolvePackCommand(0, new int[0]));

            AssertRejected(Submit(state, new BuyPackCommand(0, PackCatalog.Get("rare").Id)));
            Assert.AreEqual(change, p0.Gold, "a rejected buy never charges");
        }

        [Test]
        public void CannotOpenASecondPack_OrLeaveTheShop_WhileOneIsOpen()
        {
            var state = NewGameInShop();
            state.Players[0].Gold = 500;
            Shelve(state.Players[0], "rare", 1);
            Submit(state, new BuyPackCommand(0, PackCatalog.Get("free").Id));

            AssertRejected(Submit(state, new BuyPackCommand(0, PackCatalog.Get("rare").Id)));
            Assert.AreEqual(500, state.Players[0].Gold);
            AssertRejected(Submit(state, new EndShopCommand(0)));
        }

        [Test]
        public void Resolve_KeepsAnySubset_IntoTheDeck()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            Submit(state, new BuyPackCommand(0, PackCatalog.Get("free").Id));
            int deckBefore = p0.Deck.Count;
            var keep = new[] { p0.OpenPack[0].InstanceId, p0.OpenPack[2].InstanceId };

            var events = Submit(state, new ResolvePackCommand(0, keep));

            AssertNoRejections(events);
            Assert.AreEqual(deckBefore + 2, p0.Deck.Count);
            Assert.IsTrue(keep.All(id => p0.Deck.Any(c => c.InstanceId == id)));
            Assert.AreEqual(0, p0.OpenPack.Count, "the rest are discarded");
            Assert.AreEqual(2, events.OfType<PackResolvedEvent>().Single().KeptCount);
        }

        [Test]
        public void Resolve_WithNothing_SkipsThePack()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            Submit(state, new BuyPackCommand(0, PackCatalog.Get("free").Id));
            int deckBefore = p0.Deck.Count;

            AssertNoRejections(Submit(state, new ResolvePackCommand(0, new int[0])));
            Assert.AreEqual(deckBefore, p0.Deck.Count);
            Assert.AreEqual(0, p0.OpenPack.Count);
        }

        [Test]
        public void Resolve_RejectsACardNotInThePack()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            Submit(state, new BuyPackCommand(0, PackCatalog.Get("free").Id));
            int deckBefore = p0.Deck.Count;

            AssertRejected(Submit(state, new ResolvePackCommand(0, new[] { 999999 })));
            Assert.AreEqual(deckBefore, p0.Deck.Count);
            Assert.AreEqual(4, p0.OpenPack.Count, "still open");
        }

        [Test]
        public void RarePack_UnreachableWeights_AreDroppedAndReportedOnce()
        {
            // No Mage mythics or legendaries exist. Packs v2 has no fallback
            // chains, so those two slices are simply never rolled: the weights
            // are dropped and the rest renormalized, which keeps the pack full
            // without inventing a substitute. The content gaps are reported
            // instead of being papered over — see PackRoller.
            var state = NewGameInShop();
            var p0 = state.Players[0];
            Shelve(p0, "rare", 60);
            var seen = new List<string>();
            for (int i = 0; i < 60; i++)
            {
                // The per-hero price, which is what the resolver charges;
                // the global GoldCost ignores hero_pool and differs.
                p0.Gold = PackCatalog.Get("rare").PriceFor(state, p0);
                var events = Submit(state, new BuyPackCommand(0, PackCatalog.Get("rare").Id));
                AssertNoRejections(events);
                var gaps = events.OfType<PackContentWarningEvent>().Select(w => w.Detail).ToList();
                Assert.AreEqual(2, gaps.Count,
                    "four identical slots hit two gaps - each must be reported ONCE, not per slot");
                Assert.AreEqual(1, gaps.Count(d => d.Contains("Mythic")));
                Assert.AreEqual(1, gaps.Count(d => d.Contains("Legendary")));
                Assert.AreEqual(4, p0.OpenPack.Count, "always a full pack");
                seen.AddRange(p0.OpenPack.Select(c => c.DefinitionId));
                Submit(state, new ResolvePackCommand(0, new int[0]));
            }
            Assert.IsTrue(seen.All(id => id.StartsWith("mage_")), "never an off-class card");
            Assert.IsTrue(seen.Any(id => id.StartsWith("mage_epic_")));
            Assert.Greater(seen.Count(id => id.StartsWith("mage_rare_")), seen.Count(id => id.StartsWith("mage_common_")),
                           "a Rare pack is mostly Rares");
        }

        /// The five placeholder test cards, one per rarity — tagged like the real ones.
        private static void AddTestCards()
        {
            var defs = new List<CardDefinition>(CardCatalogRuntime.Pool);
            foreach (var rarity in new[] { Rarity.Common, Rarity.Rare, Rarity.Epic, Rarity.Mythic, Rarity.Legendary })
            {
                var def = Guy($"test_{rarity.ToString().ToLowerInvariant()}", rarity, Archetype.Colorless);
                def.Tags = new List<string> { CardDefinition.TokenTag, "test" };
                defs.Add(def);
            }
            CardCatalogRuntime.Configure(defs);
        }

        [Test]
        public void TestPack_IsRefusedOutsideTestMode()
        {
            var state = NewGameInShop();
            AddTestCards();
            Assert.IsFalse(state.TestMode, "a match started without TestMode (e.g. online)");

            AssertRejected(Submit(state, new DevCommand(0, "addpack", 0, "test")));
            Shelve(state.Players[0], "test", 1);   // even if one got there somehow
            AssertRejected(Submit(state, new BuyPackCommand(0, PackCatalog.Get("test").Id)));
            Assert.AreEqual(0, state.Players[0].OpenPack.Count);
        }

        [Test]
        public void TestPack_AddedFromTheDevPanel_IsFreeUnlimited_AndAlwaysOneRareEpicMythicLegendary()
        {
            var state = NewGameInShop(testMode: true);
            AddTestCards();
            AssertNoRejections(Submit(state, new DevCommand(0, "addpack", 0, "test")));
            var p0 = state.Players[0];
            int gold = p0.Gold;

            var orders = new HashSet<string>();
            for (int i = 0; i < 20; i++)
            {
                AssertNoRejections(Submit(state, new BuyPackCommand(0, PackCatalog.Get("test").Id)));
                var ids = p0.OpenPack.Select(c => c.DefinitionId).ToList();
                CollectionAssert.AreEquivalent(new[] { "test_rare", "test_epic", "test_mythic", "test_legendary" }, ids,
                    "exactly one of each — never a Common");
                orders.Add(string.Join(",", ids));
                Submit(state, new ResolvePackCommand(0, new int[0]));
            }

            Assert.AreEqual(gold, p0.Gold, "free");
            Assert.Greater(orders.Count, 1, "dealt in a shuffled order, so the tells still matter");
        }

        [Test]
        public void TestCards_NeverAppearInTheShop()
        {
            var state = NewGameInShop();
            AddTestCards();
            foreach (var p in state.Players)
                Assert.IsTrue(CardCatalogRuntime.Pool.Where(d => d.HasTag("test"))
                    .All(d => CardPoolRoller.ClassifyForPlayer(d, p) == null));
        }

        [Test]
        public void ShopTimeout_SubmitsTheOpenPacksSelection_AndANewShopResetsTheFreePack()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            Submit(state, new BuyPackCommand(0, PackCatalog.Get("free").Id));
            var picked = new[] { p0.OpenPack[1].InstanceId, p0.OpenPack[3].InstanceId };
            AssertNoRejections(Submit(state, new SelectPackCardsCommand(0, picked)));
            // Deck + hand: closing the shop starts P0's next turn, whose draw
            // moves a card (maybe a picked one) from the deck into the hand.
            int ownedBefore = p0.Deck.Count + p0.cardsInHand.Count;

            state.ShopDeadlineUtc = System.DateTime.UtcNow.AddSeconds(-1);
            Submit(state, new ForceEndShopCommand());
            Assert.AreEqual(0, p0.OpenPack.Count, "the pack is closed");
            Assert.AreEqual(ownedBefore + 2, p0.Deck.Count + p0.cardsInHand.Count, "the two selected cards were added");
            Assert.IsTrue(picked.All(id => p0.Deck.Any(c => c.InstanceId == id) || p0.cardsInHand.Any(c => c.InstanceId == id)));

            // Walk to the next shop: the free pack is available again.
            while (state.CurrentSlotType != SlotType.Shop)
            {
                if (state.CurrentSlotType != SlotType.Action) Assert.Fail($"stuck on {state.CurrentSlotType}");
                Submit(state, new EndPhaseCommand(state.ActivePlayerId));
            }
            AssertNoRejections(Submit(state, new BuyPackCommand(0, PackCatalog.Get("free").Id)));
        }

        /// No card assets needed: a hand-made open pack on the vanilla test decks.
        private static GameState VanillaShopWithOpenPack(out Player p0, out CardInstance[] pack)
        {
            var state = new GameState(5);
            Submit(state, new StartGameCommand(5));
            state.RotationIndex = System.Array.IndexOf(Rotation.InterludeCycle, SlotType.Shop);
            while (state.CurrentSlotType != SlotType.Shop)
                Submit(state, new EndPhaseCommand(state.ActivePlayerId));
            p0 = state.Players[0];
            pack = new CardInstance[4];
            for (int i = 0; i < 4; i++)
            {
                pack[i] = new CardInstance { InstanceId = state.NextCardInstanceId++, DefinitionId = "vanilla_1", OwnerId = 0,
                                             CurrentAttack = 1, CurrentHealth = 1, MaxHealth = 1 };
                p0.OpenPack.Add(pack[i]);
            }
            p0.OpenPackId = PackCatalog.Get("free").Id;
            return state;
        }

        [Test]
        public void ShopTimeout_WithCardsSelected_AddsExactlyThose()
        {
            var state = VanillaShopWithOpenPack(out var p0, out var pack);
            // Deck + hand: closing the shop starts P0's next turn, whose draw
            // moves a card (maybe one of these) from the deck into the hand.
            int ownedBefore = p0.Deck.Count + p0.cardsInHand.Count;
            bool Owned(CardInstance c) => p0.Deck.Contains(c) || p0.cardsInHand.Contains(c);
            AssertNoRejections(Submit(state, new SelectPackCardsCommand(0, new[] { pack[0].InstanceId, pack[2].InstanceId, 999999 })));
            CollectionAssert.AreEquivalent(new[] { pack[0].InstanceId, pack[2].InstanceId }, p0.OpenPackSelected,
                "ids not in the pack are dropped");

            state.ShopDeadlineUtc = System.DateTime.UtcNow.AddSeconds(-1);
            var events = Submit(state, new ForceEndShopCommand());
            Assert.AreEqual(ownedBefore + 2, p0.Deck.Count + p0.cardsInHand.Count);
            Assert.IsTrue(Owned(pack[0]) && Owned(pack[2]));
            Assert.IsFalse(Owned(pack[1]) || Owned(pack[3]), "unselected ones are discarded");
            Assert.AreEqual(2, events.OfType<PackResolvedEvent>().Single().KeptCount);
            Assert.AreEqual(0, p0.OpenPackSelected.Count);
        }

        [Test]
        public void ShopTimeout_WithNothingSelected_AddsNothing()
        {
            var state = VanillaShopWithOpenPack(out var p0, out _);
            int ownedBefore = p0.Deck.Count + p0.cardsInHand.Count;   // deck + hand: see above
            state.ShopDeadlineUtc = System.DateTime.UtcNow.AddSeconds(-1);
            Submit(state, new ForceEndShopCommand());
            Assert.AreEqual(ownedBefore, p0.Deck.Count + p0.cardsInHand.Count);
            Assert.AreEqual(0, p0.OpenPack.Count);
        }

        [Test]
        public void Selecting_ReplacesTheWholeSelection_AndDeselectingWorks()
        {
            var state = VanillaShopWithOpenPack(out var p0, out var pack);
            Submit(state, new SelectPackCardsCommand(0, new[] { pack[0].InstanceId, pack[1].InstanceId }));
            Submit(state, new SelectPackCardsCommand(0, new[] { pack[1].InstanceId }));   // deselected pack[0]
            CollectionAssert.AreEquivalent(new[] { pack[1].InstanceId }, p0.OpenPackSelected);
            Submit(state, new SelectPackCardsCommand(0, new int[0]));
            Assert.AreEqual(0, p0.OpenPackSelected.Count);
        }
    }
}
