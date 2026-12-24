using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Xunit;

namespace Fluorine;

/// <summary>
/// Heap ordering, weak-queue reachability and register equality for the allocation work
/// on <c>Register</c> and <c>Scheduler</c>.
/// </summary>
public class CoreAllocTests : AcceptanceTest
{
    sealed class Clock : IDisposable
    {
        long _now;

        public Clock(long now)
        {
            _now = now;
            Scheduler.TestNow = () => Volatile.Read(ref _now);
        }

        public long Now
        {
            get => Volatile.Read(ref _now);
            set => Volatile.Write(ref _now, value);
        }

        public void Dispose() => Scheduler.TestNow = null;
    }

    [Fact(DisplayName = "Heap runs actions by due time, then by queue order")]
    public void ActionsRunByDueThenQueueOrder()
    {
        using var clock = new Clock(1_000);
        var scheduler = new ManualScheduler();
        try
        {
            var rng = new Random(1234);
            const int n = 200;
            var delay = new int[n];
            var ran = new List<int>();
            for (int i = 0; i < n; i++)
            {
                int id = i;
                delay[i] = rng.Next(0, 40);
                scheduler.Queue(TimeSpan.FromMilliseconds(delay[i]), () => ran.Add(id));
            }

            clock.Now = 1_000 + 40;
            scheduler.Pump();
            var expected = Enumerable.Range(0, n).OrderBy(i => delay[i]).ThenBy(i => i).ToArray();
            Assert.Equal(expected, ran);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "Heap keeps earliest due, then sequence, across moves and removals")]
    public void ReactionHeapMatchesEarliestDueThenSequence()
    {
        using var clock = new Clock(10_000);
        var scheduler = new ManualScheduler();
        try
        {
            const int n = 64;
            var reactor = new Reactor(scheduler);
            var ran = new List<int>();
            var reactions = new Reaction[n];
            for (int i = 0; i < n; i++)
            {
                int id = i;
                reactions[i] = reactor.Add(() => ran.Add(id));
            }

            scheduler.Pump();
            ran.Clear();

            var rng = new Random(7);
            var due = new long[n];
            var seq = new long[n];
            var queued = new bool[n];
            long nextSeq = 0;
            long now = clock.Now;

            void Trigger(int id, int delayMs)
            {
                long at = now + delayMs;
                reactions[id].Trigger(TimeSpan.FromMilliseconds(delayMs));
                if (!queued[id])
                {
                    queued[id] = true;
                    seq[id] = ++nextSeq;
                    due[id] = at;
                }
                else
                {
                    due[id] = Math.Min(due[id], at);
                }
            }

            for (int i = 0; i < n; i++)
                Trigger(i, rng.Next(0, 30));
            for (int i = 0; i < n; i += 2)
                Trigger(i, rng.Next(0, 30));
            for (int i = 0; i < n; i += 3)
            {
                scheduler.Requeue(reactions[i], TimingChange.Unschedule);
                queued[i] = false;
            }

            for (int i = 0; i < n; i += 3)
                Trigger(i, rng.Next(0, 30));

            var seen = new HashSet<int>();
            for (int i = 0; i < n; i++)
            {
                int index = reactions[i].HeapIndex;
                if (queued[i])
                {
                    Assert.InRange(index, 0, n - 1);
                    Assert.True(seen.Add(index), "two reactions share a heap slot");
                }
                else
                {
                    Assert.Equal(-1, index);
                }
            }

            clock.Now = now + 3;
            scheduler.Pump();
            var expectedNow = Enumerable.Range(0, n)
                .Where(i => queued[i] && due[i] <= clock.Now)
                .OrderBy(i => due[i])
                .ThenBy(i => seq[i])
                .ToArray();
            Assert.Equal(expectedNow, ran);

            clock.Now = now + 100;
            scheduler.Pump();
            var expected = Enumerable.Range(0, n)
                .Where(i => queued[i])
                .OrderBy(i => due[i])
                .ThenBy(i => seq[i])
                .ToArray();
            Assert.Equal(expected, ran);
            foreach (var reaction in reactions)
                Assert.Equal(-1, reaction.HeapIndex);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "A later trigger does not postpone, and a reaction runs once")]
    public void EarliestTriggerWinsAndRunsOnce()
    {
        using var clock = new Clock(10_000);
        var scheduler = new ManualScheduler();
        try
        {
            int runs = 0;
            var reaction = new Reactor(scheduler).Add(() => runs++);
            scheduler.Pump();
            Assert.Equal(1, runs);

            reaction.Trigger(TimeSpan.FromMilliseconds(50));
            reaction.Trigger(TimeSpan.FromMilliseconds(10));
            reaction.Trigger(TimeSpan.FromMilliseconds(80));
            clock.Now = 10_009;
            scheduler.Pump();
            Assert.Equal(1, runs);
            clock.Now = 10_010;
            scheduler.Pump();
            Assert.Equal(2, runs);
            clock.Now = 20_000;
            scheduler.Pump();
            Assert.Equal(2, runs);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "Suspend moves a queued reaction later without duplicating it")]
    public void SuspendMovesDueLater()
    {
        using var clock = new Clock(10_000);
        var scheduler = new ManualScheduler();
        try
        {
            var ran = new List<int>();
            var reactor = new Reactor(scheduler);
            var first = reactor.Add(() => ran.Add(0));
            var second = reactor.Add(() => ran.Add(1));
            scheduler.Pump();
            ran.Clear();

            first.Trigger(TimeSpan.FromMilliseconds(10));
            second.Trigger(TimeSpan.FromMilliseconds(20));
            first.Suspend(TimeSpan.FromMilliseconds(30));
            clock.Now = 10_025;
            scheduler.Pump();
            Assert.Equal(new[] { 1 }, ran);
            clock.Now = 10_030;
            scheduler.Pump();
            Assert.Equal(new[] { 1, 0 }, ran);
            clock.Now = 20_000;
            scheduler.Pump();
            Assert.Equal(new[] { 1, 0 }, ran);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "An unchanged queue does not wake the scheduler")]
    public void UnchangedQueueDoesNotNotify()
    {
        using var clock = new Clock(10_000);
        var scheduler = new ManualScheduler();
        try
        {
            var reaction = new Reactor(scheduler).Add(() => { });
            scheduler.Pump();
            int before = scheduler.ScheduleCalls;

            // Not queued: remembering a suspension does not touch the queue.
            reaction.Suspend(TimeSpan.FromSeconds(5));
            Assert.Equal(before, scheduler.ScheduleCalls);

            // That suspension still holds until 15_000, so the run is queued then, once.
            reaction.Trigger(TimeSpan.FromSeconds(1));
            Assert.Equal(15_000, reaction.Due);
            Assert.Equal(before + 1, scheduler.ScheduleCalls);

            // A later start does not move that due time.
            reaction.Trigger(TimeSpan.FromSeconds(10));
            Assert.Equal(15_000, reaction.Due);
            Assert.Equal(before + 1, scheduler.ScheduleCalls);

            // A shorter suspension does not move it either.
            reaction.Suspend(TimeSpan.FromSeconds(1));
            Assert.Equal(15_000, reaction.Due);
            Assert.Equal(before + 1, scheduler.ScheduleCalls);

            // Extending the suspension moves the due time. The item stays at the head, and the
            // scheduler is still told: a waiter may be armed for the old time.
            reaction.Suspend(TimeSpan.FromSeconds(8));
            Assert.Equal(18_000, reaction.Due);
            Assert.Equal(before + 2, scheduler.ScheduleCalls);

            // Starting now is still earlier than the suspension.
            reaction.Trigger();
            Assert.Equal(18_000, reaction.Due);
            Assert.Equal(before + 2, scheduler.ScheduleCalls);

            scheduler.Requeue(reaction, TimingChange.Unschedule);
            Assert.Equal(before + 3, scheduler.ScheduleCalls);
            Assert.Equal(-1, reaction.HeapIndex);
            scheduler.Requeue(reaction, TimingChange.Unschedule);
            Assert.Equal(before + 3, scheduler.ScheduleCalls);

            // Unschedule cleared the suspension, so an earlier trigger now moves the due time.
            reaction.Trigger(TimeSpan.FromSeconds(5));
            Assert.Equal(15_000, reaction.Due);
            Assert.Equal(before + 4, scheduler.ScheduleCalls);
            reaction.Trigger(TimeSpan.FromSeconds(1));
            Assert.Equal(11_000, reaction.Due);
            Assert.Equal(before + 5, scheduler.ScheduleCalls);
            reaction.Trigger(TimeSpan.FromSeconds(10));
            Assert.Equal(11_000, reaction.Due);
            Assert.Equal(before + 5, scheduler.ScheduleCalls);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "Immediate runs before an item already due, by due time")]
    public void ImmediatePreemptsAnItemDueNow()
    {
        using var clock = new Clock(10_000);
        var scheduler = new ManualScheduler();
        try
        {
            var ran = new List<string>();
            var reaction = new Reactor(scheduler).Add(() => ran.Add("reaction"));
            scheduler.Pump();
            ran.Clear();

            scheduler.Queue(() => ran.Add("action"));
            scheduler.Requeue(reaction, TimingChange.Immediate);
            scheduler.Pump();
            Assert.Equal(new[] { "reaction", "action" }, ran);
            Assert.Equal(-1, reaction.HeapIndex);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "Shutdown drops queued items and clears their heap slots")]
    public void ShutdownClearsHeapSlots()
    {
        using var clock = new Clock(10_000);
        var scheduler = new ManualScheduler();
        var reaction = new Reactor(scheduler).Add(() => { });
        scheduler.Pump();
        reaction.Trigger(TimeSpan.FromHours(1));
        Assert.True(reaction.HeapIndex >= 0);
        scheduler.Shutdown();
        Assert.Equal(-1, reaction.HeapIndex);
    }

