using System.Collections.Generic;
using Game.Cards;
using Game.Core.Server;
using Game.Core.State;

namespace Game.Core.Packs
{
    /// <summary>
    /// What a pack is worth, and therefore what it costs.
    ///
    ///     price = SUM over slots( slotEV * realization(keep) * slot.Mult ) * pack.Markup
    ///     rounded to the nearest 25
    ///
    /// <b>slotEV</b> is the average <see cref="CardDefinition.GoldCost"/> of the cards
    /// that actually match the slot — pool-derived, not model-derived. Every card
    /// already carries a price written by <c>cost_check.py --apply-gold</c>, so there is
    /// no second costing model to keep in step: rebalance a card and every pack holding
    /// it reprices itself.
    ///
    /// <b>realization</b> is a correction, not a discount. You don't keep everything a
    /// pack gives you, so you don't realise its full value. It falls out of the keep
    /// mode and is never authored.
    ///
    /// <b>Markup</b> is the one authored dial: 1.0 means "costs exactly what it is
    /// worth". That is the slider Pack Studio shows.
    ///
    /// A <see cref="PackDefinition.OneTribe"/> pack is worth the average over the tribes
    /// it could come out as, since the tribe isn't known until it is bought.
    ///
    /// The dials below live in C# rather than tools/costing.json because the game needs
    /// them at RUNTIME — a pack's worth depends on the cards that exist right now, and
    /// for an in-class slot on the hero opening it.
    /// </summary>
    public static class PackPricing
    {
        // --- easily changeable ---------------------------------------------

        /// <summary>Prices snap to this, so they always read as round numbers.</summary>
        public const int RoundTo = 25;

        /// <summary>You keep everything: full value.</summary>
        public const float RealizationAuto = 1.00f;

        /// <summary>Tick what you want, bin the rest — you realise about three
        /// quarters of what a pack hands you.</summary>
        public const float RealizationAny = 0.75f;

        /// <summary>Forced to take it, dud or not: worth less than choosing.</summary>
        public const float RealizationExactly = 0.60f;

        /// <summary>Best-of-k is worth more than one random card. The first extra
        /// candidate is the big jump; each one after adds less, so this is a flat
        /// step rather than anything cleverer until playtesting says otherwise.</summary>
        public const float PickOneBonusPerExtraCandidate = 0.15f;

        // --- realization ----------------------------------------------------

        /// <summary>How much of a slot's gross value the player actually keeps.</summary>
        public static float Realization(PackSlot slot)
        {
            if (slot == null) return RealizationAny;
            switch (slot.Keep)
            {
                case KeepMode.Auto:
                    return RealizationAuto;
                case KeepMode.Exactly:
                    return RealizationExactly;
                case KeepMode.PickOne:
                {
                    int candidates = System.Math.Max(1, slot.KeepCount);
                    return 1f + PickOneBonusPerExtraCandidate * (candidates - 1);
                }
                case KeepMode.AtMost:
                    // The slot still shows one card, so the cap changes nothing
                    // about this slot alone — it reads exactly like Any.
                    return RealizationAny;
                default:
                    return RealizationAny;
            }
        }

        // --- the pieces -------------------------------------------------------

        /// <summary>
        /// The average gold value of the cards this slot could roll, before keep
        /// mode and multipliers. 0 when nothing matches — a dead filter is worth
        /// nothing, which is the honest answer and shows up loudly in the audit.
        /// <paramref name="tribe"/> values it as if the pack had rolled that tribe.
        /// </summary>
        public static float SlotEV(PackSlot slot, PackContext ctx, string tribe = null)
        {
            if (slot == null || !slot.IsCardSlot) return NonCardValue(slot);

            var matches = PackRoller.BuildPool(slot, ctx, tribe);
            if (matches.Count == 0) return 0f;

            // Weighted by rarity when the slot biases its roll, because a slot that
            // mostly rolls Commons is not worth the average of its whole pool.
            if (slot.Weights != null && slot.Weights.Count > 0)
            {
                float total = 0f, weighted = 0f;
                foreach (var pair in slot.Weights)
                {
                    if (pair.Value <= 0) continue;
                    float average = AverageGold(matches, pair.Key);
                    if (average < 0f) continue;     // that rarity can't come up at all
                    total += pair.Value;
                    weighted += pair.Value * average;
                }
                if (total > 0f) return weighted / total;
            }

            float sum = 0f;
            foreach (var def in matches) sum += def.GoldCost;
            return sum / matches.Count;
        }

