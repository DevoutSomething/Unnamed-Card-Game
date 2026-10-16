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

        private static GuyCardDefinition Guy(string id, Rarity rarity, Archetype archetype = Archetype.Mage)
        {
            var def = ScriptableObject.CreateInstance<GuyCardDefinition>();
            def.CardId = id;
            def.DisplayName = id;
            def.EnergyCost = 1;
            def.BaseAttack = 1;
            def.BaseHealth = 1;
            def.Rarity = rarity;
            def.Archetypes = new List<Archetype> { archetype };
            return def;
        }

        /// A Mage hero; Mage commons/rares/epics plus off-class Tank cards that
        /// a pack must never roll.
        private static GameState NewGameInShop(int seed = 42)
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
            CommandResolver.Resolve(state, new StartGameCommand(seed, new[] { Hero, Hero }));
            state.RotationIndex = System.Array.IndexOf(Rotation.InterludeCycle, SlotType.Shop);
            while (state.CurrentSlotType != SlotType.Shop)
                CommandResolver.Resolve(state, new EndPhaseCommand(state.ActivePlayerId));
            return state;
        }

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

            var events = Submit(state, new BuyPackCommand(0, PackCatalog.Free.Id));

            AssertNoRejections(events);
            Assert.AreEqual(gold, p0.Gold, "free");
            Assert.AreEqual(4, p0.OpenPack.Count, "4 cards shown");
            Assert.IsTrue(p0.OpenPack.All(c => c.DefinitionId.StartsWith("mage_")), "only your classes");
            Assert.AreEqual(PackCatalog.Free.Id, p0.OpenPackId);
            Assert.AreEqual(1, events.OfType<PackOpenedEvent>().Count());
        }

        [Test]
        public void FreePack_IsOncePerShopVisit()
        {
            var state = NewGameInShop();
            Submit(state, new BuyPackCommand(0, PackCatalog.Free.Id));
            Submit(state, new ResolvePackCommand(0, new int[0]));

            AssertRejected(Submit(state, new BuyPackCommand(0, PackCatalog.Free.Id)));
            Assert.AreEqual(0, state.Players[0].OpenPack.Count);
        }

        [Test]
        public void RarePack_ChargesItsPrice_AndCanBeBoughtRepeatedly()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            // Read the price rather than hardcoding it, so retuning the economy
            // doesn't break this test — it's about charging and repeatability.
            int price = PackCatalog.Rare.GoldCost;
            int change = price / 2;
            p0.Gold = price * 2 + change;      // enough for two, not three

            AssertNoRejections(Submit(state, new BuyPackCommand(0, PackCatalog.Rare.Id)));
            Assert.AreEqual(price + change, p0.Gold);
            Submit(state, new ResolvePackCommand(0, new int[0]));

            AssertNoRejections(Submit(state, new BuyPackCommand(0, PackCatalog.Rare.Id)));
            Assert.AreEqual(change, p0.Gold);
            Submit(state, new ResolvePackCommand(0, new int[0]));

            AssertRejected(Submit(state, new BuyPackCommand(0, PackCatalog.Rare.Id)));
            Assert.AreEqual(change, p0.Gold, "a rejected buy never charges");
        }

        [Test]
        public void CannotOpenASecondPack_OrLeaveTheShop_WhileOneIsOpen()
        {
            var state = NewGameInShop();
            state.Players[0].Gold = 500;
            Submit(state, new BuyPackCommand(0, PackCatalog.Free.Id));

            AssertRejected(Submit(state, new BuyPackCommand(0, PackCatalog.Rare.Id)));
            Assert.AreEqual(500, state.Players[0].Gold);
            AssertRejected(Submit(state, new EndShopCommand(0)));
        }

        [Test]
        public void Resolve_KeepsAnySubset_IntoTheDeck()
        {
            var state = NewGameInShop();
            var p0 = state.Players[0];
            Submit(state, new BuyPackCommand(0, PackCatalog.Free.Id));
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
            Submit(state, new BuyPackCommand(0, PackCatalog.Free.Id));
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
            Submit(state, new BuyPackCommand(0, PackCatalog.Free.Id));
            int deckBefore = p0.Deck.Count;

            AssertRejected(Submit(state, new ResolvePackCommand(0, new[] { 999999 })));
            Assert.AreEqual(deckBefore, p0.Deck.Count);
            Assert.AreEqual(4, p0.OpenPack.Count, "still open");
        }

        [Test]
        public void RarePack_LegendaryRollsFallBackToEpic_WhenTheClassHasNone()
        {
            // No Mage legendaries exist, so the 5% legendary slice must land on
            // Epic rather than produce nothing. Over many packs: never a non-class
            // card, always 4 cards, and Epics do show up.
            var state = NewGameInShop();
            var p0 = state.Players[0];
            var seen = new List<string>();
            for (int i = 0; i < 60; i++)
            {
                p0.Gold = PackCatalog.Rare.GoldCost;   // exactly enough, whatever it costs
                AssertNoRejections(Submit(state, new BuyPackCommand(0, PackCatalog.Rare.Id)));
                Assert.AreEqual(4, p0.OpenPack.Count);
                seen.AddRange(p0.OpenPack.Select(c => c.DefinitionId));
                Submit(state, new ResolvePackCommand(0, new int[0]));
            }
            Assert.IsTrue(seen.All(id => id.StartsWith("mage_")));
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

            AssertRejected(Submit(state, new BuyPackCommand(0, PackCatalog.Test.Id)));
            Assert.AreEqual(0, state.Players[0].OpenPack.Count);
        }

        [Test]
        public void TestPack_InTestMode_IsFreeUnlimited_AndAlwaysOneRareEpicMythicLegendary()
        {
            var state = NewGameInShop();
            AddTestCards();
            state.TestMode = true;
            var p0 = state.Players[0];
            int gold = p0.Gold;

            var orders = new HashSet<string>();
            for (int i = 0; i < 20; i++)
            {
                AssertNoRejections(Submit(state, new BuyPackCommand(0, PackCatalog.Test.Id)));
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
            Submit(state, new BuyPackCommand(0, PackCatalog.Free.Id));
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
            AssertNoRejections(Submit(state, new BuyPackCommand(0, PackCatalog.Free.Id)));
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
            p0.OpenPackId = PackCatalog.Free.Id;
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
