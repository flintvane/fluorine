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

internal class LockedUnregister<K>(IUnregisterMe owner, object lockOn, K value) : Unregister<K>(owner,value)
{
    protected override object SyncRoot => lockOn;
}