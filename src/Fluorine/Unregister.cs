namespace Fluorine;

internal interface IUnregisterMe
{
    void RegisterUnlistened(Unregister reg);
}

internal class Unregister : Register
{
    readonly IUnregisterMe _owner;

    internal Unregister(IUnregisterMe owner) : this(owner, false)
    {
    }

    protected Unregister(IUnregisterMe owner, bool suppressMonitor) : base(true)
    {
        _owner = owner;
        if (!suppressMonitor)
        {
            var m = Reactive.Monitor;
            if (m != null)
                MonitorHooks.RegisterCreated(m, this, MonitorRegisterKind.Shadow, owner as Register, null);
        }
    }

    protected override object SyncRoot => _owner;

    internal override bool RemoveListener(Reaction reaction)
    {
        if (reaction == null)
            return false;
        bool unlistened;
        lock (SyncRoot)
        {
            if (!RemoveListenerLocked(reaction))
                return false;
            unlistened = _listeners.Count == 0;
            if (unlistened)
                _owner.RegisterUnlistened(this);
        }
        if (unlistened)
        {
            var m = Reactive.Monitor;
            if (m != null)
                MonitorHooks.DependencyRemoved(m, this, reaction, MonitorDependencyRemoval.Unlistened);
        }
        return true;
    }
}

internal class Unregister<K> : Unregister
{
    readonly K _value;

    internal Unregister(IUnregisterMe owner, K value) : base(owner, true)
    {
        _value = value;
        var m = Reactive.Monitor;
        if (m != null)
            MonitorHooks.RegisterCreated(m, this, MonitorRegisterKind.Shadow, owner as Register, value);
    }

    public K Value => _value;
}

internal class LockedUnregister<TK>(IUnregisterMe owner, object lockOn, TK value) : Unregister<TK>(owner, value)
{
    protected override object SyncRoot => lockOn;
}

internal sealed class ShadowRegister : Register
{
    internal ShadowRegister(Register owner, string key) : base(true)
    {
        var m = Reactive.Monitor;
        if (m != null)
            MonitorHooks.RegisterCreated(m, this, MonitorRegisterKind.Shadow, owner, key);
    }
}