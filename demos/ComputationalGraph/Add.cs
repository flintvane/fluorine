namespace Fluorine;

class Add : Transition
{
    public override string Label => $"+";
    public Add()
    {
        MinInputs = 0;
        MaxInputs = 7;
    }
    protected override void Combine()
    {
        double sum = 0;
        foreach (var input in Inputs)
            sum += input.Value;
        SetAllOutputs(sum);
    }
}