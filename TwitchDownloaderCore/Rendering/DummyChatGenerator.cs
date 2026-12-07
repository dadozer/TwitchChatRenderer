#nullable enable
using SkiaSharp;
using System.Text.Json;
using TwitchDownloaderCore.Options;
using TwitchDownloaderCore.TwitchObjects;

namespace TwitchDownloaderCore.Rendering
{
    /// <summary>
    /// Generates a realistic, deterministic, self-contained in-memory <see cref="ChatRoot"/> (~48 seconds)
    /// with embedded synthetic badges and emotes, varied chatters, replies, subs, highlights, moderation,
    /// and a sticky prediction overlay. Used automatically when previewing without a loaded JSON file.
    /// </summary>
    public static class DummyChatGenerator
    {
        public const double DummyDurationSeconds = 48.0;

        private static readonly Lazy<byte[]> BroadcasterBadgePng = new(() => RenderBadgePng(new SKColor(0xFFE91916), "B"));
        private static readonly Lazy<byte[]> ModeratorBadgePng = new(() => RenderBadgePng(new SKColor(0xFF00AD03), "M"));
        private static readonly Lazy<byte[]> VipBadgePng = new(() => RenderBadgePng(new SKColor(0xFFE005B9), "V"));
        private static readonly Lazy<byte[]> SubscriberBadgePng = new(() => RenderBadgePng(new SKColor(0xFF9146FF), "★"));
        private static readonly Lazy<byte[]> PrimeBadgePng = new(() => RenderBadgePng(new SKColor(0xFF00A0D6), "P"));

        private static readonly Lazy<byte[]> PogEmotePng = new(() => RenderEmotePng(new SKColor(0xFFFFB800), EmoteGlyph.Pog));
        private static readonly Lazy<byte[]> HeartEmotePng = new(() => RenderEmotePng(new SKColor(0xFF9146FF), EmoteGlyph.Heart));
        private static readonly Lazy<byte[]> HypeEmotePng = new(() => RenderEmotePng(new SKColor(0xFFFF5A1F), EmoteGlyph.Hype));

        private enum EmoteGlyph
        {
            Pog,
            Heart,
            Hype
        }

