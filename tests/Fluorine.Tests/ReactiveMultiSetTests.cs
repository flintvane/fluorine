using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Xunit;

namespace Fluorine
{
    // Rows cs12.MS-NN are provisional: the spec section for ReactiveMultiSet does not exist yet.
    // Each fact exists for the hash configuration and for the sorted one (keys and values both sorted).
    public class ReactiveMultiSetTests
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

        static ReactiveMultiSet<TKey, TValue> New<TKey, TValue>(bool sorted) =>
            new ReactiveMultiSet<TKey, TValue>(keysSorted: sorted, valuesSorted: sorted);

        static ReactiveMultiSet<TKey, TValue> New<TKey, TValue>(bool sorted, IEnumerable<KeyValuePair<TKey, TValue>> items) =>
            new ReactiveMultiSet<TKey, TValue>(items, keysSorted: sorted, valuesSorted: sorted);

        static ReactiveMultiSet<string, string> IgnoreCase(bool sorted) =>
            sorted
                ? new ReactiveMultiSet<string, string>(
                    keysSorted: true,
                    valuesSorted: true,
                    keyOrder: StringComparer.OrdinalIgnoreCase,
                    valueOrder: StringComparer.OrdinalIgnoreCase)
                : new ReactiveMultiSet<string, string>(
                    keyEquality: StringComparer.OrdinalIgnoreCase,
                    valueEquality: StringComparer.OrdinalIgnoreCase);

        static string[] Pairs<TKey, TValue>(ReactiveMultiSet<TKey, TValue> multi) =>
            multi.Select(pair => pair.Key + ":" + pair.Value).OrderBy(x => x, StringComparer.Ordinal).ToArray();

