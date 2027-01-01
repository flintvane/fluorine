using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;

namespace Fluorine;

/// <summary>
/// Owns a group of reactions and ties them to one scheduler. Create a reactor per object or window,
/// add reactions to it, and dispose it to stop them all at once.
/// </summary>
/// <remarks>
/// <para>A reactor is associated with exactly one scheduler for its whole life, and all its reactions run
/// there. Reactions are only created through a reactor (<see cref="Add(Action)"/>,
/// <see cref="Computed{T}"/>, <see cref="When"/>, <see cref="AddReactiveMethods"/>). One scheduler can serve many reactors.</para>
/// <para>A reactor created on a scheduler that has started its shutdown, or has shut down, behaves as a
/// disposed reactor: <see cref="Add(Action)"/> creates nothing and returns null. The shutdown of the
/// scheduler disposes the reactors that are still alive. <see cref="Reactor()"/> and
/// <see cref="Reactor(Scheduler)"/> keep the reactor alive until then, so dropping the last reference
/// does not free it. A reactor that lives as long as the program needs no <see cref="Dispose"/>.
/// <see cref="Reactor(bool)"/> and <see cref="Reactor(Scheduler, bool)"/> choose whether the scheduler
/// keeps it alive. With <c>keepAlive: false</c> it lives only through its owner and the registers its
/// reactions read, and it can be collected without being disposed. Queued runs of its reactions,
/// immediate or timed, do not keep it alive, and a queued run whose reactor was collected before the
/// run started does not happen. An
/// <see cref="AutoNotify"/> object is created that way, so it needs no <see cref="Dispose"/> to be
/// freed. <see cref="Dispose"/> is how to stop a reaction early.</para>
/// </remarks>
/// <example>
/// <code>
/// var scheduler = ThreadScheduler.CreateNew("worker");
/// var reactor = new Reactor(scheduler);
/// var count = new Register&lt;int&gt;(0);
/// reactor.Add(() =&gt; Console.WriteLine($"count = {count.Value}"));
/// count.Value = 1;     // the reaction runs again on "worker"
/// reactor.Dispose();   // all its reactions stop
/// </code>
/// </example>
public class Reactor : IDisposable
{
    static readonly Dictionary<MethodInfo, Action<object>> ReactiveCalls = new();

    readonly Scheduler _scheduler;
    readonly HashSet<Reaction> _reactions = [];
    int _disposed;

    /// <summary>
    /// Creates a reactor on the scheduler of the calling thread, <see cref="Scheduler.Current"/>, captured now.
    /// The scheduler keeps it alive until it is disposed or the scheduler shuts down.
    /// </summary>
    /// <remarks>Use it on a UI thread after attaching its scheduler. When the calling thread has no
    /// scheduler, the reactor uses <see cref="Scheduler.Default"/>. The same as
    /// <see cref="Reactor(bool)"/> with <c>keepAlive: true</c>.</remarks>
    /// <exception cref="ReactiveException">The calling thread has no scheduler and
    /// <see cref="Scheduler.Default"/> is null.</exception>
    public Reactor() : this(Scheduler.Current, true)
    {
    }

    /// <summary>
    /// Creates a reactor on the scheduler of the calling thread, <see cref="Scheduler.Current"/>, captured now,
    /// and chooses whether that scheduler keeps it alive.
    /// </summary>
    /// <remarks>
    /// Use it on a UI thread after attaching its scheduler. When the calling thread has no scheduler, the
    /// reactor uses <see cref="Scheduler.Default"/>. Pass <c>false</c> when the reactor should be
    /// collectable once nothing references it, for example a helper that belongs to a short-lived view.
    /// </remarks>
    /// <param name="keepAlive">When true, the scheduler keeps the reactor alive until it is disposed or the
    /// scheduler shuts down. When false, the scheduler holds it weakly: the reactor lives only through its
    /// owner and the registers its reactions read, and it can be collected without being disposed. Queued
    /// runs of its reactions, immediate or timed, do not keep it alive, and a queued run whose reactor was
    /// collected before the run started does not happen. The choice is fixed for the life of the
    /// reactor.</param>
    /// <exception cref="ReactiveException">The calling thread has no scheduler and
    /// <see cref="Scheduler.Default"/> is null.</exception>
    public Reactor(bool keepAlive) : this(Scheduler.Current, keepAlive)
    {
    }

