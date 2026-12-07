#nullable enable
namespace TwitchDownloaderCore.Models.Render
{
    /// <summary>
    /// Aggregated, smoothed render telemetry snapshot across all active FFmpeg encoding workers.
    /// </summary>
    public readonly record struct RenderTelemetrySnapshot(
        long EncodedFrames,
        long TotalFrames,
        double EncodedSeconds,
        double TotalSeconds,
        double ElapsedSeconds,
        double Fps,
        double Speed,
        double EstimatedRemainingSeconds,
        double Percent,
        long TotalSizeBytes,
        double BitrateKbps,
        bool IsFinal);
}
