using System;
using System.IO;
using System.Net;
using System.Runtime.CompilerServices;

namespace Fluorine.Monitoring;

/// <summary>
/// Convenience entry points for starting and stopping Fluorine protobuf monitoring.
/// </summary>
public static class FluorineMonitor
{
    static readonly object Gate = new();
    static ProtobufMonitorBase _active;

    /// <summary>
    /// Starts a TCP monitoring server on <paramref name="port"/> (default 5999, loopback) and attaches it to
    /// <see cref="Reactive.Monitor"/>.
    /// </summary>
    public static TcpMonitorServer Start(int port = 5999, MonitorOptions options = null, IPAddress bindAddress = null)
    {
        var server = new TcpMonitorServer(port, options, bindAddress);
        Attach(server);
        return server;
    }

    /// <summary>
    /// Opens <paramref name="path"/> for writing and attaches a <see cref="StreamMonitor"/> to
    /// <see cref="Reactive.Monitor"/>.
    /// </summary>
    public static StreamMonitor StartFile(string path, MonitorOptions options = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Path cannot be empty.", nameof(path));
        var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        var monitor = new StreamMonitor(stream, options, leaveOpen: false);
        Attach(monitor);
        return monitor;
    }

    /// <summary>
    /// Attaches a <see cref="StreamMonitor"/> writing to <paramref name="stream"/>.
    /// </summary>
    public static StreamMonitor StartStream(Stream stream, MonitorOptions options = null, bool leaveOpen = true)
    {
        var monitor = new StreamMonitor(stream, options, leaveOpen);
        Attach(monitor);
        return monitor;
    }

    /// <summary>
    /// Attaches an in-memory <see cref="RecordingMonitor"/> to <see cref="Reactive.Monitor"/>.
    /// </summary>
    public static RecordingMonitor StartRecording(MonitorOptions options = null)
    {
        var monitor = new RecordingMonitor(options);
        Attach(monitor);
        return monitor;
    }

    /// <summary>
    /// Detaches and disposes the active monitor started through <see cref="FluorineMonitor"/>.
    /// </summary>
    public static void Stop()
    {
        ProtobufMonitorBase previous;
        lock (Gate)
        {
            previous = _active;
            _active = null;
        }
        if (previous != null)
        {
            if (ReferenceEquals(Reactive.Monitor, previous))
                Reactive.Monitor = null;
            previous.Dispose();
        }
    }

    static void Attach(ProtobufMonitorBase monitor)
    {
        ProtobufMonitorBase previous;
        lock (Gate)
        {
            previous = _active;
            _active = monitor;
            Reactive.Monitor = monitor;
        }
        previous?.Dispose();
    }

#if NET5_0_OR_GREATER
    /// <summary>
    /// Optional auto-start from the <c>FLUORINE_MONITOR</c> environment variable when this assembly is first loaded.
    /// Supported values: <c>tcp:5999</c> or <c>file:/path/to/trace.pb</c>.
    /// Note that a module initializer only runs once the assembly is actually referenced and loaded by the CLR;
    /// calling <see cref="Start"/> or <see cref="StartFile"/> explicitly is the reliable way to start monitoring.
    /// </summary>
#pragma warning disable CA2255
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void AutoStartFromEnvironment()
    {
        try
        {
            var spec = Environment.GetEnvironmentVariable("FLUORINE_MONITOR");
            if (string.IsNullOrWhiteSpace(spec))
                return;

            spec = spec.Trim();
            if (spec.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
            {
                var portText = spec.Substring(4).Trim();
                if (int.TryParse(portText, out var port) && port >= 0 && port <= 65535)
                    Start(port);
            }
            else if (spec.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                var path = spec.Substring(5).Trim();
                if (!string.IsNullOrEmpty(path))
                    StartFile(path);
            }
        }
        catch
        {
            // Never crash application startup due to an invalid FLUORINE_MONITOR setting.
        }
    }
#endif
}
