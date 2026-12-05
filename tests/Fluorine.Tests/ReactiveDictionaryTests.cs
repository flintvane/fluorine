using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Fluorine
{
    public class ReactiveDictionaryTests
    {
        [Fact(DisplayName = "cs12.23-05 Create(true) sorts; else hashed")]
        public void Rule_12_23_05_CreateBoolPicksHashedOrSorted()
        {
            var sorted = ReactiveDictionary<int, string>.Create(true);
            var hashed = ReactiveDictionary<int, string>.Create(false);
            var hashedDefault = ReactiveDictionary<int, string>.Create();

            Assert.IsType<ReactiveSortedDictionary<int, string>>(sorted);
            Assert.IsType<ReactiveHashedDictionary<int, string>>(hashed);
            Assert.IsType<ReactiveHashedDictionary<int, string>>(hashedDefault);

            var added = new (int Key, string Value)[] { (3, "c"), (1, "a"), (4, "d"), (2, "b") };
            foreach (var (key, value) in added)
            {
                Assert.True(sorted.Add(key, value));
                Assert.True(hashed.Add(key, value));
                Assert.True(hashedDefault.Add(key, value));
            }

            Assert.Equal(new[] { 1, 2, 3, 4 }, sorted.Keys.ToArray());
            Assert.Equal(new[] { 1, 2, 3, 4 }, sorted.Entries.Select(e => e.Key).ToArray());
            Assert.Equal(new[] { "a", "b", "c", "d" }, sorted.Entries.Select(e => e.Value).ToArray());

            var expected = new Dictionary<int, string> { [3] = "c", [1] = "a", [4] = "d", [2] = "b" };
            AssertHasExactly(hashed.Entries, expected);
            AssertHasExactly(hashedDefault.Entries, expected);
        }

        static void AssertHasExactly(
            IReadOnlyDictionary<int, string> actual,
            Dictionary<int, string> expected)
        {
            Assert.Equal(expected.Count, actual.Count);
            foreach (var pair in expected)
            {
                Assert.True(actual.TryGetValue(pair.Key, out var value));
                Assert.Equal(pair.Value, value);
            }
        }
    }
}
