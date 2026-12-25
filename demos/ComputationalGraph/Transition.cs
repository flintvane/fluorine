namespace Fluorine;

public abstract partial class Transition : Positioned
{
    public List<Place> Inputs = new List<Place>();
    public List<Place> Outputs = new List<Place>();
    public int MinInputs;
    public int MaxInputs;

    public void AddInput(Place input)
    {
        input.HasOutput = true;
        Inputs.Add(input);
    }

    public void AddOutput(Place output)
    {
        output.HasInput = true;
        Outputs.Add(output);
    }

    protected Transition()
    {
        Radius = 20;
        Color = "orange";
    }

    protected void SetAllOutputs(double d)
    {
        foreach (var o in Outputs)
            o.Value = d - (int)d;
    }
    
    [Reactive]
    public partial int RunCount { get; set; }

    protected abstract void Combine();

    protected void CombineWrapper()
    {
        Combine();
        using (Reaction.Pause())
            RunCount++;
        Reaction.Current?.Suspend(TimeSpan.FromSeconds(0.5));
    }

    void Repositioner()
    {
        // All inputs must be smaller than me
        // All oputputs must be larger than me
        double x = X;
        foreach (var a in Inputs)
            x = Math.Max(x, a.X+Radius*2);
        if (x > X) X = x;
        
        // All outputs must be larger than me
        x=X+Radius*2;
        foreach (var a in Outputs)
            if (a.X < x)
                a.X = x;
    }

    public void Initialize(Reactor r)
    {
        r.Add(Repositioner);
        r.Add(CombineWrapper);
    }
}