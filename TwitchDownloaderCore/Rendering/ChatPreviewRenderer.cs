#nullable enable
using SkiaSharp;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using TwitchDownloaderCore.Chat.Timeline;
using TwitchDownloaderCore.Interfaces;
using TwitchDownloaderCore.Models.Render;
using TwitchDownloaderCore.Options;
using TwitchDownloaderCore.Rendering.Encoding;
using TwitchDownloaderCore.Services;
using TwitchDownloaderCore.TwitchObjects;

namespace TwitchDownloaderCore.Rendering
{
    /// <summary>
    /// Unified production preview renderer shared across ChatRenderCLI (<c>chatpreview</c>) and ChatRenderGUI.
    /// Uses the exact <see cref="AssetCatalog"/>, <see cref="TimelineCompiler"/>, <see cref="MessageSectionRenderer"/>,
    /// <see cref="StickyOverlayRenderer"/>, and <see cref="SegmentCompositor"/> pipeline over either a loaded
    /// <see cref="ChatRoot"/> (sliced to the preview window + backfill for fast startup) or the built-in
    /// <see cref="DummyChatGenerator"/> dataset when no JSON is loaded.
    /// </summary>
    public static class ChatPreviewRenderer
    {
        private sealed class NullTaskProgress : ITaskProgress
        {
            public static readonly NullTaskProgress Instance = new();
            public void SetStatus(string status) { }
            public void SetTemplateStatus(string statusTemplate, int initialPercent) { }
            public void SetTemplateStatus(string statusTemplate, int initialPercent, TimeSpan initialTime1, TimeSpan initialTime2) { }
            public void ReportProgress(int percent) { }
            public void ReportProgress(int percent, TimeSpan time1, TimeSpan time2) { }
            public void LogVerbose(string logMessage) { }
            public void LogVerbose(DefaultInterpolatedStringHandler logMessage) { }
            public void LogInfo(string logMessage) { }
            public void LogInfo(DefaultInterpolatedStringHandler logMessage) { }
            public void LogWarning(string logMessage) { }
            public void LogWarning(DefaultInterpolatedStringHandler logMessage) { }
            public void LogError(string logMessage) { }
            public void LogError(DefaultInterpolatedStringHandler logMessage) { }
            public void LogFfmpeg(string logMessage) { }
        }

