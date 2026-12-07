#nullable enable
using SkiaSharp;
using TwitchDownloaderCore.Options;
using TwitchDownloaderCore.TwitchObjects;

namespace TwitchDownloaderCore.Rendering
{
    /// <summary>
    /// Resolves preview timestamps, durations, output formats, alpha checkerboard eligibility,
    /// and automatic busy-moment selection against effective output render bounds.
    /// </summary>
    public static class PreviewPositionResolver
    {
        public static bool UsesAlphaChannel(ChatRenderOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            return options.BackgroundColor.Alpha < 255
                || (options.AlternateMessageBackgrounds && options.AlternateBackgroundColor.Alpha < 255);
        }

        public static PreviewOutputType ResolveOutputType(PreviewOutputType requested, string? outputFile)
        {
            if (requested != PreviewOutputType.Auto)
            {
                return requested;
            }

            string ext = Path.GetExtension(outputFile ?? string.Empty).ToLowerInvariant();
            return ext switch
            {
                ".png" or ".webp" or ".jpg" or ".jpeg" => PreviewOutputType.Image,
                ".webm" or ".mp4" or ".mkv" or ".mov" or ".avi" => PreviewOutputType.Video,
                _ => PreviewOutputType.Video
            };
        }

        public static SKEncodedImageFormat ResolveImageFormat(string? outputFile)
        {
            string ext = Path.GetExtension(outputFile ?? string.Empty).ToLowerInvariant();
            return ext switch
            {
                ".webp" => SKEncodedImageFormat.Webp,
                ".jpg" or ".jpeg" => SKEncodedImageFormat.Jpeg,
                _ => SKEncodedImageFormat.Png
            };
        }

        public static (double EffectiveStart, double EffectiveEnd) GetEffectiveRenderBounds(
            ChatRoot root,
            ChatRenderOptions options)
        {
            ArgumentNullException.ThrowIfNull(root);
            ArgumentNullException.ThrowIfNull(options);

            double videoStart;
            double videoEnd;

            if (root.video is not null)
            {
                videoStart = Math.Max(0, Math.Floor(root.video.start));
                double rawEnd = root.video.end <= 0 && root.video.length > 0
                    ? root.video.length
                    : root.video.end;
                videoEnd = Math.Max(videoStart, Math.Ceiling(rawEnd));
            }
            else
            {
                double minOffset = double.MaxValue;
                double maxOffset = 0;

                if (root.comments is { Count: > 0 })
                {
                    foreach (var c in root.comments)
                    {
                        if (c is null) continue;
                        if (c.content_offset_seconds < minOffset) minOffset = c.content_offset_seconds;
                        if (c.content_offset_seconds > maxOffset) maxOffset = c.content_offset_seconds;
                    }
                }

                if (root.events is { Count: > 0 })
                {
                    foreach (var ev in root.events)
                    {
                        if (ev is null) continue;
                        if (ev.content_offset_seconds < minOffset) minOffset = ev.content_offset_seconds;
                        if (ev.content_offset_seconds > maxOffset) maxOffset = ev.content_offset_seconds;
                    }
                }

                if (minOffset == double.MaxValue)
                {
                    minOffset = 0;
                }

                videoStart = Math.Max(0, Math.Floor(minOffset));
                videoEnd = Math.Max(videoStart, Math.Ceiling(maxOffset));
            }

            double effectiveStart = options.StartOverride >= 0 ? options.StartOverride : videoStart;
            double effectiveEnd = options.EndOverride >= 0 ? options.EndOverride : videoEnd;
            if (effectiveEnd < effectiveStart)
            {
                effectiveEnd = effectiveStart;
            }

            return (effectiveStart, effectiveEnd);
        }