    /// <summary>
    /// Creates a reactor whose reactions run on <paramref name="scheduler"/>. Any reactor can use any scheduler.
    /// The scheduler keeps it alive until it is disposed or the scheduler shuts down.
    /// </summary>
    /// <remarks>The same as <see cref="Reactor(Scheduler, bool)"/> with <c>keepAlive: true</c>.</remarks>
    /// <param name="scheduler">The scheduler that runs the reactions of this reactor. When null, the reactor
    /// uses <see cref="Scheduler.Default"/>.</param>
    /// <exception cref="ReactiveException"><paramref name="scheduler"/> and <see cref="Scheduler.Default"/>
    /// are both null.</exception>
    public Reactor(Scheduler scheduler) : this(scheduler, true)
    {
    }

    /// <summary>
    /// Creates a reactor whose reactions run on <paramref name="scheduler"/>, and chooses whether that
    /// scheduler keeps it alive.
    /// </summary>
    /// <remarks>
    /// Any reactor can use any scheduler. Pass <c>keepAlive: false</c> when the reactor should be
    /// collectable once nothing references it. A reactor created on a scheduler that has started or
    /// finished its shutdown behaves as disposed.
    /// </remarks>
    /// <param name="scheduler">The scheduler that runs the reactions of this reactor. When null, the reactor
    /// uses <see cref="Scheduler.Default"/>.</param>
    /// <param name="keepAlive">When true, the scheduler keeps the reactor alive until it is disposed or the
    /// scheduler shuts down. When false, the scheduler holds it weakly: the reactor lives only through its
    /// owner and the registers its reactions read, and it can be collected without being disposed. Queued
    /// runs of its reactions, immediate or timed, do not keep it alive, and a queued run whose reactor was
    /// collected before the run started does not happen. The choice is fixed for the life of the
    /// reactor.</param>
    /// <exception cref="ReactiveException"><paramref name="scheduler"/> and <see cref="Scheduler.Default"/>
    /// are both null.</exception>
    public Reactor(Scheduler scheduler, bool keepAlive)
    {
        _scheduler = scheduler ?? Scheduler.Default ?? throw new ReactiveException("A reactor requires a scheduler.");
        if (!keepAlive)
            WeakHandle = new WeakReference<Reactor>(this);
        if (!_scheduler.TryAddReactor(this))
            _disposed = 1;
        var m = Reactive.Monitor;
        if (m != null)
            MonitorHooks.ReactorCreated(m, this, _scheduler, keepAlive, _disposed != 0);
    }

    internal Scheduler Scheduler => _scheduler;

    // Set when the scheduler holds this reactor weakly (keepAlive: false). It is the
    // entry in the scheduler's weak set, so RemoveReactor finds it without a scan.
    internal WeakReference<Reactor> WeakHandle { get; }

    /// <summary>
    /// A name for logs and debugging. It has no effect on behavior.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// Queues <paramref name="action"/> on the scheduler of this reactor, in order with the reaction runs.
    /// Use it for one-off work on that thread.
    /// </summary>
    /// <remarks>
    /// The action is not a reaction: its reads are not recorded. It never runs inline, and an exception from
    /// it is logged through <see cref="Reactive.UnhandledException"/>. On a disposed reactor the call does
    /// nothing.
    /// </remarks>
    /// <param name="action">The work to run on the scheduler's thread.</param>
    public void Queue(Action action)
    {
        if (_disposed != 0)
            return;
        _scheduler.Queue(action);
    }

    /// <summary>
    /// Queues <paramref name="action"/> on the scheduler of this reactor, like <see cref="Queue(Action)"/>,
    /// but the action does not run before <paramref name="delay"/> has passed.
    /// </summary>
    /// <remarks>
    /// On a disposed reactor the call does nothing. An action still waiting for its delay when the shutdown
    /// begins does not run. The base <see cref="Scheduler"/> keeps the queue, so every scheduler, built-in or written by the user, honours the delay.
    /// </remarks>
    /// <param name="delay">How long the action waits, a positive time span.</param>
    /// <param name="action">The work to run on the scheduler's thread.</param>
    public void Queue(TimeSpan delay, Action action)
    {
        if (_disposed != 0)
            return;
        _scheduler.Queue(delay, action);
    }

