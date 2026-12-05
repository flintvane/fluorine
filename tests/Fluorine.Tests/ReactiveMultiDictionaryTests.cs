using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Xunit;

namespace Fluorine
{
    // Rows cs12.38-01.. follow spec/semantics-cs.md 12.38–12.45.
    // Each fact exists for the hash configuration and for the sorted one (keys and values both sorted), unless a row is only about a sorted side.
    public class ReactiveMultiDictionaryTests
    {
        static readonly KeyValuePair<string, int>[] Start =
        {
            P("a", 1), P("a", 2), P("b", 3)
        };

        static readonly KeyValuePair<string, int>[] Target =
        {
            P("a", 1), P("a", 5), P("c", 7)
        };

        static KeyValuePair<TKey, TValue> P<TKey, TValue>(TKey key, TValue value) =>
            new KeyValuePair<TKey, TValue>(key, value);

        static ReactiveMultiDictionary<TKey, TValue> New<TKey, TValue>(bool sorted) =>
            new ReactiveMultiDictionary<TKey, TValue>(keysSorted: sorted, valuesSorted: sorted);

        static ReactiveMultiDictionary<TKey, TValue> New<TKey, TValue>(bool sorted, IEnumerable<KeyValuePair<TKey, TValue>> items) =>
            new ReactiveMultiDictionary<TKey, TValue>(items, keysSorted: sorted, valuesSorted: sorted);

        static ReactiveMultiDictionary<string, string> IgnoreCase(bool sorted) =>
            sorted
                ? new ReactiveMultiDictionary<string, string>(
                    keysSorted: true,
                    valuesSorted: true,
                    keyOrder: StringComparer.OrdinalIgnoreCase,
                    valueOrder: StringComparer.OrdinalIgnoreCase)
                : new ReactiveMultiDictionary<string, string>(
                    keyEquality: StringComparer.OrdinalIgnoreCase,
                    valueEquality: StringComparer.OrdinalIgnoreCase);

        static string[] Pairs<TKey, TValue>(ReactiveMultiDictionary<TKey, TValue> multi) =>
            multi.Select(pair => pair.Key + ":" + pair.Value).OrderBy(x => x, StringComparer.Ordinal).ToArray();

        static string Summary(MultiDictVersion<string, int> picture) =>
            string.Join(",", picture
                .GroupBy(pair => pair.Key)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => group.Key + "=" + string.Join("+", group.Select(pair => pair.Value).OrderBy(v => v))));

        static string[] Kinds<TKey, TValue>(MultiDictChange<TKey, TValue>[] changes) =>
            changes.Select(change => change.Kind + ":" + change.Key + ":" + change.Value)
                .OrderBy(x => x, StringComparer.Ordinal).ToArray();

        static MultiDictChange<string, T> Added<T>(string key, T value) =>
            new MultiDictChange<string, T>(ChangeKind.Added, key, value);

        static MultiDictChange<string, T> Removed<T>(string key, T value) =>
            new MultiDictChange<string, T>(ChangeKind.Removed, key, value);

        static Runs Watch(Scheduler scheduler, Action read)
        {
            var runs = new Runs();
            new Reactor(scheduler).Add(() =>
            {
                read();
                runs.N++;
            });
            return runs;
        }

        static bool ApplyFromSource(ReactiveMultiDictionary<string, int> target, bool sorted)
        {
            var source = New(sorted, Start);
            var before = source.Entries;
            source.Set(Target);
            return target.Apply(source.Entries.Diff(before));
        }

        // ---- Add, Remove, Clear, construction, comparers, order ----

        [Fact(DisplayName = "cs12.43-01 Add and Remove return values")]
        public void Rule_12_43_01_AddAndRemoveReturnValues() =>
            AddAndRemoveReturnValues(false);

        [Fact(DisplayName = "cs12.43-01 Add and Remove return values")]
        public void Rule_12_43_01_SortedAddAndRemoveReturnValues() =>
            AddAndRemoveReturnValues(true);

        static void AddAndRemoveReturnValues(bool sorted)
        {
            var multi = New<string, int>(sorted);
            Assert.True(multi.Add("a", 1));
            Assert.True(multi.Add("a", 2));
            Assert.True(multi.Add("b", 1));
            Assert.False(multi.Add("a", 1));
            Assert.Equal(3, multi.Count);
            Assert.Equal(2, multi.KeyCount);
            Assert.True(multi.Contains("a", 1));
            Assert.False(multi.Contains("a", 3));
            Assert.False(multi.Contains("c", 1));
            Assert.True(multi.ContainsKey("a"));
            Assert.False(multi.ContainsKey("c"));
            Assert.True(multi.TryGetValues("a", out var group));
            Assert.Equal(new[] { 1, 2 }, group.OrderBy(x => x).ToArray());
            Assert.False(multi.TryGetValues("c", out _));

            Assert.False(multi.Remove("a", 3));
            Assert.False(multi.Remove("c", 1));
            Assert.False(multi.Remove("c"));
            Assert.Equal(3, multi.Count);
            Assert.True(multi.Remove("a", 1));
            Assert.False(multi.Remove("a", 1));
            Assert.Equal(new[] { "a:2", "b:1" }, Pairs(multi));
            Assert.True(multi.Remove("b"));
            Assert.False(multi.Remove("b"));
            Assert.Equal(new[] { "a:2" }, Pairs(multi));
            Assert.Equal(1, multi.Count);
            Assert.Equal(1, multi.KeyCount);
        }

        [Fact(DisplayName = "cs12.40-01 Add keeps the stored instances")]
        public void Rule_12_40_01_AddKeepsStoredInstances() =>
            AddKeepsStoredInstances(false);

        [Fact(DisplayName = "cs12.40-01 Add keeps the stored instances")]
        public void Rule_12_40_01_SortedAddKeepsStoredInstances() =>
            AddKeepsStoredInstances(true);

        static void AddKeepsStoredInstances(bool sorted)
        {
            var multi = New<Id, Id>(sorted);
            var key = new Id(1);
            var kept = new Id(10);
            Assert.True(multi.Add(key, kept));
            var picture = multi.Entries;
            Assert.False(multi.Add(new Id(1), new Id(10)));
            Assert.Same(picture, multi.Entries);
            Assert.True(multi.TryGetValues(new Id(1), out var group));
            Assert.Same(kept, group.Single());

            var other = new Id(11);
            Assert.True(multi.Add(new Id(1), other));
            Assert.Same(key, multi.Keys.Single());
            Assert.True(multi.TryGetValues(key, out group));
            Assert.Equal(2, group.Count);
            Assert.Contains(group, item => ReferenceEquals(item, kept));
            Assert.Contains(group, item => ReferenceEquals(item, other));
        }

        [Fact(DisplayName = "cs12.38-01 A key leaves with its last value")]
        public void Rule_12_38_01_KeyLeavesWithItsLastValue() =>
            KeyLeavesWithItsLastValue(false);

        [Fact(DisplayName = "cs12.38-01 A key leaves with its last value")]
        public void Rule_12_38_01_SortedKeyLeavesWithItsLastValue() =>
            KeyLeavesWithItsLastValue(true);

        static void KeyLeavesWithItsLastValue(bool sorted)
        {
            var multi = New<string, int>(sorted);
            multi.Add("a", 1);
            multi.Add("a", 2);
            multi.Add("b", 1);
            Assert.True(multi.Remove("a", 1));
            Assert.True(multi.ContainsKey("a"));
            Assert.True(multi.Remove("a", 2));
            Assert.False(multi.ContainsKey("a"));
            Assert.False(multi.TryGetValues("a", out _));
            Assert.False(multi.Entries.ContainsKey("a"));
            Assert.Equal(1, multi.Entries.Count);
            Assert.Equal(1, multi.KeyCount);
            Assert.Equal(1, multi.Count);

            multi.Add("c", 1);
            multi.Add("c", 2);
            multi.Add("c", 3);
            Assert.Equal(4, multi.Count);
            Assert.True(multi.Remove("c"));
            Assert.False(multi.ContainsKey("c"));
            Assert.Equal(1, multi.Count);
            Assert.Equal(1, multi.KeyCount);
            Assert.Equal(new[] { "b:1" }, Pairs(multi));
        }

