using SkiaSharp;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using TwitchDownloaderCore.Chat.Timeline;
using TwitchDownloaderCore.Interfaces;
using TwitchDownloaderCore.Models;
using TwitchDownloaderCore.Models.Render;
using TwitchDownloaderCore.Options;
using TwitchDownloaderCore.Rendering;
using TwitchDownloaderCore.Rendering.Encoding;
using TwitchDownloaderCore.TwitchObjects;

namespace TwitchDownloaderCore.Tests.ModelTests
{
    public class PipelineArchitectureTests
    {
        private const string PNG_2X2 = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFElEQVR4nGP8z8Dwn4GBgYGJAQoAHxcCAk+Uzr4AAAAASUVORK5CYII=";

        [Fact]
        public void TimelineCompiler_DoesNotMutateInputChatRoot_PairsModeration_AndSplitsSubCustomMessages()
        {
            var root = new ChatRoot
            {
                streamer = new Streamer { id = 100, name = "ChannelHost", login = "channelhost" },
                video = new Video { start = 0, end = 60, length = 60 },
                comments =
                [
                    new Comment
                    {
                        _id = "msg-1",
                        content_offset_seconds = 10.75,
                        commenter = new Commenter { _id = "201", name = "alice", display_name = "Alice" },
                        message = new Message
                        {
                            body = "hello chat!",
                            fragments = [new Fragment { text = "hello chat!" }]
                        }
                    },
                    new Comment
                    {
                        _id = "sub-1",
                        content_offset_seconds = 20.4,
                        event_type = "usernotice",
                        commenter = new Commenter { _id = "202", name = "bob", display_name = "Bob" },
                        message = new Message
                        {
                            body = "love the stream!",
                            fragments = [new Fragment { text = "love the stream!" }]
                        },
                        event_data = new CommentEventData
                        {
                            notice_type = "resub",
                            system_message = "Bob subscribed at Tier 1. They've subscribed for 6 months!",
                            user_message = "love the stream!",
                            sub_plan = "1000",
                            cumulative_months = 6
                        }
                    }
                ],
                events =
                [
                    new ChatBroadcastEvent
                    {
                        _id = "ev-mod-1",
                        event_type = "clearmsg",
                        content_offset_seconds = 15.2,
                        data = JsonDocument.Parse("""{"target_msg_id":"msg-1","target_user_login":"alice"}""").RootElement.Clone()
                    },
                    new ChatBroadcastEvent
                    {
                        _id = "ev-room-base",
                        event_type = "roomstate",
                        content_offset_seconds = 0,
                        data = JsonDocument.Parse("""{"slow_seconds":0,"subs_only":false}""").RootElement.Clone()
                    },
                    new ChatBroadcastEvent
                    {
                        _id = "ev-room-slow",
                        event_type = "roomstate",
                        content_offset_seconds = 25.9,
                        data = JsonDocument.Parse("""{"slow_seconds":30,"subs_only":false}""").RootElement.Clone()
                    }
                ]
            };

            var options = new ChatRenderOptions
            {
                UpdateRate = 0.5,
                Framerate = 60,
                DisperseCommentOffsets = false,
                SubMessages = true,
                ModerationMode = ModerationDisplayMode.Strikethrough,
                ShowModerationNotices = true,
                ShowRoomstateNotices = true
            };

            var timeline = TimelineCompiler.Compile(root, options);

            // 1. Original ChatRoot comments and fractional offsets must remain completely untouched
            Assert.Equal(2, root.comments.Count);
            Assert.Equal(10.75, root.comments[0].content_offset_seconds);
            Assert.Equal("hello chat!", root.comments[0].message.body);
            Assert.Equal(20.4, root.comments[1].content_offset_seconds);

            // 2. Compiled timeline has floored offsets, paired ModeratedAtSeconds, custom sub content, mod notice, and roomstate transition
            var msg1 = Assert.Single(timeline.Messages, m => m.Id == "msg-1");
            Assert.Equal(10.5, msg1.AppearSeconds);
            Assert.Equal(15.0, msg1.ModeratedAtSeconds);

            var resubMsg = Assert.Single(timeline.Messages, m => m.Notice.Kind == TimelineNoticeKind.ExtendedUserNotice && m.Notice.NoticeType == "resub");
            Assert.NotNull(resubMsg.Notice.CustomUserContent);
            Assert.Equal("love the stream!", resubMsg.Notice.CustomUserContent!.Body);

            Assert.Contains(timeline.Messages, m => m.Notice.Kind == TimelineNoticeKind.CompactSystemNotice && m.Content.Body.Contains("alice"));
            Assert.Contains(timeline.Messages, m => m.Notice.Kind == TimelineNoticeKind.CompactSystemNotice && m.Content.Body.Contains("30"));
        }

