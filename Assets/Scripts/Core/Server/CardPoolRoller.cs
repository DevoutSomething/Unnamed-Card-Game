using System.Collections.Generic;
using Game.Cards;
using Game.Core.State;
using Game.Core.Util;

namespace Game.Core.Server
{
    /// <summary>
    /// Rolls a single card definition for a player, the way the shop (and the
    /// eventual keep-4-cut-4 draft) both want their cards chosen. Two dice, in
    /// order:
    ///
    ///   1. WHICH POOL — the hero's own signed cards (<see cref="Pool.Character"/>),
    ///      cards sharing one of the hero's archetypes (<see cref="Pool.Archetype"/>),
    ///      or neutral cards with no hero and no class (<see cref="Pool.Common"/>),
    ///      weighted <see cref="CharacterPoolWeight"/>/<see cref="ArchetypePoolWeight"/>/
    ///      <see cref="CommonPoolWeight"/>.
    ///   2. WHICH RARITY — weighted by the CommonRarityWeight..LegendaryRarityWeight
    ///      knobs.
    ///
    /// Then it picks uniformly among the cards matching that (pool, rarity) for
    /// this player. If that combo is empty, BOTH dice are re-rolled with the
    /// combos already tried excluded (weights renormalized over what's left),
    /// until a non-empty combo is found or the whole space is exhausted.
    ///
    /// Every knob is a plain const up top, meant to be tweaked freely. Weights are
    /// relative — they don't have to add up to 100.
    /// </summary>
    public static class CardPoolRoller
    {
        /// <summary>Which of the three card pools an offer is drawn from.</summary>
        public enum Pool { Character, Archetype, Common }

        // --- Pool split (Character / Archetype / Common). Relative weights. ---
        public const int CharacterPoolWeight = 50;
        public const int ArchetypePoolWeight = 30;
        public const int CommonPoolWeight = 20;

        // --- Rarity weights. Relative weights, same as the pool split. ---
        public const int CommonRarityWeight = 60;
        public const int RareRarityWeight = 28;
        public const int EpicRarityWeight = 10;
        public const int LegendaryRarityWeight = 2;

        // Fixed iteration order for both dice, so the weighted pick below is
        // deterministic for a given seed. The pool split's order lines up with
        // the weight consts; rarities go low-to-high.
        static readonly Pool[] AllPools = { Pool.Character, Pool.Archetype, Pool.Common };
        static readonly Rarity[] AllRarities = { Rarity.Common, Rarity.Rare, Rarity.Epic, Rarity.Legendary };

        /// <summary>
        /// Rolls one card definition for <paramref name="player"/> out of
        /// <paramref name="catalog"/>, or null if the catalog holds nothing this
        /// player could be offered (empty catalog, or every card is signed to
        /// another hero / off this hero's class).
        /// </summary>
        public static CardDefinition RollOne(GameRng rng, Player player, IReadOnlyList<CardDefinition> catalog)
        {
            if (rng == null || player == null || catalog == null || catalog.Count == 0)
                return null;

            // Bucket the offerable cards once by (pool, rarity); cards this player
            // can't be offered at all drop out here (ClassifyForPlayer -> null).
            var buckets = new Dictionary<(Pool, Rarity), List<CardDefinition>>();
            foreach (var def in catalog)
            {
                var pool = ClassifyForPlayer(def, player);
                if (pool == null) continue;
                var key = (pool.Value, def.Rarity);
                if (!buckets.TryGetValue(key, out var list))
                    buckets[key] = list = new List<CardDefinition>();
                list.Add(def);
            }
            if (buckets.Count == 0) return null;

            // Roll a pool, then a rarity. An empty combo re-rolls both, excluding
            // the combos already tried, so it never repeats one and always
            // terminates (at most 3 pools x 4 rarities = 12 iterations).
            var tried = new HashSet<(Pool, Rarity)>();
            while (TryRollPool(rng, tried, out var pool))
            {
                var rarity = RollRarity(rng, pool, tried);
                var key = (pool, rarity);
                if (buckets.TryGetValue(key, out var candidates) && candidates.Count > 0)
                    return rng.Pick(candidates);
                tried.Add(key);
            }

            return null;
        }

