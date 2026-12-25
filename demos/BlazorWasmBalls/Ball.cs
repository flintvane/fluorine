using Fluorine;

namespace BlazorWasmBalls;

// One ball on the canvas. X and Y are the center, in canvas pixels. Every property is a register, so the
// drawing reaction runs again whenever any of them changes. Later a ball can stand for a reaction and
// arrows between balls for its listeners.
public partial class Ball: AutoNotify
{
    [Reactive]
    public partial double X {get; set; }
    [Reactive]
    public partial double Y {get; set; }
    [Reactive]
    public partial double Radius {get; set; }
    [Reactive]
    public partial string  Color { get; set; }   // any CSS colour, for example "#4e79a7"
    [Reactive]
    public partial string  Label { get; set; }   // drawn in the centre of the ball

    // Speed in pixels per animation step. Plain fields: they are not drawn, only X and Y are.
    public double Vx;
    public double Vy;

    public Ball(double x, double y, double radius, string color, string label, double vx = 0, double vy = 0)
    {
        X = x;
        Y = y;
        Radius = radius;
        Color = color;
        Label = label;
        Vx = vx;
        Vy = vy;
    }

    // What the JavaScript drawing helper receives for this ball. Reading the registers here, inside the
    // drawing reaction, makes that reaction depend on them.
    public BallView Snapshot() => new(X, Y, Radius, Color, Label);

    public void Move(double sx, double sy)
    {
        var r = Radius;
        var x = X + Vx;
        var y = Y + Vy;
        if (x < r)
        {
            x = r;
            Vx = -Vx;
        }
        else if (x > sx - r)
        {
            x = sx - r;
            Vx = -Vx;
        }

        if (y < r)
        {
            y = r;
            Vy = -Vy;
        }
        else if (y > sy - r)
        {
            y = sy - r;
            Vy = -Vy;
        }

        X = x;
        Y = y;
    }

    public void MoveTo(double x, double y)
    {
        X = x;
        Y = y;
    }
}

// A plain copy of one ball's drawn properties, passed to JavaScript as { x, y, radius, color, label }.
public sealed record BallView(double X, double Y, double Radius, string Color, string Label);
