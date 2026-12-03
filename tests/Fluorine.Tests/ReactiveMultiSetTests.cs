using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Xunit;

namespace Fluorine
{
    public class ReactiveMultiSetTests
    {
        [Fact]
        public void AddKeepsTheStoredInstanceAndDropsTheKeyWhenTheLastValueLeaves()
        {
            var multi = new ReactiveMultiSet<string, string>(valueEquality: StringComparer.OrdinalIgnoreCase);
            var picture = multi.Entries;
            Assert.True(multi.Add("a", "Ada"));
            Assert.False(multi.Add("a", "ada"));
            Assert.NotSame(picture, multi.Entries);
            Assert.True(multi.Contains("a", "ADA"));
            Assert.True(multi.TryGetValues("a", out var group));
            Assert.Same("Ada", group.Single());
            Assert.Equal(1, multi.Count);
            Assert.Equal(1, multi.KeyCount);
            Assert.Equal(1, multi.Entries.Count);

            Assert.True(multi.Remove("a", "aDa"));
            Assert.False(multi.ContainsKey("a"));
            Assert.False(multi.Remove("a", "Ada"));
            Assert.False(multi.Remove("a"));
            Assert.Equal(0, multi.Count);
            Assert.Equal(0, multi.KeyCount);
        }

        [Fact]
        public void KeysUseTheKeyComparerAndANullKeyIsRejected()
        {
            var multi = new ReactiveMultiSet<string, int>(keyEquality: StringComparer.OrdinalIgnoreCase);
            Assert.True(multi.Add("Ada", 1));
            Assert.True(multi.Add("ada", 2));
            Assert.False(multi.Add("ADA", 1));
            Assert.True(multi.ContainsKey("ADA"));
            Assert.Equal(1, multi.KeyCount);
            Assert.Equal(2, multi.Count);
            Assert.True(multi.TryGetValues("ada", out var group));
            Assert.Equal(new[] { 1, 2 }, group.OrderBy(x => x).ToArray());
            Assert.Throws<ArgumentNullException>(() => multi.Add(null, 1));
            Assert.Throws<ArgumentNullException>(() => multi.ContainsKey(null));
            Assert.Throws<ArgumentNullException>(() => multi.Contains(null, 1));
            Assert.Throws<ArgumentNullException>(() => new ReactiveMultiSet<string, int>((IEnumerable<KeyValuePair<string, int>>)null));
        }

        [Fact]
        public void NullValueIsAMember()
        {
            var multi = new ReactiveMultiSet<string, string>();
            Assert.True(multi.Add("a", null));
            Assert.True(multi.Contains("a", null));
            Assert.False(multi.Add("a", null));
            Assert.True(multi.Remove("a", null));
            Assert.False(multi.ContainsKey("a"));
        }

        [Fact]
        public void ConstructorCollapsesDuplicatesAndDoesNotNeedAScheduler()
        {
            var multi = new ReactiveMultiSet<string, int>(new[]
            {
                new KeyValuePair<string, int>("b", 2),
                new KeyValuePair<string, int>("a", 1),
                new KeyValuePair<string, int>("a", 1)
            });
            Assert.Equal(2, multi.Count);
            Assert.Equal(2, multi.KeyCount);
            Assert.Equal(new[] { "a:1", "b:2" }, Pairs(multi).OrderBy(x => x).ToArray());
        }

        [Fact]
        public void SortedKeysAndValuesEnumerateInComparerOrder()
        {
            var multi = new ReactiveMultiSet<int, string>(keysSorted: true, valuesSorted: true);
            Assert.True(multi.KeysSorted);
            Assert.True(multi.ValuesSorted);
            multi.Add(2, "b");
            multi.Add(1, "c");
            multi.Add(1, "a");
            Assert.Equal(new[] { "1:a", "1:c", "2:b" }, Pairs(multi).ToArray());
        }

        [Fact]
        public void UntouchedGroupKeepsItsPicture()
        {
            var multi = new ReactiveMultiSet<string, int>();
            multi.Add("a", 1);
            Assert.True(multi.TryGetValues("a", out var first));
            multi.Add("b", 2);
            Assert.True(multi.TryGetValues("a", out var again));
            Assert.Same(first, again);
        }

