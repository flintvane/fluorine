using Fluorine;

namespace BlazorWasmBalls;

public partial class SvgHome
{
    // The balls and the directed arrows between them: a small reaction/listener graph.
    readonly ReactiveList<Ball> _balls = new();
    readonly ReactiveList<Edge> _edges = new();

    [Reactive]
    public partial bool Animating { get; set; }
    
    protected override void OnInitialized()
    {
        // Component code runs outside the scheduler's items, so Scheduler.Current is null here.
        _reactor = new Reactor(false);
        _reactor.AddReactiveMethods(this);
        Reset();
    }

    static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(16); // about 60 frames per second

    // Moves the balls every 16 ms while _animating is true. Turning it off or on triggers this reaction,
    // because it reads _animating; while it is off, nothing queues the next step.
    [Reactive]
    public void Animate()
    {
        if (!Animating) return;
        Reaction.Pause(() =>
        {
            foreach (var ball in _balls.Value)
                Move(ball);
        });
        Reaction.RunAfter(Frame);  
    }
}