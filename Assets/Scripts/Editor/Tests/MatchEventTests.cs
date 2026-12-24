using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Game.Cards;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Lanes;
using Game.Core.MatchEvents;
using Game.Core.Server;
using Game.Core.State;
using UnityEngine;

namespace Game.Core.Tests
{
    /// <summary>
    /// Match events: the interlude that "just happens". One rotation in four ends
    /// in an event (augment, shop, event, shop — Rotation.InterludeCycle); it resolves for
    /// both players at once and the match moves on without any input, unless the
    /// event handed out packs to open (Bountiful).
    /// </summary>
    public class MatchEventTests
    {
        [TearDown]
        public void Reset()
        {
            MatchEventCatalog.Configure(null);
            CardCatalogRuntime.Configure(null);
        }

        // ---------- setup ----------

        private static readonly int AugmentRotation = Array.IndexOf(Rotation.InterludeCycle, SlotType.Augment);
        private static readonly int EventRotation = Array.IndexOf(Rotation.InterludeCycle, SlotType.Event);
        private static readonly int ShopRotation = Array.IndexOf(Rotation.InterludeCycle, SlotType.Shop);

        /// Plain 2/2 guys with no abilities, so a test measures the event and nothing else.
        private static void ConfigureVanillaGuys(int count = 12)
        {
            var defs = new List<CardDefinition>();
            for (int i = 0; i < count; i++)
            {
                var def = ScriptableObject.CreateInstance<GuyCardDefinition>();
                def.CardId = $"event_guy_{i}";
                def.EnergyCost = 0;
                def.BaseAttack = 2;
                def.BaseHealth = 2;
                defs.Add(def);
            }
            CardCatalogRuntime.Configure(defs);
        }

        /// A started match with every lane wiped back to plain.
        private static GameState NewGame(int seed = 42)
        {
            ConfigureVanillaGuys();
            var state = new GameState(seed);
            CommandResolver.Resolve(state, new StartGameCommand(0));
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            return state;
        }

        /// <summary>
        /// A started match (lanes plain) with its rotation counter moved to
        /// <paramref name="rotation"/> and walked to that rotation's last action
        /// slot — one EndPhase (FinishRotation) away from its interlude.
        /// </summary>
        private static GameState NewGameAtEndOfRotation(int rotation, int seed = 42)
        {
            var state = NewGame(seed);
            state.RotationIndex = rotation;

            foreach (int p in new[] { 0, 1, 1, 0, 1, 0, 0 })
                CommandResolver.Resolve(state, new EndPhaseCommand(p));

            Assert.AreEqual(8, state.SlotIndex, "parked on the rotation's last action slot");
            return state;
        }

        /// The rotation's final EndPhase: the second combat, then the interlude.
        private static List<GameEvent> FinishRotation(GameState state) =>
            CommandResolver.Resolve(state, new EndPhaseCommand(state.ActivePlayerId));

        /// How many lanes a fresh match deals an effect onto.
        private static int LanesDealtAtMatchStart()
        {
            ConfigureVanillaGuys();
            var fresh = new GameState(42);
            CommandResolver.Resolve(fresh, new StartGameCommand(0));
            return fresh.Lanes.Count(l => l.LaneTypeId != null);
        }

        /// Puts a guy straight into a lane slot, bypassing commands/energy.
        private static CardInstance Deploy(GameState state, int playerId, int laneIndex, int slot,
                                           int attack = 2, int health = 2)
        {
            var card = new CardInstance
            {
                InstanceId = state.NextCardInstanceId++,
                DefinitionId = "event_guy_0",
                OwnerId = playerId,
                CurrentAttack = attack,
                CurrentHealth = health,
                MaxHealth = health,
            };
            state.Lanes[laneIndex].SublaneOf(playerId).Place(card, slot);
            return card;
        }

        // ---------- the cycle ----------

        [Test]
        public void InterludeCycle_IsAugmentShopEventShop_Repeating()
        {
            Assert.AreEqual(SlotType.Augment, Rotation.InterludeFor(0));
            Assert.AreEqual(SlotType.Shop, Rotation.InterludeFor(1));
            Assert.AreEqual(SlotType.Event, Rotation.InterludeFor(2));
            Assert.AreEqual(SlotType.Shop, Rotation.InterludeFor(3));
            Assert.AreEqual(SlotType.Augment, Rotation.InterludeFor(4));
            Assert.AreEqual(SlotType.Shop, Rotation.InterludeFor(5));
        }

