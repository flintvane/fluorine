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
        => StartAtTime(Scheduler.Later(ts));

    internal Timing StartAtTime(long at)
        => new(Math.Min(at, StartAt),SuspendUntil);

    public Timing SuspendFor(TimeSpan ts) 
        => SuspendUntilTime(Scheduler.Later(ts));

    internal Timing SuspendUntilTime(long until)
        => new(StartAt, Math.Max(until, SuspendUntil));

    /// <summary>
    /// The timing of the run that detaches a disposed reaction: queued to start at <paramref name="now"/>,
    /// no longer suspended (semantics.md 16.10).
    /// </summary>
    internal static Timing Detaching(long now) => new(now, long.MinValue);
}