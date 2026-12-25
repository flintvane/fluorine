using Fluorine;

namespace BlazorWasmBalls;

// A plain copy of one ball's drawn properties, passed to JavaScript as { x, y, radius, color, label }.
public sealed record BallView(double X, double Y, double Radius, string Color, string Label);

public static class BallExtensions
{
    // What the JavaScript drawing helper receives for this ball. Reading the registers here, inside the
    // drawing reaction, makes that reaction depend on them.
    public static BallView Snapshot(this Ball ball) => new(ball.X, ball.Y, ball.Radius, ball.Color, ball.Label);
}