        [Test]
        public void EventRotation_FiresExactlyOneEvent_ThenMovesOnWithoutInput()
        {
            // Every event but Bountiful, the one that hands over something to open.
            MatchEventCatalog.Configure(MatchEventCatalog.All.Where(e => e.FreePackForEach == null));
            var state = NewGameAtEndOfRotation(EventRotation);

            var events = FinishRotation(state);

            var fired = events.OfType<EventTriggeredEvent>().ToList();
            Assert.AreEqual(1, fired.Count, "exactly one event per event rotation");
            Assert.IsNotNull(MatchEventCatalog.Get(fired[0].EventId), "rolled from the catalog");
            Assert.AreEqual(EventRotation + 1, state.RotationIndex, "no input needed — straight into the next rotation");
            Assert.AreEqual(SlotType.Action, state.CurrentSlotType);
            Assert.AreEqual(0, state.ActivePlayerId);
            foreach (var p in state.Players)
            {
                CollectionAssert.IsEmpty(p.PackStock, "an event rotation opens no shop");
                CollectionAssert.IsEmpty(p.AugmentOffers, "and offers no augment");
            }
        }

        [Test]
        public void AugmentAndShopRotations_FireNoEvent()
        {
            foreach (int rotation in new[] { AugmentRotation, ShopRotation })
            {
                var state = NewGameAtEndOfRotation(rotation);

                var events = FinishRotation(state);

                Assert.IsFalse(events.OfType<EventTriggeredEvent>().Any(),
                    $"rotation {rotation} isn't an event rotation");
            }
        }

        [Test]
        public void Catalog_ShipsTheFourEvents()
        {
            foreach (var id in new[] { "abundance", "energize", "lane_randomize", "bountiful" })
                Assert.IsNotNull(MatchEventCatalog.Get(id), $"'{id}' must be a real event");
        }

        // ---------- Bountiful ----------

        private static GameState NewGameAtBountiful(out List<GameEvent> events)
        {
            MatchEventCatalog.Configure(new[] { MatchEventCatalog.Bountiful });
            var state = NewGameAtEndOfRotation(EventRotation);
            events = FinishRotation(state);
            return state;
        }

        [Test]
        public void Bountiful_OpensAFreeLegendaryPackForBoth_AndWaitsOnTheEvent()
        {
            var state = NewGameAtBountiful(out var events);

            Assert.AreEqual(SlotType.Event, state.CurrentSlotType, "parked until the packs are dealt with");
            foreach (var p in state.Players)
            {
                Assert.AreEqual("legendary", p.OpenPackId);
                Assert.AreEqual(4, p.OpenPack.Count);
                CollectionAssert.IsEmpty(p.PackStock, "it is not a shop");
            }
            var opened = events.OfType<PackOpenedEvent>().ToList();
            Assert.AreEqual(2, opened.Count);
            Assert.IsTrue(opened.All(e => e.Cost == 0), "free");
            Assert.AreEqual(CommandResolver.EventPackTimeLimitSeconds,
                (state.ShopDeadlineUtc.Value - state.InterludeOpensUtc.Value).TotalSeconds, 0.001);
        }

        [Test]
        public void Bountiful_MovesOnOnceBothPacksAreDealtWith()
        {
            var state = NewGameAtBountiful(out _);
            var p0 = state.Players[0];
            var wanted = p0.OpenPack.Take(2).Select(c => c.InstanceId).ToArray();

            CommandResolver.Resolve(state, new ResolvePackCommand(0, wanted));
            Assert.AreEqual(SlotType.Event, state.CurrentSlotType, "still waiting on P1");
            foreach (int id in wanted)
                Assert.IsTrue(p0.Deck.Exists(c => c.InstanceId == id), "kept cards go into the deck");
            var again = CommandResolver.Resolve(state, new ResolvePackCommand(0, new int[0]));
            Assert.IsTrue(again.OfType<CommandRejectedEvent>().Any(), "one pack each");

            CommandResolver.Resolve(state, new ResolvePackCommand(1, new int[0]));

            Assert.AreEqual(SlotType.Action, state.CurrentSlotType, "straight into the next rotation");
            Assert.AreEqual(EventRotation + 1, state.RotationIndex);
            Assert.IsNull(state.ShopDeadlineUtc);
            Assert.IsNull(state.InterludeOpensUtc);
        }

