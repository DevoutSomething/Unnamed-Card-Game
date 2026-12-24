using System;
using Newtonsoft.Json;

namespace Game.Core.State
{
    public class GameState
    {
        /// <summary>The size of the board in a real match. The board screen is built
        /// from the same numbers. Easily changeable.</summary>
        public const int DefaultLaneCount = 4;
        public const int DefaultSlotsPerSide = 2;   // per lane: front and back

        public int Seed { get; }
        public Player[] Players { get; }
        public Lane[] Lanes { get; }

        /// <summary>Set while CurrentSlotType is Shop: the wall-clock time both
        /// players' shopping window closes, past which CommandResolver
        /// force-advances the rotation regardless of ShopReady. Null outside
        /// the shop phase, except while an event waits for its free packs to be
        /// picked through (Bountiful), which runs on this same clock. Compared against DateTime.UtcNow on whichever side
        /// is authoritative (the host, online; the local resolver, hot-seat) —
        /// never trusted from a client's own clock.</summary>
        public DateTime? ShopDeadlineUtc { get; set; }

        /// <summary>Set while CurrentSlotType is Augment: the wall-clock time the
        /// pick window closes, past which CommandResolver auto-picks for anyone
        /// who hasn't chosen. Null outside the augment phase. Compared against
        /// DateTime.UtcNow on whichever side is authoritative — never trusted
        /// from a client's own clock.</summary>
        public DateTime? AugmentDeadlineUtc { get; set; }

        /// <summary>Set while a Shop or Augment phase, or an event's free packs, is live: the wall-clock time
        /// its screen actually opens. Until then clients keep the board up so the
        /// players can see what the combat that just ended did. That phase's
        /// deadline counts from this moment, so the pause never eats into shopping
        /// or picking time. Null outside those phases.</summary>
        public DateTime? InterludeOpensUtc { get; set; }

        /// <summary>Set when a combat hands straight on to a player's turn: the
        /// wall-clock time that turn actually starts. Until then clients hold
        /// input and show a short "next turn" beat so the new turn reads as
        /// one. Null otherwise. Like InterludeOpensUtc, the authoritative side
        /// stamps it and clients only wait it out.</summary>
        public DateTime? NewTurnStartsUtc { get; set; }

        /// <summary>A local test match (hot-seat only — never online): unlocks
        /// testing aids such as the Test Pack in the shop.</summary>
        public bool TestMode { get; set; }

        /// <summary>A combat (and its energy refill + draws) has resolved, but someone
        /// owes a hand choice it caused (e.g. the Trasher's trash): the rotation is
        /// parked on the Combat slot until every choice is made — or times out —
        /// and only then moves on to the next turn.</summary>
        public bool AwaitingChoicesAfterCombat { get; set; }

        /// <summary>True while a post-combat turn start is still being held back
        /// (see NewTurnStartsUtc). A method, not a property, so it isn't sent
        /// over the wire as a stale snapshot.</summary>
        public bool IsNewTurnPending() =>
            NewTurnStartsUtc.HasValue && DateTime.UtcNow < NewTurnStartsUtc.Value;

        /// <summary>True during the one-time keep-4-cut-4 opening ceremony, before
        /// the first turn begins. While set, CurrentSlotType reports Draft even
        /// though SlotIndex still points at the opening Action slot underneath —
        /// the ceremony sits in front of the rotation, it isn't part of it.</summary>
        public bool InDraft { get; set; }

        /// <summary>True when both players draft at the same time, on one shared
        /// timer — online, where each has their own screen. False in hot-seat,
        /// where the one screen takes them in turn (P0 completes, then P1).
        /// Set from StartGameCommand.SimultaneousDraft.</summary>
        public bool SimultaneousDraft { get; set; }

        /// <summary>The player currently making their keep/cut picks: in a
        /// sequential draft the only one who may; in a simultaneous one just the
        /// lowest-id player still picking (what a single screen would show).
        /// -1 outside the draft.</summary>
        public int DraftingPlayerId { get; set; } = -1;

        /// <summary>Set while InDraft: the wall-clock time the draft window closes,
        /// past which CommandResolver auto-keeps the next cards for whoever is
        /// still picking. Sequential: a fresh window per player. Simultaneous: one
        /// window shared by both. Compared against DateTime.UtcNow on the
        /// authoritative side only — never a client's own clock.</summary>
        public DateTime? DraftDeadlineUtc { get; set; }

        // Rotation pointer. SlotIndex is the single source of truth for
        // "where are we in the turn structure" — everything else is derived.
        public int SlotIndex { get; set; }
        public int RotationIndex { get; set; }

        public SlotType CurrentSlotType => InDraft ? SlotType.Draft : Rotation.Slots[SlotIndex].Type;
        public int ActivePlayerId => Rotation.Slots[SlotIndex].PlayerId;

        /// <summary>True on the active player's first action slot in the current
        /// stretch between system slots; false on their bonus (spell-only) slots.</summary>
        public bool IsMainActionSlot => Rotation.IsMainActionSlot[SlotIndex];
        /// <summary>The first action slot of a stretch: both players draw here
        /// (Rotation.IsDrawStepSlot).</summary>
        public bool IsDrawStepSlot => Rotation.IsDrawStepSlot[SlotIndex];

        public bool IsGameOver =>
            Players[0].Health <= 0 || Players[1].Health <= 0;

        public Game.Core.Util.GameRng Rng { get; }

        public int NextCardInstanceId { get; set; } = 1;

        /// <summary>The live card with this instance id in any lane slot, or null.</summary>
        public CardInstance FindCardInLanes(int instanceId)
        {
            foreach (var lane in Lanes)
            {
                foreach (var card in lane.P1.Slots)
                    if (card != null && card.InstanceId == instanceId) return card;
                foreach (var card in lane.P2.Slots)
                    if (card != null && card.InstanceId == instanceId) return card;
            }
            return null;
        }

        public GameState(int seed, int laneCount = DefaultLaneCount, int slotsPerSide = DefaultSlotsPerSide)
        {
            Seed = seed;
            Rng = new Game.Core.Util.GameRng(seed);
            Players = new[] { new Player(0), new Player(1) };

            Lanes = new Lane[laneCount];
            for (int i = 0; i < Lanes.Length; i++)
            {
                Lanes[i] = new Lane(position: i, slotsPerSide: slotsPerSide);
            }

            // SlotIndex = 0 by default, which is P1's first action slot
            // per the Rotation table. RotationIndex = 0. Nothing else to do —
            // HandleStartGame sets these explicitly anyway.
        }

        /// <summary>
        /// Reconstructs a GameState wholesale from a network snapshot (see
        /// Game.Net.NetworkClientServer). Explicit and [JsonConstructor]-marked
        /// rather than relying on the constructor above plus post-construction
        /// property assignment: Newtonsoft only auto-populates properties left
        /// over by whichever constructor it picks, and Seed/Players/Lanes/Rng
        /// have no setters at all — this constructor is the one place they're
        /// assigned directly, so it must be handed every one of them.
        /// </summary>
        [JsonConstructor]
        private GameState(int seed, Player[] players, Lane[] lanes, Game.Core.Util.GameRng rng,
                           int slotIndex, int rotationIndex, int nextCardInstanceId)
        {
            Seed = seed;
            Players = players;
            Lanes = lanes;
            Rng = rng;
            SlotIndex = slotIndex;
            RotationIndex = rotationIndex;
            NextCardInstanceId = nextCardInstanceId;
        }
    }
}
