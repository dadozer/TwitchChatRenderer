#nullable enable
using System.Globalization;
using System.Text;
using TwitchDownloaderCLI.Models;
using TwitchDownloaderCLI.Modes.Arguments;
using TwitchDownloaderCLI.Tools;
using TwitchDownloaderCore.Chat;
using TwitchDownloaderCore.Options;
using TwitchDownloaderCore.Rendering;
using TwitchDownloaderCore.TwitchObjects;

namespace TwitchDownloaderCLI.Modes
{
    internal static class PreviewChat
    {
        internal static void Preview(ChatPreviewArgs inputOptions)
        {
            var progressFormat = CliTaskProgress.ParseProgressFormat(inputOptions.ProgressFormat);
            using var progress = new CliTaskProgress(inputOptions.LogLevel, progressFormat);

            using var cts = new CancellationTokenSource();
            using var executionController = inputOptions.IpcControl
                ? new RenderExecutionController(
                    progress.WriteControlLine,
                    onCancelRequested: () => { try { cts.Cancel(); } catch { } })
                : null;

            if (executionController is not null)
            {
                executionController.EmitReady();
                var stdinReader = new StreamReader(
                    Console.OpenStandardInput(),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    detectEncodingFromByteOrderMarks: true,
                    bufferSize: 1024,
                    leaveOpen: true);
                executionController.StartCommandReaderThread(stdinReader);
            }

            ConsoleCancelEventHandler cancelHandler = (_, e) =>
            {
                e.Cancel = true;
                if (executionController is not null)
                {
                    executionController.RequestCancel();
                }
                else
                {
                    try { cts.Cancel(); } catch { }
                }
            };
            Console.CancelKeyPress += cancelHandler;

            try
            {
                if (executionController is not null)
                {
                    executionController.WaitIfPausedAtSafeBoundaryAsync("initializing", cts.Token).GetAwaiter().GetResult();
                }

                var requestedType = ParsePreviewOutputType(inputOptions.PreviewType);
                var resolvedType = PreviewPositionResolver.ResolveOutputType(requestedType, inputOptions.OutputFile);

                // Validate --at early before loading JSON or FFmpeg
                _ = PreviewPositionSpec.Parse(inputOptions.At);

                if (!PreviewPositionSpec.TryParseTimestampSeconds(inputOptions.Duration, out double durationSeconds) || durationSeconds <= 0)
                {
                    throw new FormatException($"Invalid --duration '{inputOptions.Duration}'. Use a positive duration such as '5s', '3500ms', or '0:05'.");
                }

                if (resolvedType == PreviewOutputType.Video)
                {
                    FfmpegHandler.DetectFfmpeg(inputOptions.FfmpegPath, progress);
                }

                var collisionHandler = new FileCollisionHandler(inputOptions, progress);
                var renderOptions = RenderChat.BuildRenderOptions(
                    inputOptions,
                    collisionHandler,
                    progress,
                    enforceEvenDimensions: resolvedType == PreviewOutputType.Video);
                renderOptions.ExecutionController = executionController;
                renderOptions.ParallelJobs = 1;
                renderOptions.GenerateMask = false;

                ChatRoot? sourceRoot = null;
                if (!string.IsNullOrWhiteSpace(inputOptions.InputFile))
                {
                    executionController?.SetPhase("parsing_json");
                    progress.SetStatus("Parsing Chat JSON...");
                    sourceRoot = ChatJson.DeserializeAsync(inputOptions.InputFile, true, false, true, cts.Token)
                        .GetAwaiter()
                        .GetResult();
                    if (executionController is not null)
                    {
                        executionController.WaitIfPausedAtSafeBoundaryAsync("parsing_json", cts.Token).GetAwaiter().GetResult();
                    }
                }

                var previewRequest = new ChatPreviewRequest
                {
                    OutputType = resolvedType,
                    Position = string.IsNullOrWhiteSpace(inputOptions.At) ? "25%" : inputOptions.At,
                    DurationSeconds = durationSeconds,
                    CompositeAlphaCheckerboard = !inputOptions.RawAlpha,
                    RawAlpha = inputOptions.RawAlpha,
                    ImageQuality = Math.Clamp(inputOptions.ImageQuality, 1, 100)
                };

                ResolvedPreviewWindow window;
                if (resolvedType == PreviewOutputType.Image)
                {
                    window = ChatPreviewRenderer.SaveStaticImageAsync(
                            sourceRoot,
                            renderOptions,
                            previewRequest,
                            renderOptions.OutputFile,
                            progress,
                            cts.Token)
                        .GetAwaiter()
                        .GetResult();
                }
                else
                {
                    window = ChatPreviewRenderer.RenderVideoClipAsync(
                            sourceRoot,
                            renderOptions,
                            previewRequest,
                            progress,
                            cts.Token)
                        .GetAwaiter()
                        .GetResult();
                }

                EmitPreviewMetadata(window, inputOptions.LogLevel, progress);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                progress.LogInfo("Preview canceled by user.");
                Environment.ExitCode = 130;
            }
            finally
            {
                Console.CancelKeyPress -= cancelHandler;
            }
        }

