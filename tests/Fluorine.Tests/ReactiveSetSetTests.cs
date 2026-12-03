using System;
using System.Collections.Generic;
using Xunit;

namespace Fluorine
{
    public class ReactiveSetSetTests : CollectionAcceptanceTest
    {
        [Fact(DisplayName = "cs12.4-03 Set makes contents, drops duplicates")]
        public void Rule_12_4_03_SetMakesTheContents() =>
            SetMakesTheContents(new HashSetOps());

        [Fact(DisplayName = "cs12.4-03 Set makes contents, drops duplicates")]
        public void Rule_12_4_03_SortedSetMakesTheContents() =>
            SetMakesTheContents(new SortedSetOps());

        static void SetMakesTheContents(ISetOps set)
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
            set.Check();
        }

        [Fact(DisplayName = "cs12.4-04 Set equal contents: false, no trigger")]
        public void Rule_12_4_04_EqualContentsReturnsFalse() =>
            EqualContentsReturnsFalse(new HashSetOps());

        [Fact(DisplayName = "cs12.4-04 Set equal contents: false, no trigger")]
        public void Rule_12_4_04_SortedSetEqualContentsReturnsFalse() =>
            EqualContentsReturnsFalse(new SortedSetOps());

        static void EqualContentsReturnsFalse(ISetOps set)
        {
            set.Add(k1);
            set.Add(k2);
            var scheduler = new ManualScheduler();
            try
            {
                var runs = 0;
                new Reactor(scheduler).Add(() =>
                {
                    set.ReadValues();
                    runs++;
                });
                scheduler.Pump();
                Assert.Equal(1, runs);
                var before = set.Snapshot();
                Assert.False(set.Set([k1p, k2]));
                scheduler.Pump();
                Assert.Equal(1, runs);
                Assert.Same(before, set.Snapshot());
                Assert.Empty(set.Diff(before));
                Assert.Same(k1, set.Stored(k1));
                set.Check();
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.4-05 Set keeps the stored instance")]
        public void Rule_12_4_05_SetKeepsTheStoredInstance() =>
            SetKeepsTheStoredInstance(new HashSetOps());

        [Fact(DisplayName = "cs12.4-05 Set keeps the stored instance")]
        public void Rule_12_4_05_SortedSetKeepsTheStoredInstance() =>
            SetKeepsTheStoredInstance(new SortedSetOps());

        static void SetKeepsTheStoredInstance(ISetOps set)
        {
            set.Add(k1);
            set.Add(k2);
            var before = set.Snapshot();
            Assert.True(set.Set([k1p, k3]));
            Assert.Same(k1, set.Stored(k1));
            Assert.False(set.Contains(k2));
            Assert.True(set.Contains(k3));
            Assert.Equal(2, set.Count);
            AssertSetTags(set.Diff(before), "Removed:2:null", "Added:3:null");
            set.Check();
        }

        [Fact(DisplayName = "cs12.4-06 Set publishes one Version")]
        public void Rule_12_4_06_OneVersionPerSet() =>
            OneVersionPerSet(new HashSetOps());

        [Fact(DisplayName = "cs12.4-06 Set publishes one Version")]
        public void Rule_12_4_06_SortedSetPublishesOneVersion() =>
            OneVersionPerSet(new SortedSetOps());

        static void OneVersionPerSet(ISetOps set)
        {
            set.Add(k1);
            set.Add(k2);
            var scheduler = new ManualScheduler();
            try
            {
                var pictures = new List<(int Count, bool Has1, bool Has2, bool Has3)>();
                new Reactor(scheduler).Add(() =>
                {
                    pictures.Add(set.Picture());
                });
                scheduler.Pump();
                Assert.Equal([(2, true, true, false)], pictures);
                var before = set.Snapshot();
                Assert.True(set.Set([k2, k3]));
                scheduler.Pump();
                var after = set.Snapshot();
                Assert.NotSame(before, after);
                AssertSetTags(set.Diff(before), "Removed:1:null", "Added:3:null");
                Assert.Equal(2, pictures.Count);
                Assert.Equal((2, false, true, true), pictures[1]);
                set.Check();
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.4-07 Set records no read")]
        public void Rule_12_4_07_SetRecordsNoRead() =>
            SetRecordsNoRead(new HashSetOps());

        [Fact(DisplayName = "cs12.4-07 Set records no read")]
        public void Rule_12_4_07_SortedSetRecordsNoRead() =>
            SetRecordsNoRead(new SortedSetOps());

        static void SetRecordsNoRead(ISetOps set)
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
                set.Check();
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.4-08 Set reruns whole-collection once")]
        public void Rule_12_4_08_WholeCollectionRerunsOnce() =>
            WholeCollectionRerunsOnce(new HashSetOps());

        [Fact(DisplayName = "cs12.4-08 Set reruns whole-collection once")]
        public void Rule_12_4_08_SortedSetWholeCollectionRerunsOnce() =>
            WholeCollectionRerunsOnce(new SortedSetOps());

        static void WholeCollectionRerunsOnce(ISetOps set)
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
                    set.ReadValues();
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
                set.Check();
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.4-09 Set triggers only add/remove presence")]
        public void Rule_12_4_09_PresenceReadersForAddAndRemove() =>
            PresenceReadersForAddAndRemove(new HashSetOps());

        [Fact(DisplayName = "cs12.4-09 Set triggers only add/remove presence")]
        public void Rule_12_4_09_SortedSetPresenceReaders() =>
            PresenceReadersForAddAndRemove(new SortedSetOps());

        static void PresenceReadersForAddAndRemove(ISetOps set)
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
                set.Check();
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.4-10 Set null sequence throws")]
        public void Rule_12_4_10_NullSequenceThrows() =>
            NullSequenceThrows(new HashSetOps());

        [Fact(DisplayName = "cs12.4-10 Set null sequence throws")]
        public void Rule_12_4_10_SortedSetNullSequenceThrows() =>
            NullSequenceThrows(new SortedSetOps());

        static void NullSequenceThrows(ISetOps set)
        {
            set.Add(k1);
            var scheduler = new ManualScheduler();
            try
            {
                var runs = 0;
                new Reactor(scheduler).Add(() =>
                {
                    set.ReadValues();
                    runs++;
                });
                scheduler.Pump();
                Assert.Equal(1, runs);
                var before = set.Snapshot();
                Assert.Throws<ArgumentNullException>(() => set.Set(null));
                scheduler.Pump();
                Assert.Equal(1, runs);
                Assert.Same(before, set.Snapshot());
                Assert.Equal(1, set.Count);
                Assert.True(set.Contains(k1));
                Assert.Empty(set.Diff(before));
                set.Check();
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        interface ISetOps
        {
            bool Add(K item);
            bool Set(IEnumerable<K> items);
            bool Contains(K item);
            int Count { get; }
            object Snapshot();
            void ReadValues();
            (int Count, bool Has1, bool Has2, bool Has3) Picture();
            SetChange<K>[] Diff(object previous);
            K Stored(K key);
            void Check();
        }

        sealed class HashSetOps : ISetOps
        {
            readonly ReactiveSet<K> _set = new();

            public bool Add(K item) => _set.Add(item);
            public bool Set(IEnumerable<K> items) => _set.Set(items);
            public bool Contains(K item) => _set.Contains(item);
            public int Count => _set.Count;
            public object Snapshot() => _set.Values;
            public void ReadValues() => _set.Values.ToString();

            public (int Count, bool Has1, bool Has2, bool Has3) Picture()
            {
                var values = _set.Values;
                return (values.Count, values.Contains(k1), values.Contains(k2), values.Contains(k3));
            }

            public SetChange<K>[] Diff(object previous) =>
                _set.Values.Diff((ReactiveSet<K>.Version)previous);

            public K Stored(K key)
            {
                foreach (var item in _set)
                {
                    if (_set.Comparer.Equals(item, key))
                        return item;
                }

                throw new InvalidOperationException("element not present");
            }

            public void Check()
            {
            }
        }

        sealed class SortedSetOps : ISetOps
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

            readonly ReactiveSortedSet<K> _set = new(ById);

            public bool Add(K item) => _set.Add(item);
            public bool Set(IEnumerable<K> items) => _set.Set(items);
            public bool Contains(K item) => _set.Contains(item);
            public int Count => _set.Count;
            public object Snapshot() => _set.Values;
            public void ReadValues() => _set.Values.ToString();

            public (int Count, bool Has1, bool Has2, bool Has3) Picture()
            {
                var values = _set.Values;
                return (values.Count, values.Contains(k1), values.Contains(k2), values.Contains(k3));
            }

            public SetChange<K>[] Diff(object previous) =>
                _set.Values.Diff((ReactiveSortedSet<K>.Version)previous);

            public K Stored(K key)
            {
                foreach (var item in _set)
                {
                    if (ById.Compare(item, key) == 0)
                        return item;
                }

                throw new InvalidOperationException("element not present");
            }

            public void Check() => _set.CheckInvariants();
        }
    }
}
