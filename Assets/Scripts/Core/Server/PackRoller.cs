using System.Collections.Generic;
using Game.Cards;
using Game.Core.Abilities;
using Game.Core.Packs;
using Game.Core.State;
using Game.Core.Util;

namespace Game.Core.Server
{
    /// <summary>
    /// One card (or payload) a pack produced, plus the slot that produced it.
    /// The slot comes along because the UI needs its keep mode and the pricing
    /// audit needs its identity.
    /// </summary>
    public class RolledSlot
    {
        public PackSlot Slot;
        public int SlotIndex;
        /// <summary>The cards offered for this slot. One for most keep modes;
        /// PickOne(k) offers k. Empty if nothing matched.</summary>
        public List<CardDefinition> Cards = new List<CardDefinition>();
    }

    /// <summary>
    /// Everything a pack opening produced: the slots in deal order, plus any
    /// problems worth telling the designer about.
    /// </summary>
    public class RolledPack
    {
        /// <summary>The pack actually opened — not necessarily the one bought,
        /// if a pack-level transmute fired.</summary>
        public PackDefinition Pack;
        public List<RolledSlot> Slots = new List<RolledSlot>();
        /// <summary>Set when a transmute changed which pack this is.</summary>
        public string TransmutedFromPackId;
        /// <summary>The tribe a <see cref="PackDefinition.OneTribe"/> pack
        /// settled on; null for every other pack.</summary>
        public string Tribe;
        /// <summary>Content gaps found while rolling: a slot that matched
        /// nothing, or a rarity weight that could never be hit. Surfaced as
        /// events so the dev panel and the audit can show them.
        ///
        /// Deduplicated via <see cref="Report"/> — four identical slots hit the
        /// same gap four times, and each of these becomes an event that
        /// crosses the wire on every single purchase.</summary>
        public List<string> Problems = new List<string>();

        public void Report(string problem)
        {
            if (!Problems.Contains(problem)) Problems.Add(problem);
        }

        public List<CardDefinition> AllCards()
        {
            var cards = new List<CardDefinition>();
            foreach (var slot in Slots) cards.AddRange(slot.Cards);
            return cards;
        }
    }

    /// <summary>
    /// Rolls a pack's contents. The only place pack randomness happens.
    ///
    /// Everything here goes through <see cref="GameState.Rng"/> — never
    /// UnityEngine.Random — so the host is the single authority and a guest
    /// never has anything to desync on.
    ///
    /// The one rule worth knowing: a rarity weight whose cards don't exist is
    /// DROPPED and the remaining weights are renormalized over what's left.
    /// That is not a fallback chain (there are none); it is simply never
    /// rolling an impossible outcome, so a pack is always full. The unreachable
    /// weight is recorded in <see cref="RolledPack.Problems"/> so the content
    /// gap stays loud.
    /// </summary>
    public static class PackRoller
    {
        /// <summary>A pack can only transmute so many times before we stop, so
        /// a loop authored by accident can't hang the host.</summary>
        public const int MaxTransmuteDepth = 3;

        static readonly Rarity[] RaritiesLowToHigh =
            { Rarity.Common, Rarity.Rare, Rarity.Epic, Rarity.Mythic, Rarity.Legendary };

