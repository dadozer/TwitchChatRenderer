using CommandLine;

namespace TwitchDownloaderCLI.Modes.Arguments
{
    [Verb("chatrender", HelpText = "Renders a chat JSON as a video")]
    internal sealed class ChatRenderArgs : ChatRenderBaseArgs
    {
        [Option('i', "input", Required = true, HelpText = "Path to JSON chat file input.")]
        public override string InputFile { get; set; }
    }
}