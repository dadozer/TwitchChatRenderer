using CommandLine;
using TwitchDownloaderCLI.Modes;
using TwitchDownloaderCLI.Modes.Arguments;
using TwitchDownloaderCLI.Tools;
using TwitchDownloaderCore.Options;

namespace TwitchDownloaderCLI.Tests.ModelTests
{
    public class ChatPreviewCliTests
    {
        [Fact]
        public void PreParseArgs_PreservesChatPreviewVerb()
        {
            var args = PreParseArgs.Parse(["chatpreview", "-o", "out.png", "--at", "25%"], "ChatRenderCLI.exe");

            Assert.Equal("chatpreview", args[0]);
            Assert.Contains("--at", args);
        }

        [Fact]
        public void CommandLineParser_ParsesChatPreviewArgsWithSharedRenderOptions()
        {
            var rawArgs = new[]
            {
                "chatpreview",
                "-i", "chat.json",
                "-o", "preview.webm",
                "--at", "12m30s",
                "--duration", "5s",
                "--type", "video",
                "--chat-width", "640",
                "--chat-height", "1008",
                "--background-color", "#33000000",
                "--prediction-mode", "StickyTop",
                "--raw-alpha"
            };

            var preParsed = PreParseArgs.Parse(rawArgs, "ChatRenderCLI.exe");
            var parser = new Parser(cfg =>
            {
                cfg.CaseInsensitiveEnumValues = true;
                cfg.HelpWriter = null;
            });

            var result = parser.ParseArguments<ChatRenderArgs, ChatPreviewArgs, FfmpegArgs, CacheArgs>(preParsed);
            var parsed = Assert.IsType<Parsed<object>>(result);
            var previewArgs = Assert.IsType<ChatPreviewArgs>(parsed.Value);

            Assert.Equal("chat.json", previewArgs.InputFile);
            Assert.Equal("preview.webm", previewArgs.OutputFile);
            Assert.Equal("12m30s", previewArgs.At);
            Assert.Equal("5s", previewArgs.Duration);
            Assert.Equal("video", previewArgs.PreviewType);
            Assert.Equal(640, previewArgs.ChatWidth);
            Assert.Equal(1008, previewArgs.ChatHeight);
            Assert.Equal("#33000000", previewArgs.BackgroundColor);
            Assert.Equal("StickyTop", previewArgs.PredictionMode);
            Assert.True(previewArgs.RawAlpha);
        }

        [Fact]
        public void CommandLineParser_AllowsOmittingInputForDummyChatPreview()
        {
            var preParsed = PreParseArgs.Parse(["chatpreview", "-o", "sample.png"], "ChatRenderCLI.exe");
            var parser = new Parser(cfg =>
            {
                cfg.CaseInsensitiveEnumValues = true;
                cfg.HelpWriter = null;
            });

            var result = parser.ParseArguments<ChatRenderArgs, ChatPreviewArgs, FfmpegArgs, CacheArgs>(preParsed);
            var parsed = Assert.IsType<Parsed<object>>(result);
            var previewArgs = Assert.IsType<ChatPreviewArgs>(parsed.Value);

            Assert.True(string.IsNullOrEmpty(previewArgs.InputFile));
            Assert.Equal("sample.png", previewArgs.OutputFile);
            Assert.Equal("25%", previewArgs.At);
            Assert.Equal("5s", previewArgs.Duration);
            Assert.Equal("auto", previewArgs.PreviewType);
        }

        [Theory]
        [InlineData("auto", PreviewOutputType.Auto)]
        [InlineData("image", PreviewOutputType.Image)]
        [InlineData("static", PreviewOutputType.Image)]
        [InlineData("png", PreviewOutputType.Image)]
        [InlineData("video", PreviewOutputType.Video)]
        [InlineData("clip", PreviewOutputType.Video)]
        public void ParsePreviewOutputType_ParsesValidValues(string input, PreviewOutputType expected)
        {
            Assert.Equal(expected, PreviewChat.ParsePreviewOutputType(input));
        }

        [Fact]
        public void ParsePreviewOutputType_ThrowsOnInvalidValue()
        {
            Assert.Throws<NotSupportedException>(() => PreviewChat.ParsePreviewOutputType("audio"));
        }
    }
}
