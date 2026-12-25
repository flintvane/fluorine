namespace Fluorine;

class Sub : Transition
{
    public override string Label => $"-";
    public Sub()
    {
        MinInputs = 2;
        MaxInputs = 7;
    }
    protected override void Combine()
    {
        double sub = Inputs[0].Value;
        for(int i=1;i<Inputs.Count;i++)
            sub -= Inputs[i].Value;
        SetAllOutputs(sub);
    }
}