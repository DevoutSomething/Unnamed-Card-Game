using System.Collections.Generic;
using Game.Core.Packs;
using Game.Core.State;

namespace Game.Core.Server
{
    /// <summary>
    /// What a spell, a guy's ability, an augment, a match event or a player tag
    /// can DO to a shop lineup: deepen its stock, make a slot free, re-roll
    /// which pack sits in it, or push a slot up a tier.
    ///
    /// Every one of them takes an <see cref="Amount"/>, so "all of them", "two
    /// at random" and "exactly the first one" mean the same thing in every
    /// effect and a new effect gets all three for free.
    ///
    /// Two rules hold everywhere here:
    /// <list type="bullet">
    /// <item>A LOCKED slot is skipped by everything — that is what locked
    /// means. The guaranteed free slot is locked, so no effect can quietly
    /// take it away.</item>
    /// <item>Nothing is rolled to find out whether it was possible. Each
    /// method can be asked first (<see cref="CanReroll"/>), because rolling
    /// through <see cref="GameState.Rng"/> to discover an effect was a no-op
    /// would shift every later roll in the match.</item>
    /// </list>
    ///
    /// Each returns how many slots it actually changed, so a caller can report
    /// honestly — or refuse to spend a charge on nothing.
    /// </summary>
    public static class ShopSlotEffects
    {
        /// <summary>
        /// The slots an effect would hit: the unlocked ones, narrowed by the
        /// amount. Ordered modes take from the left, random ones go through
        /// <see cref="GameState.Rng"/>.
        /// </summary>
        public static List<PackStockEntry> Affected(GameState state, Player player,
            Amount which, bool rerollableOnly = false)
        {
            var eligible = new List<PackStockEntry>();
            if (player?.PackStock == null) return eligible;

            foreach (var entry in player.PackStock)
            {
                if (entry == null || entry.Locked) continue;
                if (rerollableOnly && !entry.Rerollable) continue;
                eligible.Add(entry);
            }

            if (which == null) return eligible;
            return which.Pick(state?.Rng, eligible);
        }

        /// <summary>Deepen some slots' supply. An unlimited slot is already as
        /// deep as it gets and doesn't count as changed.</summary>
        public static int AddStock(GameState state, Player player, Amount which, int perSlot)
        {
            if (perSlot <= 0) return 0;
            int changed = 0;
            foreach (var entry in Affected(state, player, which))
            {
                if (entry.IsUnlimited) continue;
                entry.AddStock(perSlot);
                changed++;
            }
            return changed;
        }

        /// <summary>Make some slots cost nothing for the rest of this visit.</summary>
        public static int MakeFree(GameState state, Player player, Amount which)
        {
            int changed = 0;
            foreach (var entry in Affected(state, player, which))
            {
                if (entry.Free) continue;
                entry.Free = true;
                changed++;
            }
            return changed;
        }

        /// <summary>
        /// Re-roll which pack sits in some slots. A slot with nothing else it
        /// could hold is left alone and reported, never re-rolled into the pack
        /// it already had.
        /// </summary>
        public static int Reroll(GameState state, Player player, Amount which,
            List<string> problems = null)
        {
            int changed = 0;
            foreach (var entry in Affected(state, player, which, rerollableOnly: true))
                if (TryReroll(state, player, entry, problems)) changed++;
            return changed;
        }

        /// <summary>
        /// Push some slots up <paramref name="steps"/> tiers: each one re-rolls
        /// against its own pool with the tier floor raised, so a Standard slot
        /// becomes a Premium one. A slot with no pack at the higher tier keeps
        /// what it had, and says so.
        /// </summary>
        public static int BumpTier(GameState state, Player player, Amount which,
            int steps = 1, List<string> problems = null)
        {
            if (steps <= 0) return 0;
            int changed = 0;
            foreach (var entry in Affected(state, player, which, rerollableOnly: true))
            {
                var current = PackCatalog.Get(entry.PackId);
                if (current == null) continue;

                var target = Raise(current.Tier, steps);
                if (target == current.Tier)
                {
                    Report(problems, $"{current.DisplayName} is already the top tier");
                    continue;
                }
                if (TryReroll(state, player, entry, problems, target)) changed++;
            }
            return changed;
        }

