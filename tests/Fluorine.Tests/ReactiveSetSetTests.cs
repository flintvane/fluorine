using System;
using System.Collections.Generic;
using Xunit;

namespace Fluorine
{
    public class ReactiveSetSetTests : CollectionAcceptanceTest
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

        static IReactiveSet<K> NewSet() => new ReactiveSet<K>();

        static IReactiveSet<K> NewSortedSet() => new ReactiveSortedSet<K>(ById);

        static void Check(IReactiveSet<K> set)
        {
            if (set is ReactiveSortedSet<K> sorted)
                sorted.CheckInvariants();
        }

        static K Stored(IReactiveSet<K> set, K key)
        {
            foreach (var item in set.Values)
            {
                if (Equals(item, key))
                    return item;
            }

            throw new InvalidOperationException("element not present");
        }

        static (int Count, bool Has1, bool Has2, bool Has3) Picture(IReactiveSet<K> set)
        {
            var values = set.Values;
            return (values.Count, values.Contains(k1), values.Contains(k2), values.Contains(k3));
        }

        static void AssertPicture(IReactiveSetVersion<K> values, params K[] expected)
        {
            Assert.Equal(expected.Length, values.Count);
            foreach (var key in expected)
                Assert.True(values.Contains(key));
            var seen = new List<K>();
            foreach (var item in values)
                seen.Add(item);
            Assert.Equal(expected.Length, seen.Count);
            foreach (var key in expected)
                Assert.Contains(key, seen);
        }

        [Fact(DisplayName = "cs12.4-03 Set makes contents, drops duplicates")]
        public void Rule_12_4_03_SetMakesTheContents() =>
            SetMakesTheContents(NewSet());

        [Fact(DisplayName = "cs12.4-03 Set makes contents, drops duplicates")]
        public void Rule_12_4_03_SortedSetMakesTheContents() =>
            SetMakesTheContents(NewSortedSet());

        static void SetMakesTheContents(IReactiveSet<K> set)
        {
            set.Add(k1);
            set.Add(k2);
            Assert.True(set.Set([k2, k3, k3, k2]));
            Assert.Equal(2, set.Count);
            Assert.True(set.Contains(k2));
            Assert.True(set.Contains(k3));
            Assert.False(set.Contains(k1));
            Assert.True(set.Set([]));
            Assert.Equal(0, set.Count);
            Assert.False(set.Contains(k2));
            Assert.False(set.Contains(k3));
            Check(set);
        }

        [Fact(DisplayName = "cs12.4-04 Set equal contents: false, no trigger")]
        public void Rule_12_4_04_EqualContentsReturnsFalse() =>
            EqualContentsReturnsFalse(NewSet());

        [Fact(DisplayName = "cs12.4-04 Set equal contents: false, no trigger")]
        public void Rule_12_4_04_SortedSetEqualContentsReturnsFalse() =>
            EqualContentsReturnsFalse(NewSortedSet());

