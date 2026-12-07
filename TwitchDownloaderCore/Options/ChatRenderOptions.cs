using SkiaSharp;
using TwitchDownloaderCore.Chat;
using TwitchDownloaderCore.Extensions;
using TwitchDownloaderCore.Models;
using TwitchDownloaderCore.Rendering;
using TwitchDownloaderCore.TwitchObjects;

namespace TwitchDownloaderCore.Options
{
    public class ChatRenderOptions
    {
        public string InputFile { get; set; }
        public string OutputFile { get; set; }
        public SKColor BackgroundColor { get; set; }
        public SKColor AlternateBackgroundColor { get; set; }
        public bool AlternateMessageBackgrounds { get; set; }
        public SKColor HighlightUserColor { get; set; }
        public SKColor MessageColor { get; set; }
        public bool Sharpening { get; set; }
        public int ChatHeight { get; set; }
        public int ChatWidth { get; set; }
        public bool BttvEmotes { get; set; }
        public bool FfzEmotes { get; set; }
        public bool StvEmotes { get; set; }
        public bool Outline { get; set; }
        public double OutlineSize { get; set; }
        public string Font { get; set; }
        public double FontSize { get; set; } = 24.0;
        public SKFontStyle MessageFontStyle { get; set; }
        public SKFontStyle UsernameFontStyle { get; set; }
        public double ReferenceScale => FontSize / 24;
        public int SectionHeight => (int)(40 * ReferenceScale * SectionHeightScale);
        public bool Timestamp { get; set; }
        public int Framerate { get; set; }
        public bool VariableFramerate { get; set; } = false;
        public double UpdateRate { get; set; }
        public int UpdateFrame => Math.Max(1, (int)(UpdateRate * Framerate));
        public bool GenerateMask { get; set; }
        public string MaskFile
        {
            get
            {
                if (OutputFile == "" || GenerateMask == false)
                    return OutputFile;

                string extension = Path.GetExtension(OutputFile)!;
                int extensionIndex = OutputFile!.LastIndexOf(extension, StringComparison.Ordinal);
                return string.Concat(OutputFile.AsSpan(0, extensionIndex), "_mask", extension);
            }
        }
        public string InputArgs { get; set; }
        public string OutputArgs { get; set; }
        public string FfmpegPath { get; set; }
        public string TempFolder { get; set; }
        public bool SubMessages { get; set; }
        public bool ChatBadges { get; set; }
        public string[] HighlightUsersArray { get; set; } = [];
        public string[] IgnoreUsersArray { get; set; } = [];
        public string[] BannedWordsArray { get; set; } = [];
        public double EmoteScale { get; set; } = 1.0;
        public double BadgeScale { get; set; } = 1.0;
        public double EmojiScale { get; set; } = 1.0;
        public double AvatarScale { get; set; } = 1.0;
        public double UsernameFontScale { get; set; } = 1.0;
        public double EffectiveUsernameFontSize => FontSize * (UsernameFontScale > 0 ? UsernameFontScale : 1.0);
        public double VerticalSpacingScale { get; set; } = 1.0;
        public double SidePaddingScale { get; set; } = 1.0;
        public double SectionHeightScale { get; set; } = 1.0;
        public double WordSpacingScale { get; set; } = 1.0;
        public double EmoteSpacingScale { get; set; } = 1.0;
        public double AccentStrokeScale { get; set; } = 1.0;
        public double AccentIndentScale { get; set; } = 1.0;
        public ChatBadgeType ChatBadgeMask { get; set; } = 0;
        public int StartOverride { get; set; } = -1;
        public int EndOverride { get; set; } = -1;
        public int SidePadding => (int)(6 * ReferenceScale * SidePaddingScale);
        public int VerticalPadding => (int)(24 * ReferenceScale * VerticalSpacingScale);
        public int WordSpacing => (int)(6 * ReferenceScale * WordSpacingScale);
        public int EmoteSpacing => (int)(6 * ReferenceScale * EmoteSpacingScale);
        public int AccentStrokeWidth => (int)(8 * ReferenceScale * AccentStrokeScale);
        public int AccentIndentWidth => (int)(32 * ReferenceScale * AccentIndentScale);
        public bool Offline { get; set; }
        public bool BlockArtPreWrap { get; set; } = false;
        public double BlockArtPreWrapWidth { get; set; }
        public float BlockArtCharWidth { get; set; }
        public bool AllowUnlistedEmotes { get; set; } = true;
        public bool DisperseCommentOffsets { get; set; } = true;
        public bool SkipDriveWaiting { get; set; } = false;
        public EmojiVendor EmojiVendor { get; set; } = EmojiVendor.GoogleNotoColor;
        public int[] TimestampWidths { get; set; }
        public bool AdjustUsernameVisibility { get; set; }
        public Func<FileInfo, FileInfo> FileCollisionCallback { get; set; } = info => info;
        public bool RenderUserAvatars { get; set; } = false;
        /// <summary>How much decoded off screen imagery to retain before releasing the least recently drawn.</summary>
        /// <remarks>Excludes what is currently on screen, which must be decoded to be drawn and is never released.</remarks>
        public int ImageCacheMb { get; set; } = 256;
        /// <summary>Cap on a chat GIF's height, as a percentage of the chat height. 100 lets one fill the chat.</summary>
        /// <remarks>Oversized messages are clipped at the top of the frame, so this is a readability choice rather than a limit.</remarks>
        public int GifMaxHeightPercent { get; set; } = 33;
        /// <summary>Render GIFs posted in chat as a full width image. Unresolvable GIFs stay as their bracketed alt text.</summary>
        public bool GiphyGifs { get; set; } = true;
        /// <summary>Number of parallel FFmpeg encoding segments to run simultaneously. 0 = automatic scaling based on CPU core count, 1 = single-process rendering.</summary>
        public int ParallelJobs { get; set; } = 0;
        /// <summary>Optional IPC pause/resume/cancel execution controller attached by external hosts.</summary>
        public RenderExecutionController ExecutionController { get; set; }