        [Fact]
        public void FfmpegPipelineBuilder_SharpeningComposesIntoVfWithoutBreakingPlanarYuvOrNutPipe()
        {
            var options = new ChatRenderOptions
            {
                ChatWidth = 420,
                ChatHeight = 1080,
                Framerate = 60,
                Sharpening = true,
                InputArgs = FfmpegCodecPresets.StandardRawVideoInputArgs,
                OutputArgs = FfmpegCodecPresets.Vp9.OutputArgs
            };

            var mainPlan = FfmpegPipelineBuilder.BuildEncodingPlan(
                options,
                savePath: "/tmp/out.webm",
                isMask: false,
                parallelJobs: 2);

            Assert.Equal(PipePixelFormat.Yuva420p, mainPlan.PipeFormat);
            Assert.Equal("yuva420p", mainPlan.PipePixFmt);
            Assert.True(mainPlan.UseNutPipe);
            Assert.Contains("-f nut", mainPlan.InputArgs);
            Assert.DoesNotContain("-filter_complex", mainPlan.InputArgs);
            Assert.Contains("smartblur=lr=1:ls=-1.0,fps=60", mainPlan.OutputArgs);

            // Mask stream must omit smartblur while also preserving planar yuv420p + NUT VFR piping
            var maskPlan = FfmpegPipelineBuilder.BuildEncodingPlan(
                options,
                savePath: "/tmp/out_mask.webm",
                isMask: true,
                parallelJobs: 2);

            Assert.Equal("gray", maskPlan.PipePixFmt);
            Assert.True(maskPlan.UseNutPipe);
            Assert.DoesNotContain("smartblur", maskPlan.OutputArgs);
            Assert.Contains("-vf format=yuva420p,fps=60", maskPlan.OutputArgs);
        }

        [Fact]
        public void EmoteSurfaceCache_RetainsMultipleRowBackgroundVariants_AndInvalidatesOnReleaseFrames()
        {
            bool isBgra = SKImageInfo.PlatformColorType == SKColorType.Bgra8888;
            uint standardBg = SimdPixelConverter.SampleClearedBackgroundPixel(new SKColor(18, 18, 20, 255));
            uint alternateBg = SimdPixelConverter.SampleClearedBackgroundPixel(new SKColor(32, 32, 38, 255));
            uint highlightBg = SimdPixelConverter.SampleClearedBackgroundPixel(new SKColor(90, 24, 52, 255));

            using var emote = new TwitchEmote(Convert.FromBase64String(PNG_2X2), null, EmoteProvider.ThirdParty, 1, "e-multi", "MultiBgEmote");
            emote.Scale(4.0);

            using var cache = new EmoteSurfaceCache();

            var stdFrames = cache.GetOrCreateYuvFrames(emote, standardBg, includeAlpha: false, isBgra);
            var altFrames = cache.GetOrCreateYuvFrames(emote, alternateBg, includeAlpha: false, isBgra);
            var hlFrames = cache.GetOrCreateYuvFrames(emote, highlightBg, includeAlpha: false, isBgra);

            // All 3 row backgrounds must coexist simultaneously with zero cache thrashing
            Assert.Equal(3, cache.CachedVariantCount);
            Assert.Same(stdFrames, cache.GetOrCreateYuvFrames(emote, standardBg, includeAlpha: false, isBgra));
            Assert.Same(altFrames, cache.GetOrCreateYuvFrames(emote, alternateBg, includeAlpha: false, isBgra));
            Assert.Same(hlFrames, cache.GetOrCreateYuvFrames(emote, highlightBg, includeAlpha: false, isBgra));

            // Releasing decoded frames (LRU eviction) advances DecodeGeneration and regenerates fresh surfaces cleanly
            int genBefore = emote.DecodeGeneration;
            emote.ReleaseFrames();
            Assert.True(emote.DecodeGeneration > genBefore);

            var rebuiltStd = cache.GetOrCreateYuvFrames(emote, standardBg, includeAlpha: false, isBgra);
            Assert.NotSame(stdFrames, rebuiltStd);
            Assert.Equal(stdFrames[0].Planes, rebuiltStd[0].Planes);
        }

        [Fact]
        public void StickyOverlayTracker_PreservesHypeTrainStateAcrossDeltaUpdates_SkipsCarriedOverEndedPoll_AndExpiresAfterLinger()
        {
            var events = new List<StickyOverlayEvent>
            {
                // Carried-over ended poll at t=0 must be skipped
                new PollOverlayEvent(
                    OffsetSeconds: 0,
                    CarriedOver: true,
                    PollId: "poll-old",
                    PubsubType: "poll-complete",
                    Status: "COMPLETED",
                    Title: "Old Poll",
                    DurationSeconds: 60,
                    TotalVoters: 100,
                    Choices: [new StickyPollChoice("c1", "Yes", 100)]),
                new HypeTrainOverlayEvent(
                    OffsetSeconds: 10,
                    CarriedOver: false,
                    PubsubType: "hype-train-start",
                    RawLevel: 2,
                    RawGoal: 1000,
                    RawTotal: 1500,
                    RawProgress: 450),
                new HypeTrainOverlayEvent(
                    OffsetSeconds: 14,
                    CarriedOver: false,
                    PubsubType: "hype-train-conductor-update",
                    RawLevel: null,
                    RawGoal: null,
                    RawTotal: null,
                    RawProgress: null),
                new HypeTrainOverlayEvent(
                    OffsetSeconds: 20,
                    CarriedOver: false,
                    PubsubType: "hype-train-end",
                    RawLevel: null,
                    RawGoal: 0,
                    RawTotal: 0,
                    RawProgress: 0)
            };

            var options = new ChatRenderOptions
            {
                PollMode = OverlayWidgetMode.StickyTop,
                HypeTrainMode = OverlayWidgetMode.StickyTop
            };

            var tracker = new StickyOverlayTracker(events, options);

            tracker.AdvanceTo(5.0);
            Assert.False(tracker.HasAnyActive);
            Assert.Null(tracker.Poll);

            tracker.AdvanceTo(15.0);
            Assert.True(tracker.HasAnyActive);
            Assert.NotNull(tracker.HypeTrain);
            Assert.Equal(2, tracker.HypeTrain!.Level);
            // Delta preservation: Goal/Total/Progress from t=10 remain intact across conductor delta at t=14
            Assert.Equal(1000, tracker.HypeTrain.Goal);
            Assert.Equal(1500, tracker.HypeTrain.Total);
            Assert.Equal(450, tracker.HypeTrain.Progress);

            // At t=25 (within 15s resolution linger window of t=20 end), widget is still visible with preserved progress
            tracker.AdvanceTo(25.0);
            Assert.True(tracker.HasAnyActive);
            Assert.NotNull(tracker.HypeTrain);
            Assert.True(tracker.HypeTrain!.IsEnded);
            Assert.Equal(450, tracker.HypeTrain.Progress);

            // At t=36 (> 20 + 15s linger), widget expires cleanly
            tracker.AdvanceTo(36.0);
            Assert.False(tracker.HasAnyActive);
        }

