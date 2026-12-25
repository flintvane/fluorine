using Fluorine;

namespace BlazorWasmBalls;

// One ball on the canvas. X and Y are the centre, in canvas pixels. Every property is a register, so the
// drawing reaction runs again whenever any of them changes. Later a ball can stand for a reaction and
// arrows between balls for its listeners.
public sealed class Ball
{
    public readonly Register<double> X;
    public readonly Register<double> Y;
    public readonly Register<double> Radius;
    public readonly Register<string> Color;   // any CSS colour, for example "#4e79a7"
    public readonly Register<string> Label;   // drawn in the centre of the ball

    // Speed in pixels per animation step. Plain fields: they are not drawn, only X and Y are.
    public double Vx;
    public double Vy;

    public Ball(double x, double y, double radius, string color, string label, double vx = 0, double vy = 0)
    {
        X = new Register<double>(x);
        Y = new Register<double>(y);
        Radius = new Register<double>(radius);
        Color = new Register<string>(color);
        Label = new Register<string>(label);
        Vx = vx;
        Vy = vy;
    }

    // What the JavaScript drawing helper receives for this ball. Reading the registers here, inside the
    // drawing reaction, makes that reaction depend on them.
    public BallView Snapshot() => new(X.Value, Y.Value, Radius.Value, Color.Value, Label.Value);
}

// A plain copy of one ball's drawn properties, passed to JavaScript as { x, y, radius, color, label }.
public sealed record BallView(double X, double Y, double Radius, string Color, string Label);
