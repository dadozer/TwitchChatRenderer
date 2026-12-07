using CommandLine;

namespace TwitchDownloaderCLI.Modes.Arguments
{
    [Verb("chatpreview", HelpText = "Generates a static image or short video preview of rendered chat")]
    internal sealed class ChatPreviewArgs : ChatRenderBaseArgs
    {
        [Option('i', "input", Required = false, HelpText = "Path to JSON chat file input. If omitted, uses the built-in sample chat dataset.")]
        public override string InputFile { get; set; }

        [Option("type", Default = "auto", HelpText = "Preview output type: 'auto' (inferred from output extension, default video), 'image', or 'video'.")]
        public string PreviewType { get; set; }

        [Option("at", Default = "25%", HelpText = "Preview position within the output render range: percentage (e.g. '25%'), timestamp (e.g. '450s', '12m30s', '00:12:30'), or 'auto' (scans for an active chat moment).")]
        public string At { get; set; }

        [Option("duration", Default = "5s", HelpText = "Duration of the video preview clip (e.g. '5s', '3500ms', '0:05'). Ignored for static image previews.")]
        public string Duration { get; set; }

        [Option("raw-alpha", Default = false, HelpText = "For static image previews with transparent settings, preserve raw alpha transparency instead of compositing the dark alpha preview checkerboard.")]
        public bool RawAlpha { get; set; }

        [Option("image-quality", Default = 95, HelpText = "Encoding quality (1-100) for JPEG or WebP static image previews.")]
        public int ImageQuality { get; set; }
    }
}
