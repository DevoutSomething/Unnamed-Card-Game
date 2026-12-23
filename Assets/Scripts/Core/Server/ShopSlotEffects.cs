using System.Collections.Generic;
using Game.Core.Packs;
using Game.Core.State;

namespace Game.Core.Server
{
    /// <summary>
    /// What a spell, a guy's ability, an augment, a match event or a player tag
    /// can DO to a shop lineup: deepen its stock, grant it rerolls, make a slot
    /// free, re-roll which pack sits in it, or push a slot up a tier.
    ///
    /// Every one of them takes an <see cref="Amount"/>, so "all of them", "two
    /// at random" and "exactly the first one" mean the same thing in every
    /// effect and a new effect gets all three for free. Every one also takes an
    /// optional <see cref="PackFilter"/>, so an effect can be about a KIND of
    /// slot — "+1 reroll on the slots holding a Premium pack", "restock the
    /// tribe packs" — without a second vocabulary for picking them.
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
        /// The slots an effect would hit: the unlocked ones, narrowed by
        /// <paramref name="where"/> (matched against the pack currently sitting
        /// in each slot) and then by the amount. Ordered modes take from the
        /// left, random ones go through <see cref="GameState.Rng"/>.
        ///
        /// The filter runs BEFORE the amount, so "2 random Premium slots" means
        /// two of the Premium ones rather than two at random that might not be
        /// Premium.
        /// </summary>
        public static List<PackStockEntry> Affected(GameState state, Player player,
            Amount which, bool rerollableOnly = false, PackFilter where = null)
        {
            var eligible = new List<PackStockEntry>();
            if (player?.PackStock == null) return eligible;

            var context = where == null ? null : new PackContext(state, player);
            foreach (var entry in player.PackStock)
            {
                if (entry == null || entry.Locked) continue;
                if (rerollableOnly && !entry.Rerollable) continue;
                if (where != null && !where.Matches(PackCatalog.Get(entry.PackId), context)) continue;
                eligible.Add(entry);
            }

            if (which == null) return eligible;
            return which.Pick(state?.Rng, eligible);
        }

        /// <summary>
        /// Puts one more pack on the shelf, free, in a slot of its own after
        /// the authored ones. Locked, so no other effect changes it: it has no
        /// authored pool to reroll from. Adding the same pack again deepens
        /// that slot instead of filling the shelf with copies.
        ///
        /// The dev panel's "Add" button today; the caller checks the pack has
        /// cards for this player (<see cref="PackRoller.CanOpen"/>).
        /// </summary>
        public static PackStockEntry AddPack(Player player, PackDefinition pack)
        {
            int next = PackCatalog.ShopSlots?.Count ?? 0;
            int firstExtra = next;
            foreach (var entry in player.PackStock)
            {
                if (entry.SlotIndex >= firstExtra && entry.PackId == pack.Id)
                {
                    entry.AddStock(1);
                    return entry;
                }
                next = System.Math.Max(next, entry.SlotIndex + 1);
            }

            var added = new PackStockEntry
            {
                SlotIndex = next,
                PackId = pack.Id,
                Remaining = pack.Stock == PackStockEntry.Unlimited ? PackStockEntry.Unlimited : 1,
                Free = true,
                Locked = true,
                Rerollable = false,
            };
            player.PackStock.Add(added);
            return added;
        }

        /// <summary>Deepen some slots' supply. An unlimited slot is already as
        /// deep as it gets and doesn't count as changed.</summary>
        public static int AddStock(GameState state, Player player, Amount which,
            int perSlot, PackFilter where = null)
        {
            if (perSlot <= 0) return 0;
            int changed = 0;
            foreach (var entry in Affected(state, player, which, where: where))
            {
                if (entry.IsUnlimited) continue;
                entry.AddStock(perSlot);
                changed++;
            }
            return changed;
        }

        /// <summary>
        /// Hand some slots reroll charges. Charges belong to the SLOT, so this
        /// is the one effect that can say "every slot", "two random slots" or
        /// "only the expensive slots" and mean three different things.
        ///
        /// A slot that may not be rerolled at all is skipped rather than given
        /// a charge it could never spend.
        /// </summary>
        public static int AddRerolls(GameState state, Player player, Amount which,
            int perSlot = 1, PackFilter where = null)
        {
            if (perSlot <= 0) return 0;
            int changed = 0;
            foreach (var entry in Affected(state, player, which, rerollableOnly: true, where))
            {
                entry.AddRerolls(perSlot);
                changed++;
            }
            return changed;
        }

        /// <summary>Make some slots cost nothing for the rest of this visit.</summary>
        public static int MakeFree(GameState state, Player player, Amount which,
            PackFilter where = null)
        {
            int changed = 0;
            foreach (var entry in Affected(state, player, which, where: where))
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
            List<string> problems = null, PackFilter where = null)
        {
            int changed = 0;
            foreach (var entry in Affected(state, player, which, rerollableOnly: true, where))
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
            int steps = 1, List<string> problems = null, PackFilter where = null)
        {
            if (steps <= 0) return 0;
            int changed = 0;
            foreach (var entry in Affected(state, player, which, rerollableOnly: true, where))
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
        /// Whether the PLAYER may reroll this slot right now — it allows
        /// rerolling, it has a charge, and there is another pack it could
        /// hold — and why not if they may not. Safe to call first: it reads
        /// the catalog and never touches the RNG.
        ///
        /// An EFFECT that rerolls slots calls <see cref="TryReroll"/> directly
        /// and pays no charge; the charge is what a player spends, not what a
        /// reroll costs.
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
            // Charges are per slot: having one somewhere else is no help here.
            if (entry.RerollsLeft <= 0)
            {
                reason = "that slot has no rerolls left";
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
            // baked into `fresh` and would undo that. The same goes for the
            // charges left here — rerolling must not refill the thing that
            // paid for it.
            entry.Free = entry.Free || fresh.Free;
            player.PacksOfferedThisMatch.Add(picked.Id);
            return true;
        }

        /// <summary>Everything this slot could hold INSTEAD of what it holds
        /// now. Excluding the current pack is what makes a reroll feel like
        /// one; a slot whose pool has only that pack in it simply can't be
        /// rerolled, which is honest rather than a wasted charge. Like a fresh
        /// shop, it repeats a pack from another slot only when nothing else
        /// is left.</summary>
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
            return ShopRoller.PreferNew(options, player.PackStock);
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
