#nullable enable
using System.Diagnostics;

namespace TwitchDownloaderCore.Models.Render
{
    public sealed class FfmpegProcess : Process
    {
        private const int MaxStderrTailLines = 40;
        private readonly object _stderrLock = new();
        private readonly Queue<string> _stderrTail = new(MaxStderrTailLines);

        public string SavePath { get; init; } = string.Empty;

        public void AppendStderrLine(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            lock (_stderrLock)
            {
                if (_stderrTail.Count >= MaxStderrTailLines)
                {
                    _stderrTail.Dequeue();
                }

                _stderrTail.Enqueue(line);
            }
        }

        public string GetStderrSummary()
        {
            lock (_stderrLock)
            {
                return _stderrTail.Count == 0
                    ? string.Empty
                    : string.Join(Environment.NewLine, _stderrTail);
            }
        }
    }
}