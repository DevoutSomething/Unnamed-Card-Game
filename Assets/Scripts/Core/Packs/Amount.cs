using System.Collections.Generic;
using Game.Core.Util;

namespace Game.Core.Packs
{
    /// <summary>How an <see cref="Amount"/> decides how many, and which.</summary>
    public enum AmountMode
    {
        /// <summary>Every one of them.</summary>
        All,
        /// <summary>The first <see cref="Amount.Low"/>, in order.</summary>
        Exactly,
        /// <summary><see cref="Amount.Low"/> of them, chosen at random.</summary>
        Random,
        /// <summary>A random count in [Low, High], chosen at random.</summary>
        RandomBetween,
    }

    /// <summary>
    /// "How many, and which ones" — the one vocabulary shared by everything that
    /// acts on a number of things: how many shop slots an effect hits, how many
    /// packs a grant hands over, how much stock to add.
    ///
    /// Having one type means "all of them" and "two at random" mean exactly the
    /// same thing wherever they appear, and a new effect gets both for free.
    /// Every random choice goes through <see cref="GameRng"/>, so the host stays
    /// the only authority.
    /// </summary>
    public class Amount
    {
        public AmountMode Mode = AmountMode.Exactly;
        /// <summary>The count, or the low end of a range.</summary>
        public int Low = 1;
        /// <summary>The high end, only read when Mode is RandomBetween.</summary>
        public int High;

        public static Amount All() => new Amount { Mode = AmountMode.All };
        public static Amount Exactly(int n) => new Amount { Mode = AmountMode.Exactly, Low = n };
        public static Amount Random(int n) => new Amount { Mode = AmountMode.Random, Low = n };
        public static Amount Between(int low, int high) =>
            new Amount { Mode = AmountMode.RandomBetween, Low = low, High = high };

        /// <summary>
        /// How many to take out of <paramref name="available"/>. Never negative
        /// and never more than there are, so a caller can use it as a loop bound
        /// without re-checking.
        /// </summary>
        public int Count(GameRng rng, int available)
        {
            if (available <= 0) return 0;
            switch (Mode)
            {
                case AmountMode.All:
                    return available;
                case AmountMode.RandomBetween:
                {
                    int low = System.Math.Max(0, System.Math.Min(Low, High));
                    int high = System.Math.Max(Low, High);
                    // Next is exclusive on the high end; a range is inclusive.
                    int rolled = rng == null ? low : rng.Next(low, high + 1);
                    return System.Math.Min(rolled, available);
                }
                default:
                    return System.Math.Min(System.Math.Max(0, Low), available);
            }
        }

        /// <summary>
        /// The actual things chosen. Ordered modes take from the front; random
        /// modes take distinct entries at random, never the same one twice.
        /// </summary>
        public List<T> Pick<T>(GameRng rng, IReadOnlyList<T> candidates)
        {
            var chosen = new List<T>();
            if (candidates == null || candidates.Count == 0) return chosen;

            int take = Count(rng, candidates.Count);
            if (take <= 0) return chosen;

            if (Mode == AmountMode.All || Mode == AmountMode.Exactly || rng == null)
            {
                for (int i = 0; i < take; i++) chosen.Add(candidates[i]);
                return chosen;
            }

            // Random without repeats: shuffle the indices and take the front.
            var indices = new List<int>();
            for (int i = 0; i < candidates.Count; i++) indices.Add(i);
            rng.Shuffle(indices);
            for (int i = 0; i < take; i++) chosen.Add(candidates[indices[i]]);
            return chosen;
        }

        public override string ToString() => Mode switch
        {
            AmountMode.All => "all",
            AmountMode.Exactly => Low.ToString(),
            AmountMode.Random => $"{Low} at random",
            _ => $"{Low}-{High} at random",
        };
    }
}
