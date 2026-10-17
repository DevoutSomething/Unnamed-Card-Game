using System.Collections.Generic;

namespace Game.Core.Packs
{
    /// <summary>
    /// Which PACKS qualify — the card-filter idea one level up, so a shop slot
    /// can hold a pool of packs rather than one named pack, and a grant can
    /// hand out "a random Premium-or-better pack" without listing them.
    ///
    /// Same contract as <see cref="CardFilter"/>: every field optional, all of
    /// them AND together, an empty filter matches every pack currently
    /// offerable to the player.
    /// </summary>
    public class PackFilter
    {
        public PackTier? TierExact;
        public PackTier? TierAtLeast;
        public PackTier? TierAtMost;

        public List<string> TagsAny = new List<string>();
        public List<string> TagsAll = new List<string>();
        public List<string> TagsNone = new List<string>();

        /// <summary>Only these packs. Empty = no restriction.</summary>
        public List<string> PackIds = new List<string>();
        public List<string> ExcludePackIds = new List<string>();

        public int? PriceMin;
        public int? PriceMax;

        /// <summary>Only packs the player could pay for right now.</summary>
        public bool Affordable;

        /// <summary>
        /// Whether this pack qualifies. Availability that belongs to the pack
        /// itself — test-only, shop weight, required player tags — is checked by
        /// the caller before this, so a filter stays purely about selection.
        /// </summary>
        public bool Matches(PackDefinition pack, PackContext ctx)
        {
            if (pack == null) return false;

            if (TierExact.HasValue && pack.Tier != TierExact.Value) return false;
            if (TierAtLeast.HasValue && pack.Tier < TierAtLeast.Value) return false;
            if (TierAtMost.HasValue && pack.Tier > TierAtMost.Value) return false;

            if (PackIds.Count > 0 && !PackIds.Contains(pack.Id)) return false;
            if (ExcludePackIds.Contains(pack.Id)) return false;

            if (TagsAny.Count > 0)
            {
                bool any = false;
                foreach (string tag in TagsAny)
                    if (pack.HasTag(tag)) { any = true; break; }
                if (!any) return false;
            }
            foreach (string tag in TagsAll)
                if (!pack.HasTag(tag)) return false;
            foreach (string tag in TagsNone)
                if (pack.HasTag(tag)) return false;

            // Priced for whoever is shopping: a pack with hero-pool slots is
            // worth different amounts to different heroes, so filtering on the
            // global GoldCost would hide packs one hero can afford and offer
            // ones another can't. Computed once — pricing walks the catalog.
            if (PriceMin.HasValue || PriceMax.HasValue || Affordable)
            {
                int price = PackPricing.PriceFor(pack, ctx);
                if (PriceMin.HasValue && price < PriceMin.Value) return false;
                if (PriceMax.HasValue && price > PriceMax.Value) return false;
                if (Affordable && (ctx?.Player == null || ctx.Player.Gold < price)) return false;
            }

            return true;
        }

        /// <summary>
        /// A copy of this filter with its tier floor raised to at least
        /// <paramref name="tier"/> — what "bump this shop slot up a tier" needs,
        /// without that effect having to know how to combine two filters.
        /// An existing, higher floor is kept, so a bump can only ever narrow.
        /// </summary>
        public PackFilter WithTierAtLeast(PackTier tier)
        {
            var copy = new PackFilter
            {
                TierExact = TierExact,
                TierAtLeast = TierAtLeast.HasValue && TierAtLeast.Value > tier
                    ? TierAtLeast.Value : tier,
                TierAtMost = TierAtMost,
                PriceMin = PriceMin,
                PriceMax = PriceMax,
                Affordable = Affordable,
            };
            copy.TagsAny.AddRange(TagsAny);
            copy.TagsAll.AddRange(TagsAll);
            copy.TagsNone.AddRange(TagsNone);
            copy.PackIds.AddRange(PackIds);
            copy.ExcludePackIds.AddRange(ExcludePackIds);

            // An exact tier and a raised floor can't both hold; the bump is the
            // later, more specific instruction, so it wins.
            if (copy.TierExact.HasValue && copy.TierExact.Value < tier)
                copy.TierExact = null;
            return copy;
        }
    }

    /// <summary>
    /// One pack position in the shop — either a fixed pack, or a POOL to roll
    /// from, filtered and tier-weighted the way a pack slot filters cards.
    ///
    /// Stock is per slot, so the same pack landing in two slots gives two
    /// independent supplies (see <see cref="Game.Core.State.PackStockEntry"/>).
    /// </summary>
    public class ShopSlot
    {
        /// <summary>A fixed pack id. Null = roll one from <see cref="Pool"/>.</summary>
        public string PackId;

        public PackFilter Pool = new PackFilter();

        /// <summary>Tier bias among the packs that pass the pool filter. Null =
        /// no bias; each pack's own ShopWeight still applies. A tier with no
        /// matching pack is dropped and the rest renormalized, exactly as a card
        /// slot handles an unreachable rarity.</summary>
        public Dictionary<PackTier, int> WeightsByTier;

        /// <summary>Override how much stock this slot starts with. 0 = use what
        /// the pack itself brings (the normal case). The player's
        /// PackStockBonus is added on top either way.</summary>
        public int StockOverride;

        /// <summary>This slot's pack costs nothing (the guaranteed free slot).</summary>
        public bool Free;

        /// <summary>Rerolls and slot effects skip this slot.</summary>
        public bool Locked;

        /// <summary>Whether a reroll effect may re-roll which pack sits here.</summary>
        public bool Rerollable = true;

        /// <summary>Reroll charges this slot starts each visit with. 0 is the
        /// rule — a reroll is something an effect grants, not something the
        /// shop hands out — but a slot can be authored generous.</summary>
        public int Rerolls;
    }
}
