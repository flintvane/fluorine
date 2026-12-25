using Fluorine;

namespace BlazorWasmBalls;

public partial class SvgHome
{
    // The balls and the directed arrows between them: a small reaction/listener graph.
    readonly ReactiveList<Ball> _balls = new();
    readonly ReactiveList<Edge> _edges = new();

    [Reactive]
    public partial bool Animating { get; set; }
}