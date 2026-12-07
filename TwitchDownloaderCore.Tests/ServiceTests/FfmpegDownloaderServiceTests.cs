using System.IO.Compression;
using System.Runtime.InteropServices;
using TwitchDownloaderCore.Services;

namespace TwitchDownloaderCore.Tests.ServiceTests
{
    public class FfmpegDownloaderServiceTests
    {
        [Fact]
        public void GetDownloadSources_ReturnsModernHardwareCapableSourcesPerPlatform()
        {
            var win64 = FfmpegDownloaderService.GetDownloadSources(OSPlatform.Windows, Architecture.X64);
            Assert.True(win64.Count >= 2);
            Assert.Contains("gyan.dev", win64[0].Url, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(FfmpegArchiveFormat.Zip, win64[0].ArchiveFormat);
            Assert.Contains("BtbN/FFmpeg-Builds", win64[1].Url, StringComparison.OrdinalIgnoreCase);

            var winArm64 = FfmpegDownloaderService.GetDownloadSources(OSPlatform.Windows, Architecture.Arm64);
            Assert.True(winArm64.Count >= 2);
            Assert.Contains("winarm64-gpl.zip", winArm64[0].Url, StringComparison.OrdinalIgnoreCase);

            var linux64 = FfmpegDownloaderService.GetDownloadSources(OSPlatform.Linux, Architecture.X64);
            Assert.True(linux64.Count >= 2);
            Assert.Contains("linux64-gpl.tar.xz", linux64[0].Url, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(FfmpegArchiveFormat.TarXz, linux64[0].ArchiveFormat);
            Assert.Equal(FfmpegArchiveFormat.Zip, linux64[1].ArchiveFormat);

            var macArm64 = FfmpegDownloaderService.GetDownloadSources(OSPlatform.OSX, Architecture.Arm64);
            Assert.Single(macArm64);
            Assert.Contains("macos/arm64/release/ffmpeg.zip", macArm64[0].Url, StringComparison.OrdinalIgnoreCase);

            var unsupported = FfmpegDownloaderService.GetDownloadSources(OSPlatform.Linux, Architecture.Arm);
            Assert.Empty(unsupported);
        }

        [Fact]
        public void ExtractBinariesFromZip_ExtractsNestedFfmpegAndFfprobeAndOverwritesExisting()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "FfmpegDownloaderTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                string zipPath = Path.Combine(tempDir, "ffmpeg-release-essentials.zip");
                byte[] expectedFfmpeg = [0x4D, 0x5A, 0x90, 0x00, 0x01, 0x02, 0x03, 0x04];
                byte[] expectedFfprobe = [0x4D, 0x5A, 0x90, 0x00, 0x05, 0x06, 0x07, 0x08];

                using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    var readme = archive.CreateEntry("ffmpeg-9.0.2-essentials_build/README.txt");
                    using (var s = readme.Open())
                    {
                        s.Write("readme"u8);
                    }

                    var ffmpegEntry = archive.CreateEntry("ffmpeg-9.0.2-essentials_build/bin/ffmpeg.exe");
                    using (var s = ffmpegEntry.Open())
                    {
                        s.Write(expectedFfmpeg);
                    }

                    var ffprobeEntry = archive.CreateEntry("ffmpeg-9.0.2-essentials_build/bin/ffprobe.exe");
                    using (var s = ffprobeEntry.Open())
                    {
                        s.Write(expectedFfprobe);
                    }
                }

                string outDir = Path.Combine(tempDir, "out");
                Directory.CreateDirectory(outDir);
                File.WriteAllBytes(Path.Combine(outDir, "ffmpeg.exe"), [0x00]);

                FfmpegDownloaderService.ExtractBinariesFromZip(zipPath, outDir, isWindows: true);

                Assert.Equal(expectedFfmpeg, File.ReadAllBytes(Path.Combine(outDir, "ffmpeg.exe")));
                Assert.Equal(expectedFfprobe, File.ReadAllBytes(Path.Combine(outDir, "ffprobe.exe")));
                Assert.False(File.Exists(Path.Combine(outDir, "README.txt")));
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
        public void ExtractBinariesFromZip_ThrowsWhenFfmpegIsMissing()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "FfmpegDownloaderMissingTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                string zipPath = Path.Combine(tempDir, "invalid.zip");
                using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    var entry = archive.CreateEntry("README.txt");
                    using var s = entry.Open();
                    s.Write("not ffmpeg"u8);
                }

                Assert.Throws<InvalidDataException>(() =>
                    FfmpegDownloaderService.ExtractBinariesFromZip(zipPath, tempDir, isWindows: true));
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }
    }
}
