namespace Fluorine;

public partial class Place : Positioned
{
    public bool HasInput;
    public bool HasOutput;

    public Place()
    {
        Color = "yellow";
        Radius = 40;
    }
    
    [Reactive]
    public partial double Value { get; set; }

    public override string Label => $"{Value:F2}";
}