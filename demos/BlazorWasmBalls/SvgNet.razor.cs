using Fluorine;

namespace BlazorWasmBalls;

public partial class SvgNet
{
    Reactor _reactor;

    // The balls and the directed arrows between them: a small reaction/listener graph.
    readonly ReactiveList<Positioned> nodes = new();
    readonly ReactiveList<Edge> edges = new();

    [Reactive] public partial bool Animating { get; set; }
    [Reactive] public partial Positioned Dragged { get; set; }

    private Net net;

    protected override void OnInitialized()
    {
        net = new Net(null);
        foreach (var p in net.places)
            nodes.Add(p);
        foreach (var t in net.transitions)
            nodes.Add(t);
        foreach (var t in net.transitions)
        {
            foreach(var i in t.Inputs)
                edges.Add(new Edge(i,t));
            foreach(var o in t.Outputs)
                edges.Add(new Edge(t,o));
        }
        _reactor = new Reactor(false);
    }

    public void Dispose() => _reactor?.Dispose(); // stops the animation reaction
}