using Fluorine;

namespace TimingDemo;

// The model behind the window. It has no reference to WPF; the window
// binds it as its DataContext.
//
// Two reactions show the seconds since the window started, and both read
// Clicks, which the Fetch button increases. They differ only in the timing
// call they make:
//
//   UpdatePermissive  calls RunAfter(5 s): each run queues the next run
//                     five seconds later. The counter updates at least once
//                     every five seconds, and sooner when Fetch is clicked.
//   UpdateProhibitive calls RunNotBefore(5 s): each run holds the reaction
//                     back for five seconds and queues nothing. The counter
//                     updates at most once every five seconds, however
//                     often Fetch is clicked.
//
// UpdateClock calls RunAfter(1 s), so ElapsedSeconds ticks every second
// and shows the time the two counters are compared against. It does not
// read Clicks, so the button does not affect it.
//
// Each reaction counts its own runs in a plain field and publishes the
// count in a property. Reading the property instead would subscribe the
// reaction to its own run count.
public partial class TimingData : AutoNotify
{
    [Reactive] public partial int ElapsedSeconds { get; set; }

    [Reactive] public partial int PermissiveSeconds { get; set; }

    [Reactive] public partial int PermissiveRuns { get; set; }

    [Reactive] public partial int ProhibitiveSeconds { get; set; }

    [Reactive] public partial int ProhibitiveRuns { get; set; }

    [Reactive] public partial int Clicks { get; set; }

    [Reactive]
    public void UpdateClock()
    {
        Reaction.RunAfter(TimeSpan.FromSeconds(1));
        ElapsedSeconds = SecondsSinceStart();
    }

    [Reactive]
    public void UpdatePermissive()
    {
        Reaction.RunAfter(TimeSpan.FromSeconds(5));
        _ = Clicks;
        using (Reaction.Pause())
            ++PermissiveRuns;
        PermissiveSeconds = SecondsSinceStart();
    }

    [Reactive]
    public void UpdateProhibitive()
    {
        Reaction.RunNotBefore(TimeSpan.FromSeconds(5));
        _ = Clicks;
        using (Reaction.Pause())
            ++ProhibitiveRuns;
        ProhibitiveSeconds = SecondsSinceStart();
    }

    [Reactive] public partial bool Run { get; set; }
    [Reactive] public partial int TimerRuns { get; set; }
    [Reactive] public void SimpleTimer()
    {
        using (Reaction.Pause())
            TimerRuns++;
        if (Run)
            Reaction.RunAfter(TimeSpan.FromSeconds(0.25));
    }



    private readonly long startedAt = Scheduler.Now;

    private int SecondsSinceStart() => (int)((Scheduler.Now - startedAt) / 1000);
}