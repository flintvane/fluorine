using Fluorine;

namespace TimingDemo;

public partial class TimingData : AutoNotify
{
    [Reactive]
    public partial int Seconds { get; set; }

    [Reactive]
    public partial int Seconds2 { get; set; }
    
    [Reactive] public partial int Clicks { get; set; }
    
    [Reactive]
    public void IncreaseSeconds()
    {
        Reaction.RunAfter(TimeSpan.FromSeconds(5));
        _ = Clicks;
        Seconds = (int)((Scheduler.Now - startedAt) / 1000);
    }

    [Reactive]
    public void IncreaseSeconds2()
    {
        Reaction.RunNotBefore(TimeSpan.FromSeconds(5));
        _ = Clicks;
        Seconds2 = (int)((Scheduler.Now - startedAt) / 1000);
    }
    
    private long startedAt;

    internal TimingData()
    {
        startedAt = Scheduler.Now;
    }
}