        [Fact(DisplayName = "cs12.43-02 Clear empties the multi-dictionary")]
        public void Rule_12_43_02_ClearEmptiesTheMultiDictionary() =>
            ClearEmptiesTheMultiDictionary(false);

        [Fact(DisplayName = "cs12.43-02 Clear empties the multi-dictionary")]
        public void Rule_12_43_02_SortedClearEmptiesTheMultiDictionary() =>
            ClearEmptiesTheMultiDictionary(true);

        static void ClearEmptiesTheMultiDictionary(bool sorted)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = New(sorted, Start);
                var reader = Watch(scheduler, () =>
                {
                    var unused = multi.Entries;
                });
                scheduler.Pump();
                Assert.Equal(1, reader.N);
                var before = multi.Entries;

                multi.Clear();
                scheduler.Pump();
                Assert.Equal(2, reader.N);
                Assert.Equal(0, multi.Count);
                Assert.Equal(0, multi.KeyCount);
                Assert.Equal(0, multi.Entries.Count);
                Assert.False(multi.ContainsKey("a"));
                Assert.False(multi.Contains("a", 1));
                Assert.Equal(new[] { "Removed:a:1", "Removed:a:2", "Removed:b:3" }, Kinds(multi.Entries.Diff(before)));

                var empty = multi.Entries;
                multi.Clear();
                scheduler.Pump();
                Assert.Equal(2, reader.N);
                Assert.Same(empty, multi.Entries);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.39-01 Keys and values use the comparers")]
        public void Rule_12_39_01_KeysAndValuesUseTheComparers() =>
            KeysAndValuesUseTheComparers(false);

        [Fact(DisplayName = "cs12.39-01 Keys and values use the comparers")]
        public void Rule_12_39_01_SortedKeysAndValuesUseTheComparers() =>
            KeysAndValuesUseTheComparers(true);

        static void KeysAndValuesUseTheComparers(bool sorted)
        {
            var multi = IgnoreCase(sorted);
            Assert.True(multi.Add("Ada", "X"));
            Assert.False(multi.Add("ADA", "x"));
            Assert.True(multi.Add("ada", "y"));
            Assert.True(multi.ContainsKey("aDa"));
            Assert.True(multi.Contains("ADA", "Y"));
            Assert.Equal(1, multi.KeyCount);
            Assert.Equal(2, multi.Count);
            Assert.True(multi.Remove("ADA", "x"));
            Assert.True(multi.TryGetValues("ada", out var group));
            Assert.Equal("y", group.Single());
            Assert.False(multi.Remove("Ada", "x"));
            Assert.True(multi.Remove("ADA"));
            Assert.Equal(0, multi.KeyCount);
        }

        [Fact(DisplayName = "cs12.39-02 Constructor items collapse duplicates")]
        public void Rule_12_39_02_ConstructorItemsCollapseDuplicates() =>
            ConstructorItemsCollapseDuplicates(false);

        [Fact(DisplayName = "cs12.39-02 Constructor items collapse duplicates")]
        public void Rule_12_39_02_SortedConstructorItemsCollapseDuplicates() =>
            ConstructorItemsCollapseDuplicates(true);

        static void ConstructorItemsCollapseDuplicates(bool sorted)
        {
            var multi = New(sorted, new[] { P("b", 2), P("a", 1), P("a", 1), P("a", 3) });
            Assert.Equal(3, multi.Count);
            Assert.Equal(2, multi.KeyCount);
            Assert.Equal(new[] { "a:1", "a:3", "b:2" }, Pairs(multi));
            Assert.True(multi.Contains("a", 3));
            Assert.True(multi.ContainsKey("b"));
        }

        [Fact(DisplayName = "cs12.39-03 Create flags pick key/value order")]
        public void Rule_12_39_03_CreateFlagsPickKeyAndValueOrder()
        {
            var bothSorted = ReactiveMultiDictionary<int, int>.Create(true, true);
            var keysSorted = ReactiveMultiDictionary<int, int>.Create(true, false);
            var valuesSorted = ReactiveMultiDictionary<int, int>.Create(false, true);
            var hashed = ReactiveMultiDictionary<int, int>.Create();

            Assert.True(bothSorted.KeysSorted);
            Assert.True(bothSorted.ValuesSorted);
            Assert.True(keysSorted.KeysSorted);
            Assert.False(keysSorted.ValuesSorted);
            Assert.False(valuesSorted.KeysSorted);
            Assert.True(valuesSorted.ValuesSorted);
            Assert.False(hashed.KeysSorted);
            Assert.False(hashed.ValuesSorted);

            var added = new[] { (3, 9), (1, 5), (3, 2), (2, 7), (1, 1), (2, 4) };
            foreach (var (key, value) in added)
            {
                Assert.True(bothSorted.Add(key, value));
                Assert.True(keysSorted.Add(key, value));
                Assert.True(valuesSorted.Add(key, value));
                Assert.True(hashed.Add(key, value));
            }

            Assert.Equal(
                new[] { (1, 1), (1, 5), (2, 4), (2, 7), (3, 2), (3, 9) },
                bothSorted.Entries.Select(p => (p.Key, p.Value)).ToArray());
            foreach (var key in new[] { 1, 2, 3 })
            {
                Assert.True(bothSorted.Entries.TryGetValues(key, out var group));
                Assert.IsType<ReactiveSortedSet<int>.Version>(group);
            }

            Assert.Equal(new[] { 1, 2, 3 }, keysSorted.Keys.ToArray());
            AssertHasValues(keysSorted, 1, 1, 5);
            AssertHasValues(keysSorted, 2, 4, 7);
            AssertHasValues(keysSorted, 3, 2, 9);
            Assert.IsType<ReactiveHashedSet<int>.Version>(Group(keysSorted, 1));

            Assert.Equal(new[] { 1, 5 }, Group(valuesSorted, 1).ToArray());
            Assert.Equal(new[] { 4, 7 }, Group(valuesSorted, 2).ToArray());
            Assert.Equal(new[] { 2, 9 }, Group(valuesSorted, 3).ToArray());
            Assert.IsType<ReactiveSortedSet<int>.Version>(Group(valuesSorted, 1));

            var expected = new HashSet<(int, int)> { (3, 9), (1, 5), (3, 2), (2, 7), (1, 1), (2, 4) };
            Assert.True(new HashSet<(int, int)>(hashed.Entries.Select(p => (p.Key, p.Value))).SetEquals(expected));
            Assert.Equal(expected.Count, hashed.Entries.Count);
            Assert.IsType<ReactiveHashedSet<int>.Version>(Group(hashed, 1));
        }

        static SetVersion<int> Group(ReactiveMultiDictionary<int, int> multi, int key)
        {
            Assert.True(multi.TryGetValues(key, out var group));
            return group;
        }

        static void AssertHasValues(ReactiveMultiDictionary<int, int> multi, int key, params int[] expected)
        {
            var group = Group(multi, key);
            Assert.True(new HashSet<int>(group).SetEquals(expected));
            Assert.Equal(expected.Length, group.Count);
        }

        [Fact(DisplayName = "cs12.44-01 Sorted keys come in key order")]
        public void Rule_12_44_01_SortedKeysComeInKeyOrder()
        {
            var multi = new ReactiveMultiDictionary<int, string>(keysSorted: true);
            multi.Add(3, "x");
            multi.Add(1, "y");
            multi.Add(2, "z");
            multi.Add(1, "w");
            Assert.Equal(new[] { 1, 2, 3 }, multi.Keys.ToArray());
            Assert.Equal(new[] { 1, 2, 3 }, multi.Entries.Keys.ToArray());
            Assert.Equal(new[] { 1, 2, 3 }, multi.Select(pair => pair.Key).Distinct().ToArray());
            Assert.Equal(new[] { 1, 2, 3 }, multi.Entries.Diff(null).Select(change => change.Key).Distinct().ToArray());

            var descending = new ReactiveMultiDictionary<int, string>(
                keysSorted: true,
                keyOrder: Comparer<int>.Create((x, y) => y.CompareTo(x)));
            descending.Add(1, "a");
            descending.Add(3, "a");
            descending.Add(2, "a");
            Assert.Equal(new[] { 3, 2, 1 }, descending.Keys.ToArray());
            Assert.Equal(new[] { 3, 2, 1 }, descending.Entries.Diff(null).Select(change => change.Key).ToArray());
        }

