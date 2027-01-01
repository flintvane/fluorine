using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Fluorine.Monitoring.Protocol;
using Google.Protobuf;

namespace Fluorine.Monitoring;

/// <summary>
/// Base class for protobuf monitors. Assigns 64-bit ids via <see cref="ConditionalWeakTable{TKey,TValue}"/>,
/// encodes every event into protobuf messages containing only primitive ids, numbers and strings (never
/// holding strong references to Fluorine objects, user values, delegates or exceptions), buffers recent
/// encoded bytes in a ring buffer, and dispatches them asynchronously on a background writer thread.
/// </summary>
public abstract class ProtobufMonitorBase : IReactiveMonitor, IDisposable
{
    sealed class IdBox(ulong id)
    {
        public readonly ulong Id = id;
    }

    internal readonly struct BufferedEvent(ulong sequence, byte[] delimitedBytes)
    {
        public readonly ulong Sequence = sequence;
        public readonly byte[] DelimitedBytes = delimitedBytes;
    }

    readonly MonitorOptions _options;
    readonly long _startTimestamp = Stopwatch.GetTimestamp();
    readonly long _startUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    readonly string _sessionId = Guid.NewGuid().ToString("N");

    // Object -> id: weak keys only, never keeps Fluorine objects alive.
    readonly ConditionalWeakTable<object, IdBox> _ids = new();
    readonly ConditionalWeakTable<WeakReference<Reactor>, IdBox> _weakReactorIds = new();

    // Id -> WeakReference for viewer trigger commands: never keeps Fluorine objects alive.
    readonly ConcurrentDictionary<ulong, WeakReference<Reaction>> _reactionsById = new();
    readonly ConcurrentDictionary<ulong, WeakReference<Register>> _registersById = new();
    int _weakLookupAdds;

    long _nextId;
    long _sequence;

    // Async writer queue: holds only Envelope instances (primitives & strings, zero Fluorine refs).
    readonly ConcurrentQueue<Envelope> _queue = new();
    readonly SemaphoreSlim _signal = new(0);
    int _queueCount;
    long _droppedCount;
    long _firstLostSequence;

    // Ring buffer of already-encoded delimited protobuf bytes.
    readonly object _ringLock = new();
    readonly BufferedEvent[] _ring;
    int _ringHead;
    int _ringCount;

    readonly Thread _writerThread;
    volatile bool _disposed;
    readonly ManualResetEventSlim _writerStopped = new(false);

    /// <summary>Creates the monitor and starts its background writer thread.</summary>
    protected ProtobufMonitorBase(MonitorOptions options)
    {
        _options = options ?? new MonitorOptions();
        if (_options.RingBufferCapacity > 0)
            _ring = new BufferedEvent[_options.RingBufferCapacity];

        _writerThread = new Thread(WriterLoop)
        {
            IsBackground = true,
            Name = "Fluorine.Monitor.Writer"
        };
        _writerThread.Start();
    }

    /// <inheritdoc/>
    public MonitorCategory Categories => _options.Categories;

    /// <summary>Options active on this monitor.</summary>
    public MonitorOptions Options => _options;

    /// <summary>Creates a <see cref="Hello"/> envelope describing this monitoring session.</summary>
    protected Envelope CreateHelloEnvelope()
    {
        var libVersion = typeof(Register).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                         ?? typeof(Register).Assembly.GetName().Version?.ToString()
                         ?? "0.0.0";
        return new Envelope
        {
            Sequence = 0,
            TimeNs = ElapsedNs(),
            ThreadId = (uint)Environment.CurrentManagedThreadId,
            SchedulerId = 0,
            Hello = new Hello
            {
                ProtocolVersion = 1,
                LibraryVersion = libVersion,
                Platform = "csharp",
                RuntimeVersion = Environment.Version.ToString(),
                StartUnixMs = _startUnixMs,
                SessionId = _sessionId,
                ValuesIncluded = (_options.Categories & MonitorCategory.Values) != 0,
                Categories = (ulong)_options.Categories
            }
        };
    }