        [Test]
        public void Bountiful_WhenTimeRunsOut_AddsWhatWasSelected()
        {
            var state = NewGameAtBountiful(out _);
            int picked = state.Players[0].OpenPack[0].InstanceId;
            CommandResolver.Resolve(state, new SelectPackCardsCommand(0, new[] { picked }));

            CommandResolver.Resolve(state, new ForceEndShopCommand());
            Assert.AreEqual(SlotType.Event, state.CurrentSlotType, "not yet");

            state.ShopDeadlineUtc = DateTime.UtcNow.AddSeconds(-1);
            var events = CommandResolver.Resolve(state, new ForceEndShopCommand());

            Assert.AreEqual(SlotType.Action, state.CurrentSlotType);
            var kept = events.OfType<PackResolvedEvent>().ToDictionary(e => e.PlayerId, e => e.KeptCount);
            Assert.AreEqual(1, kept[0], "the card P0 had selected");
            Assert.AreEqual(0, kept[1]);
            foreach (var p in state.Players) CollectionAssert.IsEmpty(p.OpenPack);
        }

        [Test]
        public void Bountiful_SellsNothing()
        {
            var state = NewGameAtBountiful(out _);

            foreach (Command shopOnly in new Command[]
                     { new EndShopCommand(0), new BuyPackCommand(0, "legendary"), new RerollShopSlotCommand(0, 0) })
                Assert.IsTrue(CommandResolver.Resolve(state, shopOnly).OfType<CommandRejectedEvent>().Any(),
                    $"{shopOnly.GetType().Name} is for the shop");
        }

        [Test]
        public void Bountiful_WithNoCardsToOpen_DoesNotStrandTheMatch()
        {
            MatchEventCatalog.Configure(new[] { MatchEventCatalog.Bountiful });
            var state = NewGameAtEndOfRotation(EventRotation);
            CardCatalogRuntime.Configure(null);

            FinishRotation(state);

            Assert.AreEqual(SlotType.Action, state.CurrentSlotType);
        }

        // ---------- Abundance ----------

        [Test]
        public void Abundance_EveryoneDrawsTwo()
        {
            MatchEventCatalog.Configure(new[] { MatchEventCatalog.Abundance });
            var state = NewGameAtEndOfRotation(EventRotation);
            var handsBefore = state.Players.Select(p => p.cardsInHand.Count).ToArray();

            FinishRotation(state);

            Assert.AreEqual(handsBefore[0] + 2 + 1, state.Players[0].cardsInHand.Count,
                "P0: two from Abundance, one from the draw step right after");
            Assert.AreEqual(handsBefore[1] + 2 + 1, state.Players[1].cardsInHand.Count,
                "P1: two from Abundance, one from the same draw step");
        }

        // ---------- Energize ----------

        [Test]
        public void Energize_EveryoneGainsAMaxEnergy_UsableRightAway()
        {
            MatchEventCatalog.Configure(new[] { MatchEventCatalog.Energize });
            var state = NewGameAtEndOfRotation(EventRotation);
            var capsBefore = state.Players.Select(p => p.EnergyPerTurn).ToArray();

            FinishRotation(state);

            foreach (var p in state.Players)
            {
                Assert.AreEqual(capsBefore[p.Id] + 1 + 1, p.EnergyPerTurn,
                    $"P{p.Id}: +1 from the combat's energy block, +1 more from Energize");
                Assert.AreEqual(p.EnergyPerTurn, p.CurrentEnergy, $"P{p.Id}: the new point is usable straight away");
            }
        }