        [Fact(DisplayName = "cs12.44-01 Sorted values come in value order")]
        public void Rule_12_44_01_SortedValuesComeInValueOrder()
        {
            var multi = new ReactiveMultiDictionary<string, int>(valuesSorted: true);
            multi.Add("a", 2);
            multi.Add("a", 3);
            multi.Add("a", 1);
            Assert.True(multi.TryGetValues("a", out var group));
            Assert.Equal(new[] { 1, 2, 3 }, group.ToArray());
            Assert.Equal(new[] { 1, 2, 3 }, multi.Select(pair => pair.Value).ToArray());
            Assert.Equal(new[] { 1, 2, 3 }, group.Diff(null).Select(change => change.Item).ToArray());

            var descending = new ReactiveMultiDictionary<string, int>(
                valuesSorted: true,
                valueOrder: Comparer<int>.Create((x, y) => y.CompareTo(x)));
            descending.Add("a", 2);
            descending.Add("a", 3);
            descending.Add("a", 1);
            Assert.True(descending.TryGetValues("a", out group));
            Assert.Equal(new[] { 3, 2, 1 }, group.ToArray());
            Assert.Equal(new[] { 3, 2, 1 }, group.Diff(null).Select(change => change.Item).ToArray());
        }

        [Fact(DisplayName = "cs12.44-01 Sorted both: keys then values in order")]
        public void Rule_12_44_01_SortedKeysThenValuesInOrder()
        {
            var multi = new ReactiveMultiDictionary<int, string>(keysSorted: true, valuesSorted: true);
            multi.Add(2, "b");
            multi.Add(1, "c");
            multi.Add(1, "a");
            Assert.Equal(new[] { "1:a", "1:c", "2:b" }, multi.Select(pair => pair.Key + ":" + pair.Value).ToArray());
        }

        // ---- Set ----

        [Fact(DisplayName = "cs12.43-03 Set makes the pairs the given ones")]
        public void Rule_12_43_03_SetMakesTheGivenPairs() =>
            SetMakesTheGivenPairs(false);

        [Fact(DisplayName = "cs12.43-03 Set makes the pairs the given ones")]
        public void Rule_12_43_03_SortedSetMakesTheGivenPairs() =>
            SetMakesTheGivenPairs(true);

        static void SetMakesTheGivenPairs(bool sorted)
        {
            var multi = New(sorted, Start.Concat(new[] { P("c", 9) }));
            Assert.True(multi.Set(new[] { P("a", 2), P("a", 3), P("a", 3), P("b", 3), P("d", 4) }));
            Assert.Equal(new[] { "a:2", "a:3", "b:3", "d:4" }, Pairs(multi));
            Assert.Equal(4, multi.Count);
            Assert.Equal(3, multi.KeyCount);
            Assert.False(multi.ContainsKey("c"));
            Assert.False(multi.Contains("a", 1));

            Assert.True(multi.Set(new KeyValuePair<string, int>[0]));
            Assert.Equal(0, multi.Count);
            Assert.Equal(0, multi.KeyCount);
            Assert.False(multi.Set(new KeyValuePair<string, int>[0]));
        }

        [Fact(DisplayName = "cs12.43-04 Set with equal pairs: false, no trigger")]
        public void Rule_12_43_04_SetWithEqualPairsChangesNothing() =>
            SetWithEqualPairsChangesNothing(false);

        [Fact(DisplayName = "cs12.43-04 Set with equal pairs: false, no trigger")]
        public void Rule_12_43_04_SortedSetWithEqualPairsChangesNothing() =>
            SetWithEqualPairsChangesNothing(true);

        static void SetWithEqualPairsChangesNothing(bool sorted)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = New(sorted, Start);
                var entries = Watch(scheduler, () =>
                {
                    var unused = multi.Entries;
                });
                var count = Watch(scheduler, () =>
                {
                    var unused = multi.Count;
                });
                var group = Watch(scheduler, () =>
                {
                    multi.TryGetValues("a", out var unused);
                });
                scheduler.Pump();
                var before = multi.Entries;
                Assert.True(multi.TryGetValues("a", out var groupBefore));

                Assert.False(multi.Set(new[] { P("b", 3), P("a", 2), P("a", 1), P("a", 1) }));
                scheduler.Pump();
                Assert.Equal(1, entries.N);
                Assert.Equal(1, count.N);
                Assert.Equal(1, group.N);
                Assert.Same(before, multi.Entries);
                Assert.Empty(multi.Entries.Diff(before));
                Assert.True(multi.TryGetValues("a", out var groupAfter));
                Assert.Same(groupBefore, groupAfter);
                Assert.Equal(new[] { "a:1", "a:2", "b:3" }, Pairs(multi));
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.43-05 Set keeps the stored instances")]
        public void Rule_12_43_05_SetKeepsStoredInstances() =>
            SetKeepsStoredInstances(false);

        [Fact(DisplayName = "cs12.43-05 Set keeps the stored instances")]
        public void Rule_12_43_05_SortedSetKeepsStoredInstances() =>
            SetKeepsStoredInstances(true);

        static void SetKeepsStoredInstances(bool sorted)
        {
            var multi = New<Id, Id>(sorted);
            var key = new Id(1);
            var kept = new Id(10);
            multi.Add(key, kept);

            var added = new Id(11);
            Assert.True(multi.Set(new[] { P(new Id(1), new Id(10)), P(new Id(1), added), P(new Id(2), new Id(20)) }));
            Assert.Equal(2, multi.KeyCount);
            Assert.Equal(3, multi.Count);
            Assert.True(multi.TryGetValues(new Id(1), out var group));
            Assert.Same(key, multi.Keys.Single(k => k.Value == 1));
            Assert.Contains(group, item => ReferenceEquals(item, kept));
            Assert.Contains(group, item => ReferenceEquals(item, added));
            Assert.True(multi.Contains(new Id(2), new Id(20)));
        }

        // ---- Set and Apply: one picture, no read, triggers ----

        [Fact(DisplayName = "cs12.43-06 Set publishes one picture")]
        public void Rule_12_43_06_SetPublishesOnePicture() =>
            PublishesOnePicture(false, multi => multi.Set(Target));

        [Fact(DisplayName = "cs12.43-06 Set publishes one picture")]
        public void Rule_12_43_06_SortedSetPublishesOnePicture() =>
            PublishesOnePicture(true, multi => multi.Set(Target));

        [Fact(DisplayName = "cs12.43-06 Apply publishes one picture")]
        public void Rule_12_43_06_ApplyPublishesOnePicture() =>
            PublishesOnePicture(false, multi => ApplyFromSource(multi, false));

        [Fact(DisplayName = "cs12.43-06 Apply publishes one picture")]
        public void Rule_12_43_06_SortedApplyPublishesOnePicture() =>
            PublishesOnePicture(true, multi => ApplyFromSource(multi, true));

        static void PublishesOnePicture(bool sorted, Func<ReactiveMultiDictionary<string, int>, bool> change)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = New(sorted, Start);
                var seen = new List<(string Summary, int Count, int KeyCount)>();
                Watch(scheduler, () =>
                {
                    var picture = multi.Entries;
                    seen.Add((Summary(picture), multi.Count, multi.KeyCount));
                });
                scheduler.Pump();
                Assert.Equal(new[] { ("a=1+2,b=3", 3, 2) }, seen.ToArray());
                var before = multi.Entries;

