namespace Game.Core.State
{
    // Draft is appended last so the existing values keep their ordinals. It is
    // NOT a slot in the Rotation table below — it's a one-time opening ceremony
    // reported by GameState.CurrentSlotType while GameState.InDraft is set (see
    // CommandResolver's keep-4-cut-4 phase), never reached by AdvanceSlot.
    public enum SlotType { Action, Combat, Event, Shop, Augment, Draft }

    public readonly struct Slot
    {
        public SlotType Type { get; }
        public int PlayerId { get; }   // -1 for system slots (Combat, Event, ...)

        public Slot(SlotType type, int playerId = -1)
        {
            Type = type;
            PlayerId = playerId;
        }
    }

    public static class Rotation
    {
        public static readonly Slot[] Slots =
        {
            new(SlotType.Action, 0), new(SlotType.Action, 1),
            new(SlotType.Action, 1), new(SlotType.Action, 0),
            new(SlotType.Combat),
            new(SlotType.Action, 1), new(SlotType.Action, 0),
            new(SlotType.Action, 0), new(SlotType.Action, 1),
            new(SlotType.Combat),
            // The rotation's tail: exactly ONE of these runs each rotation —
            // whichever InterludeCycle names — and the other two pass straight
            // through, so their order here doesn't matter.
            new(SlotType.Augment),
            new(SlotType.Event),
            new(SlotType.Shop),
        };

        public static int Length => Slots.Length;

        /// <summary>
        /// Which interlude each rotation ends in, cycling: augment, shop, event,
        /// shop, then augment again, and so on — the shop comes every other
        /// rotation, with augments and events taking turns in between. Reorder
        /// (or repeat) entries to change the rhythm without touching the resolver.
        /// </summary>
        public static readonly SlotType[] InterludeCycle =
            { SlotType.Augment, SlotType.Shop, SlotType.Event, SlotType.Shop };

        public static SlotType InterludeFor(int rotationIndex)
        {
            int n = InterludeCycle.Length;
            return InterludeCycle[((rotationIndex % n) + n) % n];
        }

        /// <summary>
        /// True for a player's first action slot in each stretch between system
        /// slots (Combat/Event/...); false for that player's second (or later)
        /// action slot in the same stretch. Guy cards are only playable on a
        /// "main" slot — a player's other slots in the stretch are spell-only.
        /// Derived once from the static rotation table, since it never changes
        /// between cycles (indices repeat identically every RotationIndex).
        /// </summary>
        public static readonly bool[] IsMainActionSlot = ComputeMainActionSlots();

        /// <summary>
        /// True for the first action slot of each stretch — where the DRAW STEP
        /// happens: both players draw, before anyone acts (like Magic's draw step,
        /// but shared). So P0 P1 P1 P0 reads "draw, P0 P1 P1 P0", and the stretch
        /// after a combat or interlude opens with its own draw.
        /// </summary>
        public static readonly bool[] IsDrawStepSlot = ComputeDrawStepSlots();

        static bool[] ComputeDrawStepSlots()
        {
            var result = new bool[Slots.Length];
            for (int i = 0; i < Slots.Length; i++)
                result[i] = Slots[i].Type == SlotType.Action &&
                            (i == 0 || Slots[i - 1].Type != SlotType.Action);
            return result;
        }

        static bool[] ComputeMainActionSlots()
        {
            var result = new bool[Slots.Length];
            var seenThisStretch = new bool[2];

            for (int i = 0; i < Slots.Length; i++)
            {
                var slot = Slots[i];
                if (slot.Type != SlotType.Action)
                {
                    seenThisStretch[0] = seenThisStretch[1] = false;
                    continue;
                }

                result[i] = !seenThisStretch[slot.PlayerId];
                seenThisStretch[slot.PlayerId] = true;
            }

            return result;
        }
    }
}