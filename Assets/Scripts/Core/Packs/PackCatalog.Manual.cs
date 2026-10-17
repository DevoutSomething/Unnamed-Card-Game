using System.Collections.Generic;

namespace Game.Core.Packs
{
    /// <summary>
    /// Hand-written packs. The generator NEVER touches this file, so anything
    /// here survives `python tools/gen_packs.py`.
    ///
    /// Almost every pack belongs in tools/packs/catalog.py instead — that's
    /// where the authoring tools and the future pack GUI can see it. Use this
    /// file only for a pack that needs something the declarative model can't
    /// express. A pack here appears in the game like any other, but the GUI can
    /// only list it, not edit it.
    ///
    /// Reusing a generated pack's id is ignored rather than merged, so pick a
    /// distinct one.
    /// </summary>
    public static class PackCatalogManual
    {
        public static readonly IReadOnlyList<PackDefinition> Packs =
            new List<PackDefinition>
            {
                // Example of the shape, for when you need one:
                //
                // new PackDefinition {
                //     Id = "handmade", DisplayName = "Handmade Pack",
                //     Tier = PackTier.Feature, ArtId = "handmade",
                //     PriceOverride = 200,
                //     Slots = { new PackSlot { Filter = new CardFilter { HeroPool = true } } },
                // },
            };

        /// <summary>
        /// A hand-written shop lineup. Null or empty = use the authored one
        /// from catalog.py (the normal case). Anything here replaces the whole
        /// lineup, not part of it.
        /// </summary>
        public static readonly IReadOnlyList<ShopSlot> ShopSlots = null;
    }
}