                Assert.True(change(multi));
                scheduler.Pump();
                Assert.NotSame(before, multi.Entries);
                Assert.Equal(new[] { "Added:a:5", "Added:c:7", "Removed:a:2", "Removed:b:3" }, Kinds(multi.Entries.Diff(before)));
                Assert.Equal(2, seen.Count);
                Assert.Equal(("a=1+5,c=7", 3, 2), seen[1]);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.43-07 Writes record no read")]
        public void Rule_12_43_07_WritesRecordNoRead() =>
            WritesRecordNoRead(false);

        [Fact(DisplayName = "cs12.43-07 Writes record no read")]
        public void Rule_12_43_07_SortedWritesRecordNoRead() =>
            WritesRecordNoRead(true);

        static void WritesRecordNoRead(bool sorted)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var source = New<string, int>(sorted);
                var empty = source.Entries;
                source.Add("z", 9);
                var recipe = source.Entries.Diff(empty);

                var multi = New<string, int>(sorted);
                var runs = 0;
                new Reactor(scheduler).Add(() =>
                {
                    multi.Add("q", 1);
                    multi.Clear();
                    multi.Add("a", 1);
                    multi.Add("a", 2);
                    multi.Remove("a", 2);
                    multi.Add("b", 1);
                    multi.Set(new[] { P("b", 1), P("a", 1) });
                    multi.Apply(recipe);
                    multi.Remove("b");
                    runs++;
                });
                scheduler.Pump();
                Assert.Equal(1, runs);
                Assert.Equal(new[] { "a:1", "z:9" }, Pairs(multi));

                multi.Add("a", 3);
                multi.Remove("a", 1);
                multi.Set(new[] { P("b", 1) });
                multi.Apply(recipe);
                multi.Remove("b");
                multi.Clear();
                scheduler.Pump();
                Assert.Equal(1, runs);
                Assert.Equal(0, multi.Count);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.43-08 Set triggers only what changed")]
        public void Rule_12_43_08_SetTriggersOnlyWhatChanged() =>
            TriggersOnlyWhatChanged(false, multi => multi.Set(Target));

        [Fact(DisplayName = "cs12.43-08 Set triggers only what changed")]
        public void Rule_12_43_08_SortedSetTriggersOnlyWhatChanged() =>
            TriggersOnlyWhatChanged(true, multi => multi.Set(Target));

        [Fact(DisplayName = "cs12.43-08 Apply triggers only what changed")]
        public void Rule_12_43_08_ApplyTriggersOnlyWhatChanged() =>
            TriggersOnlyWhatChanged(false, multi => ApplyFromSource(multi, false));

        [Fact(DisplayName = "cs12.43-08 Apply triggers only what changed")]
        public void Rule_12_43_08_SortedApplyTriggersOnlyWhatChanged() =>
            TriggersOnlyWhatChanged(true, multi => ApplyFromSource(multi, true));

        static void TriggersOnlyWhatChanged(bool sorted, Func<ReactiveMultiDictionary<string, int>, bool> change)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = New(sorted, Start);
                var whole = new[]
                {
                    Watch(scheduler, () => { var unused = multi.Entries; }),
                    Watch(scheduler, () => { var unused = multi.Count; }),
                    Watch(scheduler, () => { var unused = multi.KeyCount; }),
                    Watch(scheduler, () => { var unused = multi.Keys.ToArray(); }),
                    Watch(scheduler, () => { var unused = multi.ToArray(); })
                };
                var hasA = Watch(scheduler, () => multi.ContainsKey("a"));
                var hasB = Watch(scheduler, () => multi.ContainsKey("b"));
                var hasC = Watch(scheduler, () => multi.ContainsKey("c"));
                var groupA = Watch(scheduler, () => multi.TryGetValues("a", out var unused));
                var groupB = Watch(scheduler, () => multi.TryGetValues("b", out var unused));
                var groupC = Watch(scheduler, () => multi.TryGetValues("c", out var unused));
                scheduler.Pump();

                Assert.True(change(multi));
                scheduler.Pump();
                foreach (var reader in whole)
                    Assert.Equal(2, reader.N);
                Assert.Equal(1, hasA.N);
                Assert.Equal(2, hasB.N);
                Assert.Equal(2, hasC.N);
                Assert.Equal(2, groupA.N);
                Assert.Equal(2, groupB.N);
                Assert.Equal(2, groupC.N);
                Assert.Equal(new[] { "a:1", "a:5", "c:7" }, Pairs(multi));
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        // ---- Apply ----

        [Fact(DisplayName = "cs12.43-09 Apply of a Diff turns a mirror into V2")]
        public void Rule_12_43_09_MirrorFollowsDiff() =>
            MirrorFollowsDiff(false, false);

        [Fact(DisplayName = "cs12.43-09 Apply of a Diff turns a mirror into V2")]
        public void Rule_12_43_09_SortedMirrorFollowsDiff() =>
            MirrorFollowsDiff(true, true);

        [Fact(DisplayName = "cs12.43-09 Apply of a Diff turns a mirror into V2")]
        public void Rule_12_43_09_SortedDiffAppliedToHash() =>
            MirrorFollowsDiff(true, false);

        [Fact(DisplayName = "cs12.43-09 Apply of a Diff turns a mirror into V2")]
        public void Rule_12_43_09_HashDiffAppliedToSorted() =>
            MirrorFollowsDiff(false, true);

        static void MirrorFollowsDiff(bool sourceSorted, bool mirrorSorted)
        {
            var source = New<string, int>(sourceSorted);
            var mirror = New<string, int>(mirrorSorted);
            source.Add("a", 1);
            source.Add("a", 2);
            source.Add("b", 1);
            var v1 = source.Entries;
            Assert.True(mirror.Apply(v1.Diff(null)));
            Assert.Equal(new[] { "a:1", "a:2", "b:1" }, Pairs(mirror));

            source.Remove("a", 2);
            source.Add("a", 3);
            source.Remove("b");
            source.Add("c", 4);
            var v2 = source.Entries;
            Assert.True(mirror.Apply(v2.Diff(v1)));
            Assert.Equal(new[] { "a:1", "a:3", "c:4" }, Pairs(mirror));
            Assert.Equal(Pairs(source), Pairs(mirror));

            Assert.True(mirror.Apply(v1.Diff(v2)));
            Assert.Equal(new[] { "a:1", "a:2", "b:1" }, Pairs(mirror));
            Assert.Equal(3, mirror.Count);
            Assert.Equal(2, mirror.KeyCount);
        }

        [Fact(DisplayName = "cs12.43-10 Apply of an unfitting step throws")]
        public void Rule_12_43_10_UnfittingStepThrows() =>
            UnfittingStepThrows(false);

        [Fact(DisplayName = "cs12.43-10 Apply of an unfitting step throws")]
        public void Rule_12_43_10_SortedUnfittingStepThrows() =>
            UnfittingStepThrows(true);

        static void UnfittingStepThrows(bool sorted)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = New(sorted, Start);
                var entries = Watch(scheduler, () =>
                {
                    var unused = multi.Entries;
                });
                var hasB = Watch(scheduler, () => multi.ContainsKey("b"));
                scheduler.Pump();

                var steps = new[]
                {
                    (Recipe: new[] { Removed("c", 1) }, Message: "Apply cannot remove a pair that is not in the multi-dictionary."),
                    (Recipe: new[] { Removed("a", 9) }, Message: "Apply cannot remove a pair that is not in the multi-dictionary."),
                    (Recipe: new[] { Removed("a", 1), Removed("a", 1) }, Message: "Apply cannot remove a pair that is not in the multi-dictionary."),
                    (Recipe: new[] { Added("a", 1) }, Message: "Apply cannot add a pair that is already in the multi-dictionary."),
                    (Recipe: new[] { Added("c", 7), Added("c", 7) }, Message: "Apply cannot add a pair that is already in the multi-dictionary.")
                };
                foreach (var step in steps)
                {
                    var before = multi.Entries;
                    var ex = Assert.Throws<ReactiveException>(() => multi.Apply(step.Recipe));
                    Assert.Equal(step.Message, ex.Message);
                    Assert.Same(before, multi.Entries);
                    Assert.Equal(new[] { "a:1", "a:2", "b:3" }, Pairs(multi));
                }