        public static RolledPack Roll(GameState state, Player player, PackDefinition pack)
        {
            var result = new RolledPack();
            if (state == null || player == null || pack == null) return result;

            var context = new PackContext(state, player);

            // 1. The pack itself may become a different pack.
            var opened = ApplyPackTransmutes(state, pack, result);
            result.Pack = opened;

            // A one-tribe pack settles on its tribe now, at the moment it is
            // bought: every slot below then rolls inside that one tribe.
            if (opened.OneTribe)
            {
                var tribes = TribesFor(opened, context);
                if (tribes.Count == 0)
                {
                    result.Report($"'{opened.Id}' found no tribe big enough to fill it for hero " +
                                  $"'{player.HeroId ?? "(none)"}'");
                    return result;
                }
                result.Tribe = state.Rng.Pick(tribes);
            }

            // 2. Roll each slot. Order matters only because a card taken by one
            //    slot is off the table for the next (unless duplicates are
            //    allowed), so a thin pool gives its best cards to whoever rolls
            //    first — hence the authored roll order.
            var order = new List<int>();
            for (int i = 0; i < opened.Slots.Count; i++) order.Add(i);
            if (!opened.RollLeftToRight) state.Rng.Shuffle(order);

            var taken = new HashSet<string>();                 // card ids already used
            var linked = new Dictionary<string, CardDefinition>();  // link name -> its card
            var bySlotIndex = new Dictionary<int, RolledSlot>();

            foreach (int index in order)
            {
                var slot = ApplySlotTransmutes(state, opened.Slots[index]);
                var rolled = new RolledSlot { Slot = slot, SlotIndex = index };
                bySlotIndex[index] = rolled;

                if (!slot.IsCardSlot) continue;   // payload slots carry no cards

                // Linked slots roll ONCE and share the result.
                if (!string.IsNullOrEmpty(slot.Link) &&
                    linked.TryGetValue(slot.Link, out var shared))
                {
                    rolled.Cards.Add(shared);
                    continue;
                }

                // Two pools. `matching` is everything the filter accepts and is
                // what decides whether a rarity weight is reachable AT ALL.
                // `pool` is what is still spare after duplicate-prevention.
                // Judging reachability on the depleted pool would report a
                // content gap every time a pack simply used up its only Epic.
                var matching = BuildPool(slot, context, result.Tribe);
                // Always a separate list: picking removes from `pool`, and if
                // the two aliased each other that would quietly empty
                // `matching` too and make the next candidate report a content
                // gap that doesn't exist.
                var pool = (!opened.AllowDuplicates && !slot.AllowDuplicate && taken.Count > 0)
                    ? matching.FindAll(d => !taken.Contains(d.CardId))
                    : new List<CardDefinition>(matching);

                if (matching.Count == 0)
                {
                    result.Report(
                        $"slot {index} of '{opened.Id}' matched no cards for hero " +
                        $"'{player.HeroId ?? "(none)"}'");
                    continue;
                }
                if (pool.Count == 0) continue;   // everything it wanted is already in this pack

                var weights = WeightsFor(slot, player);
                for (int candidate = 0; candidate < slot.CandidateCount; candidate++)
                {
                    var picked = PickOne(state, slot, weights, pool, matching, opened, result);
                    if (picked == null) break;
                    rolled.Cards.Add(picked);
                    if (!opened.AllowDuplicates && !slot.AllowDuplicate)
                    {
                        taken.Add(picked.CardId);
                        pool.RemoveAll(d => d.CardId == picked.CardId);
                        if (pool.Count == 0) break;
                    }
                }

                if (!string.IsNullOrEmpty(slot.Link) && rolled.Cards.Count > 0)
                    linked[slot.Link] = rolled.Cards[0];
            }

            // 3. Deal in slot order regardless of the order they were rolled in.
            for (int i = 0; i < opened.Slots.Count; i++)
                if (bySlotIndex.TryGetValue(i, out var rolled))
                    result.Slots.Add(rolled);

            if (opened.ShuffleOrder) state.Rng.Shuffle(result.Slots);

            return result;
        }

        // ------------------------------------------------------------------
        // pool
        // ------------------------------------------------------------------

        /// <summary>Every card this slot's filter accepts, ignoring what the
        /// rest of the pack has already taken. <paramref name="tribe"/> narrows
        /// it to one tribe, for a pack that rolled one; null = no narrowing.
        /// Pricing asks this same question, so a price can't drift from what the
        /// pack really deals.</summary>
        public static List<CardDefinition> BuildPool(PackSlot slot, PackContext context,
            string tribe = null)
        {
            var pool = new List<CardDefinition>();
            foreach (var def in CardCatalogRuntime.Pool)
            {
                if (def == null) continue;
                if (tribe != null && !def.HasTribe(tribe)) continue;
                if (slot.Filter != null && !slot.Filter.Matches(def, context)) continue;
                pool.Add(def);
            }
            return pool;
        }

        /// <summary>
        /// Which tribes a <see cref="PackDefinition.OneTribe"/> pack could come
        /// out as for this player: every tribe with enough different cards to
        /// fill it. A tribe with two cards never makes a half-empty pack; it
        /// joins in by itself once it has enough. Sorted by name, so host and
        /// guest always agree on the order.
        /// </summary>
        public static List<string> TribesFor(PackDefinition pack, PackContext context)
        {
            var tribes = new List<string>();
            if (pack == null || !pack.OneTribe) return tribes;

            var known = new SortedSet<string>(System.StringComparer.Ordinal);
            foreach (var def in CardCatalogRuntime.Pool)
            {
                if (def?.Tribes == null) continue;
                foreach (string tribe in def.Tribes)
                    if (!string.IsNullOrWhiteSpace(tribe)) known.Add(tribe);
            }

            foreach (string tribe in known)
                if (TribeFills(pack, context, tribe)) tribes.Add(tribe);
            return tribes;
        }

