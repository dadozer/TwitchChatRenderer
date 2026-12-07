using SkiaSharp;
using TwitchDownloaderCore.Chat;
using TwitchDownloaderCore.Chat.Timeline;
using TwitchDownloaderCore.Options;
using TwitchDownloaderCore.Rendering;
using TwitchDownloaderCore.TwitchObjects;

namespace TwitchDownloaderCore.Tests.ModelTests
{
    public class ZeroWidthEmoteLayoutTests
    {
        private static TwitchEmote CreateEmote(string id, string name, int width, int height, bool isZeroWidth = false, EmoteProvider provider = EmoteProvider.ThirdParty)
        {
            using var bmp = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(new SKColor(0xFF8844FF));
                canvas.Flush();
            }

            using var encoded = bmp.Encode(SKEncodedImageFormat.Png, 100);
            return new TwitchEmote(encoded.ToArray(), null, provider, 1, id, name, isZeroWidth);
        }

        private static ChatRenderOptions CreateOptions(int chatWidth = 500)
        {
            return new ChatRenderOptions
            {
                ChatWidth = chatWidth,
                ChatHeight = 600,
                Font = "Inter Embedded",
                FontSize = 18,
                Outline = false,
                Timestamp = false,
                ChatBadges = false,
                RenderUserAvatars = false,
                EmojiVendor = EmojiVendor.None,
                Offline = true
            };
        }

        private static TimelineMessage CreateMessage(params TimelineFragment[] fragments)
        {
            string body = string.Concat(fragments.Select(static f => f.Text));
            return new TimelineMessage(
                Id: "zw-test",
                CreatedAt: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                AppearSeconds: 1.0,
                ModeratedAtSeconds: null,
                IsSynthetic: false,
                Author: new TimelineAuthor("1", "tester", "Tester", "#FFFFFF", null, []),
                Content: new TimelineMessageContent(body, fragments, 0, 0),
                Notice: TimelineNoticeInfo.Regular);
        }

        private static int MeasureMessageStartX(ChatRenderOptions options, TextLayoutEngine layout)
        {
            var ctx = layout.GetWorkerContext();
            float usernameWidth = ctx.NameFont.MeasureText("Tester:");
            return options.SidePadding + (int)Math.Floor(usernameWidth + options.WordSpacing);
        }

        [Fact]
        public void ZeroWidthAtBeginningOfMessage_RendersStandaloneAfterUsername_AndAdvancesCursor()
        {
            var options = CreateOptions();
            using var layout = new TextLayoutEngine(options);
            using var assets = new AssetCatalog(options, Path.GetTempPath(), layout.BaseOutlinePaint);
            assets.ThirdPartyEmotes["SantaHat"] = CreateEmote("zw1", "SantaHat", 32, 28, isZeroWidth: true);
            assets.ThirdPartyEmotes["Base"] = CreateEmote("b1", "Base", 28, 28, isZeroWidth: false);

            var renderer = new MessageSectionRenderer(options, assets, layout);
            var message = CreateMessage(new TimelineFragment("SantaHat Base", null));
            var section = renderer.RenderMessage(message, 0, layout.GetWorkerContext());

            Assert.NotNull(section);
            try
            {
                Assert.Equal(2, section.Emotes.Count);
                int expectedStartX = MeasureMessageStartX(options, layout);

                var hat = section.Emotes[0];
                var baseEmote = section.Emotes[1];

                Assert.Equal("SantaHat", hat.Emote.Name);
                Assert.Equal(expectedStartX, hat.DrawPoint.X);
                Assert.Equal("Base", baseEmote.Emote.Name);
                Assert.Equal(expectedStartX + 32 + options.EmoteSpacing, baseEmote.DrawPoint.X);
            }
            finally
            {
                section.Release(assets.SectionImageCache);
            }
        }

        [Fact]
        public void ZeroWidthAfterPlainText_RendersStandaloneInsteadOfOverlayingText()
        {
            var options = CreateOptions();
            using var layout = new TextLayoutEngine(options);
            using var assets = new AssetCatalog(options, Path.GetTempPath(), layout.BaseOutlinePaint);
            assets.ThirdPartyEmotes["SantaHat"] = CreateEmote("zw1", "SantaHat", 32, 28, isZeroWidth: true);

            var renderer = new MessageSectionRenderer(options, assets, layout);
            var ctx = layout.GetWorkerContext();
            int startX = MeasureMessageStartX(options, layout);
            int wordAdvance = (int)Math.Floor(ctx.MessageFont.MeasureText("hello") + options.WordSpacing);

            var message = CreateMessage(new TimelineFragment("hello SantaHat", null));
            var section = renderer.RenderMessage(message, 0, ctx);

            Assert.NotNull(section);
            try
            {
                Assert.Single(section.Emotes);
                Assert.Equal(startX + wordAdvance, section.Emotes[0].DrawPoint.X);
            }
            finally
            {
                section.Release(assets.SectionImageCache);
            }
        }