                scheduler.Pump();
                Assert.Equal(1, entries.N);
                Assert.Equal(1, hasB.N);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.43-11 Apply runs Removed, then Added")]
        public void Rule_12_43_11_StepOrder() =>
            StepOrder(false);

        [Fact(DisplayName = "cs12.43-11 Apply runs Removed, then Added")]
        public void Rule_12_43_11_SortedStepOrder() =>
            StepOrder(true);

        static void StepOrder(bool sorted)
        {
            var replaced = New<string, int>(sorted);
            replaced.Add("a", 1);
            Assert.True(replaced.Apply(new[] { Added("a", 2), Removed("a", 1) }));
            Assert.Equal(new[] { "a:2" }, Pairs(replaced));

            var same = New<string, int>(sorted);
            same.Add("a", 1);
            var before = same.Entries;
            Assert.False(same.Apply(new[] { Added("a", 1), Removed("a", 1) }));
            Assert.Same(before, same.Entries);

            var swapped = New<string, Id>(sorted);
            var first = new Id(1);
            var second = new Id(1);
            swapped.Add("a", first);
            Assert.True(swapped.Apply(new[] { Added("a", second), Removed("a", first) }));
            Assert.True(swapped.TryGetValues("a", out var group));
            Assert.Same(second, group.Single());
        }

        [Fact(DisplayName = "cs12.43-12 Apply uses the target's comparers")]
        public void Rule_12_43_12_ApplyUsesTargetComparers() =>
            ApplyUsesTargetComparers(false);

        [Fact(DisplayName = "cs12.43-12 Apply uses the target's comparers")]
        public void Rule_12_43_12_SortedApplyUsesTargetComparers() =>
            ApplyUsesTargetComparers(true);

        static void ApplyUsesTargetComparers(bool sorted)
        {
            var target = IgnoreCase(sorted);
            target.Add("ada", "x");
            target.Add("ada", "y");

            Assert.True(target.Apply(new[] { Removed("ADA", "X") }));
            Assert.True(target.TryGetValues("ada", out var group));
            Assert.Equal("y", group.Single());

            Assert.True(target.Apply(new[] { Added("BEA", "Q") }));
            Assert.True(target.Contains("bea", "q"));
            Assert.Equal(2, target.Count);
            Assert.Equal(2, target.KeyCount);

            var before = target.Entries;
            Assert.Throws<ReactiveException>(() => target.Apply(new[] { Added("bea", "q") }));
            Assert.Same(before, target.Entries);

            var source = new ReactiveMultiDictionary<string, string>(keysSorted: sorted, valuesSorted: sorted);
            var empty = source.Entries;
            source.Add("ADA", "Y");
            source.Add("ada", "z");
            Assert.Throws<ReactiveException>(() => target.Apply(source.Entries.Diff(empty)));
            Assert.Same(before, target.Entries);
        }

        [Fact(DisplayName = "cs12.43-13 Apply with no net change: false")]
        public void Rule_12_43_13_ApplyWithoutNetChange() =>
            ApplyWithoutNetChange(false);

        [Fact(DisplayName = "cs12.43-13 Apply with no net change: false")]
        public void Rule_12_43_13_SortedApplyWithoutNetChange() =>
            ApplyWithoutNetChange(true);

        static void ApplyWithoutNetChange(bool sorted)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = New(sorted, Start);
                var entries = Watch(scheduler, () =>
                {
                    var unused = multi.Entries;
                });
                var group = Watch(scheduler, () => multi.TryGetValues("a", out var unused));
                scheduler.Pump();
                var before = multi.Entries;

                Assert.False(multi.Apply(new MultiDictChange<string, int>[0]));
                Assert.False(multi.Apply(multi.Entries.Diff(multi.Entries)));
                Assert.False(multi.Apply(new[] { Removed("a", 1), Added("a", 1) }));
                Assert.False(multi.Apply(new[] { Removed("b", 3), Added("b", 3) }));
                scheduler.Pump();
                Assert.Equal(1, entries.N);
                Assert.Equal(1, group.N);
                Assert.Same(before, multi.Entries);
                Assert.Equal(new[] { "a:1", "a:2", "b:3" }, Pairs(multi));
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        // ---- Diff and pictures ----

        [Fact(DisplayName = "cs12.42-01 Diff reports the changed pairs")]
        public void Rule_12_42_01_DiffReportsChangedPairs() =>
            DiffReportsChangedPairs(false);

        [Fact(DisplayName = "cs12.42-01 Diff reports the changed pairs")]
        public void Rule_12_42_01_SortedDiffReportsChangedPairs() =>
            DiffReportsChangedPairs(true);

        static void DiffReportsChangedPairs(bool sorted)
        {
            var multi = New<string, int>(sorted);
            multi.Add("a", 1);
            multi.Add("b", 1);
            multi.Add("d", 1);
            var v1 = multi.Entries;
            Assert.True(multi.TryGetValues("d", out var untouched));

            multi.Add("a", 2);
            multi.Remove("b");
            multi.Add("c", 3);
            multi.Add("c", 4);
            var v2 = multi.Entries;
            Assert.Equal(new[] { "Added:a:2", "Added:c:3", "Added:c:4", "Removed:b:1" }, Kinds(v2.Diff(v1)));
            Assert.Equal(new[] { "Added:b:1", "Removed:a:2", "Removed:c:3", "Removed:c:4" }, Kinds(v1.Diff(v2)));
            Assert.Empty(v2.Diff(v2));

            Assert.True(multi.TryGetValues("d", out var stillUntouched));
            Assert.Same(untouched, stillUntouched);
        }

        [Fact(DisplayName = "cs12.42-02 Diff reports an instance swap as Removed and Added")]
        public void Rule_12_42_02_DiffReportsInstanceSwap() =>
            DiffReportsInstanceSwap(false);

        [Fact(DisplayName = "cs12.42-02 Diff reports an instance swap as Removed and Added")]
        public void Rule_12_42_02_SortedDiffReportsInstanceSwap() =>
            DiffReportsInstanceSwap(true);

        static void DiffReportsInstanceSwap(bool sorted)
        {
            var multi = New<string, Id>(sorted);
            var first = new Id(1);
            var second = new Id(1);
            multi.Add("k", first);
            var seen = multi.Entries;
            var mirror = New<string, Id>(sorted);
            Assert.True(mirror.Apply(seen.Diff(null)));

            multi.Remove("k", first);
            multi.Add("k", second);
            var diff = multi.Entries.Diff(seen);
            Assert.Equal(2, diff.Length);
            var removed = diff.Single(change => change.Kind == ChangeKind.Removed);
            var added = diff.Single(change => change.Kind == ChangeKind.Added);
            Assert.Equal("k", removed.Key);
            Assert.Same(first, removed.Value);
            Assert.Equal("k", added.Key);
            Assert.Same(second, added.Value);

            Assert.True(mirror.Apply(diff));
            Assert.True(mirror.TryGetValues("k", out var group));
            Assert.Same(second, group.Single());
        }

