using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Fluorine;

/// <summary>
/// Categories of monitoring events that an <see cref="IReactiveMonitor"/> can subscribe to.
/// </summary>
[Flags]
public enum MonitorCategory : ulong
{
    /// <summary>No events.</summary>
    None = 0,
    /// <summary>Creation, naming, disposal and shutdown events.</summary>
    Lifecycle = 1,
    /// <summary>Register writes that changed the value, and register triggers.</summary>
    Writes = 2,
    /// <summary>Reaction queueing, requeueing and timing changes.</summary>
    Queue = 4,
    /// <summary>Reaction run start, finish, inline execution and exceptions.</summary>
    Runs = 8,
    /// <summary>Dependency additions and removals.</summary>
    Dependencies = 16,
    /// <summary>Every recorded read, including repeated reads of existing dependencies. Off by default.</summary>
    Reads = 32,
    /// <summary>Pause scope transitions.</summary>
    Pause = 64,
    /// <summary>Scheduler turn start and finish for reactions.</summary>
    Scheduler = 128,
    /// <summary>Value snapshots on register creation and writes. Opt-in.</summary>
    Values = 256,
    /// <summary>Register writes where the new value equalled the old value (no-op). Off by default.</summary>
    EqualWrites = 512,
    /// <summary>Default categories: everything except Reads, Values and EqualWrites.</summary>
    Default = Lifecycle | Writes | Queue | Runs | Dependencies | Pause | Scheduler,
}

/// <summary>The kind of register being created.</summary>
public enum MonitorRegisterKind
{
    /// <summary>A signal register without a value.</summary>
    Signal = 1,
    /// <summary>A typed value register (<see cref="Register{T}"/>).</summary>
    Value = 2,
    /// <summary>A reactive collection.</summary>
    Collection = 3,
    /// <summary>An internal per-key, per-index or per-end watch register of a collection.</summary>
    Shadow = 4,
    /// <summary>A user-defined <see cref="Register"/> subclass.</summary>
    Custom = 5,
}

/// <summary>The kind of reaction being created.</summary>
public enum MonitorReactionKind
{
    /// <summary>Created through <see cref="Reactor.Add(Action)"/> or <see cref="Reactor.Add(string, Action)"/>.</summary>
    Plain = 1,
    /// <summary>Created through <see cref="Reactor.Computed{T}"/>.</summary>
    Computed = 2,
    /// <summary>Created through <see cref="Reactor.When"/>.</summary>
    When = 3,
    /// <summary>Created from a <c>[Reactive]</c> method via <see cref="Reactor.AddReactiveMethods"/>.</summary>
    Method = 4,
    /// <summary>Created by <see cref="AutoNotify"/> or a UI binding reactor.</summary>
    Notify = 5,
}

/// <summary>Why a reaction's queue state or timing changed.</summary>
public enum MonitorQueueCause
{
    /// <summary>Unspecified cause.</summary>
    Unspecified = 0,
    /// <summary>Initial run queued by <see cref="Reactor.Add(string, Action)"/>.</summary>
    Initial = 1,
    /// <summary>Triggered by a register write or <see cref="Register.TriggerReactions"/>.</summary>
    Register = 2,
    /// <summary>Manual <see cref="Reaction.Trigger"/> or <see cref="Reaction.Suspend"/>.</summary>
    Manual = 3,
    /// <summary>Self-triggered via <see cref="Reaction.RunAfter"/> or <see cref="Reaction.RunNotBefore"/>.</summary>
    SelfRunAfter = 4,
    /// <summary>Detaching run queued by <see cref="Reaction.Dispose"/>.</summary>
    Dispose = 5,
    /// <summary>Unscheduled by inline <see cref="Reaction.Execute"/>.</summary>
    Execute = 6,
}

/// <summary>How a reaction's position in the scheduler queue changed.</summary>
public enum MonitorQueueChange
{
    /// <summary>Reaction was not queued and is now queued.</summary>
    Queued = 1,
    /// <summary>Already queued; due time moved earlier.</summary>
    MovedEarlier = 2,
    /// <summary>Already queued; due time moved later (e.g. suspension).</summary>
    MovedLater = 3,
    /// <summary>Already queued; due time did not change.</summary>
    Unchanged = 4,
    /// <summary>Removed from the queue without running.</summary>
    Unscheduled = 5,
    /// <summary>Not queued; only suspension/start timing changed.</summary>
    TimingOnly = 6,
    /// <summary>Ignored because the reaction is disposing or the scheduler is finishing.</summary>
    Ignored = 7,
}

