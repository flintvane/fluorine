using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
#if NET48
using System.Linq;
#endif
#if NET6_0_OR_GREATER
using System.Runtime.InteropServices;
#endif
using System.Threading;

namespace Fluorine;

/// <summary>
/// A piece of code that runs again whenever a register it read changes. Create one with
/// <see cref="Reactor.Add(Action)"/>; keep the returned object to trigger, inspect or dispose it.
/// </summary>
/// <remarks>
/// <para>Every run records the registers the lambda reads. After the run, the reaction stays connected
/// to exactly those registers, so a register it no longer reads stops triggering it. A trigger queues a
/// run on the scheduler of the reaction's reactor; a reaction never runs inline.</para>
/// <para>An exception from the lambda is logged through <see cref="Reactive.UnhandledException"/>, and the
/// reaction keeps its place. The lambda is fixed at creation.</para>
/// </remarks>
/// <example>
/// <code>
/// var reaction = reactor.Add("title", () =&gt; window.Title = document.Name.Value);
/// reaction.Trigger();    // queue an extra run, for example after an outside change
/// reaction.Dispose();    // stop: the reaction detaches from its registers
/// </code>
/// </example>
public sealed class Reaction : QueuedItem, IDisposable
{
    /// <summary>
    /// The reaction running on the calling thread, paused or not, or null when none runs.
    /// </summary>
    /// <remarks>
    /// Reads are attributed to this reaction while <see cref="IsRecording"/> is true. Code that should
    /// behave differently inside a reaction can test it for null.
    /// </remarks>
    public static Reaction Current => Scheduler.Current?.CurrentReaction;

    /// <summary>
    /// True when a read on the calling thread is recorded now: a reaction runs on this thread and is not paused.
    /// </summary>
    /// <remarks>
    /// False outside a reaction and while the running reaction is paused (<see cref="Pause()"/>).
    /// <see cref="Register.RecordRead"/> does nothing while it is false.
    /// </remarks>
    public static bool IsRecording => Scheduler.Current?.Recording != null;

    internal readonly Reactor _reactor;
    readonly Dictionary<Register, int> _deps = new();
    Action _lambda;
    internal Timing _timing = Timing.Unscheduled;

    private static readonly ConditionalWeakTable<Reaction, WeakReaction> weakReactions = new();

    // Reused queue node for a keepAlive: false reactor. The scheduler heap stores this
    // WeakReaction, and it holds only a WeakReference, so a queued run does not keep the
    // reaction or its reactor alive (semantics.md 12.13).
    internal WeakReaction _weakEntry
    {
        get
        {
            weakReactions.TryGetValue(this, out var r);
            return r;
        }
        set => weakReactions.Add(this, value);
    }

    int _executionCount;

    // How many _deps entries are stamped with _executionCount. Reset to 0 in the
    // same places _executionCount is incremented (Run, and NestedRun when this
    // reaction is not already on the stack). A second read of the same register
    // in that run does not increment it. NestedRun(true) leaves it alone: the
    // inner UnsubscribeStale then drops entries still unread, so the count matches
    // _deps.Count again for the rest of the outermost run.
    int _seenCount;

    internal readonly string _lambdaName;

    internal Reaction(Reactor reactor, string name, Action lambda)
    {
        Name = name;
        _reactor = reactor;
        _lambda = lambda ?? (() => { });
        _lambdaName = lambda?.Method?.Name;
    }

    /// <summary>
    /// The name given to <see cref="Reactor.Add(string, Action)"/>, for logs and debugging.
    /// </summary>
    /// <remarks>It has no effect on behaviour.</remarks>
    public string Name { get; set; }

    /// <summary>
    /// How often this reaction has run. Use it for monitoring, for example to spot a reaction that runs
    /// more often than expected.
    /// </summary>
    /// <remarks>It can be read at any time from any thread and never changes how anything behaves.</remarks>
    internal int ExecutionCount => Volatile.Read(ref _executionCount);

