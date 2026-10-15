using System.Collections.Generic;
using Game.Cards;

namespace Game.Core.Packs
{
    /// <summary>
    /// One kind of card pack sold in the shop. Opening a pack rolls CardCount
    /// cards, each one independently: first a rarity (by the weights below,
    /// out of their total), then a random card of that rarity from the player's
    /// own classes. The player keeps any of the cards — all, some, or none.
    /// </summary>
    public class PackDefinition
    {
        public string Id;
        public string DisplayName;
        public string Description;
        public int GoldCost;

        /// <summary>True = one per shop visit (the free pack); false = buy as
        /// many as you can afford.</summary>
        public bool OncePerShopVisit;

        public int CardCount = 4;

        // Relative chances per card, normally out of 100.
        public int CommonWeight;
        public int RareWeight;
        public int EpicWeight;
        public int LegendaryWeight;

        public int WeightFor(Rarity rarity) => rarity switch
        {
            Rarity.Common => CommonWeight,
            Rarity.Rare => RareWeight,
            Rarity.Epic => EpicWeight,
            Rarity.Legendary => LegendaryWeight,
            _ => 0,
        };
    }

    /// <summary>
    /// Every pack, keyed by id. Hardcoded like MatchEventCatalog: a handful of
    /// packs doesn't need an authoring pipeline yet. Add the next pack here and
    /// the shop lists it automatically.
    /// </summary>
    public static class PackCatalog
    {
        public static readonly PackDefinition Free = new PackDefinition
        {
            Id = "free",
            DisplayName = "Free Pack",
            Description = "4 cards. Free once per shop.",
            GoldCost = 0,
            OncePerShopVisit = true,
            CommonWeight = 60,
            RareWeight = 35,
            EpicWeight = 5,
            LegendaryWeight = 0,
        };

        public static readonly PackDefinition Rare = new PackDefinition
        {
            Id = "rare",
            DisplayName = "Rare Pack",
            Description = "4 cards, mostly Rare or better.",
            GoldCost = 100,
            OncePerShopVisit = false,
            CommonWeight = 10,
            RareWeight = 75,
            EpicWeight = 10,
            LegendaryWeight = 5,
        };

        static readonly List<PackDefinition> _all = new List<PackDefinition> { Free, Rare };

        public static IReadOnlyList<PackDefinition> All => _all;

        public static PackDefinition Get(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var pack in _all)
                if (pack.Id == id) return pack;
            return null;
        }
    }
}