        [Fact(DisplayName = "cs12.42-03 Diff only against the same multi-dictionary")]
        public void Rule_12_42_03_DiffOnlyAgainstTheSameMultiDictionary()
        {
            var left = New<string, int>(false);
            var right = New<string, int>(false);
            var sortedRight = New<string, int>(true);
            left.Add("a", 1);
            right.Add("a", 1);
            sortedRight.Add("a", 1);

            var ex = Assert.Throws<ReactiveException>(() => left.Entries.Diff(right.Entries));
            Assert.Equal("Versions can only be compared if they come from the same multi-dictionary.", ex.Message);
            Assert.Throws<ReactiveException>(() => right.Entries.Diff(left.Entries));
            Assert.Throws<ReactiveException>(() => left.Entries.Diff(sortedRight.Entries));
            Assert.Throws<ReactiveException>(() => sortedRight.Entries.Diff(left.Entries));

            Assert.True(left.TryGetValues("a", out var leftGroup));
            Assert.True(right.TryGetValues("a", out var rightGroup));
            Assert.True(sortedRight.TryGetValues("a", out var sortedGroup));
            var group = Assert.Throws<ReactiveException>(() => leftGroup.Diff(rightGroup));
            Assert.Equal("Versions can only be compared if they come from the same set.", group.Message);
            Assert.Throws<ReactiveException>(() => leftGroup.Diff(sortedGroup));
            var plainSet = new ReactiveHashedSet<int>();
            plainSet.Add(1);
            Assert.Throws<ReactiveException>(() => leftGroup.Diff(plainSet.Values));

            Assert.Empty(left.Entries.Diff(left.Entries));
            Assert.Empty(leftGroup.Diff(leftGroup));
            Assert.Equal(1, left.Entries.Count);
            Assert.Equal(1, right.Entries.Count);
        }

        [Fact(DisplayName = "cs12.42-04 A null previous counts as empty")]
        public void Rule_12_42_04_NullPreviousCountsAsEmpty() =>
            NullPreviousCountsAsEmpty(false);

        [Fact(DisplayName = "cs12.42-04 A null previous counts as empty")]
        public void Rule_12_42_04_SortedNullPreviousCountsAsEmpty() =>
            NullPreviousCountsAsEmpty(true);

        static void NullPreviousCountsAsEmpty(bool sorted)
        {
            var multi = New<string, int>(sorted);
            var empty = multi.Entries;
            Assert.Empty(empty.Diff(null));

            multi.Add("a", 1);
            multi.Add("a", 2);
            multi.Add("b", 3);
            var diff = multi.Entries.Diff(null);
            Assert.Equal(new[] { "Added:a:1", "Added:a:2", "Added:b:3" }, Kinds(diff));
            Assert.Equal(Kinds(multi.Entries.Diff(empty)), Kinds(diff));
            Assert.Equal(new[] { "Removed:a:1", "Removed:a:2", "Removed:b:3" }, Kinds(empty.Diff(multi.Entries)));
        }

        [Fact(DisplayName = "cs12.45-01 Entries stays the same until a change")]
        public void Rule_12_45_01_EntriesStaysTheSameUntilAChange() =>
            EntriesStaysTheSameUntilAChange(false);

        [Fact(DisplayName = "cs12.45-01 Entries stays the same until a change")]
        public void Rule_12_45_01_SortedEntriesStaysTheSameUntilAChange() =>
            EntriesStaysTheSameUntilAChange(true);

        static void EntriesStaysTheSameUntilAChange(bool sorted)
        {
            var multi = New(sorted, Start);
            var before = multi.Entries;
            Assert.Same(before, multi.Entries);

            Assert.False(multi.Add("a", 1));
            Assert.False(multi.Remove("a", 9));
            Assert.False(multi.Remove("z"));
            Assert.False(multi.Remove("z", 1));
            Assert.False(multi.Set(Start));
            Assert.False(multi.Apply(new MultiDictChange<string, int>[0]));
            Assert.Same(before, multi.Entries);

            Assert.True(multi.Add("a", 3));
            Assert.NotSame(before, multi.Entries);
            var after = multi.Entries;
            Assert.Same(after, multi.Entries);
        }

        // ---- Reads and triggers ----

        [Fact(DisplayName = "cs12.44-02 ContainsKey follows one key's presence")]
        public void Rule_12_44_02_ContainsKeyFollowsPresence() =>
            ContainsKeyFollowsPresence(false);

        [Fact(DisplayName = "cs12.44-02 ContainsKey follows one key's presence")]
        public void Rule_12_44_02_SortedContainsKeyFollowsPresence() =>
            ContainsKeyFollowsPresence(true);

        static void ContainsKeyFollowsPresence(bool sorted)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = New<string, int>(sorted);
                multi.Add("a", 1);
                var a = Watch(scheduler, () => multi.ContainsKey("a"));
                var b = Watch(scheduler, () => multi.ContainsKey("b"));
                scheduler.Pump();

                void Step(Action write, int expectedA, int expectedB)
                {
                    write();
                    scheduler.Pump();
                    Assert.Equal(expectedA, a.N);
                    Assert.Equal(expectedB, b.N);
                }

                Step(() => multi.Add("a", 2), 1, 1);
                Step(() => multi.Add("c", 1), 1, 1);
                Step(() => multi.Add("b", 1), 1, 2);
                Step(() => multi.Remove("a", 2), 1, 2);
                Step(() => multi.Remove("a", 1), 2, 2);
                Step(() => multi.Remove("b"), 2, 3);
                Step(() => multi.Add("a", 1), 3, 3);
                Step(() => multi.Clear(), 4, 3);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.44-03 TryGetValues follows one key's group")]
        public void Rule_12_44_03_GroupReadersFollowTheirKey() =>
            GroupReadersFollowTheirKey(false);

        [Fact(DisplayName = "cs12.44-03 TryGetValues follows one key's group")]
        public void Rule_12_44_03_SortedGroupReadersFollowTheirKey() =>
            GroupReadersFollowTheirKey(true);

        static void GroupReadersFollowTheirKey(bool sorted)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = New<string, int>(sorted);
                var seenCount = -1;
                var present = false;
                var group = Watch(scheduler, () => seenCount = multi.TryGetValues("a", out var values) ? values.Count : 0);
                var pair = Watch(scheduler, () => present = multi.Contains("a", 1));
                scheduler.Pump();
                Assert.Equal(1, group.N);
                Assert.Equal(1, pair.N);
                Assert.Equal(0, seenCount);
                Assert.False(present);

                multi.Add("b", 1);
                scheduler.Pump();
                Assert.Equal(1, group.N);
                Assert.Equal(1, pair.N);

                multi.Add("a", 1);
                scheduler.Pump();
                Assert.Equal(2, group.N);
                Assert.Equal(1, seenCount);
                Assert.True(present);

                multi.Add("a", 2);
                scheduler.Pump();
                Assert.Equal(3, group.N);
                Assert.Equal(2, seenCount);
                Assert.True(present);

                multi.Remove("a", 2);
                scheduler.Pump();
                Assert.Equal(4, group.N);
                Assert.Equal(1, seenCount);

                multi.Remove("a", 1);
                scheduler.Pump();
                Assert.Equal(5, group.N);
                Assert.Equal(0, seenCount);
                Assert.False(present);

                var pairRuns = pair.N;
                multi.Add("b", 9);
                multi.Remove("b");
                scheduler.Pump();
                Assert.Equal(5, group.N);
                Assert.Equal(pairRuns, pair.N);

                multi.Add("a", 1);
                scheduler.Pump();
                Assert.True(present);
                multi.Clear();
                scheduler.Pump();
                Assert.Equal(7, group.N);
                Assert.Equal(0, seenCount);
                Assert.False(present);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.44-04 Whole-multi-dictionary reads rerun per change")]
        public void Rule_12_44_04_WholeReadsRerunPerChange() =>
            WholeReadsRerunPerChange(false);

        [Fact(DisplayName = "cs12.44-04 Whole-multi-dictionary reads rerun per change")]
        public void Rule_12_44_04_SortedWholeReadsRerunPerChange() =>
            WholeReadsRerunPerChange(true);

        static void WholeReadsRerunPerChange(bool sorted)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = New<string, int>(sorted);
                var readers = new[]
                {
                    Watch(scheduler, () => { var unused = multi.Entries; }),
                    Watch(scheduler, () => { var unused = multi.Count; }),
                    Watch(scheduler, () => { var unused = multi.KeyCount; }),
                    Watch(scheduler, () => { var unused = multi.Keys.ToArray(); }),
                    Watch(scheduler, () => { var unused = multi.ToArray(); })
                };
                scheduler.Pump();

