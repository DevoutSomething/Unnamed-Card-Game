using System.Collections.Generic;
using Game.Core.Util;

namespace Game.Core.MatchEvents
{
    /// <summary>
    /// Every match event, keyed by id. Hardcoded like LaneCatalog: a handful of
    /// events doesn't warrant an authoring pipeline yet, and nothing outside this
    /// file stores more than the id string, so swapping in a JSON loader later
    /// (see AugmentLoader for that pattern) changes nothing else.
    /// </summary>
    public static class MatchEventCatalog
    {
        public static readonly MatchEventDefinition Abundance = new MatchEventDefinition
        {
            Id = "abundance",
            DisplayName = "Abundance",
            Description = "Everyone draws 2 cards.",
            CardsDrawnByEach = 2,
        };

        public static readonly MatchEventDefinition Energize = new MatchEventDefinition
        {
            Id = "energize",
            DisplayName = "Energize",
            Description = "Everyone gains +1 max energy for the rest of the game.",
            MaxEnergyGainedByEach = 1,
        };

        public static readonly MatchEventDefinition LaneRandomize = new MatchEventDefinition
        {
            Id = "lane_randomize",
            DisplayName = "Lane Randomize",
            Description = "Every lane loses its effect, and a fresh set of lanes is dealt.",
            RerollLanes = true,
        };

        public static readonly MatchEventDefinition Bountiful = new MatchEventDefinition
        {
            Id = "bountiful",
            DisplayName = "Bountiful",
            Description = "Everyone opens a free Legendary Pack.",
            FreePackForEach = "legendary",
        };

        static readonly List<MatchEventDefinition> _all = new List<MatchEventDefinition>
        {
            Abundance, Energize, LaneRandomize, Bountiful
        };

        static List<MatchEventDefinition> _pool = _all;

        public static IReadOnlyList<MatchEventDefinition> All => _all;

        /// <summary>The events an event rotation can roll: the full catalog
        /// unless Configure narrowed it.</summary>
        public static IReadOnlyList<MatchEventDefinition> Pool => _pool;

        /// <summary>Narrows the rollable pool — tests pin a single event so the
        /// outcome doesn't depend on the seed. Null restores the full catalog.</summary>
        public static void Configure(IEnumerable<MatchEventDefinition> pool) =>
            _pool = pool == null ? _all : new List<MatchEventDefinition>(pool);

        /// <summary>The definition for an EventTriggeredEvent's id, or null.</summary>
        public static MatchEventDefinition Get(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var def in _pool)
                if (def.Id == id) return def;
            foreach (var def in _all)
                if (def.Id == id) return def;
            return null;
        }

        /// <summary>One event from the pool, drawn from the seeded match rng so
        /// one seed replays the same events; null if the pool is empty.</summary>
        public static MatchEventDefinition Pick(GameRng rng) =>
            _pool.Count == 0 ? null : rng.Pick(_pool);
    }
}
