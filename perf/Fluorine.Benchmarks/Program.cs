using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime;
using System.Text;
using Fluorine;

namespace Fluorine.Benchmarks;

static class Program
{

    [STAThread]
    static int Main(string[] args)
    {
        Options opt;
        try
        {
            opt = Options.Parse(args);
        }
        catch (OptionsException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine("Use --help for usage.");
            return 2;
        }

        if (opt.Help)
        {
            Help();
            return 0;
        }

        if (opt.List)
        {
            ListCatalog(opt);
            return 0;
        }

        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException)
        {
            // A redirected console may refuse a new encoding. ASCII formatting still works.
        }

        Faults.Hook();
        var started = Stopwatch.StartNew();
        PrintHeader(opt);

        var selected = Scenarios.All.Where(opt.Matches).ToList();
        var baselines = selected.Where(s => !s.UsesScheduler).ToList();
        var bound = selected.Where(s => s.UsesScheduler).ToList();
        var results = new List<Cell>();

        if (baselines.Count > 0)
        {
            Console.WriteLine("Baseline (no scheduler)");
            foreach (var scenario in baselines)
                results.Add(RunCell(scenario, null, opt));
            Console.WriteLine();
        }

        var kinds = SchedulerKind.All.Where(opt.MatchesScheduler).ToList();
        if (bound.Count == 0)
            Console.WriteLine("No scheduler benchmarks selected.");

        foreach (var kind in kinds)
        {
            if (bound.Count == 0)
                break;

            Console.WriteLine("Starting " + kind.Name + "...");
            Console.Out.Flush();
            SchedulerHost? host = null;
            try
            {
                host = kind.Start();
                Probe(host);
            }
            catch (Exception ex)
            {
                string message = Describe(ex);
                Console.WriteLine("SKIP " + kind.Name + ": " + message);
                try { host?.Dispose(); } catch { /* already failing */ }
                foreach (var scenario in bound)
                    results.Add(Cell.Skipped(kind.Name, scenario, message));
                Console.WriteLine();
                continue;
            }

            using (host)
            {
                foreach (var scenario in bound)
                {
                    if (host.Broken)
                    {
                        results.Add(Cell.Skipped(kind.Name, scenario, "skipped after " + host.BrokenReason));
                        continue;
                    }

                    results.Add(RunCell(scenario, host, opt));
                }
            }

            Console.WriteLine();
        }

        PrintReport(results);
        string csv = WriteCsv(opt.CsvPath, opt, results);
        Console.WriteLine();
        Console.WriteLine("CSV: " + csv);
        Console.WriteLine("Sink last value: " + Sink.Last + " (kept so reads and writes stay live)");
        Console.WriteLine($"Finished in {started.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s");