                void Step(Action write, int expected)
                {
                    write();
                    scheduler.Pump();
                    foreach (var reader in readers)
                        Assert.Equal(expected, reader.N);
                }

                Step(() => { }, 1);
                Step(() => multi.Add("a", 1), 2);
                Step(() => multi.Add("a", 2), 3);
                Step(() => multi.Add("a", 2), 3);
                Step(() => multi.Remove("a", 9), 3);
                Step(() => multi.Remove("z"), 3);
                Step(() => multi.Remove("a", 1), 4);
                Step(() => multi.Clear(), 5);
                Step(() => multi.Clear(), 5);
                Step(() => multi.Set(new[] { P("a", 1) }), 6);
                Step(() => multi.Set(new[] { P("a", 1) }), 6);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.38-02 Concurrent writes lose nothing")]
        public void Rule_12_38_02_ConcurrentWritesLoseNothing() =>
            ConcurrentWritesLoseNothing(false);

        [Fact(DisplayName = "cs12.38-02 Concurrent writes lose nothing")]
        public void Rule_12_38_02_SortedConcurrentWritesLoseNothing() =>
            ConcurrentWritesLoseNothing(true);

        static void ConcurrentWritesLoseNothing(bool sorted)
        {
            var multi = New<int, int>(sorted);
            const int n = 5000;
            var go = new ManualResetEventSlim();
            var failures = new List<Exception>();
            var refused = 0;

            Thread Start(Action<int> body)
            {
                var thread = new Thread(() =>
                {
                    try
                    {
                        go.Wait();
                        for (var i = 0; i < n; i++)
                            body(i);
                    }
                    catch (Exception ex)
                    {
                        lock (failures)
                            failures.Add(ex);
                    }
                });
                thread.Start();
                return thread;
            }

            var threads = new[]
            {
                Start(i => { if (!multi.Add(i, 1)) Interlocked.Increment(ref refused); }),
                Start(i => { if (!multi.Add(i, 2)) Interlocked.Increment(ref refused); }),
                Start(i =>
                {
                    if (!multi.Add(i, 3) || !multi.Remove(i, 3))
                        Interlocked.Increment(ref refused);
                })
            };
            go.Set();
            foreach (var thread in threads)
                thread.Join();

            Assert.Empty(failures);
            Assert.Equal(0, refused);
            Assert.Equal(n, multi.KeyCount);
            Assert.Equal(n * 2, multi.Count);
            Assert.Equal(n, multi.Entries.KeyCount);
            Assert.Equal(n * 2, multi.Entries.Count);
            for (var i = 0; i < n; i++)
            {
                Assert.True(multi.Contains(i, 1));
                Assert.True(multi.Contains(i, 2));
                Assert.False(multi.Contains(i, 3));
            }
        }

        // ---- Nulls ----

        [Fact(DisplayName = "cs12.40-02 A null key throws")]
        public void Rule_12_40_02_NullKeyThrows() =>
            NullKeyThrows(false);

        [Fact(DisplayName = "cs12.40-02 A null key throws")]
        public void Rule_12_40_02_SortedNullKeyThrows() =>
            NullKeyThrows(true);

        static void NullKeyThrows(bool sorted)
        {
            var multi = New(sorted, Start);
            var before = multi.Entries;

            Assert.Throws<ArgumentNullException>(() => multi.Add(null, 1));
            Assert.Throws<ArgumentNullException>(() => multi.Remove(null));
            Assert.Throws<ArgumentNullException>(() => multi.Remove(null, 1));
            Assert.Throws<ArgumentNullException>(() => multi.ContainsKey(null));
            Assert.Throws<ArgumentNullException>(() => multi.TryGetValues(null, out _));
            Assert.Throws<ArgumentNullException>(() => multi.Contains(null, 1));
            Assert.Throws<ArgumentNullException>(() =>
                new ReactiveMultiDictionary<string, int>(new[] { P("x", 1), P((string)null, 1) }));
            Assert.Throws<ArgumentNullException>(() => multi.Set(new[] { P("x", 1), P((string)null, 1) }));
            Assert.Throws<ArgumentNullException>(() => multi.Apply(new[] { Added((string)null, 1) }));
            Assert.Throws<ArgumentNullException>(() => multi.Apply(new[] { Removed((string)null, 1) }));
            Assert.Throws<ArgumentNullException>(() => multi.Apply(new[] { Added("x", 1), Added((string)null, 1) }));

            Assert.Same(before, multi.Entries);
            Assert.Equal(new[] { "a:1", "a:2", "b:3" }, Pairs(multi));
        }

        [Fact(DisplayName = "cs12.40-03 A null value is a member")]
        public void Rule_12_40_03_NullValueIsAMember() =>
            NullValueIsAMember(false);

        [Fact(DisplayName = "cs12.40-03 A null value is a member")]
        public void Rule_12_40_03_SortedNullValueIsAMember() =>
            NullValueIsAMember(true);

        static void NullValueIsAMember(bool sorted)
        {
            var multi = New<string, string>(sorted);
            Assert.True(multi.Add("a", null));
            Assert.True(multi.Contains("a", null));
            Assert.False(multi.Add("a", null));
            Assert.True(multi.Add("a", "x"));
            Assert.Equal(2, multi.Count);
            Assert.True(multi.Remove("a", null));
            Assert.True(multi.ContainsKey("a"));
            Assert.False(multi.Contains("a", null));
            Assert.True(multi.Add("a", null));
            Assert.True(multi.Remove("a", "x"));
            Assert.True(multi.Remove("a", null));
            Assert.False(multi.ContainsKey("a"));

            Assert.True(multi.Set(new[] { P("b", (string)null) }));
            Assert.True(multi.Contains("b", null));
            var source = New<string, string>(sorted);
            source.Add("c", null);
            source.Add("c", "y");
            Assert.True(multi.Apply(source.Entries.Diff(null)));
            Assert.True(multi.Contains("c", null));
            Assert.True(multi.Contains("c", "y"));
            Assert.True(multi.Contains("b", null));
        }

        [Fact(DisplayName = "cs12.43-14 A null sequence throws")]
        public void Rule_12_43_14_NullSequenceThrows() =>
            NullSequenceThrows(false);

        [Fact(DisplayName = "cs12.43-14 A null sequence throws")]
        public void Rule_12_43_14_SortedNullSequenceThrows() =>
            NullSequenceThrows(true);

        static void NullSequenceThrows(bool sorted)
        {
            var multi = New(sorted, Start);
            var before = multi.Entries;
            Assert.Throws<ArgumentNullException>(() =>
                new ReactiveMultiDictionary<string, int>((IEnumerable<KeyValuePair<string, int>>)null, keysSorted: sorted, valuesSorted: sorted));
            Assert.Throws<ArgumentNullException>(() => multi.Set(null));
            Assert.Throws<ArgumentNullException>(() => multi.Apply(null));
            Assert.Same(before, multi.Entries);
            Assert.Equal(new[] { "a:1", "a:2", "b:3" }, Pairs(multi));
        }

        // ---- Pair Diff, pictures and strict Apply ----

        [Fact(DisplayName = "cs12.42-05 Remove and re-add of a pair gives no Diff change")]
        public void Rule_12_42_05_RemoveAndReAddGivesNoChange() =>
            RemoveAndReAddGivesNoChange(false);

        [Fact(DisplayName = "cs12.42-05 Remove and re-add of a pair gives no Diff change")]
        public void Rule_12_42_05_SortedRemoveAndReAddGivesNoChange() =>
            RemoveAndReAddGivesNoChange(true);

        static void RemoveAndReAddGivesNoChange(bool sorted)
        {
            var multi = New(sorted, Start);
            var before = multi.Entries;

            Assert.True(multi.Remove("a", 1));
            Assert.True(multi.Add("a", 1));
            Assert.True(multi.Remove("b"));
            Assert.True(multi.Add("b", 3));
            Assert.True(multi.Add("c", 9));
            Assert.True(multi.Remove("c", 9));
            Assert.Empty(multi.Entries.Diff(before));
            Assert.Empty(before.Diff(multi.Entries));

            Assert.True(multi.Remove("a", 2));
            Assert.True(multi.Add("a", 2));
            Assert.True(multi.Add("a", 3));
            Assert.Equal(new[] { "Added:a:3" }, Kinds(multi.Entries.Diff(before)));
        }

