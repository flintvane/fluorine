namespace Fluorine;

public abstract partial class Positioned
{
    [Reactive]
    public partial double X {get; set; }
    [Reactive]
    public partial double Y {get; set; }
    [Reactive]
    public partial double Radius {get; set; }
    [Reactive]
    public partial string  Color { get; set; }   // any CSS colour, for example "#4e79a7"
    public abstract string  Label { get; }   // drawn in the centre of the ball
    
    public void MoveTo(double x, double y)
    {
        X = x;
        Y = y;
    }
}