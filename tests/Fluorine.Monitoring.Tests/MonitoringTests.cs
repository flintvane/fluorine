using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading;
using Fluorine.Generators;
using Fluorine.Monitoring.Protocol;
using Google.Protobuf;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Fluorine.Monitoring.Tests;

[CollectionDefinition("Monitoring", DisableParallelization = true)]
public class MonitoringCollection { }

[Collection("Monitoring")]
public class MonitoringTests : IDisposable
{
    public MonitoringTests()
    {
        Reactive.Monitor = null;
    }

    public void Dispose()
    {
        FluorineMonitor.Stop();
        Reactive.Monitor = null;
    }

    static List<Envelope> ReadAllEnvelopes(Stream stream)
    {
        var list = new List<Envelope>();
        stream.Position = 0;
        while (stream.Position < stream.Length)
        {
            var env = Envelope.Parser.ParseDelimitedFrom(stream);
            if (env == null) break;
            list.Add(env);
        }
        return list;
    }

    [Fact]
    public void StreamRoundTrip_CapturesFullLifecycleAndTriggerSequence()
    {
        using var ms = new MemoryStream();
        using var mon = FluorineMonitor.StartStream(ms, new MonitorOptions
        {
            Categories = MonitorCategory.Default
        });

        var scheduler = ThreadScheduler.CreateNew("mon-test-1");
        try
        {
            var reg = new Register<int>(1) { Name = "counter" };
            var observed = new List<int>();
            using var ran = new CountdownEvent(1);
            using var ran2 = new CountdownEvent(1);

            var reactor = new Reactor(scheduler) { Name = "main-reactor" };
            var rx = reactor.Add("watch-counter", () =>
            {
                observed.Add(reg.Value);
                if (observed.Count == 1) ran.Signal();
                else if (observed.Count == 2) ran2.Signal();
            });

            Assert.True(ran.Wait(5000));
            reg.Value = 42;
            Assert.True(ran2.Wait(5000));

            reactor.Dispose();
        }
        finally
        {
            scheduler.Shutdown();
            scheduler.WaitUntilFinished();
        }

        FluorineMonitor.Stop();
        var events = ReadAllEnvelopes(ms);

        Assert.Equal(Envelope.EventOneofCase.Hello, events[0].EventCase);
        Assert.Equal("csharp", events[0].Hello.Platform);
        Assert.Equal(Envelope.EventOneofCase.SessionEnd, events[^1].EventCase);

        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.SchedulerCreated && e.SchedulerCreated.Name == "mon-test-1" && e.SchedulerCreated.TypeName == "ThreadScheduler");
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.ReactorCreated && e.ReactorCreated.KeepAlive);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.RegisterCreated && e.RegisterCreated.Kind == RegisterKind.Value);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.RegisterNamed && e.RegisterNamed.Name == "counter");
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.ReactionCreated && e.ReactionCreated.Name == "watch-counter");
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.ReactionQueued && e.ReactionQueued.Cause == QueueCause.Initial);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.DependencyAdded);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.RegisterWritten && e.RegisterWritten.Changed);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.RegisterTriggered && e.RegisterTriggered.ListenerCount == 1);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.ReactionQueued && e.ReactionQueued.Cause == QueueCause.Register);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.SchedulerTurnStarted);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.SchedulerTurnFinished);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.ReactionStarted && e.ReactionStarted.Run == 2);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.ReactionFinished && e.ReactionFinished.Run == 2 && !e.ReactionFinished.Threw);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.ReactorDisposed);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.SchedulerShutdown && e.SchedulerShutdown.Phase == Protocol.SchedulerShutdown.Types.Phase.Finished);

        // Verify strictly increasing sequence numbers for body events (after Hello).
        ulong prevSeq = 0;
        for (var i = 1; i < events.Count; i++)
        {
            Assert.True(events[i].Sequence > prevSeq, $"Sequence did not increase at index {i}");
            prevSeq = events[i].Sequence;
        }
    }

    [Fact]
    public void CategoryFiltering_DefaultOmitsReadsEqualWritesAndValues()
    {
        using var mon = FluorineMonitor.StartRecording(new MonitorOptions
        {
            Categories = MonitorCategory.Default
        });

        var scheduler = ThreadScheduler.CreateNew("mon-cat-default");
        try
        {
            var reg = new Register<string>("hello");
            using var done = new ManualResetEventSlim(false);
            var reactor = new Reactor(scheduler);
            reactor.Add(() =>
            {
                _ = reg.Value;
                _ = reg.Value; // repeated read
                done.Set();
            });
            Assert.True(done.Wait(5000));

            reg.Value = "hello"; // equal write (no-op)
            reg.Value = "world"; // changed write
        }
        finally
        {
            scheduler.Shutdown();
            scheduler.WaitUntilFinished();
        }

        var events = mon.GetEvents();
        Assert.DoesNotContain(events, e => e.EventCase == Envelope.EventOneofCase.ReadRecorded);
        Assert.DoesNotContain(events, e => e.EventCase == Envelope.EventOneofCase.RegisterWritten && !e.RegisterWritten.Changed);

        var changedWrite = events.First(e => e.EventCase == Envelope.EventOneofCase.RegisterWritten && e.RegisterWritten.Changed);
        Assert.Null(changedWrite.RegisterWritten.OldValue);
        Assert.Null(changedWrite.RegisterWritten.NewValue);
    }

    [Fact]
    public void OptInCategories_EmitReadsEqualWritesAndValueSnapshots()
    {
        using var mon = FluorineMonitor.StartRecording(new MonitorOptions
        {
            Categories = MonitorCategory.Default | MonitorCategory.Reads | MonitorCategory.EqualWrites | MonitorCategory.Values,
            MaxValuePreviewLength = 5
        });

        var scheduler = ThreadScheduler.CreateNew("mon-cat-all");
        try
        {
            var reg = new Register<string>("abcdefg");
            using var done = new ManualResetEventSlim(false);
            var reactor = new Reactor(scheduler);
            reactor.Add(() =>
            {
                _ = reg.Value;
                _ = reg.Value;
                done.Set();
            });
            Assert.True(done.Wait(5000));

            reg.Value = "abcdefg"; // equal write
            reg.Value = null;      // changed write to null
        }
        finally
        {
            scheduler.Shutdown();
            scheduler.WaitUntilFinished();
        }

        var events = mon.GetEvents();
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.ReadRecorded && e.ReadRecorded.NewDependency);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.ReadRecorded && !e.ReadRecorded.NewDependency);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.RegisterWritten && !e.RegisterWritten.Changed);

        var created = events.First(e => e.EventCase == Envelope.EventOneofCase.RegisterCreated && e.RegisterCreated.Kind == RegisterKind.Value);
        Assert.NotNull(created.RegisterCreated.InitialValue);
        Assert.Equal("abcde", created.RegisterCreated.InitialValue.Preview);
        Assert.True(created.RegisterCreated.InitialValue.Truncated);

        var nullWrite = events.First(e => e.EventCase == Envelope.EventOneofCase.RegisterWritten && e.RegisterWritten.Changed);
        Assert.NotNull(nullWrite.RegisterWritten.NewValue);
        Assert.True(nullWrite.RegisterWritten.NewValue.IsNull);
    }

    [Fact]
    public void DisabledMonitor_EmitsNothing()
    {
        Reactive.Monitor = null;
        var scheduler = ThreadScheduler.CreateNew("mon-disabled");
        try
        {
            var reg = new Register<int>(0);
            using var done = new ManualResetEventSlim(false);
            var reactor = new Reactor(scheduler);
            reactor.Add(() => { _ = reg.Value; done.Set(); });
            Assert.True(done.Wait(5000));
            reg.Value = 10;
        }
        finally
        {
            scheduler.Shutdown();
            scheduler.WaitUntilFinished();
        }

        using var mon = FluorineMonitor.StartRecording();
        Assert.Empty(mon.GetEvents());
    }

    sealed class ThrowingMonitor : IReactiveMonitor
    {
        public MonitorCategory Categories => MonitorCategory.Default;
        public void RegisterCreated(Register register, MonitorRegisterKind kind, Register owner, object key) => throw new InvalidOperationException("boom");
        public void RegisterCreated<T>(Register<T> register, T initialValue) => throw new InvalidOperationException("boom");
        public void RegisterNamed(Register register, string name) => throw new InvalidOperationException("boom");
        public void RegisterWritten<T>(Register<T> register, bool changed, T oldValue, T newValue) => throw new InvalidOperationException("boom");
        public void RegisterTriggered(Register register, IReadOnlyCollection<Reaction> listeners) => throw new InvalidOperationException("boom");
        public void ReadRecorded(Register register, Reaction reaction, bool newDependency) => throw new InvalidOperationException("boom");
        public void DependencyAdded(Register register, Reaction reaction) => throw new InvalidOperationException("boom");
        public void DependencyRemoved(Register register, Reaction reaction, MonitorDependencyRemoval reason) => throw new InvalidOperationException("boom");
        public void ReactionCreated(Reaction reaction, MonitorReactionKind kind, Register computedRegister) => throw new InvalidOperationException("boom");
        public void ReactionQueued(Reaction reaction, Scheduler scheduler, MonitorQueueCause cause, MonitorQueueChange change, Register sourceRegister, long delayMs, long startAtMs, long suspendUntilMs, long dueMs) => throw new InvalidOperationException("boom");
        public void ReactionStarted(Reaction reaction, int run, bool nested, bool detaching) => throw new InvalidOperationException("boom");
        public void ReactionFinished(Reaction reaction, int run, bool nested, long durationTicks, bool threw, int dependenciesKept, int dependenciesDropped) => throw new InvalidOperationException("boom");
        public void ReactionDisposed(Reaction reaction, Reactor reactor) => throw new InvalidOperationException("boom");
        public void ReactionException(Reaction reaction, int run, Exception exception) => throw new InvalidOperationException("boom");
        public void ReactionExecuted(Reaction reaction, bool mergedIntoOuterRun) => throw new InvalidOperationException("boom");
        public void PauseChanged(Reaction reaction, bool paused) => throw new InvalidOperationException("boom");
        public void ReactorCreated(Reactor reactor, Scheduler scheduler, bool keepAlive, bool disposedAtBirth) => throw new InvalidOperationException("boom");
        public void ReactorDisposed(Reactor reactor, bool fromShutdown) => throw new InvalidOperationException("boom");
        public void ReactorCleared(Reactor reactor, int reactionsDisposed) => throw new InvalidOperationException("boom");
        public void WeakReactorCollected(WeakReference<Reactor> handle, Scheduler scheduler) => throw new InvalidOperationException("boom");
        public void SchedulerTurnStarted(Scheduler scheduler, Reaction reaction) => throw new InvalidOperationException("boom");
        public void SchedulerTurnFinished(Scheduler scheduler, Reaction reaction, long durationTicks) => throw new InvalidOperationException("boom");
        public void SchedulerShutdown(Scheduler scheduler, bool finished) => throw new InvalidOperationException("boom");
        public void UnhandledException(Reaction reaction, Exception exception) => throw new InvalidOperationException("boom");
    }

    [Fact]
    public void ThrowingMonitor_DetachesAutomaticallyWithoutBreakingApplication()
    {
        Reactive.Monitor = new ThrowingMonitor();

        var reg = new Register<int>(5);
        Assert.Null(Reactive.Monitor); // Detached on first throwing hook.

        reg.Value = 10;
        Assert.Equal(10, reg.Value);
    }

    [Fact]
    public void CollectionShadowRegisters_AreTaggedWithOwnerAndKey()
    {
        using var mon = FluorineMonitor.StartRecording();
        var scheduler = ThreadScheduler.CreateNew("mon-shadows");
        try
        {
            var dict = new ReactiveHashedDictionary<string, int> { Name = "scores" };
            var queue = new ReactiveQueue<int> { Name = "jobs" };
            using var done = new ManualResetEventSlim(false);
            var reactor = new Reactor(scheduler);
            reactor.Add(() =>
            {
                _ = dict.ContainsKey("alice");
                _ = queue.TryPopFront(out _);
                done.Set();
            });
            Assert.True(done.Wait(5000));
            dict["alice"] = 100;
            queue.PushBack(7);
        }
        finally
        {
            scheduler.Shutdown();
            scheduler.WaitUntilFinished();
        }

        var events = mon.GetEvents();
        var dictId = events.First(e => e.EventCase == Envelope.EventOneofCase.RegisterNamed && e.RegisterNamed.Name == "scores").RegisterNamed.RegisterId;
        var queueId = events.First(e => e.EventCase == Envelope.EventOneofCase.RegisterNamed && e.RegisterNamed.Name == "jobs").RegisterNamed.RegisterId;

        Assert.Contains(events, e =>
            e.EventCase == Envelope.EventOneofCase.RegisterCreated &&
            e.RegisterCreated.Kind == RegisterKind.Shadow &&
            e.RegisterCreated.OwnerRegisterId == dictId &&
            e.RegisterCreated.Key == "alice");

        Assert.Contains(events, e =>
            e.EventCase == Envelope.EventOneofCase.RegisterCreated &&
            e.RegisterCreated.Kind == RegisterKind.Shadow &&
            e.RegisterCreated.OwnerRegisterId == queueId &&
            e.RegisterCreated.Key == "head");
    }

    [Fact]
    public void Pause_Computed_When_And_Exceptions_AreReported()
    {
        using var mon = FluorineMonitor.StartRecording();
        var scheduler = ThreadScheduler.CreateNew("mon-features");
        Action<Exception> suppress = _ => { };
        Reactive.UnhandledException += suppress;
        try
        {
            var a = new Register<int>(2);
            var doubled = new Register<int>(0);
            using var computedDone = new ManualResetEventSlim(false);
            using var whenDone = new ManualResetEventSlim(false);
            using var errDone = new ManualResetEventSlim(false);

            var reactor = new Reactor(scheduler);
            reactor.Computed(doubled, () => a.Value * 2);
            reactor.Add(() =>
            {
                using (Reaction.Pause())
                {
                    _ = a.Value;
                }
                if (doubled.Value == 4) computedDone.Set();
            });
            reactor.When(() => doubled.Value == 10, () => whenDone.Set());
            reactor.Add("thrower", () =>
            {
                errDone.Set();
                throw new InvalidOperationException("test-error");
            });

            Assert.True(computedDone.Wait(5000));
            Assert.True(errDone.Wait(5000));
            a.Value = 5;
            Assert.True(whenDone.Wait(5000));
        }
        finally
        {
            Reactive.UnhandledException -= suppress;
            scheduler.Shutdown();
            scheduler.WaitUntilFinished();
        }

        var events = mon.GetEvents();
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.ReactionCreated && e.ReactionCreated.Kind == ReactionKind.Computed);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.ReactionCreated && e.ReactionCreated.Kind == ReactionKind.When);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.PauseChanged && e.PauseChanged.Paused);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.PauseChanged && !e.PauseChanged.Paused);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.ReactionException && e.ReactionException.Message == "test-error");
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.UnhandledException && e.UnhandledException.Message == "test-error");
    }

    [Fact]
    public void TcpServer_ReplaysRingBufferOnConnect_StreamsLive_AndExecutesTriggerCommands()
    {
        using var server = FluorineMonitor.Start(port: 0, new MonitorOptions
        {
            RingBufferCapacity = 1000
        });

        var scheduler = ThreadScheduler.CreateNew("mon-tcp");
        try
        {
            var reg = new Register<int>(1) { Name = "tcp-reg" };
            var runCount = 0;
            using var firstRun = new ManualResetEventSlim(false);
            using var secondRun = new ManualResetEventSlim(false);
            using var thirdRun = new ManualResetEventSlim(false);

            var reactor = new Reactor(scheduler);
            reactor.Add("tcp-rx", () =>
            {
                _ = reg.Value;
                var n = Interlocked.Increment(ref runCount);
                if (n == 1) firstRun.Set();
                else if (n == 2) secondRun.Set();
                else if (n == 3) thirdRun.Set();
            });

            Assert.True(firstRun.Wait(5000));
            server.Flush();

            // Connect viewer AFTER initial events happened — should receive Hello + ReplayBegin + buffered + ReplayEnd.
            using var client = new TcpClient("127.0.0.1", server.Port);
            client.ReceiveTimeout = 5000;
            using var stream = client.GetStream();

            var received = new List<Envelope>();
            while (true)
            {
                var env = Envelope.Parser.ParseDelimitedFrom(stream);
                Assert.NotNull(env);
                received.Add(env);
                if (env.EventCase == Envelope.EventOneofCase.ReplayEnd)
                    break;
            }

            Assert.Equal(Envelope.EventOneofCase.Hello, received[0].EventCase);
            Assert.Equal(Envelope.EventOneofCase.ReplayBegin, received[1].EventCase);
            Assert.True(received[1].ReplayBegin.Count > 0);
            Assert.Equal(1UL, received[1].ReplayBegin.OldestSequence);

            var rxId = received.First(e => e.EventCase == Envelope.EventOneofCase.ReactionCreated && e.ReactionCreated.Name == "tcp-rx").ReactionCreated.ReactionId;
            var regId = received.First(e => e.EventCase == Envelope.EventOneofCase.RegisterNamed && e.RegisterNamed.Name == "tcp-reg").RegisterNamed.RegisterId;

            // 1. Send TriggerReaction command over TCP -> reaction runs a 2nd time.
            new Command { RequestId = 1, TriggerReaction = new TriggerReactionCommand { ReactionId = rxId } }.WriteDelimitedTo(stream);
            stream.Flush();
            Assert.True(secondRun.Wait(5000));

            CommandResult res1 = null;
            var liveEvents = new List<Envelope>();
            while (res1 == null)
            {
                var env = Envelope.Parser.ParseDelimitedFrom(stream);
                liveEvents.Add(env);
                if (env.EventCase == Envelope.EventOneofCase.CommandResult && env.CommandResult.RequestId == 1)
                    res1 = env.CommandResult;
            }
            Assert.True(res1.Ok);

            // 2. Send TriggerRegister command over TCP -> reaction runs a 3rd time.
            new Command { RequestId = 2, TriggerRegister = new TriggerRegisterCommand { RegisterId = regId } }.WriteDelimitedTo(stream);
            stream.Flush();
            Assert.True(thirdRun.Wait(5000));

            CommandResult res2 = null;
            while (res2 == null)
            {
                var env = Envelope.Parser.ParseDelimitedFrom(stream);
                if (env.EventCase == Envelope.EventOneofCase.CommandResult && env.CommandResult.RequestId == 2)
                    res2 = env.CommandResult;
            }
            Assert.True(res2.Ok);

            // 3. Send unknown id -> ok=false with error.
            new Command { RequestId = 3, TriggerReaction = new TriggerReactionCommand { ReactionId = 999999 } }.WriteDelimitedTo(stream);
            stream.Flush();

            CommandResult res3 = null;
            while (res3 == null)
            {
                var env = Envelope.Parser.ParseDelimitedFrom(stream);
                if (env.EventCase == Envelope.EventOneofCase.CommandResult && env.CommandResult.RequestId == 3)
                    res3 = env.CommandResult;
            }
            Assert.False(res3.Ok);
            Assert.False(string.IsNullOrEmpty(res3.Error));
        }
        finally
        {
            scheduler.Shutdown();
            scheduler.WaitUntilFinished();
        }
    }

    [Fact]
    public void RingBuffer_EvictsOldEvents_AndPreservesOriginalSequenceNumbers()
    {
        using var server = FluorineMonitor.Start(port: 0, new MonitorOptions
        {
            RingBufferCapacity = 5
        });

        for (var i = 0; i < 20; i++)
            _ = new Register<int>(i);
        server.Flush();

        using var client = new TcpClient("127.0.0.1", server.Port);
        client.ReceiveTimeout = 5000;
        using var stream = client.GetStream();

        var hello = Envelope.Parser.ParseDelimitedFrom(stream);
        var begin = Envelope.Parser.ParseDelimitedFrom(stream);
        Assert.Equal(Envelope.EventOneofCase.Hello, hello.EventCase);
        Assert.Equal(Envelope.EventOneofCase.ReplayBegin, begin.EventCase);
        Assert.Equal(5UL, begin.ReplayBegin.Count);
        Assert.True(begin.ReplayBegin.OldestSequence > 1UL);

        var replayed = new List<Envelope>();
        while (true)
        {
            var env = Envelope.Parser.ParseDelimitedFrom(stream);
            if (env.EventCase == Envelope.EventOneofCase.ReplayEnd) break;
            replayed.Add(env);
        }

        Assert.Equal(5, replayed.Count);
        Assert.Equal(begin.ReplayBegin.OldestSequence, replayed[0].Sequence);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (WeakReference<Register<int>> regWeak, WeakReference<Reaction> rxWeak, WeakReference<Reactor> reactorWeak)
        CreateTransientMonitoredObjects(Scheduler scheduler)
    {
        var reg = new Register<int>(123) { Name = "ephemeral-reg" };
        var reactor = new Reactor(scheduler, keepAlive: false) { Name = "ephemeral-reactor" };
        using var done = new ManualResetEventSlim(false);
        var rx = reactor.Add("ephemeral-rx", () =>
        {
            _ = reg.Value;
            done.Set();
        });
        Assert.True(done.Wait(5000));
        // Wait for the scheduler thread frame to return to Monitor.Wait so no stack slot holds rx.
        scheduler.Run(() => { });
        return (new WeakReference<Register<int>>(reg), new WeakReference<Reaction>(rx), new WeakReference<Reactor>(reactor));
    }

    [Fact]
    public void HardGcRequirement_MonitorAndRingBufferNeverKeepObjectsAlive()
    {
        using var mon = FluorineMonitor.StartRecording(new MonitorOptions
        {
            Categories = MonitorCategory.Default | MonitorCategory.Values,
            RingBufferCapacity = 10_000
        });

        var scheduler = ThreadScheduler.CreateNew("mon-gc");
        try
        {
            var (regWeak, rxWeak, reactorWeak) = CreateTransientMonitoredObjects(scheduler);
            mon.Flush();

            for (var i = 0; i < 6; i++)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
            }

            Assert.False(regWeak.TryGetTarget(out _), "Register was kept alive by the monitor or ring buffer.");
            Assert.False(rxWeak.TryGetTarget(out _), "Reaction was kept alive by the monitor or ring buffer.");
            Assert.False(reactorWeak.TryGetTarget(out _), "Weak reactor was kept alive by the monitor or ring buffer.");

            // Their events are still in the ring buffer!
            var events = mon.GetEvents();
            var regId = events.First(e => e.EventCase == Envelope.EventOneofCase.RegisterNamed && e.RegisterNamed.Name == "ephemeral-reg").RegisterNamed.RegisterId;
            var rxId = events.First(e => e.EventCase == Envelope.EventOneofCase.ReactionCreated && e.ReactionCreated.Name == "ephemeral-rx").ReactionCreated.ReactionId;

            // Triggering collected ids must report error cleanly.
            var r1 = mon.ExecuteCommand(new Command { RequestId = 10, TriggerReaction = new TriggerReactionCommand { ReactionId = rxId } });
            var r2 = mon.ExecuteCommand(new Command { RequestId = 11, TriggerRegister = new TriggerRegisterCommand { RegisterId = regId } });
            Assert.False(r1.Ok);
            Assert.False(r2.Ok);
        }
        finally
        {
            scheduler.Shutdown();
            scheduler.WaitUntilFinished();
        }
    }

    [Fact]
    public void FileTransport_WritesReadableDelimitedFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"fluorine-mon-{Guid.NewGuid():N}.pb");
        try
        {
            using (FluorineMonitor.StartFile(path))
            {
                var r = new Register<int>(7) { Name = "file-reg" };
                r.Value = 8;
            }

            using var fs = File.OpenRead(path);
            var events = ReadAllEnvelopes(fs);
            Assert.Equal(Envelope.EventOneofCase.Hello, events[0].EventCase);
            Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.RegisterNamed && e.RegisterNamed.Name == "file-reg");
            Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.RegisterWritten && e.RegisterWritten.Changed);
            Assert.Equal(Envelope.EventOneofCase.SessionEnd, events[^1].EventCase);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void SourceGenerator_SetsRegisterNameToPropertyName()
    {
        var source = @"
using Fluorine;
namespace App
{
    public partial class Person
    {
        [Reactive]
        public partial string FirstName { get; set; }
    }
}";
        var compilation = CSharpCompilation.Create(
            "GenTest",
            new[] { CSharpSyntaxTree.ParseText(source, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp13)) },
            new[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(System.Reflection.Assembly.Load("System.Runtime").Location),
                MetadataReference.CreateFromFile(typeof(Register).Assembly.Location),
            },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new ReactivePropertyGenerator());
        driver = driver.RunGenerators(compilation);
        var generated = driver.GetRunResult().GeneratedTrees.Single().GetText().ToString();

        Assert.Contains("new global::Fluorine.Register<string>() { Name = \"FirstName\" };", generated);
    }

    [Fact]
    public void TimedRuns_And_Execute_AreReported()
    {
        using var mon = FluorineMonitor.StartRecording();
        var scheduler = ThreadScheduler.CreateNew("mon-timed");
        try
        {
            var reg = new Register<int>(0);
            var runs = 0;
            using var secondRun = new ManualResetEventSlim(false);
            var reactor = new Reactor(scheduler);
            var rx = reactor.Add("timed-rx", () =>
            {
                _ = reg.Value;
                var n = Interlocked.Increment(ref runs);
                if (n == 1)
                {
                    Reaction.RunNotBefore(TimeSpan.FromMilliseconds(20));
                    Reaction.RunAfter(TimeSpan.FromMilliseconds(30));
                }
                else if (n == 2)
                {
                    secondRun.Set();
                }
            });

            Assert.True(secondRun.Wait(5000));

            // Inline Execute on scheduler thread
            scheduler.Run(() => rx.Execute());
        }
        finally
        {
            scheduler.Shutdown();
            scheduler.WaitUntilFinished();
        }

        var events = mon.GetEvents();
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.ReactionQueued && e.ReactionQueued.Cause == QueueCause.SelfRunAfter);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.ReactionExecuted);
        Assert.Contains(events, e => e.EventCase == Envelope.EventOneofCase.ReactionStarted && e.ReactionStarted.Nested);
    }

    [Fact]
    public void QueuedActions_AreNotMonitored()
    {
        using var mon = FluorineMonitor.StartRecording();
        var scheduler = ThreadScheduler.CreateNew("mon-no-actions");
        try
        {
            using var done = new ManualResetEventSlim(false);
            scheduler.Queue(() => done.Set());
            Assert.True(done.Wait(5000));
        }
        finally
        {
            scheduler.Shutdown();
            scheduler.WaitUntilFinished();
        }

        var events = mon.GetEvents();
        // No scheduler turn events should be emitted for a plain queued action.
        Assert.DoesNotContain(events, e => e.EventCase == Envelope.EventOneofCase.SchedulerTurnStarted);
        Assert.DoesNotContain(events, e => e.EventCase == Envelope.EventOneofCase.SchedulerTurnFinished);

    }

    sealed class CustomNamedScheduler : Scheduler
    {
        public CustomNamedScheduler(string name) { Name = name; }
        public string Name { get; }
        protected override void InitiateShutdown() => FinishShutdown();
    }

    [Fact]
    public void SchedulerCreated_IsLazy_AndReportsTypeAndNameWithoutSubclassChanges()
    {
        using var mon = FluorineMonitor.StartRecording();
        var thread = ThreadScheduler.CreateNew("lazy-thread");
        var pooled = PooledScheduler.CreateNew("lazy-pooled");
        try
        {
            Assert.DoesNotContain(mon.GetEvents(), e => e.EventCase == Envelope.EventOneofCase.SchedulerCreated);

            var a = new Reactor(thread);
            var b = new Reactor(pooled);
            a.Dispose();
            b.Dispose();

            var events = mon.GetEvents().ToList();
            foreach (var expected in new[] {
                (Type: "ThreadScheduler", Name: "lazy-thread"),
                (Type: "PooledScheduler", Name: "lazy-pooled") })
            {
                var created = Assert.Single(events, e => e.EventCase == Envelope.EventOneofCase.SchedulerCreated && e.SchedulerCreated.Name == expected.Name);
                Assert.Equal(expected.Type, created.SchedulerCreated.TypeName);
                var firstReactor = events.FindIndex(e => e.EventCase == Envelope.EventOneofCase.ReactorCreated && e.ReactorCreated.SchedulerId == created.SchedulerCreated.SchedulerId);
                Assert.True(firstReactor > events.IndexOf(created));
            }
        }
        finally
        {
            thread.Shutdown();
            thread.WaitUntilFinished();
            pooled.Shutdown();
            pooled.WaitUntilFinished();
        }

        var end = mon.GetEvents();
        foreach (var created in end.Where(e => e.EventCase == Envelope.EventOneofCase.SchedulerCreated))
        {
            Assert.Contains(end, e => e.EventCase == Envelope.EventOneofCase.SchedulerShutdown &&
                e.SchedulerId == created.SchedulerCreated.SchedulerId &&
                e.SchedulerShutdown.Phase == Protocol.SchedulerShutdown.Types.Phase.Requested);
        }
    }

    [Fact]
    public void SchedulerCreated_ReportsCustomSchedulerAndSchedulerStartedBeforeMonitor()
    {
        Exception failure = null;
        var worker = new Thread(() =>
        {
            try
            {
                var custom = new CustomNamedScheduler("custom-scheduler");
                try
                {
                    using var mon = FluorineMonitor.StartRecording();
                    custom.Shutdown();
                    var events = mon.GetEvents().ToList();
                    var created = Assert.Single(events, e => e.EventCase == Envelope.EventOneofCase.SchedulerCreated);
                    Assert.Equal("CustomNamedScheduler", created.SchedulerCreated.TypeName);
                    Assert.Equal("custom-scheduler", created.SchedulerCreated.Name);
                    var shutdown = events.First(e => e.EventCase == Envelope.EventOneofCase.SchedulerShutdown);
                    Assert.Equal(created.SchedulerCreated.SchedulerId, shutdown.SchedulerId);
                    Assert.True(events.IndexOf(created) < events.IndexOf(shutdown));
                }
                finally
                {
                    custom.Shutdown();
                }
            }
            catch (Exception ex) { failure = ex; }
        });
        worker.Name = "different-thread-name";
        worker.Start();
        Assert.True(worker.Join(10000));
        if (failure != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

}
