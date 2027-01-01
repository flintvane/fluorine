using System;
using System.Collections.Generic;

namespace Fluorine;

/// <summary>
/// The base class for anything a reaction can depend on. Reach for it directly for a
/// register without a value, such as a signal: call <see cref="RecordRead"/> where the state is read
/// and <see cref="TriggerReactions"/> where it changes.
/// </summary>
/// <remarks>
/// A register remembers which reactions have read it and triggers exactly those.
/// Registers can be inherited, and reading and triggering can be done from any thread.
/// For a register that holds a value, use <see cref="Register{T}"/>.
/// </remarks>
/// <example>
/// <code>
/// // A signal register: no value, only "something happened".
/// var refresh = new Register { Name = "refresh" };
/// reactor.Add(() =&gt;
/// {
///     refresh.RecordRead();
///     ReloadList();
/// });
/// refresh.TriggerReactions();   // queues the reaction again
/// </code>
/// </example>
public class Register
{
    internal readonly HashSet<Reaction> _listeners = [];
    string _name;

    /// <summary>
    /// Creates a signal register without a value.
    /// </summary>
    public Register() : this(false)
    {
    }

    /// <summary>
    /// Base constructor for derived registers that emit their own creation event.
    /// </summary>
    protected Register(bool suppressMonitor)
    {
        if (suppressMonitor)
            return;
        var m = Reactive.Monitor;
        if (m != null)
        {
            var type = GetType();
            var kind = type == typeof(Register)
                ? MonitorRegisterKind.Signal
                : type.Assembly == typeof(Register).Assembly
                    ? MonitorRegisterKind.Collection
                    : MonitorRegisterKind.Custom;
            MonitorHooks.RegisterCreated(m, this, kind, null, null);
        }
    }

    /// <summary>
    /// A name for logs and debugging. It has no effect on behavior.
    /// </summary>
    /// <remarks>The name is kept as set.</remarks>
    public string Name
    {
        get => _name;
        set
        {
            _name = value;
            var m = Reactive.Monitor;
            if (m != null)
                MonitorHooks.RegisterNamed(m, this, value);
        }
    }

    /// <summary>
    /// Subscribes the running reaction to this register, so that a later
    /// <see cref="TriggerReactions"/> runs that reaction again.
    /// </summary>
    /// <remarks>
    /// The read goes to <see cref="Reaction.Current"/> while <see cref="Reaction.IsRecording"/> is true.
    /// Outside a reaction, and while the reaction is paused, the call does nothing.
    /// It can be called from any thread.
    /// </remarks>
    public void RecordRead() => Scheduler.Current?.Recording?.Subscribe(this);

    // Listener operations lock this. A derived register may share another object's lock.
    /// <summary>
    /// The object this register locks for its listener operations.
    /// </summary>
    /// <remarks>
    /// The default is the register itself. A derived register can return another object's lock,
    /// so that a register inside a larger structure shares that structure's critical section.
    /// </remarks>
    protected virtual object SyncRoot => this;

    /// <summary>
    /// Triggers every reaction that has read this register. Call it after changing the state the
    /// register stands for.
    /// </summary>
    /// <remarks>
    /// Each connected reaction is queued on its own scheduler; none runs inline.
    /// <see cref="Register{T}"/> calls it for you when a write changes the value.
    /// It can be called from any thread.
    /// </remarks>
    public void TriggerReactions()
    {
        lock (SyncRoot)
        {
            if (_listeners.Count == 0)
                return;

            var m = Reactive.Monitor;
            if (m != null)
                MonitorHooks.RegisterTriggered(m, this, _listeners);

            // Trigger only requeues: it never runs a reaction, and every listener add or
            // remove takes this same lock, so the set cannot change during the loop.
            using (MonitorHooks.BeginQueueCause(MonitorQueueCause.Register, this))
            {
                foreach (var listener in _listeners)
                    listener.Trigger();
            }
        }
    }

    internal virtual bool AddListener(Reaction reaction)
    {
        if (reaction == null)
            return false;
        lock (SyncRoot)
            return AddListenerLocked(reaction);
    }

    internal virtual bool RemoveListener(Reaction reaction)
    {
        if (reaction == null)
            return false;
        lock (SyncRoot)
            return RemoveListenerLocked(reaction);
    }

    // Caller holds SyncRoot.
    /// <summary>
    /// Adds <paramref name="reaction"/> to the listeners of this register.
    /// The caller holds <see cref="SyncRoot"/>.
    /// </summary>
    /// <param name="reaction">The reaction to add.</param>
    /// <returns>True when the reaction was not a listener yet.</returns>
    protected bool AddListenerLocked(Reaction reaction) 
        => _listeners.Add(reaction);

    // Caller holds SyncRoot.
    /// <summary>
    /// Removes <paramref name="reaction"/> from the listeners of this register.
    /// The caller holds <see cref="SyncRoot"/>.
    /// </summary>
    /// <param name="reaction">The reaction to remove.</param>
    /// <returns>True when the reaction was a listener.</returns>
    protected bool RemoveListenerLocked(Reaction reaction) 
        => _listeners.Remove(reaction);
}

