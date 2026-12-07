#nullable enable
using SkiaSharp;
using System.Globalization;
using System.Text.RegularExpressions;

namespace TwitchDownloaderCore.Options
{
    public enum PreviewOutputType
    {
        Auto = 0,
        Image = 1,
        Video = 2
    }

    public enum PreviewPositionKind
    {
        Percentage = 0,
        Timestamp = 1,
        Auto = 2
    }

    /// <summary>
    /// Parsed preview position specification supporting percentages (e.g. "25%"),
    /// timestamps (e.g. "450s", "12m30s", "1h2m3s", "00:12:30", "12:30"), or "auto".
    /// </summary>
    public readonly partial record struct PreviewPositionSpec(
        PreviewPositionKind Kind,
        double Value,
        string RawSpec)
    {
        public static PreviewPositionSpec Default { get; } = new(PreviewPositionKind.Percentage, 25.0, "25%");

        public static PreviewPositionSpec Parse(string? input)
        {
            if (!TryParse(input, out var spec))
            {
                throw new FormatException(
                    $"Invalid preview position '{input}'. Use a percentage (e.g. '25%'), a timestamp (e.g. '12m30s', '450s', '00:12:30'), or 'auto'.");
            }

            return spec;
        }

        public static bool TryParse(string? input, out PreviewPositionSpec spec)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                spec = Default;
                return true;
            }

            string trimmed = input.Trim();

            if (trimmed.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                spec = new PreviewPositionSpec(PreviewPositionKind.Auto, 0, "auto");
                return true;
            }

            if (trimmed.EndsWith('%'))
            {
                var numSpan = trimmed.AsSpan(0, trimmed.Length - 1).Trim();
                if (double.TryParse(numSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out double pct)
                    && !double.IsNaN(pct)
                    && !double.IsInfinity(pct))
                {
                    double clamped = Math.Clamp(pct, 0.0, 100.0);
                    spec = new PreviewPositionSpec(PreviewPositionKind.Percentage, clamped, trimmed);
                    return true;
                }

                spec = default;
                return false;
            }

            if (TryParseTimestampSeconds(trimmed, out double seconds) && seconds >= 0)
            {
                spec = new PreviewPositionSpec(PreviewPositionKind.Timestamp, seconds, trimmed);
                return true;
            }

