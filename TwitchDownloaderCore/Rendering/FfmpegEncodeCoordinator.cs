#nullable enable
using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using TwitchDownloaderCore.Interfaces;
using TwitchDownloaderCore.Models.Render;
using TwitchDownloaderCore.Options;
using TwitchDownloaderCore.Rendering.Encoding;
using TwitchDownloaderCore.Tools;

namespace TwitchDownloaderCore.Rendering
{
    internal sealed class QueuedFrame
    {
        public required byte[] FrameBuffer { get; init; }
        public required int FrameLength { get; init; }
        public byte[]? MaskBuffer { get; init; }
        public int MaskLength { get; init; }
        public long Pts { get; init; }
        public int RepeatCount { get; set; } = 1;
        public long Version { get; init; }
    }

    /// <summary>
    /// Coordinates FFmpeg encoder subprocess lifecycle, asynchronous NUT VFR / rawvideo pipe streaming,
    /// drive backpressure throttling, and lossless segment concatenation.
    /// </summary>
    internal static class FfmpegEncodeCoordinator
    {
        private static readonly ConcurrentDictionary<Process, byte> ActiveProcesses = new();

        static FfmpegEncodeCoordinator()
        {
            AppDomain.CurrentDomain.ProcessExit += static (_, _) => KillAllActiveProcesses();
        }

        private static void RegisterActiveProcess(Process? process)
        {
            if (process is not null)
            {
                ActiveProcesses.TryAdd(process, 0);
            }
        }

        private static void UnregisterActiveProcess(Process? process)
        {
            if (process is not null)
            {
                ActiveProcesses.TryRemove(process, out _);
            }
        }

        internal static void KillAllActiveProcesses()
        {
            foreach (var kvp in ActiveProcesses)
            {
                try
                {
                    if (!kvp.Key.HasExited)
                    {
                        kvp.Key.Kill(entireProcessTree: true);
                    }
                }
                catch { /* ignore */ }
            }
            ActiveProcesses.Clear();
        }

        public static FfmpegProcess StartEncoderProcess(
            ChatRenderOptions options,
            FileInfo targetFile,
            bool isMask,
            int parallelJobs,
            ITaskProgress progress,
            out EncodingPlan plan,
            Action<string>? onStderrLine = null)
        {
            string savePath = targetFile.FullName;
            plan = FfmpegPipelineBuilder.BuildEncodingPlan(options, savePath, isMask, parallelJobs);

            var process = new FfmpegProcess
            {
                StartInfo =
                {
                    FileName = options.FfmpegPath,
                    Arguments = plan.FullArguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                },
                SavePath = savePath
            };

            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    process.AppendStderrLine(e.Data);
                    onStderrLine?.Invoke(e.Data);
                    progress.LogFfmpeg(e.Data);
                }
            };

            progress.LogVerbose($"Running \"{options.FfmpegPath}\" in \"{process.StartInfo.WorkingDirectory}\" with args: {process.StartInfo.Arguments}");

            process.Start();
            RegisterActiveProcess(process);
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();

