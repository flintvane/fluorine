using System;
using System.Collections.Generic;
using System.Threading;

namespace Fluorine
{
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
    public sealed class Reaction : IDisposable
    {
        [ThreadStatic] static Reaction _tCurrent;
        /// <summary>
        /// The reaction running on the calling thread, paused or not, or null when none runs.
        /// </summary>
        /// <remarks>
        /// Reads are attributed to this reaction while <see cref="IsRecording"/> is true. Code that should
        /// behave differently inside a reaction can test it for null. See semantics-cs.md 2.18.
        /// </remarks>
        public static Reaction Current => _tCurrent;

        [ThreadStatic] static int _tPause;
        /// <summary>
        /// True when a read on the calling thread is recorded now: a reaction runs on this thread and is not paused.
        /// </summary>
        /// <remarks>
        /// False outside a reaction and while the pause count is above zero (<see cref="PauseRecording"/>,
        /// <see cref="Pause()"/>). <see cref="Register.RecordRead"/> does nothing while it is false.
        /// See semantics-cs.md 2.22.
        /// </remarks>
        public static bool IsRecording => _tCurrent != null && _tPause == 0;

        readonly Reactor _reactor;
        readonly Dictionary<Register, int> _deps = new();
        Action _lambda;
        int _queued;
        int _executionCount;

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
        /// <remarks>It can be read at any time from any thread and never changes how anything behaves.
        /// See semantics-cs.md 7.4.</remarks>
        public int ExecutionCount => Volatile.Read(ref _executionCount);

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
            if (_tCurrent == null)
                return;
            _tPause++;
        }

        /// <summary>
        /// Ends one <see cref="PauseRecording"/>. Recording resumes when the pause count is back at zero.
        /// </summary>
        /// <remarks>Outside a running reaction the call has no effect. See semantics-cs.md 2.20 and 2.21.</remarks>
        /// <exception cref="ReactiveException">The running reaction has a pause count of zero. The count stays at zero.</exception>
        public static void ContinueRecording()
        {
            if (_tCurrent == null)
                return;
            if (_tPause <= 0)
                throw new ReactiveException("ContinueRecording called with a pause count of zero.");
            _tPause--;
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
        /// Queues a run of this reaction on its scheduler, as a register write would. Use it when the reaction
        /// depends on something outside Fluorine.
        /// </summary>
        /// <remarks>
        /// It returns immediately and never runs the reaction inline. It raises no exception of its own, can be
        /// called from any thread, and does nothing on a disposed reaction. See semantics-cs.md 2.15.
        /// </remarks>
        public void Trigger()
        {
            if (Volatile.Read(ref _lambda) == null)
                return;
            RequestRun();
        }

        /// <summary>
        /// Stops this reaction for good and removes it from its reactor.
        /// </summary>
        /// <remarks>
        /// The lambda is set to null and one more run is queued. That run reads nothing, so the reaction
        /// detaches from all its registers. It can be called from any thread, and disposing twice is harmless.
        /// Disposing the reactor disposes all its reactions. See semantics-cs.md 2.12 and 2.17.
        /// </remarks>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _lambda, null) == null)
                return;
            _reactor.Remove(this);
            RequestRun();
        }

        internal void RequestRun()
        {
            if (Interlocked.CompareExchange(ref _queued, 1, 0) == 0)
                _reactor.Queue(this);
        }

        internal void Subscribe(Register register)
        {
            if (_deps.TryGetValue(register, out _))
            {
                _deps[register] = _executionCount;
                return;
            }

            _deps.Add(register, _executionCount);
            register.AddListener(this);
        }

        // A host such as Blazor renders on its own schedule. The queued run may only
        // ask for that render. HoldSubscriptions keeps the previous dependencies when
        // the render has not read anything yet. Record is the render: it reads, then
        // drops what this pass did not read. Both are internal; a reaction the user
        // wrote still goes through Run only.
        int _hold;
        int _recordedInsideRun;

        internal void HoldSubscriptions()
        {
            if (_tCurrent == this)
                _hold = 1;
        }

        /// <summary>
        /// Runs <paramref name="body"/> as this reaction and keeps the subscriptions it reads.
        /// </summary>
        /// <remarks>
        /// Call it on the scheduler's thread. When this reaction is already the running one,
        /// <paramref name="body"/> joins that run and the run does not drop subscriptions a
        /// second time. Otherwise this is its own pass. An exception from <paramref name="body"/>
        /// propagates, so a render host can show it; subscriptions still update.
        /// </remarks>
        internal void Record(Action body)
        {
            if (body == null || Volatile.Read(ref _lambda) == null)
                return;

            if (_tCurrent == this)
            {
                try
                {
                    body();
                }
                finally
                {
                    UnsubscribeStale(_executionCount);
                    _recordedInsideRun = 1;
                }
                return;
            }

            if (_tCurrent != null)
                throw new ReactiveException(
                    "A second reaction cannot start while another reaction is running on this thread.");

            Interlocked.Increment(ref _executionCount);
            _tPause = 0;
            _tCurrent = this;
            try
            {
                body();
            }
            finally
            {
                UnsubscribeStale(_executionCount);
                _tPause = 0;
                _tCurrent = null;
            }
        }

        internal void Run()
        {
            if (Current != null)
                throw new ReactiveException(
                    "A second reaction cannot start while another reaction is running on this thread.");
            Interlocked.Exchange(ref _queued, 0);
            Interlocked.Increment(ref _executionCount);
            var lambda = Volatile.Read(ref _lambda);
            _tPause = 0;
            _tCurrent = this;
            _hold = 0;
            _recordedInsideRun = 0;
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
                // Hold: the host will Record on a later turn and still needs these
                // subscriptions. Record-inside-run already dropped the stale ones.
                if (_recordedInsideRun == 0 && _hold == 0)
                    UnsubscribeStale(_executionCount);
                _tPause = 0;
                _tCurrent = null;
                _hold = 0;
                _recordedInsideRun = 0;
            }
        }

        internal void UnsubscribeStale(int keep)
        {
            if (_deps.Count == 0) return;
            List<Register> stale = null;
            foreach (var pair in _deps)
                if (pair.Value != keep)
                {
                    stale = stale ?? [];
                    stale.Add(pair.Key);
                }

            if (stale == null) return;
            foreach (var register in stale)
            {
                _deps.Remove(register);
                register.RemoveListener(this);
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
}