        [Fact]
        public void SetKeepsStoredInstancesAndPublishesOnce()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = new ReactiveMultiSet<string, Id>();
                var kept = new Id(1);
                multi.Add("a", kept);
                multi.Add("b", new Id(2));
                var runs = 0;
                var count = 0;
                new Reactor(scheduler).Add(() =>
                {
                    count = multi.Count;
                    runs++;
                });
                scheduler.Pump();
                Assert.Equal(1, runs);
                Assert.Equal(2, count);

                var picture = multi.Entries;
                Assert.False(multi.Set(new[]
                {
                    new KeyValuePair<string, Id>("a", new Id(1)),
                    new KeyValuePair<string, Id>("b", new Id(2))
                }));
                Assert.Same(picture, multi.Entries);
                Assert.True(multi.TryGetValues("a", out var group));
                Assert.Same(kept, group.Single());
                scheduler.Pump();
                Assert.Equal(1, runs);

                Assert.True(multi.Set(new[]
                {
                    new KeyValuePair<string, Id>("a", kept),
                    new KeyValuePair<string, Id>("a", new Id(3)),
                    new KeyValuePair<string, Id>("c", new Id(4))
                }));
                scheduler.Pump();
                Assert.Equal(2, runs);
                Assert.Equal(3, multi.Count);
                Assert.False(multi.ContainsKey("b"));
                Assert.True(multi.Contains("c", new Id(4)));
                Assert.True(multi.TryGetValues("a", out group));
                Assert.Contains(group, item => ReferenceEquals(item, kept));
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact]
        public void EntriesDiffReportsAnInstanceUpdateInsideTheGroup()
        {
            var multi = new ReactiveMultiSet<string, Id>();
            var first = new Id(1);
            var second = new Id(1);
            multi.Add("k", first);
            var seen = multi.Entries;
            Assert.Same(seen, multi.Entries);
            multi.Remove("k", first);
            multi.Add("k", second);
            var diff = multi.Entries.Diff(seen);
            var change = Assert.Single(diff);
            Assert.Equal(ChangeKind.Updated, change.Kind);
            Assert.Equal("k", change.Key);
            var inner = Assert.Single(change.Value.Diff(change.PreviousValue));
            Assert.Equal(ChangeKind.Updated, inner.Kind);
            Assert.Same(second, inner.Item);
            Assert.Same(first, inner.Previous);
        }

        [Fact]
        public void PicturesFromTwoMultisetsCannotBeDiffed()
        {
            var left = new ReactiveMultiSet<string, int>();
            var right = new ReactiveMultiSet<string, int>();
            left.Add("a", 1);
            right.Add("a", 1);
            var ex = Assert.Throws<ReactiveException>(() => left.Entries.Diff(right.Entries));
            Assert.Equal("Versions can only be compared if they come from the same dictionary.", ex.Message);

            Assert.True(left.TryGetValues("a", out var leftGroup));
            Assert.True(right.TryGetValues("a", out var rightGroup));
            var group = Assert.Throws<ReactiveException>(() => leftGroup.Diff(rightGroup));
            Assert.Equal("Versions can only be compared if they come from the same set.", group.Message);
        }

        [Fact]
        public void ApplyReplaysAPictureAndLeavesTheTargetAloneWhenAStepDoesNotFit()
        {
            var source = new ReactiveMultiSet<string, string>();
            source.Add("a", "Ada");
            source.Add("a", "Bea");
            source.Add("b", "Cy");
            var target = new ReactiveMultiSet<string, string>();
            Assert.True(target.Apply(source.Entries.Diff(null)));
            Assert.Equal(new[] { "a:Ada", "a:Bea", "b:Cy" }, Pairs(target).OrderBy(x => x).ToArray());

            var seen = source.Entries;
            source.Remove("a", "Bea");
            source.Add("c", "Dee");
            Assert.True(target.Apply(source.Entries.Diff(seen)));
            Assert.Equal(Pairs(source).OrderBy(x => x).ToArray(), Pairs(target).OrderBy(x => x).ToArray());

            var before = target.Entries;
            Assert.True(source.TryGetValues("a", out var group));
            var ex = Assert.Throws<ReactiveException>(() => target.Apply(new[]
            {
                new DictChange<string, IReactiveSetVersion<string>>(ChangeKind.Removed, "missing", group, default)
            }));
            Assert.Equal("Apply cannot remove a key that is not in the multiset.", ex.Message);
            Assert.Same(before, target.Entries);
            Assert.Equal(3, target.Count);
        }

