#nullable enable
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TwitchDownloaderCore.Interfaces;
using TwitchDownloaderCore.Models.Render;

namespace TwitchDownloaderCore.Rendering
{
    /// <summary>
    /// Aggregates real FFmpeg encode progress across 1..N parallel segment workers by parsing each worker's
    /// live stderr <c>time=</c> and <c>size=</c> stats (with automatic fallback to pipe-written ticks if
    /// FFmpeg stats are suppressed), computing sliding-window EMA-smoothed speed/FPS/ETA, and formatting
    /// unified FFmpeg-compatible progress streams.
    /// </summary>
    public sealed partial class RenderProgressTracker : IDisposable
    {
        private const double SlidingWindowSeconds = 8.0;
        private const double EmaAlpha = 0.25;
        private const double FallbackPipeDelaySeconds = 2.0;

        [GeneratedRegex(@"time=\s*(?<h>\d+):(?<m>\d{2}):(?<s>\d{2})(?:\.(?<f>\d+))?", RegexOptions.CultureInvariant)]
        private static partial Regex FfmpegTimeRegex { get; }

        [GeneratedRegex(@"L?size=\s*(?<val>\d+(?:\.\d+)?)\s*(?<unit>KiB|MiB|GiB|kB|MB|GB|B)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex FfmpegSizeRegex { get; }

        private readonly int _framerate;
        private readonly int _totalTicks;
        private readonly double _totalDurationSeconds;
        private readonly int[] _segmentTicks;
        private readonly double[] _segmentDurationSeconds;
        private readonly long[] _segmentDurationUs;
        private readonly long[] _ffmpegTimeUs;
        private readonly bool[] _hasFfmpegStats;
        private readonly long[] _ffmpegSizeBytes;
        private readonly long[] _pipeWrittenTicks;
        private readonly bool[] _workerFinished;

        private readonly ITaskProgress _progress;
        private readonly Stopwatch _stopwatch;
        private readonly Func<double>? _elapsedSecondsProvider;
        private readonly object _stateLock = new();
        private readonly object _emitLock = new();
        private readonly Queue<(double ElapsedSec, double EncodedSec)> _samples = new(32);

        private double _highWaterEncodedSeconds;
        private double _smoothedSpeed;
        private bool _hasSmoothedSpeed;
        private double _lastSampleElapsedSec = -1.0;

        private Timer? _timer;
        private int _reportingIntervalMs = 500;
        private bool _paused;
        private bool _stopped;
        private bool _finalEmitted;
        private bool _disposed;

        public RenderProgressTracker(
            IReadOnlyList<int> segmentTickCounts,
            int totalTicks,
            int framerate,
            Stopwatch stopwatch,
            ITaskProgress progress,
            Func<double>? elapsedSecondsProvider = null)
        {
            if (segmentTickCounts is null || segmentTickCounts.Count == 0)
            {
                throw new ArgumentException("At least one segment is required.", nameof(segmentTickCounts));
            }

            _framerate = Math.Max(1, framerate);
            _totalTicks = Math.Max(0, totalTicks);
            _totalDurationSeconds = _totalTicks / (double)_framerate;

            int count = segmentTickCounts.Count;
            _segmentTicks = new int[count];
            _segmentDurationSeconds = new double[count];
            _segmentDurationUs = new long[count];
            _ffmpegTimeUs = new long[count];
            _hasFfmpegStats = new bool[count];
            _ffmpegSizeBytes = new long[count];
            _pipeWrittenTicks = new long[count];
            _workerFinished = new bool[count];

            for (int i = 0; i < count; i++)
            {
                int ticks = Math.Max(0, segmentTickCounts[i]);
                _segmentTicks[i] = ticks;
                double sec = ticks / (double)_framerate;
                _segmentDurationSeconds[i] = sec;
                _segmentDurationUs[i] = (long)Math.Round(sec * 1_000_000.0);
            }

            _stopwatch = stopwatch ?? throw new ArgumentNullException(nameof(stopwatch));
            _progress = progress ?? throw new ArgumentNullException(nameof(progress));
            _elapsedSecondsProvider = elapsedSecondsProvider;
        }

        public static bool TryParseFfmpegStatsLine(string? line, out long timeUs, out long? sizeBytes)
        {
            timeUs = 0;
            sizeBytes = null;

            if (string.IsNullOrEmpty(line) || !line.Contains("time=", StringComparison.Ordinal))
            {
                return false;
            }

            var timeMatch = FfmpegTimeRegex.Match(line);
            if (!timeMatch.Success)
            {
                return false;
            }

            if (!long.TryParse(timeMatch.Groups["h"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long hours)
                || !long.TryParse(timeMatch.Groups["m"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long minutes)
                || !long.TryParse(timeMatch.Groups["s"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds))
            {
                return false;
            }

            long fracUs = 0;
            var fracGroup = timeMatch.Groups["f"];
            if (fracGroup.Success && fracGroup.Length > 0)
            {
                ReadOnlySpan<char> fracSpan = fracGroup.ValueSpan;
                int len = Math.Min(fracSpan.Length, 6);
                long multiplier = 100_000L;
                for (int i = 0; i < len; i++)
                {
                    fracUs += (fracSpan[i] - '0') * multiplier;
                    multiplier /= 10L;
                }
            }

            timeUs = ((hours * 3600L) + (minutes * 60L) + seconds) * 1_000_000L + fracUs;

            var sizeMatch = FfmpegSizeRegex.Match(line);
            if (sizeMatch.Success
                && double.TryParse(sizeMatch.Groups["val"].ValueSpan, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double rawVal))
            {
                string unit = sizeMatch.Groups["unit"].Value;
                double scale = unit.ToLowerInvariant() switch
                {
                    "b" => 1.0,
                    "kb" or "kib" => 1024.0,
                    "mb" or "mib" => 1024.0 * 1024.0,
                    "gb" or "gib" => 1024.0 * 1024.0 * 1024.0,
                    _ => 1.0
                };
                sizeBytes = (long)Math.Round(rawVal * scale);
            }

            return true;
        }

        public void ReportFfmpegStderrLine(int workerId, string? line)
        {
            if ((uint)workerId >= (uint)_segmentTicks.Length)
            {
                return;
            }

            if (!TryParseFfmpegStatsLine(line, out long timeUs, out long? sizeBytes))
            {
                return;
            }

            lock (_stateLock)
            {
                long clampedUs = Math.Clamp(timeUs, 0L, _segmentDurationUs[workerId]);
                if (clampedUs > _ffmpegTimeUs[workerId])
                {
                    _ffmpegTimeUs[workerId] = clampedUs;
                }

                _hasFfmpegStats[workerId] = true;

                if (sizeBytes.HasValue && sizeBytes.Value > _ffmpegSizeBytes[workerId])
                {
                    _ffmpegSizeBytes[workerId] = sizeBytes.Value;
                }
            }
        }

        public void ReportPipeWrittenTicks(int workerId, long writtenTicks)
        {
            if ((uint)workerId >= (uint)_segmentTicks.Length)
            {
                return;
            }

            long clamped = Math.Clamp(writtenTicks, 0L, _segmentTicks[workerId]);
            lock (_stateLock)
            {
                if (clamped > _pipeWrittenTicks[workerId])
                {
                    _pipeWrittenTicks[workerId] = clamped;
                }
            }
        }

        public void MarkWorkerCompleted(int workerId)
        {
            if ((uint)workerId >= (uint)_segmentTicks.Length)
            {
                return;
            }

            lock (_stateLock)
            {
                _workerFinished[workerId] = true;
                _ffmpegTimeUs[workerId] = _segmentDurationUs[workerId];
                _pipeWrittenTicks[workerId] = _segmentTicks[workerId];
            }
        }

        public void StartPeriodicReporting(int intervalMs = 500)
        {
            lock (_emitLock)
            {
                if (_disposed || _finalEmitted)
                {
                    return;
                }

                _stopped = false;
                _reportingIntervalMs = Math.Max(100, intervalMs);
                _timer?.Dispose();
                _timer = _paused ? null : new Timer(OnTimerTick, null, _reportingIntervalMs, _reportingIntervalMs);
            }
        }

        public void PauseReporting()
        {
            Timer? timerToDispose;
            lock (_emitLock)
            {
                if (_disposed || _finalEmitted || _paused)
                {
                    return;
                }

                _paused = true;
                timerToDispose = _timer;
                _timer = null;
                _stopwatch.Stop();
            }

            timerToDispose?.Dispose();
        }

        public void ResumeReporting()
        {
            lock (_emitLock)
            {
                if (_disposed || _finalEmitted || !_paused)
                {
                    return;
                }

                _paused = false;
                _stopwatch.Start();
                if (!_stopped && _timer is null)
                {
                    _timer = new Timer(OnTimerTick, null, _reportingIntervalMs, _reportingIntervalMs);
                }
            }
        }

        public void StopPeriodicReporting()
        {
            Timer? timerToDispose;
            lock (_emitLock)
            {
                _stopped = true;
                timerToDispose = _timer;
                _timer = null;
            }

            timerToDispose?.Dispose();
        }

        public RenderTelemetrySnapshot SampleSnapshot(bool isFinal = false)
        {
            double elapsedSec = _elapsedSecondsProvider?.Invoke() ?? _stopwatch.Elapsed.TotalSeconds;
            return ComputeSnapshot(Math.Max(0.0, elapsedSec), isFinal);
        }

        public RenderTelemetrySnapshot ComputeSnapshot(double elapsedSeconds, bool isFinal)
        {
            elapsedSeconds = Math.Max(0.0, elapsedSeconds);

            lock (_stateLock)
            {
                long totalSizeBytes = 0;
                for (int i = 0; i < _ffmpegSizeBytes.Length; i++)
                {
                    totalSizeBytes += _ffmpegSizeBytes[i];
                }

                if (isFinal)
                {
                    double finalEncodedSec = _totalDurationSeconds;
                    double finalSpeed = elapsedSeconds > 0.001 ? finalEncodedSec / elapsedSeconds : 0.0;
                    double finalFps = finalSpeed * _framerate;
                    double finalBitrateKbps = finalEncodedSec > 0.001 && totalSizeBytes > 0
                        ? (totalSizeBytes * 8.0) / finalEncodedSec / 1000.0
                        : 0.0;

                    return new RenderTelemetrySnapshot(
                        EncodedFrames: _totalTicks,
                        TotalFrames: _totalTicks,
                        EncodedSeconds: finalEncodedSec,
                        TotalSeconds: _totalDurationSeconds,
                        ElapsedSeconds: elapsedSeconds,
                        Fps: finalFps,
                        Speed: finalSpeed,
                        EstimatedRemainingSeconds: 0.0,
                        Percent: 100.0,
                        TotalSizeBytes: totalSizeBytes,
                        BitrateKbps: finalBitrateKbps,
                        IsFinal: true);
                }

                double rawEncodedSeconds = 0.0;
                for (int i = 0; i < _segmentTicks.Length; i++)
                {
                    if (_workerFinished[i])
                    {
                        rawEncodedSeconds += _segmentDurationSeconds[i];
                    }
                    else if (_hasFfmpegStats[i])
                    {
                        rawEncodedSeconds += Math.Clamp(_ffmpegTimeUs[i] / 1_000_000.0, 0.0, _segmentDurationSeconds[i]);
                    }
                    else if (elapsedSeconds >= FallbackPipeDelaySeconds)
                    {
                        rawEncodedSeconds += Math.Clamp(_pipeWrittenTicks[i] / (double)_framerate, 0.0, _segmentDurationSeconds[i]);
                    }
                }

                double encodedSeconds = Math.Clamp(
                    Math.Max(_highWaterEncodedSeconds, rawEncodedSeconds),
                    0.0,
                    _totalDurationSeconds);
                _highWaterEncodedSeconds = encodedSeconds;

                if (_samples.Count == 0 || elapsedSeconds >= _lastSampleElapsedSec + 0.05)
                {
                    _samples.Enqueue((elapsedSeconds, encodedSeconds));
                    _lastSampleElapsedSec = elapsedSeconds;
                }

                while (_samples.Count > 2 && elapsedSeconds - _samples.Peek().ElapsedSec > SlidingWindowSeconds)
                {
                    _samples.Dequeue();
                }

                double cumSpeed = elapsedSeconds > 0.1 ? encodedSeconds / elapsedSeconds : 0.0;
                double targetSpeed = cumSpeed;

                if (_samples.Count >= 2 && elapsedSeconds >= 3.0)
                {
                    var oldest = _samples.Peek();
                    double dt = elapsedSeconds - oldest.ElapsedSec;
                    if (dt >= 2.0)
                    {
                        double windowSpeed = (encodedSeconds - oldest.EncodedSec) / dt;
                        targetSpeed = Math.Max(0.0, windowSpeed);
                    }
                }

                if (targetSpeed > 0.001)
                {
                    _smoothedSpeed = _hasSmoothedSpeed
                        ? (_smoothedSpeed * (1.0 - EmaAlpha)) + (targetSpeed * EmaAlpha)
                        : targetSpeed;
                    _hasSmoothedSpeed = true;
                }
                else if (_hasSmoothedSpeed)
                {
                    // Decay gently instead of snapping to zero during brief encoder stalls
                    _smoothedSpeed *= (1.0 - (EmaAlpha * 0.5));
                }

                double effectiveSpeed = _hasSmoothedSpeed ? _smoothedSpeed : cumSpeed;
                double fps = effectiveSpeed * _framerate;
                double remainingTimelineSec = Math.Max(0.0, _totalDurationSeconds - encodedSeconds);
                double etaSeconds = effectiveSpeed > 0.001 ? remainingTimelineSec / effectiveSpeed : 0.0;

                double rawPercent = _totalDurationSeconds > 0.0
                    ? (encodedSeconds / _totalDurationSeconds) * 100.0
                    : 0.0;
                double clampedPercent = Math.Clamp(rawPercent, 0.0, 99.9);
                long encodedFrames = Math.Clamp((long)Math.Round(encodedSeconds * _framerate), 0L, _totalTicks);

                double bitrateKbps = encodedSeconds > 0.1 && totalSizeBytes > 0
                    ? (totalSizeBytes * 8.0) / encodedSeconds / 1000.0
                    : 0.0;

                return new RenderTelemetrySnapshot(
                    EncodedFrames: encodedFrames,
                    TotalFrames: _totalTicks,
                    EncodedSeconds: encodedSeconds,
                    TotalSeconds: _totalDurationSeconds,
                    ElapsedSeconds: elapsedSeconds,
                    Fps: fps,
                    Speed: effectiveSpeed,
                    EstimatedRemainingSeconds: etaSeconds,
                    Percent: clampedPercent,
                    TotalSizeBytes: totalSizeBytes,
                    BitrateKbps: bitrateKbps,
                    IsFinal: false);
            }
        }

        public void EmitProgressNow()
        {
            lock (_emitLock)
            {
                if (_stopped || _paused || _finalEmitted || _disposed)
                {
                    return;
                }

                var snapshot = SampleSnapshot(isFinal: false);
                EmitSnapshotLocked(in snapshot);
            }
        }

        public void EmitFinal()
        {
            Timer? timerToDispose;
            lock (_emitLock)
            {
                _stopped = true;
                timerToDispose = _timer;
                _timer = null;

                if (_finalEmitted || _disposed)
                {
                    timerToDispose?.Dispose();
                    return;
                }

                _finalEmitted = true;
                var snapshot = SampleSnapshot(isFinal: true);
                EmitSnapshotLocked(in snapshot);
            }

            timerToDispose?.Dispose();
        }

        private void OnTimerTick(object? state)
        {
            try
            {
                EmitProgressNow();
            }
            catch
            {
                // Progress reporting must never terminate the render pipeline
            }
        }

        private void EmitSnapshotLocked(in RenderTelemetrySnapshot snapshot)
        {
            _progress.ReportRenderTelemetry(in snapshot);

            int displayPercent = snapshot.IsFinal
                ? 100
                : Math.Clamp((int)Math.Round(snapshot.Percent), 0, 99);

            long elapsedWholeSeconds = (long)Math.Max(0.0, snapshot.ElapsedSeconds);
            long remainingWholeSeconds = snapshot.IsFinal
                ? 0L
                : (long)Math.Max(0.0, Math.Round(snapshot.EstimatedRemainingSeconds));

            _progress.ReportProgress(
                displayPercent,
                TimeSpan.FromSeconds(elapsedWholeSeconds),
                TimeSpan.FromSeconds(remainingWholeSeconds));
        }

        public static string FormatFfmpegTime(double seconds, bool microseconds)
        {
            long totalUs = (long)Math.Round(Math.Max(0.0, seconds) * 1_000_000.0);
            if (microseconds)
            {
                long hours = totalUs / 3_600_000_000L;
                long minutes = (totalUs / 60_000_000L) % 60L;
                long secs = (totalUs / 1_000_000L) % 60L;
                long us = totalUs % 1_000_000L;
                return string.Create(CultureInfo.InvariantCulture, $"{hours:D2}:{minutes:D2}:{secs:D2}.{us:D6}");
            }
            else
            {
                long totalCs = totalUs / 10_000L;
                long hours = totalCs / 360_000L;
                long minutes = (totalCs / 6_000L) % 60L;
                long secs = (totalCs / 100L) % 60L;
                long cs = totalCs % 100L;
                return string.Create(CultureInfo.InvariantCulture, $"{hours:D2}:{minutes:D2}:{secs:D2}.{cs:D2}");
            }
        }

        public static string FormatFfmpegStatsLine(in RenderTelemetrySnapshot s)
        {
            string sizeText = s.TotalSizeBytes > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{s.TotalSizeBytes / 1024L,8}KiB")
                : "     N/A";
            string bitrateText = s.BitrateKbps > 0.0
                ? string.Create(CultureInfo.InvariantCulture, $"{s.BitrateKbps,6:F1}kbits/s")
                : "N/A";
            string speedText = s.Speed > 0.001
                ? string.Create(CultureInfo.InvariantCulture, $"{s.Speed:F2}x")
                : "N/A";

            return string.Create(
                CultureInfo.InvariantCulture,
                $"frame={s.EncodedFrames,5} fps={s.Fps,5:F1} q=-0.0 size={sizeText} time={FormatFfmpegTime(s.EncodedSeconds, microseconds: false)} bitrate={bitrateText} speed={speedText}");
        }

        public static string FormatFfmpegProgressBlock(in RenderTelemetrySnapshot s)
        {
            long outTimeUs = (long)Math.Round(Math.Max(0.0, s.EncodedSeconds) * 1_000_000.0);
            string bitrateVal = s.BitrateKbps > 0.0
                ? string.Create(CultureInfo.InvariantCulture, $"{s.BitrateKbps:F1}kbits/s")
                : "N/A";
            string sizeVal = s.TotalSizeBytes > 0
                ? s.TotalSizeBytes.ToString(CultureInfo.InvariantCulture)
                : "N/A";
            string speedVal = s.Speed > 0.001
                ? string.Create(CultureInfo.InvariantCulture, $"{s.Speed:F2}x")
                : "N/A";
            string progressState = s.IsFinal ? "end" : "continue";

            var sb = new StringBuilder(220);
            sb.Append("frame=").Append(s.EncodedFrames.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("fps=").Append(s.Fps.ToString("F2", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("stream_0_0_q=-0.0\n");
            sb.Append("bitrate=").Append(bitrateVal).Append('\n');
            sb.Append("total_size=").Append(sizeVal).Append('\n');
            sb.Append("out_time_us=").Append(outTimeUs.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("out_time_ms=").Append(outTimeUs.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("out_time=").Append(FormatFfmpegTime(s.EncodedSeconds, microseconds: true)).Append('\n');
            sb.Append("dup_frames=0\n");
            sb.Append("drop_frames=0\n");
            sb.Append("speed=").Append(speedVal).Append('\n');
            sb.Append("progress=").Append(progressState);
            return sb.ToString();
        }

        public void Dispose()
        {
            Timer? timerToDispose;
            lock (_emitLock)
            {
                _disposed = true;
                _stopped = true;
                timerToDispose = _timer;
                _timer = null;
            }

            timerToDispose?.Dispose();
        }
    }
}
