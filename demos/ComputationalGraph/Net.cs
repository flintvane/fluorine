namespace Fluorine;

public class Net: Reactor
{
    private Random r = new Random();
    private const int m = 8;
    private const int n = 30;
    public List<Place> places = new List<Place>();
    public List<Transition> transitions = new List<Transition>();
    
    public Net(Scheduler? s) : base(s)
    {
        for (int i = 0; i < n; i++)
            places.Add(CreateRandomPlace());
        for(int i=0;i<m;i++)
            transitions.Add(CreateRandomTransition());
        places=places.Where(a=>a.HasInput || a.HasOutput).ToList();
        foreach(var t in transitions)
            t.Initialize(this);
    }

    private Transition CreateRandomTransition()
    {
        Transition t;
        switch (r.Next(3))
        {
            case 2: t = new Mul();
                break;
            case 1: t = new Sub();
                break;
            default: t=new Add();
                break;
        }
        int k = transitions.Count*2;
        // t.X = k*80;
        t.Y = r.Next(480);
        int inputCount = r.Next(4 - t.MinInputs) + t.MinInputs;
        int outputCount = 1+r.Next(3);
        for(int i=0;i<inputCount;i++)
            t.AddInput(GetRandomPlace(false,k));
        for(int i=0;i<outputCount;i++)
            t.AddOutput(GetRandomPlace(true,k));
        return t;
    }

    private Place GetRandomPlace(bool output, int idx)
    {
        int min = output ? idx : 0;
        int max = output ? places.Count : idx;
        while (true)
        {
            var p = places[r.Next(max-min)+min];
            if (output && p.HasInput) continue;
            return p;
        }
    }

    private Place CreateRandomPlace()
    {
        var p=new Place();
        p.Value = r.NextDouble() * 10;
        // p.X = r.Next(720);
        p.Y = r.Next(480);
        return p;
    }
    
    // We can set up a positioning run by pushing items to the right if they are outputs and to the left when they are inputs
}