    /// <summary>Encodes an envelope as a varint length-delimited byte array.</summary>
    internal static byte[] EncodeDelimited(IMessage message)
    {
        var bodySize = message.CalculateSize();
        var prefixSize = CodedOutputStream.ComputeLengthSize(bodySize);
        var buffer = new byte[prefixSize + bodySize];
        using (var cos = new CodedOutputStream(buffer))
        {
            cos.WriteLength(bodySize);
            message.WriteTo(cos);
        }
        return buffer;
    }

    /// <summary>
    /// Called on the background writer thread for each encoded event after it has been stored in the ring buffer.
    /// </summary>
    protected abstract void OnEncodedEvent(ulong sequence, byte[] delimitedBytes);

    /// <summary>Called on the background writer thread when the monitor is shutting down.</summary>
    protected virtual void OnWriterStopping(byte[] sessionEndBytes)
    {
    }

    /// <summary>
    /// Returns a snapshot of the ring buffer while running <paramref name="onSnapshot"/> under the ring lock,
    /// so a live sink can be registered atomically without missing or duplicating events.
    /// </summary>
    internal BufferedEvent[] SnapshotRingLocked(Action onSnapshot = null)
    {
        lock (_ringLock)
        {
            onSnapshot?.Invoke();
            if (_ring == null || _ringCount == 0)
                return Array.Empty<BufferedEvent>();

            var result = new BufferedEvent[_ringCount];
            var start = (_ringHead - _ringCount + _ring.Length) % _ring.Length;
            for (var i = 0; i < _ringCount; i++)
                result[i] = _ring[(start + i) % _ring.Length];
            return result;
        }
    }

    /// <summary>Waits until all currently queued events have been processed by the writer thread.</summary>
    public void Flush(int timeoutMs = 5000)
    {
        if (_disposed)
        {
            _writerStopped.Wait(timeoutMs);
            return;
        }

        using var done = new ManualResetEventSlim(false);
        var marker = new Envelope { Sequence = 0 };
        _flushCallbacks.Enqueue(done);
        _queue.Enqueue(marker);
        Interlocked.Increment(ref _queueCount);
        _signal.Release();
        done.Wait(timeoutMs);
    }

    readonly ConcurrentQueue<ManualResetEventSlim> _flushCallbacks = new();

    void WriterLoop()
    {
        try
        {
            while (true)
            {
                _signal.Wait();

                // Drain any pending dropped-event notice first.
                var dropped = Interlocked.Exchange(ref _droppedCount, 0);
                if (dropped > 0)
                {
                    var firstLost = (ulong)Interlocked.Exchange(ref _firstLostSequence, 0);
                    var dropEnv = new Envelope
                    {
                        Sequence = (ulong)Interlocked.Increment(ref _sequence),
                        TimeNs = ElapsedNs(),
                        ThreadId = (uint)Environment.CurrentManagedThreadId,
                        EventsDropped = new EventsDropped
                        {
                            Count = (ulong)dropped,
                            FirstLostSequence = firstLost
                        }
                    };
                    PublishEncoded(dropEnv);
                }

                while (_queue.TryDequeue(out var env))
                {
                    Interlocked.Decrement(ref _queueCount);
                    if (env.EventCase == Envelope.EventOneofCase.None)
                    {
                        if (_flushCallbacks.TryDequeue(out var cb))
                            cb.Set();
                        continue;
                    }
                    PublishEncoded(env);
                }

                if (_disposed && _queue.IsEmpty)
                    break;
            }

            var endEnv = new Envelope
            {
                Sequence = (ulong)Interlocked.Increment(ref _sequence),
                TimeNs = ElapsedNs(),
                ThreadId = (uint)Environment.CurrentManagedThreadId,
                SessionEnd = new SessionEnd { Reason = SessionEnd.Types.Reason.MonitorDetached }
            };
            var endBytes = EncodeDelimited(endEnv);
            OnWriterStopping(endBytes);
        }
        catch
        {
            // Never crash the host process from the background writer.
            if (ReferenceEquals(Reactive.Monitor, this))
                Reactive.Monitor = null;
        }
        finally
        {
            while (_flushCallbacks.TryDequeue(out var cb))
                cb.Set();
            _writerStopped.Set();
        }
    }

