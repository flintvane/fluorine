namespace Fluorine;

internal interface IUnregisterMe
{
    void RegisterUnlistened(Unregister reg);
}

internal class Unregister(IUnregisterMe owner) : Register
{
    protected override object SyncRoot => owner;
    
    internal override bool RemoveListener(Reaction reaction)
    {
        if (reaction == null)
            return false;
        lock (SyncRoot)
        {
            if (!RemoveListenerLocked(reaction))
                return false;
            if (_listeners.Count == 0)
                owner.RegisterUnlistened(this);
            return true;
        }
    }
}

internal class Unregister<K>(IUnregisterMe owner, K value) : Unregister(owner)
{
    public K Value => value;
}

internal class LockedUnregister<TK>(IUnregisterMe owner, object lockOn, TK value) : Unregister<TK>(owner,value)
{
    protected override object SyncRoot => lockOn;
}