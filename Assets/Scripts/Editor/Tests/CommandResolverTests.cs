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
    public class CommandResolverTests
    {
        [TearDown]
        public void ResetCatalog()
        {
            CardCatalogRuntime.Configure(null);
            HeroRuntime.Configure(new HeroDatabase());
        }

        // ---------- helpers ----------

        private static GameState NewGame(int seed = 42)
        {
            var state = new GameState(seed);
            CommandResolver.Resolve(state, new StartGameCommand(0));
            return state;
        }

        private static List<GameEvent> Submit(GameState state, Command cmd)
            => CommandResolver.Resolve(state, cmd);

        /// Finds a card in the player's hand costing at most maxCost.
        /// Decks are seed-shuffled, so tests must find cards by cost, never by index.
        private static CardInstance AffordableCard(Player player, int maxCost)
        {
            var card = player.cardsInHand.FirstOrDefault(c => c.CurrentCost <= maxCost);
            Assert.IsNotNull(card, $"expected a card costing <= {maxCost} in hand (seed-dependent; try another seed)");
            return card;
        }

        private static void AssertNoRejections(IEnumerable<GameEvent> events)
        {
            Assert.IsFalse(events.OfType<CommandRejectedEvent>().Any(),
                "expected no CommandRejectedEvent in batch");
        }

        private static void AssertRejected(IEnumerable<GameEvent> events)
        {
            Assert.IsTrue(events.OfType<CommandRejectedEvent>().Any(),
                "expected a CommandRejectedEvent in batch");
        }

        // ---------- StartGame ----------

        [Test]
        public void StartGame_DealsStartingHandsAndEnergy()
        {
            var state = NewGame();

            // Cards are drawn at the start of each player's turn — except in the
            // opening stretch, whose draw IS the opening deal: nothing else is in
            // either hand until the first combat.
            Assert.AreEqual(4, state.Players[0].cardsInHand.Count, "P0 hand: dealt only");
            Assert.AreEqual(6, state.Players[0].Deck.Count, "P0 deck: 10 - 4");
            Assert.AreEqual(4, state.Players[1].cardsInHand.Count, "P1 hand: dealt only");
            Assert.AreEqual(6, state.Players[1].Deck.Count, "P1 deck: 10 - 4");

            foreach (var p in state.Players)
            {
                Assert.AreEqual(1, p.CurrentEnergy, $"P{p.Id} energy");
                Assert.AreEqual(1, p.EnergyPerTurn, $"P{p.Id} energy per turn");
            }

            Assert.AreEqual(0, state.SlotIndex);
            Assert.AreEqual(0, state.RotationIndex);
            Assert.AreEqual(SlotType.Action, state.CurrentSlotType);
            Assert.AreEqual(0, state.ActivePlayerId, "rotation slot 0 should be P0's action");
        }

        [Test]
        public void StartGame_SameSeedProducesIdenticalDeckOrder()
        {
            var a = NewGame(seed: 7);
            var b = NewGame(seed: 7);

            CollectionAssert.AreEqual(
                a.Players[0].Deck.Select(c => c.DefinitionId).ToList(),
                b.Players[0].Deck.Select(c => c.DefinitionId).ToList(),
                "same seed must shuffle identically (determinism)");
        }

        [Test]
        public void StartGame_EmitsExpectedEventTypes()
        {
            var state = new GameState(42);
            var events = Submit(state, new StartGameCommand(0));

            Assert.AreEqual(1, events.OfType<GameStartedEvent>().Count());
            Assert.AreEqual(2, events.OfType<EnergyChangedEvent>().Count(), "one per player");
            Assert.AreEqual(8, events.OfType<CardDrawnEvent>().Count(), "4 per player, opening deal only");
            Assert.AreEqual(1, events.OfType<SlotChangedEvent>().Count());
            AssertNoRejections(events);
        }

        // ---------- PlayCard: happy path ----------

        [Test]
        public void PlayCard_MovesCardAndDeductsEnergy()
        {
            var state = NewGame();
            var p0 = state.Players[0];
            var card = AffordableCard(p0, p0.CurrentEnergy);
            int cost = card.CurrentCost;
            int handBefore = p0.cardsInHand.Count;

            var events = Submit(state, new PlayCardCommand(0, card.InstanceId, LaneIndex: 0));

            AssertNoRejections(events);
            Assert.AreEqual(handBefore - 1, p0.cardsInHand.Count, "card left hand");
            Assert.IsFalse(p0.cardsInHand.Contains(card));
            Assert.AreEqual(1 - cost, p0.CurrentEnergy, "energy deducted");

            var sublane = state.Lanes[0].SublaneOf(0);
            Assert.IsTrue(sublane.Cards.Contains(card), "card is on the board");
        }

        [Test]
        public void PlayCard_EventOrder_EnergyBeforeCardPlayed()
        {
            var state = NewGame();
            var p0 = state.Players[0];
            var card = AffordableCard(p0, p0.CurrentEnergy);

            var events = Submit(state, new PlayCardCommand(0, card.InstanceId, LaneIndex: 0));

            int energyIdx = events.FindIndex(e => e is EnergyChangedEvent);
            int playedIdx = events.FindIndex(e => e is CardPlayedEvent);
            Assert.IsTrue(energyIdx >= 0 && playedIdx >= 0, "both events emitted");
            Assert.Less(energyIdx, playedIdx, "EnergyChanged must precede CardPlayed");
        }

        [Test]
        public void PlayCard_AutoPlaceFillsFirstEmptySlot()
        {
            var state = NewGame();
            var p0 = state.Players[0];
            p0.CurrentEnergy = 99; // force affordability for this placement-only test
            var card = p0.cardsInHand[0];

            Submit(state, new PlayCardCommand(0, card.InstanceId, LaneIndex: 2)); // SlotIndex defaults -1

            var sublane = state.Lanes[2].SublaneOf(0);
            Assert.AreSame(card, sublane.Slots[0], "auto-place should use slot 0 in an empty sublane");
        }

        // ---------- PlayCard: rejections (state must not change) ----------

        [Test]
        public void PlayCard_RejectedWhenNotYourSlot()
        {
            var state = NewGame();
            var p1 = state.Players[1];
            var card = p1.cardsInHand[0];

            var events = Submit(state, new PlayCardCommand(1, card.InstanceId, LaneIndex: 0));

            AssertRejected(events);
            Assert.AreEqual(4, p1.cardsInHand.Count, "hand untouched");
            Assert.AreEqual(1, p1.CurrentEnergy, "energy untouched");
        }

        [Test]
        public void PlayCard_RejectedWhenCardNotInHand()
        {
            var state = NewGame();
            var events = Submit(state, new PlayCardCommand(0, CardInstanceId: 99999, LaneIndex: 0));
            AssertRejected(events);
        }

        [Test]
        public void PlayCard_RejectedWhenTooExpensive()
        {
            var state = NewGame();
            var p0 = state.Players[0];
            var expensive = p0.cardsInHand.FirstOrDefault(c => c.CurrentCost > p0.CurrentEnergy);
            if (expensive == null) Assert.Inconclusive("seed dealt only 1-cost cards; change seed");

            var events = Submit(state, new PlayCardCommand(0, expensive.InstanceId, LaneIndex: 0));

            AssertRejected(events);
            Assert.AreEqual(1, p0.CurrentEnergy, "energy untouched after rejection");
            Assert.AreEqual(4, p0.cardsInHand.Count, "hand untouched after rejection (dealt only)");
        }

        [Test]
        public void PlayCard_RejectedOnInvalidLane()
        {
            var state = NewGame();
            var card = state.Players[0].cardsInHand[0];

            AssertRejected(Submit(state, new PlayCardCommand(0, card.InstanceId, LaneIndex: -1)));
            AssertRejected(Submit(state, new PlayCardCommand(0, card.InstanceId, LaneIndex: state.Lanes.Length)));
        }

        [Test]
        public void PlayCard_RejectedWhenSublaneFull()
        {
            var state = NewGame();
            var p0 = state.Players[0];
            p0.CurrentEnergy = 99;

            var sublane = state.Lanes[0].SublaneOf(0);
            // fill every slot directly (test setup, not via commands)
            for (int i = 0; i < sublane.Slots.Length; i++)
                sublane.Slots[i] = new CardInstance { InstanceId = 9000 + i, OwnerId = 0 };

            var card = p0.cardsInHand[0];
            var events = Submit(state, new PlayCardCommand(0, card.InstanceId, LaneIndex: 0));

            AssertRejected(events);
            Assert.IsTrue(p0.cardsInHand.Contains(card), "card stays in hand");
        }

        [Test]
        public void PlayCard_RejectedWhenSpecificSlotOccupied_NoFallback()
        {
            var state = NewGame();
            var p0 = state.Players[0];
            p0.CurrentEnergy = 99;

            var sublane = state.Lanes[0].SublaneOf(0);
            sublane.Slots[0] = new CardInstance { InstanceId = 9000, OwnerId = 0 };

            var card = p0.cardsInHand[0];
            var events = Submit(state, new PlayCardCommand(0, card.InstanceId, LaneIndex: 0, SlotIndex: 0));

            AssertRejected(events);
            Assert.IsNull(sublane.Slots[1], "must NOT silently fall back to another slot");
        }

        // ---------- PlayCard: guy/spell slot gating ----------

        [Test]
        public void PlayCard_GuyRejectedOnBonusSlot_SpellStillAllowed()
        {
            var guyDef = ScriptableObject.CreateInstance<GuyCardDefinition>();
            guyDef.CardId = "test_guy";
            guyDef.EnergyCost = 0;
            guyDef.BaseAttack = 1;
            guyDef.BaseHealth = 1;

            var spellDef = ScriptableObject.CreateInstance<SpellCardDefinition>();
            spellDef.CardId = "test_spell";
            spellDef.EnergyCost = 0;

            CardCatalogRuntime.Configure(new CardDefinition[] { guyDef, spellDef });

            var state = NewGame();
            var p1 = state.Players[1];
            var guy = new CardInstance { InstanceId = 9001, DefinitionId = "test_guy", OwnerId = 1 };
            var spell = new CardInstance { InstanceId = 9002, DefinitionId = "test_spell", OwnerId = 1 };
            p1.cardsInHand.Add(guy);
            p1.cardsInHand.Add(spell);

            Submit(state, new EndPhaseCommand(0));   // slot 0 (P0 main) -> slot 1 (P1 main)
            Submit(state, new EndPhaseCommand(1));   // slot 1 -> slot 2 (P1's bonus slot)
            Assert.AreEqual(1, state.ActivePlayerId);
            Assert.IsFalse(state.IsMainActionSlot, "slot 2 is P1's second slot this stretch");

            var guyEvents = Submit(state, new PlayCardCommand(1, guy.InstanceId, LaneIndex: 0));
            AssertRejected(guyEvents);
            Assert.IsTrue(p1.cardsInHand.Contains(guy), "guy stays in hand: bonus slots are spell-only");

            var spellEvents = Submit(state, new PlayCardCommand(1, spell.InstanceId, LaneIndex: 0));
            AssertNoRejections(spellEvents);
            Assert.IsFalse(p1.cardsInHand.Contains(spell), "spells are playable on a bonus slot");
        }

        // ---------- EndPhase ----------

        [Test]
        public void EndPhase_RejectedForInactivePlayer()
        {
            var state = NewGame();
            var events = Submit(state, new EndPhaseCommand(1)); // it's P0's slot

            AssertRejected(events);
            Assert.AreEqual(0, state.SlotIndex, "slot pointer untouched");
        }

        [Test]
        public void EndPhase_MidRotation_AdvancesToNextActionSlot()
        {
            var state = NewGame();
            var events = Submit(state, new EndPhaseCommand(0)); // slot 0 -> slot 1

            AssertNoRejections(events);
            Assert.AreEqual(1, state.SlotIndex);
            Assert.AreEqual(SlotType.Action, state.CurrentSlotType);
            Assert.AreEqual(1, state.ActivePlayerId);
        }

        [Test]
        public void EndPhase_OpeningStretch_DrawsNothing()
        {
            var state = NewGame();
            int p1Before = state.Players[1].cardsInHand.Count;

            var events = Submit(state, new EndPhaseCommand(0)); // -> slot 1, P1's first turn begins

            Assert.AreEqual(0, events.OfType<CardDrawnEvent>().Count(), "the opening hand is the opening stretch's draw");
            Assert.AreEqual(p1Before, state.Players[1].cardsInHand.Count, "hand unchanged");
        }

        [Test]
        public void DrawStep_BothPlayersDrawAtTheTopOfTheStretch_AndOnlyThere()
        {
            var state = NewGame();
            foreach (int p in new[] { 0, 1, 1 }) Submit(state, new EndPhaseCommand(p));

            // Combat -> slot 5: the stretch opens with its draw step — BOTH draw,
            // before anyone acts, the player about to act (P1) first.
            var toP1 = Submit(state, new EndPhaseCommand(0));
            Assert.AreEqual(5, state.SlotIndex);
            Assert.AreEqual(1, toP1.OfType<CardDrawnEvent>().Count(e => e.PlayerId == 1), "P1 drew in the draw step");
            Assert.AreEqual(1, toP1.OfType<CardDrawnEvent>().Count(e => e.PlayerId == 0), "so did P0");
            var draws = toP1.OfType<CardDrawnEvent>().ToList();
            Assert.AreEqual(1, draws[0].PlayerId, "the player about to act draws first");

            var toP0 = Submit(state, new EndPhaseCommand(1));   // slot 6: P0's turn starts
            Assert.AreEqual(0, toP0.OfType<CardDrawnEvent>().Count(), "P0 already drew in the draw step");

            var toP0Spell = Submit(state, new EndPhaseCommand(0));   // slot 7: P0's spell slot
            Assert.AreEqual(0, toP0Spell.OfType<CardDrawnEvent>().Count(), "a spell slot is not a new turn");

            var toP1Spell = Submit(state, new EndPhaseCommand(0));   // slot 8: P1's spell slot
            Assert.AreEqual(8, state.SlotIndex);
            Assert.AreEqual(0, toP1Spell.OfType<CardDrawnEvent>().Count(), "nor is P1's");
        }

        [Test]
        public void EndPhase_LastActionSlot_RunsCombatBlockAndSettles()
        {
            var state = NewGame();
            // walk to the last action slot before the first combat: 0(P0) 1(P1) 2(P1) 3(P0)
            Submit(state, new EndPhaseCommand(0));
            Submit(state, new EndPhaseCommand(1));
            Submit(state, new EndPhaseCommand(1));

            int p0Hand = state.Players[0].cardsInHand.Count;
            int p1Hand = state.Players[1].cardsInHand.Count;

            var events = Submit(state, new EndPhaseCommand(0)); // triggers Combat slot

            AssertNoRejections(events);

            // energy block: cap grew 1 -> 2 and refilled for both, then the next
            // stretch's draw step: both drew one.
            foreach (var p in state.Players)
            {
                Assert.AreEqual(2, p.EnergyPerTurn, $"P{p.Id} cap grew");
                Assert.AreEqual(2, p.CurrentEnergy, $"P{p.Id} refilled");
            }
            Assert.AreEqual(p0Hand + 1, state.Players[0].cardsInHand.Count, "P0 drew in the draw step");
            Assert.AreEqual(p1Hand + 1, state.Players[1].cardsInHand.Count, "P1 drew in the draw step");

            // settled past combat onto the next action slot (slot 5, P1 first this half)
            Assert.AreEqual(SlotType.Action, state.CurrentSlotType);
            Assert.AreEqual(1, state.ActivePlayerId, "second half of rotation starts with P1");
            Assert.AreEqual(5, state.SlotIndex);
            Assert.IsFalse(state.IsGameOver, "empty-board combat must not end the game");
        }

        [Test]
        public void EndPhase_FullRotationWalk_MatchesDesignedOrder()
        {
            var state = NewGame();

            // expected ActivePlayerId after each successive EndPhase from an empty board.
            // rotation: P0 P1 P1 P0 | Combat | P1 P0 P0 P1 | Combat | interlude
            int[] expectedActive = { 1, 1, 0, /*combat*/ 1, 0, 0, 1 };

            foreach (int expected in expectedActive)
            {
                var events = Submit(state, new EndPhaseCommand(state.ActivePlayerId));
                AssertNoRejections(events);
                Assert.AreEqual(SlotType.Action, state.CurrentSlotType, "must always settle on an Action slot");
                Assert.AreEqual(expected, state.ActivePlayerId);
            }

            // The 8th EndPhase resolves the second combat and runs the rotation's
            // interlude. Rotation 0 is an AUGMENT rotation (the cycle is augment,
            // shop, event, shop), and this fixture configures no augments — so there's
            // nothing to offer, the augment phase passes through, the event and
            // shop slots are skipped as not-their-rotation, and the whole thing
            // wraps straight into rotation 1.
            var wrapEvents = Submit(state, new EndPhaseCommand(state.ActivePlayerId));
            AssertNoRejections(wrapEvents);

            Assert.AreEqual(1, state.RotationIndex, "one full rotation completed");
            Assert.AreEqual(0, state.SlotIndex, "wrapped back to slot 0");
            Assert.AreEqual(SlotType.Action, state.CurrentSlotType);
            Assert.AreEqual(0, state.ActivePlayerId);

            // two combats happened -> two energy blocks: cap 1 -> 3
            foreach (var p in state.Players)
                Assert.AreEqual(3, p.EnergyPerTurn, $"P{p.Id} cap after two combats");
        }

        // ---------- Shop ----------

        /// Walks EndPhase from a fresh NewGame() to the Shop slot (through both combats).
        /// Shops only open every other rotation (augment, shop, event, shop — see
        /// Rotation.InterludeCycle), so the rotation counter is started on the shop
        /// rotation first: the walk stays one rotation long, and decks still hold
        /// cards for the removal tests to act on.
        private static void AdvanceToShop(GameState state)
        {
            state.RotationIndex = System.Array.IndexOf(Rotation.InterludeCycle, SlotType.Shop);
            while (state.CurrentSlotType != SlotType.Shop)
                Submit(state, new EndPhaseCommand(state.ActivePlayerId));
        }

        private const string ShopHero = "shop_hero";

        /// <summary>A minimal catalog whose cards are all signed to <see cref="ShopHero"/>,
        /// so they're offerable to a ShopHero player (see NewShopGame). Registers that
        /// hero too, since starting a match with it reads the hero registry. (Cards
        /// signing them keeps the test independent of the archetype/neutral rules.)</summary>
        private static void ConfigureShopCatalog(int count = 12)
        {
            HeroRuntime.Configure(HeroDb(ShopHero));

            var defs = new List<CardDefinition>();
            for (int i = 0; i < count; i++)
            {
                var def = ScriptableObject.CreateInstance<GuyCardDefinition>();
                def.CardId = $"shop_guy_{i}";
                def.EnergyCost = 1;
                def.GoldCost = 10;
                def.BaseAttack = 1;
                def.BaseHealth = 1;
                def.Rarity = Rarity.Rare;
                def.Heroes = new List<string> { ShopHero };
                defs.Add(def);
            }
            CardCatalogRuntime.Configure(defs);
        }

        /// A started match whose players both picked ShopHero, so the signed catalog
        /// from ConfigureShopCatalog is offerable to them.
        private static GameState NewShopGame(int seed = 42) => NewGameWithHero(ShopHero, seed);

        [Test]
        public void Shop_EnteringPhase_DealsEachPlayerTheAuthoredPackLineup()
        {
            // The shop sells PACKS and nothing else. Its lineup is state
            // (Player.PackStock), one entry per authored shop slot, so the
            // view renders it instead of deciding for itself what is on sale.
            ConfigureShopCatalog();
            var state = NewShopGame();
            AdvanceToShop(state);

            foreach (var p in state.Players)
            {
                Assert.IsNotEmpty(p.PackStock, $"P{p.Id} got a lineup");
                var seenSlots = new List<int>();
                foreach (var entry in p.PackStock)
                {
                    Assert.IsNotNull(PackCatalog.Get(entry.PackId),
                        $"P{p.Id} slot {entry.SlotIndex} holds a real pack");
                    CollectionAssert.DoesNotContain(seenSlots, entry.SlotIndex,
                        "one entry per slot");
                    seenSlots.Add(entry.SlotIndex);
                }
                // The first slot is the authored freebie, pinned and locked.
                var first = p.PackStock[0];
                Assert.AreEqual("free", first.PackId);
                Assert.IsTrue(first.Free, "the guaranteed free slot");
                Assert.IsTrue(first.Locked, "and nothing may reroll it away");
            }
        }

        // ----- shop hero/archetype filtering -----

        private static GuyCardDefinition ShopGuy(string id, Rarity rarity, Archetype[] arch, string[] heroes)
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

        private static HeroDatabase HeroDb(string heroId, params Archetype[] archetypes)
        {
            var db = new HeroDatabase();
            db.Register(new HeroDefinition
            {
                HeroId = heroId,
                DisplayName = heroId,
                Archetypes = new List<Archetype>(archetypes),
            });
            return db;
        }

        private static GameState NewGameWithHero(string heroId, int seed = 42)
        {
            var state = new GameState(seed);
            CommandResolver.Resolve(state, new StartGameCommand(seed, new[] { heroId, heroId }));
            return state;
        }

        [Test]
        public void Shop_ExcludesOtherHeroSignedCards_EvenOnSharedArchetype()
        {
            // The "kraken" case: a card signed to another hero, but sharing your
            // archetype, must NOT show up in your shop — only your own class cards do.
            HeroRuntime.Configure(HeroDb("mage_hero", Archetype.Mage));
            var defs = new List<CardDefinition>();
            for (int i = 0; i < 6; i++)
                defs.Add(ShopGuy($"mage_{i}", Rarity.Rare, new[] { Archetype.Mage }, null));
            for (int i = 0; i < 6; i++)
                defs.Add(ShopGuy($"other_{i}", Rarity.Rare,
                                 new[] { Archetype.Mage },      // shares your class...
                                 new[] { "someone_else" }));    // ...but is another hero's signed card
            CardCatalogRuntime.Configure(defs);

            var state = NewGameWithHero("mage_hero");

            foreach (var id in RollMany(state, state.Players[0]))
                StringAssert.StartsWith("mage_", id,
                    $"another hero's signed card {id} must never be offered");
        }

        [Test]
        public void Shop_FiltersToHeroArchetypePlusNeutrals_ExcludingOffClass()
        {
            HeroRuntime.Configure(HeroDb("mage_hero", Archetype.Mage));
            var defs = new List<CardDefinition>();
            for (int i = 0; i < 5; i++)
                defs.Add(ShopGuy($"mage_{i}", Rarity.Rare, new[] { Archetype.Mage }, null));   // class match
            for (int i = 0; i < 5; i++)
                defs.Add(ShopGuy($"neutral_{i}", Rarity.Rare, null, null));                    // neutral -> offered
            for (int i = 0; i < 5; i++)
                defs.Add(ShopGuy($"tank_{i}", Rarity.Rare, new[] { Archetype.Tank }, null));   // off-class -> excluded
            CardCatalogRuntime.Configure(defs);

            var state = NewGameWithHero("mage_hero");

            var rolled = RollMany(state, state.Players[0]);
            foreach (var id in rolled)
                Assert.IsTrue(id.StartsWith("mage_") || id.StartsWith("neutral_"),
                    $"only the hero's own class cards and neutral cards, got {id}");
            Assert.IsTrue(rolled.Exists(id => id.StartsWith("neutral_")),
                "neutral cards really are offered, not merely not-excluded");
        }

        [Test]
        public void StarterDeck_IsBuiltFromTheHerosOwnPool()
        {
            // A hero with no authored baseDeck gets a random one. It used to be
            // dealt from the whole catalog, so five of the six heroes opened the
            // match holding cards they could never be offered anywhere else.
            HeroRuntime.Configure(HeroDb("mage_hero", Archetype.Mage));
            var defs = new List<CardDefinition>();
            for (int i = 0; i < 12; i++)
                defs.Add(ShopGuy($"mage_{i}", Rarity.Common, new[] { Archetype.Mage }, null));
            for (int i = 0; i < 12; i++)
                defs.Add(ShopGuy($"tank_{i}", Rarity.Common, new[] { Archetype.Tank }, null));
            CardCatalogRuntime.Configure(defs);

            var state = NewGameWithHero("mage_hero");

            var dealt = new List<string>();
            dealt.AddRange(state.Players[0].Deck.ConvertAll(c => c.DefinitionId));
            dealt.AddRange(state.Players[0].cardsInHand.ConvertAll(c => c.DefinitionId));
            CollectionAssert.IsNotEmpty(dealt);
            foreach (var id in dealt)
                StringAssert.StartsWith("mage_", id, $"off-class card {id} was dealt at match start");
        }

        [Test]
        public void StarterDeck_FallsBackToTheWholeCatalog_WhenTheHeroPoolIsEmpty()
        {
            // Last resort, the same shape as the draft's: an empty deck reads as
            // the match failing to start, which is worse than an off-class one.
            HeroRuntime.Configure(HeroDb("mage_hero", Archetype.Mage));
            var defs = new List<CardDefinition>();
            for (int i = 0; i < 12; i++)
                defs.Add(ShopGuy($"tank_{i}", Rarity.Common, new[] { Archetype.Tank }, null));
            CardCatalogRuntime.Configure(defs);

            var state = NewGameWithHero("mage_hero");

            CollectionAssert.IsNotEmpty(state.Players[0].Deck, "a hero with no pool still gets a deck");
        }

        [Test]
        public void Shop_OffersHeroSignedCards_EvenWhenOffClass()
        {
            HeroRuntime.Configure(HeroDb("mage_hero", Archetype.Mage));  // hero is a Mage
            var defs = new List<CardDefinition>();
            for (int i = 0; i < 12; i++)
                defs.Add(ShopGuy($"signed_tank_{i}", Rarity.Rare,
                                 arch: new[] { Archetype.Tank },         // off-class for a Mage
                                 heroes: new[] { "mage_hero" }));        // ...but signed to the hero
            CardCatalogRuntime.Configure(defs);

            var state = NewGameWithHero("mage_hero");

            var rolled = RollMany(state, state.Players[0]);
            Assert.IsNotEmpty(rolled, "a signed off-class card is still offerable");
            foreach (var id in rolled) StringAssert.StartsWith("signed_tank_", id);
        }

        /// <summary>What the hero pool actually hands out, sampled. This is the
        /// one rule the shop, the draft and every hero-pool pack slot share
        /// (CardPoolRoller.ClassifyForPlayer), so it is tested here directly
        /// rather than through whichever feature happens to call it.</summary>
        private static List<string> RollMany(GameState state, Player player, int count = 60)
        {
            var rolled = new List<string>();
            for (int i = 0; i < count; i++)
            {
                var def = CardPoolRoller.RollOne(state.Rng, player, CardCatalogRuntime.Pool);
                if (def != null) rolled.Add(def.CardId);
            }
            return rolled;
        }

        [Test]
        public void RemoveCard_Costs25_AndFiveMoreEachTimeThisVisit()
        {
            ConfigureShopCatalog();
            var state = NewGame();
            AdvanceToShop(state);
            var p0 = state.Players[0];
            p0.Gold = 999;
            Assert.GreaterOrEqual(p0.Deck.Count, 3, "need at least 3 deck cards for this test");

            int spent = 0;
            foreach (int price in new[] { 25, 30, 35 })
            {
                Assert.AreEqual(price, CommandResolver.NextRemoveCost(p0), "what the shop shows");
                Submit(state, new RemoveCardFromDeckCommand(0, p0.Deck[0].InstanceId));
                spent += price;
                Assert.AreEqual(999 - spent, p0.Gold, "is what it charges");
            }
        }

        [Test]
        public void RemoveCard_RejectedWhenCardNotOwned()
        {
            ConfigureShopCatalog();
            var state = NewGame();
            AdvanceToShop(state);

            var events = Submit(state, new RemoveCardFromDeckCommand(0, DeckCardInstanceId: 99999));
            AssertRejected(events);
        }

        [Test]
        public void RemoveCard_RejectedForOpponentsCard_AndChargesNoGold()
        {
            ConfigureShopCatalog();
            var state = NewGame();
            AdvanceToShop(state);
            var p0 = state.Players[0];
            p0.Gold = 999;
            var opponentCard = state.Players[1].Deck[0];

            var events = Submit(state, new RemoveCardFromDeckCommand(0, opponentCard.InstanceId));

            AssertRejected(events);
            Assert.AreEqual(999, p0.Gold, "a bad id must never charge gold");
            Assert.IsTrue(state.Players[1].Deck.Contains(opponentCard), "opponent's deck untouched");
        }

        [Test]
        public void RemoveCard_CannotReachYourHand()
        {
            ConfigureShopCatalog();
            var state = NewGame();
            AdvanceToShop(state);
            var p0 = state.Players[0];
            p0.Gold = 999;
            Assert.IsNotEmpty(p0.cardsInHand, "expected cards in hand at the shop");
            var inHand = p0.cardsInHand[0];

            var events = Submit(state, new RemoveCardFromDeckCommand(0, inHand.InstanceId));

            AssertRejected(events);
            Assert.IsTrue(p0.cardsInHand.Contains(inHand), "the shop only edits the draw pile");
            Assert.AreEqual(999, p0.Gold, "and a rejected removal costs nothing");
        }

        [Test]
        public void RemoveCard_CannotReachADeployedGuy()
        {
            ConfigureShopCatalog();
            var state = NewGame();
            AdvanceToShop(state);
            var p0 = state.Players[0];
            p0.Gold = 999;

            // Deploy a guy directly (test setup, not via commands).
            var sublane = state.Lanes[0].SublaneOf(0);
            var deployed = new CardInstance { InstanceId = 8100, DefinitionId = "shop_guy_0", OwnerId = 0 };
            sublane.Place(deployed, 0);

            var events = Submit(state, new RemoveCardFromDeckCommand(0, deployed.InstanceId));

            AssertRejected(events);
            Assert.AreSame(deployed, sublane.Slots[0], "a guy already fighting is out of the shop's reach");
            Assert.AreEqual(999, p0.Gold);
        }

        [Test]
        public void EndShop_RequiresBothPlayersReady_ThenAdvancesAndClearsOffers()
        {
            ConfigureShopCatalog();
            var state = NewGame();
            AdvanceToShop(state);

            var events0 = Submit(state, new EndShopCommand(0));
            AssertNoRejections(events0);
            Assert.AreEqual(SlotType.Shop, state.CurrentSlotType, "still waiting on P1");

            var events1 = Submit(state, new EndShopCommand(1));
            AssertNoRejections(events1);
            Assert.AreEqual(SlotType.Action, state.CurrentSlotType, "both ready -> rotation advances");
            foreach (var p in state.Players)
                Assert.AreEqual(0, p.PackStock.Count, "the lineup is cleared on leaving the shop");
        }

        [Test]
        public void ShopCommands_RejectedOutsideShopPhase()
        {
            var state = NewGame(); // still in the opening Action slot

            AssertRejected(Submit(state, new BuyPackCommand(0, "free")));
            AssertRejected(Submit(state, new RemoveCardFromDeckCommand(0, DeckCardInstanceId: 1)));
            AssertRejected(Submit(state, new EndShopCommand(0)));
        }

        [Test]
        public void Shop_EnteringPhase_SetsTheShopDeadline()
        {
            ConfigureShopCatalog();
            var state = NewGame();
            var before = System.DateTime.UtcNow;
            AdvanceToShop(state);

            Assert.IsTrue(state.ShopDeadlineUtc.HasValue);
            Assert.IsTrue(state.InterludeOpensUtc.HasValue, "the shop opens after a short post-combat pause");
            var pause = state.InterludeOpensUtc.Value - before;
            Assert.Greater(pause.TotalSeconds, 0, "the pause is still ahead when the phase begins");
            Assert.LessOrEqual(pause.TotalSeconds, 10, "and it's brief");
            var shoppingTime = state.ShopDeadlineUtc.Value - state.InterludeOpensUtc.Value;
            Assert.AreEqual(CommandResolver.ShopTimeLimitSeconds, shoppingTime.TotalSeconds, 0.001,
                "a full shop timer's worth of shopping, counted from when the shop actually opens");
        }

        [Test]
        public void ForceEndShop_BeforeDeadline_IsANoOp()
        {
            ConfigureShopCatalog();
            var state = NewGame();
            AdvanceToShop(state);

            var events = Submit(state, new ForceEndShopCommand());

            AssertNoRejections(events);
            Assert.AreEqual(SlotType.Shop, state.CurrentSlotType, "deadline hasn't passed yet");
            Assert.IsFalse(state.Players[0].ShopReady);
        }

        [Test]
        public void ForceEndShop_AfterDeadline_AdvancesEvenIfNeitherPlayerIsReady()
        {
            ConfigureShopCatalog();
            var state = NewGame();
            AdvanceToShop(state);
            state.ShopDeadlineUtc = System.DateTime.UtcNow.AddSeconds(-1); // simulate time running out

            var events = Submit(state, new ForceEndShopCommand());

            AssertNoRejections(events);
            Assert.AreEqual(SlotType.Action, state.CurrentSlotType, "timeout advances regardless of ShopReady");
            Assert.IsNull(state.ShopDeadlineUtc, "cleared on leaving the shop");
            Assert.IsNull(state.InterludeOpensUtc, "and so is the opening pause");
            foreach (var p in state.Players)
                Assert.AreEqual(0, p.PackStock.Count);
        }

        [Test]
        public void ShopCommands_RejectedOnceAlreadyReady()
        {
            ConfigureShopCatalog();
            var state = NewShopGame();
            AdvanceToShop(state);
            var p0 = state.Players[0];

            Submit(state, new EndShopCommand(0));
            var events = Submit(state, new BuyPackCommand(0, "free"));

            AssertRejected(events);
        }

        // ---------- Guards ----------

        [Test]
        public void Commands_RejectedAfterGameOver()
        {
            var state = NewGame();
            state.Players[1].Health = 0;

            AssertRejected(Submit(state, new EndPhaseCommand(0)));
            var card = state.Players[0].cardsInHand[0];
            AssertRejected(Submit(state, new PlayCardCommand(0, card.InstanceId, LaneIndex: 0)));
        }

        [Test]
        public void DrawCard_EmptyDeckWithNothingToConjureIsSafeNoOp()
        {
            // No catalog configured, so the empty-pile conjure has no commons to
            // draw from — it must degrade to doing nothing, not throw.
            var state = NewGame();
            state.Players[0].Deck.Clear();
            state.Players[1].Deck.Clear();

            Submit(state, new EndPhaseCommand(0));
            Submit(state, new EndPhaseCommand(1));
            Submit(state, new EndPhaseCommand(1));
            var events = Submit(state, new EndPhaseCommand(0));

            AssertNoRejections(events);
            Assert.AreEqual(0, events.OfType<CardDrawnEvent>().Count(), "nothing left to draw");
            Assert.AreEqual(0, events.OfType<CardConjuredEvent>().Count(), "and nothing to conjure");
        }

        [Test]
        public void DrawCard_EmptyDeckConjuresARandomCommon()
        {
            // A catalog with one common and one rare: the empty-pile draw must
            // only ever produce the common.
            var common = ScriptableObject.CreateInstance<GuyCardDefinition>();
            common.CardId = "a_common";
            common.Rarity = Rarity.Common;
            var rare = ScriptableObject.CreateInstance<GuyCardDefinition>();
            rare.CardId = "a_rare";
            rare.Rarity = Rarity.Rare;
            CardCatalogRuntime.Configure(new CardDefinition[] { common, rare });

            var state = NewGame();
            var p0 = state.Players[0];
            p0.Deck.Clear();
            p0.cardsInHand.Clear();

            Submit(state, new EndPhaseCommand(0));   // settle; the opening stretch draws nothing
            p0.Deck.Clear();
            p0.cardsInHand.Clear();

            // Walk to the next stretch's draw step (after the combat), where P0 draws.
            Submit(state, new EndPhaseCommand(1));
            Submit(state, new EndPhaseCommand(1));
            var turnEvents = Submit(state, new EndPhaseCommand(0));    // -> Combat -> draw step

            var conjured = turnEvents.OfType<CardConjuredEvent>().Where(e => e.PlayerId == 0).ToList();
            Assert.IsNotEmpty(conjured, "an empty pile conjures instead of drawing nothing");
            foreach (var e in conjured)
                Assert.AreEqual("a_common", e.DefinitionId, "only commons come off an empty pile");
            Assert.IsTrue(p0.cardsInHand.Exists(c => c.DefinitionId == "a_common"), "it lands in hand");
        }
    }
}