        public static ChatRoot Create(ChatRenderOptions? options = null)
        {
            var baseTime = new DateTime(2026, 1, 15, 20, 0, 0, DateTimeKind.Utc);
            string highlightedName = options?.HighlightUsersArray is { Length: > 0 } && !string.IsNullOrWhiteSpace(options.HighlightUsersArray[0])
                ? options.HighlightUsersArray[0].Trim()
                : "StreamerHost";
            string highlightedLogin = highlightedName.ToLowerInvariant();

            var comments = new List<Comment>(48);
            int seq = 0;

            void AddMsg(
                double offset,
                string id,
                string displayName,
                string color,
                string body,
                (string Id, string Ver)[]? badges = null,
                (string Text, string? EmoteId)[]? fragments = null,
                CommentEventData? eventData = null,
                string? eventType = null,
                Dictionary<string, string>? noticeParams = null,
                int bits = 0)
            {
                seq++;
                string login = displayName.ToLowerInvariant();
                var fragList = new List<Fragment>();
                var emoticons = new List<Emoticon2>();

                if (fragments is { Length: > 0 })
                {
                    int cursor = 0;
                    foreach (var (text, emoteId) in fragments)
                    {
                        fragList.Add(new Fragment
                        {
                            text = text,
                            emoticon = string.IsNullOrEmpty(emoteId) ? null : new Emoticon { emoticon_id = emoteId }
                        });
                        if (!string.IsNullOrEmpty(emoteId))
                        {
                            emoticons.Add(new Emoticon2
                            {
                                _id = emoteId,
                                begin = cursor,
                                end = Math.Max(cursor, cursor + text.Length - 1)
                            });
                        }
                        cursor += text.Length;
                    }
                }
                else
                {
                    fragList.Add(new Fragment { text = body });
                }

                var badgeList = new List<UserBadge>();
                if (badges is { Length: > 0 })
                {
                    foreach (var (bId, bVer) in badges)
                    {
                        badgeList.Add(new UserBadge { _id = bId, version = bVer });
                    }
                }

                comments.Add(new Comment
                {
                    _id = id,
                    created_at = baseTime.AddSeconds(offset),
                    channel_id = "999000",
                    content_type = "video",
                    content_id = "dummy-preview",
                    content_offset_seconds = offset,
                    source = "chat",
                    state = "published",
                    bits_spent = bits,
                    event_type = eventType,
                    event_data = eventData,
                    user_notice_params = noticeParams,
                    commenter = new Commenter
                    {
                        _id = (10000 + seq).ToString(),
                        name = login,
                        display_name = displayName,
                        logo = $"dummy://avatar/{login}"
                    },
                    message = new Message
                    {
                        body = body,
                        bits_spent = bits,
                        user_color = color,
                        user_badges = badgeList,
                        fragments = fragList,
                        emoticons = emoticons
                    }
                });
            }

            // Early backfill (0s..11.8s) so the default 25% mark (12.0s) opens with a full, rich viewport
            AddMsg(0.6, "d-01", "PixelKnight", "#1E90FF", "Yo chat! Excited for tonight's run!", [("subscriber", "12")]);
            AddMsg(1.8, "d-02", "RetroMage", "#FF7F50", "Let's gooo HypeFire", [("vip", "1")],
                [("Let's gooo ", null), ("HypeFire", "dummy_hype")]);
            AddMsg(2.9, "d-03", "KestrelMod", "#00AD03", "Remember to grab your predictions before the boss fight!", [("moderator", "1"), ("subscriber", "12")]);
            AddMsg(4.1, "d-04", "CosmoCat", "#DA70D6", "First time catching the stream live, loving the vibes!", [],
                eventData: new CommentEventData { is_first_message = true });
            AddMsg(5.2, "d-05", "ArcadeFox", "#FFD700", "Wait is this PB pace already?! PogChamp", [("premium", "1")],
                [("Wait is this PB pace already?! ", null), ("PogChamp", "dummy_pog")]);
            AddMsg(6.3, "d-06", "NovaSpark", "#00CED1", "Subbing to support the run! bleedPurple", [("subscriber", "12")],
                [("Subbing to support the run! ", null), ("bleedPurple", "dummy_heart")],
                eventType: "usernotice",
                eventData: new CommentEventData
                {
                    notice_type = "resub",
                    system_message = "NovaSpark subscribed at Tier 1. They've subscribed for 14 months!",
                    user_message = "Subbing to support the run! bleedPurple",
                    sub_plan = "1000",
                    cumulative_months = 14,
                    streak_months = 6
                });
            AddMsg(7.5, "d-07", "ByteShift", "#FF69B4", "All in on First Try believers today", [("subscriber", "12")]);
            AddMsg(8.6, "d-08", "GlitchWolf", "#8A2BE2", "No chance, this boss always takes at least 2 attempts", [("vip", "1")]);
            AddMsg(9.7, "d-09", highlightedName, "#FF4500", "Warmup is done, locking in for the real attempt now!", [("broadcaster", "1")]);
            AddMsg(10.6, "d-10", "SkylineTV", "#2E8B57", "@GlitchWolf doubters are about to lose all their points PogChamp", [("subscriber", "12")],
                [("@GlitchWolf doubters are about to lose all their points ", null), ("PogChamp", "dummy_pog")],
                eventData: new CommentEventData
                {
                    reply = new CommentReplyInfo
                    {
                        parent_msg_id = "d-08",
                        parent_user_login = "glitchwolf",
                        parent_display_name = "GlitchWolf",
                        parent_msg_body = "No chance, this boss always takes at least 2 attempts"
                    }
                });
            AddMsg(11.4, "d-11", "SpamBot99", "#B22222", "FREE COINS AT TOTALLY-REAL-LINK", []);

            // Active 25% preview window (12.0s..17.0s) — lively 5-second motion sample
            AddMsg(12.2, "d-12", "VeloRunner", "#32CD32", "That dodge timing was insanely clean!! PogChamp", [("subscriber", "12")],
                [("That dodge timing was insanely clean!! ", null), ("PogChamp", "dummy_pog")]);
            AddMsg(13.0, "d-13", "KestrelMod", "#00AD03", "Phase 2 incoming — stay hyped chat!", [("moderator", "1")],
                eventType: "usernotice",
                eventData: new CommentEventData
                {
                    notice_type = "announcement",
                    announcement_color = "PURPLE"
                });
            AddMsg(13.8, "d-14", "MochiBean", "#FF8C00", "MY HEART RATE IS THROUGH THE ROOF HypeFire", [("premium", "1")],
                [("MY HEART RATE IS THROUGH THE ROOF ", null), ("HypeFire", "dummy_hype")]);
            AddMsg(14.6, "d-15", "ShadowLeaf", "#1E90FF", "No hit phase 1 AND phase 2?!", [("vip", "1"), ("subscriber", "12")]);
            AddMsg(15.4, "d-16", "LumenDrift", "#9ACD32", "CLUTCH PARRY!! PogChamp bleedPurple", [("subscriber", "12")],
                [("CLUTCH PARRY!! ", null), ("PogChamp", "dummy_pog"), (" ", null), ("bleedPurple", "dummy_heart")]);
            AddMsg(16.2, "d-17", highlightedName, "#FF4500", "ONE MORE HIT LET'S GO!!", [("broadcaster", "1")]);
            AddMsg(16.8, "d-18", "ZenithWave", "#00BFFF", "GGs!! BELIEVERS EATING GOOD TONIGHT HypeFire", [("subscriber", "12")],
                [("GGs!! BELIEVERS EATING GOOD TONIGHT ", null), ("HypeFire", "dummy_hype")]);

            // Mid & late stream (18s..47s) so scrubbing anywhere across 0%..100% stays lively
            AddMsg(18.0, "d-19", "MapleZero", "#FF69B4", "Actually first tried it, unreal!", [("subscriber", "12")]);
            AddMsg(19.4, "d-20", "Driftwood", "#DAA520", "Never doubted for a second bleedPurple", [("premium", "1")],
                [("Never doubted for a second ", null), ("bleedPurple", "dummy_heart")]);
            AddMsg(21.0, "d-21", "CinderFox", "#FF4500", "That saved at least 40 seconds off the split!", [("vip", "1")]);
            AddMsg(22.5, "d-22", "AetherSync", "#7B68EE", "Clip it! That parry sequence was pure art PogChamp", [("subscriber", "12")],
                [("Clip it! That parry sequence was pure art ", null), ("PogChamp", "dummy_pog")]);
            AddMsg(24.0, "d-23", "KestrelMod", "#00AD03", "Payout sent to all First Try believers!", [("moderator", "1")]);
            AddMsg(25.6, "d-24", "EchoPulse", "#20B2AA", "Up 25k channel points let's gooo", [("subscriber", "12")]);
            AddMsg(27.2, "d-25", "SoraLines", "#FF6347", "Next area has the tricky platforming skip right?", [],
                eventData: new CommentEventData { is_highlighted = true });
            AddMsg(28.8, "d-26", "PixelKnight", "#1E90FF", "@SoraLines yeah, right after the elevator checkpoint", [("subscriber", "12")],
                eventData: new CommentEventData
                {
                    reply = new CommentReplyInfo
                    {
                        parent_msg_id = "d-25",
                        parent_user_login = "soralines",
                        parent_display_name = "SoraLines",
                        parent_msg_body = "Next area has the tricky platforming skip right?"
                    }
                });
            AddMsg(30.4, "d-27", "CobaltFin", "#00CED1", "Audio and chat overlay look super crisp tonight!", [("premium", "1")]);
            AddMsg(32.0, "d-28", "BerryToast", "#DA70D6", "Gifted a sub to celebrate the gold split!", [("subscriber", "12")],
                eventType: "usernotice",
                eventData: new CommentEventData
                {
                    notice_type = "subgift",
                    system_message = "BerryToast gifted a Tier 1 sub to CosmoCat!",
                    sub_plan = "1000",
                    recipient_display_name = "CosmoCat",
                    sender_total_gifts = 5
                });
            AddMsg(33.8, "d-29", "CosmoCat", "#DA70D6", "Thank you so much @BerryToast!! bleedPurple", [("subscriber", "12")],
                [("Thank you so much @BerryToast!! ", null), ("bleedPurple", "dummy_heart")]);
            AddMsg(35.5, "d-30", highlightedName, "#FF4500", "Appreciate all the love chat, into the final stretch!", [("broadcaster", "1")]);
            AddMsg(37.2, "d-31", "ArcadeFox", "#FFD700", "Gold split!! -18.4s ahead of PB PogChamp", [("premium", "1")],
                [("Gold split!! -18.4s ahead of PB ", null), ("PogChamp", "dummy_pog")]);
            AddMsg(39.0, "d-32", "NovaSpark", "#00CED1", "Don't jinx it chat, hold steady HypeFire", [("subscriber", "12")],
                [("Don't jinx it chat, hold steady ", null), ("HypeFire", "dummy_hype")]);
            AddMsg(41.0, "d-33", "GlitchWolf", "#8A2BE2", "Okay fine I'm officially a believer now", [("vip", "1")]);
            AddMsg(43.0, "d-34", "VeloRunner", "#32CD32", "WR pace?! Everyone get in here!! PogChamp", [("subscriber", "12")],
                [("WR pace?! Everyone get in here!! ", null), ("PogChamp", "dummy_pog")]);
            AddMsg(45.2, "d-35", "LumenDrift", "#9ACD32", "bleedPurple bleedPurple bleedPurple", [("subscriber", "12")],
                [("bleedPurple", "dummy_heart"), (" ", null), ("bleedPurple", "dummy_heart"), (" ", null), ("bleedPurple", "dummy_heart")]);
            AddMsg(47.0, "d-36", "KestrelMod", "#00AD03", "What a run so far, GG chat!", [("moderator", "1")]);

            var events = new List<ChatBroadcastEvent>
            {
                // Active prediction spanning the 25% preview mark (12s) and resolving at 20s
                new()
                {
                    _id = "ev-pred-1",
                    content_offset_seconds = 6.0,
                    event_type = "prediction",
                    data = ParseJson("""
                    {
                      "prediction_id": "dummy-pred-1",
                      "title": "First-try boss clear?",
                      "status": "ACTIVE",
                      "prediction_window_seconds": 120,
                      "outcomes": [
                        { "id": "out-1", "title": "Believers (Yes)", "color": "BLUE", "total_points": 42800, "total_users": 64 },
                        { "id": "out-2", "title": "Doubters (No)", "color": "PINK", "total_points": 21400, "total_users": 31 }
                      ]
                    }
                    """)
                },
                new()
                {
                    _id = "ev-pred-2",
                    content_offset_seconds = 14.5,
                    event_type = "prediction",
                    data = ParseJson("""
                    {
                      "prediction_id": "dummy-pred-1",
                      "title": "First-try boss clear?",
                      "status": "LOCKED",
                      "prediction_window_seconds": 120,
                      "outcomes": [
                        { "id": "out-1", "title": "Believers (Yes)", "color": "BLUE", "total_points": 51200, "total_users": 78 },
                        { "id": "out-2", "title": "Doubters (No)", "color": "PINK", "total_points": 24600, "total_users": 37 }
                      ]
                    }
                    """)
                },
                new()
                {
                    _id = "ev-pred-3",
                    content_offset_seconds = 20.0,
                    event_type = "prediction",
                    data = ParseJson("""
                    {
                      "prediction_id": "dummy-pred-1",
                      "title": "First-try boss clear?",
                      "status": "RESOLVED",
                      "winning_outcome_id": "out-1",
                      "prediction_window_seconds": 120,
                      "outcomes": [
                        { "id": "out-1", "title": "Believers (Yes)", "color": "BLUE", "total_points": 51200, "total_users": 78 },
                        { "id": "out-2", "title": "Doubters (No)", "color": "PINK", "total_points": 24600, "total_users": 37 }
                      ]
                    }
                    """)
                },
                // Moderation event deleting SpamBot99's message right before the 25% mark
                new()
                {
                    _id = "ev-mod-1",
                    content_offset_seconds = 11.8,
                    event_type = "clearmsg",
                    data = ParseJson("""
                    {
                      "target_msg_id": "d-11",
                      "target_user_login": "spambot99"
                    }
                    """)
                },
                // Channel point redemption in the mid section
                new()
                {
                    _id = "ev-cp-1",
                    content_offset_seconds = 15.8,
                    event_type = "channel_points",
                    data = ParseJson("""
                    {
                      "user_display_name": "ByteShift",
                      "reward_title": "Hydrate Check",
                      "reward_cost": 500,
                      "reward_background_color": "#00C7AC"
                    }
                    """)
                },
                // Active poll later in the dummy timeline (28s..44s)
                new()
                {
                    _id = "ev-poll-1",
                    content_offset_seconds = 28.0,
                    event_type = "poll",
                    data = ParseJson("""
                    {
                      "poll_id": "dummy-poll-1",
                      "pubsub_type": "POLL_CREATE",
                      "status": "ACTIVE",
                      "title": "Next game after this run?",
                      "duration_seconds": 60,
                      "total_voters": 92,
                      "choices": [
                        { "choice_id": "c1", "title": "Dark Souls No-Hit", "total_voters": 58 },
                        { "choice_id": "c2", "title": "Bloodborne Any%", "total_voters": 34 }
                      ]
                    }
                    """)
                }
            };

            var embedded = new EmbeddedData
            {
                twitchBadges =
                [
                    CreateBadge("broadcaster", "1", "Broadcaster", BroadcasterBadgePng.Value),
                    CreateBadge("moderator", "1", "Moderator", ModeratorBadgePng.Value),
                    CreateBadge("vip", "1", "VIP", VipBadgePng.Value),
                    CreateBadge("subscriber", "12", "1-Year Subscriber", SubscriberBadgePng.Value),
                    CreateBadge("premium", "1", "Prime Gaming", PrimeBadgePng.Value),
                ],
                firstParty =
                [
                    new EmbedEmoteData { id = "dummy_pog", name = "PogChamp", imageScale = 2, width = 56, height = 56, data = PogEmotePng.Value },
                    new EmbedEmoteData { id = "dummy_heart", name = "bleedPurple", imageScale = 2, width = 56, height = 56, data = HeartEmotePng.Value },
                    new EmbedEmoteData { id = "dummy_hype", name = "HypeFire", imageScale = 2, width = 56, height = 56, data = HypeEmotePng.Value },
                ]
            };

            return new ChatRoot
            {
                schemaVersion = "2.0-extended",
                streamer = new Streamer
                {
                    name = highlightedName,
                    login = highlightedLogin,
                    id = 999000
                },
                video = new Video
                {
                    id = "dummy-preview",
                    title = "Sample Chat Preview",
                    created_at = baseTime,
                    start = 0,
                    end = DummyDurationSeconds,
                    length = DummyDurationSeconds
                },
                comments = comments,
                events = events,
                embeddedData = embedded
            };
        }