        [Fact]
        public void NarrowerZeroWidthEmote_CentersHorizontallyOnBaseEmote()
        {
            var options = CreateOptions();
            using var layout = new TextLayoutEngine(options);
            using var assets = new AssetCatalog(options, Path.GetTempPath(), layout.BaseOutlinePaint);
            assets.ThirdPartyEmotes["WideBase"] = CreateEmote("b1", "WideBase", 80, 28, isZeroWidth: false);
            assets.ThirdPartyEmotes["SmallHat"] = CreateEmote("zw1", "SmallHat", 32, 28, isZeroWidth: true);
            assets.ThirdPartyEmotes["Next"] = CreateEmote("b2", "Next", 28, 28, isZeroWidth: false);

            var renderer = new MessageSectionRenderer(options, assets, layout);
            var message = CreateMessage(new TimelineFragment("WideBase SmallHat Next", null));
            var section = renderer.RenderMessage(message, 0, layout.GetWorkerContext());

            Assert.NotNull(section);
            try
            {
                Assert.Equal(3, section.Emotes.Count);
                int startX = MeasureMessageStartX(options, layout);

                Assert.Equal(startX, section.Emotes[0].DrawPoint.X);
                Assert.Equal(startX + (80 - 32) / 2, section.Emotes[1].DrawPoint.X);
                Assert.Equal(startX + 80 + options.EmoteSpacing, section.Emotes[2].DrawPoint.X);
            }
            finally
            {
                section.Release(assets.SectionImageCache);
            }
        }

        [Fact]
        public void WiderZeroWidthEmote_ExpandsStack_RecentersBase_AndPreventsLeftAndRightOverlap()
        {
            var options = CreateOptions();
            using var layout = new TextLayoutEngine(options);
            using var assets = new AssetCatalog(options, Path.GetTempPath(), layout.BaseOutlinePaint);
            assets.ThirdPartyEmotes["SmallBase"] = CreateEmote("b1", "SmallBase", 32, 28, isZeroWidth: false);
            assets.ThirdPartyEmotes["WideOverlay"] = CreateEmote("zw1", "WideOverlay", 96, 28, isZeroWidth: true);
            assets.ThirdPartyEmotes["After"] = CreateEmote("b2", "After", 28, 28, isZeroWidth: false);

            var renderer = new MessageSectionRenderer(options, assets, layout);
            var message = CreateMessage(new TimelineFragment("SmallBase WideOverlay After", null));
            var section = renderer.RenderMessage(message, 0, layout.GetWorkerContext());

            Assert.NotNull(section);
            try
            {
                Assert.Equal(3, section.Emotes.Count);
                int startX = MeasureMessageStartX(options, layout);

                var basePos = section.Emotes[0];
                var overlayPos = section.Emotes[1];
                var afterPos = section.Emotes[2];

                // Overlay starts cleanly at startX (never overlapping the username to the left)
                Assert.Equal(startX, overlayPos.DrawPoint.X);
                // Base emote is centered horizontally inside the 96px wide overlay
                Assert.Equal(startX + (96 - 32) / 2, basePos.DrawPoint.X);
                // Subsequent emote starts cleanly after the full 96px stack width
                Assert.Equal(startX + 96 + options.EmoteSpacing, afterPos.DrawPoint.X);
            }
            finally
            {
                section.Release(assets.SectionImageCache);
            }
        }