        [Fact]
        public void ClearPublishesOnce()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = new ReactiveMultiSet<int, int>(new[]
                {
                    new KeyValuePair<int, int>(1, 1),
                    new KeyValuePair<int, int>(1, 2)
                });
                var runs = 0;
                new Reactor(scheduler).Add(() =>
                {
                    var _ = multi.Entries;
                    runs++;
                });
                scheduler.Pump();
                Assert.Equal(1, runs);
                multi.Clear();
                scheduler.Pump();
                Assert.Equal(2, runs);
                Assert.Equal(0, multi.Count);
                var empty = multi.Entries;
                multi.Clear();
                scheduler.Pump();
                Assert.Equal(2, runs);
                Assert.Same(empty, multi.Entries);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact]
        public void PresenceFollowsTheKeyAndTheGroupFollowsEveryValue()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = new ReactiveMultiSet<string, int>();
                var presenceRuns = 0;
                var groupRuns = 0;
                var present = false;
                var count = 0;
                new Reactor(scheduler).Add(() =>
                {
                    present = multi.ContainsKey("a");
                    presenceRuns++;
                });
                new Reactor(scheduler).Add(() =>
                {
                    count = multi.TryGetValues("a", out var group) ? group.Count : 0;
                    groupRuns++;
                });
                scheduler.Pump();
                Assert.Equal(1, presenceRuns);
                Assert.Equal(1, groupRuns);

                multi.Add("b", 1);
                scheduler.Pump();
                Assert.Equal(1, presenceRuns);
                Assert.Equal(1, groupRuns);

                multi.Add("a", 1);
                scheduler.Pump();
                Assert.Equal(2, presenceRuns);
                Assert.Equal(2, groupRuns);
                Assert.True(present);
                Assert.Equal(1, count);

                multi.Add("a", 2);
                scheduler.Pump();
                Assert.Equal(2, presenceRuns);
                Assert.Equal(3, groupRuns);
                Assert.Equal(2, count);

                multi.Remove("a", 2);
                scheduler.Pump();
                Assert.Equal(2, presenceRuns);
                Assert.Equal(4, groupRuns);

                multi.Remove("a");
                scheduler.Pump();
                Assert.Equal(3, presenceRuns);
                Assert.Equal(5, groupRuns);
                Assert.False(present);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact]
        public void AddRecordsNoRead()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var multi = new ReactiveMultiSet<string, int>();
                var runs = 0;
                new Reactor(scheduler).Add(() =>
                {
                    multi.Add("a", 1);
                    runs++;
                });
                scheduler.Pump();
                Assert.Equal(1, runs);
                Assert.Equal(1, multi.Count);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact]
        public void ConcurrentAddsKeepEveryValue()
        {
            var multi = new ReactiveMultiSet<int, int>();
            const int n = 400;
            var first = new Thread(() =>
            {
                for (var i = 0; i < n; i++)
                    multi.Add(i, 1);
            });
            var second = new Thread(() =>
            {
                for (var i = 0; i < n; i++)
                    multi.Add(i, 2);
            });
            first.Start();
            second.Start();
            first.Join();
            second.Join();
            Assert.Equal(n, multi.KeyCount);
            Assert.Equal(n * 2, multi.Count);
            for (var i = 0; i < n; i++)
            {
                Assert.True(multi.Contains(i, 1));
                Assert.True(multi.Contains(i, 2));
            }
        }

        static IEnumerable<string> Pairs(ReactiveMultiSet<string, string> multi)
        {
            return multi.Select(pair => pair.Key + ":" + pair.Value);
        }

        static IEnumerable<string> Pairs(ReactiveMultiSet<string, int> multi)
        {
            return multi.Select(pair => pair.Key + ":" + pair.Value);
        }

        static IEnumerable<string> Pairs(ReactiveMultiSet<int, string> multi)
        {
            return multi.Select(pair => pair.Key + ":" + pair.Value);
        }

        sealed class Id
        {
            public readonly int Value;

            public Id(int value)
            {
                Value = value;
            }

            public override bool Equals(object obj) => obj is Id other && other.Value == Value;

            public override int GetHashCode() => Value;
        }
    }
}