        static void EqualContentsReturnsFalse(IReactiveSet<K> set)
        {
            set.Add(k1);
            set.Add(k2);
            var scheduler = new ManualScheduler();
            try
            {
                var runs = 0;
                new Reactor(scheduler).Add(() =>
                {
                    var unused = set.Values;
                    runs++;
                });
                scheduler.Pump();
                Assert.Equal(1, runs);
                var before = set.Values;
                Assert.False(set.Set([k1p, k2]));
                scheduler.Pump();
                Assert.Equal(1, runs);
                Assert.Same(before, set.Values);
                Assert.Empty(set.Values.Diff(before));
                Assert.Same(k1, Stored(set, k1));
                Check(set);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.4-05 Set keeps the stored instance")]
        public void Rule_12_4_05_SetKeepsTheStoredInstance() =>
            SetKeepsTheStoredInstance(NewSet());

        [Fact(DisplayName = "cs12.4-05 Set keeps the stored instance")]
        public void Rule_12_4_05_SortedSetKeepsTheStoredInstance() =>
            SetKeepsTheStoredInstance(NewSortedSet());

        static void SetKeepsTheStoredInstance(IReactiveSet<K> set)
        {
            set.Add(k1);
            set.Add(k2);
            var before = set.Values;
            Assert.True(set.Set([k1p, k3]));
            Assert.Same(k1, Stored(set, k1));
            Assert.False(set.Contains(k2));
            Assert.True(set.Contains(k3));
            Assert.Equal(2, set.Count);
            AssertSetTags(set.Values.Diff(before), "Removed:2:null", "Added:3:null");
            Check(set);
        }

        [Fact(DisplayName = "cs12.4-06 Set publishes one Version")]
        public void Rule_12_4_06_OneVersionPerSet() =>
            OneVersionPerSet(NewSet());

        [Fact(DisplayName = "cs12.4-06 Set publishes one Version")]
        public void Rule_12_4_06_SortedSetPublishesOneVersion() =>
            OneVersionPerSet(NewSortedSet());

        static void OneVersionPerSet(IReactiveSet<K> set)
        {
            set.Add(k1);
            set.Add(k2);
            var scheduler = new ManualScheduler();
            try
            {
                var pictures = new List<(int Count, bool Has1, bool Has2, bool Has3)>();
                new Reactor(scheduler).Add(() =>
                {
                    pictures.Add(Picture(set));
                });
                scheduler.Pump();
                Assert.Equal([(2, true, true, false)], pictures);
                var before = set.Values;
                Assert.True(set.Set([k2, k3]));
                scheduler.Pump();
                var after = set.Values;
                Assert.NotSame(before, after);
                AssertSetTags(set.Values.Diff(before), "Removed:1:null", "Added:3:null");
                Assert.Equal(2, pictures.Count);
                Assert.Equal((2, false, true, true), pictures[1]);
                Check(set);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.4-07 Set records no read")]
        public void Rule_12_4_07_SetRecordsNoRead() =>
            SetRecordsNoRead(NewSet());

        [Fact(DisplayName = "cs12.4-07 Set records no read")]
        public void Rule_12_4_07_SortedSetRecordsNoRead() =>
            SetRecordsNoRead(NewSortedSet());

        static void SetRecordsNoRead(IReactiveSet<K> set)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var runs = 0;
                new Reactor(scheduler).Add(() =>
                {
                    set.Set([k1, k2]);
                    runs++;
                });
                scheduler.Pump();
                Assert.Equal(1, runs);
                Assert.True(set.Add(k3));
                scheduler.Pump();
                Assert.Equal(1, runs);
                Assert.Equal(3, set.Count);
                Assert.True(set.Contains(k1));
                Assert.True(set.Contains(k2));
                Assert.True(set.Contains(k3));
                Check(set);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.4-08 Set reruns whole-collection once")]
        public void Rule_12_4_08_WholeCollectionRerunsOnce() =>
            WholeCollectionRerunsOnce(NewSet());

        [Fact(DisplayName = "cs12.4-08 Set reruns whole-collection once")]
        public void Rule_12_4_08_SortedSetWholeCollectionRerunsOnce() =>
            WholeCollectionRerunsOnce(NewSortedSet());

        static void WholeCollectionRerunsOnce(IReactiveSet<K> set)
        {
            set.Add(k1);
            set.Add(k2);
            var scheduler = new ManualScheduler();
            try
            {
                var valuesRuns = 0;
                var countRuns = 0;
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
                scheduler.Pump();
                Assert.Equal(1, valuesRuns);
                Assert.Equal(1, countRuns);

                Assert.True(set.Set([k2, k3]));
                scheduler.Pump();
                Assert.Equal(2, valuesRuns);
                Assert.Equal(2, countRuns);

                Assert.False(set.Set([k2, k3]));
                scheduler.Pump();
                Assert.Equal(2, valuesRuns);
                Assert.Equal(2, countRuns);

                Assert.True(set.Set([k1]));
                scheduler.Pump();
                Assert.Equal(3, valuesRuns);
                Assert.Equal(3, countRuns);
                Check(set);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.4-09 Set triggers only add/remove presence")]
        public void Rule_12_4_09_PresenceReadersForAddAndRemove() =>
            PresenceReadersForAddAndRemove(NewSet());

        [Fact(DisplayName = "cs12.4-09 Set triggers only add/remove presence")]
        public void Rule_12_4_09_SortedSetPresenceReaders() =>
            PresenceReadersForAddAndRemove(NewSortedSet());

        static void PresenceReadersForAddAndRemove(IReactiveSet<K> set)
        {
            set.Add(k1);
            set.Add(k2);
            var scheduler = new ManualScheduler();
            try
            {
                var n1 = 0;
                var n2 = 0;
                var n3 = 0;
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
                scheduler.Pump();
                Assert.Equal(1, n1);
                Assert.Equal(1, n2);
                Assert.Equal(1, n3);

                Assert.True(set.Set([k1, k3]));
                scheduler.Pump();
                Assert.Equal(1, n1);
                Assert.Equal(2, n2);
                Assert.Equal(2, n3);
                Check(set);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.4-10 Set null sequence throws")]
        public void Rule_12_4_10_NullSequenceThrows() =>
            NullSequenceThrows(NewSet());

        [Fact(DisplayName = "cs12.4-10 Set null sequence throws")]
        public void Rule_12_4_10_SortedSetNullSequenceThrows() =>
            NullSequenceThrows(NewSortedSet());

        static void NullSequenceThrows(IReactiveSet<K> set)
        {
            set.Add(k1);
            var scheduler = new ManualScheduler();
            try
            {
                var runs = 0;
                new Reactor(scheduler).Add(() =>
                {
                    var unused = set.Values;
                    runs++;
                });
                scheduler.Pump();
                Assert.Equal(1, runs);
                var before = set.Values;
                Assert.Throws<ArgumentNullException>(() => set.Set(null));
                scheduler.Pump();
                Assert.Equal(1, runs);
                Assert.Same(before, set.Values);
                Assert.Equal(1, set.Count);
                Assert.True(set.Contains(k1));
                Assert.Empty(set.Values.Diff(before));
                Check(set);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.4-11 IReactiveSet writes trigger reads")]
        public void Rule_12_4_11_WritesChangeContentsAndTrigger() =>
            WritesChangeContentsAndTrigger(NewSet());

        [Fact(DisplayName = "cs12.4-11 IReactiveSet writes trigger reads")]
        public void Rule_12_4_11_SortedSetWritesChangeContentsAndTrigger() =>
            WritesChangeContentsAndTrigger(NewSortedSet());

        static void WritesChangeContentsAndTrigger(IReactiveSet<K> set)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var valuesRuns = 0;
                var countRuns = 0;
                var n1 = 0;
                var n2 = 0;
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
                scheduler.Pump();
                Assert.Equal(1, valuesRuns);
                Assert.Equal(1, countRuns);
                Assert.Equal(1, n1);
                Assert.Equal(1, n2);

                Assert.True(set.Add(k1));
                scheduler.Pump();
                Assert.Equal(2, valuesRuns);
                Assert.Equal(2, countRuns);
                Assert.Equal(2, n1);
                Assert.Equal(1, n2);
                Assert.Equal(1, set.Count);
                Assert.True(set.Contains(k1));

                Assert.False(set.Add(k1p));
                scheduler.Pump();
                Assert.Equal(2, valuesRuns);
                Assert.Equal(2, countRuns);
                Assert.Equal(2, n1);
                Assert.Equal(1, n2);
                Assert.Same(k1, Stored(set, k1));

                Assert.False(set.Remove(k2));
                scheduler.Pump();
                Assert.Equal(2, valuesRuns);
                Assert.Equal(2, countRuns);
                Assert.Equal(2, n1);
                Assert.Equal(1, n2);

                Assert.True(set.Add(k2));
                scheduler.Pump();
                Assert.Equal(3, valuesRuns);
                Assert.Equal(3, countRuns);
                Assert.Equal(2, n1);
                Assert.Equal(2, n2);

                set.Clear();
                scheduler.Pump();
                Assert.Equal(4, valuesRuns);
                Assert.Equal(4, countRuns);
                Assert.Equal(3, n1);
                Assert.Equal(3, n2);
                Assert.Equal(0, set.Count);
                Assert.False(set.Contains(k1));
                Assert.False(set.Contains(k2));

                Assert.True(set.Set([k1, k2]));
                scheduler.Pump();
                Assert.Equal(5, valuesRuns);
                Assert.Equal(5, countRuns);
                Assert.Equal(4, n1);
                Assert.Equal(4, n2);
                Assert.True(set.Contains(k1));
                Assert.True(set.Contains(k2));

                Assert.False(set.Set([k1, k2]));
                scheduler.Pump();
                Assert.Equal(5, valuesRuns);
                Assert.Equal(5, countRuns);
                Assert.Equal(4, n1);
                Assert.Equal(4, n2);
                Check(set);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.12-03 IReactiveSet Values is a picture")]
        public void Rule_12_12_03_ValuesIsAnImmutablePicture() =>
            ValuesIsAnImmutablePicture(NewSet());

        [Fact(DisplayName = "cs12.12-03 IReactiveSet Values is a picture")]
        public void Rule_12_12_03_SortedSetValuesIsAnImmutablePicture() =>
            ValuesIsAnImmutablePicture(NewSortedSet());

        static void ValuesIsAnImmutablePicture(IReactiveSet<K> set)
        {
            set.Add(k1);
            set.Add(k2);
            var picture = set.Values;
            AssertPicture(picture, k1, k2);
            Assert.False(picture.Contains(k3));

            Assert.True(set.Add(k3));
            Assert.True(set.Remove(k1));
            AssertPicture(picture, k1, k2);
            Assert.False(picture.Contains(k3));
            Assert.Equal(2, set.Count);
            Assert.False(set.Contains(k1));
            Assert.True(set.Contains(k2));
            Assert.True(set.Contains(k3));
            Check(set);
        }

        [Fact(DisplayName = "cs12.13-08 IReactiveSetVersion Diff, null empty")]
        public void Rule_12_13_08_DiffOfTheSameSet() =>
            DiffOfTheSameSet(NewSet());

        [Fact(DisplayName = "cs12.13-08 IReactiveSetVersion Diff, null empty")]
        public void Rule_12_13_08_SortedSetDiffOfTheSameSet() =>
            DiffOfTheSameSet(NewSortedSet());

        static void DiffOfTheSameSet(IReactiveSet<K> set)
        {
            var v0 = set.Values;
            Assert.Empty(v0.Diff(null));
            Assert.True(set.Add(k1));
            Assert.True(set.Add(k2));
            var v1 = set.Values;
            AssertSetTags(v1.Diff(v0), "Added:1:null", "Added:2:null");
            AssertSetTags(v1.Diff(null), "Added:1:null", "Added:2:null");
            Assert.True(set.Remove(k1));
            Assert.True(set.Add(k3));
            var v2 = set.Values;
            AssertSetTags(v2.Diff(v1), "Removed:1:null", "Added:3:null");
            AssertSetTags(v2.Diff(null), "Added:2:null", "Added:3:null");
            set.Clear();
            Assert.Empty(set.Values.Diff(null));
            Check(set);
        }

        [Fact(DisplayName = "cs12.13-09 Diff other collection throws")]
        public void Rule_12_13_09_DiffOfAnotherSetOrKindThrows()
        {
            var first = NewSet();
            var second = NewSet();
            var sorted = NewSortedSet();
            first.Add(k1);
            second.Add(k1);
            sorted.Add(k1);
            IReactiveSetVersion<K> a = first.Values;
            IReactiveSetVersion<K> b = second.Values;
            IReactiveSetVersion<K> c = sorted.Values;
            var ex = Assert.Throws<ReactiveException>(() => a.Diff(b));
            Assert.Equal("Versions can only be compared if they come from the same set.", ex.Message);
            Assert.Throws<ReactiveException>(() => b.Diff(a));
            Assert.Throws<ReactiveException>(() => a.Diff(c));
            Assert.Throws<ReactiveException>(() => c.Diff(a));
            Assert.Equal(1, a.Count);
            Assert.True(a.Contains(k1));
            Assert.Equal(1, b.Count);
            Assert.True(b.Contains(k1));
            Assert.Equal(1, c.Count);
            Assert.True(c.Contains(k1));
        }
    }
}
