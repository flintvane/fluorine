using System.Globalization;
using System.IO;
using System.Text;

namespace Fluorine.Benchmarks;

/// <summary>
/// Persisted operations-per-second estimates, one row per scenario and scheduler.
/// Default and quick runs share the file. A missing, empty, or unreadable file
/// leaves the collection empty so the run calibrates.
/// </summary>
sealed class OpsEstimates
{
    readonly Dictionary<(string, string), double> _values = [];

    public int Count => _values.Count;
    public bool Loaded { get; private set; }
    public string LoadNote { get; private set; } = "";
    public int SkippedLines { get; private set; }

    public bool TryGet(string scenario, string scheduler, out double opsPerSecond) =>
        _values.TryGetValue((scenario, scheduler), out opsPerSecond);

    public void Update(string scenario, string scheduler, double measuredOpsPerSecond)
    {
        if (double.IsNaN(measuredOpsPerSecond) || double.IsInfinity(measuredOpsPerSecond) || measuredOpsPerSecond <= 0)
            return;

        var key = (scenario, scheduler);
        if (_values.TryGetValue(key, out double old))
            _values[key] = 0.5 * old + 0.5 * measuredOpsPerSecond;
        else
            _values[key] = measuredOpsPerSecond;
    }

    public static OpsEstimates Load(string path)
    {
        var estimates = new OpsEstimates();
        if (!File.Exists(path))
        {
            estimates.LoadNote = "no file yet, this run will calibrate";
            return estimates;
        }

        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception)
        {
            estimates.LoadNote = "file is unreadable, treating it as no estimates";
            return estimates;
        }

        if (lines.Length == 0 || lines.All(string.IsNullOrWhiteSpace))
        {
            estimates.LoadNote = "file is empty, this run will calibrate";
            return estimates;
        }

        int invalid = 0;
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;

            string[] parts = SplitCsv(line);
            if (parts.Length < 3)
            {
                invalid++;
                continue;
            }

            string scenario = parts[0].Trim();
            string scheduler = parts[1].Trim();
            if (scenario.Length == 0 || scheduler.Length == 0)
            {
                invalid++;
                continue;
            }

            if (scenario.Equals("scenario", StringComparison.OrdinalIgnoreCase)
                && scheduler.Equals("scheduler", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!double.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double ops)
                || double.IsNaN(ops) || double.IsInfinity(ops) || ops <= 0)
            {
                invalid++;
                continue;
            }

            estimates._values[(scenario, scheduler)] = ops;
        }

        if (estimates._values.Count == 0)
        {
            estimates.LoadNote = "file is unreadable, treating it as no estimates";
            return estimates;
        }

        estimates.Loaded = true;
        estimates.SkippedLines = invalid;
        estimates.LoadNote = "loaded";
        return estimates;
    }

    public void Save(string path)
    {
        string full = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var csv = new StringBuilder();
        csv.Append("scenario,scheduler,ops_per_second\n");
        foreach (var key in _values.Keys
            .OrderBy(k => k.Item2, StringComparer.Ordinal)
            .ThenBy(k => k.Item1, StringComparer.Ordinal))
        {
            csv.Append(key.Item1).Append(',')
                .Append(key.Item2).Append(',')
                .Append(_values[key].ToString("0.####", CultureInfo.InvariantCulture))
                .Append('\n');
        }

        // Temp lives outside the repo. perf/ops-estimates.csv is tracked, so a leftover
        // next to it would show up as an untracked file.
        string tmp = Path.Combine(Path.GetTempPath(), "fluorine-ops-estimates-" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            File.WriteAllText(tmp, csv.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tmp, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }

    static string[] SplitCsv(string line)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == ',')
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        parts.Add(current.ToString());
        return parts.ToArray();
    }
}