        [Fact]
        public void ChatPreviewRenderer_RendersProductionPipelineWithoutMutatingCallerOptions()
        {
            var callerOptions = new ChatRenderOptions
            {
                ChatWidth = 1920,
                ChatHeight = 1080,
                BackgroundColor = new SKColor(18, 18, 22, 180),
                AlternateBackgroundColor = new SKColor(30, 30, 38, 200),
                AlternateMessageBackgrounds = true,
                MessageColor = SKColors.White,
                HighlightUsersArray = ["nightbot"],
                HighlightUserColor = new SKColor(120, 20, 60, 220),
                Font = "Inter Embedded",
                FontSize = 18,
                ChatBadges = true,
                RenderUserAvatars = true,
                SubMessages = true,
                Timestamp = true,
                Outline = true,
                OutlineSize = 4
            };

            using var preview = ChatPreviewRenderer.RenderPreviewBitmap(callerOptions, 240, 185);

            Assert.Equal(240, preview.Width);
            Assert.Equal(185, preview.Height);
            // Caller's production render dimensions must not be mutated by preview rendering
            Assert.Equal(1920, callerOptions.ChatWidth);
            Assert.Equal(1080, callerOptions.ChatHeight);

            // Verify rendered bitmap has rich non-uniform pixel content (checkerboard + text + badges + avatars + emote)
            var distinctColors = new HashSet<uint>();
            var pixels = preview.Pixels;
            for (int i = 0; i < pixels.Length; i += 7)
            {
                distinctColors.Add((uint)pixels[i]);
            }
            Assert.True(distinctColors.Count > 12, $"Expected rich multi-color preview output, got {distinctColors.Count} distinct colors.");
        }

        [Fact]
        public void CanonicalTimeline_GetTickRange_SupportsIndependentStartAndEndOverrides()
        {
            var timeline = new CanonicalTimeline(
                new StreamerIdentity("Host", "host", 1),
                new VideoTimelineBounds("1", "Test VOD", DateTime.UtcNow, StartSeconds: 10.0, EndSeconds: 100.0, LengthSeconds: 90.0),
                [],
                []);

            // Neither override set -> falls back to video.start..video.end
            var defaultRange = timeline.GetTickRange(new ChatRenderOptions { Framerate = 60, StartOverride = -1, EndOverride = -1 });
            Assert.Equal((600, 6000, 5400), defaultRange);

            // Standalone -e without -b -> uses video.start to EndOverride
            var endOnlyRange = timeline.GetTickRange(new ChatRenderOptions { Framerate = 60, StartOverride = -1, EndOverride = 250 });
            Assert.Equal((600, 15000, 14400), endOnlyRange);

            // Standalone -b without -e -> uses StartOverride to video.end
            var startOnlyRange = timeline.GetTickRange(new ChatRenderOptions { Framerate = 60, StartOverride = 30, EndOverride = -1 });
            Assert.Equal((1800, 6000, 4200), startOnlyRange);

            // Both -b and -e set
            var bothRange = timeline.GetTickRange(new ChatRenderOptions { Framerate = 60, StartOverride = 20, EndOverride = 50 });
            Assert.Equal((1200, 3000, 1800), bothRange);
        }

