using System;
using System.Collections.Generic;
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
/// reaction keeps its place. The lambda is fixed at creation. See semantics-cs.md 2.6–2.24 and 3.5.</para>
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
    /// behave differently inside a reaction can test it for null. See semantics-cs.md 2.18.
    /// </remarks>
    public static Reaction Current => Scheduler.Current?.CurrentReaction;

    /// <summary>
    /// True when a read on the calling thread is recorded now: a reaction runs on this thread and is not paused.
    /// </summary>
    /// <remarks>
    /// False outside a reaction and while the pause count is above zero (<see cref="PauseRecording"/>,
    /// <see cref="Pause()"/>). <see cref="Register.RecordRead"/> does nothing while it is false.
    /// See semantics-cs.md 2.22.
    /// </remarks>
    public static bool IsRecording
    {
        get
        {
            var scheduler = Scheduler.Current;
            return scheduler != null && scheduler.CurrentReaction != null && scheduler.PauseCount == 0;
        }
    }

    internal readonly Reactor _reactor;
    readonly Dictionary<Register, int> _deps = new();
    Action _lambda;
    internal Timing _timing=Timing.Unscheduled;

    // Reused queue node for a keepAlive: false reactor. The scheduler heap stores this
    // WeakReaction, and it holds only a WeakReference, so a queued run does not keep the
    // reaction or its reactor alive (semantics.md 12.13).
    internal WeakReaction _weakEntry;

    int _executionCount;

    // How many _deps entries are stamped with _executionCount. Reset to 0 in the
    // same places _executionCount is incremented (Run, and NestedRun when this
    // reaction is not already on the stack). A second read of the same register
    // in that run does not increment it. NestedRun(true) leaves it alone: the
    // inner UnsubscribeStale then drops entries still unread, so the count matches
    // _deps.Count again for the rest of the outermost run.
    int _seenCount;

    internal Reaction(Reactor reactor, string name, Action lambda)
    {
        Name = name;
        _reactor = reactor;
        _lambda = lambda ?? (() => { });
    }

    /// <summary>
    /// The name given to <see cref="Reactor.Add(string, Action)"/>, for logs and debugging.
    /// </summary>
    /// <remarks>It has no effect on behaviour. See semantics-cs.md 2.16.</remarks>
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
    /// reaction is already running further out, the nested run is merged into its outermost run.
    /// See semantics-cs.md 3.19–3.22.</para>
    /// <para>It overrides any timing of the reaction: the reaction runs at once, even when it is suspended
    /// or waiting for a future start time. The suspension and the start time it had before are cleared; a
    /// suspension or a future start time that the run itself sets stays for its next run. A run that was
    /// waiting is gone.</para>
    /// </remarks>
    /// <exception cref="ReactiveException">Called off the logical thread of the reaction's scheduler, or
    /// while a reaction is recording, before the shutdown of the scheduler began.</exception>
    public void Execute() => _reactor.Execute(this);

    /// <summary>
    /// Stops recording reads of the running reaction on this thread until the matching
    /// <see cref="ContinueRecording"/>.
    /// </summary>
    /// <remarks>
    /// It increments the pause count of the running reaction. While the count is above zero, reads on this
    /// thread subscribe nothing; the reaction still runs to the end. Pauses nest. Outside a running reaction
    /// the call has no effect. The count ends with the run. Prefer <see cref="Pause()"/> in a
    /// <c>using</c> block, or <see cref="Pause(Action)"/>, which always continue.
    /// See semantics-cs.md 2.19, 2.21 and 2.23.
    /// </remarks>
    public static void PauseRecording()
    {
        var scheduler = Scheduler.Current;
        if (scheduler?.CurrentReaction == null)
            return;
        scheduler.PauseCount++;
    }

    /// <summary>
    /// Ends one <see cref="PauseRecording"/>. Recording resumes when the pause count is back at zero.
    /// </summary>
    /// <remarks>Outside a running reaction the call has no effect. See semantics-cs.md 2.20 and 2.21.</remarks>
    /// <exception cref="ReactiveException">The running reaction has a pause count of zero. The count stays at zero.</exception>
    public static void ContinueRecording()
    {
        var scheduler = Scheduler.Current;
        if (scheduler?.CurrentReaction == null)
            return;
        if (scheduler.PauseCount <= 0)
            throw new ReactiveException("ContinueRecording called with a pause count of zero.");
        scheduler.PauseCount--;
    }

    /// <summary>
    /// Pauses recording until the returned scope is disposed. Use it in a <c>using</c> block around code
    /// whose reads must not subscribe the reaction, such as assigning a control that raises events.
    /// </summary>
    /// <remarks>
    /// Pauses are reentrant. Outside a running reaction the pause has no effect.
    /// See semantics-cs.md 2.24 and semantics.md 9.
    /// </remarks>
    /// <returns>A <see cref="PauseScope"/> that continues recording when disposed. As a struct it costs no allocation.</returns>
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
        PauseRecording();
        return new PauseScope();
    }

    /// <summary>
    /// Runs <paramref name="action"/> with recording paused, and continues recording afterwards, also when it throws.
    /// </summary>
    /// <remarks>Pauses are reentrant. See semantics-cs.md 2.24.</remarks>
    /// <param name="action">The code whose reads must not be recorded.</param>
    public static void Pause(Action action)
    {
        PauseRecording();
        try
        {
            action?.Invoke();
        }
        finally
        {
            ContinueRecording();
        }
    }

    /// <summary>
    /// Calls <paramref name="func"/> with recording paused and returns its result. Recording continues
    /// afterwards, also when it throws.
    /// </summary>
    /// <remarks>Use it to peek at a register without subscribing to it. Pauses are reentrant. See semantics-cs.md 2.24.</remarks>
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
        PauseRecording();
        try
        {
            return func();
        }
        finally
        {
            ContinueRecording();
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
    /// <para>Every scheduler, built-in or written by the user, honours the delay.</para>
    /// </remarks>
    /// <param name="ts">How far in the future the next run may start. The default is no delay.</param>
    public static void RunAfter(TimeSpan ts = default) => Current?.Trigger(ts);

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
    public static void RunNotBefore(TimeSpan ts) => Current?.Suspend(ts);

    /// <summary>
    /// Queues a run of this reaction on its scheduler, as a register write would. Use it when the reaction
    /// depends on something outside Fluorine.
    /// </summary>
    /// <remarks>
    /// It returns immediately and never runs the reaction inline. It raises no exception of its own, can be
    /// called from any thread, and does nothing on a disposed reaction. See semantics-cs.md 2.15.
    /// <para><paramref name="ts"/> triggers the reaction for a future time: it is queued at once, with a start
    /// time <paramref name="ts"/> from now, and does not run before then. If it is triggered again before
    /// that time, by a register, by <c>Trigger()</c> or by another delayed trigger, its start time
    /// becomes the earliest of now and the delays given, and it runs once. Several delayed triggers lead to
    /// one run, at the earliest of their times. A suspension still holds the reaction back. Every scheduler, built-in or written by the user, honours a delay.</para>
    /// </remarks>
    /// <param name="ts">How far in the future the run may start, a positive time span. The default is no delay.</param>
    public void Trigger(TimeSpan ts=default)
    {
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
    /// honours a suspension. See semantics-cs.md 2.28-2.31.
    /// </remarks>
    /// <param name="duration">How long the suspension lasts, a positive time span.</param>
    public void Suspend(TimeSpan duration)
    {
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
    /// See semantics-cs.md 2.12 and 2.17.
    /// </remarks>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _lambda, null) == null)
            return;
        _reactor.Remove(this);
        // Queue the detaching run directly, not through Trigger, which ignores a disposed reaction.
        // The suspension is cleared so that run is not held back (semantics.md 16.10).
        _reactor.ModifyQueuePos(this, TimingChange.Immediate);
    }

    internal void Subscribe(Register register)
    {
        // One probe where the runtime allows it. Repeating a register in the same
        // run must not bump _seenCount, or UnsubscribeStale would skip a real stale.
#if NET6_0_OR_GREATER
        ref int stamp = ref CollectionsMarshal.GetValueRefOrAddDefault(_deps, register, out bool exists);
        if (exists)
        {
            if (stamp == _executionCount)
                return;
            stamp = _executionCount;
            _seenCount++;
            return;
        }

        stamp = _executionCount;
#else
        if (_deps.TryGetValue(register, out var prev))
        {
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
    }

    internal void Run()
    {
        if (Current != null)
            throw new ReactiveException(
                "A second reaction cannot start while another reaction is running on this thread.");
            
        Interlocked.Increment(ref _executionCount);
        _seenCount = 0;
        var lambda = Volatile.Read(ref _lambda);
        // The scheduler that runs this reaction is Scheduler.Current here: reactions run on their
        // scheduler's own thread, through Scheduler.Run(Reaction).
        var scheduler = Scheduler.Current;
        scheduler.PauseCount = 0;
        scheduler.CurrentReaction = this;
        try
        {
            lambda?.Invoke();
        }
        catch (Exception ex)
        {
            Reactive.OnUnhandledException(ex);
        }
        finally
        {
            UnsubscribeStale(_executionCount);
            scheduler.PauseCount = 0;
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
        var lambda = Volatile.Read(ref _lambda);
        var scheduler = Scheduler.Current;
        scheduler.PauseCount = 0;
        scheduler.CurrentReaction = this;
        try
        {
            lambda?.Invoke();
        }
        catch (Exception ex)
        {
            Reactive.OnUnhandledException(ex);
        }
        finally
        {
            UnsubscribeStale(_executionCount);
            scheduler.PauseCount = 0;
            scheduler.CurrentReaction = null;
        }
    }

    internal void UnsubscribeStale(int keep)
    {
        int count = _deps.Count;
        if (count == 0)
            return;
        // _seenCount counts stamps of _executionCount, not of an arbitrary keep.
        // Shutdown passes 0, and every real stamp is a run count, so that call
        // must still walk the dictionary and detach everything.
        if (keep == _executionCount && _seenCount == count)
            return;

        // One dropped dependency needs no list (the switch and the sliding window).
        // Two or more reuse the scheduler's scratch list. RemoveListener only edits
        // the listener set, or drops an unlistened collection slot: it does not run
        // a reaction, so it cannot re-enter UnsubscribeStale while that list is live.
        Register single = null;
        List<Register> stale = null;
        Scheduler scheduler = null;
        try
        {
            foreach (var pair in _deps)
            {
                if (pair.Value == keep)
                    continue;
                if (stale != null)
                {
                    stale.Add(pair.Key);
                    continue;
                }

                if (single != null)
                {
                    scheduler = Scheduler.Current;
                    stale = scheduler != null ? scheduler.BorrowStaleRegisters() : new List<Register>();
                    stale.Add(single);
                    stale.Add(pair.Key);
                    single = null;
                    continue;
                }

                single = pair.Key;
            }

            if (stale != null)
            {
                for (int i = 0; i < stale.Count; i++)
                {
                    var register = stale[i];
                    _deps.Remove(register);
                    register.RemoveListener(this);
                }
            }
            else if (single != null)
            {
                _deps.Remove(single);
                single.RemoveListener(this);
            }

            // Whatever remains is stamped keep. That matches _executionCount only
            // when keep is this run, and then every remaining entry was seen.
            _seenCount = keep == _executionCount ? _deps.Count : 0;
        }
        finally
        {
            if (stale != null)
            {
                if (scheduler != null)
                    scheduler.ReleaseStaleRegisters(stale);
                else
                    stale.Clear();
            }
        }
    }

    /// <summary>
    /// The scope returned by <see cref="Pause()"/>. Disposing it continues recording.
    /// </summary>
    /// <remarks>Use it in a <c>using</c> block. See semantics-cs.md 2.24.</remarks>
    public struct PauseScope : IDisposable
    {
        int _done;

        /// <summary>
        /// Ends the pause started by <see cref="Pause()"/>, like <see cref="ContinueRecording"/>.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0)
                return;
            ContinueRecording();
        }
    }
}