    internal void ModifyQueuePos(Reaction reaction, TimingChange change)
        => _scheduler.Requeue(reaction, change);

    /// <summary>
    /// Creates a reaction that runs <paramref name="lambda"/> now and again whenever a register it read changes.
    /// </summary>
    /// <remarks>
    /// The first run is queued on the scheduler of this reactor and never runs inline, also not when the
    /// caller is on that thread. A null lambda acts as an empty one. On a disposed reactor nothing is created.
    /// </remarks>
    /// <param name="lambda">The code of the reaction. Every register it reads becomes a dependency.</param>
    /// <returns>The new reaction, or null when this reactor is disposed or its scheduler is shutting down.</returns>
    /// <example>
    /// <code>
    /// reactor.Add(() =&gt; label.Text = $"{person.FirstName.Value} {person.LastName.Value}");
    /// </code>
    /// </example>
    public Reaction Add(Action lambda) => Add(null, lambda);

    /// <summary>
    /// Creates a named reaction, like <see cref="Add(Action)"/>. The name shows up in
    /// <see cref="Reaction.Name"/> for logs and debugging.
    /// </summary>
    /// <param name="name">The name of the reaction.</param>
    /// <param name="lambda">The code of the reaction. A null lambda acts as an empty one.</param>
    /// <returns>The new reaction, or null when this reactor is disposed or its scheduler is shutting down.</returns>
    public Reaction Add(string name, Action lambda)
        => AddCore(name, lambda, MonitorReactionKind.Plain, null);

    internal Reaction AddCore(string name, Action lambda, MonitorReactionKind kind, Register computedRegister)
    {
        if (_disposed != 0)
            return null;
        if (_scheduler != null && _scheduler.IsFinishing)
            return null;

        var reaction = new Reaction(this, name, lambda ?? (() => { }));
        lock (this)
        {
            if (_disposed != 0)
                return null;
            _reactions.Add(reaction);
        }

        var m = Reactive.Monitor;
        if (m != null)
            MonitorHooks.ReactionCreated(m, reaction, kind, computedRegister);

        using (MonitorHooks.BeginQueueCause(MonitorQueueCause.Initial))
            reaction.Trigger();
        return reaction;
    }

    /// <summary>
    /// Keeps <paramref name="register"/> equal to the result of <paramref name="func"/>. Readers of the
    /// register then run only when the result changes, not on every change of its inputs.
    /// </summary>
    /// <remarks>
    /// <para>This adds one reaction, as <see cref="Add(Action)"/> does. Each run calls the function and writes
    /// the result with an ordinary write, so the register triggers only when the result differs. The first run
    /// is queued; until then the register keeps its value. A null function writes <c>default(T)</c>.</para>
    /// <para>An exception from the function is logged and leaves the register unchanged. Disposing the
    /// reaction or the reactor stops the computation, and the register keeps its last value.</para>
    /// </remarks>
    /// <typeparam name="T">The type of the computed value.</typeparam>
    /// <param name="register">The register that receives the result. It belongs to the caller.</param>
    /// <param name="func">The computation. Every register it reads becomes a dependency.</param>
    /// <param name="disposeOld">When true, a replaced value that implements <see cref="IDisposable"/> is
    /// disposed after the new value is stored and its readers are triggered.</param>
    /// <returns>The reaction that computes the value, or null when this reactor is disposed.</returns>
    /// <example>
    /// <code>
    /// var isEmpty = new Register&lt;bool&gt;(true);
    /// reactor.Computed(isEmpty, () =&gt; items.Count == 0);
    /// reactor.Add(() =&gt; placeholder.Visible = isEmpty.Value);   // runs only when emptiness flips
    /// </code>
    /// </example>
    public Reaction Computed<T>(Register<T> register, Func<T> func, bool disposeOld = false)
    {
        return AddCore(null, () =>
        {
            var result = func != null ? func() : default(T);
            if (!disposeOld)
            {
                register.SetValue(result);
                return;
            }

            if (register.SetValue(result, out var oldValue) && oldValue is IDisposable disposable)
                disposable.Dispose();
        }, MonitorReactionKind.Computed, register);
    }

