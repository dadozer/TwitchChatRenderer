using TwitchDownloaderCLI.Models;
using TwitchDownloaderCLI.Tools;

namespace TwitchDownloaderCLI.Tests.ModelTests
{
    public class ProgressFormatTests
    {
        [Theory]
        [InlineData(null, ProgressOutputFormat.Default)]
        [InlineData("", ProgressOutputFormat.Default)]
        [InlineData("default", ProgressOutputFormat.Default)]
        [InlineData("STATUS", ProgressOutputFormat.Default)]
        [InlineData("ffmpeg", ProgressOutputFormat.Ffmpeg)]
        [InlineData("ffmpeg-stderr", ProgressOutputFormat.Ffmpeg)]
        [InlineData("stderr", ProgressOutputFormat.Ffmpeg)]
        [InlineData("ffmpeg-stdout", ProgressOutputFormat.FfmpegStdout)]
        [InlineData("ffmpeg-progress", ProgressOutputFormat.FfmpegProgress)]
        [InlineData("pipe", ProgressOutputFormat.FfmpegProgress)]
        [InlineData("keyvalue", ProgressOutputFormat.FfmpegProgress)]
        [InlineData("kv", ProgressOutputFormat.FfmpegProgress)]
        public void ParseProgressFormat_ParsesValidValues(string input, ProgressOutputFormat expected)
        {
            Assert.Equal(expected, CliTaskProgress.ParseProgressFormat(input));
        }

        [Fact]
        public void ParseProgressFormat_ThrowsOnInvalidValue()
        {
            Assert.Throws<NotSupportedException>(() => CliTaskProgress.ParseProgressFormat("json"));
        }
    }
}