    void PublishEncoded(Envelope env)
    {
        var bytes = EncodeDelimited(env);
        if (_ring != null)
        {
            lock (_ringLock)
            {
                _ring[_ringHead] = new BufferedEvent(env.Sequence, bytes);
                _ringHead = (_ringHead + 1) % _ring.Length;
                if (_ringCount < _ring.Length)
                    _ringCount++;
                OnEncodedEvent(env.Sequence, bytes);
            }
        }
        else
        {
            OnEncodedEvent(env.Sequence, bytes);
        }
    }

    void Enqueue(Envelope env)
    {
        if (_disposed) return;

        var seq = (ulong)Interlocked.Increment(ref _sequence);
        if (Volatile.Read(ref _queueCount) >= _options.QueueCapacity)
        {
            Interlocked.CompareExchange(ref _firstLostSequence, (long)seq, 0);
            Interlocked.Increment(ref _droppedCount);
            return;
        }

        env.Sequence = seq;
        _queue.Enqueue(env);
        Interlocked.Increment(ref _queueCount);
        _signal.Release();
    }

    /// <summary>
    /// Executes a viewer <see cref="Command"/> using weak id lookup and the library's public trigger methods,
    /// returning a <see cref="CommandResult"/>. Never blocks holding monitor locks.
    /// </summary>
    public CommandResult ExecuteCommand(Command command)
    {
        if (command == null)
            return new CommandResult { Ok = false, Error = "null command" };

        switch (command.CommandCase)
        {
            case Command.CommandOneofCase.TriggerReaction:
            {
                var id = command.TriggerReaction.ReactionId;
                if (_reactionsById.TryGetValue(id, out var weak) && weak.TryGetTarget(out var reaction))
                {
                    if (reaction.Disposing)
                        return new CommandResult { RequestId = command.RequestId, Ok = false, Error = $"reaction {id} is disposed" };
                    reaction.Trigger();
                    return new CommandResult { RequestId = command.RequestId, Ok = true };
                }
                return new CommandResult { RequestId = command.RequestId, Ok = false, Error = $"unknown or collected reaction id {id}" };
            }
            case Command.CommandOneofCase.TriggerRegister:
            {
                var id = command.TriggerRegister.RegisterId;
                if (_registersById.TryGetValue(id, out var weak) && weak.TryGetTarget(out var register))
                {
                    register.TriggerReactions();
                    return new CommandResult { RequestId = command.RequestId, Ok = true };
                }
                return new CommandResult { RequestId = command.RequestId, Ok = false, Error = $"unknown or collected register id {id}" };
            }
            default:
                return new CommandResult { RequestId = command.RequestId, Ok = false, Error = "unknown command" };
        }
    }

    /// <summary>Creates a <see cref="CommandResult"/> envelope ready to send back to a viewer.</summary>
    protected Envelope CreateCommandResultEnvelope(CommandResult result) => new()
    {
        Sequence = (ulong)Interlocked.Increment(ref _sequence),
        TimeNs = ElapsedNs(),
        ThreadId = (uint)Environment.CurrentManagedThreadId,
        CommandResult = result
    };

    long ElapsedNs()
    {
        var ticks = Stopwatch.GetTimestamp() - _startTimestamp;
        return TicksToNs(ticks);
    }

    static long TicksToNs(long ticks)
        => (long)(ticks * (1_000_000_000.0 / Stopwatch.Frequency));