    [Fact(DisplayName = "A weak reaction is queued through its cached node")]
    public void WeakReactionReusesCachedNode()
    {
        using var clock = new Clock(10_000);
        var scheduler = new ManualScheduler();
        try
        {
            int runs = 0;
            var reactor = new Reactor(scheduler, keepAlive: false);
            var reaction = reactor.Add(() => runs++);
            scheduler.Pump();
            Assert.Equal(1, runs);

            reaction.Trigger(TimeSpan.FromMilliseconds(50));
            var entry = reaction._weakEntry;
            Assert.NotNull(entry);
            Assert.True(entry.HeapIndex >= 0);
            Assert.Equal(-1, reaction.HeapIndex);

            reaction.Trigger(TimeSpan.FromMilliseconds(10));
            Assert.Same(entry, reaction._weakEntry);
            Assert.True(entry.HeapIndex >= 0);
            Assert.Equal(-1, reaction.HeapIndex);

            clock.Now = 10_010;
            scheduler.Pump();
            Assert.Equal(2, runs);
            Assert.Equal(-1, entry.HeapIndex);
            Assert.Equal(-1, reaction.HeapIndex);

            reaction.Trigger(TimeSpan.FromMilliseconds(5));
            Assert.Same(entry, reaction._weakEntry);
            clock.Now = 20_000;
            scheduler.Pump();
            Assert.Equal(3, runs);
            GC.KeepAlive(reactor);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [DebugOnlyFact(DisplayName = "s12.13 Rescheduling a weak run does not keep the reactor alive")]
    public void RescheduledWeakRunDoesNotKeepReactorAlive()
    {
        var scheduler = new ManualScheduler();
        try
        {
            var weak = QueueRescheduledWeak(scheduler);
            GcHelper.Collect();
            Assert.False(weak.IsAlive);
            scheduler.Pump();
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference QueueRescheduledWeak(ManualScheduler scheduler)
    {
        var reactor = new Reactor(scheduler, keepAlive: false);
        var reaction = reactor.Add(() => { });
        scheduler.Pump();
        reaction.Trigger(TimeSpan.FromHours(2));
        reaction.Trigger(TimeSpan.FromHours(1));
        reaction.Suspend(TimeSpan.FromMinutes(30));
        return new WeakReference(reactor);
    }

    [DebugOnlyFact(DisplayName = "A cleared queue does not keep a queued action alive")]
    public void ClearedQueueDoesNotKeepActionAlive()
    {
        var scheduler = new ManualScheduler();
        try
        {
            var weak = QueueCapturedAction(scheduler);
            scheduler.Shutdown();
            GcHelper.Collect();
            Assert.False(weak.IsAlive);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference QueueCapturedAction(ManualScheduler scheduler)
    {
        var payload = new object();
        scheduler.Queue(() => GC.KeepAlive(payload));
        return new WeakReference(payload);
    }

    [Fact(DisplayName = "cs1.16 Equality follows object.Equals, including IEquatable structs")]
    public void EqualityFollowsObjectEquals()
    {
        AssertWrite(1, 1);
        AssertWrite(1, 2);
        AssertWrite(0, -1);
        AssertWrite(Color.Red, Color.Red);
        AssertWrite(Color.Red, Color.Blue);
        AssertWrite(Wide.Min, Wide.Min);
        AssertWrite(Wide.Min, Wide.Max);
        AssertWrite(1.0m, 1.00m);
        AssertWrite(1.0m, 2m);
        AssertWrite(Guid.Empty, Guid.Empty);
        var guid = new Guid(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11);
        AssertWrite(guid, guid);
        AssertWrite(guid, Guid.Empty);
        var utc = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        AssertWrite(utc, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Local));
        AssertWrite(utc, utc.AddTicks(1));
        AssertWrite(TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(60));
        AssertWrite(TimeSpan.Zero, TimeSpan.FromMilliseconds(1));
        var offset = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        AssertWrite(offset, offset);
        AssertWrite(offset, new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.FromHours(1)));
        AssertWrite(double.NaN, double.NaN);
        AssertWrite(0d, double.NaN);
        AssertWrite(0d, -0d);
        AssertWrite(float.NaN, float.NaN);
        AssertWrite("a", "a");
        AssertWrite("a", "b");
        AssertWrite<string>(null, null);
        AssertWrite<string>(null, "a");
        AssertWrite<int?>(1, 1);
        AssertWrite<int?>(1, null);
        AssertWrite<int?>(null, null);
        AssertWrite(new Pair(1, 2), new Pair(1, 2));
        AssertWrite(new Pair(1, 2), new Pair(1, 3));

        var scheduler = new ManualScheduler();
        try
        {
            var reg = new Register<Divergent>(new Divergent(1));
            int runs = 0;
            new Reactor(scheduler).Add(() =>
            {
                _ = reg.Value;
                runs++;
            });
            scheduler.Pump();
            Assert.Equal(1, runs);

            // IEquatable<Divergent> reports every value equal. object.Equals does not.
            Assert.True(EqualityComparer<Divergent>.Default.Equals(new Divergent(1), new Divergent(2)));
            Assert.False(object.Equals(new Divergent(1), new Divergent(2)));
            reg.Value = new Divergent(1);
            scheduler.Pump();
            Assert.Equal(1, runs);
            reg.Value = new Divergent(2);
            scheduler.Pump();
            Assert.Equal(2, runs);
            Assert.Equal(2, reg.Value.Value);

            var thrown = new Register<BoomEquals>(new BoomEquals(7));
            var error = Assert.Throws<InvalidOperationException>(() => thrown.Value = new BoomEquals(8));
            Assert.Equal("obj", error.Message);
            Assert.Equal(7, thrown.Value.Id);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    static void AssertWrite<T>(T stored, T next)
    {
        var reg = new Register<T>(stored);
        bool changed = reg.SetValue(next);
        Assert.Equal(!object.Equals(stored, next), changed);
        object expect = object.Equals(stored, next) ? stored : next;
        Assert.True(object.Equals(expect, reg.Value));
    }

#if NETCOREAPP
    [Fact(DisplayName = "A1 A plain write with no listeners allocates nothing")]
    public void PlainWriteAllocatesNothing()
    {
        AssertWritesAllocateNothing(1, 2);
        AssertWritesAllocateNothing(Color.Red, Color.Blue);
        AssertWritesAllocateNothing(Wide.Min, Wide.Max);
        AssertWritesAllocateNothing(1.0m, 1.00m);
        AssertWritesAllocateNothing(1.0m, 2m);
        AssertWritesAllocateNothing(Guid.Empty, new Guid(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11));
        var utc = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        AssertWritesAllocateNothing(utc, utc.AddTicks(1));
        AssertWritesAllocateNothing(TimeSpan.Zero, TimeSpan.FromMilliseconds(1));
        var offset = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        AssertWritesAllocateNothing(offset, offset.AddMinutes(1));
        AssertWritesAllocateNothing(0d, double.NaN);
        AssertWritesAllocateNothing(0f, float.NaN);
        AssertWritesAllocateNothing("a", "b");
    }

    static void AssertWritesAllocateNothing<T>(T a, T b)
    {
        var reg = new Register<T>(a);
        for (int i = 0; i < 20; i++)
        {
            reg.Value = b;
            reg.Value = a;
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
        {
            reg.Value = b;
            reg.Value = b;
            reg.Value = a;
            reg.Value = a;
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact(DisplayName = "T-B1 B2 Listener fan-out allocates nothing once the heap fits")]
    public void ListenerFanOutAllocatesNothing()
    {
        var scheduler = new ManualScheduler();
        try
        {
            var reactor = new Reactor(scheduler);
            var reg = new Register<int>(0);
            const int listeners = 32;
            for (int i = 0; i < listeners; i++)
                reactor.Add(() => { _ = reg.Value; });
            scheduler.Pump();

            reg.Value = 1;
            scheduler.Pump();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 40; i++)
            {
                reg.Value = i + 2;
                scheduler.Pump();
            }

            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

            reg.Value = reg.Value;
            long equalBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 40; i++)
                reg.Value = reg.Value;
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - equalBefore);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }

    [Fact(DisplayName = "Requeue of a weak reaction allocates nothing after the node exists")]
    public void WeakRequeueAllocatesNothing()
    {
        var scheduler = new ManualScheduler();
        try
        {
            var reactor = new Reactor(scheduler, keepAlive: false);
            var reaction = reactor.Add(() => { });
            scheduler.Pump();
            reaction.Trigger();
            scheduler.Pump();

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 40; i++)
            {
                reaction.Trigger();
                scheduler.Pump();
            }

            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            GC.KeepAlive(reactor);
        }
        finally
        {
            scheduler.Shutdown();
        }
    }
#endif

    enum Color : byte
    {
        Red = 1,
        Blue = 2
    }

    enum Wide : long
    {
        Min = long.MinValue,
        Max = long.MaxValue
    }

    readonly struct Pair(int a, int b)
    {
        public int A { get; } = a;
        public int B { get; } = b;
        public override bool Equals(object obj) => obj is Pair other && other.A == A && other.B == B;
        public override int GetHashCode() => A * 31 + B;
    }

    readonly struct Divergent(int value) : IEquatable<Divergent>
    {
        public int Value { get; } = value;
        public bool Equals(Divergent other) => true;
        public override bool Equals(object obj) => obj is Divergent other && other.Value == Value;
        public override int GetHashCode() => Value;
    }

    readonly struct BoomEquals(int id) : IEquatable<BoomEquals>
    {
        public int Id { get; } = id;
        public bool Equals(BoomEquals other) => true;
        public override bool Equals(object obj) => throw new InvalidOperationException("obj");
        public override int GetHashCode() => Id;
    }
}
