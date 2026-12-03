using System;
using System.Collections.Generic;
using Xunit;

namespace Fluorine
{
    public class ReactiveCollectionApplyTests : CollectionAcceptanceTest
    {
        static readonly K k4 = new(4);

        static readonly K k2p = new(2);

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

        static IReactiveSet<K> NewSet() => new ReactiveSet<K>();

        static IReactiveSet<K> NewSortedSet() => new ReactiveSortedSet<K>(ById);

        static IReactiveSet<string> NewIgnoreCaseSet() => new ReactiveSet<string>(StringComparer.OrdinalIgnoreCase);

        static IReactiveSet<string> NewIgnoreCaseSortedSet() => new ReactiveSortedSet<string>(StringComparer.OrdinalIgnoreCase);

        static IReactiveDictionary<K, string> NewDict() => new ReactiveDictionary<K, string>();

        static IReactiveDictionary<K, string> NewSortedDict() => new ReactiveSortedDictionary<K, string>(ById);

        static IReactiveDictionary<string, string> NewIgnoreCaseDict() =>
            new ReactiveDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static IReactiveDictionary<string, string> NewIgnoreCaseSortedDict() =>
            new ReactiveSortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static SetChange<T> Added<T>(T item) => new(ChangeKind.Added, item);

        static SetChange<T> Removed<T>(T item) => new(ChangeKind.Removed, item);

        static SetChange<T> Updated<T>(T item) => new(ChangeKind.Updated, item);

        static DictChange<TKey, TValue> DAdded<TKey, TValue>(TKey key, TValue value) =>
            new(ChangeKind.Added, key, value, default);

        static DictChange<TKey, TValue> DRemoved<TKey, TValue>(TKey key) =>
            new(ChangeKind.Removed, key, default, default);

        static DictChange<TKey, TValue> DUpdated<TKey, TValue>(TKey key, TValue value) =>
            new(ChangeKind.Updated, key, value, default);

        static void Check<T>(IReactiveSet<T> set)
        {
            if (set is ReactiveSortedSet<T> sorted)
                sorted.CheckInvariants();
        }

        static void Check<TKey, TValue>(IReactiveDictionary<TKey, TValue> map)
        {
            if (map is ReactiveSortedDictionary<TKey, TValue> sorted)
                sorted.CheckInvariants();
        }

        static K Stored(IReactiveSetVersion<K> values, K key)
        {
            foreach (var item in values)
            {
                if (Equals(item, key))
                    return item;
            }

            throw new InvalidOperationException("element not present");
        }

        static K Stored(IReactiveSet<K> set, K key) => Stored(set.Values, key);

        static void AssertPicture(IReactiveSetVersion<K> values, params K[] expected)
        {
            Assert.Equal(expected.Length, values.Count);
            var seen = new List<K>(values);
            Assert.Equal(expected.Length, seen.Count);
            foreach (var key in expected)
            {
                Assert.True(values.Contains(key));
                Assert.Contains(key, seen);
            }
        }

        static void AssertItems(IReactiveSet<string> set, params string[] expected)
        {
            var seen = new List<string>(set.Values);
            seen.Sort(StringComparer.Ordinal);
            var sorted = (string[])expected.Clone();
            Array.Sort(sorted, StringComparer.Ordinal);
            Assert.Equal(sorted, seen.ToArray());
            Assert.Equal(expected.Length, set.Count);
        }

        static void AssertPicture(IReactiveDictionaryVersion<K, string> entries, params (K Key, string Value)[] expected)
        {
            Assert.Equal(expected.Length, entries.Count);
            var pairs = new List<KeyValuePair<K, string>>(entries);
            Assert.Equal(expected.Length, pairs.Count);
            foreach (var (key, value) in expected)
            {
                Assert.True(entries.ContainsKey(key));
                Assert.True(entries.TryGetValue(key, out var got));
                Assert.Equal(value, got);
                Assert.Equal(value, entries[key]);
                Assert.Contains(pairs, pair => Equals(pair.Key, key) && pair.Value == value);
            }
        }

        static void AssertKeys(IReactiveDictionary<string, string> map, params string[] expected)
        {
            var seen = new List<string>(map.Entries.Keys);
            seen.Sort(StringComparer.Ordinal);
            var sorted = (string[])expected.Clone();
            Array.Sort(sorted, StringComparer.Ordinal);
            Assert.Equal(sorted, seen.ToArray());
            Assert.Equal(expected.Length, map.Count);
        }

