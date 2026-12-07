using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using TwitchDownloaderCLI.Models;
using TwitchDownloaderCore.Interfaces;
using TwitchDownloaderCore.Models.Render;
using TwitchDownloaderCore.Rendering;

namespace TwitchDownloaderCLI.Tools
{
    internal class CliTaskProgress : ITaskProgress, IDisposable
    {
        private const string STATUS_PREAMBLE = "[STATUS] - ";
        private const string VERBOSE_LOG_PREAMBLE = "[VERBOSE] - ";
        private const string INFO_LOG_PREAMBLE = "[INFO] - ";
        private const string WARNING_LOG_PREAMBLE = "[WARNING] - ";
        private const string ERROR_LOG_PREAMBLE = "[ERROR] - ";
        private const string FFMPEG_LOG_PREAMBLE = "<FFMPEG> ";

        private string _status;
        private bool _statusIsTemplate;

        private bool _lastWriteHadNewLine = true;
        private int _lastStatusLength;
        private int _lastPercent = -1;
        private TimeSpan _lastTime1 = new(-1);
        private TimeSpan _lastTime2 = new(-1);

        private readonly LogLevel _logLevel;
        private readonly ProgressOutputFormat _progressFormat;
        private readonly Lock _writeLock = new();

        public CliTaskProgress(LogLevel logLevel, ProgressOutputFormat progressFormat = ProgressOutputFormat.Default)
        {
            if ((logLevel & LogLevel.None) == 0)
            {
                _logLevel = logLevel;
            }

            _progressFormat = progressFormat;
        }

        public static ProgressOutputFormat ParseProgressFormat(string value)
        {
            return (value ?? "default").Trim().ToLowerInvariant() switch
            {
                "" or "default" or "status" => ProgressOutputFormat.Default,
                "ffmpeg" or "ffmpeg-stderr" or "stderr" => ProgressOutputFormat.Ffmpeg,
                "ffmpeg-stdout" => ProgressOutputFormat.FfmpegStdout,
                "ffmpeg-progress" or "pipe" or "keyvalue" or "kv" => ProgressOutputFormat.FfmpegProgress,
                _ => throw new NotSupportedException($"Invalid --progress-format '{value}'. Valid values are: default, ffmpeg, ffmpeg-stdout, and ffmpeg-progress.")
            };
        }

        public void SetStatus(string status)
        {
            if ((_logLevel & LogLevel.Status) == 0) return;

            lock (_writeLock)
            {
                _status = status;
                _statusIsTemplate = false;

                WriteNewLineMessage(STATUS_PREAMBLE, status);
            }
        }

        public void SetTemplateStatus([StringSyntax(StringSyntaxAttribute.CompositeFormat)] string statusTemplate, int initialPercent)
        {
            if ((_logLevel & LogLevel.Status) == 0) return;

            lock (_writeLock)
            {
                _status = statusTemplate;
                _statusIsTemplate = true;

                if (!_lastWriteHadNewLine)
                {
                    Console.WriteLine();
                }

                _lastPercent = -1; // Ensure that the progress report runs
                ReportProgress(initialPercent);
            }
        }

        public void SetTemplateStatus([StringSyntax(StringSyntaxAttribute.CompositeFormat)] string statusTemplate, int initialPercent, TimeSpan initialTime1, TimeSpan initialTime2)
        {
            if ((_logLevel & LogLevel.Status) == 0) return;
            if (_progressFormat is ProgressOutputFormat.FfmpegStdout or ProgressOutputFormat.FfmpegProgress) return;

            lock (_writeLock)
            {
                _status = statusTemplate;
                _statusIsTemplate = true;

                if (!_lastWriteHadNewLine)
                {
                    Console.WriteLine();
                }

                _lastPercent = -1; // Ensure that the progress report runs
                ReportProgress(initialPercent, initialTime1, initialTime2);
            }
        }

        public void ReportProgress(int percent)
        {
            if ((_logLevel & LogLevel.Status) == 0) return;

            lock (_writeLock)
            {
                if ((!_lastWriteHadNewLine && _lastPercent == percent)
                    || !_statusIsTemplate)
                {
                    return;
                }

                var status = string.Format(_status, percent);
                _lastStatusLength = WriteSameLineMessage(STATUS_PREAMBLE, status, _lastStatusLength);

                _lastWriteHadNewLine = false;
                _lastPercent = percent;
            }
        }

        public void ReportProgress(int percent, TimeSpan time1, TimeSpan time2)
        {
            if ((_logLevel & LogLevel.Status) == 0) return;
            if (_progressFormat is ProgressOutputFormat.FfmpegStdout or ProgressOutputFormat.FfmpegProgress) return;

            lock (_writeLock)
            {
                if ((!_lastWriteHadNewLine && _lastPercent == percent && _lastTime1 == time1 && _lastTime2 == time2)
                    || !_statusIsTemplate)
                {
                    return;
                }

                var status = string.Format(_status, percent, time1, time2);
                _lastStatusLength = WriteSameLineMessage(STATUS_PREAMBLE, status, _lastStatusLength);

                _lastWriteHadNewLine = false;
                _lastPercent = percent;
                _lastTime1 = time1;
                _lastTime2 = time2;
            }
        }