    /// <summary>
    /// Runs this reaction at once, on the caller's stack, and returns when the run has ended.
    /// </summary>
    /// <remarks>
    /// <para>It runs only on the logical thread of the reaction's scheduler, and only when no reaction is
    /// recording: no reaction runs on the thread, or the running reaction is paused. Otherwise it throws
    /// <see cref="ReactiveException"/> and the reaction does not run. Once the shutdown of the scheduler has
    /// begun, it does nothing and throws nothing. A disposed reaction runs nothing.</para>
    /// <para>The run is an ordinary run: its reads are recorded, and an exception from its lambda is logged
    /// and does not reach the caller. It takes the place of a waiting run of the same reaction. When the
    /// reaction is already running further out, the nested run is merged into its outermost run.</para>
    /// <para>It overrides any timing of the reaction: the reaction runs at once, even when it is suspended
    /// or waiting for a future start time. The suspension and the start time it had before are cleared; a
    /// suspension or a future start time that the run itself sets stays for its next run. A run that was
    /// waiting is gone.</para>
    /// </remarks>
    /// <exception cref="ReactiveException">Called off the logical thread of the reaction's scheduler, or
    /// while a reaction is recording, before the shutdown of the scheduler began.</exception>
    public void Execute() => _reactor.Execute(this);

    /// <summary>
    /// Pauses recording until the returned scope is disposed. Use it in a <c>using</c> block around code
    /// whose reads must not subscribe the reaction, such as assigning a control that raises events.
    /// </summary>
    /// <remarks>
    /// Pauses are reentrant: a pause inside another pause changes nothing, and recording continues when the
    /// outermost pause ends. Outside a running reaction the pause has no effect.
    /// </remarks>
    /// <returns>A <see cref="PauseScope"/> that continues recording when disposed. As a struct it costs no allocation.
    /// Disposing it does nothing when no reaction was running, or the running reaction was already paused, when
    /// <see cref="Pause()"/> was called, and disposing it more than once has no further effect.</returns>
    /// <example>
    /// <code>
    /// reactor.Add(() =&gt;
    /// {
    ///     var text = person.Name.Value;          // recorded
    ///     using (Reaction.Pause())
    ///         nameBox.Text = text;               // reads in TextChanged handlers are not recorded
    /// });
    /// </code>
    /// </example>
    public static PauseScope Pause()
    {
        var s = Scheduler.Current?.PauseRecording();
        if (s != null)
        {
            var m = Reactive.Monitor;
            if (m != null)
                MonitorHooks.PauseChanged(m, s.CurrentReaction, true);
        }
        return new PauseScope(s);
    }

    /// <summary>
    /// Runs <paramref name="action"/> with recording paused, and continues recording afterwards, also when it throws.
    /// </summary>
    /// <remarks>
    /// Pauses are reentrant. Outside a running reaction <paramref name="action"/> simply runs.
    /// </remarks>
    /// <param name="action">The code whose reads must not be recorded.</param>
    public static void Pause(Action action)
    {
        var s = Scheduler.Current?.PauseRecording();
        if (s != null)
        {
            var m = Reactive.Monitor;
            if (m != null)
                MonitorHooks.PauseChanged(m, s.CurrentReaction, true);
        }
        try
        {
            action?.Invoke();
        }
        finally
        {
            if (s != null)
            {
                s.ContinueRecording();
                var m = Reactive.Monitor;
                if (m != null)
                    MonitorHooks.PauseChanged(m, s.CurrentReaction, false);
            }
        }
    }

    /// <summary>
    /// Calls <paramref name="func"/> with recording paused and returns its result. Recording continues
    /// afterwards, also when it throws.
    /// </summary>
    /// <remarks>
    /// Use it to peek at a register without subscribing to it. Pauses are reentrant. Outside a running reaction
    /// <paramref name="func"/> simply runs.
    /// </remarks>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="func">The code whose reads must not be recorded.</param>
    /// <returns>The value <paramref name="func"/> returned.</returns>
    /// <example>
    /// <code>
    /// var limit = Reaction.Pause(() =&gt; settings.Limit.Value);   // read without subscribing
    /// </code>
    /// </example>
    public static T Pause<T>(Func<T> func)
    {
        var s = Scheduler.Current?.PauseRecording();
        if (s != null)
        {
            var m = Reactive.Monitor;
            if (m != null)
                MonitorHooks.PauseChanged(m, s.CurrentReaction, true);
        }
        try
        {
            return func();
        }
        finally
        {
            if (s != null)
            {
                s.ContinueRecording();
                var m = Reactive.Monitor;
                if (m != null)
                    MonitorHooks.PauseChanged(m, s.CurrentReaction, false);
            }
        }
    }