        // v2.0-extended Broadcast & Chat Event Options
        public OverlayWidgetMode PredictionMode { get; set; } = OverlayWidgetMode.StickyTop;
        public OverlayWidgetMode PollMode { get; set; } = OverlayWidgetMode.StickyTop;
        public OverlayWidgetMode PinnedChatMode { get; set; } = OverlayWidgetMode.StickyTop;
        public OverlayWidgetMode HypeTrainMode { get; set; } = OverlayWidgetMode.ChatScroll;
        public ModerationDisplayMode ModerationMode { get; set; } = ModerationDisplayMode.Strikethrough;
        public bool ShowModerationNotices { get; set; } = true;
        public bool EnableClearAll { get; set; } = false;
        public bool ShowRoomstateNotices { get; set; } = true;
        public bool RenderReplies { get; set; } = true;
        public bool HighlightFirstTimeChatter { get; set; } = true;
        public bool RenderAnnouncements { get; set; } = true;
        public bool RenderRaidNotices { get; set; } = true;
        public bool RenderChannelPointRedemptions { get; set; } = true;
        public bool RenderHypeChat { get; set; } = true;
        public bool RenderPowerUps { get; set; } = true;
        public bool RenderSharedChatBadge { get; set; } = true;

        public static SKFontStyle ParseFontStyle(string style, string optionLabel = null, bool throwOnInvalid = false)
        {
            return (style ?? "normal").Trim().ToLowerInvariant() switch
            {
                "normal" => SKFontStyle.Normal,
                "bold" => SKFontStyle.Bold,
                "italic" or "italics" => SKFontStyle.Italic,
                "bolditalic" or "bolditalics" => SKFontStyle.BoldItalic,
                _ => throwOnInvalid
                    ? throw new NotSupportedException($"Invalid {optionLabel ?? "font style"}. Valid values are: normal, bold, italic, and bolditalic.")
                    : SKFontStyle.Normal
            };
        }

        public static string NormalizeFontStyleName(string style)
        {
            return style?.Trim().ToLowerInvariant() switch
            {
                "bold" => "Bold",
                "italic" or "italics" => "Italic",
                "bolditalic" or "bolditalics" => "BoldItalic",
                _ => "Normal"
            };
        }

        public static EmojiVendor ParseEmojiVendor(string vendor)
        {
            return (vendor ?? "notocolor").Trim().ToLowerInvariant() switch
            {
                "twitter" or "twemoji" => EmojiVendor.TwitterTwemoji,
                "google" or "notocolor" => EmojiVendor.GoogleNotoColor,
                "system" or "none" => EmojiVendor.None,
                _ => throw new NotSupportedException("Invalid emoji vendor. Valid values are: 'twitter' / 'twemoji', 'google' / 'notocolor', and 'system' / 'none'")
            };
        }

        public static OverlayWidgetMode ParseOverlayWidgetMode(string value, string optionName)
        {
            return (value ?? "sticky").Trim().ToLowerInvariant() switch
            {
                "sticky" or "stickytop" or "top" => OverlayWidgetMode.StickyTop,
                "scroll" or "chat" or "chatscroll" => OverlayWidgetMode.ChatScroll,
                "off" or "none" or "false" or "disabled" => OverlayWidgetMode.Off,
                _ => throw new NotSupportedException($"Invalid {optionName} '{value}'. Valid values are: sticky, scroll, and off.")
            };
        }

        public static OverlayWidgetMode ParseOverlayWidgetSelection(int selectedIndex, OverlayWidgetMode fallback)
        {
            return selectedIndex switch
            {
                0 => OverlayWidgetMode.StickyTop,
                1 => OverlayWidgetMode.ChatScroll,
                2 => OverlayWidgetMode.Off,
                _ => fallback
            };
        }

        public static ModerationDisplayMode ParseModerationMode(string value)
        {
            return (value ?? "strikethrough").Trim().ToLowerInvariant() switch
            {
                "strikethrough" or "strike" or "dim" => ModerationDisplayMode.Strikethrough,
                "deleted" or "replacedeleted" or "replace" => ModerationDisplayMode.ReplaceDeleted,
                "hide" or "hidden" or "remove" => ModerationDisplayMode.Hide,
                "off" or "none" or "false" or "ignore" => ModerationDisplayMode.Off,
                _ => throw new NotSupportedException($"Invalid --moderation-mode '{value}'. Valid values are: strikethrough, deleted, hide, and off.")
            };
        }

        public static ModerationDisplayMode ParseModerationSelection(int selectedIndex)
        {
            return selectedIndex switch
            {
                0 => ModerationDisplayMode.Strikethrough,
                1 => ModerationDisplayMode.ReplaceDeleted,
                2 => ModerationDisplayMode.Hide,
                3 => ModerationDisplayMode.Off,
                _ => ModerationDisplayMode.Strikethrough
            };
        }

        public static string[] ParseCsvList(string csv)
        {
            return string.IsNullOrWhiteSpace(csv)
                ? []
                : csv.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        }

        public bool EnsureEvenDimensions()
        {
            bool adjusted = false;
            if (ChatHeight % 2 != 0)
            {
                ChatHeight++;
                adjusted = true;
            }
            if (ChatWidth % 2 != 0)
            {
                ChatWidth++;
                adjusted = true;
            }
            return adjusted;
        }
    }
}