/// <summary>Why a dependency between a reaction and a register was removed.</summary>
public enum MonitorDependencyRemoval
{
    /// <summary>Not read again during the reaction's latest run.</summary>
    Stale = 1,
    /// <summary>The reaction was disposed.</summary>
    Disposed = 2,
    /// <summary>The reactor was disposed during scheduler shutdown.</summary>
    Shutdown = 3,
    /// <summary>A shadow register lost its last listener and was dropped by its collection.</summary>
    Unlistened = 4,
}

/// <summary>The kind of scheduler being created.</summary>
public enum MonitorSchedulerKind
{
    /// <summary><see cref="ThreadScheduler"/>.</summary>
    Thread = 1,
    /// <summary><see cref="PooledScheduler"/>.</summary>
    Pooled = 2,
    /// <summary>WPF DispatcherScheduler.</summary>
    Dispatcher = 3,
    /// <summary>WinFormsScheduler.</summary>
    WinForms = 4,
    /// <summary>Blazor CircuitScheduler.</summary>
    Blazor = 5,
    /// <summary>A user-defined <see cref="Scheduler"/> subclass.</summary>
    Custom = 6,
}

/// <summary>
/// Receives lifecycle and execution notifications from Fluorine when attached to <see cref="Reactive.Monitor"/>.
/// Implementations must be thread-safe, must never block on I/O, and must never call back into Fluorine from a hook.
/// If a hook throws, Fluorine detaches the monitor automatically.
/// </summary>
public interface IReactiveMonitor
{
    /// <summary>Categories this monitor wants to receive.</summary>
    MonitorCategory Categories { get; }

    /// <summary>A signal, collection, shadow or custom register was created.</summary>
    void RegisterCreated(Register register, MonitorRegisterKind kind, Register owner, object key);

    /// <summary>A typed value register was created with an initial value.</summary>
    void RegisterCreated<T>(Register<T> register, T initialValue);

    /// <summary>A register's <see cref="Register.Name"/> was set.</summary>
    void RegisterNamed(Register register, string name);

    /// <summary>A typed value register was written to.</summary>
    void RegisterWritten<T>(Register<T> register, bool changed, T oldValue, T newValue);

    /// <summary>A register triggered its listening reactions.</summary>
    void RegisterTriggered(Register register, IReadOnlyCollection<Reaction> listeners);

    /// <summary>A reaction recorded a read on a register (only called when <see cref="MonitorCategory.Reads"/> is set).</summary>
    void ReadRecorded(Register register, Reaction reaction, bool newDependency);

    /// <summary>A reaction subscribed to a register for the first time since it was last unsubscribed.</summary>
    void DependencyAdded(Register register, Reaction reaction);

    /// <summary>A reaction unsubscribed from a register.</summary>
    void DependencyRemoved(Register register, Reaction reaction, MonitorDependencyRemoval reason);

    /// <summary>A reaction was created on a reactor.</summary>
    void ReactionCreated(Reaction reaction, MonitorReactionKind kind, Register computedRegister);

    /// <summary>A reaction's queue state or timing changed.</summary>
    void ReactionQueued(
        Reaction reaction,
        Scheduler scheduler,
        MonitorQueueCause cause,
        MonitorQueueChange change,
        Register sourceRegister,
        long delayMs,
        long startAtMs,
        long suspendUntilMs,
        long dueMs);

    /// <summary>A reaction run started.</summary>
    void ReactionStarted(Reaction reaction, int run, bool nested, bool detaching);

    /// <summary>A reaction run finished.</summary>
    void ReactionFinished(Reaction reaction, int run, bool nested, long durationTicks, bool threw, int dependenciesKept, int dependenciesDropped);

    /// <summary>A reaction was disposed.</summary>
    void ReactionDisposed(Reaction reaction, Reactor reactor);

    /// <summary>A reaction threw an exception.</summary>
    void ReactionException(Reaction reaction, int run, Exception exception);

    /// <summary><see cref="Reaction.Execute"/> was called.</summary>
    void ReactionExecuted(Reaction reaction, bool mergedIntoOuterRun);

    /// <summary>Recording was paused or resumed for the running reaction.</summary>
    void PauseChanged(Reaction reaction, bool paused);

    /// <summary>A reactor was created.</summary>
    void ReactorCreated(Reactor reactor, Scheduler scheduler, bool keepAlive, bool disposedAtBirth);

    /// <summary>A reactor was disposed.</summary>
    void ReactorDisposed(Reactor reactor, bool fromShutdown);

    /// <summary>A reactor was cleared.</summary>
    void ReactorCleared(Reactor reactor, int reactionsDisposed);

    /// <summary>A weak reactor (<c>keepAlive: false</c>) was collected by the GC and pruned.</summary>
    void WeakReactorCollected(WeakReference<Reactor> handle, Scheduler scheduler);

