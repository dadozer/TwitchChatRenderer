#nullable enable
using System.Collections.Concurrent;
using System.Diagnostics;
using TwitchDownloaderCore.Models;
using TwitchDownloaderCore.Rendering;

namespace TwitchDownloaderCore.Tests.ModelTests
{
    public class IpcControlTests
    {
        [Fact]
        public void RenderExecutionController_ReadyHandshake_Status_AndUnknownCommand()
        {
            var emitted = new List<string>();
            using var controller = new RenderExecutionController(emitted.Add);

            controller.EmitReady();
            controller.HandleCommand("   ");
            controller.HandleCommand("status");
            controller.HandleCommand("BOGUS");

            Assert.Equal(
            [
                "[CTRL] READY capabilities=pause,resume,cancel",
                "[CTRL] STATE RUNNING",
                "[CTRL] ERROR Unknown command 'BOGUS'"
            ], emitted);
        }

        [Fact]
        public async Task RenderExecutionController_PauseAndResume_EnforcesStrictOrderingAndNoDoubleSuspend()
        {
            var events = new ConcurrentQueue<string>();
            var emitted = new List<string>();
            int suspendCalls = 0;
            int resumeCalls = 0;

            using var proc1 = new Process();
            using var proc2 = new Process();
            using var proc3 = new Process();

            var sw = Stopwatch.StartNew();
            using var tracker = new RenderProgressTracker([600, 600, 600], 1800, 60, sw, StubTaskProgress.Instance);

            using var controller = new RenderExecutionController(
                line =>
                {
                    emitted.Add(line);
                    events.Enqueue(line);
                },
                suspendProcess: _ =>
                {
                    Interlocked.Increment(ref suspendCalls);
                    events.Enqueue("SUSPEND_PROC");
                    return (true, null);
                },
                resumeProcess: _ =>
                {
                    Interlocked.Increment(ref resumeCalls);
                    events.Enqueue("RESUME_PROC");
                    return (true, null);
                },
                pipeDrainTimeoutMs: 500);

            controller.EnterRenderingPhase([proc1, proc2, proc3], workerCount: 3, tracker);

            // Simulate an in-flight pipe write that finishes shortly after PAUSE begins
            controller.BeginPipeWrite();
            var pipeFinished = Task.Run(async () =>
            {
                await Task.Delay(30);
                events.Enqueue("PIPE_WRITE_DONE");
                controller.EndPipeWrite();
            });

            // Simulate 3 worker threads parking at frame boundary
            var workerTasks = Enumerable.Range(0, 3).Select(_ => Task.Run(() =>
            {
                while (!controller.IsPauseGateClosed)
                {
                    Thread.Sleep(2);
                }

                controller.WaitIfPaused(CancellationToken.None, countAsRenderWorker: true);
                events.Enqueue("WORKER_UNBLOCKED");
            })).ToArray();

            controller.HandleCommand("pause");
            await pipeFinished;

            Assert.Equal(RenderControlState.Paused, controller.State);
            Assert.Equal(3, suspendCalls);
            Assert.False(sw.IsRunning);

            // Duplicate PAUSE must be idempotent and never double-suspend Win32 handles
            controller.HandleCommand("PAUSE");
            Assert.Equal(3, suspendCalls);

            // Verify pipe write drained BEFORE processes were suspended
            var orderedBeforeResume = events.ToArray();
            int pipeDoneIdx = Array.IndexOf(orderedBeforeResume, "PIPE_WRITE_DONE");
            int firstSuspendIdx = Array.IndexOf(orderedBeforeResume, "SUSPEND_PROC");
            Assert.True(pipeDoneIdx >= 0 && firstSuspendIdx > pipeDoneIdx);

            // Resume: child processes MUST be resumed BEFORE C# workers unblock
            controller.HandleCommand("resume");
            await Task.WhenAll(workerTasks);

            Assert.Equal(RenderControlState.Running, controller.State);
            Assert.Equal(3, resumeCalls);
            Assert.True(sw.IsRunning);

            var allEvents = events.ToArray();
            int lastResumeProcIdx = Array.LastIndexOf(allEvents, "RESUME_PROC");
            int firstWorkerUnblockedIdx = Array.IndexOf(allEvents, "WORKER_UNBLOCKED");
            Assert.True(lastResumeProcIdx >= 0 && firstWorkerUnblockedIdx > lastResumeProcIdx);

            Assert.Contains("[CTRL] STATE PAUSED phase=rendering workers=3", emitted);
            Assert.Equal("[CTRL] STATE RUNNING", emitted[^1]);

            controller.ExitRenderingPhase();
        }

