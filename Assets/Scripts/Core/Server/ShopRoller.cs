using System.Collections.Generic;
using Game.Core.Packs;
using Game.Core.State;

namespace Game.Core.Server
{
    /// <summary>
    /// Fills the shop: one pack per authored slot
    /// (<see cref="PackCatalog.ShopSlots"/>), rolled for the player who is
    /// shopping. The pack equivalent of <see cref="PackRoller"/>, one level up
    /// — that one decides which CARDS a pack produces, this one decides which
    /// PACKS the shop produces.
    ///
    /// Everything random goes through <see cref="GameState.Rng"/>, so the host
    /// is the only authority and a guest has nothing to desync on.
    ///
    /// Same no-fallback rule as everywhere else in packs: a tier with no pack
    /// behind it is dropped and the remaining weights renormalized, and a slot
    /// whose pool matches nothing is simply left out of the lineup rather than
    /// filled with something the author didn't ask for. Both are reported.
    /// </summary>
    public static class ShopRoller
    {
        /// <summary>
        /// This player's whole lineup. <paramref name="offeredThisMatch"/> is
        /// the player's running list of packs they have already been shown; a
        /// pack marked OncePerMatch is skipped if it's in there, and every pack
        /// dealt is added to it (so it can't repeat inside one lineup either).
        ///
        /// Pool slots deal DIFFERENT packs: one shop shows the same pack twice
        /// only when a slot has nothing else it could hold.
        /// </summary>
        public static List<PackStockEntry> Roll(GameState state, Player player,
            List<string> offeredThisMatch, List<string> problems)
        {
            var lineup = new List<PackStockEntry>();
            if (state == null || player == null) return lineup;

            var slots = PackCatalog.ShopSlots;
            if (slots == null) return lineup;

            var context = new PackContext(state, player);

            for (int index = 0; index < slots.Count; index++)
            {
                var slot = slots[index];
                if (slot == null) continue;

                var pack = RollSlot(state, context, slot, slot.Pool, offeredThisMatch, problems, lineup);
                if (pack == null) continue;        // nothing qualifies: the slot stays empty

                offeredThisMatch?.Add(pack.Id);
                lineup.Add(Stock(index, slot, pack, player));
            }

            return lineup;
        }

        /// <summary>One slot's worth of stock entry, so a reroll builds the
        /// same thing a fresh shop does.</summary>
        public static PackStockEntry Stock(int slotIndex, ShopSlot slot,
            PackDefinition pack, Player player)
        {
            // A slot override is a flat number like the pack's own, so the
            // player's bonus applies to it the same way.
            int remaining = slot.StockOverride > 0
                ? System.Math.Max(1, slot.StockOverride + (player?.PackStockBonus ?? 0))
                : pack.StockFor(player);

            // One flag to check later: a locked slot is never rerollable,
            // whatever the author wrote.
            bool rerollable = slot.Rerollable && !slot.Locked;

            return new PackStockEntry
            {
                SlotIndex = slotIndex,
                PackId = pack.Id,
                Remaining = remaining,
                Free = slot.Free,
                Locked = slot.Locked,
                Rerollable = rerollable,
                // Same shape as stock: what the slot brings, plus the player's
                // standing bonus. A slot nobody may reroll gets no charges, so
                // they can't pile up invisibly on the free slot.
                RerollsLeft = rerollable
                    ? System.Math.Max(0, slot.Rerolls + (player?.ShopRerollBonus ?? 0))
                    : 0,
            };
        }

        /// <summary>
        /// Which pack belongs in this slot, or null if none qualifies. A slot
        /// naming a pack takes it or nothing; a pool slot rolls.
        ///
        /// <paramref name="pool"/> is passed separately from the slot so a
        /// reroll can narrow it (a "bump this slot a tier" effect rolls the
        /// same slot against a raised floor) without inventing a second slot.
        /// <paramref name="shelf"/> is what the shop already holds, so a pool
        /// slot can avoid repeating it (null = don't care).
        /// </summary>
        public static PackDefinition RollSlot(GameState state, PackContext context,
            ShopSlot slot, PackFilter pool, List<string> offeredThisMatch,
            List<string> problems, List<PackStockEntry> shelf = null)
        {
            if (!string.IsNullOrEmpty(slot.PackId))
            {
                var named = PackCatalog.Get(slot.PackId);
                if (named == null)
                {
                    Report(problems, $"shop slot names unknown pack '{slot.PackId}'");
                    return null;
                }
                // A named slot bypasses ShopWeight on purpose — the weight
                // governs the lottery, and this slot isn't one.
                return IsOfferable(named, state, offeredThisMatch) ? named : null;
            }

            var candidates = Candidates(state, context, slot, pool, offeredThisMatch);
            return PickFrom(state, slot, PreferNew(candidates, shelf), problems);
        }