    /// <summary>
    /// Queues another run of the running reaction, <paramref name="ts"/> from now. Call it inside a reaction,
    /// for example on every run, to make the reaction run again periodically.
    /// </summary>
    /// <remarks>
    /// <para>It calls <see cref="Trigger(TimeSpan)"/> on <see cref="Current"/>. Outside a running reaction it does
    /// nothing. The call is permissive: if the reaction is triggered again before <paramref name="ts"/> has passed,
    /// by a register it reads or by <c>Trigger()</c>, its start moves to now and it runs in its turn. A
    /// suspension still holds it back. A reaction that calls it on every run therefore reruns at least once per
    /// <paramref name="ts"/>, and sooner when a dependency changes.</para>
    /// <para>Every scheduler, built-in or written by the user, honors the delay.</para>
    /// </remarks>
    /// <param name="ts">How far in the future the next run may start. The default is no delay.</param>
    public static void RunAfter(TimeSpan ts = default)
    {
        var current = Current;
        if (current == null) return;
        using (MonitorHooks.BeginQueueCause(MonitorQueueCause.SelfRunAfter, null, (long)ts.TotalMilliseconds))
            current.Trigger(ts);
    }

    /// <summary>
    /// Holds the running reaction back for <paramref name="ts"/>: until then, the scheduler does not run it.
    /// Call it inside a reaction, for example on every run, to limit how often the reaction runs.
    /// </summary>
    /// <remarks>
    /// <para>It calls <see cref="Suspend(TimeSpan)"/> on <see cref="Current"/>. Outside a running reaction it does
    /// nothing. The call is prohibitive and queues nothing: a trigger during the hold is remembered, and the
    /// reaction runs once when the hold ends. A reaction that calls it on every run therefore runs at most once
    /// per <paramref name="ts"/>, however often it is triggered. A new hold ends at the later of its own end and
    /// the end of the current hold.</para>
    /// <para>Every scheduler, built-in or written by the user, honours the hold.</para>
    /// </remarks>
    /// <param name="ts">How long the reaction is held back.</param>
    public static void RunNotBefore(TimeSpan ts)
    {
        var current = Current;
        if (current == null) return;
        using (MonitorHooks.BeginQueueCause(MonitorQueueCause.SelfRunAfter, null, (long)ts.TotalMilliseconds))
            current.Suspend(ts);
    }

    /// <summary>
    /// Queues a run of this reaction on its scheduler, as a register write would. Use it when the reaction
    /// depends on something outside Fluorine.
    /// </summary>
    /// <remarks>
    /// It returns immediately and never runs the reaction inline. It raises no exception of its own, can be
    /// called from any thread, and does nothing on a disposed reaction.
    /// <para><paramref name="ts"/> triggers the reaction for a future time: it is queued at once, with a start
    /// time <paramref name="ts"/> from now, and does not run before then. If it is triggered again before
    /// that time, by a register, by <c>Trigger()</c> or by another delayed trigger, its start time
    /// becomes the earliest of now and the delays given, and it runs once. Several delayed triggers lead to
    /// one run, at the earliest of their times. A suspension still holds the reaction back. Every scheduler, built-in or written by the user, honours a delay.</para>
    /// </remarks>
    /// <param name="ts">How far in the future the run may start, a positive time span. The default is no delay.</param>
    public void Trigger(TimeSpan ts = default)
    {
        using (MonitorHooks.BeginQueueCauseIfUnset(MonitorQueueCause.Manual, (long)ts.TotalMilliseconds))
            _reactor.ModifyQueuePos(this, TimingChange.StartIn(ts));
    }

    /// <summary>
    /// Suspends this reaction for <paramref name="duration"/>: while it is suspended, the scheduler does not
    /// run it, whether or not it is queued. It stays subscribed as usual.
    /// </summary>
    /// <remarks>
    /// A new suspension ends at the later of its own end and the end of the current suspension. When the
    /// suspension ends, a reaction that is queued runs once; one that is not queued does not run.
    /// Suspending does not queue the reaction. It can be called from any thread, also from inside the
    /// reaction itself, and does nothing on a disposed reaction. Every scheduler, built-in or written by the user,
    /// honours a suspension.
    /// </remarks>
    /// <param name="duration">How long the suspension lasts, a positive time span.</param>
    public void Suspend(TimeSpan duration)
    {
        using (MonitorHooks.BeginQueueCauseIfUnset(MonitorQueueCause.Manual, (long)duration.TotalMilliseconds))
            _reactor.ModifyQueuePos(this, TimingChange.SuspendFor(duration));
    }