        // ---- sets (cs12.16) ----

        [Fact(DisplayName = "cs12.16-01 Apply of a Diff turns mirror into V2")]
        public void Rule_12_16_01_SetMirrorFollowsDiff() =>
            SetMirrorFollowsDiff(NewSet(), NewSet());

        [Fact(DisplayName = "cs12.16-01 Apply of a Diff turns mirror into V2")]
        public void Rule_12_16_01_SortedSetMirrorFollowsDiff() =>
            SetMirrorFollowsDiff(NewSortedSet(), NewSortedSet());

        [Fact(DisplayName = "cs12.16-01 Apply of a Diff turns mirror into V2")]
        public void Rule_12_16_01_SortedSetDiffAppliedToSet() =>
            SetMirrorFollowsDiff(NewSortedSet(), NewSet());

        [Fact(DisplayName = "cs12.16-01 Apply of a Diff turns mirror into V2")]
        public void Rule_12_16_01_SetDiffAppliedToSortedSet() =>
            SetMirrorFollowsDiff(NewSet(), NewSortedSet());

        static void SetMirrorFollowsDiff(IReactiveSet<K> source, IReactiveSet<K> mirror)
        {
            source.Add(k1);
            source.Add(k2);
            var v1 = source.Values;
            mirror.Add(k1);
            mirror.Add(k2);
            source.Remove(k1);
            source.Add(k1p);
            source.Remove(k2);
            source.Add(k3);
            var v2 = source.Values;
            AssertSetTags(v2.Diff(v1), "Updated:1:1", "Removed:2:null", "Added:3:null");

            Assert.True(mirror.Apply(v2.Diff(v1)));
            AssertPicture(mirror.Values, k1p, k3);
            Assert.Same(k1p, Stored(mirror, k1));
            Assert.Same(k3, Stored(mirror, k3));

            var applied = mirror.Values;
            Assert.Throws<ReactiveException>(() => mirror.Apply(v2.Diff(v1)));
            Assert.Same(applied, mirror.Values);

            Assert.True(mirror.Apply(v1.Diff(v2)));
            AssertPicture(mirror.Values, k1, k2);
            Assert.Same(k1, Stored(mirror, k1));
            AssertPicture(v2, k1p, k3);
            Check(source);
            Check(mirror);
        }

        [Fact(DisplayName = "cs12.16-02 Unfitting step throws, nothing changes")]
        public void Rule_12_16_02_UnfittingStepThrows() =>
            UnfittingStepThrows(NewSet());

        [Fact(DisplayName = "cs12.16-02 Unfitting step throws, nothing changes")]
        public void Rule_12_16_02_SortedSetUnfittingStepThrows() =>
            UnfittingStepThrows(NewSortedSet());