        /// <summary>
        /// Synchronous convenience wrapper preserving compatibility with callers expecting a single bitmap from options alone.
        /// Renders the built-in dummy chat at the default 25% mark using the production pipeline.
        /// </summary>
        public static SKBitmap RenderPreviewBitmap(ChatRenderOptions sourceOptions, int previewWidth, int previewHeight)
        {
            var opts = CloneRenderOptions(sourceOptions);
            opts.ChatWidth = Math.Max(16, previewWidth);
            opts.ChatHeight = Math.Max(16, previewHeight);
            opts.Framerate = Math.Max(1, opts.Framerate > 0 ? opts.Framerate : 30);
            opts.UpdateRate = opts.UpdateRate > 0 ? opts.UpdateRate : 0.2;

            var req = new ChatPreviewRequest
            {
                OutputType = PreviewOutputType.Image,
                Position = "25%",
                CompositeAlphaCheckerboard = true,
                RawAlpha = false
            };

            var (bitmap, _) = RenderStaticImageAsync(null, opts, req, NullTaskProgress.Instance, CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            return bitmap;
        }

        /// <summary>
        /// Renders a single static preview frame at the requested position (percentage, timestamp, or auto).
        /// Composites a dark checkerboard only when the render settings use alpha transparency and raw alpha is not requested.
        /// </summary>
        public static async Task<(SKBitmap Bitmap, ResolvedPreviewWindow Window)> RenderStaticImageAsync(
            ChatRoot? sourceRoot,
            ChatRenderOptions sourceOptions,
            ChatPreviewRequest request,
            ITaskProgress? progress = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(sourceOptions);
            ArgumentNullException.ThrowIfNull(request);

            var effectiveProgress = progress ?? NullTaskProgress.Instance;
            var imageRequest = new ChatPreviewRequest
            {
                OutputType = PreviewOutputType.Image,
                Position = request.Position,
                DurationSeconds = request.DurationSeconds,
                CompositeAlphaCheckerboard = request.CompositeAlphaCheckerboard,
                RawAlpha = request.RawAlpha,
                ImageQuality = request.ImageQuality
            };

            using var session = await PrepareSessionAsync(sourceRoot, sourceOptions, imageRequest, isVideoOutput: false, effectiveProgress, cancellationToken)
                .ConfigureAwait(false);

            var bitmap = await Task.Run(
                () => session.Compositor.RenderSingleFrameBitmap(
                    session.Window.StartTick,
                    session.Window.AppliedCheckerboard,
                    cancellationToken),
                cancellationToken).ConfigureAwait(false);

            return (bitmap, session.Window);
        }

        /// <summary>
        /// Renders a static preview frame and writes it to disk as PNG, WebP, or JPEG (inferred from file extension).
        /// </summary>
        public static async Task<ResolvedPreviewWindow> SaveStaticImageAsync(
            ChatRoot? sourceRoot,
            ChatRenderOptions sourceOptions,
            ChatPreviewRequest request,
            string outputFilePath,
            ITaskProgress? progress = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(sourceOptions);
            ArgumentNullException.ThrowIfNull(request);
            if (string.IsNullOrWhiteSpace(outputFilePath))
            {
                throw new ArgumentException("Output file path is required.", nameof(outputFilePath));
            }

            var effectiveProgress = progress ?? NullTaskProgress.Instance;
            var options = CloneRenderOptions(sourceOptions);
            options.OutputFile = outputFilePath;

            var outputFileInfo = TwitchHelper.ClaimFile(options.OutputFile, options.FileCollisionCallback, effectiveProgress);
            options.OutputFile = outputFileInfo.FullName;

            var (bitmap, window) = await RenderStaticImageAsync(sourceRoot, options, request, effectiveProgress, cancellationToken)
                .ConfigureAwait(false);

            using (bitmap)
            {
                var format = PreviewPositionResolver.ResolveImageFormat(outputFileInfo.FullName);
                int quality = Math.Clamp(request.ImageQuality, 1, 100);
                using var encoded = bitmap.Encode(format, quality);
                if (encoded is null)
                {
                    throw new InvalidOperationException($"SkiaSharp failed to encode preview image as {format}.");
                }

                await using var fs = outputFileInfo.Open(FileMode.Create, FileAccess.Write, FileShare.Read);
                encoded.SaveTo(fs);
                await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            return window;
        }

        /// <summary>
        /// Renders a deduplicated in-memory frame sequence for smooth, codec-independent GUI playback.
        /// Composites the dark checkerboard only when the render settings use alpha transparency.
        /// </summary>
        public static async Task<PreviewFrameSequence> RenderSequenceAsync(
            ChatRoot? sourceRoot,
            ChatRenderOptions sourceOptions,
            ChatPreviewRequest request,
            int maxPlaybackFps = 24,
            Action<int, int>? onFrameProgress = null,
            ITaskProgress? progress = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(sourceOptions);
            ArgumentNullException.ThrowIfNull(request);

            var effectiveProgress = progress ?? NullTaskProgress.Instance;
            var videoRequest = new ChatPreviewRequest
            {
                OutputType = PreviewOutputType.Video,
                Position = request.Position,
                DurationSeconds = request.DurationSeconds,
                CompositeAlphaCheckerboard = request.CompositeAlphaCheckerboard,
                RawAlpha = request.RawAlpha,
                ImageQuality = request.ImageQuality
            };

            using var session = await PrepareSessionAsync(sourceRoot, sourceOptions, videoRequest, isVideoOutput: false, effectiveProgress, cancellationToken)
                .ConfigureAwait(false);

            return await Task.Run(
                () => session.Compositor.RenderFrameSequence(
                    session.Window,
                    maxPlaybackFps,
                    session.Window.AppliedCheckerboard,
                    onFrameProgress,
                    cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Encodes a video preview clip (default 5s at 25% of full render length) via single-worker FFmpeg
        /// using the exact configured encoder/codec/output arguments.
        /// </summary>
        public static async Task<ResolvedPreviewWindow> RenderVideoClipAsync(
            ChatRoot? sourceRoot,
            ChatRenderOptions sourceOptions,
            ChatPreviewRequest request,
            ITaskProgress? progress = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(sourceOptions);
            ArgumentNullException.ThrowIfNull(request);
            if (string.IsNullOrWhiteSpace(sourceOptions.OutputFile))
            {
                throw new ArgumentException("Output file path is required for video preview.", nameof(sourceOptions));
            }

            var effectiveProgress = progress ?? NullTaskProgress.Instance;
            var options = CloneRenderOptions(sourceOptions);
            options.ParallelJobs = 1;
            options.GenerateMask = false;
            if (options.EnsureEvenDimensions())
            {
                effectiveProgress.LogWarning("Width and Height MUST be even, rounding up to the nearest even number to prevent errors");
            }

            var videoRequest = new ChatPreviewRequest
            {
                OutputType = PreviewOutputType.Video,
                Position = request.Position,
                DurationSeconds = request.DurationSeconds,
                CompositeAlphaCheckerboard = false,
                RawAlpha = true,
                ImageQuality = request.ImageQuality
            };

            var outputFileInfo = TwitchHelper.ClaimFile(options.OutputFile, options.FileCollisionCallback, effectiveProgress);
            options.OutputFile = outputFileInfo.FullName;

            await using var outputFs = outputFileInfo.Open(FileMode.Create, FileAccess.Write, FileShare.Read);

            try
            {
                using var session = await PrepareSessionAsync(sourceRoot, options, videoRequest, isVideoOutput: true, effectiveProgress, cancellationToken)
                    .ConfigureAwait(false);

                // Release claimed placeholder before FFmpeg opens the output file
                outputFs.Close();
                outputFileInfo.Refresh();
                if (outputFileInfo.Exists)
                {
                    outputFileInfo.Delete();
                }

                int totalTicks = Math.Max(1, session.Window.EndTick - session.Window.StartTick);
                var stopwatch = Stopwatch.StartNew();
                using var progressTracker = new RenderProgressTracker(
                    [totalTicks],
                    totalTicks,
                    session.Options.Framerate,
                    stopwatch,
                    effectiveProgress);

                FfmpegProcess? ffmpegProcess = null;
                try
                {
                    ffmpegProcess = FfmpegEncodeCoordinator.StartEncoderProcess(
                        session.Options,
                        outputFileInfo,
                        isMask: false,
                        parallelJobs: 1,
                        effectiveProgress,
                        out var encodingPlan,
                        line => progressTracker.ReportFfmpegStderrLine(0, line));

                    session.Options.ExecutionController?.EnterRenderingPhase([ffmpegProcess], 1, progressTracker);
                    progressTracker.StartPeriodicReporting(intervalMs: 250);

                    await Task.Run(
                        () => session.Compositor.RenderSegment(
                            workerId: 0,
                            totalWorkers: 1,
                            startTick: session.Window.StartTick,
                            endTick: session.Window.EndTick,
                            progressTracker: progressTracker,
                            ffmpegProcess: ffmpegProcess,
                            mainPlan: encodingPlan,
                            maskProcess: null,
                            cancellationToken: cancellationToken),
                        cancellationToken).ConfigureAwait(false);

                    progressTracker.EmitProgressNow();
                    progressTracker.StopPeriodicReporting();
                    session.Options.ExecutionController?.ExitRenderingPhase();

                    FfmpegEncodeCoordinator.TerminateAndDispose(ffmpegProcess, killIfRunning: false);
                    ffmpegProcess = null;

                    stopwatch.Stop();
                    progressTracker.EmitFinal();
                }
                finally
                {
                    session.Options.ExecutionController?.ExitRenderingPhase();
                    progressTracker.StopPeriodicReporting();
                    FfmpegEncodeCoordinator.TerminateAndDispose(ffmpegProcess, killIfRunning: true);
                }

                return session.Window;
            }
            catch
            {
                await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
                TwitchHelper.CleanUpClaimedFile(outputFileInfo, outputFs, effectiveProgress);
                throw;
            }
        }

        private sealed class PreparedPreviewSession : IDisposable
        {
            public required ChatRenderOptions Options { get; init; }
            public required ResolvedPreviewWindow Window { get; init; }
            public required TextLayoutEngine Layout { get; init; }
            public required AssetCatalog Assets { get; init; }
            public required SegmentCompositor Compositor { get; init; }

            public void Dispose()
            {
                Assets.Dispose();
                Layout.Dispose();
            }
        }

        private static async Task<PreparedPreviewSession> PrepareSessionAsync(
            ChatRoot? sourceRoot,
            ChatRenderOptions sourceOptions,
            ChatPreviewRequest request,
            bool isVideoOutput,
            ITaskProgress progress,
            CancellationToken cancellationToken)
        {
            var options = CloneRenderOptions(sourceOptions);
            options.ChatWidth = Math.Max(16, options.ChatWidth);
            options.ChatHeight = Math.Max(16, options.ChatHeight);
            options.Framerate = Math.Max(1, options.Framerate > 0 ? options.Framerate : 30);
            options.UpdateRate = options.UpdateRate > 0 ? options.UpdateRate : 0.2;
            options.FontSize = Math.Max(6.0, options.FontSize);
            if (string.IsNullOrWhiteSpace(options.Font))
            {
                options.Font = "Inter Embedded";
            }
            if (isVideoOutput)
            {
                options.EnsureEvenDimensions();
            }

            bool isDummy = sourceRoot is null;
            ChatRoot root = sourceRoot ?? DummyChatGenerator.Create(options);
            if (isDummy)
            {
                // Dummy chat is fully self-contained; never hit the network
                options.Offline = true;
            }

            var window = PreviewPositionResolver.ResolveWindow(root, options, request, isDummySource: isDummy);

            // Slice huge VOD JSONs to the preview window + backfill so asset fetching stays fast
            var slicedRoot = isDummy
                ? root
                : ChatPreviewSlicer.SliceForWindow(root, window.PreviewStartSeconds, window.PreviewEndSeconds);

            string cacheDir = CacheDirectoryService.GetCacheDirectory(options.TempFolder);
            var layout = new TextLayoutEngine(options, progress);
            var assets = new AssetCatalog(options, cacheDir, layout.BaseOutlinePaint, progress);

            try
            {
                progress.SetStatus("Loading Preview Assets...");
                await assets.LoadAsync(slicedRoot, progress, cancellationToken).ConfigureAwait(false);
                if (isDummy)
                {
                    DummyChatGenerator.SeedDummyAvatars(assets, options, slicedRoot.comments ?? []);
                }

                var timeline = TimelineCompiler.Compile(slicedRoot, options, progress);
                var sectionRenderer = new MessageSectionRenderer(options, assets, layout);
                var stickyRenderer = new StickyOverlayRenderer(options, assets, layout);
                var compositor = new SegmentCompositor(
                    options,
                    timeline,
                    assets,
                    layout,
                    sectionRenderer,
                    stickyRenderer,
                    progress);

                return new PreparedPreviewSession
                {
                    Options = options,
                    Window = window,
                    Layout = layout,
                    Assets = assets,
                    Compositor = compositor
                };
            }
            catch
            {
                assets.Dispose();
                layout.Dispose();
                throw;
            }
        }

        private static ChatRenderOptions CloneRenderOptions(ChatRenderOptions src)
        {
            return new ChatRenderOptions
            {
                InputFile = src.InputFile,
                OutputFile = src.OutputFile,
                BackgroundColor = src.BackgroundColor,
                AlternateBackgroundColor = src.AlternateBackgroundColor,
                AlternateMessageBackgrounds = src.AlternateMessageBackgrounds,
                HighlightUserColor = src.HighlightUserColor,
                MessageColor = src.MessageColor,
                Sharpening = src.Sharpening,
                ChatHeight = src.ChatHeight,
                ChatWidth = src.ChatWidth,
                BttvEmotes = src.BttvEmotes,
                FfzEmotes = src.FfzEmotes,
                StvEmotes = src.StvEmotes,
                Outline = src.Outline,
                OutlineSize = src.OutlineSize,
                Font = src.Font,
                FontSize = src.FontSize,
                MessageFontStyle = src.MessageFontStyle,
                UsernameFontStyle = src.UsernameFontStyle,
                Timestamp = src.Timestamp,
                Framerate = src.Framerate,
                VariableFramerate = src.VariableFramerate,
                UpdateRate = src.UpdateRate,
                GenerateMask = src.GenerateMask,
                InputArgs = src.InputArgs,
                OutputArgs = src.OutputArgs,
                FfmpegPath = src.FfmpegPath,
                TempFolder = src.TempFolder,
                SubMessages = src.SubMessages,
                ChatBadges = src.ChatBadges,
                HighlightUsersArray = src.HighlightUsersArray ?? [],
                IgnoreUsersArray = src.IgnoreUsersArray ?? [],
                BannedWordsArray = src.BannedWordsArray ?? [],
                EmoteScale = src.EmoteScale > 0 ? src.EmoteScale : 1.0,
                BadgeScale = src.BadgeScale > 0 ? src.BadgeScale : 1.0,
                EmojiScale = src.EmojiScale > 0 ? src.EmojiScale : 1.0,
                AvatarScale = src.AvatarScale > 0 ? src.AvatarScale : 1.0,
                UsernameFontScale = src.UsernameFontScale > 0 ? src.UsernameFontScale : 1.0,
                VerticalSpacingScale = src.VerticalSpacingScale > 0 ? src.VerticalSpacingScale : 1.0,
                SidePaddingScale = src.SidePaddingScale > 0 ? src.SidePaddingScale : 1.0,
                SectionHeightScale = src.SectionHeightScale > 0 ? src.SectionHeightScale : 1.0,
                WordSpacingScale = src.WordSpacingScale > 0 ? src.WordSpacingScale : 1.0,
                EmoteSpacingScale = src.EmoteSpacingScale > 0 ? src.EmoteSpacingScale : 1.0,
                AccentStrokeScale = src.AccentStrokeScale > 0 ? src.AccentStrokeScale : 1.0,
                AccentIndentScale = src.AccentIndentScale > 0 ? src.AccentIndentScale : 1.0,
                ChatBadgeMask = src.ChatBadgeMask,
                StartOverride = src.StartOverride,
                EndOverride = src.EndOverride,
                Offline = src.Offline,
                BlockArtPreWrap = src.BlockArtPreWrap,
                BlockArtPreWrapWidth = src.BlockArtPreWrapWidth,
                BlockArtCharWidth = src.BlockArtCharWidth,
                AllowUnlistedEmotes = src.AllowUnlistedEmotes,
                DisperseCommentOffsets = src.DisperseCommentOffsets,
                SkipDriveWaiting = src.SkipDriveWaiting,
                EmojiVendor = src.EmojiVendor,
                AdjustUsernameVisibility = src.AdjustUsernameVisibility,
                FileCollisionCallback = src.FileCollisionCallback,
                RenderUserAvatars = src.RenderUserAvatars,
                ImageCacheMb = src.ImageCacheMb > 0 ? src.ImageCacheMb : 256,
                GifMaxHeightPercent = src.GifMaxHeightPercent > 0 ? src.GifMaxHeightPercent : 33,
                GiphyGifs = src.GiphyGifs,
                ParallelJobs = src.ParallelJobs,
                ExecutionController = src.ExecutionController,
                PredictionMode = src.PredictionMode,
                PollMode = src.PollMode,
                PinnedChatMode = src.PinnedChatMode,
                HypeTrainMode = src.HypeTrainMode,
                ModerationMode = src.ModerationMode,
                ShowModerationNotices = src.ShowModerationNotices,
                EnableClearAll = src.EnableClearAll,
                ShowRoomstateNotices = src.ShowRoomstateNotices,
                RenderReplies = src.RenderReplies,
                HighlightFirstTimeChatter = src.HighlightFirstTimeChatter,
                RenderAnnouncements = src.RenderAnnouncements,
                RenderRaidNotices = src.RenderRaidNotices,
                RenderChannelPointRedemptions = src.RenderChannelPointRedemptions,
                RenderHypeChat = src.RenderHypeChat,
                RenderPowerUps = src.RenderPowerUps,
                RenderSharedChatBadge = src.RenderSharedChatBadge
            };
        }
    }
}
