using System.Diagnostics;
using System.Runtime.CompilerServices;
using TwitchDownloaderCore.Interfaces;
using TwitchDownloaderCore.Models.Render;
using TwitchDownloaderCore.Rendering;

namespace TwitchDownloaderCore.Tests.ModelTests
{
    public class RenderProgressTrackerTests
    {
        private sealed class RecordingTaskProgress : ITaskProgress
        {
            public List<(int Percent, TimeSpan Elapsed, TimeSpan Remaining)> ProgressReports { get; } = [];
            public List<RenderTelemetrySnapshot> TelemetrySnapshots { get; } = [];

            public void SetStatus(string status) { }
            public void SetTemplateStatus(string statusTemplate, int initialPercent) { }
            public void SetTemplateStatus(string statusTemplate, int initialPercent, TimeSpan initialTime1, TimeSpan initialTime2) { }
            public void ReportProgress(int percent) { }
            public void ReportProgress(int percent, TimeSpan time1, TimeSpan time2) => ProgressReports.Add((percent, time1, time2));
            public void ReportRenderTelemetry(in RenderTelemetrySnapshot telemetry) => TelemetrySnapshots.Add(telemetry);
            public void LogVerbose(string logMessage) { }
            public void LogVerbose(DefaultInterpolatedStringHandler logMessage) { }
            public void LogInfo(string logMessage) { }
            public void LogInfo(DefaultInterpolatedStringHandler logMessage) { }
            public void LogWarning(string logMessage) { }
            public void LogWarning(DefaultInterpolatedStringHandler logMessage) { }
            public void LogError(string logMessage) { }
            public void LogError(DefaultInterpolatedStringHandler logMessage) { }
            public void LogFfmpeg(string logMessage) { }
        }

        [Fact]
        public void TryParseFfmpegStatsLine_ParsesStandardAndLargeHoursLines()
        {
            bool parsed1 = RenderProgressTracker.TryParseFfmpegStatsLine(
                "frame=  600 fps=180.5 q=-1.0 size=    1024KiB time=00:00:10.05 bitrate= 834.5kbits/s speed=3.01x",
                out long timeUs1,
                out long? size1);

            Assert.True(parsed1);
            Assert.Equal(10_050_000L, timeUs1);
            Assert.Equal(1024L * 1024L, size1);

            bool parsed2 = RenderProgressTracker.TryParseFfmpegStatsLine(
                "frame=5670150 fps=190.1 q=-1.0 Lsize=   2.5MiB time=26:15:02.5 bitrate= 120.0kbits/s speed=3.17x",
                out long timeUs2,
                out long? size2);

            Assert.True(parsed2);
            long expectedUs2 = ((26L * 3600L) + (15L * 60L) + 2L) * 1_000_000L + 500_000L;
            Assert.Equal(expectedUs2, timeUs2);
            Assert.Equal((long)Math.Round(2.5 * 1024 * 1024), size2);
        }

        [Theory]
        [InlineData("frame=    0 fps=0.0 q=0.0 size=       0KiB time=N/A bitrate=N/A speed=N/A")]
        [InlineData("frame=    1 fps=0.0 q=0.0 size=       0KiB time=-00:00:00.01 bitrate=N/A speed=N/A")]
        [InlineData("Input #0, nut, from 'pipe:':")]
        [InlineData("")]
        public void TryParseFfmpegStatsLine_IgnoresInvalidOrNonStatsLines(string line)
        {
            Assert.False(RenderProgressTracker.TryParseFfmpegStatsLine(line, out _, out _));
        }

        [Fact]
        public void AggregatesMultipleWorkers_ClampsPreFinalPercent_AndEmitsFinal()
        {
            var progress = new RecordingTaskProgress();
            double fakeElapsed = 5.0;
            // 3 segments of 60 seconds each at 60 FPS (3600 ticks each, 10800 total)
            using var tracker = new RenderProgressTracker(
                segmentTickCounts: [3600, 3600, 3600],
                totalTicks: 10800,
                framerate: 60,
                stopwatch: new Stopwatch(),
                progress: progress,
                elapsedSecondsProvider: () => fakeElapsed);

            tracker.ReportFfmpegStderrLine(0, "frame=1200 fps=120.0 size=512KiB time=00:00:20.00 bitrate=200kbits/s speed=2.00x");
            tracker.ReportFfmpegStderrLine(1, "frame=900 fps=90.0 size=256KiB time=00:00:15.00 bitrate=150kbits/s speed=1.50x");
            tracker.ReportFfmpegStderrLine(2, "frame=600 fps=60.0 size=256KiB time=00:00:10.00 bitrate=100kbits/s speed=1.00x");

            tracker.EmitProgressNow();

            Assert.Single(progress.TelemetrySnapshots);
            var snap = progress.TelemetrySnapshots[0];
            Assert.False(snap.IsFinal);
            Assert.Equal(45.0, snap.EncodedSeconds, 3);
            Assert.Equal(2700L, snap.EncodedFrames);
            Assert.Equal(25.0, snap.Percent, 2);
            Assert.Equal(1024L * 1024L, snap.TotalSizeBytes);
            Assert.True(snap.Speed > 0);
            Assert.True(snap.Fps > 0);
            Assert.True(snap.EstimatedRemainingSeconds > 0);

            // Even if all workers finish, pre-final snapshot must stay < 100% until EmitFinal (post-concat)
            tracker.MarkWorkerCompleted(0);
            tracker.MarkWorkerCompleted(1);
            tracker.MarkWorkerCompleted(2);
            fakeElapsed = 20.0;
            tracker.EmitProgressNow();

            Assert.Equal(2, progress.TelemetrySnapshots.Count);
            Assert.True(progress.TelemetrySnapshots[1].Percent <= 99.9);
            Assert.Equal(99, progress.ProgressReports[1].Percent);

            // Final emission after concat reports 100% and IsFinal = true
            fakeElapsed = 21.0;
            tracker.EmitFinal();

            Assert.Equal(3, progress.TelemetrySnapshots.Count);
            Assert.True(progress.TelemetrySnapshots[2].IsFinal);
            Assert.Equal(100.0, progress.TelemetrySnapshots[2].Percent);
            Assert.Equal(10800L, progress.TelemetrySnapshots[2].EncodedFrames);
            Assert.Equal(100, progress.ProgressReports[2].Percent);
            Assert.Equal(TimeSpan.Zero, progress.ProgressReports[2].Remaining);
        }