        [Fact]
        public async Task RenderExecutionController_DeferredPauseDuringAssetDownload_PausesAtSafeBoundary()
        {
            var emitted = new List<string>();
            using var controller = new RenderExecutionController(emitted.Add);

            controller.SetPhase("downloading_assets");
            controller.HandleCommand("PAUSE");

            Assert.Equal(RenderControlState.Pausing, controller.State);
            Assert.Equal(["[CTRL] STATE PAUSING reason=downloading_assets"], emitted);

            var boundaryTask = controller.WaitIfPausedAtSafeBoundaryAsync("downloading_assets", CancellationToken.None);

            // Wait briefly for boundary task to enter PAUSED state
            var waitSw = Stopwatch.StartNew();
            while (controller.State != RenderControlState.Paused && waitSw.ElapsedMilliseconds < 2000)
            {
                await Task.Delay(5);
            }

            Assert.Equal(RenderControlState.Paused, controller.State);
            Assert.False(boundaryTask.IsCompleted);
            Assert.Equal("[CTRL] STATE PAUSED phase=downloading_assets workers=0", emitted[^1]);

            controller.HandleCommand("RESUME");
            await boundaryTask;

            Assert.Equal(RenderControlState.Running, controller.State);
            Assert.Equal("[CTRL] STATE RUNNING", emitted[^1]);
        }

        [Fact]
        public async Task RenderExecutionController_CancelWhilePaused_UnblocksWorkersAndTriggersCancellation()
        {
            using var cts = new CancellationTokenSource();
            var emitted = new List<string>();
            int cancelCallbacks = 0;

            using var controller = new RenderExecutionController(
                emitted.Add,
                onCancelRequested: () =>
                {
                    Interlocked.Increment(ref cancelCallbacks);
                    cts.Cancel();
                },
                suspendProcess: _ => (true, null),
                resumeProcess: _ => (true, null),
                pipeDrainTimeoutMs: 50);

            controller.SetPhase("downloading_assets");
            controller.HandleCommand("PAUSE");

            var boundaryTask = controller.WaitIfPausedAtSafeBoundaryAsync("downloading_assets", cts.Token);
            var waitSw = Stopwatch.StartNew();
            while (controller.State != RenderControlState.Paused && waitSw.ElapsedMilliseconds < 2000)
            {
                await Task.Delay(5);
            }

            controller.HandleCommand("CANCEL");

            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await boundaryTask);
            Assert.Equal(RenderControlState.Canceled, controller.State);
            Assert.Equal(1, cancelCallbacks);
            Assert.True(cts.IsCancellationRequested);
        }

        [Fact]
        public void RenderExecutionController_StdinEofGuard_CancelsIfPausedAndContinuesIfRunning()
        {
            int canceledWhileRunning = 0;
            using (var runningController = new RenderExecutionController(
                _ => { },
                onCancelRequested: () => Interlocked.Increment(ref canceledWhileRunning)))
            {
                using var reader = new StringReader("STATUS\n");
                runningController.RunCommandReaderLoop(reader);
                Assert.Equal(0, canceledWhileRunning);
                Assert.Equal(RenderControlState.Running, runningController.State);
            }

            int canceledWhilePaused = 0;
            using (var pausedController = new RenderExecutionController(
                _ => { },
                onCancelRequested: () => Interlocked.Increment(ref canceledWhilePaused)))
            {
                pausedController.SetPhase("downloading_assets");
                using var reader = new StringReader("PAUSE\n");
                pausedController.RunCommandReaderLoop(reader);
                Assert.Equal(1, canceledWhilePaused);
                Assert.Equal(RenderControlState.Canceled, pausedController.State);
            }
        }

        [Fact]
        public void FfmpegEncodeCoordinator_ConcatStartInfo_DisablesStdinInheritanceAndInteractivePolling()
        {
            var startInfo = FfmpegEncodeCoordinator.BuildConcatStartInfo("ffmpeg.exe", "concat.txt", "output.webm");

            Assert.True(startInfo.RedirectStandardInput);
            Assert.True(startInfo.RedirectStandardOutput);
            Assert.True(startInfo.RedirectStandardError);
            Assert.False(startInfo.UseShellExecute);
            Assert.Contains("-nostdin", startInfo.Arguments, StringComparison.Ordinal);
        }
    }
}
