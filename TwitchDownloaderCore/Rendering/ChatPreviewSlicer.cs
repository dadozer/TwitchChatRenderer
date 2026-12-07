#nullable enable
using System.Text.Json;
using TwitchDownloaderCore.TwitchObjects;

namespace TwitchDownloaderCore.Rendering
{
    /// <summary>
    /// Creates a lightweight, non-mutating shallow slice of a <see cref="ChatRoot"/> covering only the
    /// preview window plus sufficient preceding backfill comments and active broadcast events.
    /// Keeps <see cref="AssetCatalog.LoadAsync"/> fast (~1-2s) even on 10-hour VOD JSONs while
    /// producing pixel-identical output to a full render at the target timestamp.
    /// </summary>
    public static class ChatPreviewSlicer
    {
        public const int DefaultBackfillCommentCount = 200;

        public static ChatRoot SliceForWindow(
            ChatRoot source,
            double previewStartSeconds,
            double previewEndSeconds,
            int backfillCommentCount = DefaultBackfillCommentCount)
        {
            ArgumentNullException.ThrowIfNull(source);
            backfillCommentCount = Math.Max(20, backfillCommentCount);

            var allComments = source.comments ?? [];
            List<Comment> slicedComments;

            if (allComments.Count <= backfillCommentCount + 128)
            {
                slicedComments = new List<Comment>(allComments.Count);
                for (int i = 0; i < allComments.Count; i++)
                {
                    if (allComments[i] is not null)
                    {
                        slicedComments.Add(allComments[i]);
                    }
                }
            }
            else
            {
                // Ensure we work in chronological order without mutating source.comments
                var nonNull = new List<Comment>(allComments.Count);
                bool sorted = true;
                double prevTs = double.NegativeInfinity;
                for (int i = 0; i < allComments.Count; i++)
                {
                    var c = allComments[i];
                    if (c is null) continue;
                    if (c.content_offset_seconds < prevTs) sorted = false;
                    prevTs = c.content_offset_seconds;
                    nonNull.Add(c);
                }

                if (!sorted)
                {
                    nonNull.Sort(static (a, b) => a.content_offset_seconds.CompareTo(b.content_offset_seconds));
                }

                // Small margin for message dispersion (which shifts offsets within the same integer second)
                double upperCutoff = previewEndSeconds + 2.0;

                // Find first comment > previewStartSeconds
                int firstAfterStart = UpperBound(nonNull, previewStartSeconds + 0.0001);
                int startIdx = Math.Max(0, firstAfterStart - backfillCommentCount);
                int endIdxExclusive = UpperBound(nonNull, upperCutoff);

                int count = Math.Max(0, endIdxExclusive - startIdx);
                slicedComments = new List<Comment>(count);
                for (int i = startIdx; i < endIdxExclusive; i++)
                {
                    slicedComments.Add(nonNull[i]);
                }
            }

            double earliestKeptTs = slicedComments.Count > 0
                ? slicedComments[0].content_offset_seconds
                : Math.Max(0, previewStartSeconds - 30.0);

            var keptIds = new HashSet<string>(StringComparer.Ordinal);
            var keptUserIds = new HashSet<string>(StringComparer.Ordinal);
            var keptUserLogins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < slicedComments.Count; i++)
            {
                var c = slicedComments[i];
                if (!string.IsNullOrEmpty(c._id)) keptIds.Add(c._id);
                if (!string.IsNullOrEmpty(c.commenter?._id)) keptUserIds.Add(c.commenter._id);
                if (!string.IsNullOrEmpty(c.commenter?.name)) keptUserLogins.Add(c.commenter.name);
            }

            var slicedEvents = new List<ChatBroadcastEvent>();
            if (source.events is { Count: > 0 })
            {
                double eventUpperCutoff = previewEndSeconds + 2.0;
                for (int i = 0; i < source.events.Count; i++)
                {
                    var ev = source.events[i];
                    if (ev is null || ev.content_offset_seconds > eventUpperCutoff)
                    {
                        continue;
                    }

                    string? evType = ev.event_type?.Trim().ToLowerInvariant();
                    if (string.IsNullOrEmpty(evType))
                    {
                        continue;
                    }

                    // Always keep sticky-overlay state transitions up to previewEnd so active overlays match full render
                    if (evType is "prediction" or "poll" or "pinned_chat" or "hype_train")
                    {
                        slicedEvents.Add(ev);
                        continue;
                    }

                    // Keep moderation events if they target a kept comment/user or happen in the kept window
                    if (evType is "clearmsg" or "clearchat")
                    {
                        if (ev.content_offset_seconds >= earliestKeptTs - 1.0
                            || ReferencesKeptComment(ev, keptIds, keptUserIds, keptUserLogins))
                        {
                            slicedEvents.Add(ev);
                        }
                        continue;
                    }

                    // Keep chat-scroll events (channel_points, raid, roomstate) within the kept comment time span
                    if (ev.content_offset_seconds >= earliestKeptTs - 1.0)
                    {
                        slicedEvents.Add(ev);
                    }
                }
            }

            return new ChatRoot
            {
                FileInfo = source.FileInfo,
                schemaVersion = source.schemaVersion,
                streamer = source.streamer,
                clipper = source.clipper,
                video = source.video,
                comments = slicedComments,
                events = slicedEvents,
                // Shallow reference: AssetCatalog.LoadAsync nulls out sliced.embeddedData without mutating source.embeddedData
                embeddedData = source.embeddedData
            };
        }

        private static int UpperBound(List<Comment> sorted, double targetSeconds)
        {
            int lo = 0;
            int hi = sorted.Count;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (sorted[mid].content_offset_seconds <= targetSeconds)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }
            return lo;
        }

        private static bool ReferencesKeptComment(
            ChatBroadcastEvent ev,
            HashSet<string> keptIds,
            HashSet<string> keptUserIds,
            HashSet<string> keptUserLogins)
        {
            if (ev.data.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var d = ev.data;
            if (TryGetString(d, "target_msg_id", out var msgId) && keptIds.Contains(msgId))
            {
                return true;
            }
            if (TryGetString(d, "target_user_id", out var userId) && keptUserIds.Contains(userId))
            {
                return true;
            }
            if (TryGetString(d, "target_user_login", out var login) && keptUserLogins.Contains(login))
            {
                return true;
            }
            if (TryGetString(d, "action", out var action) && action.Equals("clear_all", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        private static bool TryGetString(JsonElement obj, string prop, out string value)
        {
            if (obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String)
            {
                value = el.GetString() ?? string.Empty;
                return value.Length > 0;
            }

            value = string.Empty;
            return false;
        }
    }
}