    /// <summary>A scheduler was created and installed.</summary>
    void SchedulerCreated(Scheduler scheduler, MonitorSchedulerKind kind, string name, int ownerThreadId, bool isDefault);

    /// <summary>A scheduler started running a reaction turn.</summary>
    void SchedulerTurnStarted(Scheduler scheduler, Reaction reaction);

    /// <summary>A scheduler finished running a reaction turn.</summary>
    void SchedulerTurnFinished(Scheduler scheduler, Reaction reaction, long durationTicks);

    /// <summary>A scheduler shutdown was requested or finished.</summary>
    void SchedulerShutdown(Scheduler scheduler, bool finished);

    /// <summary>An unhandled exception was reported through <see cref="Reactive.UnhandledException"/>.</summary>
    void UnhandledException(Reaction reaction, Exception exception);
}

internal readonly struct QueueCauseScope : IDisposable
{
    readonly bool _active;
    readonly MonitorQueueCause _prevCause;
    readonly Register _prevRegister;
    readonly long _prevDelayMs;

    internal QueueCauseScope(MonitorQueueCause cause, Register sourceRegister, long delayMs)
    {
        _active = true;
        _prevCause = MonitorHooks.QueueCause;
        _prevRegister = MonitorHooks.QueueSourceRegister;
        _prevDelayMs = MonitorHooks.QueueDelayMs;
        MonitorHooks.QueueCause = cause;
        MonitorHooks.QueueSourceRegister = sourceRegister;
        MonitorHooks.QueueDelayMs = delayMs;
    }

    public void Dispose()
    {
        if (!_active) return;
        MonitorHooks.QueueCause = _prevCause;
        MonitorHooks.QueueSourceRegister = _prevRegister;
        MonitorHooks.QueueDelayMs = _prevDelayMs;
    }
}

internal static class MonitorHooks
{
    [ThreadStatic] internal static MonitorQueueCause QueueCause;
    [ThreadStatic] internal static Register QueueSourceRegister;
    [ThreadStatic] internal static long QueueDelayMs;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static QueueCauseScope BeginQueueCause(MonitorQueueCause cause, Register sourceRegister = null, long delayMs = 0)
        => Reactive.Monitor != null ? new QueueCauseScope(cause, sourceRegister, delayMs) : default;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static QueueCauseScope BeginQueueCauseIfUnset(MonitorQueueCause cause, long delayMs = 0)
        => Reactive.Monitor != null && QueueCause == MonitorQueueCause.Unspecified
            ? new QueueCauseScope(cause, null, delayMs)
            : default;