        public void ReportRenderTelemetry(in RenderTelemetrySnapshot telemetry)
        {
            if (_progressFormat == ProgressOutputFormat.Default)
            {
                return;
            }

            lock (_writeLock)
            {
                switch (_progressFormat)
                {
                    case ProgressOutputFormat.Ffmpeg:
                        Console.Error.WriteLine(RenderProgressTracker.FormatFfmpegStatsLine(in telemetry));
                        break;

                    case ProgressOutputFormat.FfmpegStdout:
                        if (!_lastWriteHadNewLine)
                        {
                            Console.WriteLine();
                        }
                        Console.WriteLine(RenderProgressTracker.FormatFfmpegStatsLine(in telemetry));
                        _lastWriteHadNewLine = true;
                        break;

                    case ProgressOutputFormat.FfmpegProgress:
                        if (!_lastWriteHadNewLine)
                        {
                            Console.WriteLine();
                        }
                        Console.WriteLine(RenderProgressTracker.FormatFfmpegProgressBlock(in telemetry));
                        _lastWriteHadNewLine = true;
                        break;
                }
            }
        }

        public void WriteControlLine(string line)
        {
            lock (_writeLock)
            {
                if (!_lastWriteHadNewLine)
                {
                    Console.Write('\n');
                }

                Console.Write(line);
                Console.Write('\n');
                Console.Out.Flush();
                _lastWriteHadNewLine = true;
            }
        }

        private int WriteSameLineMessage(string preamble, string message, int previousMessageLength)
        {
            var messageLength = preamble.Length + message.Length;
            var padding = messageLength < previousMessageLength ? previousMessageLength - messageLength : 0;
            var sb = new StringBuilder((_lastWriteHadNewLine ? 0 : 1) + messageLength + padding);
            if (!_lastWriteHadNewLine)
            {
                sb.Append('\r');
            }

            sb.Append(preamble);
            sb.Append(message);
            if (padding > 0)
            {
                sb.Append(' ', padding);
            }

            Console.Write(sb.ToString());
            return messageLength;
        }

        public void LogVerbose(string logMessage)
        {
            if ((_logLevel & LogLevel.Verbose) == 0) return;

            lock (_writeLock)
            {
                WriteNewLineMessage(VERBOSE_LOG_PREAMBLE, logMessage);
            }
        }

        public void LogVerbose(DefaultInterpolatedStringHandler logMessage)
        {
            if ((_logLevel & LogLevel.Verbose) == 0) return;

            lock (_writeLock)
            {
                WriteNewLineMessage(VERBOSE_LOG_PREAMBLE, logMessage.ToStringAndClear());
            }
        }

        public void LogInfo(string logMessage)
        {
            if ((_logLevel & LogLevel.Info) == 0) return;

            lock (_writeLock)
            {
                WriteNewLineMessage(INFO_LOG_PREAMBLE, logMessage);
            }
        }

        public void LogInfo(DefaultInterpolatedStringHandler logMessage)
        {
            if ((_logLevel & LogLevel.Info) == 0) return;

            lock (_writeLock)
            {
                WriteNewLineMessage(INFO_LOG_PREAMBLE, logMessage.ToStringAndClear());
            }
        }

        public void LogWarning(string logMessage)
        {
            if ((_logLevel & LogLevel.Warning) == 0) return;

            lock (_writeLock)
            {
                WriteNewLineMessage(WARNING_LOG_PREAMBLE, logMessage);
            }
        }

        public void LogWarning(DefaultInterpolatedStringHandler logMessage)
        {
            if ((_logLevel & LogLevel.Warning) == 0) return;

            lock (_writeLock)
            {
                WriteNewLineMessage(WARNING_LOG_PREAMBLE, logMessage.ToStringAndClear());
            }
        }

        public void LogError(string logMessage)
        {
            if ((_logLevel & LogLevel.Error) == 0) return;

            lock (_writeLock)
            {
                WriteNewLineMessage(ERROR_LOG_PREAMBLE, logMessage);
            }
        }

        public void LogError(DefaultInterpolatedStringHandler logMessage)
        {
            if ((_logLevel & LogLevel.Error) == 0) return;

            lock (_writeLock)
            {
                WriteNewLineMessage(ERROR_LOG_PREAMBLE, logMessage.ToStringAndClear());
            }
        }

        public void LogFfmpeg(string logMessage)
        {
            if ((_logLevel & LogLevel.Ffmpeg) == 0) return;

            lock (_writeLock)
            {
                WriteNewLineMessage(FFMPEG_LOG_PREAMBLE, logMessage);
            }
        }

        private void WriteNewLineMessage(string preamble, string message)
        {
            if (!_lastWriteHadNewLine)
            {
                Console.WriteLine();
            }

            Console.Write(preamble);
            Console.WriteLine(message);
            _lastWriteHadNewLine = true;
        }

        private void CheckLastWriteHadNewLine()
        {
            if (!_lastWriteHadNewLine)
            {
                // Some shells don't like when an application exits without writing a newline to the end of stdout
                Console.WriteLine();
                _lastWriteHadNewLine = true;
            }
        }

        public void Dispose()
        {
            lock (_writeLock)
            {
                CheckLastWriteHadNewLine();
            }

            GC.SuppressFinalize(this);
        }

        ~CliTaskProgress()
        {
            CheckLastWriteHadNewLine();
        }
    }
}