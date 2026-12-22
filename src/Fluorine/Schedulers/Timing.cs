using System;

namespace Fluorine;

internal readonly struct Timing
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

    public override string ToString() 
        => $"start: {StartAt}, suspend-until: {SuspendUntil}, EffectiveStart: {EffectiveStart}";

    public bool Queued => StartAt < long.MaxValue;
    public static Timing Unscheduled => new( long.MaxValue, long.MinValue);
    
    internal Timing(long a, long s)
    {
        StartAt = a;
        SuspendUntil = s;
    }
}

internal struct TimingChange
{
    internal readonly bool Merge;
    private long startAt=long.MaxValue;  
    private long suspendUntil = long.MinValue;

    internal TimingChange(bool merge, long startAt, long suspendUntil)
    {
        this.Merge = merge;
        this.startAt = startAt;
        this.suspendUntil = suspendUntil;
    }

    public override string ToString() =>
        Merge ? $"merge start-at: {startAt}, suspend-until: {suspendUntil}"
            : $"set start-at: {startAt}, suspend-until: {suspendUntil}";

    public static TimingChange StartIn(TimeSpan ts) 
        => new(true,Scheduler.Later(ts),long.MinValue);

    public static TimingChange SuspendFor(TimeSpan ts) 
        => new(true,long.MaxValue,Scheduler.Later(ts));
    
    /// <summary>
    /// The timing of the run that detaches a disposed reaction: queued to start immediately,
    /// no longer suspended (semantics.md 16.10). Position it far in the past will do the same 
    /// </summary>
    public static TimingChange Immediate => new(false, long.MinValue, long.MinValue);
    public static TimingChange Unschedule => new(false, long.MaxValue, long.MinValue);
    
    public static Timing operator %(Timing a, TimingChange b)
    {
        var newStart=b.startAt;
        var newSuspend = b.suspendUntil;
        if (b.Merge)
        {
            newStart = Math.Min(a.StartAt, newStart);
            newSuspend = Math.Max(newSuspend, a.SuspendUntil);
        }
        return new Timing(newStart, newSuspend);
    }
}