        [Fact]
        public void FallbackToPipeWrittenTicks_WaitsBeforeEngaging_AndRemainsMonotonic()
        {
            var progress = new RecordingTaskProgress();
            double fakeElapsed = 0.5;
            using var tracker = new RenderProgressTracker(
                segmentTickCounts: [6000],
                totalTicks: 6000,
                framerate: 60,
                stopwatch: new Stopwatch(),
                progress: progress,
                elapsedSecondsProvider: () => fakeElapsed);

            // Producer/pipe races ahead at startup before FFmpeg prints its first stats line
            tracker.ReportPipeWrittenTicks(0, 1200);
            var earlySnap = tracker.SampleSnapshot();
            Assert.Equal(0.0, earlySnap.EncodedSeconds, 3);

            // After fallback delay (e.g. user passed -nostats), pipe ticks drive progress
            fakeElapsed = 2.5;
            var fallbackSnap = tracker.SampleSnapshot();
            Assert.Equal(20.0, fallbackSnap.EncodedSeconds, 3);

            // If an FFmpeg stats line arrives with a lower timestamp, high-water prevents backward jump
            tracker.ReportFfmpegStderrLine(0, "frame=600 fps=60.0 size=100KiB time=00:00:10.00 bitrate=80kbits/s speed=1.00x");
            fakeElapsed = 3.0;
            var monotonicSnap = tracker.SampleSnapshot();
            Assert.True(monotonicSnap.EncodedSeconds >= fallbackSnap.EncodedSeconds);
        }

        [Fact]
        public void FormatHelpers_MatchCanonicalFfmpegStatsAndProgressPipeSchemas()
        {
            var snapshot = new RenderTelemetrySnapshot(
                EncodedFrames: 12345,
                TotalFrames: 60000,
                EncodedSeconds: 205.75,
                TotalSeconds: 1000.0,
                ElapsedSeconds: 67.68,
                Fps: 182.4,
                Speed: 3.04,
                EstimatedRemainingSeconds: 261.27,
                Percent: 20.575,
                TotalSizeBytes: 12_345_344,
                BitrateKbps: 480.0,
                IsFinal: false);

            string statsLine = RenderProgressTracker.FormatFfmpegStatsLine(in snapshot);
            Assert.Contains("frame=12345", statsLine);
            Assert.Contains("fps=182.4", statsLine);
            Assert.Contains("size=   12056KiB", statsLine);
            Assert.Contains("time=00:03:25.75", statsLine);
            Assert.Contains("bitrate= 480.0kbits/s", statsLine);
            Assert.Contains("speed=3.04x", statsLine);

            string progressBlock = RenderProgressTracker.FormatFfmpegProgressBlock(in snapshot);
            Assert.Contains("frame=12345\n", progressBlock);
            Assert.Contains("fps=182.40\n", progressBlock);
            Assert.Contains("total_size=12345344\n", progressBlock);
            Assert.Contains("out_time_us=205750000\n", progressBlock);
            Assert.Contains("out_time_ms=205750000\n", progressBlock);
            Assert.Contains("out_time=00:03:25.750000\n", progressBlock);
            Assert.Contains("speed=3.04x\n", progressBlock);
            Assert.EndsWith("progress=continue", progressBlock);

            var finalSnapshot = snapshot with { IsFinal = true, EncodedFrames = 60000, EncodedSeconds = 1000.0 };
            string finalBlock = RenderProgressTracker.FormatFfmpegProgressBlock(in finalSnapshot);
            Assert.EndsWith("progress=end", finalBlock);
        }
    }
}
