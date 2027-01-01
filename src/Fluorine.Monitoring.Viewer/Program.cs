using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using Fluorine.Monitoring.Protocol;
using Google.Protobuf;

namespace Fluorine.Monitoring.Viewer;

static class Program
{
    static readonly ConcurrentDictionary<ulong, string> Schedulers = new();
    static readonly ConcurrentDictionary<ulong, string> Reactors = new();
    static readonly ConcurrentDictionary<ulong, string> Reactions = new();
    static readonly ConcurrentDictionary<ulong, string> Registers = new();
    static bool _inReplay;

    static int Main(string[] args)
    {
        if (args.Length > 0 && (args[0] == "-h" || args[0] == "--help"))
        {
            PrintUsage();
            return 0;
        }

        string filePath = null;
        string host = "127.0.0.1";
        int port = 5999;

        if (args.Length >= 2 && (args[0] == "--file" || args[0] == "-f"))
        {
            filePath = args[1];
        }
        else if (args.Length == 1)
        {
            if (File.Exists(args[0]))
            {
                filePath = args[0];
            }
            else if (TryParseHostPort(args[0], out var parsedHost, out var parsedPort))
            {
                host = parsedHost;
                port = parsedPort;
            }
            else
            {
                Console.Error.WriteLine($"Unrecognized argument: {args[0]}");
                PrintUsage();
                return 2;
            }
        }

        if (filePath != null)
            return RunFile(filePath);

        return RunTcp(host, port);
    }

    static void PrintUsage()
    {
        Console.WriteLine("Fluorine Monitoring Viewer");
        Console.WriteLine("Usage:");
        Console.WriteLine("  Fluorine.Monitoring.Viewer                  Connect to 127.0.0.1:5999");
        Console.WriteLine("  Fluorine.Monitoring.Viewer <host>:<port>    Connect to a TCP monitor");
        Console.WriteLine("  Fluorine.Monitoring.Viewer <port>           Connect to 127.0.0.1:<port>");
        Console.WriteLine("  Fluorine.Monitoring.Viewer --file <path>    Read a recorded protobuf file");
        Console.WriteLine();
        Console.WriteLine("Interactive commands (TCP mode):");
        Console.WriteLine("  trigger reaction <id>   Manually trigger a reaction by id");
        Console.WriteLine("  trigger register <id>   Manually trigger a register by id");
        Console.WriteLine("  quit                    Disconnect and exit");
    }

    static bool TryParseHostPort(string input, out string host, out int port)
    {
        host = "127.0.0.1";
        port = 5999;
        if (int.TryParse(input, out var onlyPort) && onlyPort > 0 && onlyPort <= 65535)
        {
            port = onlyPort;
            return true;
        }
        var colon = input.LastIndexOf(':');
        if (colon <= 0) return false;
        host = input.Substring(0, colon);
        return int.TryParse(input.Substring(colon + 1), out port) && port > 0 && port <= 65535;
    }

    static int RunFile(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        while (fs.Position < fs.Length)
        {
            Envelope env;
            try
            {
                env = Envelope.Parser.ParseDelimitedFrom(fs);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error reading {path}: {ex.Message}");
                return 1;
            }
            if (env == null) break;
            PrintEnvelope(env);
        }
        return 0;
    }

    static int RunTcp(string host, int port)
    {
        using var client = new TcpClient();
        try
        {
            client.Connect(host, port);
            client.NoDelay = true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to connect to {host}:{port}: {ex.Message}");
            return 1;
        }

        Console.WriteLine($"Connected to {host}:{port}. Type 'trigger reaction <id>', 'trigger register <id>', or 'quit'.");
        using var stream = client.GetStream();
        var writeLock = new object();
        using var cts = new CancellationTokenSource();

        var inputThread = new Thread(() => CommandLoop(stream, writeLock, cts))
        {
            IsBackground = true,
            Name = "Viewer.Stdin"
        };
        inputThread.Start();

        try
        {
            while (!cts.IsCancellationRequested)
            {
                var env = Envelope.Parser.ParseDelimitedFrom(stream);
                if (env == null)
                    break;
                PrintEnvelope(env);
            }
        }
        catch (Exception ex) when (!cts.IsCancellationRequested)
        {
            Console.Error.WriteLine($"Disconnected: {ex.Message}");
        }
        finally
        {
            cts.Cancel();
        }

        return 0;
    }

