#nullable enable
using SkiaSharp;
using System.Text.Json;
using TwitchDownloaderCore.Options;
using TwitchDownloaderCore.Rendering;
using TwitchDownloaderCore.TwitchObjects;

namespace TwitchDownloaderCore.Tests.ModelTests
{
    public class ChatPreviewTests
    {
        [Theory]
        [InlineData("25%", PreviewPositionKind.Percentage, 25.0)]
        [InlineData("0%", PreviewPositionKind.Percentage, 0.0)]
        [InlineData("100%", PreviewPositionKind.Percentage, 100.0)]
        [InlineData("37.5%", PreviewPositionKind.Percentage, 37.5)]
        [InlineData("auto", PreviewPositionKind.Auto, 0.0)]
        [InlineData("AUTO", PreviewPositionKind.Auto, 0.0)]
        [InlineData("450s", PreviewPositionKind.Timestamp, 450.0)]
        [InlineData("12m30s", PreviewPositionKind.Timestamp, 750.0)]
        [InlineData("1h2m3s", PreviewPositionKind.Timestamp, 3723.0)]
        [InlineData("00:12:30", PreviewPositionKind.Timestamp, 750.0)]
        [InlineData("12:30", PreviewPositionKind.Timestamp, 750.0)]
        [InlineData("500ms", PreviewPositionKind.Timestamp, 0.5)]
        [InlineData("90", PreviewPositionKind.Timestamp, 90.0)]
        public void PreviewPositionSpec_ParsesValidInputs(string input, PreviewPositionKind expectedKind, double expectedValue)
        {
            var spec = PreviewPositionSpec.Parse(input);
            Assert.Equal(expectedKind, spec.Kind);
            Assert.Equal(expectedValue, spec.Value, precision: 3);
        }

        [Theory]
        [InlineData("abc")]
        [InlineData("-10s")]
        [InlineData("25%%")]
        [InlineData("12x")]
        public void PreviewPositionSpec_RejectsInvalidInputs(string input)
        {
            Assert.False(PreviewPositionSpec.TryParse(input, out _));
            Assert.Throws<FormatException>(() => PreviewPositionSpec.Parse(input));
        }

        [Fact]
        public void ResolveWindow_Default25Percent_RespectsStartAndEndOverrides()
        {
            var root = new ChatRoot
            {
                video = new Video { start = 0, end = 3600, length = 3600 },
                comments = []
            };
            var options = new ChatRenderOptions
            {
                Framerate = 60,
                StartOverride = 600,
                EndOverride = 1600,
                OutputFile = "preview.webm",
                BackgroundColor = new SKColor(0, 0, 0, 0x33)
            };
            var request = new ChatPreviewRequest();

            var window = PreviewPositionResolver.ResolveWindow(root, options, request);

            Assert.Equal(600, window.EffectiveRenderStartSeconds);
            Assert.Equal(1600, window.EffectiveRenderEndSeconds);
            Assert.Equal(1000, window.TotalRenderDurationSeconds);
            // 25% of [600, 1600] = 850s, 5s video -> 855s
            Assert.Equal(850, window.PreviewStartSeconds, precision: 3);
            Assert.Equal(855, window.PreviewEndSeconds, precision: 3);
            Assert.Equal(25.0, window.ResolvedPercent, precision: 2);
            Assert.Equal(PreviewOutputType.Video, window.ResolvedOutputType);
            Assert.True(window.UsesAlpha);
            Assert.Equal(850 * 60, window.StartTick);
            Assert.Equal(855 * 60, window.EndTick);
        }

        [Fact]
        public void ResolveWindow_CheckerboardAppliedOnlyWhenAlphaConfiguredAndNotRawAlpha()
        {
            var root = DummyChatGenerator.Create();
            var opaqueOpts = new ChatRenderOptions
            {
                Framerate = 30,
                OutputFile = "preview.png",
                BackgroundColor = new SKColor(0x11, 0x11, 0x11, 0xFF)
            };
            var alphaOpts = new ChatRenderOptions
            {
                Framerate = 30,
                OutputFile = "preview.png",
                BackgroundColor = new SKColor(0x00, 0x00, 0x00, 0x33)
            };

            var opaqueWin = PreviewPositionResolver.ResolveWindow(root, opaqueOpts, new ChatPreviewRequest());
            var alphaCheckerWin = PreviewPositionResolver.ResolveWindow(root, alphaOpts, new ChatPreviewRequest { RawAlpha = false });
            var alphaRawWin = PreviewPositionResolver.ResolveWindow(root, alphaOpts, new ChatPreviewRequest { RawAlpha = true });

            Assert.False(opaqueWin.UsesAlpha);
            Assert.False(opaqueWin.AppliedCheckerboard);

            Assert.True(alphaCheckerWin.UsesAlpha);
            Assert.True(alphaCheckerWin.AppliedCheckerboard);

            Assert.True(alphaRawWin.UsesAlpha);
            Assert.False(alphaRawWin.AppliedCheckerboard);
        }

