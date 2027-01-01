namespace Fluorine.Monitoring;

/// <summary>
/// Configuration for a Fluorine protobuf monitor.
/// </summary>
public sealed class MonitorOptions
{
    /// <summary>
    /// Event categories to emit. Defaults to <see cref="MonitorCategory.Default"/>
    /// (reads, value snapshots and equal/no-op writes are off by default).
    /// </summary>
    public MonitorCategory Categories { get; set; } = MonitorCategory.Default;

    /// <summary>
    /// Maximum length of <see cref="Protocol.ValueSnapshot.Preview"/> strings when
    /// <see cref="MonitorCategory.Values"/> is enabled. Defaults to 120 characters.
    /// </summary>
    public int MaxValuePreviewLength { get; set; } = 120;

    /// <summary>
    /// Maximum number of encoded events waiting in the async writer queue before new events are dropped
    /// and reported via <see cref="Protocol.EventsDropped"/>. Defaults to 16,384.
    /// </summary>
    public int QueueCapacity { get; set; } = 16_384;

    /// <summary>
    /// Number of recent encoded events kept in the in-memory ring buffer for replay to newly connected
    /// TCP viewers (and for <see cref="RecordingMonitor"/>). Set to 0 to disable buffering. Defaults to 10,000.
    /// </summary>
    public int RingBufferCapacity { get; set; } = 10_000;
}
