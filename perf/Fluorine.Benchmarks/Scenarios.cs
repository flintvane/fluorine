using System.Runtime.CompilerServices;
using Fluorine;

namespace Fluorine.Benchmarks;

sealed class Work : IDisposable
{
    readonly string _id;
    readonly Action<int> _run;
    readonly Action _dispose;

    public Work(string id, Action<int> run, Action dispose)
    {
        _id = id;
        _run = run;
        _dispose = dispose;
    }

    public void Run(int ops)
    {
        int before = Faults.Count;
        _run(ops);
        if (Faults.Count != before)
            throw new BenchmarkFailedException(_id + ": unhandled exception: " + Faults.Last);
    }

    public void Dispose() => _dispose();
}

sealed class Scenario
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public bool UsesScheduler { get; init; } = true;
    public int ReactionsPerOp { get; init; } = 1;
    public int ProbeOps { get; init; } = 32;
    public int MinOps { get; init; } = 8;
    public int MaxOps { get; init; } = 200_000;
    public required Func<SchedulerHost?, Work> Create { get; init; }
}

/// <summary>
/// Every update writes a new value and then waits until the expected number of reactions have run.
/// A second write before that run would coalesce into the run that is already queued.
/// </summary>
static class Scenarios
{
    const int SwitchCount = 8;
    const int WindowWidth = 10;
    const int WindowLength = 32;
    const int WideCount = 10;
    const int ChainDepth = 10;
    const int ManyCount = 1000;

    public static readonly Scenario[] All = Build();

    static Scenario[] Build() =>
    [
        S("A1", "Register write, no listeners", false, 0, 4_000, 1_000, 5_000_000, _ => Writes()),
        S("A2", "Register read, outside a reaction", false, 0, 4_000, 1_000, 5_000_000, _ => Reads()),
        S("A3", "Scheduler.Queue round trip", true, 0, 40, 20, 100_000, h => QueueRound(h, "A3", false)),
        S("A3b", "Scheduler.Queue batch", true, 0, 64, 32, 200_000, h => QueueBatch(h, "A3b", false)),
        S("A3r", "Reactor.Queue round trip", true, 0, 40, 20, 100_000, h => QueueRound(h, "A3r", true)),
        S("A3rb", "Reactor.Queue batch", true, 0, 64, 32, 200_000, h => QueueBatch(h, "A3rb", true)),
        S("A4", "Scheduler.Run round trip", true, 0, 20, 10, 50_000, h => RunRound(h, "A4")),
        S("B1", "1 register -> 1 reaction", true, 1, 40, 20, 200_000, h => FanOut(h, "B1", 1)),
        S("B2-10", "Fan-out, 1 register -> 10 reactions", true, 10, 20, 8, 50_000, h => FanOut(h, "B2-10", 10)),
        S("B2-100", "Fan-out, 1 register -> 100 reactions", true, 100, 4, 4, 5_000, h => FanOut(h, "B2-100", 100)),
        S("B3-10", "Fan-in, 1 reaction reads 10 registers", true, 1, 20, 8, 50_000, h => FanIn(h, "B3-10", 10, true)),
        S("B3-100", "Fan-in, 1 reaction reads 100 registers", true, 1, 8, 4, 10_000, h => FanIn(h, "B3-100", 100, true)),
        S("B4", "Chain of 10 reactions", true, ChainDepth, 10, 8, 20_000, h => Chain(h, "B4")),
        S("B5", "Create, first run, dispose", true, 1, 10, 8, 10_000, h => CreateDispose(h, "B5")),
        S("B6", "1000 independent pairs, round robin", true, 1, 100, ManyCount, 50_000, h => Many(h, "B6")),
        S("C1", "Switch, K=8, dependencies change", true, 1, 20, 8, 50_000, h => Switch(h, "C1", true)),
        S("C4a", "Static 2 reads (switch twin)", true, 1, 20, 8, 50_000, h => Switch(h, "C4a", false)),
        S("C2", "Sliding window W=10 of 32", true, 1, 20, 8, 50_000, h => Window(h, "C2", true)),
        S("C4b", "Static window W=10", true, 1, 20, 8, 50_000, h => Window(h, "C4b", false)),
        S("C3", "Grow/shrink 1 vs 10 reads", true, 1, 20, 8, 50_000, h => Grow(h, "C3")),
        S("C4c", "Static 10 reads (wide twin)", true, 1, 20, 8, 50_000, h => FanIn(h, "C4c", WideCount, false))
    ];