    // Parameterless void instance methods marked [Reactive] become reactions.
    // A marked virtual method is one reaction; the override on the instance runs.
    // A method declared with new is a separate reaction. The first run is queued.
    /// <summary>
    /// Adds a reaction for every parameterless void instance method marked <see cref="ReactiveAttribute"/>
    /// on <paramref name="instance"/>. Use it to write reactions as methods of a class.
    /// </summary>
    /// <remarks>
    /// The call walks the type of the instance and its bases. Each method becomes one reaction named after
    /// the method, and its first run is queued. A marked virtual method is one reaction, and the override on
    /// the instance runs; a method declared with <c>new</c> is a separate reaction. <see cref="AutoNotify"/>
    /// calls this for itself in its constructor. On a disposed reactor nothing is added.
    /// </remarks>
    /// <param name="instance">The object whose marked methods become reactions.</param>
    /// <exception cref="ReactiveException"><paramref name="instance"/> is null.</exception>
    /// <example>
    /// <code>
    /// class Watcher
    /// {
    ///     public Register&lt;int&gt; Count { get; } = new();
    ///     [Reactive] void Log() =&gt; Console.WriteLine(Count.Value);
    /// }
    /// reactor.AddReactiveMethods(new Watcher());
    /// </code>
    /// </example>
    public void AddReactiveMethods(object instance)
    {
        if (instance == null)
            throw new ReactiveException("AddReactiveMethods requires an object.");
        if (_disposed != 0)
            return;

        var seen = new HashSet<MethodInfo>();
        for (var type = instance.GetType(); type != null; type = type.BaseType)
        {
            var methods = type.GetMethods(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            foreach (var method in methods)
            {
                if (!IsReactiveMethod(method))
                    continue;
                if (!seen.Add(method.GetBaseDefinition()))
                    continue;

                var callable = method.IsAbstract ? ConcreteImplementation(instance.GetType(), method) : method;
                if (callable == null)
                    continue;

                var call = CachedCall(callable);
                AddCore(callable.Name, () => call(instance), MonitorReactionKind.Method, null);
            }
        }
    }

    static bool IsReactiveMethod(MethodInfo method)
    {
        if (method.IsGenericMethodDefinition || method.ContainsGenericParameters)
            return false;
        if (method.IsSpecialName)
            return false;
        if (method.ReturnType != typeof(void))
            return false;
        if (method.GetParameters().Length != 0)
            return false;
        return method.IsDefined(typeof(ReactiveAttribute), false);
    }

    // An abstract method has no body. Call the most derived concrete override.
    static MethodInfo ConcreteImplementation(Type runtimeType, MethodInfo marked)
    {
        var slot = marked.GetBaseDefinition();
        for (var type = runtimeType; type != null; type = type.BaseType)
        {
            var declared = type.GetMethods(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            foreach (var candidate in declared)
            {
                if (candidate.IsAbstract || candidate.ContainsGenericParameters)
                    continue;
                if (candidate.GetParameters().Length != 0 || candidate.ReturnType != typeof(void))
                    continue;
                if (candidate.GetBaseDefinition().Equals(slot))
                    return candidate;
            }
        }

        return null;
    }

    static Action<object> CachedCall(MethodInfo method)
    {
        lock (ReactiveCalls)
        {
            if (ReactiveCalls.TryGetValue(method, out var call))
                return call;
            call = CompileCall(method);
            ReactiveCalls.Add(method, call);
            return call;
        }
    }

    // MethodInfo.Invoke would wrap a thrown exception in TargetInvocationException.
    // A direct call lets it reach the reaction as the method threw it (cs 7.2, 7.3).
    static Action<object> CompileCall(MethodInfo method)
    {
        var instance = Expression.Parameter(typeof(object), "instance");
        var call = Expression.Call(
            Expression.Convert(instance, method.DeclaringType),
            method);
        return Expression.Lambda<Action<object>>(call, instance).Compile();
    }

    /// <summary>
    /// Disposes every reaction of this reactor and detaches the reactor from its scheduler. Afterward
    /// <see cref="Add(Action)"/> creates nothing and <see cref="Queue(Action)"/> does nothing.
    /// </summary>
    /// <remarks>Disposing twice is harmless.</remarks>
    public virtual void Dispose()
    {
        DisposeCore(false);
    }

    internal void DisposeFromShutdown()
    {
        DisposeCore(true);
    }

    void DisposeCore(bool fromShutdown)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            if (!fromShutdown)
                return;
        }

        Reaction[] snapshot;
        lock (this)
        {
            snapshot = new Reaction[_reactions.Count];
            _reactions.CopyTo(snapshot);
            _reactions.Clear();
        }

        foreach (var t in snapshot)
        {
            if (fromShutdown)
                t.UnsubscribeStale(0, MonitorDependencyRemoval.Shutdown); // stamps are run counts, never 0
            t.Dispose();
        }

        _scheduler?.RemoveReactor(this);
        var m = Reactive.Monitor;
        if (m != null)
            MonitorHooks.ReactorDisposed(m, this, fromShutdown);
    }

