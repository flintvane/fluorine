using System;

namespace Fluorine;

class WeakReaction(Reaction r) : QueuedItem
{
    private readonly WeakReference<Reaction> reactionRef = new(r);
    public Reaction Reaction => reactionRef.TryGetTarget(out var r) ? r : null;
}