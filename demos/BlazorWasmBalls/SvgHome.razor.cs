using Fluorine;

namespace BlazorWasmBalls;

public partial class SvgHome
{
    Reactor _reactor;

    // The balls and the directed arrows between them: a small reaction/listener graph.
    readonly ReactiveList<Ball> _balls = new();
    readonly ReactiveList<Edge> _edges = new();

    [Reactive] public partial bool Animating { get; set; }
    [Reactive] public partial Ball Dragged { get; set; }

    protected override void OnInitialized()
    {
        // Component code runs outside the scheduler's items, so Scheduler.Current is null here.
        _reactor = new Reactor(false);
        _reactor.AddReactiveMethods(this);
        Reset();
    }

    // The six balls A to F, with the arrows A -> B, A -> C, B -> D, C -> D, D -> E and E -> F.
    void Reset()
    {
        Animating = false;
        Dragged = null;
        _edges.Clear();
        _balls.Clear();

        var a = new Ball(110, 110, 32, "#4e79a7", "A", 2.1, 1.3);
        var b = new Ball(290, 90, 26, "#f28e2b", "B", -1.7, 2.0);
        var c = new Ball(170, 300, 28, "#76b7b2", "C", -2.3, -1.2);
        var d = new Ball(370, 280, 34, "#59a14f", "D", 1.9, 1.6);
        var e = new Ball(520, 130, 36, "#e15759", "E", 1.4, -1.9);
        var f = new Ball(610, 310, 24, "#b07aa1", "F", -1.5, -2.2);
        foreach (var ball in new[] { a, b, c, d, e, f })
            _balls.Add(ball);
        foreach (var edge in new[] { new Edge(a, b), new Edge(a, c), new Edge(b, d), new Edge(c, d), new Edge(d, e), new Edge(e, f) })
            _edges.Add(edge);
    }

    // Adds a ball and an arrow from the previous ball to it.
    void AddBall()
    {
        var ballCount=_balls.Count;
        var balls = _balls.Value;
        var previous = balls.Count > 0 ? balls[^1] : null;
        var n = balls.Count + 1;
        var x = 60 + ballCount * 97 % (Width - 120);
        var y = 60 + ballCount * 61 % (Height - 120);
        var color = Palette[(ballCount - 1) % Palette.Length];
        var vx = (ballCount % 2 == 0 ? 1 : -1) * (1.2 + ballCount % 3 * 0.5);
        var vy = (ballCount % 3 == 0 ? 1 : -1) * (1.1 + ballCount % 2 * 0.7);
        var ball = new Ball(x, y, 28, color, n.ToString(), vx, vy);
        _balls.Add(ball);
        if (previous != null)
            _edges.Add(new Edge(previous, ball));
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
                if (ball != Dragged)
                    ball.Move(Width, Height);
        });
        Reaction.RunAfter(Frame);
    }
    
    public void Dispose() => _reactor?.Dispose(); // stops the animation reaction
}