        /// <summary>What a non-card slot is worth. Gold is worth its face value;
        /// the rest are placeholders until those payloads actually pay out.</summary>
        static float NonCardValue(PackSlot slot)
        {
            if (slot == null) return 0f;
            switch (slot.Payload)
            {
                case SlotPayload.Gold: return slot.GoldAmount;
                case SlotPayload.Pack:
                {
                    var nested = PackCatalog.Get(slot.NestedPackId);
                    return nested == null ? 0f : nested.GoldCost;
                }
                default: return 0f;     // augment / max energy: not priced yet
            }
        }

        /// <summary>Average gold of the matches at one rarity, or -1 if there are
        /// none (so an unreachable weight drops out instead of counting as free).</summary>
        static float AverageGold(List<CardDefinition> matches, Rarity rarity)
        {
            float sum = 0f;
            int count = 0;
            foreach (var def in matches)
                if (def.Rarity == rarity) { sum += def.GoldCost; count++; }
            return count == 0 ? -1f : sum / count;
        }

        /// <summary>The tribes to average over: the ones a one-tribe pack could
        /// roll, or a single null ("no tribe") for every other pack. Empty when a
        /// one-tribe pack has no tribe to offer, which makes it worth nothing.</summary>
        static List<string> TribesToAverage(PackDefinition pack, PackContext ctx) =>
            pack.OneTribe ? PackRoller.TribesFor(pack, ctx) : new List<string> { null };

        // --- the price ---------------------------------------------------------

        /// <summary>
        /// What this pack costs the given player. An authored
        /// <see cref="PackDefinition.PriceOverride"/> always wins, so a pack can still
        /// be pinned (the free pack is pinned to 0).
        ///
        /// Pass a null context for the GLOBAL price — measured over every card rather
        /// than one hero's pool. That is the right number for a pack whose slots don't
        /// use the hero-pool filter, and the only one available where no player is
        /// known.
        /// </summary>
        public static int PriceFor(PackDefinition pack, PackContext ctx)
        {
            if (pack == null) return 0;
            if (pack.PriceOverride.HasValue) return pack.PriceOverride.Value;

            var tribes = TribesToAverage(pack, ctx);
            if (tribes.Count == 0) return 0;

            float total = 0f;
            foreach (string tribe in tribes)
                foreach (var slot in pack.Slots)
                {
                    float value = SlotEV(slot, ctx, tribe) * Realization(slot) * slot.Mult;
                    // PickOne shows several candidates but hands over ONE, so the extra
                    // candidates are already paid for by the realization bonus above.
                    total += value;
                }
            return Round(total / tribes.Count * pack.Markup);
        }

        /// <summary>Snap to <see cref="RoundTo"/>, never below zero.</summary>
        public static int Round(float amount)
        {
            if (amount <= 0f) return 0;
            int snapped = (int)System.Math.Round(amount / RoundTo,
                System.MidpointRounding.AwayFromZero) * RoundTo;
            return System.Math.Max(0, snapped);
        }

        // --- audit --------------------------------------------------------------

        /// <summary>One slot's pricing, broken out for the dev panel and the audit.</summary>
        public struct SlotReport
        {
            public int Index;
            /// <summary>For a one-tribe pack: the total across the tribes it could roll.</summary>
            public int MatchCount;
            public float Ev;
            public float Realization;
            public float Mult;
            public float Value;
            public string Problem;
        }

        /// <summary>
        /// Line-by-line pricing for one pack, so the dev panel can show WHY a pack
        /// costs what it does and which slots have nothing behind them.
        /// </summary>
        public static List<SlotReport> Explain(PackDefinition pack, PackContext ctx)
        {
            var rows = new List<SlotReport>();
            if (pack == null) return rows;
            var tribes = TribesToAverage(pack, ctx);
            for (int i = 0; i < pack.Slots.Count; i++)
            {
                var slot = pack.Slots[i];
                int matches = 0;
                float ev = 0f;
                foreach (string tribe in tribes)
                {
                    if (slot.IsCardSlot) matches += PackRoller.BuildPool(slot, ctx, tribe).Count;
                    ev += SlotEV(slot, ctx, tribe) / tribes.Count;
                }
                float realization = Realization(slot);
                rows.Add(new SlotReport
                {
                    Index = i,
                    MatchCount = matches,
                    Ev = ev,
                    Realization = realization,
                    Mult = slot.Mult,
                    Value = ev * realization * slot.Mult,
                    Problem = slot.IsCardSlot && matches == 0
                        ? "nothing matches this filter"
                        : null,
                });
            }
            return rows;
        }
    }
}