        /// <summary>The candidates that aren't on the shelf yet, or all of them
        /// if every one already is: with fewer packs than slots, a repeat beats
        /// a hole in the shop.</summary>
        public static List<PackDefinition> PreferNew(List<PackDefinition> candidates,
            List<PackStockEntry> shelf)
        {
            if (shelf == null) return candidates;
            var fresh = candidates.FindAll(p => !shelf.Exists(e => e.PackId == p.Id));
            return fresh.Count > 0 ? fresh : candidates;
        }

        /// <summary>
        /// Every pack this pool slot could legally roll right now, unweighted
        /// and in catalog order. Separate from the roll itself so a caller can
        /// ASK before spending randomness — a reroll has to know whether there
        /// is anything else to roll before it consumes a charge, and rolling
        /// to find out would shift every later roll in the match.
        /// </summary>
        public static List<PackDefinition> Candidates(GameState state, PackContext context,
            ShopSlot slot, PackFilter pool, List<string> offeredThisMatch)
        {
            var candidates = new List<PackDefinition>();
            if (state == null || slot == null) return candidates;
            foreach (var pack in PackCatalog.All)
            {
                if (pack.ShopWeight <= 0) continue;
                if (!IsOfferable(pack, state, offeredThisMatch)) continue;
                if (pool != null && !pool.Matches(pack, context)) continue;
                // A pack with no card for this hero would sit there priced at 0
                // and refuse every click, so it never takes up a slot.
                if (!PackRoller.CanOpen(pack, context)) continue;
                candidates.Add(pack);
            }
            return candidates;
        }

        /// <summary>One of these candidates: a tier first if the slot biases
        /// by tier, then weighted by each pack's own ShopWeight.</summary>
        public static PackDefinition PickFrom(GameState state, ShopSlot slot,
            List<PackDefinition> candidates, List<string> problems)
        {
            if (candidates == null || candidates.Count == 0) return null;

            if (slot?.WeightsByTier != null && slot.WeightsByTier.Count > 0)
            {
                var tier = RollTier(state, slot.WeightsByTier, candidates, problems);
                if (tier.HasValue)
                {
                    var ofTier = candidates.FindAll(p => p.Tier == tier.Value);
                    if (ofTier.Count > 0) candidates = ofTier;
                }
            }

            return PickByWeight(state, candidates);
        }

        /// <summary>
        /// Whether this pack may be shown at all, before any filter runs.
        ///
        /// Player tags (PackDefinition.RequiresTagsAll / RequiresTagsAny) are
        /// NOT checked here: Player.Tags doesn't exist yet, so a pack requiring
        /// one would be unfilterable rather than hidden. See
        /// docs/PACKS_TOWIRE.md item 3 — that's the phase that adds it.
        /// </summary>
        static bool IsOfferable(PackDefinition pack, GameState state,
            List<string> offeredThisMatch)
        {
            if (pack == null) return false;
            if (pack.TestOnly && !state.TestMode) return false;
            if (pack.OncePerMatch && offeredThisMatch != null &&
                offeredThisMatch.Contains(pack.Id)) return false;
            return true;
        }

        /// <summary>
        /// A tier from the slot's weights, counting only tiers some candidate
        /// can actually fill. A weight with no pack behind it is dropped and
        /// reported — the same rule PackRoller applies to rarity weights, for
        /// the same reason: never roll an outcome that can't happen.
        /// </summary>
        static PackTier? RollTier(GameState state, Dictionary<PackTier, int> weights,
            List<PackDefinition> candidates, List<string> problems)
        {
            int total = 0;
            foreach (var pair in weights)
            {
                if (pair.Value <= 0) continue;
                if (!HasTier(candidates, pair.Key))
                {
                    Report(problems, $"a shop slot weights {pair.Key} at {pair.Value} " +
                                     "but no pack of that tier can fill it - that weight " +
                                     "is unreachable");
                    continue;
                }
                total += pair.Value;
            }
            if (total <= 0) return null;

            int roll = state.Rng.Next(total);
            foreach (var pair in weights)
            {
                if (pair.Value <= 0 || !HasTier(candidates, pair.Key)) continue;
                roll -= pair.Value;
                if (roll < 0) return pair.Key;
            }
            return null;
        }

        static bool HasTier(List<PackDefinition> packs, PackTier tier)
        {
            foreach (var pack in packs)
                if (pack.Tier == tier) return true;
            return false;
        }

        /// <summary>Weighted by each pack's own ShopWeight, so a rare pack can
        /// be in the pool without showing up constantly.</summary>
        static PackDefinition PickByWeight(GameState state, List<PackDefinition> candidates)
        {
            int total = 0;
            foreach (var pack in candidates) total += pack.ShopWeight;
            if (total <= 0) return state.Rng.Pick(candidates);

            int roll = state.Rng.Next(total);
            foreach (var pack in candidates)
            {
                roll -= pack.ShopWeight;
                if (roll < 0) return pack;
            }
            return candidates[candidates.Count - 1];
        }

        /// <summary>Deduplicated: five pool slots sharing one gap would
        /// otherwise send five identical events across the wire.</summary>
        static void Report(List<string> problems, string problem)
        {
            if (problems != null && !problems.Contains(problem)) problems.Add(problem);
        }
    }
}