        [Test]
        public void Energize_IsPermanent_LaterBlocksGrowFromTheNewCap()
        {
            MatchEventCatalog.Configure(new[] { MatchEventCatalog.Energize });
            var state = NewGameAtEndOfRotation(EventRotation);
            FinishRotation(state);
            var capsAfterEvent = state.Players.Select(p => p.EnergyPerTurn).ToArray();

            // The next rotation's first stretch — P0 P1 P1 P0 — then its combat.
            foreach (int p in new[] { 0, 1, 1, 0 })
                CommandResolver.Resolve(state, new EndPhaseCommand(p));

            foreach (var p in state.Players)
                Assert.AreEqual(capsAfterEvent[p.Id] + 1, p.EnergyPerTurn,
                    $"P{p.Id}: the bonus stays, and normal growth carries on from it");
        }

        // ---------- Lane Randomize ----------

        [Test]
        public void LaneRandomize_DealsAFreshSetOfLanes_LikeMatchStart()
        {
            MatchEventCatalog.Configure(new[] { MatchEventCatalog.LaneRandomize });
            var state = NewGameAtEndOfRotation(EventRotation);   // every lane plain

            FinishRotation(state);

            var typed = state.Lanes.Where(l => l.LaneTypeId != null).Select(l => l.LaneTypeId).ToList();
            Assert.AreEqual(LanesDealtAtMatchStart(), typed.Count,
                "as many special lanes as match start deals");
            CollectionAssert.AllItemsAreUnique(typed, "distinct lane types, as at match start");
            foreach (var id in typed)
                Assert.IsNotNull(LaneCatalog.Get(id), $"'{id}' must be a real lane type");
        }

        [Test]
        public void LaneRandomize_ReplacesTheOldLanes_RatherThanAddingToThem()
        {
            MatchEventCatalog.Configure(new[] { MatchEventCatalog.LaneRandomize });
            var state = NewGameAtEndOfRotation(EventRotation);
            foreach (var lane in state.Lanes) lane.LaneTypeId = LaneCatalog.Library.Id;   // every lane has an effect

            FinishRotation(state);

            Assert.AreEqual(LanesDealtAtMatchStart(), state.Lanes.Count(l => l.LaneTypeId != null),
                "the old effects are wiped before the new ones are dealt");
        }

        [Test]
        public void ClearLaneType_LiftsAWitheringDebuff()
        {
            var state = NewGame();
            var guy = Deploy(state, playerId: 0, laneIndex: 1, slot: 0);
            var events = new List<GameEvent>();
            CommandResolver.ApplyLaneTypeTo(state.Lanes[1], LaneCatalog.Withering, events);
            Assert.AreEqual(1, guy.CurrentAttack, "precondition: 2/2 withered to 1/1");

            CommandResolver.ClearLaneType(state.Lanes[1], events);

            Assert.IsNull(state.Lanes[1].LaneTypeId, "back to a plain lane");
            Assert.AreEqual(2, guy.CurrentAttack, "the attack comes back");
            Assert.AreEqual(2, guy.MaxHealth);
            Assert.AreEqual(2, guy.CurrentHealth, "and so does the health it took");
        }

        [Test]
        public void ClearLaneType_TrimsABulwarkGuyBackToItsOwnHealth()
        {
            var state = NewGame();
            var guy = Deploy(state, playerId: 1, laneIndex: 2, slot: 0);
            var events = new List<GameEvent>();
            CommandResolver.ApplyLaneTypeTo(state.Lanes[2], LaneCatalog.Bulwark, events);   // 2/2 -> 2/4

            CommandResolver.ClearLaneType(state.Lanes[2], events);

            Assert.AreEqual(2, guy.MaxHealth, "the +2 max health goes with the lane");
            Assert.AreEqual(2, guy.CurrentHealth);
        }

        [Test]
        public void ClearLaneType_LosingABulwarkBonus_NeverKillsAHurtGuy()
        {
            var state = NewGame();
            var guy = Deploy(state, playerId: 1, laneIndex: 2, slot: 0);
            var events = new List<GameEvent>();
            CommandResolver.ApplyLaneTypeTo(state.Lanes[2], LaneCatalog.Bulwark, events);   // 2/2 -> 2/4
            guy.CurrentHealth = 1;   // took 3 damage while it stood there

            CommandResolver.ClearLaneType(state.Lanes[2], events);

            Assert.AreEqual(2, guy.MaxHealth);
            Assert.AreEqual(1, guy.CurrentHealth, "losing a bonus deals no damage");
            Assert.AreSame(guy, state.Lanes[2].SublaneOf(1).Slots[0], "still standing");
        }
    }
}