        internal static void SeedDummyAvatars(AssetCatalog assets, ChatRenderOptions options, IEnumerable<Comment> comments)
        {
            if (!options.RenderUserAvatars)
            {
                return;
            }

            int diameter = Math.Max(8, (int)Math.Round(36 * options.ReferenceScale * options.AvatarScale));
            foreach (var c in comments)
            {
                var url = c?.commenter?.logo;
                if (string.IsNullOrWhiteSpace(url) || assets.Avatars.ContainsKey(url))
                {
                    continue;
                }

                SKColor avatarColor = SKColor.TryParse(c!.message?.user_color, out var parsed)
                    ? parsed
                    : new SKColor(0xFF9146FF);
                assets.Avatars[url] = CreateAvatarImage(diameter, avatarColor);
            }
        }

        private static EmbedChatBadge CreateBadge(string name, string version, string title, byte[] pngBytes) =>
            new()
            {
                name = name,
                versions = new Dictionary<string, ChatBadgeData>(StringComparer.Ordinal)
                {
                    [version] = new ChatBadgeData
                    {
                        title = title,
                        description = title,
                        bytes = pngBytes
                    }
                }
            };

        private static JsonElement ParseJson(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }

        private static byte[] RenderBadgePng(SKColor color, string glyph)
        {
            const int size = 36;
            using var bmp = new SKBitmap(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.Transparent);
                using var bgPaint = new SKPaint { Color = color, IsAntialias = true };
                canvas.DrawRoundRect(1, 1, size - 2, size - 2, 7, 7, bgPaint);

                using var borderPaint = new SKPaint
                {
                    Color = SKColors.White.WithAlpha(60),
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 1.5f,
                    IsAntialias = true
                };
                canvas.DrawRoundRect(1.5f, 1.5f, size - 3, size - 3, 6.5f, 6.5f, borderPaint);

                using var iconPaint = new SKPaint
                {
                    Color = SKColors.White,
                    IsAntialias = true,
                    Style = SKPaintStyle.Fill
                };

                if (glyph == "★")
                {
                    using var star = new SKPath();
                    float cx = size * 0.5f, cy = size * 0.52f;
                    float outerR = size * 0.31f, innerR = size * 0.13f;
                    for (int i = 0; i < 10; i++)
                    {
                        double angle = -Math.PI / 2.0 + i * Math.PI / 5.0;
                        float r = (i & 1) == 0 ? outerR : innerR;
                        float x = cx + (float)(Math.Cos(angle) * r);
                        float y = cy + (float)(Math.Sin(angle) * r);
                        if (i == 0) star.MoveTo(x, y);
                        else star.LineTo(x, y);
                    }
                    star.Close();
                    canvas.DrawPath(star, iconPaint);
                }
                else
                {
                    using var textPaint = new SKPaint
                    {
                        Color = SKColors.White,
                        IsAntialias = true,
                        Style = SKPaintStyle.Fill,
                        Typeface = SKTypeface.Default,
                        TextSize = size * 0.56f,
                        TextAlign = SKTextAlign.Center
                    };
                    var metrics = textPaint.FontMetrics;
                    float y = size * 0.5f - (metrics.Ascent + metrics.Descent) * 0.5f;
                    canvas.DrawText(glyph, size * 0.5f, y, textPaint);
                }

                canvas.Flush();
            }