        int errors = results.Count(r => r.Status == "error");
        int skipped = results.Count(r => r.Status == "skipped");
        if (errors == 0 && skipped == 0)
            Console.WriteLine("All measured cells passed.");
        else
            Console.WriteLine($"{errors} error cell(s), {skipped} skipped cell(s).");
        return errors == 0 ? 0 : 1;
    }

    static void Probe(SchedulerHost host)
    {
        var reg = new Register<int>(0);
        var runs = new Runs();
        var reactor = new Reactor(host.Scheduler);
        Exception? primary = null;
        try
        {
            reactor.Add(() =>
            {
                Sink.Last = reg.Value;
                runs.Bump();
            });
            Wait.Until(ref runs.Count, 1, host.Name + " probe initial");
            reg.Value = 1;
            Wait.Until(ref runs.Count, 2, host.Name + " probe update");
            if (Sink.Last != 1)
                throw new BenchmarkFailedException(host.Name + " probe: reaction did not observe the write");
        }
        catch (Exception ex)
        {
            primary = ex;
        }

        try { reactor.Dispose(); }
        catch (Exception ex) { primary ??= ex; }

        try { SchedulerHost.Drain(host.Scheduler, host.Name + " probe drain"); }
        catch (Exception ex) { primary ??= ex; }

        if (primary != null)
            throw primary;
    }

    static Cell RunCell(Scenario scenario, SchedulerHost? host, Options opt)
    {
        string schedulerName = host?.Name ?? "baseline";
        Console.Write($"  {scenario.Id,-8} {scenario.Name,-46} ");
        Console.Out.Flush();
        Work? work = null;
        try
        {
            ForceGc();
            work = scenario.Create(host);
            int ops = Calibrate(work, scenario, opt);
            for (int i = 0; i < opt.Warmup; i++)
                work.Run(ops);

            var samples = new Sample[opt.Rounds];
            for (int r = 0; r < opt.Rounds; r++)
                samples[r] = MeasureRound(work, host, ops, scenario.Id);

            var cell = Cell.FromSamples(schedulerName, scenario, samples, opt.Rounds);
            Console.WriteLine($"{FormatTime(cell.MedianNs)}   {FormatRate(cell.OpsPerSec)}   n={cell.OpsPerRound.ToString(CultureInfo.InvariantCulture)}");
            return cell;
        }
        catch (Exception ex)
        {
            string message = Describe(ex);
            Console.WriteLine("ERROR " + message);
            if (ex is BenchmarkTimeoutException)
                host?.Break(message);
            return Cell.Failed(schedulerName, scenario, message);
        }
        finally
        {
            if (work != null)
            {
                try
                {
                    work.Dispose();
                }
                catch (Exception ex)
                {
                    string message = Describe(ex);
                    Console.WriteLine("    dispose: " + message);
                    if (ex is BenchmarkTimeoutException)
                        host?.Break(message);
                }
            }
        }
    }

    static int Calibrate(Work work, Scenario scenario, Options opt)
    {
        int probe = scenario.ProbeOps;
        work.Run(probe);
        int ops = Scale(Time(work, probe), probe, scenario, opt);
        // The first probe can be colder than a steady round, which would leave the measured
        // rounds far below the target. Time the scaled count once and adjust.
        return Scale(Time(work, ops), ops, scenario, opt);
    }

    static long Time(Work work, int ops)
    {
        var sw = Stopwatch.StartNew();
        work.Run(ops);
        sw.Stop();
        return sw.ElapsedTicks;
    }

    static int Scale(long ticks, int completed, Scenario scenario, Options opt)
    {
        double perOpNs = Math.Max(TicksToNs(ticks) / completed, 0.1);
        long ops = (long)Math.Ceiling(opt.TargetMs * 1_000_000.0 / perOpNs);
        if (ops < scenario.MinOps)
            ops = scenario.MinOps;
        if (ops > scenario.MaxOps)
            ops = scenario.MaxOps;
        return (int)ops;
    }

    static Sample MeasureRound(Work work, SchedulerHost? host, int ops, string id)
    {
        long schedBefore = 0;
        long schedAfter = 0;
        int stage = 0;
        bool single = host is { SingleThread: true };
        if (single)
        {
            host!.Scheduler.Queue(() =>
            {
                Volatile.Write(ref schedBefore, GC.GetAllocatedBytesForCurrentThread());
                Volatile.Write(ref stage, 1);
            });
            Wait.Until(ref stage, 1, id + " allocation sample");
        }

        var clock = new Stopwatch();
        long callerBefore = GC.GetAllocatedBytesForCurrentThread();
        clock.Start();
        try
        {
            work.Run(ops);
        }
        finally
        {
            clock.Stop();
        }

        long callerBytes = GC.GetAllocatedBytesForCurrentThread() - callerBefore;
        long schedBytes = -1;
        if (single)
        {
            host!.Scheduler.Queue(() =>
            {
                Volatile.Write(ref schedAfter, GC.GetAllocatedBytesForCurrentThread());
                Volatile.Write(ref stage, 2);
            });
            Wait.Until(ref stage, 2, id + " allocation sample");
            schedBytes = Volatile.Read(ref schedAfter) - Volatile.Read(ref schedBefore);
            if (schedBytes < 0)
                schedBytes = -1;
        }

        return new Sample(clock.ElapsedTicks, callerBytes, schedBytes, ops);
    }

    static void ForceGc()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    static double TicksToNs(long ticks) => ticks * (1_000_000_000.0 / Stopwatch.Frequency);

    static void PrintHeader(Options opt)
    {
        string gc = GCSettings.IsServerGC ? "server" : "workstation";
        Console.WriteLine("Fluorine benchmarks");
        Console.WriteLine(
            $"Runtime {Environment.Version} | {Environment.ProcessorCount} processors | {gc} GC | {IntPtr.Size * 8}-bit");
        string mode = opt.Quick ? "quick" : "default";
        Console.WriteLine(
            $"Mode {mode} | rounds {opt.Rounds.ToString(CultureInfo.InvariantCulture)} | warmup {opt.Warmup.ToString(CultureInfo.InvariantCulture)} | target {opt.TargetMs.ToString("0", CultureInfo.InvariantCulture)} ms");
        Console.WriteLine();
    }

    static void PrintReport(List<Cell> results)
    {
        var baselines = results.Where(r => r.Scheduler == "baseline").ToList();
        if (baselines.Count > 0)
        {
            Console.WriteLine("=== Baseline (no scheduler) ===");
            PrintCells(baselines);
            Console.WriteLine();
        }

        foreach (var name in results.Select(r => r.Scheduler).Where(s => s != "baseline").Distinct())
        {
            Console.WriteLine("=== " + name + " ===");
            PrintCells(results.Where(r => r.Scheduler == name).ToList());
            Console.WriteLine();
        }

        PrintCross(results, "Actions and static reactions (median per operation)",
            ["A3", "A4", "B1", "B2-10", "B2-100", "B3-10", "B4", "B6"]);
        PrintCross(results, "Reconfigured reactions and their static twins (median per update)",
            ["C1", "C4a", "C2", "C4b", "C3", "C4c"]);
        PrintDeltas(results,
            "Reconfiguration minus static twin (median per update)",
            "C3 alternates 1 and 11 reads (average 6). C4c always reads 6.",
            [
                ("C1", "C4a", "C1-C4a"),
                ("C2", "C4b", "C2-C4b"),
                ("C3", "C4c", "C3-C4c")
            ]);
        PrintCross(results, "Batched reactions (median per update)",
            ["T-B1", "T-B2-10", "T-B2-100", "T-B3-10", "T-B4"]);
        PrintCross(results, "Batched reconfigured reactions and their static twins (median per update)",
            ["T-C1", "T-C4a", "T-C2", "T-C4b", "T-C3", "T-C4c"]);
        PrintDeltas(results,
            "Batched reconfiguration minus batched static twin (median per update)",
            "T-C3 alternates 1 and 11 reads (average 6). T-C4c always reads 6. Same widths as C3 and C4c.",
            [
                ("T-C1", "T-C4a", "T-C1-T-C4a"),
                ("T-C2", "T-C4b", "T-C2-T-C4b"),
                ("T-C3", "T-C4c", "T-C3-T-C4c")
            ]);

        var bad = results.Where(r => r.Status != "ok").ToList();
        if (bad.Count > 0)
        {
            Console.WriteLine("=== Problems ===");
            foreach (var cell in bad)
                Console.WriteLine($"  {cell.Scheduler,-20} {cell.Id,-8} {cell.Status}: {cell.Note}");
            Console.WriteLine();
        }
    }

    static void PrintCells(List<Cell> cells)
    {
        var rows = new List<string[]>();
        foreach (var cell in cells)
        {
            if (cell.Status != "ok")
            {
                rows.Add([cell.Id, cell.Name, cell.Status.ToUpperInvariant(), "-", "-", Short(cell.Note, 42), "-", "-"]);
                continue;
            }

            string perReaction = cell.ReactionsPerOp > 0
                ? FormatTime(cell.MedianNs / cell.ReactionsPerOp)
                : "-";
            rows.Add([
                cell.Id,
                cell.Name,
                FormatTime(cell.MedianNs),
                perReaction,
                FormatRate(cell.OpsPerSec),
                FormatTime(cell.MinNs) + ".." + FormatTime(cell.MaxNs),
                FormatBytes(cell.BytesCaller),
                FormatBytes(cell.BytesSched)
            ]);
        }

        PrintTable(
            ["ID", "Scenario", "Median", "/reaction", "ops/s", "spread", "B/op call", "B/op sched"],
            rows,
            leftColumns: 2);
        Console.WriteLine("  B/op call is allocated on the benchmark thread. B/op sched is allocated on the scheduler thread.");
        Console.WriteLine("  PooledScheduler and PuddleScheduler hop pool threads, so B/op sched is n/a there.");
    }

    static void PrintCross(List<Cell> results, string title, string[] ids)
    {
        var schedulers = results.Select(r => r.Scheduler).Where(s => s != "baseline").Distinct().ToList();
        if (schedulers.Count == 0)
            return;
        Console.WriteLine("=== " + title + " ===");
        var rows = new List<string[]>();
        foreach (var scheduler in schedulers)
        {
            var row = new string[ids.Length + 1];
            row[0] = scheduler;
            for (int i = 0; i < ids.Length; i++)
            {
                var cell = results.FirstOrDefault(r => r.Scheduler == scheduler && r.Id == ids[i]);
                row[i + 1] = cell == null ? "-" : cell.Status == "ok" ? FormatTime(cell.MedianNs) : cell.Status;
            }

            rows.Add(row);
        }

        var headers = new string[ids.Length + 1];
        headers[0] = "Scheduler";
        for (int i = 0; i < ids.Length; i++)
            headers[i + 1] = ids[i];
        PrintTable(headers, rows, leftColumns: 1);
        Console.WriteLine();
    }

    static void PrintDeltas(
        List<Cell> results,
        string title,
        string note,
        (string Reconfig, string Static, string Label)[] pairs)
    {
        var schedulers = results.Where(r => r.Scheduler != "baseline").Select(r => r.Scheduler).Distinct().ToList();
        if (schedulers.Count == 0)
            return;

        Console.WriteLine("=== " + title + " ===");
        Console.WriteLine("  " + note);
        var rows = new List<string[]>();
        foreach (var scheduler in schedulers)
        {
            var row = new string[pairs.Length + 1];
            row[0] = scheduler;
            for (int i = 0; i < pairs.Length; i++)
            {
                var left = results.FirstOrDefault(r => r.Scheduler == scheduler && r.Id == pairs[i].Reconfig && r.Status == "ok");
                var right = results.FirstOrDefault(r => r.Scheduler == scheduler && r.Id == pairs[i].Static && r.Status == "ok");
                if (left == null || right == null || right.MedianNs <= 0)
                {
                    row[i + 1] = "-";
                    continue;
                }

                double delta = left.MedianNs - right.MedianNs;
                double pct = 100.0 * delta / right.MedianNs;
                string sign = delta >= 0 ? "+" : "";
                row[i + 1] = sign + FormatTime(delta) + " (" + sign + pct.ToString("0", CultureInfo.InvariantCulture) + "%)";
            }

            rows.Add(row);
        }

        var headers = new string[pairs.Length + 1];
        headers[0] = "Scheduler";
        for (int i = 0; i < pairs.Length; i++)
            headers[i + 1] = pairs[i].Label;
        PrintTable(headers, rows, leftColumns: 1);
        Console.WriteLine();
    }

    static void PrintTable(string[] headers, List<string[]> rows, int leftColumns)
    {
        int cols = headers.Length;
        var width = new int[cols];
        for (int c = 0; c < cols; c++)
            width[c] = headers[c].Length;
        foreach (var row in rows)
        {
            for (int c = 0; c < cols; c++)
                width[c] = Math.Max(width[c], row[c].Length);
        }

        WriteRow(headers, width, leftColumns);
        Console.WriteLine(string.Join("  ", width.Select(w => new string('-', w))));
        foreach (var row in rows)
            WriteRow(row, width, leftColumns);
    }

    static void WriteRow(string[] row, int[] width, int leftColumns)
    {
        for (int c = 0; c < row.Length; c++)
        {
            if (c > 0)
                Console.Write("  ");
            Console.Write(c < leftColumns ? row[c].PadRight(width[c]) : row[c].PadLeft(width[c]));
        }

        Console.WriteLine();
    }

    static string FormatTime(double ns)
    {
        if (double.IsNaN(ns) || double.IsInfinity(ns))
            return "n/a";
        double abs = Math.Abs(ns);
        if (abs < 1_000)
            return ns.ToString("0.0", CultureInfo.InvariantCulture) + " ns";
        if (abs < 1_000_000)
            return (ns / 1_000).ToString("0.00", CultureInfo.InvariantCulture) + " us";
        return (ns / 1_000_000).ToString("0.00", CultureInfo.InvariantCulture) + " ms";
    }

    static string FormatRate(double ops)
    {
        if (double.IsNaN(ops) || double.IsInfinity(ops) || ops <= 0)
            return "n/a";
        if (ops >= 1_000_000)
            return (ops / 1_000_000).ToString("0.00", CultureInfo.InvariantCulture) + "M/s";
        if (ops >= 1_000)
            return (ops / 1_000).ToString("0.00", CultureInfo.InvariantCulture) + "k/s";
        return ops.ToString("0", CultureInfo.InvariantCulture) + "/s";
    }

    static string FormatBytes(double bytes)
    {
        if (double.IsNaN(bytes) || double.IsInfinity(bytes))
            return "n/a";
        return bytes.ToString("0.0", CultureInfo.InvariantCulture);
    }

    static string Short(string text, int max) =>
        text.Length <= max ? text : text[..(max - 3)] + "...";

    static string Describe(Exception ex)
    {
        ex = Wait.Unwrap(ex);
        return ex is BenchmarkFailedException ? ex.Message : ex.GetType().Name + ": " + ex.Message;
    }

    static string WriteCsv(string path, Options opt, List<Cell> results)
    {
        try
        {
            string full = Path.GetFullPath(path);
            if (Directory.Exists(full) || path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar))
                full = Path.Combine(full, "fluorine-benchmarks.csv");
            string? directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var csv = new StringBuilder();
            csv.AppendLine("Scheduler,Id,Name,Status,MedianNs,MinNs,MaxNs,Q1Ns,Q3Ns,OpsPerSec,BytesPerOpCaller,BytesPerOpScheduler,ReactionsPerOp,OpsPerRound,Rounds,Mode,Note");
            foreach (var cell in results)
            {
                csv.Append(Csv(cell.Scheduler)).Append(',')
                    .Append(Csv(cell.Id)).Append(',')
                    .Append(Csv(cell.Name)).Append(',')
                    .Append(Csv(cell.Status)).Append(',')
                    .Append(Num(cell.Status == "ok" ? cell.MedianNs : double.NaN)).Append(',')
                    .Append(Num(cell.Status == "ok" ? cell.MinNs : double.NaN)).Append(',')
                    .Append(Num(cell.Status == "ok" ? cell.MaxNs : double.NaN)).Append(',')
                    .Append(Num(cell.Status == "ok" ? cell.Q1Ns : double.NaN)).Append(',')
                    .Append(Num(cell.Status == "ok" ? cell.Q3Ns : double.NaN)).Append(',')
                    .Append(Num(cell.Status == "ok" ? cell.OpsPerSec : double.NaN)).Append(',')
                    .Append(Num(cell.Status == "ok" ? cell.BytesCaller : double.NaN)).Append(',')
                    .Append(Num(cell.Status == "ok" ? cell.BytesSched : double.NaN)).Append(',')
                    .Append(cell.ReactionsPerOp.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(cell.OpsPerRound.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(cell.Rounds.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(opt.Quick ? "quick" : "default").Append(',')
                    .Append(Csv(cell.Note))
                    .AppendLine();
            }

            File.WriteAllText(full, csv.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return full;
        }
        catch (Exception ex)
        {
            Console.WriteLine("CSV was not written: " + ex.Message);
            return "(not written)";
        }
    }

    static string Num(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return "";
        return value.ToString("0.##", CultureInfo.InvariantCulture);
    }

    static string Csv(string value)
    {
        if (value.IndexOfAny([',', '"', '\n', '\r']) < 0)
            return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    static void ListCatalog(Options opt)
    {
        Console.WriteLine("Schedulers");
        foreach (var kind in SchedulerKind.All)
        {
            string mark = opt.MatchesScheduler(kind) ? "" : " (filtered out)";
            Console.WriteLine($"  {kind.Key,-12} {kind.Name}{mark}");
        }

        Console.WriteLine();
        Console.WriteLine("Benchmarks");
        foreach (var scenario in Scenarios.All)
        {
            if (!opt.Matches(scenario))
                continue;
            string where = scenario.UsesScheduler ? "each scheduler" : "once, no scheduler";
            Console.WriteLine($"  {scenario.Id,-8} {scenario.Name,-46} {where}");
        }
    }

    static void Help()
    {
        Console.WriteLine(
            """
            Fluorine benchmark suite

            Build and run from the repository root:

                dotnet run -c Release --project perf/Fluorine.Benchmarks -- [options]

            Options:
              --scheduler <list>   Comma-separated schedulers to run:
                                   thread, pooled, dispatcher, winforms, puddle, circuit
              --filter <list>      Comma-separated substrings matched against the benchmark
                                   id and name. Example: --filter B2,T-C1
                                   --filter T- selects the batched rows. --filter B1 also
                                   matches T-B1, and --filter B2 also matches T-B2-10.
              --quick              Smoke run: 2 measured rounds, 1 warmup, 15 ms target
              --rounds <n>         Measured rounds per cell (default 7, or 2 with --quick)
              --csv <path>         CSV file, or a directory (default perf/results/fluorine-benchmarks.csv)
              --list               List benchmarks and schedulers, then exit
              --help               Show this text

            Baselines A1 and A2 do not use a scheduler. They run unless --filter excludes them.
            A failing cell is printed and the suite continues with the next cell.
            """);
    }
}

readonly record struct Sample(long Ticks, long CallerBytes, long SchedBytes, int Ops);

sealed class Cell
{
    public string Scheduler { get; private init; } = "";
    public string Id { get; private init; } = "";
    public string Name { get; private init; } = "";
    public string Status { get; private init; } = "";
    public string Note { get; private init; } = "";
    public double MedianNs { get; private init; }
    public double MinNs { get; private init; }
    public double MaxNs { get; private init; }
    public double Q1Ns { get; private init; }
    public double Q3Ns { get; private init; }
    public double OpsPerSec { get; private init; }
    public double BytesCaller { get; private init; }
    public double BytesSched { get; private init; }
    public int ReactionsPerOp { get; private init; }
    public int OpsPerRound { get; private init; }
    public int Rounds { get; private init; }

    public string Brief()
    {
        string per = ReactionsPerOp > 0
            ? "  " + (MedianNs / ReactionsPerOp).ToString("0.0", CultureInfo.InvariantCulture) + " ns/reaction"
            : "";
        return string.Create(CultureInfo.InvariantCulture,
            $"{MedianNs:0.0} ns   {OpsPerSec:0}/s   n={OpsPerRound}{per}");
    }

    public static Cell FromSamples(string scheduler, Scenario scenario, Sample[] samples, int rounds)
    {
        double[] ns = samples.Select(s => s.Ticks * (1_000_000_000.0 / Stopwatch.Frequency) / s.Ops).ToArray();
        Array.Sort(ns);
        double median = Percentile(ns, 0.5);
        double[] caller = samples.Select(s => s.CallerBytes / (double)s.Ops).ToArray();
        Array.Sort(caller);
        double bytesSched = double.NaN;
        if (samples.Length > 0 && samples[0].SchedBytes >= 0)
        {
            double[] sched = samples.Select(s => s.SchedBytes / (double)s.Ops).ToArray();
            Array.Sort(sched);
            bytesSched = Percentile(sched, 0.5);
        }

        return new Cell
        {
            Scheduler = scheduler,
            Id = scenario.Id,
            Name = scenario.Name,
            Status = "ok",
            MedianNs = median,
            MinNs = ns[0],
            MaxNs = ns[^1],
            Q1Ns = Percentile(ns, 0.25),
            Q3Ns = Percentile(ns, 0.75),
            OpsPerSec = median > 0 ? 1_000_000_000.0 / median : 0,
            BytesCaller = Percentile(caller, 0.5),
            BytesSched = bytesSched,
            ReactionsPerOp = scenario.ReactionsPerOp,
            OpsPerRound = samples[0].Ops,
            Rounds = rounds
        };
    }

    public static Cell Failed(string scheduler, Scenario scenario, string message) => new()
    {
        Scheduler = scheduler,
        Id = scenario.Id,
        Name = scenario.Name,
        Status = "error",
        Note = message,
        ReactionsPerOp = scenario.ReactionsPerOp,
        BytesSched = double.NaN,
        MedianNs = double.NaN
    };

    public static Cell Skipped(string scheduler, Scenario scenario, string message) => new()
    {
        Scheduler = scheduler,
        Id = scenario.Id,
        Name = scenario.Name,
        Status = "skipped",
        Note = message,
        ReactionsPerOp = scenario.ReactionsPerOp,
        BytesSched = double.NaN,
        MedianNs = double.NaN
    };

    static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 1)
            return sorted[0];
        double x = p * (sorted.Length - 1);
        int i = (int)Math.Floor(x);
        double fraction = x - i;
        if (i >= sorted.Length - 1)
            return sorted[^1];
        return sorted[i] * (1 - fraction) + sorted[i + 1] * fraction;
    }
}

sealed class Options
{
    const string DefaultCsv = "perf/results/fluorine-benchmarks.csv";

    public bool Help { get; private init; }
    public bool List { get; private init; }
    public bool Quick { get; private init; }
    public int Rounds { get; private init; }
    public int Warmup { get; private init; }
    public double TargetMs { get; private init; }
    public string CsvPath { get; private init; } = "";
    public List<string> Filters { get; private init; } = [];
    public List<string> Schedulers { get; private init; } = [];

    public bool Matches(Scenario scenario)
    {
        if (Filters.Count == 0)
            return true;
        foreach (string filter in Filters)
        {
            if (scenario.Id.Contains(filter, StringComparison.OrdinalIgnoreCase))
                return true;
            if (scenario.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public bool MatchesScheduler(SchedulerKind kind)
    {
        if (Schedulers.Count == 0)
            return true;
        return Schedulers.Any(kind.Matches);
    }

    public static Options Parse(string[] args)
    {
        bool help = false;
        bool list = false;
        bool quick = false;
        int? rounds = null;
        string csv = DefaultCsv;
        var filters = new List<string>();
        var schedulers = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--help" or "-h" or "/?")
                help = true;
            else if (arg == "--list")
                list = true;
            else if (arg == "--quick")
                quick = true;
            else if (arg == "--rounds")
                rounds = ParseInt(Require(args, ref i, "--rounds"), "--rounds");
            else if (arg.StartsWith("--rounds=", StringComparison.Ordinal))
                rounds = ParseInt(arg["--rounds=".Length..], "--rounds");
            else if (arg == "--csv")
                csv = Require(args, ref i, "--csv");
            else if (arg.StartsWith("--csv=", StringComparison.Ordinal))
                csv = arg["--csv=".Length..];
            else if (arg == "--filter")
                filters.AddRange(Split(Require(args, ref i, "--filter")));
            else if (arg.StartsWith("--filter=", StringComparison.Ordinal))
                filters.AddRange(Split(arg["--filter=".Length..]));
            else if (arg == "--scheduler")
                schedulers.AddRange(Split(Require(args, ref i, "--scheduler")));
            else if (arg.StartsWith("--scheduler=", StringComparison.Ordinal))
                schedulers.AddRange(Split(arg["--scheduler=".Length..]));
            else
                throw new OptionsException("Unknown option: " + arg);
        }

        if (rounds is < 1)
            throw new OptionsException("--rounds must be at least 1.");

        foreach (string token in schedulers)
        {
            if (!SchedulerKind.All.Any(kind => kind.Matches(token)))
                throw new OptionsException("Unknown scheduler '" + token + "'. Use --list to see the names.");
        }

        int warmup = quick ? 1 : 2;
        return new Options
        {
            Help = help,
            List = list,
            Quick = quick,
            Rounds = rounds ?? (quick ? 2 : 7),
            Warmup = warmup,
            TargetMs = quick ? 15 : 50,
            CsvPath = string.IsNullOrWhiteSpace(csv) ? DefaultCsv : csv,
            Filters = filters,
            Schedulers = schedulers
        };
    }

    static string Require(string[] args, ref int index, string name)
    {
        if (index + 1 >= args.Length)
            throw new OptionsException(name + " needs a value.");
        index++;
        return args[index];
    }

    static int ParseInt(string text, string name)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            throw new OptionsException(name + " needs an integer.");
        return value;
    }

    static IEnumerable<string> Split(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

sealed class OptionsException : Exception
{
    public OptionsException(string message) : base(message)
    {
    }
}