    ulong IdOf(object obj)
    {
        if (obj == null) return 0;
        if (_ids.TryGetValue(obj, out var box))
            return box.Id;

        var id = (ulong)Interlocked.Increment(ref _nextId);
        var created = new IdBox(id);
        // ConditionalWeakTable.GetValue handles races cleanly.
        var actual = _ids.GetValue(obj, _ => created);
        if (ReferenceEquals(actual, created))
        {
            if (obj is Reaction r)
            {
                _reactionsById[id] = new WeakReference<Reaction>(r);
                MaybePruneWeakLookups();
            }
            else if (obj is Register reg)
            {
                _registersById[id] = new WeakReference<Register>(reg);
                MaybePruneWeakLookups();
            }
            else if (obj is Reactor reactor && reactor.WeakHandle != null)
            {
                _weakReactorIds.GetValue(reactor.WeakHandle, _ => actual);
            }
            else if (obj is Scheduler scheduler && (_options.Categories & MonitorCategory.Lifecycle) != 0)
            {
                Enqueue(new Envelope
                {
                    TimeNs = ElapsedNs(),
                    ThreadId = (uint)Environment.CurrentManagedThreadId,
                    SchedulerId = id,
                    SchedulerCreated = new SchedulerCreated
                    {
                        SchedulerId = id,
                        TypeName = scheduler.GetType().Name,
                        Name = scheduler.MonitorName ?? string.Empty,
                        OwnerThreadId = (uint)(scheduler._thread?.ManagedThreadId ?? 0),
                        IsDefault = ReferenceEquals(Scheduler.Default, scheduler)
                    }
                });
            }
        }
        return actual.Id;
    }

    void MaybePruneWeakLookups()
    {
        if ((Interlocked.Increment(ref _weakLookupAdds) & 255) != 0)
            return;

        foreach (var pair in _reactionsById)
        {
            if (!pair.Value.TryGetTarget(out _))
                _reactionsById.TryRemove(pair.Key, out _);
        }
        foreach (var pair in _registersById)
        {
            if (!pair.Value.TryGetTarget(out _))
                _registersById.TryRemove(pair.Key, out _);
        }
    }

    Envelope NewEnvelope() => new()
    {
        TimeNs = ElapsedNs(),
        ThreadId = (uint)Environment.CurrentManagedThreadId,
        SchedulerId = IdOf(Scheduler.Current)
    };

    ValueSnapshot MakeSnapshot<T>(T value)
    {
        if ((_options.Categories & MonitorCategory.Values) == 0)
            return null;

        if (value == null)
        {
            return new ValueSnapshot
            {
                TypeName = typeof(T).FullName ?? typeof(T).Name,
                IsNull = true
            };
        }

        string text;
        try
        {
            text = value.ToString() ?? string.Empty;
        }
        catch (Exception ex)
        {
            text = $"<ToString threw {ex.GetType().Name}>";
        }

        var max = _options.MaxValuePreviewLength;
        var truncated = false;
        if (max > 0 && text.Length > max)
        {
            text = text.Substring(0, max);
            truncated = true;
        }

        return new ValueSnapshot
        {
            TypeName = value.GetType().FullName ?? typeof(T).Name,
            Preview = text,
            IsNull = false,
            Truncated = truncated
        };
    }

    static string SafeKeyText(object key)
    {
        if (key == null) return string.Empty;
        try { return key.ToString() ?? string.Empty; }
        catch { return "<key>"; }
    }

    // ---------------------------------------------------------------- IReactiveMonitor

