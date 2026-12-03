using System;
using System.Collections.Generic;
using Xunit;

namespace Fluorine
{
    public class ReactiveDictionaryInterfaceTests : CollectionAcceptanceTest
    {
        static readonly IComparer<K> ById = Comparer<K>.Create((x, y) =>
        {
            if (ReferenceEquals(x, y))
                return 0;
            if (x == null)
                return -1;
            if (y == null)
                return 1;
            return x.Id.CompareTo(y.Id);
        });

        static IReactiveDictionary<K, string> NewDict() => new ReactiveDictionary<K, string>();

        static IReactiveDictionary<K, string> NewSortedDict() => new ReactiveSortedDictionary<K, string>(ById);

        static void Check(IReactiveDictionary<K, string> map)
        {
            if (map is ReactiveSortedDictionary<K, string> sorted)
                sorted.CheckInvariants();
        }

        static void AssertPicture(IReactiveDictionaryVersion<K, string> entries, params (K Key, string Value)[] expected)
        {
            Assert.Equal(expected.Length, entries.Count);
            foreach (var (key, value) in expected)
            {
                Assert.True(entries.ContainsKey(key));
                Assert.True(entries.TryGetValue(key, out var got));
                Assert.Equal(value, got);
                Assert.Equal(value, entries[key]);
            }

            var pairs = new List<KeyValuePair<K, string>>();
            foreach (var pair in entries)
                pairs.Add(pair);
            Assert.Equal(expected.Length, pairs.Count);
            foreach (var (key, value) in expected)
                Assert.Contains(pairs, pair => Equals(pair.Key, key) && pair.Value == value);

            var keys = new List<K>(entries.Keys);
            var values = new List<string>(entries.Values);
            Assert.Equal(expected.Length, keys.Count);
            Assert.Equal(expected.Length, values.Count);
            foreach (var (key, value) in expected)
            {
                Assert.Contains(key, keys);
                Assert.Contains(value, values);
            }
        }

        [Fact(DisplayName = "cs12.5-07 IReactiveDictionary writes trigger")]
        public void Rule_12_5_07_WritesChangeContentsAndTrigger() =>
            WritesChangeContentsAndTrigger(NewDict());

        [Fact(DisplayName = "cs12.5-07 IReactiveDictionary writes trigger")]
        public void Rule_12_5_07_SortedWritesChangeContentsAndTrigger() =>
            WritesChangeContentsAndTrigger(NewSortedDict());

        static void WritesChangeContentsAndTrigger(IReactiveDictionary<K, string> map)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var entriesRuns = 0;
                var countRuns = 0;
                var containsRuns = 0;
                var tryRuns = 0;
                var indexRuns = 0;
                var indexMissing = 0;
                new Reactor(scheduler).Add(() =>
                {
                    var unused = map.Entries;
                    entriesRuns++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    var unused = map.Count;
                    countRuns++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    map.ContainsKey(k1);
                    containsRuns++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    map.TryGetValue(k1, out _);
                    tryRuns++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    try
                    {
                        var unused = map[k1];
                    }
                    catch (KeyNotFoundException)
                    {
                        indexMissing++;
                    }

                    indexRuns++;
                });
                scheduler.Pump();
                Assert.Equal(1, entriesRuns);
                Assert.Equal(1, countRuns);
                Assert.Equal(1, containsRuns);
                Assert.Equal(1, tryRuns);
                Assert.Equal(1, indexRuns);
                Assert.Equal(1, indexMissing);

                Assert.True(map.Add(k1, "a"));
                scheduler.Pump();
                Assert.Equal(2, entriesRuns);
                Assert.Equal(2, countRuns);
                Assert.Equal(2, containsRuns);
                Assert.Equal(2, tryRuns);
                Assert.Equal(2, indexRuns);
                Assert.Equal(1, indexMissing);
                Assert.Equal("a", map[k1]);
                Assert.Equal(1, map.Count);

                Assert.False(map.Add(k1p, "z"));
                scheduler.Pump();
                Assert.Equal(2, entriesRuns);
                Assert.Equal(2, countRuns);
                Assert.Equal(2, containsRuns);
                Assert.Equal(2, tryRuns);
                Assert.Equal(2, indexRuns);
                Assert.Equal("a", map[k1]);

                Assert.True(map.SetValue(k1, "b"));
                scheduler.Pump();
                Assert.Equal(3, entriesRuns);
                Assert.Equal(3, countRuns);
                Assert.Equal(2, containsRuns);
                Assert.Equal(3, tryRuns);
                Assert.Equal(3, indexRuns);
                Assert.Equal("b", map[k1]);

                Assert.False(map.SetValue(k1, "b", out var old));
                Assert.Equal("b", old);
                scheduler.Pump();
                Assert.Equal(3, entriesRuns);
                Assert.Equal(3, countRuns);
                Assert.Equal(2, containsRuns);
                Assert.Equal(3, tryRuns);
                Assert.Equal(3, indexRuns);

                map[k1] = "c";
                scheduler.Pump();
                Assert.Equal(4, entriesRuns);
                Assert.Equal(4, countRuns);
                Assert.Equal(2, containsRuns);
                Assert.Equal(4, tryRuns);
                Assert.Equal(4, indexRuns);
                Assert.Equal("c", map[k1]);