            spec = default;
            return false;
        }

        public static bool TryParseTimestampSeconds(string? input, out double seconds)
        {
            seconds = 0;
            if (string.IsNullOrWhiteSpace(input))
            {
                return false;
            }

            string trimmed = input.Trim();

            // Colon format: MM:SS(.fff) or HH:MM:SS(.fff) or D.HH:MM:SS(.fff)
            if (trimmed.Contains(':'))
            {
                var shortMatch = ShortColonRegex().Match(trimmed);
                if (shortMatch.Success)
                {
                    int mins = int.Parse(shortMatch.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
                    int secs = int.Parse(shortMatch.Groups[2].ValueSpan, CultureInfo.InvariantCulture);
                    double frac = ParseFraction(shortMatch.Groups[3]);
                    seconds = mins * 60.0 + secs + frac;
                    return true;
                }

                var longMatch = LongColonRegex().Match(trimmed);
                if (longMatch.Success)
                {
                    int days = longMatch.Groups[1].Success ? int.Parse(longMatch.Groups[1].ValueSpan, CultureInfo.InvariantCulture) : 0;
                    int hrs = int.Parse(longMatch.Groups[2].ValueSpan, CultureInfo.InvariantCulture);
                    int mins = int.Parse(longMatch.Groups[3].ValueSpan, CultureInfo.InvariantCulture);
                    int secs = int.Parse(longMatch.Groups[4].ValueSpan, CultureInfo.InvariantCulture);
                    double frac = ParseFraction(longMatch.Groups[5]);
                    seconds = days * 86400.0 + hrs * 3600.0 + mins * 60.0 + secs + frac;
                    return true;
                }

                return false;
            }

            // Bare numeric seconds (e.g. "450", "12.5")
            if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double bareSeconds)
                && !double.IsNaN(bareSeconds)
                && !double.IsInfinity(bareSeconds)
                && bareSeconds >= 0)
            {
                seconds = bareSeconds;
                return true;
            }

            // Unit-suffixed or compound duration (e.g. "5s", "12m30s", "1h05m10s", "500ms")
            var unitMatches = UnitDurationTokenRegex().Matches(trimmed);
            if (unitMatches.Count > 0)
            {
                int matchedChars = 0;
                double total = 0;
                foreach (Match m in unitMatches)
                {
                    matchedChars += m.Length;
                    if (!double.TryParse(m.Groups[1].ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
                    {
                        return false;
                    }

                    string unit = m.Groups[2].Value.ToLowerInvariant();
                    total += unit switch
                    {
                        "ms" => val / 1000.0,
                        "s" => val,
                        "m" => val * 60.0,
                        "h" => val * 3600.0,
                        _ => 0
                    };
                }

                // Ensure the entire string (minus whitespace) was consumed by valid unit tokens
                int nonWhitespaceCount = 0;
                for (int i = 0; i < trimmed.Length; i++)
                {
                    if (!char.IsWhiteSpace(trimmed[i]))
                    {
                        nonWhitespaceCount++;
                    }
                }

                if (matchedChars == nonWhitespaceCount)
                {
                    seconds = total;
                    return true;
                }
            }

            return false;
        }

        private static double ParseFraction(Group group)
        {
            if (!group.Success || group.Length == 0)
            {
                return 0;
            }

            string digits = group.Value;
            return double.TryParse("0." + digits, NumberStyles.Float, CultureInfo.InvariantCulture, out double frac)
                ? frac
                : 0;
        }

        [GeneratedRegex(@"^(\d+):(\d{1,2})(?:[.,](\d+))?$")]
        private static partial Regex ShortColonRegex();

        [GeneratedRegex(@"^(?:(\d+)[.:])?(\d{1,}):(\d{1,2}):(\d{1,2})(?:[.,](\d+))?$")]
        private static partial Regex LongColonRegex();

        [GeneratedRegex(@"(\d+(?:\.\d+)?)(ms|[smh])", RegexOptions.IgnoreCase)]
        private static partial Regex UnitDurationTokenRegex();
    }

    public sealed class ChatPreviewRequest
    {
        /// <summary>Desired output type (Auto infers from output file extension, defaulting to Video).</summary>
        public PreviewOutputType OutputType { get; set; } = PreviewOutputType.Auto;

        /// <summary>Position specification: percentage (e.g. "25%"), timestamp (e.g. "12m30s", "450s", "00:12:30"), or "auto".</summary>
        public string Position { get; set; } = "25%";

        /// <summary>Video preview clip duration in seconds (default 5.0).</summary>
        public double DurationSeconds { get; set; } = 5.0;

        /// <summary>Composite a dark checkerboard behind transparent renders when settings use the alpha channel.</summary>
        public bool CompositeAlphaCheckerboard { get; set; } = true;

        /// <summary>When true, preserves raw alpha pixels in static image outputs instead of compositing the dark checkerboard.</summary>
        public bool RawAlpha { get; set; } = false;

        /// <summary>Optional JPEG/WebP encode quality (1-100, default 95).</summary>
        public int ImageQuality { get; set; } = 95;
    }

    public sealed record ResolvedPreviewWindow(
        double EffectiveRenderStartSeconds,
        double EffectiveRenderEndSeconds,
        double TotalRenderDurationSeconds,
        double PreviewStartSeconds,
        double PreviewEndSeconds,
        double PreviewDurationSeconds,
        double ResolvedPercent,
        PreviewPositionKind ResolvedFromKind,
        bool UsesAlpha,
        bool AppliedCheckerboard,
        PreviewOutputType ResolvedOutputType,
        int StartTick,
        int EndTick,
        bool IsDummySource);

    public readonly record struct PreviewSequenceFrame(
        SKBitmap Bitmap,
        int StartFrameIndex,
        int FrameDurationCount);

    /// <summary>
    /// Deduplicated in-memory frame sequence used by the WPF GUI for smooth, codec-independent 5-second preview playback.
    /// </summary>
    public sealed class PreviewFrameSequence : IDisposable
    {
        public IReadOnlyList<PreviewSequenceFrame> KeyFrames { get; }
        public int TotalFrameCount { get; }
        public double PlaybackFps { get; }
        public int Width { get; }
        public int Height { get; }
        public ResolvedPreviewWindow Window { get; }
        public bool Disposed { get; private set; }

        public PreviewFrameSequence(
            IReadOnlyList<PreviewSequenceFrame> keyFrames,
            int totalFrameCount,
            double playbackFps,
            int width,
            int height,
            ResolvedPreviewWindow window)
        {
            KeyFrames = keyFrames;
            TotalFrameCount = Math.Max(1, totalFrameCount);
            PlaybackFps = Math.Max(1.0, playbackFps);
            Width = width;
            Height = height;
            Window = window;
        }

        public double TotalDurationSeconds => TotalFrameCount / PlaybackFps;

        public SKBitmap? GetBitmapForElapsedSeconds(double elapsedSeconds, out int logicalFrameIndex)
        {
            if (Disposed || KeyFrames.Count == 0)
            {
                logicalFrameIndex = 0;
                return null;
            }

            double duration = TotalDurationSeconds;
            double wrapped = duration > 0 ? ((elapsedSeconds % duration) + duration) % duration : 0;
            logicalFrameIndex = Math.Clamp((int)Math.Floor(wrapped * PlaybackFps), 0, TotalFrameCount - 1);

            // Binary search over StartFrameIndex
            int lo = 0;
            int hi = KeyFrames.Count - 1;
            int best = 0;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (KeyFrames[mid].StartFrameIndex <= logicalFrameIndex)
                {
                    best = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            return KeyFrames[best].Bitmap;
        }

        public void Dispose()
        {
            if (Disposed)
            {
                return;
            }

            Disposed = true;
            foreach (var kf in KeyFrames)
            {
                kf.Bitmap?.Dispose();
            }
        }
    }
}