        static bool TribeFills(PackDefinition pack, PackContext context, string tribe)
        {
            var cards = new HashSet<string>();
            int needed = 0;
            foreach (var slot in pack.Slots)
            {
                if (!slot.IsCardSlot) continue;
                var pool = BuildPool(slot, context, tribe);
                if (pool.Count == 0) return false;
                // A slot that may repeat a card never needs one of its own.
                if (pack.AllowDuplicates || slot.AllowDuplicate ||
                    !string.IsNullOrEmpty(slot.Link)) continue;
                needed += slot.CandidateCount;
                foreach (var def in pool) cards.Add(def.CardId);
            }
            return cards.Count >= needed;
        }

        /// <summary>Whether this pack would hand this player any card at all.
        /// The shop asks before putting it on the shelf, so a hero with no
        /// tribal cards never sees a Tribal Pack priced at nothing.</summary>
        public static bool CanOpen(PackDefinition pack, PackContext context)
        {
            if (pack == null) return false;
            if (pack.OneTribe) return TribesFor(pack, context).Count > 0;
            foreach (var slot in pack.Slots)
                if (slot.IsCardSlot && BuildPool(slot, context).Count > 0) return true;
            return false;
        }

        // ------------------------------------------------------------------
        // picking
        // ------------------------------------------------------------------

        /// <summary>This player's pack luck in percent, over all their augments:
        /// 0 = none, 100 = better cards are twice as likely.</summary>
        public static int LuckOf(Player player) => AugmentRuntime.Sum(
            player, AbilityTrigger.Passive, AbilityEffect.BoostPackOdds, AbilityTarget.Owner);

        /// <summary>
        /// The rarity weights this player really rolls a slot with: the authored
        /// ones, bent by their pack luck (the Lucky augment). X% luck makes every
        /// rarity above the slot's lowest X% more likely, and the lowest pays for
        /// it; once that is used up, the next lowest pays. The best rarities are
        /// served first, so they always get their full raise.
        ///
        /// The shop's odds line asks this too, so it always shows the real odds.
        /// Prices don't: they stay on the authored weights, or a lucky player would
        /// be charged for their luck. Without luck this is slot.Weights itself.
        ///
        /// Stacking is LINEAR: luck adds up first and the raise is always taken from
        /// the authored weight, so 100% + 50% turns 5 into 5 + 7.5, never 5 x 2 x 1.5.
        /// It only falls short when the lower rarities have nothing left to give.
        /// </summary>
        public static Dictionary<Rarity, int> WeightsFor(PackSlot slot, Player player)
        {
            if (slot?.Weights == null || slot.Weights.Count == 0 || player == null) return slot?.Weights;
            int luck = LuckOf(player);
            if (luck <= 0) return slot.Weights;

            // Scaled by 100, so a percentage of a weight stays a whole number.
            var bent = new Dictionary<Rarity, int>();
            foreach (var pair in slot.Weights)
                if (pair.Value > 0) bent[pair.Key] = pair.Value * 100;

            for (int up = RaritiesLowToHigh.Length - 1; up > 0; up--)
            {
                var better = RaritiesLowToHigh[up];
                if (!slot.Weights.TryGetValue(better, out int authored) || authored <= 0) continue;
                int want = authored * luck;
                for (int down = 0; down < up && want > 0; down++)
                {
                    if (!bent.TryGetValue(RaritiesLowToHigh[down], out int spare)) continue;
                    int paid = System.Math.Min(spare, want);
                    bent[RaritiesLowToHigh[down]] = spare - paid;
                    bent[better] += paid;
                    want -= paid;
                }
            }
            return bent;
        }

        static CardDefinition PickOne(GameState state, PackSlot slot, Dictionary<Rarity, int> weights,
            List<CardDefinition> pool, List<CardDefinition> matching,
            PackDefinition pack, RolledPack result)
        {
            if (pool.Count == 0) return null;

            // No weights = no rarity bias at all: every qualifying card is
            // equally likely, which is what an unweighted slot should mean.
            if (weights == null || weights.Count == 0)
                return state.Rng.Pick(pool);

            var rarity = RollRarity(state, slot, weights, pool, matching, pack, result);
            var candidates = pool.FindAll(d => d.Rarity == rarity);
            return candidates.Count > 0 ? state.Rng.Pick(candidates) : state.Rng.Pick(pool);
        }

