namespace Fluorine;

public interface IUnregisterMe
{
    void RegisterUnlistened(Unregister reg);
}

public class Unregister(IUnregisterMe owner) : Register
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

public class Unregister<K>(IUnregisterMe owner, K value) : Unregister(owner)
{
    public K Value => value;
}