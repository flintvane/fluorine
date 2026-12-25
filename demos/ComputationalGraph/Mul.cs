namespace Fluorine;

class Mul : Transition
{
    public override string Label => $"x";
    public Mul()
    {
        MinInputs = 1;
        MaxInputs = 7;
    }
    protected override void Combine()
    {
        double sub = 1;
        for(int i=0;i<Inputs.Count;i++)
            sub *= Inputs[i].Value;
        SetAllOutputs(sub);
    }
}