    internal void Remove(Reaction reaction)
    {
        lock (this)
            _reactions.Remove(reaction);
    }

    /// <summary>
    /// Disposes every reaction of this reactor. The reactor itself stays usable for new reactions.
    /// </summary>
    /// <remarks>Each reaction is disposed as by <see cref="Reaction.Dispose"/>.</remarks>
    public void Clear()
    {
        List<Reaction> list;
        lock (this)
        {
            list = _reactions.ToList();
            foreach (var a in list)
                a.Dispose();
        }
        var m = Reactive.Monitor;
        if (m != null)
            MonitorHooks.ReactorCleared(m, this, list.Count);
    }

    internal void Execute(Reaction reaction)
        => _scheduler.Execute(reaction);

    /// <summary>
    /// Waits until <paramref name="func"/> returns true, then runs <paramref name="a"/> once and
    /// discards the waiting reaction.
    /// </summary>
    /// <remarks>
    /// <para>This adds one reaction, as <see cref="Add(Action)"/> does. The first check is queued on the
    /// scheduler of this reactor and never runs inline, so even a condition that already holds runs
    /// <paramref name="a"/> on a later turn. While <paramref name="func"/> returns false, the registers
    /// it read stay dependencies, and a later change checks again. Dependencies follow the reads of each
    /// check, so a register that a check no longer reads stops being watched.</para>
    /// <para>Once <paramref name="func"/> returns true, the waiting reaction is disposed before
    /// <paramref name="a"/> runs, so later changes do not run <paramref name="func"/> or
    /// <paramref name="a"/> again. <paramref name="a"/> runs with recording paused, so registers it
    /// reads do not become dependencies. A null action runs nothing.</para>
    /// <para>The method returns no reaction. The waiting reaction belongs to this reactor, so
    /// <see cref="Dispose"/> or <see cref="Clear"/> cancels a wait that has not fired yet. On a disposed
    /// reactor, or once the scheduler is shutting down, nothing is created.</para>
    /// <para>An exception from <paramref name="func"/> is reported like any reaction exception, and the wait
    /// continues. An exception from <paramref name="a"/> is reported the same way; the waiting reaction
    /// is already discarded by then.</para>
    /// </remarks>
    /// <param name="func">The condition. Every register it reads becomes a dependency of the wait.</param>
    /// <param name="a">The code to run once, when the condition holds.</param>
    /// <example>
    /// <code>
    /// var loaded = new Register&lt;bool&gt;(false);
    /// var items = new Register&lt;int&gt;(0);
    ///
    /// reactor.When(() =&gt; loaded.Value &amp;&amp; items.Value &gt; 0, () =&gt; Console.WriteLine("ready"));
    ///
    /// loaded.Value = true;   // still waiting
    /// items.Value = 3;       // "ready" is written once, on the next turn
    /// </code>
    /// </example>
    public void When(Func<bool> func, Action a)
    {
        AddCore(null, () =>
        {
            if (!func()) return;
            Reaction.Current.Dispose();
            Reaction.Pause(a);
        }, MonitorReactionKind.When, null);
    }
}