                Assert.True(map.Add(k2, "x"));
                scheduler.Pump();
                Assert.Equal(5, entriesRuns);
                Assert.Equal(5, countRuns);
                Assert.Equal(2, containsRuns);
                Assert.Equal(4, tryRuns);
                Assert.Equal(4, indexRuns);

                Assert.False(map.Remove(k3));
                scheduler.Pump();
                Assert.Equal(5, entriesRuns);
                Assert.Equal(5, countRuns);
                Assert.Equal(2, containsRuns);
                Assert.Equal(4, tryRuns);
                Assert.Equal(4, indexRuns);

                Assert.True(map.Remove(k1));
                scheduler.Pump();
                Assert.Equal(6, entriesRuns);
                Assert.Equal(6, countRuns);
                Assert.Equal(3, containsRuns);
                Assert.Equal(5, tryRuns);
                Assert.Equal(5, indexRuns);
                Assert.Equal(2, indexMissing);
                Assert.False(map.ContainsKey(k1));

                map.Clear();
                scheduler.Pump();
                Assert.Equal(7, entriesRuns);
                Assert.Equal(7, countRuns);
                Assert.Equal(3, containsRuns);
                Assert.Equal(5, tryRuns);
                Assert.Equal(5, indexRuns);
                Assert.Equal(0, map.Count);
                Assert.False(map.ContainsKey(k2));
                Check(map);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.12-04 IReactiveDictionary Entries picture")]
        public void Rule_12_12_04_EntriesIsAnImmutablePicture() =>
            EntriesIsAnImmutablePicture(NewDict());

        [Fact(DisplayName = "cs12.12-04 IReactiveDictionary Entries picture")]
        public void Rule_12_12_04_SortedEntriesIsAnImmutablePicture() =>
            EntriesIsAnImmutablePicture(NewSortedDict());

        static void EntriesIsAnImmutablePicture(IReactiveDictionary<K, string> map)
        {
            Assert.True(map.Add(k1, "a"));
            Assert.True(map.Add(k2, "b"));
            var picture = map.Entries;
            AssertPicture(picture, (k1, "a"), (k2, "b"));
            Assert.False(picture.ContainsKey(k3));
            Assert.False(picture.TryGetValue(k3, out _));
            Assert.Throws<KeyNotFoundException>(() =>
            {
                var unused = picture[k3];
            });

            map[k1] = "z";
            Assert.True(map.Add(k3, "c"));
            Assert.True(map.Remove(k2));
            AssertPicture(picture, (k1, "a"), (k2, "b"));
            Assert.False(picture.ContainsKey(k3));
            Assert.Equal(2, map.Count);
            Assert.Equal("z", map[k1]);
            Assert.False(map.ContainsKey(k2));
            Assert.Equal("c", map[k3]);
            Check(map);
        }

        [Fact(DisplayName = "cs12.13-10 Dictionary version Diff, null empty")]
        public void Rule_12_13_10_DiffOfTheSameDictionary() =>
            DiffOfTheSameDictionary(NewDict());

        [Fact(DisplayName = "cs12.13-10 Dictionary version Diff, null empty")]
        public void Rule_12_13_10_SortedDiffOfTheSameDictionary() =>
            DiffOfTheSameDictionary(NewSortedDict());

        static void DiffOfTheSameDictionary(IReactiveDictionary<K, string> map)
        {
            var v0 = map.Entries;
            Assert.Empty(v0.Diff(null));
            Assert.True(map.Add(k1, "a"));
            Assert.True(map.Add(k2, "b"));
            var v1 = map.Entries;
            AssertDictTags(v1.Diff(v0), "Added:1:a:", "Added:2:b:");
            AssertDictTags(v1.Diff(null), "Added:1:a:", "Added:2:b:");
            Assert.True(map.SetValue(k1, "c"));
            Assert.True(map.Remove(k2));
            Assert.True(map.Add(k3, "d"));
            var v2 = map.Entries;
            AssertDictTags(v2.Diff(v1), "Updated:1:c:a", "Removed:2:b:", "Added:3:d:");
            AssertDictTags(v2.Diff(null), "Added:1:c:", "Added:3:d:");
            map.Clear();
            Assert.Empty(map.Entries.Diff(null));
            Check(map);
        }

        [Fact(DisplayName = "cs12.13-09 Diff other collection throws")]
        public void Rule_12_13_09_DiffOfAnotherDictionaryOrKindThrows()
        {
            var first = NewDict();
            var second = NewDict();
            var sorted = NewSortedDict();
            first.Add(k1, "a");
            second.Add(k1, "a");
            sorted.Add(k1, "a");
            IReactiveDictionaryVersion<K, string> a = first.Entries;
            IReactiveDictionaryVersion<K, string> b = second.Entries;
            IReactiveDictionaryVersion<K, string> c = sorted.Entries;
            var ex = Assert.Throws<ReactiveException>(() => a.Diff(b));
            Assert.Equal("Versions can only be compared if they come from the same dictionary.", ex.Message);
            Assert.Throws<ReactiveException>(() => b.Diff(a));
            Assert.Throws<ReactiveException>(() => a.Diff(c));
            Assert.Throws<ReactiveException>(() => c.Diff(a));
            Assert.Equal(1, a.Count);
            Assert.Equal("a", a[k1]);
            Assert.Equal(1, b.Count);
            Assert.Equal("a", b[k1]);
            Assert.Equal(1, c.Count);
            Assert.Equal("a", c[k1]);
            Assert.Empty(a.Diff(a));
        }
    }
}