    static void CommandLoop(NetworkStream stream, object writeLock, CancellationTokenSource cts)
    {
        ulong requestId = 0;
        try
        {
            while (!cts.IsCancellationRequested)
            {
                var line = Console.ReadLine();
                if (line == null)
                    break;

                line = line.Trim();
                if (line.Length == 0)
                    continue;

                if (line.Equals("quit", StringComparison.OrdinalIgnoreCase) ||
                    line.Equals("exit", StringComparison.OrdinalIgnoreCase))
                {
                    cts.Cancel();
                    try { stream.Close(); } catch { }
                    break;
                }

                if (line.Equals("help", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine("Commands: trigger reaction <id> | trigger register <id> | quit");
                    continue;
                }

                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                Command cmd = null;
                if (parts.Length == 3 && parts[0].Equals("trigger", StringComparison.OrdinalIgnoreCase) && ulong.TryParse(parts[2], out var id))
                {
                    if (parts[1].Equals("reaction", StringComparison.OrdinalIgnoreCase))
                        cmd = new Command { RequestId = ++requestId, TriggerReaction = new TriggerReactionCommand { ReactionId = id } };
                    else if (parts[1].Equals("register", StringComparison.OrdinalIgnoreCase))
                        cmd = new Command { RequestId = ++requestId, TriggerRegister = new TriggerRegisterCommand { RegisterId = id } };
                }

                if (cmd == null)
                {
                    Console.WriteLine("Unknown command. Use: trigger reaction <id> | trigger register <id> | quit");
                    continue;
                }

                lock (writeLock)
                {
                    cmd.WriteDelimitedTo(stream);
                    stream.Flush();
                }
            }
        }
        catch
        {
            // Stream closed.
        }
    }

    static string RegLabel(ulong id)
        => id == 0 ? "-" : Registers.TryGetValue(id, out var n) && !string.IsNullOrEmpty(n) ? $"#{id}({n})" : $"#{id}";

    static string RxLabel(ulong id)
        => id == 0 ? "-" : Reactions.TryGetValue(id, out var n) && !string.IsNullOrEmpty(n) ? $"#{id}({n})" : $"#{id}";

    static string ReactorLabel(ulong id)
        => id == 0 ? "-" : Reactors.TryGetValue(id, out var n) && !string.IsNullOrEmpty(n) ? $"#{id}({n})" : $"#{id}";

    static string SchedLabel(ulong id)
        => id == 0 ? "-" : Schedulers.TryGetValue(id, out var n) && !string.IsNullOrEmpty(n) ? $"S{id}({n})" : $"S{id}";

    static string FormatValue(ValueSnapshot snap)
    {
        if (snap == null) return string.Empty;
        if (snap.IsNull) return "null";
        return snap.Truncated ? ("\"" + snap.Preview + "...\"") : ("\"" + snap.Preview + "\"");
    }

    internal static void PrintEnvelope(Envelope env)
    {
        if (env.EventCase == Envelope.EventOneofCase.ReplayBegin)
        {
            _inReplay = true;
            Console.WriteLine($"--- replay begin ({env.ReplayBegin.Count} events, oldest #{env.ReplayBegin.OldestSequence}) ---");
            return;
        }
        if (env.EventCase == Envelope.EventOneofCase.ReplayEnd)
        {
            _inReplay = false;
            Console.WriteLine("--- replay end (live stream follows) ---");
            return;
        }

        var ms = env.TimeNs / 1_000_000.0;
        var replayTag = _inReplay ? "[R] " : "";
        var prefix = $"{replayTag}[{env.Sequence,6}] +{ms,10:F3}ms T{env.ThreadId,-3} {SchedLabel(env.SchedulerId),-14}";

        var detail = env.EventCase switch
        {
            Envelope.EventOneofCase.Hello =>
                $"Hello v{env.Hello.ProtocolVersion} lib={env.Hello.LibraryVersion} {env.Hello.Platform} ({env.Hello.RuntimeVersion}) cats=0x{env.Hello.Categories:X} values={env.Hello.ValuesIncluded}",
            Envelope.EventOneofCase.EventsDropped =>
                $"EventsDropped count={env.EventsDropped.Count} firstLost=#{env.EventsDropped.FirstLostSequence}",
            Envelope.EventOneofCase.SessionEnd =>
                $"SessionEnd reason={env.SessionEnd.Reason}",
            Envelope.EventOneofCase.SchedulerCreated => HandleSchedulerCreated(env.SchedulerCreated),
            Envelope.EventOneofCase.SchedulerTurnStarted =>
                $"SchedulerTurnStarted rx={RxLabel(env.SchedulerTurnStarted.ReactionId)}",
            Envelope.EventOneofCase.SchedulerTurnFinished =>
                $"SchedulerTurnFinished rx={RxLabel(env.SchedulerTurnFinished.ReactionId)} dur={env.SchedulerTurnFinished.DurationNs / 1_000_000.0:F3}ms",
            Envelope.EventOneofCase.SchedulerShutdown =>
                $"SchedulerShutdown phase={env.SchedulerShutdown.Phase}",
            Envelope.EventOneofCase.ReactorCreated => HandleReactorCreated(env.ReactorCreated),
            Envelope.EventOneofCase.ReactorDisposed =>
                $"ReactorDisposed reactor={ReactorLabel(env.ReactorDisposed.ReactorId)} shutdown={env.ReactorDisposed.FromShutdown}",
            Envelope.EventOneofCase.ReactorCleared =>
                $"ReactorCleared reactor={ReactorLabel(env.ReactorCleared.ReactorId)} disposed={env.ReactorCleared.ReactionsDisposed}",
            Envelope.EventOneofCase.WeakReactorCollected =>
                $"WeakReactorCollected reactor={ReactorLabel(env.WeakReactorCollected.ReactorId)} sched={SchedLabel(env.WeakReactorCollected.SchedulerId)}",
            Envelope.EventOneofCase.ReactionCreated => HandleReactionCreated(env.ReactionCreated),
            Envelope.EventOneofCase.ReactionQueued =>
                $"ReactionQueued rx={RxLabel(env.ReactionQueued.ReactionId)} cause={env.ReactionQueued.Cause} change={env.ReactionQueued.Change}" +
                (env.ReactionQueued.RegisterId != 0 ? $" reg={RegLabel(env.ReactionQueued.RegisterId)}" : "") +
                (env.ReactionQueued.DelayMs != 0 ? $" delay={env.ReactionQueued.DelayMs}ms" : ""),
            Envelope.EventOneofCase.ReactionStarted =>
                $"ReactionStarted rx={RxLabel(env.ReactionStarted.ReactionId)} run={env.ReactionStarted.Run}" +
                (env.ReactionStarted.Nested ? " nested" : "") + (env.ReactionStarted.Detaching ? " detaching" : ""),
            Envelope.EventOneofCase.ReactionFinished =>
                $"ReactionFinished rx={RxLabel(env.ReactionFinished.ReactionId)} run={env.ReactionFinished.Run} dur={env.ReactionFinished.DurationNs / 1_000_000.0:F3}ms kept={env.ReactionFinished.DependenciesKept} dropped={env.ReactionFinished.DependenciesDropped}" +
                (env.ReactionFinished.Threw ? " THREW" : ""),
            Envelope.EventOneofCase.ReactionDisposed =>
                $"ReactionDisposed rx={RxLabel(env.ReactionDisposed.ReactionId)} reactor={ReactorLabel(env.ReactionDisposed.ReactorId)}",
            Envelope.EventOneofCase.ReactionException =>
                $"ReactionException rx={RxLabel(env.ReactionException.ReactionId)} run={env.ReactionException.Run} {env.ReactionException.ExceptionType}: {env.ReactionException.Message}",
            Envelope.EventOneofCase.ReactionExecuted =>
                $"ReactionExecuted rx={RxLabel(env.ReactionExecuted.ReactionId)} merged={env.ReactionExecuted.MergedIntoOuterRun}",
            Envelope.EventOneofCase.RegisterCreated => HandleRegisterCreated(env.RegisterCreated),
            Envelope.EventOneofCase.RegisterNamed => HandleRegisterNamed(env.RegisterNamed),
            Envelope.EventOneofCase.RegisterWritten =>
                $"RegisterWritten reg={RegLabel(env.RegisterWritten.RegisterId)} changed={env.RegisterWritten.Changed}" +
                (env.RegisterWritten.OldValue != null || env.RegisterWritten.NewValue != null
                    ? $" {FormatValue(env.RegisterWritten.OldValue)} -> {FormatValue(env.RegisterWritten.NewValue)}"
                    : "") +
                (env.RegisterWritten.WriterReactionId != 0 ? $" by={RxLabel(env.RegisterWritten.WriterReactionId)}" : ""),
            Envelope.EventOneofCase.RegisterTriggered =>
                $"RegisterTriggered reg={RegLabel(env.RegisterTriggered.RegisterId)} listeners={env.RegisterTriggered.ListenerCount}",
            Envelope.EventOneofCase.ReadRecorded =>
                $"ReadRecorded reg={RegLabel(env.ReadRecorded.RegisterId)} rx={RxLabel(env.ReadRecorded.ReactionId)} new={env.ReadRecorded.NewDependency}",
            Envelope.EventOneofCase.DependencyAdded =>
                $"DependencyAdded reg={RegLabel(env.DependencyAdded.RegisterId)} -> rx={RxLabel(env.DependencyAdded.ReactionId)}",
            Envelope.EventOneofCase.DependencyRemoved =>
                $"DependencyRemoved reg={RegLabel(env.DependencyRemoved.RegisterId)} -x-> rx={RxLabel(env.DependencyRemoved.ReactionId)} reason={env.DependencyRemoved.Reason}",
            Envelope.EventOneofCase.PauseChanged =>
                $"PauseChanged rx={RxLabel(env.PauseChanged.ReactionId)} paused={env.PauseChanged.Paused}",
            Envelope.EventOneofCase.UnhandledException =>
                $"UnhandledException rx={RxLabel(env.UnhandledException.ReactionId)} {env.UnhandledException.ExceptionType}: {env.UnhandledException.Message}",
            Envelope.EventOneofCase.CommandResult =>
                $"CommandResult req={env.CommandResult.RequestId} ok={env.CommandResult.Ok}" +
                (!string.IsNullOrEmpty(env.CommandResult.Error) ? (" err=\"" + env.CommandResult.Error + "\"") : ""),
            _ => env.EventCase.ToString()
        };

        Console.WriteLine($"{prefix} {detail}");
    }

    static string HandleSchedulerCreated(SchedulerCreated e)
    {
        if (!string.IsNullOrEmpty(e.Name))
            Schedulers[e.SchedulerId] = e.Name;
        else if (!string.IsNullOrEmpty(e.TypeName))
            Schedulers[e.SchedulerId] = e.TypeName;
        return $"SchedulerCreated {SchedLabel(e.SchedulerId)} type={e.TypeName} thread={e.OwnerThreadId} default={e.IsDefault}";
    }

    static string HandleReactorCreated(ReactorCreated e)
    {
        if (!string.IsNullOrEmpty(e.Name))
            Reactors[e.ReactorId] = e.Name;
        return $"ReactorCreated {ReactorLabel(e.ReactorId)} sched={SchedLabel(e.SchedulerId)} keepAlive={e.KeepAlive} type={e.TypeName}";
    }

    static string HandleReactionCreated(ReactionCreated e)
    {
        var label = !string.IsNullOrEmpty(e.Name) ? e.Name : e.LambdaName;
        if (!string.IsNullOrEmpty(label))
            Reactions[e.ReactionId] = label;
        return $"ReactionCreated {RxLabel(e.ReactionId)} reactor={ReactorLabel(e.ReactorId)} kind={e.Kind}" +
               (e.ComputedRegisterId != 0 ? $" computed={RegLabel(e.ComputedRegisterId)}" : "");
    }

    static string HandleRegisterCreated(RegisterCreated e)
    {
        if (!string.IsNullOrEmpty(e.Name))
            Registers[e.RegisterId] = e.Name;
        else if (e.Kind == RegisterKind.Shadow && !string.IsNullOrEmpty(e.Key))
            Registers[e.RegisterId] = $"{RegLabel(e.OwnerRegisterId)}[{e.Key}]";
        return $"RegisterCreated {RegLabel(e.RegisterId)} kind={e.Kind} type={e.TypeName}" +
               (e.OwnerRegisterId != 0 ? $" owner={RegLabel(e.OwnerRegisterId)} key={e.Key}" : "") +
               (e.InitialValue != null ? $" init={FormatValue(e.InitialValue)}" : "");
    }

    static string HandleRegisterNamed(RegisterNamed e)
    {
        if (!string.IsNullOrEmpty(e.Name))
            Registers[e.RegisterId] = e.Name;
        return $"RegisterNamed #{e.RegisterId} -> \"{e.Name}\"";
    }
}