        [Fact]
        public void ResolveWindow_AutoMode_FindsActiveClusterInsteadOfEmpty25Percent()
        {
            var comments = new List<Comment>();
            // Place a dense cluster of 15 unique authors around 700s..704s while 25% (250s) is empty
            for (int i = 0; i < 15; i++)
            {
                comments.Add(new Comment
                {
                    _id = $"m-{i}",
                    content_offset_seconds = 700.0 + i * 0.25,
                    commenter = new Commenter { _id = $"u-{i}", name = $"user{i}", display_name = $"User{i}" },
                    message = new Message { body = $"Hype message {i}" }
                });
            }

            var root = new ChatRoot
            {
                video = new Video { start = 0, end = 1000, length = 1000 },
                comments = comments
            };
            var options = new ChatRenderOptions { Framerate = 30, OutputFile = "preview.png" };
            var request = new ChatPreviewRequest { Position = "auto" };

            var window = PreviewPositionResolver.ResolveWindow(root, options, request);

            Assert.Equal(PreviewPositionKind.Auto, window.ResolvedFromKind);
            Assert.InRange(window.PreviewStartSeconds, 699.5, 704.5);
        }

        [Fact]
        public void ChatPreviewSlicer_SlicesLargeTimelineWithoutMutatingSource()
        {
            var comments = new List<Comment>(1000);
            for (int i = 0; i < 1000; i++)
            {
                comments.Add(new Comment
                {
                    _id = $"c-{i}",
                    content_offset_seconds = i * 10.0,
                    commenter = new Commenter { _id = $"u-{i % 50}", name = $"user{i % 50}", display_name = $"User{i % 50}" },
                    message = new Message { body = $"Message {i}" }
                });
            }

            using var predDoc = JsonDocument.Parse("""{"prediction_id":"p1","title":"Win?","status":"ACTIVE","outcomes":[]}""");
            var events = new List<ChatBroadcastEvent>
            {
                new() { _id = "ev1", content_offset_seconds = 2400, event_type = "prediction", data = predDoc.RootElement.Clone() },
                new() { _id = "ev2", content_offset_seconds = 8000, event_type = "prediction", data = predDoc.RootElement.Clone() }
            };

            var embedded = new EmbeddedData();
            var source = new ChatRoot
            {
                video = new Video { start = 0, end = 10000, length = 10000 },
                comments = comments,
                events = events,
                embeddedData = embedded
            };

            var sliced = ChatPreviewSlicer.SliceForWindow(source, 2500, 2505, backfillCommentCount: 50);

            Assert.True(sliced.comments.Count < 100);
            Assert.Contains(sliced.comments, c => c.content_offset_seconds == 2500);
            Assert.DoesNotContain(sliced.comments, c => c.content_offset_seconds > 2510);
            Assert.Single(sliced.events);
            Assert.Equal("ev1", sliced.events[0]._id);

            // Clearing sliced.embeddedData (as AssetCatalog.LoadAsync does) must never mutate source
            sliced.embeddedData = null;
            Assert.Same(embedded, source.embeddedData);
            Assert.Equal(1000, source.comments.Count);
        }

        [Fact]
        public async Task ChatPreviewRenderer_DummySource_RendersStaticAndDeduplicatedSequence()
        {
            var options = new ChatRenderOptions
            {
                ChatWidth = 360,
                ChatHeight = 480,
                Font = "Inter Embedded",
                FontSize = 18,
                Framerate = 30,
                UpdateRate = 0.2,
                BackgroundColor = new SKColor(0x00, 0x00, 0x00, 0x44),
                MessageColor = SKColors.White,
                ChatBadges = true,
                SubMessages = true,
                Outline = true,
                OutlineSize = 3
            };

            var staticReq = new ChatPreviewRequest
            {
                OutputType = PreviewOutputType.Image,
                Position = "25%",
                CompositeAlphaCheckerboard = true
            };

            var (bitmap, window) = await ChatPreviewRenderer.RenderStaticImageAsync(null, options, staticReq);
            using (bitmap)
            {
                Assert.True(window.IsDummySource);
                Assert.True(window.UsesAlpha);
                Assert.True(window.AppliedCheckerboard);
                Assert.Equal(360, bitmap.Width);
                Assert.Equal(480, bitmap.Height);
                // Checkerboard + semi-transparent chat background produces opaque composited output pixels
                Assert.Equal(255, bitmap.GetPixel(0, 0).Alpha);
            }

            var seqReq = new ChatPreviewRequest
            {
                OutputType = PreviewOutputType.Video,
                Position = "25%",
                DurationSeconds = 5.0
            };

            using var seq = await ChatPreviewRenderer.RenderSequenceAsync(null, options, seqReq, maxPlaybackFps: 15);
            Assert.True(seq.TotalFrameCount >= 70);
            Assert.True(seq.KeyFrames.Count >= 2);
            Assert.True(seq.KeyFrames.Count < seq.TotalFrameCount); // deduplicated!
            Assert.NotNull(seq.GetBitmapForElapsedSeconds(2.5, out _));
        }
    }
}
