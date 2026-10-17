using System.Collections.Generic;
using NUnit.Framework;
using Game.Core.Packs;
using Game.Core.Util;

namespace Game.Core.Tests
{
    /// <summary>
    /// Amount: the shared "how many, and which ones" vocabulary used by slot
    /// effects, grants and stock. Small enough to pin exactly, and everything
    /// built on top inherits whatever is wrong here, so it is worth pinning.
    /// </summary>
    public class AmountTests
    {
        static List<string> Four() => new List<string> { "a", "b", "c", "d" };

        [Test]
        public void All_TakesEverything()
        {
            var rng = new GameRng(1);
            Assert.AreEqual(Four(), Amount.All().Pick(rng, Four()));
        }

        [Test]
        public void Exactly_TakesFromTheFront_InOrder()
        {
            var rng = new GameRng(1);
            Assert.AreEqual(new[] { "a", "b" }, Amount.Exactly(2).Pick(rng, Four()));
        }

        [Test]
        public void Random_TakesThatMany_WithoutRepeats()
        {
            var rng = new GameRng(99);
            for (int i = 0; i < 40; i++)
            {
                var picked = Amount.Random(2).Pick(rng, Four());
                Assert.AreEqual(2, picked.Count);
                CollectionAssert.AllItemsAreUnique(picked);
                CollectionAssert.IsSubsetOf(picked, Four());
            }
        }

        [Test]
        public void Random_ActuallyVaries()
        {
            var rng = new GameRng(5);
            var seen = new HashSet<string>();
            for (int i = 0; i < 60; i++)
                seen.Add(string.Join(",", Amount.Random(2).Pick(rng, Four())));
            Assert.Greater(seen.Count, 1, "a random pick that never varies isn't random");
        }

        [Test]
        public void RandomBetween_StaysInRange_Inclusive()
        {
            var rng = new GameRng(7);
            var counts = new HashSet<int>();
            for (int i = 0; i < 200; i++)
            {
                var picked = Amount.Between(1, 3).Pick(rng, Four());
                Assert.GreaterOrEqual(picked.Count, 1);
                Assert.LessOrEqual(picked.Count, 3);
                CollectionAssert.AllItemsAreUnique(picked);
                counts.Add(picked.Count);
            }
            Assert.IsTrue(counts.Contains(1) && counts.Contains(3),
                "both ends of the range must be reachable");
        }

        [Test]
        public void NeverTakesMoreThanExist()
        {
            var rng = new GameRng(3);
            Assert.AreEqual(4, Amount.Exactly(10).Pick(rng, Four()).Count);
            Assert.AreEqual(4, Amount.Random(10).Pick(rng, Four()).Count);
            Assert.AreEqual(4, Amount.Between(8, 12).Pick(rng, Four()).Count);
        }

        [Test]
        public void EmptyAndZero_AreSafe()
        {
            var rng = new GameRng(3);
            Assert.IsEmpty(Amount.All().Pick(rng, new List<string>()));
            Assert.IsEmpty(Amount.Exactly(0).Pick(rng, Four()));
            Assert.IsEmpty(Amount.Random(-1).Pick(rng, Four()));
            Assert.IsEmpty(Amount.All().Pick<string>(rng, null));
        }

        [Test]
        public void SameSeed_PicksTheSame()
        {
            var a = Amount.Random(2).Pick(new GameRng(42), Four());
            var b = Amount.Random(2).Pick(new GameRng(42), Four());
            Assert.AreEqual(a, b, "picking must come only from GameRng");
        }
    }
}