        internal static PreviewOutputType ParsePreviewOutputType(string? value)
        {
            return (value ?? "auto").Trim().ToLowerInvariant() switch
            {
                "" or "auto" => PreviewOutputType.Auto,
                "image" or "img" or "static" or "frame" or "png" or "webp" or "jpg" or "jpeg" => PreviewOutputType.Image,
                "video" or "vid" or "clip" or "animated" => PreviewOutputType.Video,
                _ => throw new NotSupportedException($"Invalid --type '{value}'. Valid values are: auto, image, and video.")
            };
        }

        private static void EmitPreviewMetadata(ResolvedPreviewWindow window, LogLevel logLevel, CliTaskProgress progress)
        {
            string typeStr = window.ResolvedOutputType == PreviewOutputType.Image ? "image" : "video";
            string srcStr = window.IsDummySource ? "dummy" : "file";
            string startStr = window.PreviewStartSeconds.ToString("F3", CultureInfo.InvariantCulture);
            string endStr = window.PreviewEndSeconds.ToString("F3", CultureInfo.InvariantCulture);
            string durStr = window.PreviewDurationSeconds.ToString("F3", CultureInfo.InvariantCulture);
            string pctStr = window.ResolvedPercent.ToString("F2", CultureInfo.InvariantCulture);
            string totalStr = window.TotalRenderDurationSeconds.ToString("F3", CultureInfo.InvariantCulture);
            string alphaStr = window.UsesAlpha ? "true" : "false";
            string checkerStr = window.AppliedCheckerboard ? "true" : "false";

            // Machine-parseable summary line for upstream orchestrators (emitted whenever Status logging is active)
            if ((logLevel & LogLevel.None) == 0 && (logLevel & LogLevel.Status) != 0)
            {
                Console.WriteLine(
                    $"[PREVIEW] type={typeStr} start={startStr} end={endStr} duration={durStr} percent={pctStr} total={totalStr} alpha={alphaStr} checkerboard={checkerStr} source={srcStr}");
                Console.Out.Flush();
            }

            string formattedStart = TimeSpan.FromSeconds(window.PreviewStartSeconds).ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);
            string formattedEnd = TimeSpan.FromSeconds(window.PreviewEndSeconds).ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);
            string formattedTotal = TimeSpan.FromSeconds(window.TotalRenderDurationSeconds).ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);

            if (window.ResolvedOutputType == PreviewOutputType.Image)
            {
                progress.LogInfo($"Preview image saved at {formattedStart} ({pctStr}% of {formattedTotal}).");
            }
            else
            {
                progress.LogInfo($"Preview video saved for {formattedStart} -> {formattedEnd} ({durStr}s at {pctStr}% of {formattedTotal}).");
            }
        }
    }
}