    internal static void RegisterCreated(IReactiveMonitor m, Register register, MonitorRegisterKind kind, Register owner, object key)
    {
        if ((m.Categories & MonitorCategory.Lifecycle) == 0) return;
        try { m.RegisterCreated(register, kind, owner, key); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void RegisterCreated<T>(IReactiveMonitor m, Register<T> register, T initialValue)
    {
        if ((m.Categories & MonitorCategory.Lifecycle) == 0) return;
        try { m.RegisterCreated(register, initialValue); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void RegisterNamed(IReactiveMonitor m, Register register, string name)
    {
        if ((m.Categories & MonitorCategory.Lifecycle) == 0) return;
        try { m.RegisterNamed(register, name); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void RegisterWritten<T>(IReactiveMonitor m, Register<T> register, bool changed, T oldValue, T newValue)
    {
        var need = changed ? MonitorCategory.Writes : MonitorCategory.EqualWrites;
        if ((m.Categories & need) == 0) return;
        try { m.RegisterWritten(register, changed, oldValue, newValue); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void RegisterTriggered(IReactiveMonitor m, Register register, IReadOnlyCollection<Reaction> listeners)
    {
        if ((m.Categories & MonitorCategory.Writes) == 0) return;
        try { m.RegisterTriggered(register, listeners); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void ReadRecorded(IReactiveMonitor m, Register register, Reaction reaction, bool newDependency)
    {
        if ((m.Categories & MonitorCategory.Reads) == 0) return;
        try { m.ReadRecorded(register, reaction, newDependency); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void DependencyAdded(IReactiveMonitor m, Register register, Reaction reaction)
    {
        if ((m.Categories & MonitorCategory.Dependencies) == 0) return;
        try { m.DependencyAdded(register, reaction); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void DependencyRemoved(IReactiveMonitor m, Register register, Reaction reaction, MonitorDependencyRemoval reason)
    {
        if ((m.Categories & MonitorCategory.Dependencies) == 0) return;
        try { m.DependencyRemoved(register, reaction, reason); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void ReactionCreated(IReactiveMonitor m, Reaction reaction, MonitorReactionKind kind, Register computedRegister)
    {
        if ((m.Categories & MonitorCategory.Lifecycle) == 0) return;
        try { m.ReactionCreated(reaction, kind, computedRegister); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void ReactionQueued(
        IReactiveMonitor m,
        Reaction reaction,
        Scheduler scheduler,
        MonitorQueueCause cause,
        MonitorQueueChange change,
        Register sourceRegister,
        long delayMs,
        long startAtMs,
        long suspendUntilMs,
        long dueMs)
    {
        if ((m.Categories & MonitorCategory.Queue) == 0) return;
        try { m.ReactionQueued(reaction, scheduler, cause, change, sourceRegister, delayMs, startAtMs, suspendUntilMs, dueMs); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void ReactionStarted(IReactiveMonitor m, Reaction reaction, int run, bool nested, bool detaching)
    {
        if ((m.Categories & MonitorCategory.Runs) == 0) return;
        try { m.ReactionStarted(reaction, run, nested, detaching); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void ReactionFinished(IReactiveMonitor m, Reaction reaction, int run, bool nested, long durationTicks, bool threw, int kept, int dropped)
    {
        if ((m.Categories & MonitorCategory.Runs) == 0) return;
        try { m.ReactionFinished(reaction, run, nested, durationTicks, threw, kept, dropped); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void ReactionDisposed(IReactiveMonitor m, Reaction reaction, Reactor reactor)
    {
        if ((m.Categories & MonitorCategory.Lifecycle) == 0) return;
        try { m.ReactionDisposed(reaction, reactor); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void ReactionException(IReactiveMonitor m, Reaction reaction, int run, Exception exception)
    {
        if ((m.Categories & MonitorCategory.Runs) == 0) return;
        try { m.ReactionException(reaction, run, exception); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void ReactionExecuted(IReactiveMonitor m, Reaction reaction, bool mergedIntoOuterRun)
    {
        if ((m.Categories & MonitorCategory.Runs) == 0) return;
        try { m.ReactionExecuted(reaction, mergedIntoOuterRun); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void PauseChanged(IReactiveMonitor m, Reaction reaction, bool paused)
    {
        if ((m.Categories & MonitorCategory.Pause) == 0) return;
        try { m.PauseChanged(reaction, paused); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void ReactorCreated(IReactiveMonitor m, Reactor reactor, Scheduler scheduler, bool keepAlive, bool disposedAtBirth)
    {
        if ((m.Categories & MonitorCategory.Lifecycle) == 0) return;
        try { m.ReactorCreated(reactor, scheduler, keepAlive, disposedAtBirth); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void ReactorDisposed(IReactiveMonitor m, Reactor reactor, bool fromShutdown)
    {
        if ((m.Categories & MonitorCategory.Lifecycle) == 0) return;
        try { m.ReactorDisposed(reactor, fromShutdown); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void ReactorCleared(IReactiveMonitor m, Reactor reactor, int reactionsDisposed)
    {
        if ((m.Categories & MonitorCategory.Lifecycle) == 0) return;
        try { m.ReactorCleared(reactor, reactionsDisposed); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void WeakReactorCollected(IReactiveMonitor m, WeakReference<Reactor> handle, Scheduler scheduler)
    {
        if ((m.Categories & MonitorCategory.Lifecycle) == 0) return;
        try { m.WeakReactorCollected(handle, scheduler); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void SchedulerCreated(IReactiveMonitor m, Scheduler scheduler, MonitorSchedulerKind kind, string name, int ownerThreadId, bool isDefault)
    {
        if ((m.Categories & MonitorCategory.Lifecycle) == 0) return;
        try { m.SchedulerCreated(scheduler, kind, name, ownerThreadId, isDefault); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void SchedulerTurnStarted(IReactiveMonitor m, Scheduler scheduler, Reaction reaction)
    {
        if ((m.Categories & MonitorCategory.Scheduler) == 0) return;
        try { m.SchedulerTurnStarted(scheduler, reaction); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void SchedulerTurnFinished(IReactiveMonitor m, Scheduler scheduler, Reaction reaction, long durationTicks)
    {
        if ((m.Categories & MonitorCategory.Scheduler) == 0) return;
        try { m.SchedulerTurnFinished(scheduler, reaction, durationTicks); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void SchedulerShutdown(IReactiveMonitor m, Scheduler scheduler, bool finished)
    {
        if ((m.Categories & MonitorCategory.Lifecycle) == 0) return;
        try { m.SchedulerShutdown(scheduler, finished); }
        catch { Reactive.OnMonitorException(m); }
    }

    internal static void UnhandledException(IReactiveMonitor m, Reaction reaction, Exception exception)
    {
        if ((m.Categories & MonitorCategory.Runs) == 0) return;
        try { m.UnhandledException(reaction, exception); }
        catch { Reactive.OnMonitorException(m); }
    }
}