        [Fact]
        public void StickyOverlayRenderer_TreatsResolvePendingPredictionAsLocked()
        {
            var options = new ChatRenderOptions
            {
                ChatWidth = 640,
                ChatHeight = 1008,
                BackgroundColor = new SKColor(0x33000000),
                MessageColor = SKColors.White,
                Font = "Inter Embedded",
                FontSize = 24,
                PredictionMode = OverlayWidgetMode.StickyTop
            };

            StickyPredictionOutcome[] outcomes =
            [
                new StickyPredictionOutcome("o1", "Yes", "BLUE", 1000, 2),
                new StickyPredictionOutcome("o2", "No", "PINK", 500, 1)
            ];

            var lockedTracker = new StickyOverlayTracker(
                [new PredictionOverlayEvent(10, false, "p1", "Test Pred", "LOCKED", 120, null, outcomes)],
                options);
            lockedTracker.AdvanceTo(15);

            var pendingTracker = new StickyOverlayTracker(
                [new PredictionOverlayEvent(10, false, "p1", "Test Pred", "RESOLVE_PENDING", 120, null, outcomes)],
                options);
            pendingTracker.AdvanceTo(15);

            string tempDir = Path.Combine(Path.GetTempPath(), "ChatRenderPendingPredTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                using var layout = new TextLayoutEngine(options);
                using var assets = new AssetCatalog(options, tempDir, layout.BaseOutlinePaint);
                var renderer = new StickyOverlayRenderer(options, assets, layout);

                using var lockedBmp = new SKBitmap(options.ChatWidth, options.ChatHeight);
                using var lockedCanvas = new SKCanvas(lockedBmp);
                lockedCanvas.Clear(options.BackgroundColor);
                int lockedHeight = renderer.DrawStickyTopOverlays(lockedCanvas, lockedTracker, 15, layout.GetWorkerContext());
                lockedCanvas.Flush();

                using var pendingBmp = new SKBitmap(options.ChatWidth, options.ChatHeight);
                using var pendingCanvas = new SKCanvas(pendingBmp);
                pendingCanvas.Clear(options.BackgroundColor);
                int pendingHeight = renderer.DrawStickyTopOverlays(pendingCanvas, pendingTracker, 15, layout.GetWorkerContext());
                pendingCanvas.Flush();

                Assert.True(lockedHeight > 0);
                Assert.Equal(lockedHeight, pendingHeight);
                Assert.Equal(lockedBmp.GetPixelSpan().ToArray(), pendingBmp.GetPixelSpan().ToArray());
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [Fact]
        public void StickyOverlayRenderer_MultiOutcomeLockedPrediction_RendersCompactTwoColumnGridInOriginalOrder()
        {
            const int baseRowH = 80;
            int activeSixH = StickyOverlayRenderer.ComputePredictionWidgetHeight("ACTIVE", 6, baseRowH);
            int lockedSixH = StickyOverlayRenderer.ComputePredictionWidgetHeight("LOCKED", 6, baseRowH);
            int lockedFiveH = StickyOverlayRenderer.ComputePredictionWidgetHeight("LOCKED", 5, baseRowH);
            int pendingSixH = StickyOverlayRenderer.ComputePredictionWidgetHeight("RESOLVE_PENDING", 6, baseRowH);
            int lockedTwoH = StickyOverlayRenderer.ComputePredictionWidgetHeight("LOCKED", 2, baseRowH);
            int resolvedSixH = StickyOverlayRenderer.ComputePredictionWidgetHeight("RESOLVED", 6, baseRowH);
            int canceledSixH = StickyOverlayRenderer.ComputePredictionWidgetHeight("CANCELED", 6, baseRowH);

            Assert.True(lockedSixH < activeSixH);
            Assert.True(lockedSixH > lockedTwoH);
            Assert.Equal(lockedSixH, lockedFiveH);
            Assert.Equal(lockedSixH, pendingSixH);
            Assert.Equal(lockedTwoH, resolvedSixH);
            Assert.Equal(lockedTwoH, canceledSixH);

            var options = new ChatRenderOptions
            {
                ChatWidth = 640,
                ChatHeight = 1008,
                BackgroundColor = new SKColor(0x33000000),
                MessageColor = SKColors.White,
                Font = "Inter Embedded",
                FontSize = 24,
                PredictionMode = OverlayWidgetMode.StickyTop
            };

            StickyPredictionOutcome[] outcomes =
            [
                new StickyPredictionOutcome("o1", "0-50", "BLUE", 100, 1),
                new StickyPredictionOutcome("o2", "51-100", "BLUE", 600, 2),
                new StickyPredictionOutcome("o3", "101-150", "BLUE", 700, 3),
                new StickyPredictionOutcome("o4", "151-200", "BLUE", 2300, 10),
                new StickyPredictionOutcome("o5", "201-250", "BLUE", 3800, 18),
                new StickyPredictionOutcome("o6", "251-300", "BLUE", 2500, 12)
            ];

            static bool HasColorInRect(SKBitmap bmp, int xStart, int xEnd, int yStart, int yEnd, SKColor target)
            {
                for (int y = Math.Max(0, yStart); y < Math.Min(bmp.Height, yEnd); y++)
                {
                    for (int x = Math.Max(0, xStart); x < Math.Min(bmp.Width, xEnd); x++)
                    {
                        SKColor px = bmp.GetPixel(x, y);
                        if (Math.Abs(px.Red - target.Red) <= 4
                            && Math.Abs(px.Green - target.Green) <= 4
                            && Math.Abs(px.Blue - target.Blue) <= 4)
                        {
                            return true;
                        }
                    }
                }
                return false;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "ChatRenderMultiPredTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                using var layout = new TextLayoutEngine(options);
                using var assets = new AssetCatalog(options, tempDir, layout.BaseOutlinePaint);
                var renderer = new StickyOverlayRenderer(options, assets, layout);

                (SKBitmap Bitmap, int Height) RenderStatus(string status, string? winningId = null)
                {
                    var tracker = new StickyOverlayTracker(
                        [new PredictionOverlayEvent(10, false, "p1", "HOW MANY HITS TILL THE END?", status, 240, winningId, outcomes)],
                        options);
                    tracker.AdvanceTo(15);

                    var bmp = new SKBitmap(options.ChatWidth, options.ChatHeight);
                    using var canvas = new SKCanvas(bmp);
                    canvas.Clear(options.BackgroundColor);
                    int height = renderer.DrawStickyTopOverlays(canvas, tracker, 15, layout.GetWorkerContext());
                    canvas.Flush();
                    return (bmp, height);
                }

                var (activeBmp, activeHeight) = RenderStatus("ACTIVE");
                var (lockedBmp, lockedHeight) = RenderStatus("LOCKED");
                var (pendingBmp, pendingHeight) = RenderStatus("RESOLVE_PENDING");
                var (resolvedBmp, resolvedHeight) = RenderStatus("RESOLVED", "o5");
                var (canceledBmp, canceledHeight) = RenderStatus("CANCELED");

                using (activeBmp)
                using (lockedBmp)
                using (pendingBmp)
                using (resolvedBmp)
                using (canceledBmp)
                {
                    SKColor predBlue = new(0xFF387AFF);
                    SKColor predPink = new(0xFFF5009B);
                    SKColor winnerGreen = new(0xFF00A86B);

                    Assert.True(lockedHeight < activeHeight);
                    Assert.Equal(lockedHeight, pendingHeight);
                    Assert.Equal(lockedBmp.GetPixelSpan().ToArray(), pendingBmp.GetPixelSpan().ToArray());

                    // Multi-outcome locked card must not fall back to the 2-way pink split bar
                    Assert.False(HasColorInRect(lockedBmp, 0, lockedBmp.Width, 0, lockedHeight, predPink));

                    // Lower rows (outcomes 3-6) must draw blue fill bars in both left and right columns
                    int lowerHalfY = lockedHeight / 2;
                    int midX = lockedBmp.Width / 2;
                    Assert.True(HasColorInRect(lockedBmp, 20, midX - 4, lowerHalfY, lockedHeight, predBlue));
                    Assert.True(HasColorInRect(lockedBmp, midX + 4, lockedBmp.Width - 10, lowerHalfY, lockedHeight, predBlue));

                    // Resolved >2-outcome prediction compacts to 1-bar height with a green winner bar and no pink bar
                    Assert.True(resolvedHeight < lockedHeight);
                    Assert.True(HasColorInRect(resolvedBmp, 20, resolvedBmp.Width - 10, resolvedHeight / 2, resolvedHeight, winnerGreen));
                    Assert.False(HasColorInRect(resolvedBmp, 0, resolvedBmp.Width, 0, resolvedHeight, predPink));

                    // Canceled prediction compacts to 1-bar height without pink or winner-green fills
                    Assert.Equal(resolvedHeight, canceledHeight);
                    Assert.False(HasColorInRect(canceledBmp, 0, canceledBmp.Width, 0, canceledHeight, predPink));
                    Assert.False(HasColorInRect(canceledBmp, 0, canceledBmp.Width, 0, canceledHeight, winnerGreen));
                }
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [Fact]
        public void FfmpegPipelineBuilder_UsesSufficientProbesizeForNutPipeAndMinimalProbesizeForRawVideo()
        {
            var nutOptions = new ChatRenderOptions
            {
                ChatWidth = 640,
                ChatHeight = 1008,
                Framerate = 60,
                InputArgs = FfmpegCodecPresets.StandardRawVideoInputArgs,
                OutputArgs = "-c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\""
            };

            var nutPlan = FfmpegPipelineBuilder.BuildEncodingPlan(nutOptions, "/tmp/out.webm", isMask: false, parallelJobs: 3);
            Assert.True(nutPlan.UseNutPipe);
            Assert.Contains("-f nut", nutPlan.InputArgs);
            Assert.Contains("-analyzeduration 1 -probesize 4096", nutPlan.InputArgs);
            Assert.DoesNotContain("-probesize 32 ", nutPlan.InputArgs);
            Assert.DoesNotContain("-thread_queue_size", nutPlan.InputArgs);

            var rawOptions = new ChatRenderOptions
            {
                ChatWidth = 640,
                ChatHeight = 1008,
                Framerate = 60,
                InputArgs = FfmpegCodecPresets.StandardRawVideoInputArgs,
                OutputArgs = "-vf scale=640:1008 -c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\""
            };

            var rawPlan = FfmpegPipelineBuilder.BuildEncodingPlan(rawOptions, "/tmp/out.webm", isMask: false, parallelJobs: 1);
            Assert.False(rawPlan.UseNutPipe);
            Assert.Contains("-f rawvideo", rawPlan.InputArgs);
            Assert.Contains("-probesize 32 ", rawPlan.InputArgs);
            Assert.DoesNotContain("-thread_queue_size", rawPlan.InputArgs);
        }

        [Fact]
        public void FfmpegProcess_CapturesBoundedStderrTailAndFormatsSummary()
        {
            using var process = new FfmpegProcess { SavePath = "/tmp/test.webm" };
            process.AppendStderrLine(null);
            process.AppendStderrLine("   ");
            for (int i = 1; i <= 50; i++)
            {
                process.AppendStderrLine($"stderr line {i}");
            }

            string summary = process.GetStderrSummary();
            var lines = summary.Split(Environment.NewLine);
            Assert.Equal(40, lines.Length);
            Assert.Equal("stderr line 11", lines[0]);
            Assert.Equal("stderr line 50", lines[^1]);

            string formatted = FfmpegEncodeCoordinator.FormatProcessFailureMessage("FFmpeg process for segment 0", process, new IOException("Broken pipe"));
            Assert.Contains("Broken pipe", formatted);
            Assert.Contains("stderr line 50", formatted);
        }

        [Fact]
        public async Task FfmpegEncodeCoordinator_PipeFailureUnblocksBoundedChannelWithoutDeadlock()
        {
            var options = new ChatRenderOptions
            {
                ChatWidth = 64,
                ChatHeight = 64,
                Framerate = 60,
                SkipDriveWaiting = true,
                InputArgs = FfmpegCodecPresets.StandardRawVideoInputArgs,
                OutputArgs = "-c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\""
            };

            var plan = FfmpegPipelineBuilder.BuildEncodingPlan(options, "/tmp/out.webm", isMask: false, parallelJobs: 1);
            var channel = Channel.CreateBounded<QueuedFrame>(new BoundedChannelOptions(2)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait
            });

            using var cts = new CancellationTokenSource();
            Exception? capturedFailure = null;
            using var brokenStream = new BrokenPipeStream();

            var pipeTask = FfmpegEncodeCoordinator.StartPipeWriterTask(
                channel.Reader,
                brokenStream,
                maskStream: null,
                plan,
                options,
                segmentTickCount: 60,
                outputDrive: null,
                StubTaskProgress.Instance,
                cts.Token,
                ex =>
                {
                    Interlocked.CompareExchange(ref capturedFailure, ex, null);
                    channel.Writer.TryComplete(ex);
                    try { cts.Cancel(); } catch { /* ignore */ }
                });

            var enqueueTask = Task.Run(() =>
            {
                for (int i = 0; i < 16; i++)
                {
                    var buf = ArrayPool<byte>.Shared.Rent(64);
                    var frame = new QueuedFrame
                    {
                        FrameBuffer = buf,
                        FrameLength = 64,
                        Pts = i,
                        RepeatCount = 1,
                        Version = i
                    };

                    try
                    {
                        FfmpegEncodeCoordinator.EnqueueFrameSync(channel.Writer, frame, cts.Token);
                    }
                    catch
                    {
                        FfmpegEncodeCoordinator.ReturnFrameBuffers(frame);
                        throw;
                    }
                }
            });

            var completed = await Task.WhenAny(enqueueTask, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.Same(enqueueTask, completed);
            Assert.True(enqueueTask.IsFaulted || enqueueTask.IsCanceled);

            await Assert.ThrowsAsync<IOException>(async () => await pipeTask);
            Assert.IsType<IOException>(capturedFailure);

            while (channel.Reader.TryRead(out var leftover))
            {
                FfmpegEncodeCoordinator.ReturnFrameBuffers(leftover);
            }
        }

        [Fact]
        public async Task TwitchHelper_SkipsMetadataOnlyEmbeddedAssetsWithoutExceptionsOrVerboseErrors()
        {
            string tempCache = Path.Combine(Path.GetTempPath(), "ChatRenderEmbeddedNullTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempCache);

            try
            {
                var logger = new CapturingTaskLogger();
                var embeddedData = new EmbeddedData
                {
                    thirdParty =
                    [
                        new EmbedEmoteData { id = "bttv-1", name = ":tf:", imageScale = 2, data = null },
                        new EmbedEmoteData { id = "stv-1", name = "KEKW", imageScale = 2, data = [] }
                    ],
                    firstParty =
                    [
                        new EmbedEmoteData { id = "25", name = "Kappa", imageScale = 2, data = null }
                    ],
                    twitchBadges =
                    [
                        new EmbedChatBadge
                        {
                            name = "subscriber",
                            versions = new Dictionary<string, ChatBadgeData>
                            {
                                ["0"] = new ChatBadgeData { title = "Subscriber", bytes = null, url = "https://example.invalid/badge.png" }
                            }
                        }
                    ],
                    twitchBits =
                    [
                        new EmbedCheerEmote
                        {
                            prefix = "Cheer",
                            tierList = new Dictionary<int, EmbedEmoteData>
                            {
                                [1] = new EmbedEmoteData { id = "1", name = "Cheer1", imageScale = 2, data = null }
                            }
                        }
                    ]
                };

                var thirdParty = await TwitchHelper.GetThirdPartyEmotes([], 0, tempCache, logger, embeddedData, bttv: true, ffz: true, stv: true, offline: true);
                var firstParty = await TwitchHelper.GetEmotes([], tempCache, logger, embeddedData, offline: true);
                var badges = await TwitchHelper.GetChatBadges([], 0, tempCache, logger, embeddedData, offline: true);
                var bits = await TwitchHelper.GetBits([], tempCache, "0", logger, embeddedData, offline: true);

                Assert.Empty(thirdParty);
                Assert.Empty(firstParty);
                Assert.Empty(badges);
                Assert.Empty(bits);
                Assert.Empty(logger.Messages);
            }
            finally
            {
                if (Directory.Exists(tempCache))
                {
                    Directory.Delete(tempCache, recursive: true);
                }
            }
        }

        [Fact]
        public void FfmpegPipelineBuilder_VfrModeAndVp9AlphaFlags_AreConfiguredCleanly()
        {
            var cfrOptions = new ChatRenderOptions
            {
                ChatWidth = 640,
                ChatHeight = 1008,
                Framerate = 60,
                InputArgs = FfmpegCodecPresets.StandardRawVideoInputArgs,
                OutputArgs = "-c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\""
            };

            Assert.False(cfrOptions.VariableFramerate);

            var cfrPlan = FfmpegPipelineBuilder.BuildEncodingPlan(cfrOptions, "/tmp/out.webm", isMask: false, parallelJobs: 3);
            Assert.Contains("-vf fps=60", cfrPlan.OutputArgs);
            Assert.DoesNotContain("-fps_mode", cfrPlan.OutputArgs);
            Assert.Contains("-auto-alt-ref 0", cfrPlan.OutputArgs);
            Assert.DoesNotContain("-frame-parallel", cfrPlan.OutputArgs);
            Assert.Contains("-g 480", cfrPlan.OutputArgs);

            var vfrOptions = new ChatRenderOptions
            {
                ChatWidth = 640,
                ChatHeight = 1008,
                Framerate = 60,
                VariableFramerate = true,
                InputArgs = FfmpegCodecPresets.StandardRawVideoInputArgs,
                OutputArgs = "-c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\""
            };

            var vfrPlan = FfmpegPipelineBuilder.BuildEncodingPlan(vfrOptions, "/tmp/out.webm", isMask: false, parallelJobs: 3);
            Assert.True(vfrPlan.UseNutPipe);
            Assert.DoesNotContain("fps=60", vfrPlan.OutputArgs);
            Assert.DoesNotContain("-vf ", vfrPlan.OutputArgs);
            Assert.Contains("-fps_mode passthrough", vfrPlan.OutputArgs);
            Assert.Contains("-auto-alt-ref 0", vfrPlan.OutputArgs);
            Assert.DoesNotContain("-frame-parallel", vfrPlan.OutputArgs);
            Assert.Contains("-g 120", vfrPlan.OutputArgs);

            // VFR with sharpening keeps smartblur without fps=60, and mask stream keeps format=yuva420p without fps=60
            vfrOptions.Sharpening = true;
            var vfrSharpPlan = FfmpegPipelineBuilder.BuildEncodingPlan(vfrOptions, "/tmp/out.webm", isMask: false, parallelJobs: 3);
            Assert.Contains("-vf smartblur=lr=1:ls=-1.0 -fps_mode passthrough", vfrSharpPlan.OutputArgs);
            Assert.DoesNotContain("fps=60", vfrSharpPlan.OutputArgs);

            var vfrMaskPlan = FfmpegPipelineBuilder.BuildEncodingPlan(vfrOptions, "/tmp/out_mask.webm", isMask: true, parallelJobs: 3);
            Assert.Contains("-vf format=yuva420p -fps_mode passthrough", vfrMaskPlan.OutputArgs);
            Assert.DoesNotContain("smartblur", vfrMaskPlan.OutputArgs);
            Assert.DoesNotContain("fps=60", vfrMaskPlan.OutputArgs);

            // Quality mode (-deadline good) still protects VP9 alpha with -auto-alt-ref 0 without overriding deadline
            string goodAlphaFlags = FfmpegPipelineBuilder.OptimizeFfmpegOutputArgs(
                "-c:v libvpx-vp9 -deadline good -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\"", 60, 2, 640);
            Assert.Contains("-deadline good", goodAlphaFlags);
            Assert.Contains("-auto-alt-ref 0", goodAlphaFlags);
            Assert.DoesNotContain("-deadline realtime", goodAlphaFlags);

            // Opaque VP9 does not needlessly inject -auto-alt-ref 0
            string opaqueVp9Flags = FfmpegPipelineBuilder.OptimizeFfmpegOutputArgs(
                "-c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuv420p \"{save_path}\"", 60, 2, 640);
            Assert.DoesNotContain("-auto-alt-ref", opaqueVp9Flags);
            Assert.DoesNotContain("-frame-parallel", opaqueVp9Flags);
        }

        [Fact]
        public void FfmpegEncodeCoordinator_NutTailAnchors_AlwaysGuaranteeOneTickFinalDelta()
        {
            Span<long> anchors = stackalloc long[2];

            // Long static tail (mirrors a 24.18s quiet tail at the end of a 60fps segment)
            int longTailCount = FfmpegEncodeCoordinator.GetNutTailAnchorPts(715_272, 1_452, 716_724, anchors);
            Assert.Equal(2, longTailCount);
            Assert.Equal(716_722L, anchors[0]);
            Assert.Equal(716_723L, anchors[1]);

            // Completely static segment
            int staticCount = FfmpegEncodeCoordinator.GetNutTailAnchorPts(0, 600, 600, anchors);
            Assert.Equal(2, staticCount);
            Assert.Equal(598L, anchors[0]);
            Assert.Equal(599L, anchors[1]);

            // Two-tick tail should not duplicate penultimate PTS
            int twoTickTailCount = FfmpegEncodeCoordinator.GetNutTailAnchorPts(598, 2, 600, anchors);
            Assert.Equal(1, twoTickTailCount);
            Assert.Equal(599L, anchors[0]);

            // Long static span immediately preceding a single-tick final change
            int preFinalCount = FfmpegEncodeCoordinator.GetNutTailAnchorPts(0, 599, 600, anchors);
            Assert.Equal(1, preFinalCount);
            Assert.Equal(598L, anchors[0]);
            int finalSingleCount = FfmpegEncodeCoordinator.GetNutTailAnchorPts(599, 1, 600, anchors);
            Assert.Equal(0, finalSingleCount);

            // Interior static span emits zero anchors
            int interiorCount = FfmpegEncodeCoordinator.GetNutTailAnchorPts(100, 50, 600, anchors);
            Assert.Equal(0, interiorCount);

            // Degenerate 1-tick and 2-tick segments
            Assert.Equal(0, FfmpegEncodeCoordinator.GetNutTailAnchorPts(0, 1, 1, anchors));
            int twoTickSegCount = FfmpegEncodeCoordinator.GetNutTailAnchorPts(0, 2, 2, anchors);
            Assert.Equal(1, twoTickSegCount);
            Assert.Equal(1L, anchors[0]);
        }

        [Fact]
        public async Task FfmpegEncodeCoordinator_StartPipeWriterTask_WritesOneTickTailPairToMainAndMaskNutStreams()
        {
            const int width = 16;
            const int height = 16;
            const int frameLength = width * height * 5 / 2; // yuva420p
            const int maskLength = width * height;          // gray
            const int segmentTickCount = 716_724;

            var options = new ChatRenderOptions
            {
                ChatWidth = width,
                ChatHeight = height,
                Framerate = 60,
                SkipDriveWaiting = true,
                InputArgs = FfmpegCodecPresets.StandardRawVideoInputArgs,
                OutputArgs = "-c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\""
            };

            var plan = FfmpegPipelineBuilder.BuildEncodingPlan(options, "/tmp/out.webm", isMask: false, parallelJobs: 3);
            Assert.True(plan.UseNutPipe);

            var channel = Channel.CreateUnbounded<QueuedFrame>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = true
            });

            void Enqueue(long pts, int repeatCount, long version)
            {
                var frame = new QueuedFrame
                {
                    FrameBuffer = ArrayPool<byte>.Shared.Rent(frameLength),
                    FrameLength = frameLength,
                    MaskBuffer = ArrayPool<byte>.Shared.Rent(maskLength),
                    MaskLength = maskLength,
                    Pts = pts,
                    RepeatCount = repeatCount,
                    Version = version
                };
                Assert.True(channel.Writer.TryWrite(frame));
            }

            Enqueue(0, 120, 1);
            Enqueue(120, 715_152, 2);
            Enqueue(715_272, 1_452, 3);
            channel.Writer.Complete();

            using var mainStream = new MemoryStream();
            using var maskStream = new MemoryStream();
            long lastReportedTicks = 0;

            var pipeTask = FfmpegEncodeCoordinator.StartPipeWriterTask(
                channel.Reader,
                mainStream,
                maskStream,
                plan,
                options,
                segmentTickCount,
                outputDrive: null,
                StubTaskProgress.Instance,
                CancellationToken.None,
                onPipeWrittenTicks: ticks => lastReportedTicks = ticks);

            await pipeTask;

            long[] expectedPts = [0L, 120L, 715_272L, 716_722L, 716_723L];
            Assert.Equal(expectedPts, ReadNutFramePts(mainStream.ToArray()));
            Assert.Equal(expectedPts, ReadNutFramePts(maskStream.ToArray()));
            Assert.Equal(segmentTickCount, lastReportedTicks);
        }

        private static List<long> ReadNutFramePts(byte[] data)
        {
            int pos = 25; // "nut/multimedia container\0"
            var ptsList = new List<long>();

            while (pos < data.Length)
            {
                if (data[pos] == 0x4E)
                {
                    pos += 8; // startcode
                    ulong forwardPtr = ReadNutVarUInt(data, ref pos);
                    if (forwardPtr > 4096)
                    {
                        pos += 4;
                    }

                    pos += checked((int)forwardPtr);
                }
                else
                {
                    byte frameCode = data[pos++];
                    Assert.Equal(1, frameCode);
                    ulong codedPts = ReadNutVarUInt(data, ref pos);
                    ulong dataSize = ReadNutVarUInt(data, ref pos);
                    pos += 4; // frame header CRC32
                    pos += checked((int)dataSize);
                    ptsList.Add(checked((long)(codedPts - 256UL)));
                }
            }

            Assert.Equal(data.Length, pos);
            return ptsList;
        }

        private static ulong ReadNutVarUInt(byte[] data, ref int pos)
        {
            ulong value = 0;
            while (true)
            {
                byte b = data[pos++];
                value = (value << 7) | (ulong)(b & 0x7F);
                if ((b & 0x80) == 0)
                {
                    return value;
                }
            }
        }

        private sealed class CapturingTaskLogger : ITaskLogger
        {
            public List<string> Messages { get; } = [];
            public void LogVerbose(string logMessage) => Messages.Add(logMessage);
            public void LogVerbose(DefaultInterpolatedStringHandler logMessage) => Messages.Add(logMessage.ToStringAndClear());
            public void LogInfo(string logMessage) => Messages.Add(logMessage);
            public void LogInfo(DefaultInterpolatedStringHandler logMessage) => Messages.Add(logMessage.ToStringAndClear());
            public void LogWarning(string logMessage) => Messages.Add(logMessage);
            public void LogWarning(DefaultInterpolatedStringHandler logMessage) => Messages.Add(logMessage.ToStringAndClear());
            public void LogError(string logMessage) => Messages.Add(logMessage);
            public void LogError(DefaultInterpolatedStringHandler logMessage) => Messages.Add(logMessage.ToStringAndClear());
            public void LogFfmpeg(string logMessage) => Messages.Add(logMessage);
        }

        private sealed class BrokenPipeStream : Stream
        {
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => 0;
            public override long Position { get => 0; set => throw new NotSupportedException(); }
            public override void Flush() => throw new IOException("The pipe has been ended.");
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new IOException("The pipe has been ended.");
        }
    }
}