        static string Summary(IReactiveDictionaryVersion<string, IReactiveSetVersion<int>> picture) =>
            string.Join(",", picture
                .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => entry.Key + "=" + string.Join("+", entry.Value.OrderBy(v => v))));

        static string[] Kinds<TKey, TValue>(DictChange<TKey, TValue>[] changes) =>
            changes.Select(change => change.Kind + ":" + change.Key).OrderBy(x => x, StringComparer.Ordinal).ToArray();

        static DictChange<string, IReactiveSetVersion<T>> Added<T>(string key, IReactiveSetVersion<T> group) =>
            new DictChange<string, IReactiveSetVersion<T>>(ChangeKind.Added, key, group, null);

        static DictChange<string, IReactiveSetVersion<T>> Removed<T>(string key, IReactiveSetVersion<T> group) =>
            new DictChange<string, IReactiveSetVersion<T>>(ChangeKind.Removed, key, group, null);

        static DictChange<string, IReactiveSetVersion<T>> Updated<T>(
            string key, IReactiveSetVersion<T> group, IReactiveSetVersion<T> previous) =>
            new DictChange<string, IReactiveSetVersion<T>>(ChangeKind.Updated, key, group, previous);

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

        static bool ApplyFromSource(ReactiveMultiSet<string, int> target, bool sorted)
        {
            var source = New(sorted, Start);
            var before = source.Entries;
            source.Set(Target);
            return target.Apply(source.Entries.Diff(before));
        }

        // ---- Add, Remove, Clear, construction, comparers, order ----

        [Fact(DisplayName = "cs12.MS-01 Add and Remove return values")]
        public void Rule_12_MS_01_AddAndRemoveReturnValues() =>
            AddAndRemoveReturnValues(false);

        [Fact(DisplayName = "cs12.MS-01 Add and Remove return values")]
        public void Rule_12_MS_01_SortedAddAndRemoveReturnValues() =>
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

        [Fact(DisplayName = "cs12.MS-02 Add keeps the stored instances")]
        public void Rule_12_MS_02_AddKeepsStoredInstances() =>
            AddKeepsStoredInstances(false);

        [Fact(DisplayName = "cs12.MS-02 Add keeps the stored instances")]
        public void Rule_12_MS_02_SortedAddKeepsStoredInstances() =>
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

        [Fact(DisplayName = "cs12.MS-03 A key leaves with its last value")]
        public void Rule_12_MS_03_KeyLeavesWithItsLastValue() =>
            KeyLeavesWithItsLastValue(false);

        [Fact(DisplayName = "cs12.MS-03 A key leaves with its last value")]
        public void Rule_12_MS_03_SortedKeyLeavesWithItsLastValue() =>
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

        [Fact(DisplayName = "cs12.MS-04 Clear empties the multiset")]
        public void Rule_12_MS_04_ClearEmptiesTheMultiset() =>
            ClearEmptiesTheMultiset(false);

        [Fact(DisplayName = "cs12.MS-04 Clear empties the multiset")]
        public void Rule_12_MS_04_SortedClearEmptiesTheMultiset() =>
            ClearEmptiesTheMultiset(true);

        static void ClearEmptiesTheMultiset(bool sorted)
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
                Assert.Equal(new[] { "Removed:a", "Removed:b" }, Kinds(multi.Entries.Diff(before)));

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

        [Fact(DisplayName = "cs12.MS-05 Keys and values use the comparers")]
        public void Rule_12_MS_05_KeysAndValuesUseTheComparers() =>
            KeysAndValuesUseTheComparers(false);

        [Fact(DisplayName = "cs12.MS-05 Keys and values use the comparers")]
        public void Rule_12_MS_05_SortedKeysAndValuesUseTheComparers() =>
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

        [Fact(DisplayName = "cs12.MS-06 Constructor items collapse duplicates")]
        public void Rule_12_MS_06_ConstructorItemsCollapseDuplicates() =>
            ConstructorItemsCollapseDuplicates(false);

        [Fact(DisplayName = "cs12.MS-06 Constructor items collapse duplicates")]
        public void Rule_12_MS_06_SortedConstructorItemsCollapseDuplicates() =>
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

        [Fact(DisplayName = "cs12.MS-07 Sorted keys come in key order")]
        public void Rule_12_MS_07_SortedKeysComeInKeyOrder()
        {
            var multi = new ReactiveMultiSet<int, string>(keysSorted: true);
            multi.Add(3, "x");
            multi.Add(1, "y");
            multi.Add(2, "z");
            multi.Add(1, "w");
            Assert.Equal(new[] { 1, 2, 3 }, multi.Keys.ToArray());
            Assert.Equal(new[] { 1, 2, 3 }, multi.Entries.Select(entry => entry.Key).ToArray());
            Assert.Equal(new[] { 1, 2, 3 }, multi.Select(pair => pair.Key).Distinct().ToArray());
            Assert.Equal(new[] { 1, 2, 3 }, multi.Entries.Diff(null).Select(change => change.Key).ToArray());

            var descending = new ReactiveMultiSet<int, string>(
                keysSorted: true,
                keyOrder: Comparer<int>.Create((x, y) => y.CompareTo(x)));
            descending.Add(1, "a");
            descending.Add(3, "a");
            descending.Add(2, "a");
            Assert.Equal(new[] { 3, 2, 1 }, descending.Keys.ToArray());
            Assert.Equal(new[] { 3, 2, 1 }, descending.Entries.Diff(null).Select(change => change.Key).ToArray());
        }

        [Fact(DisplayName = "cs12.MS-07 Sorted values come in value order")]
        public void Rule_12_MS_07_SortedValuesComeInValueOrder()
        {
            var multi = new ReactiveMultiSet<string, int>(valuesSorted: true);
            multi.Add("a", 2);
            multi.Add("a", 3);
            multi.Add("a", 1);
            Assert.True(multi.TryGetValues("a", out var group));
            Assert.Equal(new[] { 1, 2, 3 }, group.ToArray());
            Assert.Equal(new[] { 1, 2, 3 }, multi.Select(pair => pair.Value).ToArray());
            Assert.Equal(new[] { 1, 2, 3 }, group.Diff(null).Select(change => change.Item).ToArray());

            var descending = new ReactiveMultiSet<string, int>(
                valuesSorted: true,
                valueOrder: Comparer<int>.Create((x, y) => y.CompareTo(x)));
            descending.Add("a", 2);
            descending.Add("a", 3);
            descending.Add("a", 1);
            Assert.True(descending.TryGetValues("a", out group));
            Assert.Equal(new[] { 3, 2, 1 }, group.ToArray());
            Assert.Equal(new[] { 3, 2, 1 }, group.Diff(null).Select(change => change.Item).ToArray());
        }

        [Fact(DisplayName = "cs12.MS-07 Sorted both: keys then values in order")]
        public void Rule_12_MS_07_SortedKeysThenValuesInOrder()
        {
            var multi = new ReactiveMultiSet<int, string>(keysSorted: true, valuesSorted: true);
            multi.Add(2, "b");
            multi.Add(1, "c");
            multi.Add(1, "a");
            Assert.Equal(new[] { "1:a", "1:c", "2:b" }, multi.Select(pair => pair.Key + ":" + pair.Value).ToArray());
        }

        // ---- Set ----

        [Fact(DisplayName = "cs12.MS-08 Set makes the pairs the given ones")]
        public void Rule_12_MS_08_SetMakesTheGivenPairs() =>
            SetMakesTheGivenPairs(false);

        [Fact(DisplayName = "cs12.MS-08 Set makes the pairs the given ones")]
        public void Rule_12_MS_08_SortedSetMakesTheGivenPairs() =>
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

        [Fact(DisplayName = "cs12.MS-09 Set with equal pairs: false, no trigger")]
        public void Rule_12_MS_09_SetWithEqualPairsChangesNothing() =>
            SetWithEqualPairsChangesNothing(false);

        [Fact(DisplayName = "cs12.MS-09 Set with equal pairs: false, no trigger")]
        public void Rule_12_MS_09_SortedSetWithEqualPairsChangesNothing() =>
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

        [Fact(DisplayName = "cs12.MS-10 Set keeps the stored instances")]
        public void Rule_12_MS_10_SetKeepsStoredInstances() =>
            SetKeepsStoredInstances(false);

        [Fact(DisplayName = "cs12.MS-10 Set keeps the stored instances")]
        public void Rule_12_MS_10_SortedSetKeepsStoredInstances() =>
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

        [Fact(DisplayName = "cs12.MS-11 Set publishes one picture")]
        public void Rule_12_MS_11_SetPublishesOnePicture() =>
            PublishesOnePicture(false, multi => multi.Set(Target));

        [Fact(DisplayName = "cs12.MS-11 Set publishes one picture")]
        public void Rule_12_MS_11_SortedSetPublishesOnePicture() =>
            PublishesOnePicture(true, multi => multi.Set(Target));

        [Fact(DisplayName = "cs12.MS-11 Apply publishes one picture")]
        public void Rule_12_MS_11_ApplyPublishesOnePicture() =>
            PublishesOnePicture(false, multi => ApplyFromSource(multi, false));

        [Fact(DisplayName = "cs12.MS-11 Apply publishes one picture")]
        public void Rule_12_MS_11_SortedApplyPublishesOnePicture() =>
            PublishesOnePicture(true, multi => ApplyFromSource(multi, true));

        static void PublishesOnePicture(bool sorted, Func<ReactiveMultiSet<string, int>, bool> change)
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
                Assert.Equal(new[] { "Added:c", "Removed:b", "Updated:a" }, Kinds(multi.Entries.Diff(before)));
                Assert.Equal(2, seen.Count);
                Assert.Equal(("a=1+5,c=7", 3, 2), seen[1]);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.MS-12 Writes record no read")]
        public void Rule_12_MS_12_WritesRecordNoRead() =>
            WritesRecordNoRead(false);

        [Fact(DisplayName = "cs12.MS-12 Writes record no read")]
        public void Rule_12_MS_12_SortedWritesRecordNoRead() =>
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

        [Fact(DisplayName = "cs12.MS-13 Set triggers only what changed")]
        public void Rule_12_MS_13_SetTriggersOnlyWhatChanged() =>
            TriggersOnlyWhatChanged(false, multi => multi.Set(Target));

        [Fact(DisplayName = "cs12.MS-13 Set triggers only what changed")]
        public void Rule_12_MS_13_SortedSetTriggersOnlyWhatChanged() =>
            TriggersOnlyWhatChanged(true, multi => multi.Set(Target));

        [Fact(DisplayName = "cs12.MS-13 Apply triggers only what changed")]
        public void Rule_12_MS_13_ApplyTriggersOnlyWhatChanged() =>
            TriggersOnlyWhatChanged(false, multi => ApplyFromSource(multi, false));

        [Fact(DisplayName = "cs12.MS-13 Apply triggers only what changed")]
        public void Rule_12_MS_13_SortedApplyTriggersOnlyWhatChanged() =>
            TriggersOnlyWhatChanged(true, multi => ApplyFromSource(multi, true));

        static void TriggersOnlyWhatChanged(bool sorted, Func<ReactiveMultiSet<string, int>, bool> change)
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

        [Fact(DisplayName = "cs12.MS-14 Apply of a Diff turns a mirror into V2")]
        public void Rule_12_MS_14_MirrorFollowsDiff() =>
            MirrorFollowsDiff(false, false);

        [Fact(DisplayName = "cs12.MS-14 Apply of a Diff turns a mirror into V2")]
        public void Rule_12_MS_14_SortedMirrorFollowsDiff() =>
            MirrorFollowsDiff(true, true);

        [Fact(DisplayName = "cs12.MS-14 Apply of a Diff turns a mirror into V2")]
        public void Rule_12_MS_14_SortedDiffAppliedToHash() =>
            MirrorFollowsDiff(true, false);

        [Fact(DisplayName = "cs12.MS-14 Apply of a Diff turns a mirror into V2")]
        public void Rule_12_MS_14_HashDiffAppliedToSorted() =>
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

        [Fact(DisplayName = "cs12.MS-15 Apply of an unfitting step throws")]
        public void Rule_12_MS_15_UnfittingStepThrows() =>
            UnfittingStepThrows(false);

        [Fact(DisplayName = "cs12.MS-15 Apply of an unfitting step throws")]
        public void Rule_12_MS_15_SortedUnfittingStepThrows() =>
            UnfittingStepThrows(true);

        static void UnfittingStepThrows(bool sorted)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var groups = new Groups<int>();
                var g1 = groups.Of(1);
                var g12 = groups.Of(1, 2);
                var g19 = groups.Of(1, 9);
                var g25 = groups.Of(2, 5);
                var g3 = groups.Of(3);
                var g5 = groups.Of(5);
                var g9 = groups.Of(9);

                var multi = New(sorted, Start);
                var entries = Watch(scheduler, () =>
                {
                    var unused = multi.Entries;
                });
                var hasB = Watch(scheduler, () => multi.ContainsKey("b"));
                scheduler.Pump();

                var steps = new[]
                {
                    new[] { Removed("c", g1) },
                    new[] { Added("a", g9) },
                    new[] { Updated("c", g12, g1) },
                    new[] { Removed("a", g9) },
                    new[] { Updated("a", g25, g5) },
                    new[] { Updated("a", g1, g19) },
                    new[] { Removed("b", g3), Added("a", g1) },
                    new[] { Added("c", g1), Updated("d", g12, g1) }
                };
                foreach (var step in steps)
                {
                    var before = multi.Entries;
                    Assert.Throws<ReactiveException>(() => multi.Apply(step));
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

        [Fact(DisplayName = "cs12.MS-16 Apply runs Removed, Added, Updated")]
        public void Rule_12_MS_16_StepOrder() =>
            StepOrder(false);

        [Fact(DisplayName = "cs12.MS-16 Apply runs Removed, Added, Updated")]
        public void Rule_12_MS_16_SortedStepOrder() =>
            StepOrder(true);

        static void StepOrder(bool sorted)
        {
            var groups = new Groups<int>();
            var g1 = groups.Of(1);
            var g2 = groups.Of(2);
            var g12 = groups.Of(1, 2);

            var removedFirst = New<string, int>(sorted);
            removedFirst.Add("a", 1);
            Assert.True(removedFirst.Apply(new[] { Added("a", g2), Removed("a", g1) }));
            Assert.Equal(new[] { "a:2" }, Pairs(removedFirst));

            var addedBeforeUpdated = New<string, int>(sorted);
            Assert.True(addedBeforeUpdated.Apply(new[] { Updated("b", g12, g1), Added("b", g1) }));
            Assert.Equal(new[] { "b:1", "b:2" }, Pairs(addedBeforeUpdated));

            var removedBeforeUpdated = New<string, int>(sorted);
            removedBeforeUpdated.Add("c", 1);
            removedBeforeUpdated.Add("c", 2);
            var before = removedBeforeUpdated.Entries;
            Assert.Throws<ReactiveException>(() =>
                removedBeforeUpdated.Apply(new[] { Updated("c", g12, g1), Removed("c", g12) }));
            Assert.Same(before, removedBeforeUpdated.Entries);
            Assert.Equal(new[] { "c:1", "c:2" }, Pairs(removedBeforeUpdated));
        }

        [Fact(DisplayName = "cs12.MS-17 Apply uses the target's comparers")]
        public void Rule_12_MS_17_ApplyUsesTargetComparers() =>
            ApplyUsesTargetComparers(false);

        [Fact(DisplayName = "cs12.MS-17 Apply uses the target's comparers")]
        public void Rule_12_MS_17_SortedApplyUsesTargetComparers() =>
            ApplyUsesTargetComparers(true);

        static void ApplyUsesTargetComparers(bool sorted)
        {
            var groups = new Groups<string>();
            var target = IgnoreCase(sorted);
            target.Add("ada", "x");
            target.Add("ada", "y");

            Assert.True(target.Apply(new[] { Removed("ADA", groups.Of("X")) }));
            Assert.True(target.TryGetValues("ada", out var group));
            Assert.Equal("y", group.Single());

            Assert.True(target.Apply(new[] { Added("BEA", groups.Of("Q", "q")) }));
            Assert.True(target.TryGetValues("bea", out group));
            Assert.Equal(1, group.Count);
            Assert.Equal(2, target.Count);

            Assert.True(target.Apply(new[] { Updated("ADA", groups.Of("Y", "Z"), groups.Of("Y")) }));
            Assert.True(target.TryGetValues("ada", out group));
            Assert.Equal(2, group.Count);
            Assert.True(target.Contains("ada", "z"));
            Assert.Equal(3, target.Count);
        }

        [Fact(DisplayName = "cs12.MS-18 Apply with no net change: false")]
        public void Rule_12_MS_18_ApplyWithoutNetChange() =>
            ApplyWithoutNetChange(false);

        [Fact(DisplayName = "cs12.MS-18 Apply with no net change: false")]
        public void Rule_12_MS_18_SortedApplyWithoutNetChange() =>
            ApplyWithoutNetChange(true);

        static void ApplyWithoutNetChange(bool sorted)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var groups = new Groups<int>();
                var g12 = groups.Of(1, 2);
                var multi = New(sorted, Start);
                var entries = Watch(scheduler, () =>
                {
                    var unused = multi.Entries;
                });
                scheduler.Pump();
                var before = multi.Entries;

                Assert.False(multi.Apply(new DictChange<string, IReactiveSetVersion<int>>[0]));
                Assert.False(multi.Apply(new[] { Updated("a", g12, g12) }));
                Assert.False(multi.Apply(multi.Entries.Diff(multi.Entries)));
                scheduler.Pump();
                Assert.Equal(1, entries.N);
                Assert.Same(before, multi.Entries);
                Assert.Equal(new[] { "a:1", "a:2", "b:3" }, Pairs(multi));
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        // ---- Diff and pictures ----

        [Fact(DisplayName = "cs12.MS-19 Entries Diff reports the touched keys")]
        public void Rule_12_MS_19_DiffReportsTouchedKeys() =>
            DiffReportsTouchedKeys(false);

        [Fact(DisplayName = "cs12.MS-19 Entries Diff reports the touched keys")]
        public void Rule_12_MS_19_SortedDiffReportsTouchedKeys() =>
            DiffReportsTouchedKeys(true);

        static void DiffReportsTouchedKeys(bool sorted)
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
            var v2 = multi.Entries;
            var diff = v2.Diff(v1);
            Assert.Equal(new[] { "Added:c", "Removed:b", "Updated:a" }, Kinds(diff));

            var added = diff.Single(change => change.Kind == ChangeKind.Added);
            Assert.Equal(new[] { 3 }, added.Value.ToArray());
            Assert.Null(added.PreviousValue);

            var removed = diff.Single(change => change.Kind == ChangeKind.Removed);
            Assert.Equal(new[] { 1 }, removed.Value.ToArray());

            var updated = diff.Single(change => change.Kind == ChangeKind.Updated);
            Assert.Equal(new[] { 1, 2 }, updated.Value.OrderBy(x => x).ToArray());
            Assert.Equal(new[] { 1 }, updated.PreviousValue.ToArray());
            var inner = Assert.Single(updated.Value.Diff(updated.PreviousValue));
            Assert.Equal(ChangeKind.Added, inner.Kind);
            Assert.Equal(2, inner.Item);

            Assert.True(multi.TryGetValues("d", out var stillUntouched));
            Assert.Same(untouched, stillUntouched);
        }

        [Fact(DisplayName = "cs12.MS-20 Diff reports an instance update")]
        public void Rule_12_MS_20_DiffReportsInstanceUpdate() =>
            DiffReportsInstanceUpdate(false);

        [Fact(DisplayName = "cs12.MS-20 Diff reports an instance update")]
        public void Rule_12_MS_20_SortedDiffReportsInstanceUpdate() =>
            DiffReportsInstanceUpdate(true);

        static void DiffReportsInstanceUpdate(bool sorted)
        {
            var multi = New<string, Id>(sorted);
            var first = new Id(1);
            var second = new Id(1);
            multi.Add("k", first);
            var seen = multi.Entries;
            multi.Remove("k", first);
            multi.Add("k", second);
            var change = Assert.Single(multi.Entries.Diff(seen));
            Assert.Equal(ChangeKind.Updated, change.Kind);
            Assert.Equal("k", change.Key);
            var inner = Assert.Single(change.Value.Diff(change.PreviousValue));
            Assert.Equal(ChangeKind.Updated, inner.Kind);
            Assert.Same(second, inner.Item);
            Assert.Same(first, inner.Previous);
        }

        [Fact(DisplayName = "cs12.MS-21 Diff only against the same multiset")]
        public void Rule_12_MS_21_DiffOnlyAgainstTheSameMultiset()
        {
            var left = New<string, int>(false);
            var right = New<string, int>(false);
            var sortedRight = New<string, int>(true);
            left.Add("a", 1);
            right.Add("a", 1);
            sortedRight.Add("a", 1);

            var ex = Assert.Throws<ReactiveException>(() => left.Entries.Diff(right.Entries));
            Assert.Equal("Versions can only be compared if they come from the same dictionary.", ex.Message);
            Assert.Throws<ReactiveException>(() => right.Entries.Diff(left.Entries));
            Assert.Throws<ReactiveException>(() => left.Entries.Diff(sortedRight.Entries));
            Assert.Throws<ReactiveException>(() => sortedRight.Entries.Diff(left.Entries));
            var plain = new ReactiveDictionary<string, IReactiveSetVersion<int>>();
            Assert.Throws<ReactiveException>(() => left.Entries.Diff(plain.Entries));

            Assert.True(left.TryGetValues("a", out var leftGroup));
            Assert.True(right.TryGetValues("a", out var rightGroup));
            Assert.True(sortedRight.TryGetValues("a", out var sortedGroup));
            var group = Assert.Throws<ReactiveException>(() => leftGroup.Diff(rightGroup));
            Assert.Equal("Versions can only be compared if they come from the same set.", group.Message);
            Assert.Throws<ReactiveException>(() => leftGroup.Diff(sortedGroup));
            var plainSet = new ReactiveSet<int>();
            plainSet.Add(1);
            Assert.Throws<ReactiveException>(() => leftGroup.Diff(plainSet.Values));

            Assert.Empty(left.Entries.Diff(left.Entries));
            Assert.Empty(leftGroup.Diff(leftGroup));
            Assert.Equal(1, left.Entries.Count);
            Assert.Equal(1, right.Entries.Count);
        }

        [Fact(DisplayName = "cs12.MS-22 A null previous counts as empty")]
        public void Rule_12_MS_22_NullPreviousCountsAsEmpty() =>
            NullPreviousCountsAsEmpty(false);

        [Fact(DisplayName = "cs12.MS-22 A null previous counts as empty")]
        public void Rule_12_MS_22_SortedNullPreviousCountsAsEmpty() =>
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
            Assert.Equal(new[] { "Added:a", "Added:b" }, Kinds(diff));
            Assert.Equal(Kinds(multi.Entries.Diff(empty)), Kinds(diff));
            var a = diff.Single(change => change.Key == "a");
            Assert.Equal(new[] { 1, 2 }, a.Value.OrderBy(x => x).ToArray());
            Assert.Equal(new[] { 1, 2 }, a.Value.Diff(null).Select(change => change.Item).OrderBy(x => x).ToArray());
        }

        [Fact(DisplayName = "cs12.MS-23 Entries stays the same until a change")]
        public void Rule_12_MS_23_EntriesStaysTheSameUntilAChange() =>
            EntriesStaysTheSameUntilAChange(false);

        [Fact(DisplayName = "cs12.MS-23 Entries stays the same until a change")]
        public void Rule_12_MS_23_SortedEntriesStaysTheSameUntilAChange() =>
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
            Assert.False(multi.Apply(new DictChange<string, IReactiveSetVersion<int>>[0]));
            Assert.Same(before, multi.Entries);

            Assert.True(multi.Add("a", 3));
            Assert.NotSame(before, multi.Entries);
            var after = multi.Entries;
            Assert.Same(after, multi.Entries);
        }

        // ---- Reads and triggers ----

        [Fact(DisplayName = "cs12.MS-24 ContainsKey follows one key's presence")]
        public void Rule_12_MS_24_ContainsKeyFollowsPresence() =>
            ContainsKeyFollowsPresence(false);

        [Fact(DisplayName = "cs12.MS-24 ContainsKey follows one key's presence")]
        public void Rule_12_MS_24_SortedContainsKeyFollowsPresence() =>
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

        [Fact(DisplayName = "cs12.MS-25 TryGetValues follows one key's group")]
        public void Rule_12_MS_25_GroupReadersFollowTheirKey() =>
            GroupReadersFollowTheirKey(false);

        [Fact(DisplayName = "cs12.MS-25 TryGetValues follows one key's group")]
        public void Rule_12_MS_25_SortedGroupReadersFollowTheirKey() =>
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

        [Fact(DisplayName = "cs12.MS-26 Whole-multiset reads rerun per change")]
        public void Rule_12_MS_26_WholeReadsRerunPerChange() =>
            WholeReadsRerunPerChange(false);

        [Fact(DisplayName = "cs12.MS-26 Whole-multiset reads rerun per change")]
        public void Rule_12_MS_26_SortedWholeReadsRerunPerChange() =>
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

        [Fact(DisplayName = "cs12.MS-27 Concurrent writes lose nothing")]
        public void Rule_12_MS_27_ConcurrentWritesLoseNothing() =>
            ConcurrentWritesLoseNothing(false);

        [Fact(DisplayName = "cs12.MS-27 Concurrent writes lose nothing")]
        public void Rule_12_MS_27_SortedConcurrentWritesLoseNothing() =>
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
            Assert.Equal(n, multi.Entries.Count);
            for (var i = 0; i < n; i++)
            {
                Assert.True(multi.Contains(i, 1));
                Assert.True(multi.Contains(i, 2));
                Assert.False(multi.Contains(i, 3));
            }
        }

        // ---- Nulls ----

        [Fact(DisplayName = "cs12.MS-28 A null key throws")]
        public void Rule_12_MS_28_NullKeyThrows() =>
            NullKeyThrows(false);

        [Fact(DisplayName = "cs12.MS-28 A null key throws")]
        public void Rule_12_MS_28_SortedNullKeyThrows() =>
            NullKeyThrows(true);

        static void NullKeyThrows(bool sorted)
        {
            var groups = new Groups<int>();
            var g1 = groups.Of(1);
            var multi = New(sorted, Start);
            var before = multi.Entries;

            Assert.Throws<ArgumentNullException>(() => multi.Add(null, 1));
            Assert.Throws<ArgumentNullException>(() => multi.Remove(null));
            Assert.Throws<ArgumentNullException>(() => multi.Remove(null, 1));
            Assert.Throws<ArgumentNullException>(() => multi.ContainsKey(null));
            Assert.Throws<ArgumentNullException>(() => multi.TryGetValues(null, out _));
            Assert.Throws<ArgumentNullException>(() => multi.Contains(null, 1));
            Assert.Throws<ArgumentNullException>(() =>
                new ReactiveMultiSet<string, int>(new[] { P("x", 1), P((string)null, 1) }));
            Assert.Throws<ArgumentNullException>(() => multi.Set(new[] { P("x", 1), P((string)null, 1) }));
            Assert.Throws<ArgumentNullException>(() => multi.Apply(new[] { Added(null, g1) }));
            Assert.Throws<ArgumentNullException>(() => multi.Apply(new[] { Removed(null, g1) }));
            Assert.Throws<ArgumentNullException>(() => multi.Apply(new[] { Updated(null, g1, g1) }));
            Assert.Throws<ArgumentNullException>(() => multi.Apply(new[] { Added("x", g1), Added(null, g1) }));

            Assert.Same(before, multi.Entries);
            Assert.Equal(new[] { "a:1", "a:2", "b:3" }, Pairs(multi));
        }

        [Fact(DisplayName = "cs12.MS-29 A null value is a member")]
        public void Rule_12_MS_29_NullValueIsAMember() =>
            NullValueIsAMember(false);

        [Fact(DisplayName = "cs12.MS-29 A null value is a member")]
        public void Rule_12_MS_29_SortedNullValueIsAMember() =>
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

        [Fact(DisplayName = "cs12.MS-30 A null sequence throws")]
        public void Rule_12_MS_30_NullSequenceThrows() =>
            NullSequenceThrows(false);

        [Fact(DisplayName = "cs12.MS-30 A null sequence throws")]
        public void Rule_12_MS_30_SortedNullSequenceThrows() =>
            NullSequenceThrows(true);

        static void NullSequenceThrows(bool sorted)
        {
            var multi = New(sorted, Start);
            var before = multi.Entries;
            Assert.Throws<ArgumentNullException>(() =>
                new ReactiveMultiSet<string, int>((IEnumerable<KeyValuePair<string, int>>)null, keysSorted: sorted, valuesSorted: sorted));
            Assert.Throws<ArgumentNullException>(() => multi.Set(null));
            Assert.Throws<ArgumentNullException>(() => multi.Apply(null));
            Assert.Same(before, multi.Entries);
            Assert.Equal(new[] { "a:1", "a:2", "b:3" }, Pairs(multi));
        }

        sealed class Runs
        {
            public int N;
        }

        // Pictures of one group, all from one owner, so that two of them can be compared with Diff.
        sealed class Groups<TValue>
        {
            readonly ReactiveMultiSet<string, TValue> _source = new ReactiveMultiSet<string, TValue>();

            public IReactiveSetVersion<TValue> Of(params TValue[] values)
            {
                _source.Set(values.Select(value => new KeyValuePair<string, TValue>("g", value)));
                _source.TryGetValues("g", out var group);
                return group;
            }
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