            using var encoded = bmp.Encode(SKEncodedImageFormat.Png, 100);
            return encoded.ToArray();
        }

        private static byte[] RenderEmotePng(SKColor primaryColor, EmoteGlyph glyph)
        {
            const int size = 56;
            using var bmp = new SKBitmap(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.Transparent);
                float c = size * 0.5f;

                switch (glyph)
                {
                    case EmoteGlyph.Pog:
                    {
                        using var fill = new SKPaint { Color = primaryColor, IsAntialias = true };
                        canvas.DrawCircle(c, c, c * 0.88f, fill);

                        using var feature = new SKPaint { Color = new SKColor(0xFF2B1B00), IsAntialias = true };
                        canvas.DrawCircle(size * 0.35f, size * 0.39f, size * 0.08f, feature);
                        canvas.DrawCircle(size * 0.65f, size * 0.39f, size * 0.08f, feature);
                        canvas.DrawOval(c, size * 0.67f, size * 0.14f, size * 0.17f, feature);
                        break;
                    }
                    case EmoteGlyph.Heart:
                    {
                        using var fill = new SKPaint { Color = primaryColor, IsAntialias = true };
                        using var heart = new SKPath();
                        heart.MoveTo(c, size * 0.84f);
                        heart.CubicTo(size * 0.08f, size * 0.56f, size * 0.08f, size * 0.16f, c, size * 0.34f);
                        heart.CubicTo(size * 0.92f, size * 0.16f, size * 0.92f, size * 0.56f, c, size * 0.84f);
                        heart.Close();
                        canvas.DrawPath(heart, fill);

                        using var highlight = new SKPaint { Color = SKColors.White.WithAlpha(90), IsAntialias = true };
                        canvas.DrawCircle(size * 0.34f, size * 0.36f, size * 0.08f, highlight);
                        break;
                    }
                    case EmoteGlyph.Hype:
                    {
                        using var outer = new SKPaint { Color = primaryColor, IsAntialias = true };
                        using var flame = new SKPath();
                        flame.MoveTo(c, size * 0.08f);
                        flame.CubicTo(size * 0.86f, size * 0.34f, size * 0.88f, size * 0.86f, c, size * 0.90f);
                        flame.CubicTo(size * 0.12f, size * 0.86f, size * 0.14f, size * 0.34f, c, size * 0.08f);
                        flame.Close();
                        canvas.DrawPath(flame, outer);

                        using var inner = new SKPaint { Color = new SKColor(0xFFFFD84D), IsAntialias = true };
                        canvas.DrawOval(c, size * 0.68f, size * 0.16f, size * 0.18f, inner);
                        break;
                    }
                }

                canvas.Flush();
            }

            using var encoded = bmp.Encode(SKEncodedImageFormat.Png, 100);
            return encoded.ToArray();
        }

        private static SKImage CreateAvatarImage(int diameter, SKColor color)
        {
            using var bmp = new SKBitmap(diameter, diameter, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.Transparent);
                float radius = diameter / 2f;
                using var fill = new SKPaint { Color = color, IsAntialias = true };
                canvas.DrawCircle(radius, radius, radius, fill);

                using var headPaint = new SKPaint { Color = SKColors.White.WithAlpha(225), IsAntialias = true };
                canvas.DrawCircle(radius, diameter * 0.38f, diameter * 0.18f, headPaint);
                canvas.DrawOval(radius, diameter * 0.78f, diameter * 0.30f, diameter * 0.20f, headPaint);

                using var maskPath = new SKPath();
                maskPath.AddCircle(radius, radius, radius);
                canvas.ClipPath(maskPath, SKClipOperation.Difference, true);
                canvas.Clear();
                canvas.Flush();
            }

            bmp.SetImmutable();
            return SKImage.FromBitmap(bmp);
        }
    }
}
