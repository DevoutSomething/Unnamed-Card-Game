using System.Collections.Generic;
using System.Text;
using Game.Cards;
using Game.Core.Packs;
using Game.Core.State;
using Game.Core.Util;

namespace Game.Core.Server
{
    /// <summary>
    /// Opens a pack a thousand times and says what actually came out.
    ///
    /// A pack is a pile of filters and weights, and filters lie: one that matches
    /// nothing rolls nothing, and a rarity weight with no cards behind it quietly
    /// never pays. Reading the authored numbers tells you what you MEANT. This
    /// tells you what the pack does.
    ///
    /// Dev tools only (DevCommand "simpack"), so it never runs in a real match and
    /// cannot touch one: it clones nothing and mutates nothing, rolling on its own
    /// scratch state so the live match's RNG stream is untouched.
    /// </summary>
    public static class PackSimulator
    {
        public const int DefaultRuns = 1000;

        /// <summary>A human-readable report: rarity spread, the commonest cards,
        /// price vs what it's worth, and every content gap it tripped over.</summary>
        public static string Report(GameState state, Player player, PackDefinition pack, int runs)
        {
            if (pack == null || player == null) return "no pack";
            runs = System.Math.Max(1, runs);

            var byRarity = new Dictionary<Rarity, int>();
            var byCard = new Dictionary<string, int>();
            var problems = new List<string>();
            int totalCards = 0, emptySlots = 0;

            // A scratch state so the real match's RNG is not advanced by a dev
            // tool - otherwise simulating would change the game being played.
            var scratch = new SimState(state, player);

            for (int run = 0; run < runs; run++)
            {
                var rolled = PackRoller.Roll(scratch.State, scratch.Player, pack);
                foreach (var slot in rolled.Slots)
                {
                    if (slot.Cards.Count == 0) emptySlots++;
                    foreach (var def in slot.Cards)
                    {
                        totalCards++;
                        byRarity[def.Rarity] = byRarity.TryGetValue(def.Rarity, out int r) ? r + 1 : 1;
                        byCard[def.CardId] = byCard.TryGetValue(def.CardId, out int c) ? c + 1 : 1;
                    }
                }
                foreach (string problem in rolled.Problems)
                    if (!problems.Contains(problem)) problems.Add(problem);
            }

            var text = new StringBuilder();
            text.Append($"{pack.DisplayName} ({pack.Id}) x{runs} for '{player.HeroId ?? "(no hero)"}'\n");
            text.Append($"  {totalCards / (float)runs:0.##} cards per pack");
            if (emptySlots > 0)
                text.Append($"  -  {emptySlots / (float)runs:0.##} EMPTY slots per pack");
            text.Append('\n');

            text.Append("  rarity: ");
            foreach (var rarity in new[] { Rarity.Common, Rarity.Rare, Rarity.Epic,
                                           Rarity.Mythic, Rarity.Legendary })
            {
                int count = byRarity.TryGetValue(rarity, out int n) ? n : 0;
                if (count == 0) continue;
                text.Append($"{rarity} {100f * count / System.Math.Max(1, totalCards):0.#}%  ");
            }
            text.Append('\n');

            int price = pack.PriceFor(state, player);
            float worth = 0f;
            foreach (var row in PackPricing.Explain(pack, new PackContext(state, player)))
                worth += row.Value;
            text.Append($"  price {price}");
            if (pack.PriceOverride.HasValue)
                text.Append($" (pinned; the model says {PackPricing.Round(worth * pack.Markup)})");
            text.Append($"  -  worth {worth:0}");
            if (worth > 0.01f)
                text.Append($"  -  you pay {100f * price / worth:0}% of value");
            text.Append('\n');

            text.Append($"  distinct cards seen: {byCard.Count}\n");
            foreach (string problem in problems)
                text.Append($"  PROBLEM: {problem}\n");
            return text.ToString().TrimEnd();
        }

        /// <summary>
        /// A throwaway state that borrows the real player's hero, deck and gold but
        /// has its OWN rng, so simulating never shifts the live match's rolls.
        /// </summary>
        class SimState
        {
            public readonly GameState State;
            public readonly Player Player;

            public SimState(GameState source, Player player)
            {
                State = new GameState(System.Environment.TickCount);
                State.TestMode = source != null && source.TestMode;
                Player = State.Players[0];
                Player.HeroId = player.HeroId;
                Player.Archetypes = new List<Archetype>(player.Archetypes);
                Player.Augments = new List<string>(player.Augments);   // Lucky changes the odds
                Player.Gold = player.Gold;
                Player.EnergyPerTurn = player.EnergyPerTurn;
                Player.Deck.AddRange(player.Deck);
            }
        }
    }
}
