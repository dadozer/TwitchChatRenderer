using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using TwitchDownloaderCLI.Modes.Arguments;
using TwitchDownloaderCLI.Tools;
using TwitchDownloaderCore;
using TwitchDownloaderCore.Interfaces;
using TwitchDownloaderCore.Services;
using Xabe.FFmpeg;
using Xabe.FFmpeg.Downloader;

namespace TwitchDownloaderCLI.Modes
{
    internal static class FfmpegHandler
    {
        public static readonly string FfmpegExecutableName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "ffmpeg.exe" : "ffmpeg";

        public static void ParseArgs(FfmpegArgs args)
        {
            using var progress = new CliTaskProgress(args.LogLevel);

            if (args.DownloadFfmpeg)
            {
                DownloadFfmpeg(progress);
            }
        }

        private static void DownloadFfmpeg(ITaskProgress progress)
        {
            if (File.Exists(FfmpegExecutableName))
            {
                progress.LogInfo("FFmpeg was already found in the current working directory.");
                return;
            }

            try
            {
                using var progressHandler = new FfmpegProgressHandler(progress);
                var source = FfmpegDownloaderService.DownloadLatestAsync(
                    Environment.CurrentDirectory,
                    progressHandler,
                    msg => progress.LogVerbose(msg)).GetAwaiter().GetResult();
                progress.LogInfo($"Downloaded FFmpeg from {source.Name}.");
            }
            catch (Exception ex)
            {
                progress.LogWarning($"Unable to download modern FFmpeg build ({ex.Message}). Falling back to ffbinaries...");
                using var fallbackProgressHandler = new FfmpegProgressHandler(progress);
                FFmpegDownloader.GetLatestVersion(FFmpegVersion.Official, fallbackProgressHandler).GetAwaiter().GetResult();
            }

            if (OperatingSystem.IsWindows())
            {
                return;
            }

            try
            {
                TwitchHelper.Set777UnixFilePermissions(new FileInfo(FfmpegExecutableName));
                if (File.Exists("ffprobe"))
                {
                    TwitchHelper.Set777UnixFilePermissions(new FileInfo("ffprobe"));
                }
            }
            catch
            {
                var chmodCommand = RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "chmod +x ffmpeg" : "sudo chmod +x ffmpeg";
                progress.LogError($"Unable to automatically update FFmpeg file permissions. Please run \"{chmodCommand}\" to allow FFmpeg to be executed.");
            }
        }

        public static void DetectFfmpeg(string ffmpegPath, ITaskLogger logger)
        {
            if (File.Exists(ffmpegPath) || File.Exists(FfmpegExecutableName) || PathUtils.ExistsOnPATH(FfmpegExecutableName))
            {
                return;
            }

            var processFileName = Path.GetFileName(Environment.ProcessPath);
            logger.LogError($"Unable to find FFmpeg, exiting. You can download FFmpeg automatically with the command \"{processFileName} ffmpeg -d\"");
            Environment.Exit(1);
        }

        private sealed class FfmpegProgressHandler : IProgress<double>, IProgress<ProgressInfo>, IDisposable
        {
            private int _lastPercent = -1;
            private readonly ConcurrentQueue<int> _percentQueue = new();
            private readonly Timer _timer;

            // This may seem overly complicated, but it removes the expensive console writes from the thread that is downloading FFmpeg
            public FfmpegProgressHandler(ITaskProgress progress)
            {
                progress.SetTemplateStatus("Downloading FFmpeg {0}%", 0);
                _timer = new Timer(_ =>
                {
                    if (_percentQueue.IsEmpty) return;

                    progress.ReportProgress(_percentQueue.Max());
                }, null, 0, 100);
            }

            public void Report(double value)
            {
                var percent = Math.Clamp((int)value, 0, 100);
                if (percent > _lastPercent)
                {
                    _lastPercent = percent;
                    _percentQueue.Enqueue(percent);
                }
            }

            public void Report(ProgressInfo value)
            {
                if (value.TotalBytes <= 0) return;

                var percent = Math.Clamp((int)(value.DownloadedBytes / (double)value.TotalBytes * 100), 0, 100);
                if (percent > _lastPercent)
                {
                    _lastPercent = percent;
                    _percentQueue.Enqueue(percent);
                }
            }

            public void Dispose()
            {
                _timer?.Dispose();
                _percentQueue.Clear();
            }
        }
    }
}