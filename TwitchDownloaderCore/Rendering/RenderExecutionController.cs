#nullable enable
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TwitchDownloaderCore.Rendering
{
    public enum RenderControlState
    {
        Running,
        Pausing,
        Paused,
        Canceled
    }

    internal static partial class NativeProcessSuspender
    {
        [LibraryImport("ntdll.dll")]
        private static partial int NtSuspendProcess(nint processHandle);

        [LibraryImport("ntdll.dll")]
        private static partial int NtResumeProcess(nint processHandle);

        [LibraryImport("libc", SetLastError = true)]
        private static partial int kill(int pid, int sig);

        public static (bool Success, string? Error) TrySuspend(Process process)
        {
            try
            {
                if (process.HasExited)
                {
                    return (false, null);
                }

                if (OperatingSystem.IsWindows())
                {
                    int status = NtSuspendProcess(process.Handle);
                    return status == 0
                        ? (true, null)
                        : (false, $"NtSuspendProcess returned NTSTATUS 0x{status:X8}");
                }

                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                {
                    int sigStop = OperatingSystem.IsMacOS() ? 17 : 19;
                    int rc = kill(process.Id, sigStop);
                    return rc == 0
                        ? (true, null)
                        : (false, $"kill(SIGSTOP) failed with errno {Marshal.GetLastPInvokeError()}");
                }

                return (false, "Process suspension is not supported on this OS.");
            }
            catch (InvalidOperationException)
            {
                return (false, null);
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        public static (bool Success, string? Error) TryResume(Process process)
        {
            try
            {
                if (process.HasExited)
                {
                    return (false, null);
                }

                if (OperatingSystem.IsWindows())
                {
                    int status = NtResumeProcess(process.Handle);
                    return status == 0
                        ? (true, null)
                        : (false, $"NtResumeProcess returned NTSTATUS 0x{status:X8}");
                }

                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                {
                    int sigCont = OperatingSystem.IsMacOS() ? 19 : 18;
                    int rc = kill(process.Id, sigCont);
                    return rc == 0
                        ? (true, null)
                        : (false, $"kill(SIGCONT) failed with errno {Marshal.GetLastPInvokeError()}");
                }

                return (false, "Process resume is not supported on this OS.");
            }
            catch (InvalidOperationException)
            {
                return (false, null);
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }
    }

    /// <summary>
    /// Coordinates line-oriented IPC pause, resume, cancel, and status commands across
    /// C# render workers, pipe writers, progress tracking, and child FFmpeg processes.
    /// Enforces strict pause/resume ordering to prevent pipe deadlocks and double-suspension.
    /// </summary>
    public sealed class RenderExecutionController : IDisposable
    {
        public const string ReadyHandshakeLine = "[CTRL] READY capabilities=pause,resume,cancel";

        private readonly object _controlLock = new();
        private readonly ManualResetEventSlim _resumeEvent = new(initialState: true);
        private readonly List<Process> _activeRenderProcesses = [];
        private readonly HashSet<Process> _suspendedProcesses = [];

        private readonly Action<string> _emitControlLine;
        private readonly Action? _onCancelRequested;
        private readonly Func<Process, (bool Success, string? Error)> _suspendProcess;
        private readonly Func<Process, (bool Success, string? Error)> _resumeProcess;
        private readonly int _pipeDrainTimeoutMs;

        private RenderProgressTracker? _activeProgressTracker;
        private RenderControlState _state = RenderControlState.Running;
        private string _currentPhase = "initializing";
        private string _pausingReason = "initializing";
        private string _pausedPhase = "initializing";
        private int _pausedWorkers;
        private int _registeredWorkerCount;

        private bool _pauseRequested;
        private bool _inRenderingPhase;
        private bool _waitingAtSafeBoundary;
        private bool _disposed;
        private bool _disposedFlag;

        private int _isPauseGateClosed;
        private int _cancelSignaled;
        private int _inFlightPipeWrites;
        private int _parkedWorkerCount;

        public RenderExecutionController(
            Action<string> emitControlLine,
            Action? onCancelRequested = null,
            Func<Process, (bool Success, string? Error)>? suspendProcess = null,
            Func<Process, (bool Success, string? Error)>? resumeProcess = null,
            int pipeDrainTimeoutMs = 300)
        {
            _emitControlLine = emitControlLine ?? throw new ArgumentNullException(nameof(emitControlLine));
            _onCancelRequested = onCancelRequested;
            _suspendProcess = suspendProcess ?? NativeProcessSuspender.TrySuspend;
            _resumeProcess = resumeProcess ?? NativeProcessSuspender.TryResume;
            _pipeDrainTimeoutMs = Math.Max(0, pipeDrainTimeoutMs);
        }

        public bool IsPauseGateClosed => Volatile.Read(ref _isPauseGateClosed) != 0;

        public RenderControlState State
        {
            get
            {
                lock (_controlLock)
                {
                    return _state;
                }
            }
        }

        public void EmitReady()
        {
            EmitControlLine(ReadyHandshakeLine);
        }

        public Thread StartCommandReaderThread(TextReader reader)
        {
            ArgumentNullException.ThrowIfNull(reader);
            var thread = new Thread(() => RunCommandReaderLoop(reader))
            {
                IsBackground = true,
                Name = "ChatRenderIpcControl"
            };
            thread.Start();
            return thread;
        }

        internal void RunCommandReaderLoop(TextReader reader)
        {
            try
            {
                while (!Volatile.Read(ref _disposedFlag))
                {
                    string? line = reader.ReadLine();
                    if (line is null)
                    {
                        HandleInputClosed();
                        break;
                    }

                    HandleCommand(line);
                }
            }
            catch (ObjectDisposedException)
            {
                // Shutdown
            }
            catch (IOException)
            {
                HandleInputClosed();
            }
            catch (Exception ex)
            {
                EmitControlLine($"[CTRL] ERROR Control reader failed: {ex.Message}");
            }
        }

        public void HandleCommand(string? rawLine)
        {
            if (Volatile.Read(ref _disposedFlag))
            {
                return;
            }

            string command = (rawLine ?? string.Empty).Trim();
            if (command.Length == 0)
            {
                return;
            }

            switch (command.ToUpperInvariant())
            {
                case "PAUSE":
                    RequestPause();
                    break;
                case "RESUME":
                    RequestResume();
                    break;
                case "CANCEL":
                    RequestCancel();
                    break;
                case "STATUS":
                    EmitCurrentState();
                    break;
                default:
                    EmitControlLine($"[CTRL] ERROR Unknown command '{command}'");
                    break;
            }
        }

        public void HandleInputClosed()
        {
            bool shouldCancel;
            lock (_controlLock)
            {
                shouldCancel = !_disposed
                    && _state != RenderControlState.Canceled
                    && (_pauseRequested || _state is RenderControlState.Paused or RenderControlState.Pausing);
            }

            if (shouldCancel)
            {
                RequestCancel();
            }
        }

        public void RequestPause()
        {
            int targetWorkers = 0;

            lock (_controlLock)
            {
                if (_disposed || _state == RenderControlState.Canceled)
                {
                    return;
                }

                if (_state == RenderControlState.Paused)
                {
                    EmitCurrentStateLocked();
                    return;
                }

                if (_state == RenderControlState.Pausing)
                {
                    EmitCurrentStateLocked();
                    return;
                }

                _pauseRequested = true;
                Volatile.Write(ref _isPauseGateClosed, 1);
                _resumeEvent.Reset();

                if (!_inRenderingPhase)
                {
                    _state = RenderControlState.Pausing;
                    _pausingReason = _currentPhase;
                    EmitControlLine($"[CTRL] STATE PAUSING reason={_pausingReason}");
                    return;
                }

                _state = RenderControlState.Pausing;
                _pausingReason = "rendering";
                targetWorkers = _registeredWorkerCount;
            }

            // Step 2: Allow in-flight frame buffers to finish writing to FFmpeg stdin and workers to park
            if (_pipeDrainTimeoutMs > 0)
            {
                var drainSw = Stopwatch.StartNew();
                while (drainSw.ElapsedMilliseconds < _pipeDrainTimeoutMs)
                {
                    if (Volatile.Read(ref _isPauseGateClosed) == 0
                        || Volatile.Read(ref _cancelSignaled) != 0
                        || Volatile.Read(ref _disposedFlag))
                    {
                        return;
                    }

                    bool writesDrained = Volatile.Read(ref _inFlightPipeWrites) <= 0;
                    bool workersParked = targetWorkers <= 0 || Volatile.Read(ref _parkedWorkerCount) >= targetWorkers;
                    if (writesDrained && workersParked)
                    {
                        break;
                    }

                    Thread.Sleep(5);
                }
            }

            // Step 3 & 4: Suspend active child FFmpeg workers, pause progress/watchdog clock, emit PAUSED
            lock (_controlLock)
            {
                if (_disposed || _state != RenderControlState.Pausing || !_pauseRequested)
                {
                    return;
                }

                if (_inRenderingPhase)
                {
                    SuspendRegisteredProcessesLocked();
                    _activeProgressTracker?.PauseReporting();
                    _state = RenderControlState.Paused;
                    _pausedPhase = "rendering";
                    _pausedWorkers = _registeredWorkerCount;
                    EmitControlLine($"[CTRL] STATE PAUSED phase={_pausedPhase} workers={_pausedWorkers}");
                }
                else if (string.Equals(_currentPhase, "finishing", StringComparison.Ordinal))
                {
                    _pauseRequested = false;
                    _state = RenderControlState.Running;
                    Volatile.Write(ref _isPauseGateClosed, 0);
                    _resumeEvent.Set();
                }
                else if (_waitingAtSafeBoundary)
                {
                    _state = RenderControlState.Paused;
                    _pausedPhase = _currentPhase;
                    _pausedWorkers = 0;
                    EmitControlLine($"[CTRL] STATE PAUSED phase={_pausedPhase} workers=0");
                }
                else
                {
                    _pausingReason = _currentPhase;
                    EmitControlLine($"[CTRL] STATE PAUSING reason={_pausingReason}");
                }
            }
        }

        public void RequestResume()
        {
            lock (_controlLock)
            {
                if (_disposed || _state == RenderControlState.Canceled)
                {
                    return;
                }

                if (_state == RenderControlState.Running && !_pauseRequested)
                {
                    EmitControlLine("[CTRL] STATE RUNNING");
                    return;
                }

                _pauseRequested = false;

                // Strict reverse order:
                // 1. Resume child FFmpeg processes FIRST so stdin pipes are actively drained
                ResumeSuspendedProcessesLocked();

                // 2. Re-anchor ETA/progress stopwatch and periodic timer
                _activeProgressTracker?.ResumeReporting();

                // 3. Unblock all C# frame-producer / pipe-writer threads
                Volatile.Write(ref _isPauseGateClosed, 0);
                _resumeEvent.Set();

                // 4. Emit RUNNING state
                _state = RenderControlState.Running;
                EmitControlLine("[CTRL] STATE RUNNING");
            }
        }

        public void RequestCancel()
        {
            lock (_controlLock)
            {
                if (_disposed || _state == RenderControlState.Canceled)
                {
                    return;
                }

                _state = RenderControlState.Canceled;
                _pauseRequested = false;
                Volatile.Write(ref _cancelSignaled, 1);

                // 1. Trigger shared CancellationTokenSource
                try { _onCancelRequested?.Invoke(); } catch { /* ignore */ }

                // 2. Terminate all child FFmpeg processes immediately (Windows terminates suspended processes cleanly)
                _suspendedProcesses.Clear();
                FfmpegEncodeCoordinator.KillAllActiveProcesses();

                // 3. Unblock any parked C# threads so tasks unwind and delete temp segment files
                Volatile.Write(ref _isPauseGateClosed, 0);
                _resumeEvent.Set();
            }
        }

        public void EmitCurrentState()
        {
            lock (_controlLock)
            {
                if (_disposed)
                {
                    return;
                }

                EmitCurrentStateLocked();
            }
        }

        public void SetPhase(string phase)
        {
            lock (_controlLock)
            {
                if (_disposed)
                {
                    return;
                }

                _currentPhase = string.IsNullOrWhiteSpace(phase) ? "unknown" : phase;
                if (string.Equals(_currentPhase, "finishing", StringComparison.Ordinal)
                    && _pauseRequested
                    && _state != RenderControlState.Canceled)
                {
                    _pauseRequested = false;
                    _state = RenderControlState.Running;
                    Volatile.Write(ref _isPauseGateClosed, 0);
                    _resumeEvent.Set();
                }
            }
        }

        public async Task WaitIfPausedAtSafeBoundaryAsync(string boundaryPhase, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _isPauseGateClosed) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return;
            }

            lock (_controlLock)
            {
                if (_disposed || !_pauseRequested || _state == RenderControlState.Canceled)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return;
                }

                _currentPhase = boundaryPhase;
                _waitingAtSafeBoundary = true;
                if (_state != RenderControlState.Paused)
                {
                    _state = RenderControlState.Paused;
                    _pausedPhase = boundaryPhase;
                    _pausedWorkers = 0;
                    EmitControlLine($"[CTRL] STATE PAUSED phase={_pausedPhase} workers=0");
                }
            }

            try
            {
                await Task.Run(() =>
                {
                    try
                    {
                        _resumeEvent.Wait(cancellationToken);
                    }
                    catch (ObjectDisposedException)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                }, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                lock (_controlLock)
                {
                    _waitingAtSafeBoundary = false;
                }
            }
        }

        internal void EnterRenderingPhase(
            IReadOnlyList<Process> renderProcesses,
            int workerCount,
            RenderProgressTracker progressTracker)
        {
            lock (_controlLock)
            {
                if (_disposed)
                {
                    return;
                }

                _inRenderingPhase = true;
                _currentPhase = "rendering";
                _registeredWorkerCount = Math.Max(0, workerCount);
                _activeRenderProcesses.Clear();
                for (int i = 0; i < renderProcesses.Count; i++)
                {
                    if (renderProcesses[i] is not null)
                    {
                        _activeRenderProcesses.Add(renderProcesses[i]);
                    }
                }
                _activeProgressTracker = progressTracker;

                if (_pauseRequested && _state != RenderControlState.Canceled)
                {
                    Volatile.Write(ref _isPauseGateClosed, 1);
                    _resumeEvent.Reset();
                    SuspendRegisteredProcessesLocked();
                    _activeProgressTracker.PauseReporting();
                    _state = RenderControlState.Paused;
                    _pausedPhase = "rendering";
                    _pausedWorkers = _registeredWorkerCount;
                    EmitControlLine($"[CTRL] STATE PAUSED phase={_pausedPhase} workers={_pausedWorkers}");
                }
            }
        }

        internal void ExitRenderingPhase()
        {
            lock (_controlLock)
            {
                if (_suspendedProcesses.Count > 0 && _state != RenderControlState.Canceled)
                {
                    ResumeSuspendedProcessesLocked();
                }

                _inRenderingPhase = false;
                _registeredWorkerCount = 0;
                _activeRenderProcesses.Clear();
                _suspendedProcesses.Clear();
                _activeProgressTracker = null;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WaitIfPaused(CancellationToken cancellationToken, bool countAsRenderWorker = false)
        {
            if (Volatile.Read(ref _isPauseGateClosed) != 0)
            {
                WaitIfPausedSlow(cancellationToken, countAsRenderWorker);
            }
        }

        private void WaitIfPausedSlow(CancellationToken cancellationToken, bool countAsRenderWorker)
        {
            if (countAsRenderWorker)
            {
                Interlocked.Increment(ref _parkedWorkerCount);
            }

            try
            {
                _resumeEvent.Wait(cancellationToken);
            }
            catch (ObjectDisposedException)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            finally
            {
                if (countAsRenderWorker)
                {
                    Interlocked.Decrement(ref _parkedWorkerCount);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void BeginPipeWrite() => Interlocked.Increment(ref _inFlightPipeWrites);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EndPipeWrite() => Interlocked.Decrement(ref _inFlightPipeWrites);

        private void SuspendRegisteredProcessesLocked()
        {
            for (int i = 0; i < _activeRenderProcesses.Count; i++)
            {
                var proc = _activeRenderProcesses[i];
                if (_suspendedProcesses.Contains(proc))
                {
                    continue;
                }

                var (success, error) = _suspendProcess(proc);
                if (success)
                {
                    _suspendedProcesses.Add(proc);
                }
                else if (!string.IsNullOrWhiteSpace(error))
                {
                    EmitControlLine($"[CTRL] ERROR Failed to suspend worker process: {error}");
                }
            }
        }

        private void ResumeSuspendedProcessesLocked()
        {
            if (_suspendedProcesses.Count == 0)
            {
                return;
            }

            foreach (var proc in _suspendedProcesses)
            {
                var (_, error) = _resumeProcess(proc);
                if (!string.IsNullOrWhiteSpace(error))
                {
                    EmitControlLine($"[CTRL] ERROR Failed to resume worker process: {error}");
                }
            }

            _suspendedProcesses.Clear();
        }

        private void EmitCurrentStateLocked()
        {
            switch (_state)
            {
                case RenderControlState.Running:
                    EmitControlLine("[CTRL] STATE RUNNING");
                    break;
                case RenderControlState.Pausing:
                    EmitControlLine($"[CTRL] STATE PAUSING reason={_pausingReason}");
                    break;
                case RenderControlState.Paused:
                    EmitControlLine($"[CTRL] STATE PAUSED phase={_pausedPhase} workers={_pausedWorkers}");
                    break;
                case RenderControlState.Canceled:
                    EmitControlLine("[CTRL] STATE CANCELED");
                    break;
            }
        }

        private void EmitControlLine(string line)
        {
            try
            {
                _emitControlLine(line);
            }
            catch
            {
                // Control emission must never crash worker threads
            }
        }

        public void Dispose()
        {
            lock (_controlLock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                Volatile.Write(ref _disposedFlag, true);
                _pauseRequested = false;

                if (_suspendedProcesses.Count > 0 && _state != RenderControlState.Canceled)
                {
                    ResumeSuspendedProcessesLocked();
                }

                _activeRenderProcesses.Clear();
                _suspendedProcesses.Clear();
                _activeProgressTracker = null;

                Volatile.Write(ref _isPauseGateClosed, 0);
                _resumeEvent.Set();
            }

            _resumeEvent.Dispose();
        }
    }
}