        // ------------------------------------------------------------------
        // one slot
        // ------------------------------------------------------------------

        /// <summary>
        /// Whether rerolling this slot would actually change anything, and why
        /// not if it wouldn't. Safe to call before spending a charge: it reads
        /// the catalog and never touches the RNG.
        /// </summary>
        public static bool CanReroll(GameState state, Player player, PackStockEntry entry,
            out string reason)
        {
            reason = null;
            if (entry == null) { reason = "no such shop slot"; return false; }
            if (!entry.Rerollable)
            {
                reason = entry.Locked ? "that slot is locked" : "that slot can't be rerolled";
                return false;
            }
            if (Alternatives(state, player, entry, null).Count == 0)
            {
                reason = "there is no other pack that could go there";
                return false;
            }
            return true;
        }

        /// <summary>Re-roll one slot in place, optionally against a raised tier
        /// floor. False = nothing else could go there, and the slot is
        /// untouched.</summary>
        public static bool TryReroll(GameState state, Player player, PackStockEntry entry,
            List<string> problems = null, PackTier? tierAtLeast = null)
        {
            var slot = SlotFor(entry);
            if (slot == null) return false;

            var options = Alternatives(state, player, entry, tierAtLeast);
            if (options.Count == 0)
            {
                Report(problems, tierAtLeast.HasValue
                    ? $"no {tierAtLeast.Value} pack could fill that slot"
                    : "no other pack could fill that slot");
                return false;
            }

            var picked = ShopRoller.PickFrom(state, slot, options, problems);
            if (picked == null || picked.Id == entry.PackId) return false;

            // Rebuilt rather than patched, so a reroll and a fresh shop can
            // never disagree about what a slot's stock should be.
            var fresh = ShopRoller.Stock(entry.SlotIndex, slot, picked, player);
            entry.PackId = fresh.PackId;
            entry.Remaining = fresh.Remaining;
            // Free is deliberately NOT reset: a slot made free by an effect
            // stays free when its pack changes. Its authored value is already
            // baked into `fresh` and would undo that.
            entry.Free = entry.Free || fresh.Free;
            player.PacksOfferedThisMatch.Add(picked.Id);
            return true;
        }

        /// <summary>Everything this slot could hold INSTEAD of what it holds
        /// now. Excluding the current pack is what makes a reroll feel like
        /// one; a slot whose pool has only that pack in it simply can't be
        /// rerolled, which is honest rather than a wasted charge.</summary>
        static List<PackDefinition> Alternatives(GameState state, Player player,
            PackStockEntry entry, PackTier? tierAtLeast)
        {
            var slot = SlotFor(entry);
            if (slot == null) return new List<PackDefinition>();

            // A named slot holds exactly one pack by definition; there is
            // nothing to roll.
            if (!string.IsNullOrEmpty(slot.PackId)) return new List<PackDefinition>();

            var pool = tierAtLeast.HasValue
                ? (slot.Pool ?? new PackFilter()).WithTierAtLeast(tierAtLeast.Value)
                : slot.Pool;

            var context = new PackContext(state, player);
            var options = ShopRoller.Candidates(state, context, slot, pool,
                                                player.PacksOfferedThisMatch);
            options.RemoveAll(p => p.Id == entry.PackId);
            return options;
        }

        static ShopSlot SlotFor(PackStockEntry entry)
        {
            var slots = PackCatalog.ShopSlots;
            if (entry == null || slots == null) return null;
            if (entry.SlotIndex < 0 || entry.SlotIndex >= slots.Count) return null;
            return slots[entry.SlotIndex];
        }

        /// <summary>Tier plus n, stopping at the top rather than wrapping.</summary>
        static PackTier Raise(PackTier tier, int steps)
        {
            int raised = (int)tier + steps;
            int top = (int)PackTier.Apex;
            return (PackTier)(raised > top ? top : raised);
        }

        static void Report(List<string> problems, string problem)
        {
            if (problems != null && !problems.Contains(problem)) problems.Add(problem);
        }
    }
}