        [Fact(DisplayName = "cs12.41-01 A picture answers reads and records nothing")]
        public void Rule_12_41_01_PictureReadsRecordNothing() =>
            PictureReadsRecordNothing(false);

        [Fact(DisplayName = "cs12.41-01 A picture answers reads and records nothing")]
        public void Rule_12_41_01_SortedPictureReadsRecordNothing() =>
            PictureReadsRecordNothing(true);

        static void PictureReadsRecordNothing(bool sorted)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = New(sorted, Start);
                var picture = multi.Entries;
                var reader = Watch(scheduler, () =>
                {
                    var unused = picture.Count + picture.KeyCount + picture.Keys.Count() + picture.Count();
                    picture.ContainsKey("a");
                    picture.Contains("a", 1);
                    picture.TryGetValues("a", out var group);
                });
                scheduler.Pump();

                multi.Add("a", 3);
                multi.Remove("b");
                multi.Clear();
                scheduler.Pump();
                Assert.Equal(1, reader.N);

                Assert.Equal(3, picture.Count);
                Assert.Equal(2, picture.KeyCount);
                Assert.Equal(new[] { "a", "b" }, picture.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray());
                Assert.True(picture.ContainsKey("b"));
                Assert.True(picture.Contains("a", 2));
                Assert.False(picture.Contains("a", 3));
                Assert.False(picture.Contains("c", 1));
                Assert.True(picture.TryGetValues("a", out var values));
                Assert.Equal(new[] { 1, 2 }, values.OrderBy(x => x).ToArray());
                Assert.False(picture.TryGetValues("c", out _));
                Assert.Equal("a=1+2,b=3", Summary(picture));
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.43-15 A failing Apply step undoes the earlier steps")]
        public void Rule_12_43_15_ApplyIsAllOrNothing() =>
            ApplyIsAllOrNothing(false);

        [Fact(DisplayName = "cs12.43-15 A failing Apply step undoes the earlier steps")]
        public void Rule_12_43_15_SortedApplyIsAllOrNothing() =>
            ApplyIsAllOrNothing(true);

        static void ApplyIsAllOrNothing(bool sorted)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = New(sorted, Start);
                var count = Watch(scheduler, () =>
                {
                    var unused = multi.Count;
                });
                scheduler.Pump();
                var before = multi.Entries;

                Assert.Throws<ReactiveException>(() => multi.Apply(new[]
                {
                    Removed("b", 3), Removed("a", 1), Added("c", 7), Added("a", 2)
                }));
                Assert.Throws<ReactiveException>(() => multi.Apply(new[]
                {
                    Added("c", 7), Removed("a", 2), Removed("z", 1)
                }));
                scheduler.Pump();
                Assert.Equal(1, count.N);
                Assert.Same(before, multi.Entries);
                Assert.Equal(3, multi.Count);
                Assert.Equal(2, multi.KeyCount);
                Assert.Equal(new[] { "a:1", "a:2", "b:3" }, Pairs(multi));
            }
            finally
            {
                scheduler.Shutdown();
            }
        }


        [Fact(DisplayName = "cs12.43-16 Apply of an Updated change throws")]
        public void Rule_12_43_16_ApplyOfUpdatedThrows() =>
            ApplyOfUpdatedThrows(false);

        [Fact(DisplayName = "cs12.43-16 Apply of an Updated change throws")]
        public void Rule_12_43_16_SortedApplyOfUpdatedThrows() =>
            ApplyOfUpdatedThrows(true);

        static void ApplyOfUpdatedThrows(bool sorted)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = New(sorted, Start);
                var entries = Watch(scheduler, () =>
                {
                    var unused = multi.Entries;
                });
                scheduler.Pump();
                var before = multi.Entries;

                var steps = new[]
                {
                    new[] { new MultiDictChange<string, int>(ChangeKind.Updated, "a", 1) },
                    new[] { new MultiDictChange<string, int>(ChangeKind.Updated, "z", 9) },
                    new[]
                    {
                        Removed("b", 3),
                        new MultiDictChange<string, int>(ChangeKind.Updated, "a", 1),
                        Added("c", 7)
                    }
                };
                foreach (var step in steps)
                {
                    var ex = Assert.Throws<ReactiveException>(() => multi.Apply(step));
                    Assert.Equal("Apply cannot use an Updated change.", ex.Message);
                    Assert.Same(before, multi.Entries);
                    Assert.Equal(new[] { "a:1", "a:2", "b:3" }, Pairs(multi));
                }

                scheduler.Pump();
                Assert.Equal(1, entries.N);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.38-03 A multi-dictionary is a register with a Name")]
        public void Rule_12_38_03_MultiDictionaryIsARegisterWithAName() =>
            MultiDictionaryIsARegisterWithAName(false);

        [Fact(DisplayName = "cs12.38-03 A multi-dictionary is a register with a Name")]
        public void Rule_12_38_03_SortedMultiDictionaryIsARegisterWithAName() =>
            MultiDictionaryIsARegisterWithAName(true);

        static void MultiDictionaryIsARegisterWithAName(bool sorted)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = New<string, int>(sorted);
                Register register = multi;
                register.Name = "tags";
                Assert.Equal("tags", multi.Name);

                var entries = Watch(scheduler, () => { var _ = multi.Entries; });
                scheduler.Pump();
                Assert.Equal(1, entries.N);

                register.TriggerReactions();
                scheduler.Pump();
                Assert.Equal(2, entries.N);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.44-05 Every changing write triggers the multi-dictionary itself")]
        public void Rule_12_44_05_ChangingWritesTriggerTheMultiDictionary() =>
            ChangingWritesTriggerTheMultiDictionary(false);

        [Fact(DisplayName = "cs12.44-05 Every changing write triggers the multi-dictionary itself")]
        public void Rule_12_44_05_SortedChangingWritesTriggerTheMultiDictionary() =>
            ChangingWritesTriggerTheMultiDictionary(true);

        static void ChangingWritesTriggerTheMultiDictionary(bool sorted)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = New(sorted, Start);
                Register register = multi;
                var runs = Watch(scheduler, register.RecordRead);
                scheduler.Pump();
                Assert.Equal(1, runs.N);

                void Step(Func<bool> write, bool changed, int expected)
                {
                    Assert.Equal(changed, write());
                    scheduler.Pump();
                    Assert.Equal(expected, runs.N);
                }

                Step(() => multi.Add("a", 3), true, 2);
                Step(() => multi.Add("a", 3), false, 2);
                Step(() => multi.Remove("a", 3), true, 3);
                Step(() => multi.Remove("a", 9), false, 3);
                Step(() => multi.Remove("z", 1), false, 3);
                Step(() => multi.Remove("b"), true, 4);
                Step(() => multi.Remove("z"), false, 4);
                Step(() => multi.Set(Start), true, 5);
                Step(() => multi.Set(Start), false, 5);
                Step(() => ApplyFromSource(multi, sorted), true, 6);
                Step(() => multi.Apply(Array.Empty<MultiDictChange<string, int>>()), false, 6);
                Step(() => multi.Apply(new[] { Removed("c", 7), Added("c", 7) }), false, 6);
                Step(() => { multi.Clear(); return true; }, true, 7);
                Step(() => { multi.Clear(); return false; }, false, 7);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        sealed class Runs
        {
            public int N;
        }

        sealed class Id : IComparable<Id>
        {
            public readonly int Value;

            public Id(int value)
            {
                Value = value;
            }

            public int CompareTo(Id other) => Value.CompareTo(other.Value);

            public override bool Equals(object obj) => obj is Id other && other.Value == Value;

            public override int GetHashCode() => Value;
        }
    }
}