    /// <inheritdoc/>
    public void RegisterCreated(Register register, MonitorRegisterKind kind, Register owner, object key)
    {
        var env = NewEnvelope();
        env.RegisterCreated = new RegisterCreated
        {
            RegisterId = IdOf(register),
            Kind = (RegisterKind)kind,
            Name = register.Name ?? string.Empty,
            TypeName = register.GetType().FullName ?? register.GetType().Name,
            OwnerRegisterId = IdOf(owner),
            Key = SafeKeyText(key)
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void RegisterCreated<T>(Register<T> register, T initialValue)
    {
        var env = NewEnvelope();
        var msg = new RegisterCreated
        {
            RegisterId = IdOf(register),
            Kind = RegisterKind.Value,
            Name = register.Name ?? string.Empty,
            TypeName = typeof(T).FullName ?? typeof(T).Name
        };
        var snap = MakeSnapshot(initialValue);
        if (snap != null) msg.InitialValue = snap;
        env.RegisterCreated = msg;
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void RegisterNamed(Register register, string name)
    {
        var env = NewEnvelope();
        env.RegisterNamed = new RegisterNamed
        {
            RegisterId = IdOf(register),
            Name = name ?? string.Empty
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void RegisterWritten<T>(Register<T> register, bool changed, T oldValue, T newValue)
    {
        var env = NewEnvelope();
        var msg = new RegisterWritten
        {
            RegisterId = IdOf(register),
            Changed = changed,
            WriterReactionId = IdOf(Reaction.Current)
        };
        var oldSnap = MakeSnapshot(oldValue);
        var newSnap = MakeSnapshot(newValue);
        if (oldSnap != null) msg.OldValue = oldSnap;
        if (newSnap != null) msg.NewValue = newSnap;
        env.RegisterWritten = msg;
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void RegisterTriggered(Register register, IReadOnlyCollection<Reaction> listeners)
    {
        var env = NewEnvelope();
        var msg = new RegisterTriggered
        {
            RegisterId = IdOf(register),
            ListenerCount = (uint)listeners.Count
        };
        foreach (var l in listeners)
            msg.ReactionIds.Add(IdOf(l));
        env.RegisterTriggered = msg;
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void ReadRecorded(Register register, Reaction reaction, bool newDependency)
    {
        var env = NewEnvelope();
        env.ReadRecorded = new ReadRecorded
        {
            RegisterId = IdOf(register),
            ReactionId = IdOf(reaction),
            NewDependency = newDependency
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void DependencyAdded(Register register, Reaction reaction)
    {
        var env = NewEnvelope();
        env.DependencyAdded = new DependencyAdded
        {
            RegisterId = IdOf(register),
            ReactionId = IdOf(reaction)
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void DependencyRemoved(Register register, Reaction reaction, MonitorDependencyRemoval reason)
    {
        var env = NewEnvelope();
        env.DependencyRemoved = new DependencyRemoved
        {
            RegisterId = IdOf(register),
            ReactionId = IdOf(reaction),
            Reason = (DependencyRemoval)reason
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void ReactionCreated(Reaction reaction, MonitorReactionKind kind, Register computedRegister)
    {
        var env = NewEnvelope();
        env.ReactionCreated = new ReactionCreated
        {
            ReactionId = IdOf(reaction),
            ReactorId = IdOf(reaction._reactor),
            SchedulerId = IdOf(reaction._reactor.Scheduler),
            Name = reaction.Name ?? string.Empty,
            Kind = (ReactionKind)kind,
            LambdaName = reaction._lambdaName ?? string.Empty,
            ComputedRegisterId = IdOf(computedRegister)
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void ReactionQueued(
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
        var env = NewEnvelope();
        env.ReactionQueued = new ReactionQueued
        {
            ReactionId = IdOf(reaction),
            SchedulerId = IdOf(scheduler),
            Cause = (QueueCause)cause,
            Change = (QueueChange)change,
            RegisterId = IdOf(sourceRegister),
            DelayMs = delayMs,
            StartAtMs = startAtMs,
            SuspendUntilMs = suspendUntilMs,
            DueMs = dueMs
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void ReactionStarted(Reaction reaction, int run, bool nested, bool detaching)
    {
        var env = NewEnvelope();
        env.ReactionStarted = new ReactionStarted
        {
            ReactionId = IdOf(reaction),
            Run = (uint)run,
            Nested = nested,
            Detaching = detaching
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void ReactionFinished(Reaction reaction, int run, bool nested, long durationTicks, bool threw, int dependenciesKept, int dependenciesDropped)
    {
        var env = NewEnvelope();
        env.ReactionFinished = new ReactionFinished
        {
            ReactionId = IdOf(reaction),
            Run = (uint)run,
            Nested = nested,
            DurationNs = TicksToNs(durationTicks),
            Threw = threw,
            DependenciesKept = (uint)dependenciesKept,
            DependenciesDropped = (uint)dependenciesDropped
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void ReactionDisposed(Reaction reaction, Reactor reactor)
    {
        var env = NewEnvelope();
        env.ReactionDisposed = new ReactionDisposed
        {
            ReactionId = IdOf(reaction),
            ReactorId = IdOf(reactor)
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void ReactionException(Reaction reaction, int run, Exception exception)
    {
        var env = NewEnvelope();
        env.ReactionException = new ReactionException
        {
            ReactionId = IdOf(reaction),
            Run = (uint)run,
            ExceptionType = exception.GetType().FullName ?? exception.GetType().Name,
            Message = exception.Message ?? string.Empty,
            StackTrace = exception.StackTrace ?? string.Empty
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void ReactionExecuted(Reaction reaction, bool mergedIntoOuterRun)
    {
        var env = NewEnvelope();
        env.ReactionExecuted = new ReactionExecuted
        {
            ReactionId = IdOf(reaction),
            MergedIntoOuterRun = mergedIntoOuterRun
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void PauseChanged(Reaction reaction, bool paused)
    {
        var env = NewEnvelope();
        env.PauseChanged = new PauseChanged
        {
            ReactionId = IdOf(reaction),
            Paused = paused
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void ReactorCreated(Reactor reactor, Scheduler scheduler, bool keepAlive, bool disposedAtBirth)
    {
        var env = NewEnvelope();
        env.ReactorCreated = new ReactorCreated
        {
            ReactorId = IdOf(reactor),
            SchedulerId = IdOf(scheduler),
            KeepAlive = keepAlive,
            Name = reactor.Name ?? string.Empty,
            TypeName = reactor.GetType().FullName ?? reactor.GetType().Name,
            DisposedAtBirth = disposedAtBirth
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void ReactorDisposed(Reactor reactor, bool fromShutdown)
    {
        var env = NewEnvelope();
        env.ReactorDisposed = new ReactorDisposed
        {
            ReactorId = IdOf(reactor),
            FromShutdown = fromShutdown
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void ReactorCleared(Reactor reactor, int reactionsDisposed)
    {
        var env = NewEnvelope();
        env.ReactorCleared = new ReactorCleared
        {
            ReactorId = IdOf(reactor),
            ReactionsDisposed = (uint)reactionsDisposed
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void WeakReactorCollected(WeakReference<Reactor> handle, Scheduler scheduler)
    {
        ulong id = 0;
        if (handle != null && _weakReactorIds.TryGetValue(handle, out var box))
            id = box.Id;

        var env = NewEnvelope();
        env.WeakReactorCollected = new WeakReactorCollected
        {
            ReactorId = id,
            SchedulerId = IdOf(scheduler)
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void SchedulerTurnStarted(Scheduler scheduler, Reaction reaction)
    {
        var env = NewEnvelope();
        env.SchedulerTurnStarted = new SchedulerTurnStarted
        {
            ReactionId = IdOf(reaction)
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void SchedulerTurnFinished(Scheduler scheduler, Reaction reaction, long durationTicks)
    {
        var env = NewEnvelope();
        env.SchedulerTurnFinished = new SchedulerTurnFinished
        {
            ReactionId = IdOf(reaction),
            DurationNs = TicksToNs(durationTicks)
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void SchedulerShutdown(Scheduler scheduler, bool finished)
    {
        var env = NewEnvelope();
        env.SchedulerId = IdOf(scheduler);
        env.SchedulerShutdown = new Protocol.SchedulerShutdown
        {
            Phase = finished ? Protocol.SchedulerShutdown.Types.Phase.Finished : Protocol.SchedulerShutdown.Types.Phase.Requested
        };
        Enqueue(env);
    }

    /// <inheritdoc/>
    public void UnhandledException(Reaction reaction, Exception exception)
    {
        var env = NewEnvelope();
        env.UnhandledException = new UnhandledException
        {
            ReactionId = IdOf(reaction),
            ExceptionType = exception.GetType().FullName ?? exception.GetType().Name,
            Message = exception.Message ?? string.Empty,
            StackTrace = exception.StackTrace ?? string.Empty
        };
        Enqueue(env);
    }

    /// <summary>Stops monitoring, flushes pending events, and releases resources.</summary>
    public virtual void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (ReferenceEquals(Reactive.Monitor, this))
            Reactive.Monitor = null;
        _signal.Release();
        _writerStopped.Wait(3000);
    }
}