        static void UnfittingStepThrows(IReactiveSet<K> set)
        {
            set.Add(k1);
            set.Add(k2);
            var scheduler = new ManualScheduler();
            try
            {
                var valuesRuns = 0;
                var has1Runs = 0;
                var has3Runs = 0;
                new Reactor(scheduler).Add(() =>
                {
                    var unused = set.Values;
                    valuesRuns++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    set.Contains(k1);
                    has1Runs++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    set.Contains(k3);
                    has3Runs++;
                });
                scheduler.Pump();
                var before = set.Values;
                var cases = new[]
                {
                    new[] { Removed(k3) },
                    new[] { Added(k2) },
                    new[] { Added(k1p) },
                    new[] { Updated(k3) },
                    new[] { Removed(k1), Added(k3), Updated(k4) },
                    new[] { Removed(k1), Added(k3), Added(k2) },
                    new[] { Removed(k1), Updated(k1) },
                    new[] { Added(k3), Removed(k3) },
                };
                foreach (var changes in cases)
                {
                    Assert.Throws<ReactiveException>(() => set.Apply(changes));
                    scheduler.Pump();
                    Assert.Equal(1, valuesRuns);
                    Assert.Equal(1, has1Runs);
                    Assert.Equal(1, has3Runs);
                    Assert.Same(before, set.Values);
                    AssertPicture(set.Values, k1, k2);
                    Assert.Same(k1, Stored(set, k1));
                }

                Check(set);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.16-03 Order Removed, Added, Updated; collapse")]
        public void Rule_12_16_03_OrderWithCollapsingComparer() =>
            OrderWithCollapsingComparer(NewIgnoreCaseSet());

        [Fact(DisplayName = "cs12.16-03 Order Removed, Added, Updated; collapse")]
        public void Rule_12_16_03_SortedSetOrderWithCollapsingComparer() =>
            OrderWithCollapsingComparer(NewIgnoreCaseSortedSet());

        static void OrderWithCollapsingComparer(IReactiveSet<string> set)
        {
            set.Add("a");

            Assert.True(set.Apply([Added("A"), Removed("a")]));
            AssertItems(set, "A");

            var before = set.Values;
            Assert.Throws<ReactiveException>(() => set.Apply([Added("b"), Added("B")]));
            Assert.Throws<ReactiveException>(() => set.Apply([Added("a")]));
            Assert.Throws<ReactiveException>(() => set.Apply([Removed("a"), Removed("A")]));
            Assert.Throws<ReactiveException>(() => set.Apply([Removed("a"), Updated("a")]));
            Assert.Same(before, set.Values);
            AssertItems(set, "A");

            Assert.True(set.Apply([Added("b"), Updated("B")]));
            AssertItems(set, "A", "B");
            Assert.True(set.Contains("b"));

            Assert.True(set.Apply([Updated("C"), Added("c")]));
            AssertItems(set, "A", "B", "C");
            Check(set);
        }

        [Fact(DisplayName = "cs12.16-04 Updated stores the given instance")]
        public void Rule_12_16_04_UpdatedStoresTheGivenInstance() =>
            UpdatedStoresTheGivenInstance(NewSet());

        [Fact(DisplayName = "cs12.16-04 Updated stores the given instance")]
        public void Rule_12_16_04_SortedSetUpdatedStoresTheGivenInstance() =>
            UpdatedStoresTheGivenInstance(NewSortedSet());

        static void UpdatedStoresTheGivenInstance(IReactiveSet<K> set)
        {
            set.Add(k1);
            set.Add(k2);
            var before = set.Values;

            Assert.True(set.Apply([Updated(k1p)]));
            Assert.Same(k1p, Stored(set, k1));
            Assert.Same(k2, Stored(set, k2));
            Assert.Equal(2, set.Count);
            Assert.Same(k1, Stored(before, k1));
            AssertSetTags(set.Values.Diff(before), "Updated:1:1");

            Assert.True(set.Apply([Updated(k1)]));
            Assert.Same(k1, Stored(set, k1));

            Assert.True(set.Apply([Updated(k1), Updated(k1p)]));
            Assert.Same(k1p, Stored(set, k1));
            Assert.Equal(2, set.Count);
            Check(set);
        }

        [Fact(DisplayName = "cs12.16-05 No net change: false, no publish")]
        public void Rule_12_16_05_NoNetChangeReturnsFalse() =>
            NoNetChangeReturnsFalse(NewSet());

        [Fact(DisplayName = "cs12.16-05 No net change: false, no publish")]
        public void Rule_12_16_05_SortedSetNoNetChangeReturnsFalse() =>
            NoNetChangeReturnsFalse(NewSortedSet());

        static void NoNetChangeReturnsFalse(IReactiveSet<K> set)
        {
            set.Add(k1);
            set.Add(k2);
            var scheduler = new ManualScheduler();
            try
            {
                var valuesRuns = 0;
                var has1Runs = 0;
                new Reactor(scheduler).Add(() =>
                {
                    var unused = set.Values;
                    valuesRuns++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    set.Contains(k1);
                    has1Runs++;
                });
                scheduler.Pump();
                var before = set.Values;

                Assert.False(set.Apply([]));
                Assert.False(set.Apply([Updated(k1)]));
                Assert.False(set.Apply([Updated(k1), Updated(k2)]));
                Assert.False(set.Apply([Removed(k1), Added(k1)]));
                Assert.False(set.Apply([Updated(k1p), Updated(k1)]));
                scheduler.Pump();
                Assert.Equal(1, valuesRuns);
                Assert.Equal(1, has1Runs);
                Assert.Same(before, set.Values);
                Assert.Same(k1, Stored(set, k1));
                Check(set);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.16-05 No net change: false, no publish")]
        public void Rule_12_16_05_ValueTypeUpdatedIsNoChange()
        {
            foreach (IReactiveSet<int> set in new IReactiveSet<int>[] { new ReactiveSet<int>(), new ReactiveSortedSet<int>() })
            {
                set.Add(1);
                var before = set.Values;
                Assert.False(set.Apply([Updated(1)]));
                Assert.Same(before, set.Values);
                Assert.True(set.Apply([Added(2), Updated(2)]));
                Assert.Equal(2, set.Count);
            }
        }

        [Fact(DisplayName = "cs12.16-06 Apply publishes one Version")]
        public void Rule_12_16_06_ApplyPublishesOneVersion() =>
            ApplyPublishesOneVersion(NewSet());

        [Fact(DisplayName = "cs12.16-06 Apply publishes one Version")]
        public void Rule_12_16_06_SortedSetApplyPublishesOneVersion() =>
            ApplyPublishesOneVersion(NewSortedSet());

        static void ApplyPublishesOneVersion(IReactiveSet<K> set)
        {
            set.Add(k1);
            set.Add(k2);
            var scheduler = new ManualScheduler();
            try
            {
                var pictures = new List<(int Count, bool Has1, bool Has2, bool Has3, bool Has4)>();
                new Reactor(scheduler).Add(() =>
                {
                    var values = set.Values;
                    pictures.Add((values.Count, values.Contains(k1), values.Contains(k2), values.Contains(k3), values.Contains(k4)));
                });
                scheduler.Pump();
                Assert.Equal([(2, true, true, false, false)], pictures);
                var before = set.Values;

                Assert.True(set.Apply([Added(k3), Removed(k1), Added(k4), Updated(k2)]));
                scheduler.Pump();
                var after = set.Values;
                Assert.NotSame(before, after);
                AssertSetTags(after.Diff(before), "Removed:1:null", "Added:3:null", "Added:4:null");
                Assert.Equal(2, pictures.Count);
                Assert.Equal((3, false, true, true, true), pictures[1]);
                Check(set);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.16-07 Apply records no read")]
        public void Rule_12_16_07_ApplyRecordsNoRead() =>
            ApplyRecordsNoRead(NewSet());

        [Fact(DisplayName = "cs12.16-07 Apply records no read")]
        public void Rule_12_16_07_SortedSetApplyRecordsNoRead() =>
            ApplyRecordsNoRead(NewSortedSet());

        static void ApplyRecordsNoRead(IReactiveSet<K> set)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var runs = 0;
                new Reactor(scheduler).Add(() =>
                {
                    set.Apply([Added(k1), Added(k2)]);
                    set.Apply([Removed(k2), Added(k4)]);
                    runs++;
                });
                scheduler.Pump();
                Assert.Equal(1, runs);
                AssertPicture(set.Values, k1, k4);
                Assert.True(set.Add(k3));
                Assert.True(set.Remove(k1));
                scheduler.Pump();
                Assert.Equal(1, runs);
                AssertPicture(set.Values, k3, k4);
                Check(set);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.16-08 Whole once; presence if added/removed")]
        public void Rule_12_16_08_ApplyTriggers() =>
            ApplyTriggers(NewSet());

        [Fact(DisplayName = "cs12.16-08 Whole once; presence if added/removed")]
        public void Rule_12_16_08_SortedSetApplyTriggers() =>
            ApplyTriggers(NewSortedSet());

        static void ApplyTriggers(IReactiveSet<K> set)
        {
            set.Add(k1);
            set.Add(k2);
            var scheduler = new ManualScheduler();
            try
            {
                var valuesRuns = 0;
                var countRuns = 0;
                var n1 = 0;
                var n2 = 0;
                var n3 = 0;
                var n4 = 0;
                new Reactor(scheduler).Add(() =>
                {
                    var unused = set.Values;
                    valuesRuns++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    var unused = set.Count;
                    countRuns++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    set.Contains(k1);
                    n1++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    set.Contains(k2);
                    n2++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    set.Contains(k3);
                    n3++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    set.Contains(k4);
                    n4++;
                });
                scheduler.Pump();

                Assert.True(set.Apply([Removed(k1), Added(k3), Updated(k2p)]));
                scheduler.Pump();
                Assert.Equal(2, valuesRuns);
                Assert.Equal(2, countRuns);
                Assert.Equal(2, n1);
                Assert.Equal(1, n2);
                Assert.Equal(2, n3);
                Assert.Equal(1, n4);

                Assert.True(set.Apply([Updated(k3), Updated(k2)]));
                Assert.False(set.Apply([Updated(k2)]));
                scheduler.Pump();
                Assert.Equal(3, valuesRuns);
                Assert.Equal(3, countRuns);
                Assert.Equal(2, n1);
                Assert.Equal(1, n2);
                Assert.Equal(2, n3);
                Assert.Equal(1, n4);
                Check(set);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.16-09 Null sequence throws; null element ok")]
        public void Rule_12_16_09_NullCases() =>
            NullCases(NewSet());

        [Fact(DisplayName = "cs12.16-09 Null sequence throws; null element ok")]
        public void Rule_12_16_09_SortedSetNullCases() =>
            NullCases(NewSortedSet());

        static void NullCases(IReactiveSet<K> set)
        {
            set.Add(k1);
            var before = set.Values;
            Assert.Throws<ArgumentNullException>(() => set.Apply(null));
            Assert.Same(before, set.Values);

            Assert.True(set.Apply([Added((K)null)]));
            Assert.True(set.Contains(null));
            Assert.Equal(2, set.Count);
            Assert.Throws<ReactiveException>(() => set.Apply([Added((K)null)]));
            Assert.True(set.Apply([Removed((K)null)]));
            Assert.False(set.Contains(null));
            Assert.Equal(1, set.Count);
            Check(set);
        }

        // ---- dictionaries (cs12.17) ----

        [Fact(DisplayName = "cs12.17-01 Apply of a Diff turns mirror into V2")]
        public void Rule_12_17_01_DictionaryMirrorFollowsDiff() =>
            DictionaryMirrorFollowsDiff(NewDict(), NewDict());

        [Fact(DisplayName = "cs12.17-01 Apply of a Diff turns mirror into V2")]
        public void Rule_12_17_01_SortedDictionaryMirrorFollowsDiff() =>
            DictionaryMirrorFollowsDiff(NewSortedDict(), NewSortedDict());

        [Fact(DisplayName = "cs12.17-01 Apply of a Diff turns mirror into V2")]
        public void Rule_12_17_01_SortedDictionaryDiffAppliedToDictionary() =>
            DictionaryMirrorFollowsDiff(NewSortedDict(), NewDict());

        [Fact(DisplayName = "cs12.17-01 Apply of a Diff turns mirror into V2")]
        public void Rule_12_17_01_DictionaryDiffAppliedToSortedDictionary() =>
            DictionaryMirrorFollowsDiff(NewDict(), NewSortedDict());

        static void DictionaryMirrorFollowsDiff(IReactiveDictionary<K, string> source, IReactiveDictionary<K, string> mirror)
        {
            source.Add(k1, "a");
            source.Add(k2, "b");
            var v1 = source.Entries;
            mirror.Add(k1, "a");
            mirror.Add(k2, "b");
            source.SetValue(k1, "c");
            source.Remove(k2);
            source.Add(k3, "d");
            var v2 = source.Entries;
            AssertDictTags(v2.Diff(v1), "Updated:1:c:a", "Removed:2:b:", "Added:3:d:");

            Assert.True(mirror.Apply(v2.Diff(v1)));
            AssertPicture(mirror.Entries, (k1, "c"), (k3, "d"));

            var applied = mirror.Entries;
            Assert.Throws<ReactiveException>(() => mirror.Apply(v2.Diff(v1)));
            Assert.Same(applied, mirror.Entries);

            Assert.True(mirror.Apply(v1.Diff(v2)));
            AssertPicture(mirror.Entries, (k1, "a"), (k2, "b"));
            AssertPicture(v2, (k1, "c"), (k3, "d"));
            Check(source);
            Check(mirror);
        }

        [Fact(DisplayName = "cs12.17-02 Unfitting step throws, nothing changes")]
        public void Rule_12_17_02_UnfittingStepThrows() =>
            DictionaryUnfittingStepThrows(NewDict());

        [Fact(DisplayName = "cs12.17-02 Unfitting step throws, nothing changes")]
        public void Rule_12_17_02_SortedDictionaryUnfittingStepThrows() =>
            DictionaryUnfittingStepThrows(NewSortedDict());

        static void DictionaryUnfittingStepThrows(IReactiveDictionary<K, string> map)
        {
            map.Add(k1, "a");
            map.Add(k2, "b");
            var scheduler = new ManualScheduler();
            try
            {
                var entriesRuns = 0;
                var has1Runs = 0;
                var value2Runs = 0;
                var has3Runs = 0;
                new Reactor(scheduler).Add(() =>
                {
                    var unused = map.Entries;
                    entriesRuns++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    map.ContainsKey(k1);
                    has1Runs++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    map.TryGetValue(k2, out _);
                    value2Runs++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    map.ContainsKey(k3);
                    has3Runs++;
                });
                scheduler.Pump();
                var before = map.Entries;
                var cases = new[]
                {
                    new[] { DRemoved<K, string>(k3) },
                    new[] { DAdded(k2, "x") },
                    new[] { DAdded(k1p, "x") },
                    new[] { DUpdated(k3, "x") },
                    new[] { DRemoved<K, string>(k1), DAdded(k3, "c"), DUpdated(k4, "x") },
                    new[] { DRemoved<K, string>(k1), DAdded(k3, "c"), DAdded(k2, "x") },
                    new[] { DRemoved<K, string>(k1), DUpdated(k1, "z") },
                    new[] { DAdded(k3, "c"), DRemoved<K, string>(k3) },
                };
                foreach (var changes in cases)
                {
                    Assert.Throws<ReactiveException>(() => map.Apply(changes));
                    scheduler.Pump();
                    Assert.Equal(1, entriesRuns);
                    Assert.Equal(1, has1Runs);
                    Assert.Equal(1, value2Runs);
                    Assert.Equal(1, has3Runs);
                    Assert.Same(before, map.Entries);
                    AssertPicture(map.Entries, (k1, "a"), (k2, "b"));
                }

                Check(map);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.17-03 Order Removed, Added, Updated; collapse")]
        public void Rule_12_17_03_OrderWithCollapsingComparer() =>
            DictionaryOrderWithCollapsingComparer(NewIgnoreCaseDict());

        [Fact(DisplayName = "cs12.17-03 Order Removed, Added, Updated; collapse")]
        public void Rule_12_17_03_SortedDictionaryOrderWithCollapsingComparer() =>
            DictionaryOrderWithCollapsingComparer(NewIgnoreCaseSortedDict());

        static void DictionaryOrderWithCollapsingComparer(IReactiveDictionary<string, string> map)
        {
            map.Add("a", "1");

            Assert.True(map.Apply([DAdded("A", "2"), DRemoved<string, string>("a")]));
            AssertKeys(map, "A");
            Assert.Equal("2", map["a"]);

            var before = map.Entries;
            Assert.Throws<ReactiveException>(() => map.Apply([DAdded("b", "1"), DAdded("B", "2")]));
            Assert.Throws<ReactiveException>(() => map.Apply([DAdded("a", "x")]));
            Assert.Throws<ReactiveException>(() => map.Apply([DRemoved<string, string>("a"), DRemoved<string, string>("A")]));
            Assert.Throws<ReactiveException>(() => map.Apply([DRemoved<string, string>("a"), DUpdated("a", "x")]));
            Assert.Same(before, map.Entries);
            AssertKeys(map, "A");
            Assert.Equal("2", map["A"]);

            Assert.True(map.Apply([DAdded("b", "3"), DUpdated("B", "4")]));
            Assert.Equal(2, map.Count);
            Assert.Equal("4", map["b"]);

            Assert.True(map.Apply([DUpdated("C", "6"), DAdded("c", "5")]));
            Assert.Equal(3, map.Count);
            Assert.Equal("6", map["c"]);
            Assert.Equal("2", map["a"]);
            Check(map);
        }

        [Fact(DisplayName = "cs12.17-04 Updated stores the given value")]
        public void Rule_12_17_04_UpdatedStoresTheGivenValue() =>
            UpdatedStoresTheGivenValue(NewDict());

        [Fact(DisplayName = "cs12.17-04 Updated stores the given value")]
        public void Rule_12_17_04_SortedDictionaryUpdatedStoresTheGivenValue() =>
            UpdatedStoresTheGivenValue(NewSortedDict());

        static void UpdatedStoresTheGivenValue(IReactiveDictionary<K, string> map)
        {
            map.Add(k1, "a");
            map.Add(k2, "b");
            var before = map.Entries;

            Assert.True(map.Apply([DUpdated(k1, "z")]));
            AssertPicture(map.Entries, (k1, "z"), (k2, "b"));
            AssertPicture(before, (k1, "a"), (k2, "b"));
            AssertDictTags(map.Entries.Diff(before), "Updated:1:z:a");

            Assert.True(map.Apply([DUpdated(k1p, "y")]));
            AssertPicture(map.Entries, (k1, "y"), (k2, "b"));

            Assert.True(map.Apply([DUpdated(k1, "w"), DUpdated(k1, "x")]));
            AssertPicture(map.Entries, (k1, "x"), (k2, "b"));

            Assert.True(map.Apply([DUpdated<K, string>(k2, null)]));
            AssertPicture(map.Entries, (k1, "x"), (k2, null));
            Check(map);
        }

        [Fact(DisplayName = "cs12.17-05 No net change: false, no publish")]
        public void Rule_12_17_05_NoNetChangeReturnsFalse() =>
            DictionaryNoNetChangeReturnsFalse(NewDict());

        [Fact(DisplayName = "cs12.17-05 No net change: false, no publish")]
        public void Rule_12_17_05_SortedDictionaryNoNetChangeReturnsFalse() =>
            DictionaryNoNetChangeReturnsFalse(NewSortedDict());

        static void DictionaryNoNetChangeReturnsFalse(IReactiveDictionary<K, string> map)
        {
            map.Add(k1, "a");
            map.Add(k2, "b");
            var scheduler = new ManualScheduler();
            try
            {
                var entriesRuns = 0;
                var valueRuns = 0;
                new Reactor(scheduler).Add(() =>
                {
                    var unused = map.Entries;
                    entriesRuns++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    map.TryGetValue(k1, out _);
                    valueRuns++;
                });
                scheduler.Pump();
                var before = map.Entries;

                Assert.False(map.Apply([]));
                Assert.False(map.Apply([DUpdated(k1, "a")]));
                Assert.False(map.Apply([DUpdated(k1, new string('a', 1))]));
                Assert.False(map.Apply([DRemoved<K, string>(k1), DAdded(k1, "a")]));
                Assert.False(map.Apply([DUpdated(k1, "z"), DUpdated(k1, "a")]));
                scheduler.Pump();
                Assert.Equal(1, entriesRuns);
                Assert.Equal(1, valueRuns);
                Assert.Same(before, map.Entries);
                AssertPicture(map.Entries, (k1, "a"), (k2, "b"));
                Check(map);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.17-06 Apply publishes one Version")]
        public void Rule_12_17_06_ApplyPublishesOneVersion() =>
            DictionaryApplyPublishesOneVersion(NewDict());

        [Fact(DisplayName = "cs12.17-06 Apply publishes one Version")]
        public void Rule_12_17_06_SortedDictionaryApplyPublishesOneVersion() =>
            DictionaryApplyPublishesOneVersion(NewSortedDict());

        static void DictionaryApplyPublishesOneVersion(IReactiveDictionary<K, string> map)
        {
            map.Add(k1, "a");
            map.Add(k2, "b");
            var scheduler = new ManualScheduler();
            try
            {
                var pictures = new List<(int Count, string V1, string V2, string V3, string V4)>();
                new Reactor(scheduler).Add(() =>
                {
                    var entries = map.Entries;
                    entries.TryGetValue(k1, out var v1);
                    entries.TryGetValue(k2, out var v2);
                    entries.TryGetValue(k3, out var v3);
                    entries.TryGetValue(k4, out var v4);
                    pictures.Add((entries.Count, v1, v2, v3, v4));
                });
                scheduler.Pump();
                Assert.Equal([(2, "a", "b", (string)null, (string)null)], pictures);
                var before = map.Entries;

                Assert.True(map.Apply([DAdded(k3, "c"), DRemoved<K, string>(k1), DAdded(k4, "d"), DUpdated(k2, "z")]));
                scheduler.Pump();
                var after = map.Entries;
                Assert.NotSame(before, after);
                AssertDictTags(after.Diff(before), "Removed:1:a:", "Updated:2:z:b", "Added:3:c:", "Added:4:d:");
                Assert.Equal(2, pictures.Count);
                Assert.Equal((3, (string)null, "z", "c", "d"), pictures[1]);
                Check(map);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.17-07 Apply records no read")]
        public void Rule_12_17_07_ApplyRecordsNoRead() =>
            DictionaryApplyRecordsNoRead(NewDict());

        [Fact(DisplayName = "cs12.17-07 Apply records no read")]
        public void Rule_12_17_07_SortedDictionaryApplyRecordsNoRead() =>
            DictionaryApplyRecordsNoRead(NewSortedDict());

        static void DictionaryApplyRecordsNoRead(IReactiveDictionary<K, string> map)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var runs = 0;
                new Reactor(scheduler).Add(() =>
                {
                    map.Apply([DAdded(k1, "a"), DAdded(k2, "b")]);
                    map.Apply([DRemoved<K, string>(k2), DAdded(k4, "d"), DUpdated(k1, "z")]);
                    runs++;
                });
                scheduler.Pump();
                Assert.Equal(1, runs);
                AssertPicture(map.Entries, (k1, "z"), (k4, "d"));
                Assert.True(map.Add(k3, "c"));
                Assert.True(map.SetValue(k1, "y"));
                Assert.True(map.Remove(k4));
                scheduler.Pump();
                Assert.Equal(1, runs);
                AssertPicture(map.Entries, (k1, "y"), (k3, "c"));
                Check(map);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.17-08 Whole once; presence, value if affected")]
        public void Rule_12_17_08_ApplyTriggers() =>
            DictionaryApplyTriggers(NewDict());

        [Fact(DisplayName = "cs12.17-08 Whole once; presence, value if affected")]
        public void Rule_12_17_08_SortedDictionaryApplyTriggers() =>
            DictionaryApplyTriggers(NewSortedDict());

        static void DictionaryApplyTriggers(IReactiveDictionary<K, string> map)
        {
            map.Add(k1, "a");
            map.Add(k2, "b");
            var scheduler = new ManualScheduler();
            try
            {
                var entriesRuns = 0;
                var countRuns = 0;
                var has = new int[5];
                var value = new int[5];
                var keys = new[] { null, k1, k2, k3, k4 };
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
                for (int i = 1; i <= 4; i++)
                {
                    int index = i;
                    new Reactor(scheduler).Add(() =>
                    {
                        map.ContainsKey(keys[index]);
                        has[index]++;
                    });
                    new Reactor(scheduler).Add(() =>
                    {
                        map.TryGetValue(keys[index], out _);
                        value[index]++;
                    });
                }

                scheduler.Pump();

                Assert.True(map.Apply([DRemoved<K, string>(k1), DAdded(k3, "c"), DUpdated(k2, "z")]));
                scheduler.Pump();
                Assert.Equal(2, entriesRuns);
                Assert.Equal(2, countRuns);
                Assert.Equal(new[] { 0, 2, 1, 2, 1 }, has);
                Assert.Equal(new[] { 0, 2, 2, 2, 1 }, value);

                Assert.True(map.Apply([DUpdated(k3, "d")]));
                scheduler.Pump();
                Assert.Equal(3, entriesRuns);
                Assert.Equal(3, countRuns);
                Assert.Equal(new[] { 0, 2, 1, 2, 1 }, has);
                Assert.Equal(new[] { 0, 2, 2, 3, 1 }, value);
                Check(map);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.17-09 Null sequence or key throws")]
        public void Rule_12_17_09_NullCases() =>
            DictionaryNullCases(NewDict());

        [Fact(DisplayName = "cs12.17-09 Null sequence or key throws")]
        public void Rule_12_17_09_SortedDictionaryNullCases() =>
            DictionaryNullCases(NewSortedDict());

        static void DictionaryNullCases(IReactiveDictionary<K, string> map)
        {
            map.Add(k1, "a");
            var before = map.Entries;
            Assert.Throws<ArgumentNullException>(() => map.Apply(null));
            Assert.Throws<ArgumentNullException>(() => map.Apply([DAdded<K, string>(null, "x")]));
            Assert.Throws<ArgumentNullException>(() => map.Apply([DRemoved<K, string>(null)]));
            Assert.Throws<ArgumentNullException>(() => map.Apply([DUpdated<K, string>(null, "x")]));
            Assert.Throws<ArgumentNullException>(() => map.Apply([DAdded(k3, "c"), DAdded<K, string>(null, "x")]));
            Assert.Same(before, map.Entries);
            AssertPicture(map.Entries, (k1, "a"));

            Assert.True(map.Apply([DAdded<K, string>(k3, null), DUpdated<K, string>(k1, null)]));
            AssertPicture(map.Entries, (k1, null), (k3, null));
            Check(map);
        }
    }
}