        public static ResolvedPreviewWindow ResolveWindow(
            ChatRoot root,
            ChatRenderOptions options,
            ChatPreviewRequest request,
            bool isDummySource = false)
        {
            ArgumentNullException.ThrowIfNull(root);
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(request);

            var (effectiveStart, effectiveEnd) = GetEffectiveRenderBounds(root, options);
            double totalDuration = Math.Max(0, effectiveEnd - effectiveStart);
            var resolvedType = ResolveOutputType(request.OutputType, options.OutputFile);
            var posSpec = PreviewPositionSpec.Parse(request.Position);

            double requestedDuration = double.IsFinite(request.DurationSeconds) && request.DurationSeconds > 0
                ? request.DurationSeconds
                : 5.0;
            double clampedDuration = totalDuration > 0
                ? Math.Min(requestedDuration, totalDuration)
                : requestedDuration;

            double previewStart = posSpec.Kind switch
            {
                PreviewPositionKind.Percentage => effectiveStart + (Math.Clamp(posSpec.Value, 0.0, 100.0) / 100.0) * totalDuration,
                PreviewPositionKind.Timestamp => totalDuration > 0
                    ? Math.Clamp(posSpec.Value, effectiveStart, effectiveEnd)
                    : Math.Max(0, posSpec.Value),
                PreviewPositionKind.Auto => FindBestActiveWindowStart(root, effectiveStart, effectiveEnd, clampedDuration),
                _ => effectiveStart + 0.25 * totalDuration
            };

            int fps = Math.Max(1, options.Framerate);
            double previewEnd;
            int startTick;
            int endTick;

            if (resolvedType == PreviewOutputType.Image)
            {
                previewEnd = previewStart;
                startTick = Math.Max(0, (int)Math.Round(previewStart * fps));
                endTick = startTick + 1;
            }
            else
            {
                // Preserve exact start timestamp; only nudge back if user explicitly selected the literal 100% end so the video isn't 0 frames
                if (totalDuration > 0 && previewStart >= effectiveEnd - (1.0 / fps))
                {
                    previewStart = Math.Max(effectiveStart, effectiveEnd - clampedDuration);
                }

                previewEnd = totalDuration > 0
                    ? Math.Min(effectiveEnd, previewStart + clampedDuration)
                    : previewStart + clampedDuration;

                startTick = Math.Max(0, (int)Math.Round(previewStart * fps));
                endTick = Math.Max(startTick + 1, (int)Math.Round(previewEnd * fps));
                previewEnd = endTick / (double)fps;
            }

            double resolvedPercent = totalDuration > 0
                ? Math.Clamp((previewStart - effectiveStart) / totalDuration * 100.0, 0.0, 100.0)
                : 0.0;

            bool usesAlpha = UsesAlphaChannel(options);
            bool appliedCheckerboard = usesAlpha && request.CompositeAlphaCheckerboard && !request.RawAlpha;

            return new ResolvedPreviewWindow(
                EffectiveRenderStartSeconds: effectiveStart,
                EffectiveRenderEndSeconds: effectiveEnd,
                TotalRenderDurationSeconds: totalDuration,
                PreviewStartSeconds: previewStart,
                PreviewEndSeconds: previewEnd,
                PreviewDurationSeconds: Math.Max(0, previewEnd - previewStart),
                ResolvedPercent: resolvedPercent,
                ResolvedFromKind: posSpec.Kind,
                UsesAlpha: usesAlpha,
                AppliedCheckerboard: appliedCheckerboard,
                ResolvedOutputType: resolvedType,
                StartTick: startTick,
                EndTick: endTick,
                IsDummySource: isDummySource);
        }