        /// <summary>
        /// A rarity from the slot's weights, counting only rarities this pool
        /// can actually fill. A weight with no cards behind it is dropped (and
        /// reported) rather than rolled and then fudged — there are no
        /// fallbacks, so the roll simply never offers an outcome that can't
        /// happen.
        /// </summary>
        static Rarity RollRarity(GameState state, PackSlot slot, Dictionary<Rarity, int> weights,
            List<CardDefinition> pool, List<CardDefinition> matching, PackDefinition pack, RolledPack result)
        {
            // Two different questions, and conflating them is a bug:
            //   matching -> does this rarity EXIST for this slot at all? No =
            //               a content gap, worth reporting.
            //   pool     -> is one still spare right now? No = this pack has
            //               already used them, which is normal and silent.
            // Both the total and the roll below must use the same test, or the
            // weighted pick can fall through to a rarity with nothing left.
            int total = 0;
            foreach (var rarity in RaritiesLowToHigh)
            {
                if (!weights.TryGetValue(rarity, out int weight) || weight <= 0) continue;
                if (!PoolHas(matching, rarity))
                {
                    // Deliberately NOT per-slot: a pack usually repeats one
                    // slot, and naming the index would make four copies of the
                    // same message that Report() could not collapse. The gap is
                    // "this pack cannot deliver this rarity to this hero".
                    result.Report(
                        $"'{pack.Id}' weights {rarity} at {slot.Weights[rarity]} but no matching " +
                        "card exists - that weight is unreachable");
                    continue;
                }
                if (!PoolHas(pool, rarity)) continue;
                total += weight;
            }

            if (total > 0)
            {
                int roll = state.Rng.Next(total);
                foreach (var rarity in RaritiesLowToHigh)
                {
                    if (!weights.TryGetValue(rarity, out int weight) || weight <= 0) continue;
                    if (!PoolHas(pool, rarity)) continue;
                    roll -= weight;
                    if (roll < 0) return rarity;
                }
            }

            // Every weighted rarity was unreachable: fall back to the pool
            // itself rather than stalling, which the caller handles by picking
            // uniformly. The problem list already says why.
            return state.Rng.Pick(pool).Rarity;
        }

        static bool PoolHas(List<CardDefinition> pool, Rarity rarity)
        {
            foreach (var def in pool)
                if (def.Rarity == rarity) return true;
            return false;
        }

        // ------------------------------------------------------------------
        // transmutes
        // ------------------------------------------------------------------

        static PackDefinition ApplyPackTransmutes(GameState state, PackDefinition pack,
            RolledPack result)
        {
            var current = pack;
            for (int depth = 0; depth < MaxTransmuteDepth; depth++)
            {
                var next = RollTransmute(state, current.Transmutes);
                if (next == null) break;
                var target = PackCatalog.Get(next);
                if (target == null)
                {
                    result.Report($"'{current.Id}' transmutes into unknown pack '{next}'");
                    break;
                }
                result.TransmutedFromPackId = pack.Id;
                current = target;
            }
            return current;
        }

        static PackSlot ApplySlotTransmutes(GameState state, PackSlot slot)
        {
            var current = slot;
            for (int depth = 0; depth < MaxTransmuteDepth; depth++)
            {
                if (current.Transmutes == null || current.Transmutes.Count == 0) break;
                PackSlot next = null;
                foreach (var transmute in current.Transmutes)
                {
                    if (transmute?.Into == null) continue;
                    if (state.Rng.Next(10000) < transmute.ChanceBp) { next = transmute.Into; break; }
                }
                if (next == null) break;
                current = next;
            }
            return current;
        }

        /// <summary>The first transmute whose chance comes up, or null. Each is
        /// an independent roll, so listing several means "any of these may
        /// fire", checked in order.</summary>
        static string RollTransmute(GameState state, List<PackTransmute> transmutes)
        {
            if (transmutes == null) return null;
            foreach (var transmute in transmutes)
            {
                if (transmute == null || string.IsNullOrEmpty(transmute.ToPackId)) continue;
                if (state.Rng.Next(10000) < transmute.ChanceBp) return transmute.ToPackId;
            }
            return null;
        }
    }
}
