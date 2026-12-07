#nullable enable
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace TwitchDownloaderCore.Services
{
    public enum FfmpegArchiveFormat
    {
        Zip,
        TarXz
    }

    public sealed record FfmpegDownloadSource(
        string Name,
        string Url,
        FfmpegArchiveFormat ArchiveFormat);

    /// <summary>
    /// Downloads up-to-date official FFmpeg release builds (with full hardware acceleration hooks such as
    /// NVENC, AMF, QSV, D3D11VA/D3D12VA, VAAPI, Vulkan, and VideoToolbox) across Windows, Linux, and macOS.
    /// </summary>
    public static class FfmpegDownloaderService
    {
        private static readonly HttpClient HttpClient = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient
            {
                Timeout = TimeSpan.FromMinutes(10)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("TwitchDownloader/1.56");
            return client;
        }

        public static OSPlatform GetCurrentPlatform()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return OSPlatform.Windows;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return OSPlatform.OSX;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return OSPlatform.Linux;
            return OSPlatform.Create(RuntimeInformation.OSDescription);
        }

        public static IReadOnlyList<FfmpegDownloadSource> GetDownloadSources(OSPlatform platform, Architecture architecture)
        {
            if (platform == OSPlatform.Windows)
            {
                return architecture switch
                {
                    Architecture.X64 =>
                    [
                        new FfmpegDownloadSource(
                            "gyan.dev release essentials (win64)",
                            "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip",
                            FfmpegArchiveFormat.Zip),
                        new FfmpegDownloadSource(
                            "BtbN FFmpeg-Builds GPL (win64)",
                            "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip",
                            FfmpegArchiveFormat.Zip)
                    ],
                    Architecture.Arm64 =>
                    [
                        new FfmpegDownloadSource(
                            "BtbN FFmpeg-Builds GPL (winarm64)",
                            "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-winarm64-gpl.zip",
                            FfmpegArchiveFormat.Zip),
                        new FfmpegDownloadSource(
                            "gyan.dev release essentials (win64 emulation)",
                            "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip",
                            FfmpegArchiveFormat.Zip)
                    ],
                    _ => []
                };
            }

            if (platform == OSPlatform.Linux)
            {
                return architecture switch
                {
                    Architecture.X64 =>
                    [
                        new FfmpegDownloadSource(
                            "BtbN FFmpeg-Builds GPL (linux64)",
                            "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-linux64-gpl.tar.xz",
                            FfmpegArchiveFormat.TarXz),
                        new FfmpegDownloadSource(
                            "martin-riedl.de release (linux64)",
                            "https://ffmpeg.martin-riedl.de/redirect/latest/linux/amd64/release/ffmpeg.zip",
                            FfmpegArchiveFormat.Zip)
                    ],
                    Architecture.Arm64 =>
                    [
                        new FfmpegDownloadSource(
                            "BtbN FFmpeg-Builds GPL (linuxarm64)",
                            "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-linuxarm64-gpl.tar.xz",
                            FfmpegArchiveFormat.TarXz),
                        new FfmpegDownloadSource(
                            "martin-riedl.de release (linuxarm64)",
                            "https://ffmpeg.martin-riedl.de/redirect/latest/linux/arm64/release/ffmpeg.zip",
                            FfmpegArchiveFormat.Zip)
                    ],
                    _ => []
                };
            }

            if (platform == OSPlatform.OSX)
            {
                return architecture switch
                {
                    Architecture.Arm64 =>
                    [
                        new FfmpegDownloadSource(
                            "martin-riedl.de release (macOS arm64)",
                            "https://ffmpeg.martin-riedl.de/redirect/latest/macos/arm64/release/ffmpeg.zip",
                            FfmpegArchiveFormat.Zip)
                    ],
                    Architecture.X64 =>
                    [
                        new FfmpegDownloadSource(
                            "martin-riedl.de release (macOS x64)",
                            "https://ffmpeg.martin-riedl.de/redirect/latest/macos/amd64/release/ffmpeg.zip",
                            FfmpegArchiveFormat.Zip),
                        new FfmpegDownloadSource(
                            "evermeet.cx release (macOS x64)",
                            "https://evermeet.cx/ffmpeg/getrelease/zip",
                            FfmpegArchiveFormat.Zip)
                    ],
                    _ => []
                };
            }

            return [];
        }

        public static async Task<FfmpegDownloadSource> DownloadLatestAsync(
            string destinationDirectory,
            IProgress<double>? progress = null,
            Action<string>? log = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(destinationDirectory))
            {
                destinationDirectory = Environment.CurrentDirectory;
            }

            Directory.CreateDirectory(destinationDirectory);

            var platform = GetCurrentPlatform();
            var architecture = RuntimeInformation.OSArchitecture;
            var sources = GetDownloadSources(platform, architecture);
            if (sources.Count == 0)
            {
                throw new PlatformNotSupportedException($"No modern FFmpeg download source is configured for {platform} ({architecture}).");
            }

            var errors = new List<Exception>(sources.Count);
            bool isWindows = platform == OSPlatform.Windows;

            foreach (var source in sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                log?.Invoke($"Attempting to download FFmpeg from {source.Name} ({source.Url})...");

                string archiveExt = source.ArchiveFormat == FfmpegArchiveFormat.TarXz ? ".tar.xz" : ".zip";
                string tempArchivePath = Path.Combine(destinationDirectory, $".ffmpeg_download_{Guid.NewGuid():N}{archiveExt}");

                try
                {
                    await DownloadFileAsync(source.Url, tempArchivePath, progress, cancellationToken).ConfigureAwait(false);

                    if (source.ArchiveFormat == FfmpegArchiveFormat.Zip)
                    {
                        ExtractBinariesFromZip(tempArchivePath, destinationDirectory, isWindows, cancellationToken);
                    }
                    else
                    {
                        await ExtractBinariesFromTarXzAsync(tempArchivePath, destinationDirectory, cancellationToken).ConfigureAwait(false);
                    }

                    if (!OperatingSystem.IsWindows())
                    {
                        EnsureUnixExecutable(Path.Combine(destinationDirectory, "ffmpeg"), log);
                        EnsureUnixExecutable(Path.Combine(destinationDirectory, "ffprobe"), log);
                    }

                    progress?.Report(100.0);
                    return source;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    log?.Invoke($"Download from {source.Name} failed: {ex.Message}");
                    errors.Add(ex);
                }
                finally
                {
                    TryDeleteFile(tempArchivePath);
                }
            }

            throw new AggregateException("All modern FFmpeg download sources failed.", errors);
        }

        private static async Task DownloadFileAsync(
            string url,
            string destinationPath,
            IProgress<double>? progress,
            CancellationToken cancellationToken)
        {
            using var response = await HttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            long? totalBytes = response.Content.Headers.ContentLength;
            await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            byte[] buffer = new byte[81920];
            long totalRead = 0;
            int lastReportedInt = -1;

            int bytesRead;
            while ((bytesRead = await contentStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                totalRead += bytesRead;

                if (progress is not null && totalBytes is > 0)
                {
                    // Reserve 95..100% for extraction and atomic placement
                    double percent = Math.Min(95.0, totalRead * 95.0 / totalBytes.Value);
                    int percentInt = (int)percent;
                    if (percentInt > lastReportedInt)
                    {
                        lastReportedInt = percentInt;
                        progress.Report(percent);
                    }
                }
            }

            await fileStream.FlushAsync(cancellationToken).ConfigureAwait(false);

            if (totalRead == 0)
            {
                throw new InvalidDataException("Downloaded FFmpeg archive was empty.");
            }
        }

        internal static void ExtractBinariesFromZip(
            string zipPath,
            string destinationDirectory,
            bool isWindows,
            CancellationToken cancellationToken = default)
        {
            string ffmpegName = isWindows ? "ffmpeg.exe" : "ffmpeg";
            string ffprobeName = isWindows ? "ffprobe.exe" : "ffprobe";
            bool extractedFfmpeg = false;

            using var archive = ZipFile.OpenRead(zipPath);
            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                bool isFfmpeg = entry.Name.Equals(ffmpegName, StringComparison.OrdinalIgnoreCase);
                bool isFfprobe = entry.Name.Equals(ffprobeName, StringComparison.OrdinalIgnoreCase);
                if (!isFfmpeg && !isFfprobe)
                {
                    continue;
                }

                string targetFileName = isFfmpeg ? ffmpegName : ffprobeName;
                string tempExtractPath = Path.Combine(destinationDirectory, $".{targetFileName}.{Guid.NewGuid():N}.tmp");
                string finalPath = Path.Combine(destinationDirectory, targetFileName);

                try
                {
                    using (var entryStream = entry.Open())
                    using (var outStream = new FileStream(tempExtractPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
                    {
                        entryStream.CopyTo(outStream);
                        outStream.Flush();
                    }

                    if (new FileInfo(tempExtractPath).Length == 0)
                    {
                        throw new InvalidDataException($"Extracted '{targetFileName}' was empty.");
                    }

                    File.Move(tempExtractPath, finalPath, overwrite: true);
                    if (isFfmpeg)
                    {
                        extractedFfmpeg = true;
                    }
                }
                catch
                {
                    TryDeleteFile(tempExtractPath);
                    if (isFfmpeg)
                    {
                        throw;
                    }
                }
            }

            if (!extractedFfmpeg)
            {
                throw new InvalidDataException($"Archive did not contain '{ffmpegName}'.");
            }
        }

        private static async Task ExtractBinariesFromTarXzAsync(
            string archivePath,
            string destinationDirectory,
            CancellationToken cancellationToken)
        {
            string tempExtractDir = Path.Combine(destinationDirectory, $".ffmpeg_extract_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempExtractDir);

            try
            {
                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "tar",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };
                process.StartInfo.ArgumentList.Add("-xJf");
                process.StartInfo.ArgumentList.Add(archivePath);
                process.StartInfo.ArgumentList.Add("-C");
                process.StartInfo.ArgumentList.Add(tempExtractDir);

                process.Start();
                string stderr = await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

                if (process.ExitCode != 0)
                {
                    throw new InvalidOperationException($"tar extraction failed with exit code {process.ExitCode}: {stderr.Trim()}");
                }

                string? ffmpegExtracted = FindExtractedBinary(tempExtractDir, "ffmpeg");
                if (ffmpegExtracted is null || new FileInfo(ffmpegExtracted).Length == 0)
                {
                    throw new InvalidDataException("Archive did not contain a valid 'ffmpeg' executable.");
                }

                File.Move(ffmpegExtracted, Path.Combine(destinationDirectory, "ffmpeg"), overwrite: true);

                string? ffprobeExtracted = FindExtractedBinary(tempExtractDir, "ffprobe");
                if (ffprobeExtracted is not null && new FileInfo(ffprobeExtracted).Length > 0)
                {
                    File.Move(ffprobeExtracted, Path.Combine(destinationDirectory, "ffprobe"), overwrite: true);
                }
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempExtractDir))
                    {
                        Directory.Delete(tempExtractDir, recursive: true);
                    }
                }
                catch { /* ignore cleanup failure */ }
            }
        }

        private static string? FindExtractedBinary(string rootDir, string fileName)
        {
            foreach (var file in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(file).Equals(fileName, StringComparison.OrdinalIgnoreCase))
                {
                    return file;
                }
            }
            return null;
        }

        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        private static void EnsureUnixExecutable(string path, Action<string>? log)
        {
            if (!File.Exists(path))
            {
                return;
            }

            try
            {
                TwitchHelper.Set777UnixFilePermissions(new FileInfo(path));
            }
            catch (Exception ex)
            {
                log?.Invoke($"Could not update Unix permissions for {path}: {ex.Message}");
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch { /* ignore cleanup failure */ }
        }
    }
}