    internal bool Disposing => Volatile.Read(ref _lambda) == null;

    /// <summary>
    /// Stops this reaction for good and removes it from its reactor.
    /// </summary>
    /// <remarks>
    /// The lambda is set to null and one more run is queued. That run reads nothing, so the reaction
    /// detaches from all its registers. It can be called from any thread, and disposing twice is harmless.
    /// Disposing the reactor disposes all its reactions. Disposing clears a suspension, so the detaching
    /// run is not held back, and a delayed trigger of a disposed reaction causes no run.
    /// </remarks>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _lambda, null) == null)
            return;
        var m = Reactive.Monitor;
        if (m != null)
            MonitorHooks.ReactionDisposed(m, this, _reactor);
        _reactor.Remove(this);
        // Queue the detaching run directly, not through Trigger, which ignores a disposed reaction.
        // The suspension is cleared so that run is not held back (semantics.md 16.10).
        using (MonitorHooks.BeginQueueCause(MonitorQueueCause.Dispose))
            _reactor.ModifyQueuePos(this, TimingChange.Immediate);
    }

    internal void Subscribe(Register register)
    {
        // One probe where the runtime allows it. Repeating a register in the same
        // run must not bump _seenCount, or UnsubscribeStale would skip a real stale.
#if NET6_0_OR_GREATER
        ref var stamp = ref CollectionsMarshal.GetValueRefOrAddDefault(_deps, register, out var exists);
        if (exists)
        {
            var mEx = Reactive.Monitor;
            if (mEx != null)
                MonitorHooks.ReadRecorded(mEx, register, this, false);
            if (stamp == _executionCount) return;
            stamp = _executionCount;
            _seenCount++;
            return;
        }

        stamp = _executionCount;
#else
        if (_deps.TryGetValue(register, out var prev))
        {
            var mEx = Reactive.Monitor;
            if (mEx != null)
                MonitorHooks.ReadRecorded(mEx, register, this, false);
            if (prev == _executionCount)
                return;
            _deps[register] = _executionCount;
            _seenCount++;
            return;
        }

        _deps.Add(register, _executionCount);
#endif
        _seenCount++;
        register.AddListener(this);
        var m = Reactive.Monitor;
        if (m != null)
        {
            MonitorHooks.ReadRecorded(m, register, this, true);
            MonitorHooks.DependencyAdded(m, register, this);
        }
    }

    internal void Run()
    {
        if (Current != null)
            throw new ReactiveException(
                "A second reaction cannot start while another reaction is running on this thread.");

        var run = Interlocked.Increment(ref _executionCount);
        _seenCount = 0;
        var lambda = Volatile.Read(ref _lambda);
        var detaching = lambda == null;
        // The scheduler that runs this reaction is Scheduler.Current here: reactions run on their
        // scheduler's own thread, through Scheduler.Run(Reaction).
        var scheduler = Scheduler.Current;
        scheduler.CurrentReaction = this;
        scheduler.Recording = this;
        var mStart = Reactive.Monitor;
        long startTicks = 0;
        if (mStart != null)
        {
            startTicks = Stopwatch.GetTimestamp();
            MonitorHooks.ReactionStarted(mStart, this, run, false, detaching);
        }
        var threw = false;
        try
        {
            lambda?.Invoke();
        }
        catch (Exception ex)
        {
            threw = true;
            var mEx = Reactive.Monitor;
            if (mEx != null)
                MonitorHooks.ReactionException(mEx, this, run, ex);
            Reactive.OnUnhandledException(ex);
        }
        finally
        {
            scheduler.Recording = null;
            var dropped = UnsubscribeStale(_executionCount, detaching ? MonitorDependencyRemoval.Disposed : MonitorDependencyRemoval.Stale);
            var mEnd = Reactive.Monitor;
            if (mEnd != null)
            {
                var elapsed = startTicks != 0 ? Stopwatch.GetTimestamp() - startTicks : 0;
                MonitorHooks.ReactionFinished(mEnd, this, run, false, elapsed, threw, _deps.Count, dropped);
            }
            scheduler.CurrentReaction = null;
        }
    }

    /// <summary>
    /// Will not clear the queued if we are nested, will also not increase the executionCount so we keep the previously
    /// read registers
    /// </summary>
    /// <param name="alreadyRunningInOuterScope"></param>
    internal void NestedRun(bool alreadyRunningInOuterScope)
    {
        if (!alreadyRunningInOuterScope)
        {
            Interlocked.Increment(ref _executionCount);
            _seenCount = 0;
        }

        var run = _executionCount;
        var lambda = Volatile.Read(ref _lambda);
        var detaching = lambda == null;
        var scheduler = Scheduler.Current;
        scheduler.CurrentReaction = this;
        scheduler.Recording = this;
        var mStart = Reactive.Monitor;
        long startTicks = 0;
        if (mStart != null)
        {
            startTicks = Stopwatch.GetTimestamp();
            MonitorHooks.ReactionStarted(mStart, this, run, true, detaching);
        }
        var threw = false;
        try
        {
            lambda?.Invoke();
        }
        catch (Exception ex)
        {
            threw = true;
            var mEx = Reactive.Monitor;
            if (mEx != null)
                MonitorHooks.ReactionException(mEx, this, run, ex);
            Reactive.OnUnhandledException(ex);
        }
        finally
        {
            scheduler.Recording = null;
            var dropped = UnsubscribeStale(_executionCount, detaching ? MonitorDependencyRemoval.Disposed : MonitorDependencyRemoval.Stale);
            var mEnd = Reactive.Monitor;
            if (mEnd != null)
            {
                var elapsed = startTicks != 0 ? Stopwatch.GetTimestamp() - startTicks : 0;
                MonitorHooks.ReactionFinished(mEnd, this, run, true, elapsed, threw, _deps.Count, dropped);
            }
            scheduler.CurrentReaction = null;
        }
    }

    internal int UnsubscribeStale(int keep, MonitorDependencyRemoval reason = MonitorDependencyRemoval.Stale)
    {
        var count = _deps.Count;
        if (count == 0) return 0;
        // _seenCount counts stamps of _executionCount, not of an arbitrary keep.
        // Shutdown passes 0, and every real stamp is a run count, so that call
        // must still walk the dictionary and detach everything.
        if (keep == _executionCount && _seenCount == count) return 0;

#if NET48
        var d = _deps.ToList();
#else
        var d = _deps;
#endif
        var dropped = 0;
        foreach (var pair in d)
        {
            if (pair.Value == keep)
                continue;
            _deps.Remove(pair.Key);
            dropped++;
            var m = Reactive.Monitor;
            if (m != null)
                MonitorHooks.DependencyRemoved(m, pair.Key, this, reason);
            pair.Key.RemoveListener(this);
        }

        // Whatever remains is stamped keep. That matches _executionCount only
        // when keep is this run, and then every remaining entry was seen.
        _seenCount = keep == _executionCount ? _deps.Count : 0;
        return dropped;
    }

    /// <summary>
    /// The scope returned by <see cref="Pause()"/>. Disposing it continues recording.
    /// </summary>
    /// <remarks>
    /// Use it in a <c>using</c> block. Disposing does nothing when no reaction was running, or the running reaction
    /// was already paused, when the scope was created, and disposing it more than once has no further effect.
    /// A scope that is never disposed ends its pause when the running reaction ends, so it never leaves a later
    /// reaction paused.
    /// </remarks>
    public struct PauseScope(Scheduler restoringScheduler) : IDisposable
    {
        private Scheduler RestoringScheduler = restoringScheduler;

        /// <summary>
        /// Ends the pause started by <see cref="Pause()"/> and continues recording.
        /// </summary>
        /// <remarks>
        /// Does nothing when the scope started no pause of its own, because no reaction was running or the running
        /// reaction was already paused, and does nothing when called again.
        /// </remarks>
        public void Dispose()
        {
            var s = RestoringScheduler;
            if (s == null) return;
            RestoringScheduler = null;
            s.ContinueRecording();
            var m = Reactive.Monitor;
            if (m != null)
                MonitorHooks.PauseChanged(m, s.CurrentReaction, false);
        }
    }
}