/// <summary>
/// A register that holds one value of type <typeparamref name="T"/>. This is the everyday building
/// block: reactions that read <see cref="Value"/> run again when a write changes it.
/// </summary>
/// <remarks>
/// <para>Reading <see cref="Value"/> records a read; a write that changes the value triggers
/// the reactions that read it. A write of an equal value stores nothing and triggers nothing.
/// Equality is <see cref="object.Equals(object, object)"/>. An exception from the equality check
/// reaches the writer, and nothing is stored or triggered.</para>
/// <para>The constructors, the getter and the setter can be called from any thread, and values do
/// not tear.</para>
/// </remarks>
/// <typeparam name="T">The type of the stored value.</typeparam>
/// <example>
/// <code>
/// var name = new Register&lt;string&gt;("Ada");
/// var reactor = new Reactor(scheduler);
/// reactor.Add(() =&gt; Console.WriteLine("Hello " + name.Value));
/// name.Value = "Grace";   // the reaction runs again
/// name.Value = "Grace";   // equal value: nothing happens
/// </code>
/// </example>
public class Register<T> : Register
{
    T _value;

    /// <summary>
    /// Creates a register holding <paramref name="initial"/>.
    /// </summary>
    /// <param name="initial">The initial value. It is stored without triggering anything.</param>
    public Register(T initial) : base(true)
    {
        _value = initial;
        var m = Reactive.Monitor;
        if (m != null)
            MonitorHooks.RegisterCreated(m, this, initial);
    }

    /// <summary>
    /// Creates a register holding <c>default(T)</c>.
    /// </summary>
    public Register() : this(default(T))
    {
    }

    /// <summary>
    /// The stored value, for derived registers that specialize further.
    /// </summary>
    /// <remarks>
    /// Reading it records nothing, and setting it stores the value without comparing and without
    /// triggering. Use <see cref="Value"/> or <see cref="SetValue(T)"/> for an ordinary read or write.
    /// </remarks>
    protected T StoredValue
    {
        get
        {
            lock (this)
                return _value;
        }
        set
        {
            T oldValue;
            lock (this)
            {
                oldValue = _value;
                _value = value;
            }
            var m = Reactive.Monitor;
            if (m != null)
                MonitorHooks.RegisterWritten(m, this, true, oldValue, value);
        }
    }

    /// <summary>
    /// The current value. Reading it inside a reaction subscribes that reaction to this register;
    /// assigning it writes.
    /// </summary>
    /// <remarks>
    /// The getter records a read and then returns the stored value. The setter compares the new value
    /// with the stored one using <see cref="object.Equals(object, object)"/>: an equal value stores
    /// nothing and triggers nothing; a different value is stored and triggers every reaction that read
    /// this register. Both can be called from any thread.
    /// </remarks>
    /// <value>The stored value.</value>
    public T Value
    {
        get
        {
            RecordRead();
            lock (this)
                return _value;
        }
        set => Write(value);
    }

    /// <summary>
    /// Writes <paramref name="newValue"/> like the <see cref="Value"/> setter, and tells whether
    /// the value changed.
    /// </summary>
    /// <remarks>Records no read.</remarks>
    /// <param name="newValue">The value to store.</param>
    /// <returns>True when the value was different and has been stored; false when it was equal.</returns>
    public bool SetValue(T newValue)
    {
        return Write(newValue);
    }


    bool Write(T newValue)
    {
        T snapshot;
        lock (this)
            snapshot = _value;
        return Write(newValue, snapshot);
    }
        
    /// <summary>
    /// Writes <paramref name="newValue"/> like <see cref="SetValue(T)"/>, and hands back the value
    /// it replaced, for example to dispose it.
    /// </summary>
    /// <remarks>
    /// <paramref name="oldValue"/> is set also when the method returns false. The method records no
    /// read, so <paramref name="oldValue"/> is an untracked read: use it to release the old value,
    /// not for control flow in a reaction.
    /// </remarks>
    /// <param name="newValue">The value to store.</param>
    /// <param name="oldValue">The value the register held before the call.</param>
    /// <returns>True when the value was different and has been stored; false when it was equal.</returns>
    /// <example>
    /// <code>
    /// if (connection.SetValue(Open(), out var previous))
    ///     previous?.Dispose();
    /// </code>
    /// </example>
    public bool SetValue(T newValue, out T oldValue)
    {
        lock (this)
            oldValue = _value;
        return Write(newValue, oldValue);
    }

    // EqualityComparer<T>.Default matches object.Equals for these value types, and it does
    // not box. A struct with its own Equals(object) or IEquatable<T> stays on object.Equals
    // (semantics-cs.md 1.16): the two can disagree, and the register must follow object.Equals.
    static readonly bool UseDefaultComparer = ComparerMatchesObjectEquals();

    static bool ComparerMatchesObjectEquals()
    {
        var type = typeof(T);
        return type.IsPrimitive
            || type.IsEnum
            || type == typeof(decimal)
            || type == typeof(Guid)
            || type == typeof(DateTime)
            || type == typeof(DateTimeOffset)
            || type == typeof(TimeSpan);
    }

    private bool Write(T newValue, T snapshot)
    {
        if (ValuesEqual(newValue, snapshot))
        {
            var mEq = Reactive.Monitor;
            if (mEq != null)
                MonitorHooks.RegisterWritten(mEq, this, false, snapshot, newValue);
            return false;
        }
        lock (this)
            _value = newValue;
        var m = Reactive.Monitor;
        if (m != null)
            MonitorHooks.RegisterWritten(m, this, true, snapshot, newValue);
        TriggerReactions();
        return true;
    }

    static bool ValuesEqual(T newValue, T snapshot)
    {
        if (UseDefaultComparer)
            return EqualityComparer<T>.Default.Equals(newValue, snapshot);
        return object.Equals(newValue, snapshot);
    }
}