        [Fact]
        public void ChainedZeroWidthEmotes_StayConcentricAcrossMultipleExpansions_IncludingLeadingZeroWidth()
        {
            var options = CreateOptions();
            using var layout = new TextLayoutEngine(options);
            using var assets = new AssetCatalog(options, Path.GetTempPath(), layout.BaseOutlinePaint);
            assets.ThirdPartyEmotes["ZwFirst"] = CreateEmote("zw0", "ZwFirst", 24, 28, isZeroWidth: true);
            assets.ThirdPartyEmotes["ZwMed"] = CreateEmote("zw1", "ZwMed", 48, 28, isZeroWidth: true);
            assets.ThirdPartyEmotes["ZwWide"] = CreateEmote("zw2", "ZwWide", 96, 28, isZeroWidth: true);
            assets.ThirdPartyEmotes["ZwTiny"] = CreateEmote("zw3", "ZwTiny", 16, 28, isZeroWidth: true);

            var renderer = new MessageSectionRenderer(options, assets, layout);
            var message = CreateMessage(new TimelineFragment("ZwFirst ZwMed ZwWide ZwTiny", null));
            var section = renderer.RenderMessage(message, 0, layout.GetWorkerContext());

            Assert.NotNull(section);
            try
            {
                Assert.Equal(4, section.Emotes.Count);
                int startX = MeasureMessageStartX(options, layout);

                Assert.Equal(startX + (96 - 24) / 2, section.Emotes[0].DrawPoint.X);
                Assert.Equal(startX + (96 - 48) / 2, section.Emotes[1].DrawPoint.X);
                Assert.Equal(startX, section.Emotes[2].DrawPoint.X);
                Assert.Equal(startX + (96 - 16) / 2, section.Emotes[3].DrawPoint.X);
            }
            finally
            {
                section.Release(assets.SectionImageCache);
            }
        }

        [Fact]
        public void WiderZeroWidthEmote_WrapsEntireStackToNextLine_WhenExpansionOverflowsLineWidth()
        {
            var options = CreateOptions(chatWidth: 220);
            using var layout = new TextLayoutEngine(options);
            using var assets = new AssetCatalog(options, Path.GetTempPath(), layout.BaseOutlinePaint);
            assets.ThirdPartyEmotes["SmallBase"] = CreateEmote("b1", "SmallBase", 28, 28, isZeroWidth: false);
            assets.ThirdPartyEmotes["WideOverlay"] = CreateEmote("zw1", "WideOverlay", 160, 28, isZeroWidth: true);

            var renderer = new MessageSectionRenderer(options, assets, layout);
            int startX = MeasureMessageStartX(options, layout);
            int maxLineRight = options.ChatWidth - options.SidePadding * 2;

            // Sanity check: base alone fits on line 0, but expanding to 160px overflows line 0
            Assert.True(startX + 28 <= maxLineRight);
            Assert.True(startX + 160 > maxLineRight);

            var message = CreateMessage(new TimelineFragment("SmallBase WideOverlay", null));
            var section = renderer.RenderMessage(message, 0, layout.GetWorkerContext());

            Assert.NotNull(section);
            try
            {
                Assert.Equal(2, section.Emotes.Count);
                Assert.Equal(options.SectionHeight * 2, section.Image.Info.Height);

                var basePos = section.Emotes[0];
                var overlayPos = section.Emotes[1];

                // Both emotes wrapped together to line 1 (Y >= SectionHeight)
                Assert.Equal(basePos.DrawPoint.Y, overlayPos.DrawPoint.Y);
                Assert.True(basePos.DrawPoint.Y >= options.SectionHeight);

                // Overlay starts at SidePadding on the wrapped line and base is centered within it
                Assert.Equal(options.SidePadding, overlayPos.DrawPoint.X);
                Assert.Equal(options.SidePadding + (160 - 28) / 2, basePos.DrawPoint.X);
            }
            finally
            {
                section.Release(assets.SectionImageCache);
            }
        }

        [Fact]
        public void FirstPartyBaseEmote_FollowedByWiderThirdPartyZeroWidth_RecentersFirstPartyEmote()
        {
            var options = CreateOptions();
            using var layout = new TextLayoutEngine(options);
            using var assets = new AssetCatalog(options, Path.GetTempPath(), layout.BaseOutlinePaint);
            assets.FirstPartyEmotes["25"] = CreateEmote("25", "Kappa", 28, 28, isZeroWidth: false, provider: EmoteProvider.FirstParty);
            assets.ThirdPartyEmotes["WideAura"] = CreateEmote("zw1", "WideAura", 84, 28, isZeroWidth: true);

            var renderer = new MessageSectionRenderer(options, assets, layout);
            var message = CreateMessage(
                new TimelineFragment("Kappa", "25"),
                new TimelineFragment(" WideAura", null));
            var section = renderer.RenderMessage(message, 0, layout.GetWorkerContext());

            Assert.NotNull(section);
            try
            {
                Assert.Equal(2, section.Emotes.Count);
                int startX = MeasureMessageStartX(options, layout);

                Assert.Equal(startX + (84 - 28) / 2, section.Emotes[0].DrawPoint.X);
                Assert.Equal(startX, section.Emotes[1].DrawPoint.X);
            }
            finally
            {
                section.Release(assets.SectionImageCache);
            }
        }
    }
}