    static Scenario S(
        string id,
        string name,
        bool usesScheduler,
        int reactions,
        int probe,
        int min,
        int max,
        Func<SchedulerHost?, Work> create) => new()
    {
        Id = id,
        Name = name,
        UsesScheduler = usesScheduler,
        ReactionsPerOp = reactions,
        ProbeOps = probe,
        MinOps = min,
        MaxOps = max,
        Create = create
    };

    static SchedulerHost Need(SchedulerHost? host, string id) =>
        host ?? throw new InvalidOperationException(id + " requires a scheduler.");

    static Work Owned(string id, Scheduler scheduler, Func<Reactor, Action<int>> build)
    {
        if (Scheduler.Current == scheduler)
            throw new BenchmarkFailedException(id + " was set up on the scheduler thread.");

        var reactor = new Reactor(scheduler);
        try
        {
            Action<int> run = build(reactor);
            return new Work(id, run, () =>
            {
                reactor.Dispose();
                SchedulerHost.Drain(scheduler, id + " dispose");
            });
        }
        catch
        {
            try { reactor.Dispose(); } catch { /* keep the original exception */ }
            try { SchedulerHost.Drain(scheduler, id + " dispose"); } catch { /* keep the original exception */ }
            throw;
        }
    }

    static Work Writes()
    {
        var reg = new Register<int>(0);
        int next = 1;
        return new Work("A1", ops =>
        {
            int seed = next;
            WriteMany(reg, ops, seed);
            next += ops;
            int held = reg.Value;
            if (held != next - 1)
                throw new BenchmarkFailedException($"A1: register holds {held}, expected {next - 1}");
            Sink.Last = held;
        }, () => { });
    }

