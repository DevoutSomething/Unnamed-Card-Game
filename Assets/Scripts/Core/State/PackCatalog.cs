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

        /// <summary>Set = no rarity rolls: exactly one card of each listed
        /// rarity, dealt in a shuffled order (CardCount and the weights are
        /// ignored). Used by the Test Pack.</summary>
        public Rarity[] FixedRarities;

        /// <summary>Only offered (and only buyable) in a local test match —
        /// GameState.TestMode.</summary>
        public bool TestOnly;

        /// <summary>Set = roll from every card with this tag instead of the
        /// player's classes (the Test Pack rolls the "test" cards).</summary>
        public string PoolTag;

        // Relative chances per card, normally out of 100.
        public int CommonWeight;
        public int RareWeight;
        public int EpicWeight;
        public int MythicWeight;
        public int LegendaryWeight;

        public int WeightFor(Rarity rarity) => rarity switch
        {
            Rarity.Common => CommonWeight,
            Rarity.Rare => RareWeight,
            Rarity.Epic => EpicWeight,
            Rarity.Mythic => MythicWeight,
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

        public static readonly PackDefinition Legendary = new PackDefinition
        {
            Id = "legendary",
            DisplayName = "Legendary Pack",
            Description = "4 cards, Rare or better — Mythics and Legendaries live here.",
            GoldCost = 350,
            OncePerShopVisit = false,
            CommonWeight = 0,
            RareWeight = 25,
            EpicWeight = 50,
            MythicWeight = 18,
            LegendaryWeight = 7,
        };

        /// <summary>Local test matches only: free, unlimited, and always exactly
        /// one Rare, Epic, Mythic and Legendary (shuffled, so the hover tells
        /// still matter), from the placeholder "test" cards — for trying out
        /// the pack animations without grinding for a lucky pull.</summary>
        public static readonly PackDefinition Test = new PackDefinition
        {
            Id = "test",
            DisplayName = "Test Pack",
            Description = "Local test matches only. One Rare, Epic, Mythic and Legendary.",
            GoldCost = 0,
            OncePerShopVisit = false,
            TestOnly = true,
            PoolTag = "test",
            FixedRarities = new[] { Rarity.Rare, Rarity.Epic, Rarity.Mythic, Rarity.Legendary },
        };

        static readonly List<PackDefinition> _all = new List<PackDefinition> { Free, Rare, Legendary, Test };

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