        /// <summary>
        /// Scans the chat timeline inside [effectiveStart, effectiveEnd] to find an active, visually
        /// representative moment (diverse chatters, emotes/highlights, active overlays).
        /// Falls back cleanly to 25% if there are no comments in range.
        /// </summary>
        public static double FindBestActiveWindowStart(
            ChatRoot root,
            double effectiveStart,
            double effectiveEnd,
            double windowSeconds = 5.0)
        {
            double totalDuration = Math.Max(0, effectiveEnd - effectiveStart);
            double fallback25 = effectiveStart + 0.25 * totalDuration;

            if (totalDuration <= 0.1 || root.comments is not { Count: > 0 })
            {
                return fallback25;
            }

            double bucketSize = Math.Clamp(windowSeconds, 2.0, 15.0);
            double edgeMargin = totalDuration >= 30.0 ? totalDuration * 0.02 : 0.0;
            double searchStart = effectiveStart + edgeMargin;
            double searchEnd = Math.Max(searchStart, effectiveEnd - Math.Max(edgeMargin, bucketSize));

            // Collect comments in [effectiveStart, effectiveEnd]
            var inRange = new List<Comment>();
            foreach (var c in root.comments)
            {
                if (c is null) continue;
                if (c.content_offset_seconds >= effectiveStart && c.content_offset_seconds <= effectiveEnd)
                {
                    inRange.Add(c);
                }
            }

            if (inRange.Count == 0)
            {
                return fallback25;
            }

            inRange.Sort(static (a, b) => a.content_offset_seconds.CompareTo(b.content_offset_seconds));

            // Build overlay activity timestamps for a small richness bonus
            var overlayTimestamps = new List<double>();
            if (root.events is { Count: > 0 })
            {
                foreach (var ev in root.events)
                {
                    if (ev is null) continue;
                    if (ev.content_offset_seconds < effectiveStart || ev.content_offset_seconds > effectiveEnd) continue;
                    string? et = ev.event_type?.Trim().ToLowerInvariant();
                    if (et is "prediction" or "poll" or "pinned_chat" or "hype_train" or "channel_points")
                    {
                        overlayTimestamps.Add(ev.content_offset_seconds);
                    }
                }
            }

            double bestScore = -1;
            double bestStart = fallback25;

            // Two-pointer sliding window across sorted comments
            int right = 0;
            var uniqueAuthors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int left = 0; left < inRange.Count; left++)
            {
                double winStart = inRange[left].content_offset_seconds;
                if (winStart < searchStart || winStart > searchEnd)
                {
                    continue;
                }

                // Skip duplicate start timestamps that produce nearly identical windows
                if (left > 0 && winStart - inRange[left - 1].content_offset_seconds < 0.5)
                {
                    continue;
                }

                double winEnd = winStart + bucketSize;
                if (right < left) right = left;
                while (right < inRange.Count && inRange[right].content_offset_seconds <= winEnd)
                {
                    right++;
                }

                int count = right - left;
                if (count <= 0)
                {
                    continue;
                }

                uniqueAuthors.Clear();
                int richItems = 0;
                for (int i = left; i < right; i++)
                {
                    var c = inRange[i];
                    string? authorKey = c.commenter?._id ?? c.commenter?.name ?? c.commenter?.display_name;
                    if (!string.IsNullOrEmpty(authorKey))
                    {
                        uniqueAuthors.Add(authorKey);
                    }

                    if (c.message?.emoticons is { Count: > 0 }
                        || c.bits_spent > 0
                        || c.message?.bits_spent > 0
                        || c.event_data?.reply is not null
                        || !string.IsNullOrEmpty(c.event_data?.notice_type)
                        || c.event_data?.is_highlighted == true)
                    {
                        richItems++;
                    }
                }

                // Prefer windows that also have some scrollback history right before them
                int backfillCount = Math.Min(left, 12);

                double score = Math.Min(uniqueAuthors.Count, 15) * 2.2
                    + Math.Min(count, 20) * 0.6
                    + Math.Min(richItems, 8) * 0.8
                    + backfillCount * 0.35;

                // Small bonus if an overlay event occurred recently
                foreach (double evTs in overlayTimestamps)
                {
                    if (evTs <= winEnd && evTs >= winStart - 30.0)
                    {
                        score += 2.0;
                        break;
                    }
                }

                // Gentle tie-breaker favoring positions near the 25%-65% body of the VOD
                double normalizedPos = totalDuration > 0 ? (winStart - effectiveStart) / totalDuration : 0.25;
                double centerPreference = 1.0 - Math.Abs(normalizedPos - 0.35) * 0.15;
                score *= centerPreference;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestStart = winStart;
                }
            }

            return bestScore > 0 ? bestStart : fallback25;
        }
    }
}