    static Work Reads()
    {
        var reg = new Register<int>(1);
        return new Work("A2", ops =>
        {
            int acc = ReadMany(reg, ops);
            if (acc != ops)
                throw new BenchmarkFailedException($"A2: sum {acc}, expected {ops}");
            Sink.Last = acc;
        }, () => { });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void WriteMany(Register<int> reg, int ops, int seed)
    {
        for (int i = 0; i < ops; i++)
            reg.Value = seed + i;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ReadMany(Register<int> reg, int ops)
    {
        int acc = 0;
        for (int i = 0; i < ops; i++)
            acc += reg.Value;
        return acc;
    }

    static Work QueueRound(SchedulerHost? host, string id, bool useReactor)
    {
        var live = Need(host, id);
        var runs = new Runs();
        Action<Action> post = useReactor
            ? action => live.Reactor.Queue(action)
            : action => live.Scheduler.Queue(action);
        Action action = runs.Bump;
        return new Work(id, ops =>
        {
            for (int i = 0; i < ops; i++)
            {
                int target = runs.Read() + 1;
                post(action);
                Wait.Until(ref runs.Count, target, id);
            }
        }, () => { });
    }

    static Work QueueBatch(SchedulerHost? host, string id, bool useReactor)
    {
        var live = Need(host, id);
        var runs = new Runs();
        Action<Action> post = useReactor
            ? action => live.Reactor.Queue(action)
            : action => live.Scheduler.Queue(action);
        Action action = runs.Bump;
        return new Work(id, ops =>
        {
            int target = runs.Read() + ops;
            for (int i = 0; i < ops; i++)
                post(action);
            Wait.Until(ref runs.Count, target, id);
        }, () => { });
    }

    static Work RunRound(SchedulerHost? host, string id)
    {
        var live = Need(host, id);
        if (Scheduler.Current == live.Scheduler)
            throw new BenchmarkFailedException(id + " must run from a thread other than the scheduler.");
        var runs = new Runs();
        Action action = () =>
        {
            runs.Bump();
            Sink.Last = runs.Read();
        };
        return new Work(id, ops =>
        {
            int target = runs.Read() + ops;
            for (int i = 0; i < ops; i++)
                live.Scheduler.Run(action);
            Wait.Until(ref runs.Count, target, id);
        }, () => { });
    }

    static Work FanOut(SchedulerHost? host, string id, int count)
    {
        var live = Need(host, id);
        return Owned(id, live.Scheduler, reactor =>
        {
            var reg = new Register<int>(0);
            var runs = new Runs();
            Action body = () =>
            {
                Sink.Last = reg.Value;
                runs.Bump();
            };
            for (int i = 0; i < count; i++)
                reactor.Add(body);
            Wait.Until(ref runs.Count, count, id + " initial");
            int tick = 0;
            return ops =>
            {
                for (int i = 0; i < ops; i++)
                {
                    int value = ++tick;
                    int target = runs.Read() + count;
                    reg.Value = value;
                    Wait.Until(ref runs.Count, target, id);
                    if (Sink.Last != value)
                        throw new BenchmarkFailedException($"{id}: reaction observed {Sink.Last}, expected {value}");
                }
            };
        });
    }

    static Work FanIn(SchedulerHost? host, string id, int count, bool rotate)
    {
        var live = Need(host, id);
        return Owned(id, live.Scheduler, reactor =>
        {
            var regs = new Register<int>[count];
            var values = new int[count];
            long expected = 0;
            for (int i = 0; i < count; i++)
            {
                values[i] = i + 1;
                expected += values[i];
                regs[i] = new Register<int>(values[i]);
            }

            long observed = 0;
            var runs = new Runs();
            reactor.Add(() =>
            {
                long sum = 0;
                for (int i = 0; i < count; i++)
                    sum += regs[i].Value;
                Volatile.Write(ref observed, sum);
                Sink.Last = (int)sum;
                runs.Bump();
            });
            Wait.Until(ref runs.Count, 1, id + " initial");
            if (Volatile.Read(ref observed) != expected)
                throw new BenchmarkFailedException($"{id}: initial sum {Volatile.Read(ref observed)}, expected {expected}");

            int tick = 10_000;
            int cursor = 0;
            return ops =>
            {
                for (int i = 0; i < ops; i++)
                {
                    int index = rotate ? cursor++ % count : 0;
                    int neu = ++tick;
                    expected += neu - values[index];
                    values[index] = neu;
                    int target = runs.Read() + 1;
                    regs[index].Value = neu;
                    Wait.Until(ref runs.Count, target, id);
                    long got = Volatile.Read(ref observed);
                    if (got != expected)
                        throw new BenchmarkFailedException($"{id}: sum {got}, expected {expected}");
                }
            };
        });
    }

    static Work Chain(SchedulerHost? host, string id)
    {
        var live = Need(host, id);
        return Owned(id, live.Scheduler, reactor =>
        {
            var regs = new Register<int>[ChainDepth];
            for (int i = 0; i < ChainDepth; i++)
                regs[i] = new Register<int>(0);

            var runs = new Runs();
            for (int i = 0; i < ChainDepth - 1; i++)
            {
                int index = i;
                reactor.Add(() =>
                {
                    int value = regs[index].Value;
                    regs[index + 1].Value = value;
                    runs.Bump();
                });
            }

            reactor.Add(() =>
            {
                Sink.Last = regs[ChainDepth - 1].Value;
                runs.Bump();
            });
            Wait.Until(ref runs.Count, ChainDepth, id + " initial");
            int tick = 0;
            return ops =>
            {
                for (int i = 0; i < ops; i++)
                {
                    int value = ++tick;
                    int target = runs.Read() + ChainDepth;
                    regs[0].Value = value;
                    Wait.Until(ref runs.Count, target, id);
                    if (Sink.Last != value)
                        throw new BenchmarkFailedException($"{id}: tail observed {Sink.Last}, expected {value}");
                }
            };
        });
    }

    static Work CreateDispose(SchedulerHost? host, string id)
    {
        var live = Need(host, id);
        return Owned(id, live.Scheduler, reactor =>
        {
            var reg = new Register<int>(1);
            var runs = new Runs();
            var gate = new Runs();
            // One delegate for every created reaction, so the timed allocations are the reaction
            // and its queue items rather than a fresh compiler closure on each Add.
            Action body = () =>
            {
                Sink.Last = reg.Value;
                runs.Bump();
            };
            Action barrier = gate.Bump;
            return ops =>
            {
                for (int i = 0; i < ops; i++)
                {
                    int target = runs.Read() + 1;
                    Reaction? reaction = reactor.Add(body);
                    if (reaction == null)
                        throw new BenchmarkFailedException(id + ": Reactor.Add returned null");
                    Wait.Until(ref runs.Count, target, id + " first run");
                    if (Sink.Last != 1)
                        throw new BenchmarkFailedException(id + ": first run did not read the register");
                    reaction.Dispose();
                    int gateTarget = gate.Read() + 1;
                    live.Scheduler.Queue(barrier);
                    Wait.Until(ref gate.Count, gateTarget, id + " dispose");
                }
            };
        });
    }

    static Work Many(SchedulerHost? host, string id)
    {
        var live = Need(host, id);
        return Owned(id, live.Scheduler, reactor =>
        {
            var regs = new Register<int>[ManyCount];
            var runs = new Runs();
            for (int i = 0; i < ManyCount; i++)
            {
                var reg = new Register<int>(0);
                regs[i] = reg;
                reactor.Add(() =>
                {
                    Sink.Last = reg.Value;
                    runs.Bump();
                });
            }

            Wait.Until(ref runs.Count, ManyCount, id + " initial");
            int tick = 0;
            int cursor = 0;
            return ops =>
            {
                for (int i = 0; i < ops; i++)
                {
                    int index = cursor++ % ManyCount;
                    int value = ++tick;
                    int target = runs.Read() + 1;
                    regs[index].Value = value;
                    Wait.Until(ref runs.Count, target, id);
                    if (Sink.Last != value)
                        throw new BenchmarkFailedException($"{id}: reaction observed {Sink.Last}, expected {value}");
                }
            };
        });
    }

    static Work Switch(SchedulerHost? host, string id, bool reconfig)
    {
        var live = Need(host, id);
        return Owned(id, live.Scheduler, reactor =>
        {
            var selector = new Register<int>(0);
            var alts = new Register<int>[SwitchCount];
            for (int i = 0; i < SwitchCount; i++)
                alts[i] = new Register<int>(100 + i);

            int seen = 0;
            var runs = new Runs();
            reactor.Add(() =>
            {
                int selected = selector.Value;
                int index = reconfig ? selected % SwitchCount : 0;
                Sink.Last = alts[index].Value;
                Volatile.Write(ref seen, selected);
                runs.Bump();
            });
            Wait.Until(ref runs.Count, 1, id + " initial");
            if (Volatile.Read(ref seen) != 0)
                throw new BenchmarkFailedException($"{id}: initial selector {Volatile.Read(ref seen)}, expected 0");

            int tick = 0;
            return ops =>
            {
                for (int i = 0; i < ops; i++)
                {
                    int value = ++tick;
                    int target = runs.Read() + 1;
                    selector.Value = value;
                    Wait.Until(ref runs.Count, target, id);
                    int got = Volatile.Read(ref seen);
                    if (got != value)
                        throw new BenchmarkFailedException($"{id}: selector observed {got}, expected {value}");
                    int expectAlt = 100 + (reconfig ? value % SwitchCount : 0);
                    if (Sink.Last != expectAlt)
                        throw new BenchmarkFailedException($"{id}: alternative observed {Sink.Last}, expected {expectAlt}");
                }
            };
        });
    }

    static Work Window(SchedulerHost? host, string id, bool slide)
    {
        var live = Need(host, id);
        return Owned(id, live.Scheduler, reactor =>
        {
            var cells = new Register<int>[WindowLength];
            var values = new int[WindowLength];
            for (int i = 0; i < WindowLength; i++)
            {
                values[i] = i + 1;
                cells[i] = new Register<int>(values[i]);
            }

            int start = 0;
            long observed = 0;
            var runs = new Runs();
            reactor.Add(() =>
            {
                int origin = slide ? Volatile.Read(ref start) : 0;
                long sum = 0;
                for (int i = 0; i < WindowWidth; i++)
                    sum += cells[(origin + i) % WindowLength].Value;
                Volatile.Write(ref observed, sum);
                Sink.Last = (int)sum;
                runs.Bump();
            });
            Wait.Until(ref runs.Count, 1, id + " initial");
            long initialExpect = 0;
            for (int i = 0; i < WindowWidth; i++)
                initialExpect += values[i];
            if (Volatile.Read(ref observed) != initialExpect)
                throw new BenchmarkFailedException($"{id}: initial window {Volatile.Read(ref observed)}, expected {initialExpect}");

            int tick = 10_000;
            return ops =>
            {
                for (int i = 0; i < ops; i++)
                {
                    if (slide)
                    {
                        int leaving = Volatile.Read(ref start);
                        Volatile.Write(ref start, (leaving + 1) % WindowLength);
                        values[leaving] = ++tick;
                        int target = runs.Read() + 1;
                        cells[leaving].Value = values[leaving];
                        Wait.Until(ref runs.Count, target, id);
                    }
                    else
                    {
                        values[0] = ++tick;
                        int target = runs.Read() + 1;
                        cells[0].Value = values[0];
                        Wait.Until(ref runs.Count, target, id);
                    }

                    int origin = slide ? Volatile.Read(ref start) : 0;
                    long expect = 0;
                    for (int w = 0; w < WindowWidth; w++)
                        expect += values[(origin + w) % WindowLength];
                    long got = Volatile.Read(ref observed);
                    if (got != expect)
                        throw new BenchmarkFailedException($"{id}: window sum {got}, expected {expect}");
                }
            };
        });
    }

    static Work Grow(SchedulerHost? host, string id)
    {
        var live = Need(host, id);
        return Owned(id, live.Scheduler, reactor =>
        {
            var cells = new Register<int>[WideCount];
            var values = new int[WideCount];
            for (int i = 0; i < WideCount; i++)
            {
                values[i] = i + 1;
                cells[i] = new Register<int>(values[i]);
            }

            // Not a register. The benchmark publishes it before the triggering write, and the
            // reaction has finished before the next publish, so the width is stable for that run.
            int wide = 0;
            long observed = 0;
            var runs = new Runs();
            reactor.Add(() =>
            {
                long sum = cells[0].Value;
                if (Volatile.Read(ref wide) != 0)
                {
                    for (int i = 1; i < WideCount; i++)
                        sum += cells[i].Value;
                }

                Volatile.Write(ref observed, sum);
                Sink.Last = (int)sum;
                runs.Bump();
            });
            Wait.Until(ref runs.Count, 1, id + " initial");
            if (Volatile.Read(ref observed) != values[0])
                throw new BenchmarkFailedException($"{id}: initial sum {Volatile.Read(ref observed)}, expected {values[0]}");

            int tick = 10_000;
            return ops =>
            {
                for (int i = 0; i < ops; i++)
                {
                    wide ^= 1;
                    Volatile.Write(ref wide, wide);
                    values[0] = ++tick;
                    long expect = values[0];
                    if (wide != 0)
                    {
                        for (int c = 1; c < WideCount; c++)
                            expect += values[c];
                    }

                    int target = runs.Read() + 1;
                    cells[0].Value = values[0];
                    Wait.Until(ref runs.Count, target, id);
                    long got = Volatile.Read(ref observed);
                    if (got != expect)
                        throw new BenchmarkFailedException($"{id}: sum {got}, expected {expect} (wide={wide})");
                }
            };
        });
    }
}
