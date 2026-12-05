using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Fluorine
{
    public class ReactiveSetTests
    {
        [Fact(DisplayName = "cs12.23-04 Create(true) sorts; else hashed")]
        public void Rule_12_23_04_CreateBoolPicksHashedOrSorted()
        {
            var sorted = ReactiveSet<int>.Create(true);
            var hashed = ReactiveSet<int>.Create(false);
            var hashedDefault = ReactiveSet<int>.Create();

            Assert.IsType<ReactiveSortedSet<int>>(sorted);
            Assert.IsType<ReactiveHashedSet<int>>(hashed);
            Assert.IsType<ReactiveHashedSet<int>>(hashedDefault);

            foreach (var n in new[] { 3, 1, 4, 2 })
            {
                Assert.True(sorted.Add(n));
                Assert.True(hashed.Add(n));
                Assert.True(hashedDefault.Add(n));
            }

            Assert.Equal(new[] { 1, 2, 3, 4 }, sorted.Values.ToArray());
            AssertHasExactly(hashed.Values, 1, 2, 3, 4);
            AssertHasExactly(hashedDefault.Values, 1, 2, 3, 4);
        }

        static void AssertHasExactly(IEnumerable<int> actual, params int[] expected)
        {
            Assert.True(new HashSet<int>(actual).SetEquals(expected));
            Assert.Equal(expected.Length, actual.Count());
        }
    }
}
