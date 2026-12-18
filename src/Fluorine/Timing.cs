using System;

namespace Fluorine;

readonly struct Timing
{
    /// <summary>
    /// long.MaxValue = don't start
    /// past tick = immediately
    /// future tick = at that tick
    /// </summary>
    internal readonly long StartAt;

    /// <summary>
    /// long.MinValue = not suspended
    /// nr = at tick
    /// </summary>
    internal readonly long SuspendUntil;
        
    public long EffectiveStart => Math.Max(StartAt, SuspendUntil);
    public bool Queued => StartAt < long.MaxValue;

    public static Timing Unscheduled => new(long.MaxValue, long.MinValue);

    private Timing(long a, long s)
    {
        StartAt = a;
        SuspendUntil = s;
    }
        
    public Timing StartIn(TimeSpan ts) 
        => new(Math.Min(Scheduler.Later(ts), StartAt),SuspendUntil);

    public Timing SuspendFor(TimeSpan ts) 
        => new(StartAt,Math.Max(Scheduler.Later(ts),SuspendUntil));
}