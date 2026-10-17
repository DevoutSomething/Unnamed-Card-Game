using System.Collections.Generic;
using Game.Cards;

namespace Game.Core.Packs
{
    /// <summary>
    /// A chance for one slot to become a different slot when the pack opens.
    /// Chance is in basis points (10000 = certain) because every roll in this
    /// game goes through GameRng, which deals in ints.
    ///
    /// Transmute chance is deliberately NOT priced into the pack — keep these
    /// small, so a pack's cost never quietly includes a jackpot you rarely see.
    /// </summary>
    public class SlotTransmute
    {
        public int ChanceBp;
        public PackSlot Into;
    }

    /// <summary>
    /// One position in a pack. What may fill it (<see cref="Filter"/>), how the
    /// roll is biased among the cards that qualify (<see cref="Weights"/>), and
    /// what the player may then do with it (<see cref="Keep"/>).
    ///
    /// Authored in Python; see docs/MAKING_PACKS.md. Pure data by design.
    /// </summary>
    public class PackSlot
    {
        public CardFilter Filter = new CardFilter();

        /// <summary>
        /// Rarity bias among the cards that pass the filter. Null = no bias at
        /// all: pick uniformly from everything that qualifies.
        ///
        /// Weights are relative to each other and to nothing else, so a pack
        /// that needs finer odds than 1% can simply use a per-mille scale, as
        /// the Free pack does. A rarity with no matching cards is dropped and
        /// the remaining weights are renormalized over what's left — the roll
        /// never produces an impossible outcome, and the roller logs that the
        /// weight was unreachable so the content gap stays visible.
        /// </summary>
        public Dictionary<Rarity, int> Weights;

        public KeepMode Keep = KeepMode.Any;
        /// <summary>The k in AtMost(k) / PickOne(k) / Exactly(k).</summary>
        public int KeepCount;

        /// <summary>Price lever for this slot alone, on top of the pack's markup.</summary>
        public float Mult = 1f;

        /// <summary>Whether a reroll effect may re-roll this slot.</summary>
        public bool Rerollable;

        /// <summary>Slots sharing a link name roll ONCE and all show the same
        /// card — the explicit exception to the no-duplicates rule, for packs
        /// that hand you two copies of something.</summary>
        public string Link;

        /// <summary>Lets this slot repeat a card another slot already rolled,
        /// even when the pack forbids duplicates.</summary>
        public bool AllowDuplicate;

        public List<SlotTransmute> Transmutes = new List<SlotTransmute>();

        // --- non-card payloads. Payload stays Card unless one is set. ---
        public SlotPayload Payload = SlotPayload.Card;
        public int GoldAmount;
        /// <summary>Augment id, or empty for a random one.</summary>
        public string AugmentId;
        public int MaxEnergyAmount;
        /// <summary>A pack inside a pack.</summary>
        public string NestedPackId;

        /// <summary>True if this slot rolls a card at all (the normal case).</summary>
        public bool IsCardSlot => Payload == SlotPayload.Card;

        /// <summary>How many cards this slot puts in front of the player.
        /// PickOne(3) shows three candidates and keeps one; everything else
        /// shows one.</summary>
        public int CandidateCount => Keep == KeepMode.PickOne && KeepCount > 0 ? KeepCount : 1;
    }
}