        /// <summary>
        /// Which pool a card falls in for this player, or null if the card is not
        /// offerable to them at all (signed to another hero, or an archetype they
        /// don't share). Each card sorts into exactly ONE pool — character beats
        /// archetype beats common — so the pool roll is well-defined.
        /// </summary>
        public static Pool? ClassifyForPlayer(CardDefinition def, Player player)
        {
            if (def == null || player == null) return null;

            bool hasHero = def.Heroes != null && def.Heroes.Count > 0;
            bool hasClass = HasNonColorlessArchetype(def);

            // Signed to THIS hero -> the character pool, first and foremost.
            if (hasHero && !string.IsNullOrEmpty(player.HeroId) && def.Heroes.Contains(player.HeroId))
                return Pool.Character;

            // Shares one of the hero's real (non-Colorless) archetypes.
            //TODO determine whether to include cards that have an archetype the hero has, and an additional archetype
            // the hero doesn't have
            if (player.Archetypes != null && def.Archetypes != null)
                foreach (var archetype in player.Archetypes)
                    if (archetype != Archetype.Colorless && def.Archetypes.Contains(archetype))
                        return Pool.Archetype;

            // Neutral: no hero, no class -> open to everyone.
            if (!hasHero && !hasClass)
                return Pool.Common;

            // Signed to someone else, or a class this hero doesn't share.
            return null;
        }

        /// <summary>True if the card has any archetype other than Colorless. Colorless
        /// means "no class", so a Colorless-only (or empty) card is treated as neutral.</summary>
        public static bool HasNonColorlessArchetype(CardDefinition def)
        {
            if (def == null || def.Archetypes == null) return false;
            foreach (var archetype in def.Archetypes)
                if (archetype != Archetype.Colorless) return true;
            return false;
        }

        // ------------------------------------------------------------------
        // dice
        // ------------------------------------------------------------------

        static int PoolWeight(Pool pool) => pool switch
        {
            Pool.Character => CharacterPoolWeight,
            Pool.Archetype => ArchetypePoolWeight,
            Pool.Common => CommonPoolWeight,
            _ => 0,
        };

        static int RarityWeight(Rarity rarity) => rarity switch
        {
            Rarity.Common => CommonRarityWeight,
            Rarity.Rare => RareRarityWeight,
            Rarity.Epic => EpicRarityWeight,
            Rarity.Legendary => LegendaryRarityWeight,
            _ => 0,
        };

        /// <summary>A pool is still in play while it has any rarity we haven't tried.</summary>
        static bool PoolHasUntriedRarity(Pool pool, HashSet<(Pool, Rarity)> tried)
        {
            foreach (var rarity in AllRarities)
                if (!tried.Contains((pool, rarity))) return true;
            return false;
        }

        /// <summary>
        /// Weighted pick of a pool that still has an untried rarity. False when
        /// every pool is exhausted — the signal that no offerable combo is left.
        /// </summary>
        static bool TryRollPool(GameRng rng, HashSet<(Pool, Rarity)> tried, out Pool chosen)
        {
            chosen = default;

            int total = 0;
            foreach (var pool in AllPools)
                if (PoolHasUntriedRarity(pool, tried)) total += PoolWeight(pool);

            if (total > 0)
            {
                int roll = rng.Next(total);
                foreach (var pool in AllPools)
                {
                    if (!PoolHasUntriedRarity(pool, tried)) continue;
                    roll -= PoolWeight(pool);
                    if (roll < 0) { chosen = pool; return true; }
                }
            }

            // Only zero-weight pools remain (a knob was zeroed): still make
            // progress rather than stalling, picking the first available.
            foreach (var pool in AllPools)
                if (PoolHasUntriedRarity(pool, tried)) { chosen = pool; return true; }

            return false;
        }

        /// <summary>Weighted pick of a not-yet-tried rarity within the chosen pool.</summary>
        static Rarity RollRarity(GameRng rng, Pool pool, HashSet<(Pool, Rarity)> tried)
        {
            int total = 0;
            foreach (var rarity in AllRarities)
                if (!tried.Contains((pool, rarity))) total += RarityWeight(rarity);

            if (total > 0)
            {
                int roll = rng.Next(total);
                foreach (var rarity in AllRarities)
                {
                    if (tried.Contains((pool, rarity))) continue;
                    roll -= RarityWeight(rarity);
                    if (roll < 0) return rarity;
                }
            }

            // Only zero-weight rarities remain: pick the first untried one so the
            // caller can still discover (and exclude) the combo. TryRollPool only
            // hands us a pool with an untried rarity, so one always exists.
            foreach (var rarity in AllRarities)
                if (!tried.Contains((pool, rarity))) return rarity;

            return Rarity.Common; // unreachable
        }
    }
}
