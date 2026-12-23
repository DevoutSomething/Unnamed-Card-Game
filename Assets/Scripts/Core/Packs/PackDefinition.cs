using System.Collections.Generic;

namespace Game.Core.Packs
{
    /// <summary>A chance for the whole pack to become a different pack when it
    /// opens. Chance in basis points (10000 = certain). Not priced in.</summary>
    public class PackTransmute
    {
        public int ChanceBp;
        public string ToPackId;
    }

    /// <summary>
    /// One kind of card pack. A pack is a list of slots plus the rules for who
    /// may see it and what it costs; the slots decide everything about what
    /// comes out.
    ///
    /// Authored in Python (tools/packs/catalog.py) and emitted into
    /// PackCatalog.Generated.cs; a pack needing hand-written C# goes in
    /// PackCatalog.Manual.cs. See docs/MAKING_PACKS.md for how to author one
    /// and why it works this way.
    /// </summary>
    public class PackDefinition
    {
        public string Id;
        public string DisplayName;
        public string Description;

        public PackTier Tier = PackTier.Standard;

        // Art and animations are plain names resolved at runtime, never asset
        // references — that's what keeps packs out of the card bake. Art lives
        // at Resources/UI/Packs/pack_<ArtId>.png; a missing file falls back to
        // a generated default, so a new pack never shows a blank tile.
        public string ArtId;
        public string IdleAnim;
        public string HoverAnim;
        public string OpenAnim;
        public string TransmuteAnim;

        public List<PackSlot> Slots = new List<PackSlot>();

        /// <summary>What fraction of the pack's worth the player pays. 1.0 =
        /// fair value. The pack GUI's price slider.</summary>
        public float Markup = 1f;

        /// <summary>A hard price, bypassing the model. Null = computed.</summary>
        public int? PriceOverride;

        /// <summary>Free-form tags, so a PackFilter can gather packs by theme
        /// ("tribe", "comeback", "cosmetic") without listing ids.</summary>
        public List<string> Tags = new List<string>();

        public bool HasTag(string tag) => Tags != null && Tags.Contains(tag);

        /// <summary>Relative chance of this pack filling a shop slot. 0 = never
        /// offered directly (a transmute target, a grant-only pack, or a
        /// template other packs derive from).</summary>
        public int ShopWeight = 100;

        /// <summary>Never offered twice in the same match.</summary>
        public bool OncePerMatch;

        /// <summary>Player tags the opener must have (see Player.Tags). All of
        /// RequiresTagsAll, and at least one of RequiresTagsAny.</summary>
        public List<string> RequiresTagsAll = new List<string>();
        public List<string> RequiresTagsAny = new List<string>();

        /// <summary>Only offered, and only buyable, in a local test match —
        /// GameState.TestMode.</summary>
        public bool TestOnly;

        public List<PackTransmute> Transmutes = new List<PackTransmute>();

        /// <summary>
        /// Every card in the pack shares ONE tribe, picked at random as the pack
        /// is bought. The tribes come from the cards themselves (see
        /// PackRoller.TribesFor), so a new tribe joins without touching the pack.
        /// On top of each slot's own filter, not instead of it.
        /// </summary>
        public bool OneTribe;

        /// <summary>Slots roll in order. False = roll them in a random order,
        /// which matters only when duplicates are forbidden (whoever rolls
        /// first gets the pick of a thin pool).</summary>
        public bool RollLeftToRight = true;

        /// <summary>May the same card fill two slots? Off by default.</summary>
        public bool AllowDuplicates;

        /// <summary>Shuffle the dealt order so the order itself tells the
        /// player nothing — used by fixed-rarity packs like the Test Pack.</summary>
        public bool ShuffleOrder;

        /// <summary>
        /// How much stock this pack brings when it lands in a shop slot. 1 is
        /// the rule — you can't buy the same pack twice out of one slot — and
        /// a pack that should be bought in bulk simply says so (Stock = 3).
        /// <see cref="Game.Core.State.PackStockEntry.Unlimited"/> never runs out.
        ///
        /// Stock is counted PER SLOT, so the same pack rolled into two slots
        /// gives two independent supplies.
        /// </summary>
        public int Stock = 1;

        /// <summary>The stock one slot of this pack starts with for this
        /// player, including their PackStockBonus. Unlimited stays unlimited,
        /// and a bonus can never stock a slot at zero.</summary>
        public int StockFor(Game.Core.State.Player player)
        {
            if (Stock == Game.Core.State.PackStockEntry.Unlimited || Stock < 0)
                return Game.Core.State.PackStockEntry.Unlimited;
            int bonus = player?.PackStockBonus ?? 0;
            return System.Math.Max(1, Stock + bonus);
        }

        /// <summary>
        /// The GLOBAL price — what this pack is worth measured over every card,
        /// ignoring whose hero is looking. Right for a pack with no in-class
        /// slots, and the only answer available where no player is known.
        ///
        /// Prefer <see cref="PriceFor"/> wherever a player is in hand: a slot
        /// using the hero-pool filter is worth different amounts to different
        /// heroes, and this cannot see that.
        /// </summary>
        public int GoldCost => PackPricing.PriceFor(this, null);

        /// <summary>What this pack costs that player, pricing in-class slots on
        /// the cards their hero can actually pull.</summary>
        public int PriceFor(Game.Core.State.GameState state, Game.Core.State.Player player)
            => PackPricing.PriceFor(this, new PackContext(state, player));

        /// <summary>How many cards the player will be shown. PickOne slots show
        /// several candidates, so this is not simply Slots.Count.</summary>
        public int CardCount
        {
            get
            {
                int total = 0;
                foreach (var slot in Slots)
                    if (slot.IsCardSlot) total += slot.CandidateCount;
                return total;
            }
        }
    }
}