            return process;
        }

        public static Task StartPipeWriterTask(
            ChannelReader<QueuedFrame> reader,
            Stream ffmpegStream,
            Stream? maskStream,
            EncodingPlan mainPlan,
            ChatRenderOptions options,
            int segmentTickCount,
            DriveInfo? outputDrive,
            ITaskProgress progress,
            CancellationToken cancellationToken,
            Action<Exception>? onPipeFailure = null,
            Action<long>? onPipeWrittenTicks = null)
        {
            bool hasMask = maskStream is not null;
            bool useNutPipe = mainPlan.UseNutPipe;
            string mainPixFmt = mainPlan.PipePixFmt;

            return Task.Factory.StartNew(() =>
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    long lastDriveCheckMs = 0;
                    long framesWritten = 0;
                    NutPipeMuxer? mainNutMuxer = null;
                    NutPipeMuxer? maskNutMuxer = null;

                    if (useNutPipe)
                    {
                        if (!options.SkipDriveWaiting)
                        {
                            DriveHelper.WaitForDriveThrottled(outputDrive, progress, ref lastDriveCheckMs);
                        }

                        mainNutMuxer = new NutPipeMuxer();
                        mainNutMuxer.WriteHeader(
                            ffmpegStream,
                            options.ChatWidth,
                            options.ChatHeight,
                            options.Framerate,
                            NutPipeMuxer.GetFourCc(mainPixFmt));

                        if (hasMask && maskStream is not null)
                        {
                            maskNutMuxer = new NutPipeMuxer();
                            maskNutMuxer.WriteHeader(
                                maskStream,
                                options.ChatWidth,
                                options.ChatHeight,
                                options.Framerate,
                                NutPipeMuxer.GetFourCc("gray"));
                        }
                    }

                    Span<long> tailAnchorPts = stackalloc long[2];
                    var executionController = options.ExecutionController;

                    while (true)
                    {
                        while (reader.TryRead(out var item))
                        {
                            try
                            {
                                if (useNutPipe && mainNutMuxer is not null)
                                {
                                    executionController?.WaitIfPaused(cancellationToken);
                                    cancellationToken.ThrowIfCancellationRequested();

                                    if (!options.SkipDriveWaiting)
                                    {
                                        DriveHelper.WaitForDriveThrottled(outputDrive, progress, ref lastDriveCheckMs);
                                    }

                                    executionController?.BeginPipeWrite();
                                    try
                                    {
                                        WriteNutFrameToStreams(item.Pts, item, mainNutMuxer, ffmpegStream, hasMask, maskNutMuxer, maskStream);

                                        int tailAnchorCount = GetNutTailAnchorPts(item.Pts, item.RepeatCount, segmentTickCount, tailAnchorPts);
                                        for (int i = 0; i < tailAnchorCount; i++)
                                        {
                                            WriteNutFrameToStreams(tailAnchorPts[i], item, mainNutMuxer, ffmpegStream, hasMask, maskNutMuxer, maskStream);
                                        }
                                    }
                                    finally
                                    {
                                        executionController?.EndPipeWrite();
                                    }
                                }
                                else
                                {
                                    for (int r = 0; r < item.RepeatCount; r++)
                                    {
                                        executionController?.WaitIfPaused(cancellationToken);
                                        cancellationToken.ThrowIfCancellationRequested();

                                        if (!options.SkipDriveWaiting)
                                        {
                                            DriveHelper.WaitForDriveThrottled(outputDrive, progress, ref lastDriveCheckMs);
                                        }

                                        executionController?.BeginPipeWrite();
                                        try
                                        {
                                            ffmpegStream.Write(item.FrameBuffer, 0, item.FrameLength);

                                            if (hasMask && maskStream is not null && item.MaskBuffer is not null)
                                            {
                                                if (!options.SkipDriveWaiting)
                                                {
                                                    DriveHelper.WaitForDriveThrottled(outputDrive, progress, ref lastDriveCheckMs);
                                                }

                                                maskStream.Write(item.MaskBuffer, 0, item.MaskLength);
                                            }
                                        }
                                        finally
                                        {
                                            executionController?.EndPipeWrite();
                                        }
                                    }
                                }

                                if (framesWritten < 2)
                                {
                                    ffmpegStream.Flush();
                                    maskStream?.Flush();
                                    framesWritten++;
                                }

                                onPipeWrittenTicks?.Invoke(item.Pts + item.RepeatCount);
                            }
                            finally
                            {
                                ReturnFrameBuffers(item);
                            }
                        }

                        var waitTask = reader.WaitToReadAsync(cancellationToken);
                        bool hasMore = waitTask.IsCompletedSuccessfully
                            ? waitTask.Result
                            : waitTask.AsTask().GetAwaiter().GetResult();
                        if (!hasMore)
                        {
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    onPipeFailure?.Invoke(ex);
                    throw;
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        /// <summary>
        /// Computes extra NUT tail-anchor PTS values (up to 2) needed so that any segment with
        /// <paramref name="segmentTickCount"/> &gt;= 2 always ends with two consecutive frames at
        /// <c>segmentTickCount - 2</c> and <c>segmentTickCount - 1</c> (a 1-tick final PTS delta).
        /// FFmpeg 7/8's rawvideo NUT demuxer leaves packet durations unset and estimates the final
        /// frame's EOF duration from the PTS delta between the last two frames; without a 1-tick
        /// tail pair, a static segment tail causes <c>-vf fps</c> (and VFR muxers) to pad the
        /// entire trailing static span a second time at EOF.
        /// </summary>
        internal static int GetNutTailAnchorPts(long itemPts, int repeatCount, int segmentTickCount, Span<long> extraPts)
        {
            if (extraPts.Length < 2)
            {
                throw new ArgumentException("Anchor buffer must have room for at least 2 PTS entries.", nameof(extraPts));
            }

            if (repeatCount <= 1 || segmentTickCount <= 1)
            {
                return 0;
            }

            long lastSegmentPts = segmentTickCount - 1L;
            long lastCoveredPts = Math.Min(itemPts + repeatCount - 1L, lastSegmentPts);
            long penultimatePts = lastSegmentPts - 1L;

            int count = 0;
            if (penultimatePts > itemPts && penultimatePts <= lastCoveredPts)
            {
                extraPts[count++] = penultimatePts;
            }

            if (lastSegmentPts > itemPts && lastSegmentPts <= lastCoveredPts)
            {
                extraPts[count++] = lastSegmentPts;
            }

            return count;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void WriteNutFrameToStreams(
            long pts,
            QueuedFrame item,
            NutPipeMuxer mainNutMuxer,
            Stream ffmpegStream,
            bool hasMask,
            NutPipeMuxer? maskNutMuxer,
            Stream? maskStream)
        {
            mainNutMuxer.WriteFrame(ffmpegStream, pts, item.FrameBuffer.AsSpan(0, item.FrameLength));
            if (hasMask && maskNutMuxer is not null && maskStream is not null && item.MaskBuffer is not null)
            {
                maskNutMuxer.WriteFrame(maskStream, pts, item.MaskBuffer.AsSpan(0, item.MaskLength));
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ReturnFrameBuffers(QueuedFrame frame)
        {
            ArrayPool<byte>.Shared.Return(frame.FrameBuffer);
            if (frame.MaskBuffer is not null)
            {
                ArrayPool<byte>.Shared.Return(frame.MaskBuffer);
            }
        }

        public static void TryFlushStderrAfterFailure(FfmpegProcess? process, int timeoutMs = 2000)
        {
            if (process is null)
            {
                return;
            }

            try
            {
                try { process.StandardInput?.BaseStream?.Close(); } catch { /* ignore */ }
                if (process.WaitForExit(timeoutMs))
                {
                    // Parameterless WaitForExit guarantees async ErrorDataReceived callbacks have flushed.
                    process.WaitForExit();
                }
            }
            catch { /* ignore */ }
        }

        public static string FormatProcessFailureMessage(string roleDescription, FfmpegProcess process, Exception? innerException = null)
        {
            int? exitCode = null;
            try
            {
                if (process.HasExited)
                {
                    exitCode = process.ExitCode;
                }
            }
            catch { /* ignore */ }

            string summary = exitCode.HasValue
                ? $"{roleDescription} exited unexpectedly with code {exitCode.Value}."
                : innerException is not null
                    ? $"{roleDescription} failed: {innerException.Message}"
                    : $"{roleDescription} failed unexpectedly.";

            string stderr = process.GetStderrSummary();
            if (!string.IsNullOrWhiteSpace(stderr))
            {
                return $"{summary}{Environment.NewLine}FFmpeg output:{Environment.NewLine}{stderr}";
            }

            return summary;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void EnqueueFrameSync(ChannelWriter<QueuedFrame> writer, QueuedFrame frame, CancellationToken cancellationToken)
        {
            if (!writer.TryWrite(frame))
            {
                writer.WriteAsync(frame, cancellationToken).AsTask().GetAwaiter().GetResult();
            }
        }

        public static void WaitForExit(FfmpegProcess? process, CancellationToken cancellationToken, RenderExecutionController? executionController = null)
        {
            if (process is null)
            {
                return;
            }

            const int pollMs = 200;
            const int maxWaitMs = 120_000;
            int waitedMs = 0;

            while (!process.WaitForExit(pollMs))
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (executionController is { IsPauseGateClosed: true })
                {
                    executionController.WaitIfPaused(cancellationToken);
                    continue;
                }

                waitedMs += pollMs;
                if (waitedMs >= maxWaitMs)
                {
                    try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                    throw new TimeoutException($"FFmpeg process did not exit within {maxWaitMs / 1000}s after closing input stream.");
                }
            }

            process.WaitForExit();
        }

        public static void TerminateAndDispose(FfmpegProcess? process, bool killIfRunning)
        {
            if (process is null)
            {
                return;
            }

            UnregisterActiveProcess(process);

            try
            {
                try
                {
                    process.StandardInput?.BaseStream?.Close();
                }
                catch { /* ignore if already closed or disposed */ }

                if (!process.HasExited)
                {
                    if (killIfRunning)
                    {
                        try
                        {
                            process.Kill(entireProcessTree: true);
                        }
                        catch { /* ignore if process exited concurrently */ }
                    }

                    try
                    {
                        process.WaitForExit(5000);
                        if (!process.HasExited)
                        {
                            process.Kill(entireProcessTree: true);
                            process.WaitForExit(2000);
                        }
                    }
                    catch { /* ignore */ }
                }
            }
            catch { /* ignore if process was never started or already disposed */ }
            finally
            {
                try { process.Dispose(); } catch { /* ignore */ }
            }
        }

        internal static ProcessStartInfo BuildConcatStartInfo(string ffmpegPath, string listFilePath, string finalOutputPath)
        {
            return new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = $"-nostdin -y -hide_banner -loglevel warning -f concat -safe 0 -i \"{listFilePath}\" -c copy \"{finalOutputPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
        }

        public static void ConcatSegments(
            ChatRenderOptions options,
            IReadOnlyList<FileInfo> segmentFiles,
            FileInfo finalOutputFile,
            string runId,
            bool isMask,
            ITaskProgress progress,
            CancellationToken cancellationToken,
            IReadOnlyList<int>? segmentTickCounts = null)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string dir = finalOutputFile.DirectoryName ?? "";
            string listFilePath = Path.Combine(dir, $".chatrender_concat_{(isMask ? "mask_" : "")}{runId}.txt");

            try
            {
                bool writeExplicitDuration = options.VariableFramerate
                    && segmentTickCounts is not null
                    && segmentTickCounts.Count == segmentFiles.Count
                    && options.Framerate > 0;

                var sb = new StringBuilder();
                for (int i = 0; i < segmentFiles.Count; i++)
                {
                    var seg = segmentFiles[i];
                    seg.Refresh();
                    if (!seg.Exists || seg.Length == 0)
                    {
                        throw new InvalidOperationException($"Parallel render segment file '{seg.FullName}' is missing or empty.");
                    }

                    string escapedName = seg.Name.Replace("'", "'\\''");
                    sb.Append("file '").Append(escapedName).Append("'\n");

                    if (writeExplicitDuration && segmentTickCounts![i] > 0)
                    {
                        double durationSeconds = segmentTickCounts[i] / (double)options.Framerate;
                        sb.Append("duration ").Append(durationSeconds.ToString("0.######", CultureInfo.InvariantCulture)).Append('\n');
                    }
                }

                File.WriteAllText(listFilePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                using var concatProcess = new Process
                {
                    StartInfo = BuildConcatStartInfo(options.FfmpegPath, listFilePath, finalOutputFile.FullName)
                };

                const int maxConcatStderrLines = 40;
                var concatStderrLock = new object();
                var concatStderrTail = new Queue<string>(maxConcatStderrLines);

                concatProcess.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data is not null)
                    {
                        if (!string.IsNullOrWhiteSpace(e.Data))
                        {
                            lock (concatStderrLock)
                            {
                                if (concatStderrTail.Count >= maxConcatStderrLines)
                                {
                                    concatStderrTail.Dequeue();
                                }
                                concatStderrTail.Enqueue(e.Data);
                            }
                        }
                        progress.LogFfmpeg(e.Data);
                    }
                };

                progress.LogVerbose($"Running FFmpeg segment concat with args: {concatProcess.StartInfo.Arguments}");
                concatProcess.Start();
                RegisterActiveProcess(concatProcess);
                try { concatProcess.StandardInput.Close(); } catch { /* ignore */ }

                try
                {
                    concatProcess.BeginErrorReadLine();
                    concatProcess.BeginOutputReadLine();

                    using var cancelReg = cancellationToken.Register(() =>
                    {
                        try
                        {
                            if (!concatProcess.HasExited)
                            {
                                concatProcess.Kill(entireProcessTree: true);
                            }
                        }
                        catch { /* ignore */ }
                    });

                    while (!concatProcess.WaitForExit(200))
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            try { concatProcess.Kill(entireProcessTree: true); } catch { /* ignore */ }
                            cancellationToken.ThrowIfCancellationRequested();
                        }
                    }

                    concatProcess.WaitForExit();
                    if (concatProcess.ExitCode != 0)
                    {
                        string concatStderr;
                        lock (concatStderrLock)
                        {
                            concatStderr = concatStderrTail.Count == 0
                                ? string.Empty
                                : string.Join(Environment.NewLine, concatStderrTail);
                        }

                        string errorMessage = string.IsNullOrWhiteSpace(concatStderr)
                            ? $"FFmpeg segment concatenation failed with exit code {concatProcess.ExitCode}."
                            : $"FFmpeg segment concatenation failed with exit code {concatProcess.ExitCode}.{Environment.NewLine}FFmpeg output:{Environment.NewLine}{concatStderr}";

                        progress.LogError(errorMessage);
                        throw new InvalidOperationException(errorMessage);
                    }
                }
                finally
                {
                    UnregisterActiveProcess(concatProcess);
                    try
                    {
                        if (!concatProcess.HasExited)
                        {
                            concatProcess.Kill(entireProcessTree: true);
                        }
                    }
                    catch { /* ignore */ }
                }
            }
            finally
            {
                DeleteTempFileWithRetry(new FileInfo(listFilePath));
            }
        }

        public static void DeleteTempFileWithRetry(FileInfo? fileInfo)
        {
            if (fileInfo is null)
            {
                return;
            }

            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    fileInfo.Refresh();
                    if (!fileInfo.Exists)
                    {
                        return;
                    }

                    fileInfo.Delete();
                    return;
                }
                catch (IOException) when (attempt < 9)
                {
                    Thread.Sleep(50);
                }
                catch (UnauthorizedAccessException) when (attempt < 9)
                {
                    Thread.Sleep(50);
                }
                catch
                {
                    return;
                }
            }
        }
    }
}
