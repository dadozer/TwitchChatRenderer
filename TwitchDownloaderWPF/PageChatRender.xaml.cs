using FontAwesome5;
using HandyControl.Controls;
using Microsoft.Win32;
using SkiaSharp;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Threading;
using TwitchDownloaderCore;
using TwitchDownloaderCore.Chat;
using TwitchDownloaderCore.Models;
using TwitchDownloaderCore.Options;
using TwitchDownloaderCore.Rendering;
using TwitchDownloaderCore.Rendering.Encoding;
using TwitchDownloaderCore.TwitchObjects;
using TwitchDownloaderWPF.Extensions;
using TwitchDownloaderWPF.Models;
using TwitchDownloaderWPF.Properties;
using TwitchDownloaderWPF.Services;
using TwitchDownloaderWPF.Utils;
using WpfAnimatedGif;
using MessageBox = System.Windows.MessageBox;
using TextBox = System.Windows.Controls.TextBox;

namespace TwitchDownloaderWPF
{
    /// <summary>
    /// Interaction logic for PageChatRender.xaml
    /// </summary>
    public partial class PageChatRender : Page
    {
        public List<string> ffmpegLog = [];
        public SKFontManager fontManager = SKFontManager.CreateDefault();
        public string[] FileNames = [];
        private CancellationTokenSource _cancellationTokenSource;
        private WriteableBitmap _previewBitmap;
        private CancellationTokenSource _previewCts;
        private DispatcherTimer _previewDebounceTimer;
        private DispatcherTimer _previewPlaybackTimer;
        private readonly Stopwatch _previewPlaybackWatch = new();
        private PreviewFrameSequence _previewSequence;
        private SKBitmap _lastBlittedSequenceBitmap;
        private ChatRoot _cachedPreviewChatRoot;
        private string _cachedPreviewJsonPath;
        private string _previewPositionSpec = "25%";
        private ResolvedPreviewWindow _lastPreviewWindow;
        private bool _isClipPreviewMode;
        private bool _isPlayingPreview;
        private bool _isScrubbingSlider;
        private bool _isUpdatingPreviewControls;
        private bool _isLoadingPreview;
        private int _previewGenerationId;
        private WindowPreviewInspector _previewInspector;
        private bool _isLoadingSettings;
        private int _pendingPercent = -1;
        private string _pendingStatus;

        public PageChatRender()
        {
            InitializeComponent();
        }

        private void btnBrowse_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.Filter = "JSON Files | *.json;*.json.gz";
            openFileDialog.Multiselect = true;

            if (openFileDialog.ShowDialog() == false)
            {
                return;
            }

            FileNames = openFileDialog.FileNames;
            textJson.Text = string.Join("&&", FileNames);
            UpdateActionButtons(false);
        }

        private void UpdateActionButtons(bool isRendering)
        {
            if (isRendering)
            {
                SplitBtnRender.Visibility = Visibility.Collapsed;
                BtnCancel.Visibility = Visibility.Visible;
                return;
            }

            SplitBtnRender.Visibility = Visibility.Visible;
            MenuItemPartialRender.IsEnabled = FileNames.Length <= 1;
            BtnCancel.Visibility = Visibility.Collapsed;
        }

        public ChatRenderOptions GetOptions(string filename, string inputFile = null)
        {
            SKColor backgroundColor = new(colorBackground.SelectedColor.Value.R, colorBackground.SelectedColor.Value.G, colorBackground.SelectedColor.Value.B, colorBackground.SelectedColor.Value.A);
            SKColor altBackgroundColor = new(colorAlternateBackground.SelectedColor.Value.R, colorAlternateBackground.SelectedColor.Value.G, colorAlternateBackground.SelectedColor.Value.B, colorAlternateBackground.SelectedColor.Value.A);
            SKColor messageColor = new(colorFont.SelectedColor.Value.R, colorFont.SelectedColor.Value.G, colorFont.SelectedColor.Value.B);
            SKColor highlightUsersColor = new(colorHighlightUsers.SelectedColor.Value.R, colorHighlightUsers.SelectedColor.Value.G, colorHighlightUsers.SelectedColor.Value.B, colorHighlightUsers.SelectedColor.Value.A);
            ChatRenderOptions options = new()
            {
                OutputFile = filename,
                InputFile = inputFile ?? textJson.Text,
                BackgroundColor = backgroundColor,
                AlternateBackgroundColor = altBackgroundColor,
                AlternateMessageBackgrounds = checkAlternateMessageBackgrounds.IsChecked.GetValueOrDefault(),
                ChatHeight = int.Parse(textHeight.Text),
                ChatWidth = int.Parse(textWidth.Text),
                BttvEmotes = checkBTTV.IsChecked.GetValueOrDefault(),
                FfzEmotes = checkFFZ.IsChecked.GetValueOrDefault(),
                StvEmotes = checkSTV.IsChecked.GetValueOrDefault(),
                Outline = checkOutline.IsChecked.GetValueOrDefault(),
                Font = (string)comboFont.SelectedItem,
                FontSize = numFontSize.Value,
                UpdateRate = double.Parse(textUpdateTime.Text, CultureInfo.CurrentCulture),
                EmoteScale = double.Parse(textEmoteScale.Text, CultureInfo.CurrentCulture),
                BadgeScale = double.Parse(textBadgeScale.Text, CultureInfo.CurrentCulture),
                EmojiScale = double.Parse(textEmojiScale.Text, CultureInfo.CurrentCulture),
                AvatarScale = double.Parse(textAvatarScale.Text, CultureInfo.CurrentCulture),
                SidePaddingScale = double.Parse(textSidePaddingScale.Text, CultureInfo.CurrentCulture),
                SectionHeightScale = double.Parse(textSectionHeightScale.Text, CultureInfo.CurrentCulture),
                WordSpacingScale = double.Parse(textWordSpaceScale.Text, CultureInfo.CurrentCulture),
                EmoteSpacingScale = double.Parse(textEmoteSpaceScale.Text, CultureInfo.CurrentCulture),
                AccentIndentScale = double.Parse(textAccentIndentScale.Text, CultureInfo.CurrentCulture),
                AccentStrokeScale = double.Parse(textAccentStrokeScale.Text, CultureInfo.CurrentCulture),
                VerticalSpacingScale = double.Parse(textVerticalScale.Text, CultureInfo.CurrentCulture),
                UsernameFontScale = double.Parse(textUsernameScale.Text, CultureInfo.CurrentCulture),
                HighlightUserColor = highlightUsersColor,
                HighlightUsersArray = ChatRenderOptions.ParseCsvList(textHighlightUsersList.Text),
                IgnoreUsersArray = ChatRenderOptions.ParseCsvList(textIgnoreUsersList.Text),
                BannedWordsArray = ChatRenderOptions.ParseCsvList(textBannedWordsList.Text),
                Timestamp = checkTimestamp.IsChecked.GetValueOrDefault(),
                MessageColor = messageColor,
                Framerate = int.Parse(textFramerate.Text),
                ParallelJobs = (int)numParallelJobs.Value,
                Sharpening = CheckRenderSharpening.IsChecked == true,
                InputArgs = textFfmpegInput.Text,
                OutputArgs = textFfmpegOutput.Text,
                MessageFontStyle = ChatRenderOptions.ParseFontStyle(comboFontStyle.SelectedItem as string),
                UsernameFontStyle = SKFontStyle.Bold,
                GenerateMask = checkMask.IsChecked.GetValueOrDefault(),
                OutlineSize = 4 * double.Parse(textOutlineScale.Text, CultureInfo.CurrentCulture),
                FfmpegPath = File.Exists("ffmpeg.exe") ? Path.GetFullPath("ffmpeg.exe") : "ffmpeg",
                TempFolder = Settings.Default.TempPath,
                SubMessages = checkSub.IsChecked.GetValueOrDefault(),
                ChatBadges = checkBadge.IsChecked.GetValueOrDefault(),
                Offline = checkOffline.IsChecked.GetValueOrDefault(),
                RenderUserAvatars = checkRenderAvatars.IsChecked.GetValueOrDefault(),
                GiphyGifs = checkGiphyGifs.IsChecked.GetValueOrDefault(),
                GifMaxHeightPercent = Math.Clamp(int.Parse(textGifMaxHeight.Text), 1, 100),
                ImageCacheMb = Math.Max(16, int.Parse(textImageCacheMb.Text)),
                AllowUnlistedEmotes = true,
                DisperseCommentOffsets = checkDispersion.IsChecked.GetValueOrDefault(),
                AdjustUsernameVisibility = checkAdjustUsernameVisibility.IsChecked.GetValueOrDefault(),
                PredictionMode = ChatRenderOptions.ParseOverlayWidgetSelection(comboPredictionMode.SelectedIndex, OverlayWidgetMode.StickyTop),
                PollMode = ChatRenderOptions.ParseOverlayWidgetSelection(comboPollMode.SelectedIndex, OverlayWidgetMode.StickyTop),
                PinnedChatMode = ChatRenderOptions.ParseOverlayWidgetSelection(comboPinnedChatMode.SelectedIndex, OverlayWidgetMode.StickyTop),
                HypeTrainMode = ChatRenderOptions.ParseOverlayWidgetSelection(comboHypeTrainMode.SelectedIndex, OverlayWidgetMode.ChatScroll),
                ModerationMode = ChatRenderOptions.ParseModerationSelection(comboModerationMode.SelectedIndex),
                ShowModerationNotices = checkModerationNotices.IsChecked.GetValueOrDefault(true),
                EnableClearAll = checkClearAll.IsChecked.GetValueOrDefault(false),
                ShowRoomstateNotices = checkRoomstateNotices.IsChecked.GetValueOrDefault(true),
                RenderReplies = checkReplies.IsChecked.GetValueOrDefault(true),
                HighlightFirstTimeChatter = checkFirstChatter.IsChecked.GetValueOrDefault(true),
                RenderAnnouncements = checkAnnouncements.IsChecked.GetValueOrDefault(true),
                RenderRaidNotices = checkRaids.IsChecked.GetValueOrDefault(true),
                RenderChannelPointRedemptions = checkChannelPoints.IsChecked.GetValueOrDefault(true),
                RenderHypeChat = checkHypeChat.IsChecked.GetValueOrDefault(true),
                RenderPowerUps = checkPowerUps.IsChecked.GetValueOrDefault(true),
                RenderSharedChatBadge = checkSharedChatBadge.IsChecked.GetValueOrDefault(true),
            };
            if (RadioEmojiNotoColor.IsChecked == true)
                options.EmojiVendor = EmojiVendor.GoogleNotoColor;
            else if (RadioEmojiTwemoji.IsChecked == true)
                options.EmojiVendor = EmojiVendor.TwitterTwemoji;
            else if (RadioEmojiNone.IsChecked == true)
                options.EmojiVendor = EmojiVendor.None;
            foreach (var item in comboBadges.SelectedItems)
            {
                options.ChatBadgeMask += (int)((CheckComboBoxItem)item).Tag;
            }

            return options;
        }

        private void LoadSettings()
        {
            _isLoadingSettings = true;
            try
            {
                comboFont.SelectedItem = Settings.Default.Font;
                checkOutline.IsChecked = Settings.Default.Outline;
                checkTimestamp.IsChecked = Settings.Default.Timestamp;
                colorBackground.SelectedColor = System.Windows.Media.Color.FromArgb(Settings.Default.BackgroundColorA, Settings.Default.BackgroundColorR, Settings.Default.BackgroundColorG, Settings.Default.BackgroundColorB);
                colorAlternateBackground.SelectedColor = System.Windows.Media.Color.FromArgb(Settings.Default.AlternateBackgroundColorA, Settings.Default.AlternateBackgroundColorR, Settings.Default.AlternateBackgroundColorG, Settings.Default.AlternateBackgroundColorB);
                checkFFZ.IsChecked = Settings.Default.FFZEmotes;
                checkBTTV.IsChecked = Settings.Default.BTTVEmotes;
                checkSTV.IsChecked = Settings.Default.STVEmotes;
                textHeight.Text = Settings.Default.Height.ToString();
                textWidth.Text = Settings.Default.Width.ToString();
                numFontSize.Value = Settings.Default.FontSize;
                comboFontStyle.SelectedItem = ChatRenderOptions.NormalizeFontStyleName(Settings.Default.FontStyle);
                textUpdateTime.Text = Settings.Default.UpdateTime.ToString("0.0#");
                colorFont.SelectedColor = System.Windows.Media.Color.FromRgb(Settings.Default.FontColorR, Settings.Default.FontColorG, Settings.Default.FontColorB);
                textFramerate.Text = Settings.Default.Framerate.ToString();
                numParallelJobs.Value = Settings.Default.ParallelJobs;
                checkMask.IsChecked = Settings.Default.GenerateMask;
                CheckRenderSharpening.IsChecked = Settings.Default.ChatRenderSharpening;
                checkSub.IsChecked = Settings.Default.SubMessages;
                checkBadge.IsChecked = Settings.Default.ChatBadges;
                textEmoteScale.Text = Settings.Default.EmoteScale.ToString("0.0#");
                textEmojiScale.Text = Settings.Default.EmojiScale.ToString("0.0#");
                textBadgeScale.Text = Settings.Default.BadgeScale.ToString("0.0#");
                textAvatarScale.Text = Settings.Default.AvatarScale.ToString("0.0#");
                textVerticalScale.Text = Settings.Default.VerticalSpacingScale.ToString("0.0#");
                textUsernameScale.Text = Settings.Default.UsernameFontScale.ToString("0.0#");
                textSidePaddingScale.Text = Settings.Default.LeftSpacingScale.ToString("0.0#");
                textSectionHeightScale.Text = Settings.Default.SectionHeightScale.ToString("0.0#");
                textWordSpaceScale.Text = Settings.Default.WordSpacingScale.ToString("0.0#");
                textEmoteSpaceScale.Text = Settings.Default.EmoteSpacingScale.ToString("0.0#");
                textAccentStrokeScale.Text = Settings.Default.AccentStrokeScale.ToString("0.0#");
                textAccentIndentScale.Text = Settings.Default.AccentIndentScale.ToString("0.0#");
                textOutlineScale.Text = Settings.Default.OutlineScale.ToString("0.0#");
                textIgnoreUsersList.Text = Settings.Default.IgnoreUsersList;
                textHighlightUsersList.Text = Settings.Default.HighlightUsersList;
                colorHighlightUsers.SelectedColor = System.Windows.Media.Color.FromArgb(Settings.Default.HighlightUsersColorA, Settings.Default.HighlightUsersColorR, Settings.Default.HighlightUsersColorG, Settings.Default.HighlightUsersColorB);
                textBannedWordsList.Text = Settings.Default.BannedWordsList;
                checkOffline.IsChecked = Settings.Default.Offline;
                checkRenderAvatars.IsChecked = Settings.Default.RenderUserAvatars;
                checkGiphyGifs.IsChecked = Settings.Default.GiphyGifs;
                textGifMaxHeight.Text = Settings.Default.GifMaxHeightPercent.ToString();
                textImageCacheMb.Text = Settings.Default.ImageCacheMb.ToString();
                checkDispersion.IsChecked = Settings.Default.DisperseCommentOffsets;
                checkAlternateMessageBackgrounds.IsChecked = Settings.Default.AlternateMessageBackgrounds;
                checkAdjustUsernameVisibility.IsChecked = Settings.Default.AdjustUsernameVisibility;
                RadioEmojiNotoColor.IsChecked = (EmojiVendor)Settings.Default.RenderEmojiVendor == EmojiVendor.GoogleNotoColor;
                RadioEmojiTwemoji.IsChecked = (EmojiVendor)Settings.Default.RenderEmojiVendor == EmojiVendor.TwitterTwemoji;
                RadioEmojiNone.IsChecked = (EmojiVendor)Settings.Default.RenderEmojiVendor == EmojiVendor.None;

                comboPredictionMode.SelectedIndex = Math.Clamp(Settings.Default.PredictionMode, 0, 2);
                comboPollMode.SelectedIndex = Math.Clamp(Settings.Default.PollMode, 0, 2);
                comboPinnedChatMode.SelectedIndex = Math.Clamp(Settings.Default.PinnedChatMode, 0, 2);
                comboHypeTrainMode.SelectedIndex = Math.Clamp(Settings.Default.HypeTrainMode, 0, 2);
                comboModerationMode.SelectedIndex = Math.Clamp(Settings.Default.ModerationMode, 0, 3);
                checkModerationNotices.IsChecked = Settings.Default.ShowModerationNotices;
                checkClearAll.IsChecked = Settings.Default.EnableClearAll;
                checkRoomstateNotices.IsChecked = Settings.Default.ShowRoomstateNotices;
                checkReplies.IsChecked = Settings.Default.RenderReplies;
                checkFirstChatter.IsChecked = Settings.Default.HighlightFirstTimeChatter;
                checkAnnouncements.IsChecked = Settings.Default.RenderAnnouncements;
                checkRaids.IsChecked = Settings.Default.RenderRaidNotices;
                checkChannelPoints.IsChecked = Settings.Default.RenderChannelPointRedemptions;
                checkHypeChat.IsChecked = Settings.Default.RenderHypeChat;
                checkPowerUps.IsChecked = Settings.Default.RenderPowerUps;
                checkSharedChatBadge.IsChecked = Settings.Default.RenderSharedChatBadge;

                comboBadges.SelectedItems.Clear();
                var badgeMask = (ChatBadgeType)Settings.Default.ChatBadgeMask;
                foreach (CheckComboBoxItem item in comboBadges.Items)
                {
                    if (badgeMask.HasFlag((Enum)item.Tag))
                    {
                        comboBadges.SelectedItems.Add(item);
                    }
                }

                foreach (VideoContainer container in comboFormat.Items)
                {
                    if (container.Name == Settings.Default.VideoContainer)
                    {
                        comboFormat.SelectedItem = container;

                        comboCodec.Items.Clear();
                        foreach (Codec codec in container.SupportedCodecs)
                        {
                            comboCodec.Items.Add(codec);
                            if (codec.Name == Settings.Default.VideoCodec)
                            {
                                comboCodec.SelectedItem = codec;
                            }
                        }

                        break;
                    }
                }

                LoadFfmpegArgs();
            }
            catch { }
            finally
            {
                _isLoadingSettings = false;
                SchedulePreviewRefresh(immediate: true);
            }
        }

        private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            e.Handled = true;
        }

        private void ComboCodec_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (comboCodec.SelectedItem != null)
            {
                LoadFfmpegArgs();
            }
        }

        private void ComboFormat_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            VideoContainer currentContainer = (VideoContainer)comboFormat.SelectedItem;
            comboCodec.Items.Clear();
            foreach (Codec codec in currentContainer.SupportedCodecs)
            {
                comboCodec.Items.Add(codec);
                if (Settings.Default.VideoCodec == codec.Name)
                {
                    comboCodec.SelectedItem = codec;
                }
            }

            if (comboCodec.SelectedItem == null)
            {
                comboCodec.SelectedIndex = 0;
            }
        }

        public void SaveSettings()
        {
            Settings.Default.Font = comboFont.SelectedItem.ToString();
            Settings.Default.FontStyle = ChatRenderOptions.NormalizeFontStyleName(comboFontStyle.SelectedItem as string);
            Settings.Default.Outline = checkOutline.IsChecked.GetValueOrDefault();
            Settings.Default.Timestamp = checkTimestamp.IsChecked.GetValueOrDefault();
            Settings.Default.BackgroundColorR = colorBackground.SelectedColor.GetValueOrDefault().R;
            Settings.Default.BackgroundColorG = colorBackground.SelectedColor.GetValueOrDefault().G;
            Settings.Default.BackgroundColorB = colorBackground.SelectedColor.GetValueOrDefault().B;
            Settings.Default.BackgroundColorA = colorBackground.SelectedColor.GetValueOrDefault().A;
            Settings.Default.AlternateBackgroundColorR = colorAlternateBackground.SelectedColor.GetValueOrDefault().R;
            Settings.Default.AlternateBackgroundColorG = colorAlternateBackground.SelectedColor.GetValueOrDefault().G;
            Settings.Default.AlternateBackgroundColorB = colorAlternateBackground.SelectedColor.GetValueOrDefault().B;
            Settings.Default.AlternateBackgroundColorA = colorAlternateBackground.SelectedColor.GetValueOrDefault().A;
            Settings.Default.FFZEmotes = checkFFZ.IsChecked.GetValueOrDefault();
            Settings.Default.BTTVEmotes = checkBTTV.IsChecked.GetValueOrDefault();
            Settings.Default.STVEmotes = checkSTV.IsChecked.GetValueOrDefault();
            Settings.Default.FontColorR = colorFont.SelectedColor.GetValueOrDefault().R;
            Settings.Default.FontColorG = colorFont.SelectedColor.GetValueOrDefault().G;
            Settings.Default.FontColorB = colorFont.SelectedColor.GetValueOrDefault().B;
            Settings.Default.GenerateMask = checkMask.IsChecked.GetValueOrDefault();
            Settings.Default.ChatRenderSharpening = CheckRenderSharpening.IsChecked.GetValueOrDefault();
            Settings.Default.SubMessages = checkSub.IsChecked.GetValueOrDefault();
            Settings.Default.ChatBadges = checkBadge.IsChecked.GetValueOrDefault();
            Settings.Default.Offline = checkOffline.IsChecked.GetValueOrDefault();
            Settings.Default.RenderUserAvatars = checkRenderAvatars.IsChecked.GetValueOrDefault();
            Settings.Default.GiphyGifs = checkGiphyGifs.IsChecked.GetValueOrDefault();
            Settings.Default.DisperseCommentOffsets = checkDispersion.IsChecked.GetValueOrDefault();
            Settings.Default.AlternateMessageBackgrounds = checkAlternateMessageBackgrounds.IsChecked.GetValueOrDefault();
            Settings.Default.AdjustUsernameVisibility = checkAdjustUsernameVisibility.IsChecked.GetValueOrDefault();
            Settings.Default.PredictionMode = Math.Clamp(comboPredictionMode.SelectedIndex, 0, 2);
            Settings.Default.PollMode = Math.Clamp(comboPollMode.SelectedIndex, 0, 2);
            Settings.Default.PinnedChatMode = Math.Clamp(comboPinnedChatMode.SelectedIndex, 0, 2);
            Settings.Default.HypeTrainMode = Math.Clamp(comboHypeTrainMode.SelectedIndex, 0, 2);
            Settings.Default.ModerationMode = Math.Clamp(comboModerationMode.SelectedIndex, 0, 3);
            Settings.Default.ShowModerationNotices = checkModerationNotices.IsChecked.GetValueOrDefault(true);
            Settings.Default.EnableClearAll = checkClearAll.IsChecked.GetValueOrDefault(false);
            Settings.Default.ShowRoomstateNotices = checkRoomstateNotices.IsChecked.GetValueOrDefault(true);
            Settings.Default.RenderReplies = checkReplies.IsChecked.GetValueOrDefault(true);
            Settings.Default.HighlightFirstTimeChatter = checkFirstChatter.IsChecked.GetValueOrDefault(true);
            Settings.Default.RenderAnnouncements = checkAnnouncements.IsChecked.GetValueOrDefault(true);
            Settings.Default.RenderRaidNotices = checkRaids.IsChecked.GetValueOrDefault(true);
            Settings.Default.RenderChannelPointRedemptions = checkChannelPoints.IsChecked.GetValueOrDefault(true);
            Settings.Default.RenderHypeChat = checkHypeChat.IsChecked.GetValueOrDefault(true);
            Settings.Default.RenderPowerUps = checkPowerUps.IsChecked.GetValueOrDefault(true);
            Settings.Default.RenderSharedChatBadge = checkSharedChatBadge.IsChecked.GetValueOrDefault(true);
            if (comboFormat.SelectedItem != null)
            {
                Settings.Default.VideoContainer = ((VideoContainer)comboFormat.SelectedItem).Name;
            }
            if (comboCodec.SelectedItem != null)
            {
                Settings.Default.VideoCodec = ((Codec)comboCodec.SelectedItem).Name;
            }
            Settings.Default.IgnoreUsersList = string.Join(",", ChatRenderOptions.ParseCsvList(textIgnoreUsersList.Text));
            Settings.Default.HighlightUsersList = string.Join(",", ChatRenderOptions.ParseCsvList(textHighlightUsersList.Text));
            Settings.Default.HighlightUsersColorR = colorHighlightUsers.SelectedColor.GetValueOrDefault().R;
            Settings.Default.HighlightUsersColorG = colorHighlightUsers.SelectedColor.GetValueOrDefault().G;
            Settings.Default.HighlightUsersColorB = colorHighlightUsers.SelectedColor.GetValueOrDefault().B;
            Settings.Default.HighlightUsersColorA = colorHighlightUsers.SelectedColor.GetValueOrDefault().A;
            Settings.Default.BannedWordsList = string.Join(",", ChatRenderOptions.ParseCsvList(textBannedWordsList.Text));
            if (RadioEmojiNotoColor.IsChecked == true)
                Settings.Default.RenderEmojiVendor = (int)EmojiVendor.GoogleNotoColor;
            else if (RadioEmojiTwemoji.IsChecked == true)
                Settings.Default.RenderEmojiVendor = (int)EmojiVendor.TwitterTwemoji;
            else if (RadioEmojiNone.IsChecked == true)
                Settings.Default.RenderEmojiVendor = (int)EmojiVendor.None;
            int newMask = 0;
            foreach (var item in comboBadges.SelectedItems)
            {
                newMask += (int)((CheckComboBoxItem)item).Tag;
            }
            Settings.Default.ChatBadgeMask = newMask;

            try
            {
                Settings.Default.Height = int.Parse(textHeight.Text);
                Settings.Default.Width = int.Parse(textWidth.Text);
                Settings.Default.FontSize = (float)numFontSize.Value;
                Settings.Default.UpdateTime = double.Parse(textUpdateTime.Text, CultureInfo.CurrentCulture);
                Settings.Default.Framerate = int.Parse(textFramerate.Text);
                Settings.Default.ParallelJobs = (int)numParallelJobs.Value;
                Settings.Default.GifMaxHeightPercent = Math.Clamp(int.Parse(textGifMaxHeight.Text), 1, 100);
                Settings.Default.ImageCacheMb = Math.Max(16, int.Parse(textImageCacheMb.Text));
                Settings.Default.EmoteScale = double.Parse(textEmoteScale.Text, CultureInfo.CurrentCulture);
                Settings.Default.EmojiScale = double.Parse(textEmojiScale.Text, CultureInfo.CurrentCulture);
                Settings.Default.BadgeScale = double.Parse(textBadgeScale.Text, CultureInfo.CurrentCulture);
                Settings.Default.AvatarScale = double.Parse(textAvatarScale.Text, CultureInfo.CurrentCulture);
                Settings.Default.VerticalSpacingScale = double.Parse(textVerticalScale.Text, CultureInfo.CurrentCulture);
                Settings.Default.UsernameFontScale = double.Parse(textUsernameScale.Text, CultureInfo.CurrentCulture);
                Settings.Default.LeftSpacingScale = double.Parse(textSidePaddingScale.Text, CultureInfo.CurrentCulture);
                Settings.Default.SectionHeightScale = double.Parse(textSectionHeightScale.Text, CultureInfo.CurrentCulture);
                Settings.Default.WordSpacingScale = double.Parse(textWordSpaceScale.Text, CultureInfo.CurrentCulture);
                Settings.Default.EmoteSpacingScale = double.Parse(textEmoteSpaceScale.Text, CultureInfo.CurrentCulture);
                Settings.Default.AccentStrokeScale = double.Parse(textAccentStrokeScale.Text, CultureInfo.CurrentCulture);
                Settings.Default.AccentIndentScale = double.Parse(textAccentIndentScale.Text, CultureInfo.CurrentCulture);
                Settings.Default.OutlineScale = double.Parse(textOutlineScale.Text, CultureInfo.CurrentCulture);
            }
            catch { }
            Settings.Default.Save();
        }

        private bool ValidateInputs()
        {
            if (FileNames.Length == 0)
            {
                AppendLog(Translations.Strings.ErrorLog + Translations.Strings.NoJsonFilesSelected);
                return false;
            }
            foreach (string fileName in FileNames)
            {
                if (!File.Exists(fileName))
                {
                    AppendLog(Translations.Strings.ErrorLog + Translations.Strings.FileNotFound + Path.GetFileName(fileName));
                    return false;
                }
            }

            try
            {
                _ = int.Parse(textHeight.Text);
                _ = int.Parse(textWidth.Text);
                _ = double.Parse(textUpdateTime.Text, CultureInfo.CurrentCulture);
                _ = int.Parse(textFramerate.Text);
                int gifMaxHeight = int.Parse(textGifMaxHeight.Text);
                if (gifMaxHeight is < 1 or > 100)
                {
                    AppendLog(Translations.Strings.ErrorLog + "GIF Max Height (%) must be between 1 and 100.");
                    return false;
                }
                int imageCacheMb = int.Parse(textImageCacheMb.Text);
                if (imageCacheMb < 16)
                {
                    AppendLog(Translations.Strings.ErrorLog + "Image Cache (MB) must be at least 16.");
                    return false;
                }
                _ = double.Parse(textEmoteScale.Text, CultureInfo.CurrentCulture);
                _ = double.Parse(textBadgeScale.Text, CultureInfo.CurrentCulture);
                _ = double.Parse(textEmojiScale.Text, CultureInfo.CurrentCulture);
                _ = double.Parse(textAvatarScale.Text, CultureInfo.CurrentCulture);
                _ = double.Parse(textVerticalScale.Text, CultureInfo.CurrentCulture);
                _ = double.Parse(textUsernameScale.Text, CultureInfo.CurrentCulture);
                _ = double.Parse(textSidePaddingScale.Text, CultureInfo.CurrentCulture);
                _ = double.Parse(textSectionHeightScale.Text, CultureInfo.CurrentCulture);
                _ = double.Parse(textWordSpaceScale.Text, CultureInfo.CurrentCulture);
                _ = double.Parse(textEmoteSpaceScale.Text, CultureInfo.CurrentCulture);
                _ = double.Parse(textAccentStrokeScale.Text, CultureInfo.CurrentCulture);
                _ = double.Parse(textAccentIndentScale.Text, CultureInfo.CurrentCulture);
                _ = double.Parse(textOutlineScale.Text, CultureInfo.CurrentCulture);
            }
            catch (Exception ex)
            {
                AppendLog(Translations.Strings.ErrorLog + ex.Message);
                return false;
            }

            if (checkMask.IsChecked == false && (colorBackground.SelectedColor!.Value.A < 255 || ((bool)checkAlternateMessageBackgrounds.IsChecked! && colorAlternateBackground.SelectedColor!.Value.A < 255)))
            {
                if (comboCodec.SelectedItem is not Codec { SupportsTransparency: true })
                {
                    AppendLog(Translations.Strings.ErrorLog + Translations.Strings.AlphaNotSupportedByCodec);
                    return false;
                }
            }

            if (checkMask.IsChecked == true && colorBackground.SelectedColor!.Value.A == 255 && !((bool)checkAlternateMessageBackgrounds.IsChecked! && colorAlternateBackground.SelectedColor!.Value.A != 255))
            {
                AppendLog(Translations.Strings.ErrorLog + Translations.Strings.MaskWithNoAlpha);
                return false;
            }

            if (int.Parse(textHeight.Text) % 2 != 0 || int.Parse(textWidth.Text) % 2 != 0)
            {
                AppendLog(Translations.Strings.ErrorLog + Translations.Strings.RenderWidthHeightMustBeEven);
                return false;
            }

            return true;
        }

        private void SetPercent(int percent)
        {
            if (Interlocked.Exchange(ref _pendingPercent, percent) == -1)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    int val = Interlocked.Exchange(ref _pendingPercent, -1);
                    if (val >= 0)
                    {
                        statusProgressBar.Value = val;
                    }
                });
            }
        }

        private void SetStatus(string message)
        {
            if (Interlocked.Exchange(ref _pendingStatus, message) is null)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    string msg = Interlocked.Exchange(ref _pendingStatus, null);
                    if (msg is not null)
                    {
                        statusMessage.Text = msg;
                    }
                });
            }
        }

        private void AppendLog(string message)
        {
            BtnClearLog.Dispatcher.BeginInvoke(() =>
                BtnClearLog.IsEnabled = true
            );
            textLog.Dispatcher.BeginInvoke(() =>
                textLog.AppendText(message + Environment.NewLine)
            );
        }

        private void BtnClearLog_Click(object sender, RoutedEventArgs e)
        {
            BtnClearLog.IsEnabled = false;
            textLog.Dispatcher.BeginInvoke(() =>
                textLog.Document.Blocks.Clear()
            );
        }

        public void SetImage(string imageUri, bool isGif)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(imageUri, UriKind.Relative);
            image.EndInit();
            if (isGif)
            {
                ImageBehavior.SetAnimatedSource(statusImage, image);
            }
            else
            {
                ImageBehavior.SetAnimatedSource(statusImage, null);
                statusImage.Source = image;
            }
        }

        private void Page_Initialized(object sender, EventArgs e)
        {
            var fonts = fontManager.FontFamilies.ToList();
            fonts.Add("Inter Embedded");
            fonts.Sort();
            foreach (var font in fonts)
            {
                comboFont.Items.Add(font);
            }
            comboFont.SelectedItem = "Inter Embedded";

            comboFontStyle.Items.Add("Normal");
            comboFontStyle.Items.Add("Bold");
            comboFontStyle.Items.Add("Italic");
            comboFontStyle.Items.Add("BoldItalic");
            comboFontStyle.SelectedItem = "Normal";

            string[] overlayChoices = ["Sticky Top", "Chat Scroll", "Off"];
            foreach (var choice in overlayChoices)
            {
                comboPredictionMode.Items.Add(choice);
                comboPollMode.Items.Add(choice);
                comboPinnedChatMode.Items.Add(choice);
                comboHypeTrainMode.Items.Add(choice);
            }
            comboPredictionMode.SelectedIndex = 0;
            comboPollMode.SelectedIndex = 0;
            comboPinnedChatMode.SelectedIndex = 0;
            comboHypeTrainMode.SelectedIndex = 1;

            comboModerationMode.Items.Add("Dim / Strikethrough");
            comboModerationMode.Items.Add("Replace (<message deleted>)");
            comboModerationMode.Items.Add("Hide Completely");
            comboModerationMode.Items.Add("Off");
            comboModerationMode.SelectedIndex = 0;

            foreach (var containerPreset in FfmpegCodecPresets.Containers)
            {
                var supportedCodecs = containerPreset.Codecs
                    .Select(static c => new Codec
                    {
                        Name = c.Name,
                        InputArgs = c.InputArgs,
                        OutputArgs = c.OutputArgs,
                        SupportsTransparency = c.SupportsTransparency
                    })
                    .ToList();

                comboFormat.Items.Add(new VideoContainer
                {
                    Name = containerPreset.Extension,
                    SupportedCodecs = supportedCodecs
                });
            }

            comboBadges.Items.Add(new CheckComboBoxItem { Content = Translations.Strings.BadgeMaskBroadcaster, Tag = ChatBadgeType.Broadcaster });
            comboBadges.Items.Add(new CheckComboBoxItem { Content = Translations.Strings.BadgeMaskModerator, Tag = ChatBadgeType.Moderator });
            comboBadges.Items.Add(new CheckComboBoxItem { Content = Translations.Strings.BadgeMaskVIP, Tag = ChatBadgeType.VIP });
            comboBadges.Items.Add(new CheckComboBoxItem { Content = Translations.Strings.BadgeMaskSubscriber, Tag = ChatBadgeType.Subscriber });
            comboBadges.Items.Add(new CheckComboBoxItem { Content = Translations.Strings.BadgeMaskPredictions, Tag = ChatBadgeType.Predictions });
            comboBadges.Items.Add(new CheckComboBoxItem { Content = Translations.Strings.BadgeMaskNoAudioNoVideo, Tag = ChatBadgeType.NoAudioVisual });
            comboBadges.Items.Add(new CheckComboBoxItem { Content = Translations.Strings.BadgeMaskTwitchPrime, Tag = ChatBadgeType.PrimeGaming });
            comboBadges.Items.Add(new CheckComboBoxItem { Content = Translations.Strings.BadgeMaskOthers, Tag = ChatBadgeType.Other });

            InitializePreviewTimers();
            HookPreviewEvents();
            LoadSettings();
        }

        private void Page_Unloaded(object sender, RoutedEventArgs e)
        {
            DisposePreviewResources();
            CancelActiveRender();
            SaveSettings();
        }

        public void CancelActiveRender()
        {
            try
            {
                _cancellationTokenSource?.Cancel();
            }
            catch (ObjectDisposedException) { }
        }

        private void btnDonate_Click(object sender, RoutedEventArgs e)
        {
            Process.Start(new ProcessStartInfo("https://www.buymeacoffee.com/lay295") { UseShellExecute = true });
        }

        private void btnSettings_Click(object sender, RoutedEventArgs e)
        {
            SaveSettings();
            var settings = new WindowSettings
            {
                Owner = Application.Current.MainWindow,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            settings.ShowDialog();
            btnDonate.Visibility = Settings.Default.HideDonation ? Visibility.Collapsed : Visibility.Visible;
            statusImage.Visibility = Settings.Default.ReduceMotion ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
            LoadSettings();
            btnDonate.Visibility = Settings.Default.HideDonation ? Visibility.Collapsed : Visibility.Visible;
            statusImage.Visibility = Settings.Default.ReduceMotion ? Visibility.Collapsed : Visibility.Visible;
        }

        private void btnResetFfmpeg_Click(object sender, RoutedEventArgs e)
        {
            textFfmpegInput.Text = ((Codec)comboCodec.SelectedItem).InputArgs;
            textFfmpegOutput.Text = ((Codec)comboCodec.SelectedItem).OutputArgs;

            SaveArguments();
        }

        private void SaveArguments()
        {
            if (comboFormat.SelectedItem is not VideoContainer selectedContainer || comboCodec.SelectedItem is not Codec selectedCodec)
            {
                return;
            }

            GuiPreferences.SaveCustomArgs(selectedContainer.Name, selectedCodec, textFfmpegInput.Text, textFfmpegOutput.Text);
        }

        private void LoadFfmpegArgs()
        {
            if (comboFormat.SelectedItem is not VideoContainer selectedContainer || comboCodec.SelectedItem is not Codec selectedCodec)
            {
                return;
            }

            var (inputArgs, outputArgs) = GuiPreferences.LoadCustomArgs(selectedContainer.Name, selectedCodec);
            textFfmpegInput.Text = inputArgs;
            textFfmpegOutput.Text = outputArgs;
        }

        private void textFfmpegInput_LostFocus(object sender, RoutedEventArgs e)
        {
            SaveArguments();
        }

        private void textFfmpegOutput_LostFocus(object sender, RoutedEventArgs e)
        {
            SaveArguments();
        }

        private async void SplitBtnRender_Click(object sender, RoutedEventArgs e)
        {
            if (!ReferenceEquals(sender, MenuItemPartialRender) && ((SplitButton)sender).IsDropDownOpen)
            {
                return;
            }

            if (!ValidateInputs())
            {
                MessageBox.Show(Application.Current.MainWindow!, Translations.Strings.UnableToParseInputsMessage, Translations.Strings.UnableToParseInputs, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            string fileFormat = comboFormat.SelectedItem.ToString()!;

            if (FileNames.Length > 1)
            {
                var folderDialog = new OpenFolderDialog
                {
                    Title = "Select Output Folder for Batch Chat Render"
                };
                if (folderDialog.ShowDialog(Application.Current.MainWindow) != true)
                {
                    return;
                }

                SaveSettings();
                SetImage("Images/ppOverheat.gif", true);
                lock (ffmpegLog) ffmpegLog.Clear();
                _cancellationTokenSource = new CancellationTokenSource();
                UpdateActionButtons(true);

                try
                {
                    var batchToken = _cancellationTokenSource.Token;
                    for (int i = 0; i < FileNames.Length; i++)
                    {
                        batchToken.ThrowIfCancellationRequested();
                        string inputFile = FileNames[i];
                        string outputFile = Path.Combine(folderDialog.FolderName, Path.GetFileNameWithoutExtension(inputFile.Replace(".gz", "")) + "." + fileFormat.ToLower());

                        AppendLog($"[{i + 1}/{FileNames.Length}] Rendering {Path.GetFileName(inputFile)} -> {Path.GetFileName(outputFile)}");
                        ChatRenderOptions batchOptions = GetOptions(outputFile, inputFile);
                        int batchIndex = i + 1;
                        var batchProgress = new WpfTaskProgress((LogLevel)Settings.Default.LogLevels, SetPercent, msg => SetStatus($"[{batchIndex}/{FileNames.Length}] {msg}"), AppendLog, s => { lock (ffmpegLog) ffmpegLog.Add(s); });

                        await Task.Run(async () =>
                        {
                            using ChatRenderer batchRender = new ChatRenderer(batchOptions, batchProgress);
                            await batchRender.ParseJsonAsync(batchToken);
                            await batchRender.RenderVideoAsync(batchToken);
                        }, batchToken);
                    }

                    SetStatus(Translations.Strings.StatusDone);
                    SetImage("Images/ppHop.gif", true);
                }
                catch (Exception ex) when (ex is OperationCanceledException or TaskCanceledException && _cancellationTokenSource.IsCancellationRequested)
                {
                    SetStatus(Translations.Strings.StatusCanceled);
                    SetImage("Images/ppHop.gif", true);
                }
                catch (Exception ex)
                {
                    SetStatus(Translations.Strings.StatusError);
                    SetImage("Images/peepoSad.png", false);
                    AppendLog(Translations.Strings.ErrorLog + ex.Message);
                    if (Settings.Default.VerboseErrors)
                    {
                        MessageBox.Show(Application.Current.MainWindow!, ex.ToString(), Translations.Strings.VerboseErrorOutput, MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
                finally
                {
                    SetPercent(0);
                    _cancellationTokenSource.Dispose();
                    UpdateActionButtons(false);
                }

                return;
            }

            SaveFileDialog saveFileDialog = new SaveFileDialog
            {
                Filter = $"{fileFormat} Files | *.{fileFormat.ToLower()}",
                FileName = Path.GetFileNameWithoutExtension(textJson.Text.Replace(".gz", "")) + "." + fileFormat.ToLower()
            };
            if (saveFileDialog.ShowDialog() != true)
            {
                return;
            }

            SaveSettings();

            ChatRenderOptions options = GetOptions(saveFileDialog.FileName);

            var renderProgress = new WpfTaskProgress((LogLevel)Settings.Default.LogLevels, SetPercent, SetStatus, AppendLog, s => { lock (ffmpegLog) ffmpegLog.Add(s); });
            using ChatRenderer currentRender = new ChatRenderer(options, renderProgress);
            try
            {
                await Task.Run(() => currentRender.ParseJsonAsync(CancellationToken.None));
            }
            catch (Exception ex)
            {
                AppendLog(Translations.Strings.ErrorLog + ex.Message);
                if (Settings.Default.VerboseErrors)
                {
                    MessageBox.Show(Application.Current.MainWindow!, ex.ToString(), Translations.Strings.VerboseErrorOutput, MessageBoxButton.OK, MessageBoxImage.Error);
                }
                return;
            }

            if (ReferenceEquals(sender, MenuItemPartialRender))
            {
                var window = new WindowRangeSelect(currentRender)
                {
                    Owner = Application.Current.MainWindow,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                };
                window.ShowDialog();

                if (window.OK)
                {
                    options.StartOverride = window.startSeconds;
                    options.EndOverride = window.endSeconds;
                }
                else
                {
                    if (window.Invalid)
                    {
                        AppendLog(Translations.Strings.ErrorLog + Translations.Strings.InvalidStartEndTime);
                    }
                    return;
                }
            }

            SetImage("Images/ppOverheat.gif", true);
            statusMessage.Text = Translations.Strings.StatusRendering;
            lock (ffmpegLog) ffmpegLog.Clear();
            _cancellationTokenSource = new CancellationTokenSource();
            UpdateActionButtons(true);
            try
            {
                await Task.Run(() => currentRender.RenderVideoAsync(_cancellationTokenSource.Token));
                renderProgress.SetStatus(Translations.Strings.StatusDone);
                SetImage("Images/ppHop.gif", true);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TaskCanceledException && _cancellationTokenSource.IsCancellationRequested)
            {
                renderProgress.SetStatus(Translations.Strings.StatusCanceled);
                SetImage("Images/ppHop.gif", true);
            }
            catch (Exception ex)
            {
                renderProgress.SetStatus(Translations.Strings.StatusError);
                SetImage("Images/peepoSad.png", false);
                AppendLog(Translations.Strings.ErrorLog + ex.Message);
                if (Settings.Default.VerboseErrors)
                {
                    if (ex.Message.Contains("The pipe has been ended"))
                    {
                        string errorLog;
                        lock (ffmpegLog)
                        {
                            errorLog = String.Join('\n', ffmpegLog.TakeLast(20).ToArray());
                        }
                        MessageBox.Show(Application.Current.MainWindow!, errorLog, Translations.Strings.VerboseErrorOutput, MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                    else
                    {
                        MessageBox.Show(Application.Current.MainWindow!, ex.ToString(), Translations.Strings.VerboseErrorOutput, MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            }
            finally
            {
                renderProgress.ReportProgress(0);
                _cancellationTokenSource.Dispose();
                UpdateActionButtons(false);

                currentRender.Dispose();
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            statusMessage.Text = Translations.Strings.StatusCanceling;
            SetImage("Images/ppStretch.gif", true);
            try
            {
                _cancellationTokenSource.Cancel();
            }
            catch (ObjectDisposedException) { }
        }

        private void MenuItemPartialRender_Click(object sender, RoutedEventArgs e)
        {
            SplitBtnRender_Click(sender, e);
        }

        private void TextJson_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsInitialized)
                return;

            FileNames = textJson.Text.Split("&&", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            UpdateActionButtons(false);

            string primaryFile = FileNames.Length > 0 ? FileNames[0] : null;
            if (!string.Equals(primaryFile, _cachedPreviewJsonPath, StringComparison.OrdinalIgnoreCase))
            {
                _cachedPreviewChatRoot = null;
                _cachedPreviewJsonPath = null;
                _previewPositionSpec = "25%";
                StopPreviewPlayback();
                SchedulePreviewRefresh();
            }
        }

        private void FfmpegParameter_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!IsInitialized || sender is not Run { Text: var parameter })
                return;

            if (e.ChangedButton is not MouseButton.Left and not MouseButton.Middle)
                return;

            var focusedElement = Keyboard.FocusedElement;
            var textBox = GetFfmpegTemplateTextBox(focusedElement);

            if (textBox is null)
                return;

            if (textBox.TryInsertAtCaret(parameter))
            {
                e.Handled = true;
            }
        }

        [return: MaybeNull]
        private TextBox GetFfmpegTemplateTextBox(IInputElement inputElement)
        {
            if (ReferenceEquals(inputElement, textFfmpegInput))
                return textFfmpegInput;

            if (ReferenceEquals(inputElement, textFfmpegOutput))
                return textFfmpegOutput;

            return null;
        }

        private void InitializePreviewTimers()
        {
            _previewDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(180)
            };
            _previewDebounceTimer.Tick += (_, _) =>
            {
                _previewDebounceTimer.Stop();
                _ = RefreshPreviewAsync();
            };

            _previewPlaybackTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };
            _previewPlaybackTimer.Tick += PreviewPlaybackTimer_Tick;
        }

        private void DisposePreviewResources()
        {
            try { _previewDebounceTimer?.Stop(); } catch { }
            try { _previewPlaybackTimer?.Stop(); } catch { }
            _previewPlaybackWatch.Stop();

            try { _previewCts?.Cancel(); } catch { }
            try { _previewCts?.Dispose(); } catch { }
            _previewCts = null;

            _previewSequence?.Dispose();
            _previewSequence = null;
            _lastBlittedSequenceBitmap = null;

            if (_previewInspector is not null)
            {
                try { _previewInspector.Close(); } catch { }
                _previewInspector = null;
            }
        }

        private void HookPreviewEvents()
        {
            void TriggerRefresh() => SchedulePreviewRefresh();

            comboFont.SelectionChanged += (_, _) => TriggerRefresh();
            comboFontStyle.SelectionChanged += (_, _) => TriggerRefresh();
            comboPredictionMode.SelectionChanged += (_, _) => TriggerRefresh();
            comboPollMode.SelectionChanged += (_, _) => TriggerRefresh();
            comboPinnedChatMode.SelectionChanged += (_, _) => TriggerRefresh();
            comboHypeTrainMode.SelectionChanged += (_, _) => TriggerRefresh();
            comboModerationMode.SelectionChanged += (_, _) => TriggerRefresh();
            comboBadges.SelectionChanged += (_, _) => TriggerRefresh();

            numFontSize.ValueChanged += (_, _) => TriggerRefresh();
            colorFont.SelectedColorChanged += (_, _) => TriggerRefresh();
            colorBackground.SelectedColorChanged += (_, _) => TriggerRefresh();
            colorAlternateBackground.SelectedColorChanged += (_, _) => TriggerRefresh();
            colorHighlightUsers.SelectedColorChanged += (_, _) => TriggerRefresh();

            RoutedEventHandler checkHandler = (_, _) => TriggerRefresh();
            checkOutline.Checked += checkHandler;
            checkOutline.Unchecked += checkHandler;
            checkTimestamp.Checked += checkHandler;
            checkTimestamp.Unchecked += checkHandler;
            checkSub.Checked += checkHandler;
            checkSub.Unchecked += checkHandler;
            checkBadge.Checked += checkHandler;
            checkBadge.Unchecked += checkHandler;
            checkRenderAvatars.Checked += checkHandler;
            checkRenderAvatars.Unchecked += checkHandler;
            checkAlternateMessageBackgrounds.Checked += checkHandler;
            checkAlternateMessageBackgrounds.Unchecked += checkHandler;
            checkAdjustUsernameVisibility.Checked += checkHandler;
            checkAdjustUsernameVisibility.Unchecked += checkHandler;
            checkDispersion.Checked += checkHandler;
            checkDispersion.Unchecked += checkHandler;
            checkBTTV.Checked += checkHandler;
            checkBTTV.Unchecked += checkHandler;
            checkFFZ.Checked += checkHandler;
            checkFFZ.Unchecked += checkHandler;
            checkSTV.Checked += checkHandler;
            checkSTV.Unchecked += checkHandler;
            checkOffline.Checked += checkHandler;
            checkOffline.Unchecked += checkHandler;
            checkGiphyGifs.Checked += checkHandler;
            checkGiphyGifs.Unchecked += checkHandler;
            checkModerationNotices.Checked += checkHandler;
            checkModerationNotices.Unchecked += checkHandler;
            checkClearAll.Checked += checkHandler;
            checkClearAll.Unchecked += checkHandler;
            checkRoomstateNotices.Checked += checkHandler;
            checkRoomstateNotices.Unchecked += checkHandler;
            checkReplies.Checked += checkHandler;
            checkReplies.Unchecked += checkHandler;
            checkFirstChatter.Checked += checkHandler;
            checkFirstChatter.Unchecked += checkHandler;
            checkAnnouncements.Checked += checkHandler;
            checkAnnouncements.Unchecked += checkHandler;
            checkRaids.Checked += checkHandler;
            checkRaids.Unchecked += checkHandler;
            checkChannelPoints.Checked += checkHandler;
            checkChannelPoints.Unchecked += checkHandler;
            checkHypeChat.Checked += checkHandler;
            checkHypeChat.Unchecked += checkHandler;
            checkPowerUps.Checked += checkHandler;
            checkPowerUps.Unchecked += checkHandler;
            checkSharedChatBadge.Checked += checkHandler;
            checkSharedChatBadge.Unchecked += checkHandler;
            RadioEmojiNotoColor.Checked += checkHandler;
            RadioEmojiTwemoji.Checked += checkHandler;
            RadioEmojiNone.Checked += checkHandler;

            TextChangedEventHandler textHandler = (_, _) => TriggerRefresh();
            textWidth.TextChanged += textHandler;
            textHeight.TextChanged += textHandler;
            textUpdateTime.TextChanged += textHandler;
            textGifMaxHeight.TextChanged += textHandler;
            textEmoteScale.TextChanged += textHandler;
            textBadgeScale.TextChanged += textHandler;
            textEmojiScale.TextChanged += textHandler;
            textAvatarScale.TextChanged += textHandler;
            textOutlineScale.TextChanged += textHandler;
            textUsernameScale.TextChanged += textHandler;
            textVerticalScale.TextChanged += textHandler;
            textSectionHeightScale.TextChanged += textHandler;
            textWordSpaceScale.TextChanged += textHandler;
            textEmoteSpaceScale.TextChanged += textHandler;
            textAccentStrokeScale.TextChanged += textHandler;
            textAccentIndentScale.TextChanged += textHandler;
            textSidePaddingScale.TextChanged += textHandler;
            textHighlightUsersList.TextChanged += textHandler;
            textIgnoreUsersList.TextChanged += textHandler;
            textBannedWordsList.TextChanged += textHandler;
        }

        private void SchedulePreviewRefresh(bool immediate = false)
        {
            if (!IsInitialized || _isLoadingSettings || imgPreview is null)
            {
                return;
            }

            if (immediate)
            {
                _previewDebounceTimer?.Stop();
                _ = RefreshPreviewAsync();
                return;
            }

            if (_previewDebounceTimer is null)
            {
                _ = RefreshPreviewAsync();
                return;
            }

            _previewDebounceTimer.Stop();
            _previewDebounceTimer.Start();
        }

        private ChatRenderOptions BuildPreviewRenderOptions(string outputFile = "")
        {
            var bg = colorBackground.SelectedColor ?? System.Windows.Media.Color.FromArgb(255, 17, 17, 17);
            var altBg = colorAlternateBackground.SelectedColor ?? System.Windows.Media.Color.FromArgb(255, 25, 25, 25);
            var fg = colorFont.SelectedColor ?? System.Windows.Media.Color.FromRgb(255, 255, 255);
            var hl = colorHighlightUsers.SelectedColor ?? System.Windows.Media.Color.FromArgb(200, 255, 0, 89);

            double ParseScale(string text, double fallback = 1.0) =>
                double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double v) && v > 0.05 && v <= 10.0 ? v : fallback;

            int ParseInt(string text, int min, int max, int fallback) =>
                int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int v) ? Math.Clamp(v, min, max) : fallback;

            double ParseDouble(string text, double min, double max, double fallback) =>
                double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double v) && double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

            var options = new ChatRenderOptions
            {
                OutputFile = outputFile,
                InputFile = FileNames.Length > 0 ? FileNames[0] : "",
                BackgroundColor = new SKColor(bg.R, bg.G, bg.B, bg.A),
                AlternateBackgroundColor = new SKColor(altBg.R, altBg.G, altBg.B, altBg.A),
                AlternateMessageBackgrounds = checkAlternateMessageBackgrounds.IsChecked.GetValueOrDefault(),
                MessageColor = new SKColor(fg.R, fg.G, fg.B),
                HighlightUserColor = new SKColor(hl.R, hl.G, hl.B, hl.A),
                HighlightUsersArray = ChatRenderOptions.ParseCsvList(textHighlightUsersList.Text),
                IgnoreUsersArray = ChatRenderOptions.ParseCsvList(textIgnoreUsersList.Text),
                BannedWordsArray = ChatRenderOptions.ParseCsvList(textBannedWordsList.Text),
                ChatWidth = ParseInt(textWidth.Text, 120, 3840, 350),
                ChatHeight = ParseInt(textHeight.Text, 120, 3840, 600),
                Font = (comboFont.SelectedItem as string) ?? "Inter Embedded",
                FontSize = Math.Clamp(numFontSize.Value, 6, 72),
                MessageFontStyle = ChatRenderOptions.ParseFontStyle(comboFontStyle.SelectedItem as string),
                UsernameFontStyle = SKFontStyle.Bold,
                UpdateRate = ParseDouble(textUpdateTime.Text, 0.05, 5.0, 0.2),
                Framerate = ParseInt(textFramerate.Text, 1, 120, 30),
                Sharpening = CheckRenderSharpening.IsChecked == true,
                InputArgs = textFfmpegInput.Text,
                OutputArgs = textFfmpegOutput.Text,
                FfmpegPath = File.Exists("ffmpeg.exe") ? Path.GetFullPath("ffmpeg.exe") : "ffmpeg",
                TempFolder = Settings.Default.TempPath,
                Outline = checkOutline.IsChecked.GetValueOrDefault(),
                OutlineSize = 4 * ParseScale(textOutlineScale.Text),
                Timestamp = checkTimestamp.IsChecked.GetValueOrDefault(),
                SubMessages = checkSub.IsChecked.GetValueOrDefault(),
                ChatBadges = checkBadge.IsChecked.GetValueOrDefault(),
                BttvEmotes = checkBTTV.IsChecked.GetValueOrDefault(),
                FfzEmotes = checkFFZ.IsChecked.GetValueOrDefault(),
                StvEmotes = checkSTV.IsChecked.GetValueOrDefault(),
                GiphyGifs = checkGiphyGifs.IsChecked.GetValueOrDefault(),
                GifMaxHeightPercent = ParseInt(textGifMaxHeight.Text, 1, 100, 33),
                ImageCacheMb = ParseInt(textImageCacheMb.Text, 16, 4096, 256),
                AllowUnlistedEmotes = true,
                Offline = checkOffline.IsChecked.GetValueOrDefault(),
                RenderUserAvatars = checkRenderAvatars.IsChecked.GetValueOrDefault(),
                DisperseCommentOffsets = checkDispersion.IsChecked.GetValueOrDefault(),
                AdjustUsernameVisibility = checkAdjustUsernameVisibility.IsChecked.GetValueOrDefault(),
                EmoteScale = ParseScale(textEmoteScale.Text),
                BadgeScale = ParseScale(textBadgeScale.Text),
                EmojiScale = ParseScale(textEmojiScale.Text),
                AvatarScale = ParseScale(textAvatarScale.Text),
                UsernameFontScale = ParseScale(textUsernameScale.Text),
                VerticalSpacingScale = ParseScale(textVerticalScale.Text),
                SidePaddingScale = ParseScale(textSidePaddingScale.Text),
                SectionHeightScale = ParseScale(textSectionHeightScale.Text),
                WordSpacingScale = ParseScale(textWordSpaceScale.Text),
                EmoteSpacingScale = ParseScale(textEmoteSpaceScale.Text),
                AccentStrokeScale = ParseScale(textAccentStrokeScale.Text),
                AccentIndentScale = ParseScale(textAccentIndentScale.Text),
                PredictionMode = ChatRenderOptions.ParseOverlayWidgetSelection(comboPredictionMode.SelectedIndex, OverlayWidgetMode.StickyTop),
                PollMode = ChatRenderOptions.ParseOverlayWidgetSelection(comboPollMode.SelectedIndex, OverlayWidgetMode.StickyTop),
                PinnedChatMode = ChatRenderOptions.ParseOverlayWidgetSelection(comboPinnedChatMode.SelectedIndex, OverlayWidgetMode.StickyTop),
                HypeTrainMode = ChatRenderOptions.ParseOverlayWidgetSelection(comboHypeTrainMode.SelectedIndex, OverlayWidgetMode.ChatScroll),
                ModerationMode = ChatRenderOptions.ParseModerationSelection(comboModerationMode.SelectedIndex),
                ShowModerationNotices = checkModerationNotices.IsChecked.GetValueOrDefault(true),
                EnableClearAll = checkClearAll.IsChecked.GetValueOrDefault(false),
                ShowRoomstateNotices = checkRoomstateNotices.IsChecked.GetValueOrDefault(true),
                RenderReplies = checkReplies.IsChecked.GetValueOrDefault(true),
                HighlightFirstTimeChatter = checkFirstChatter.IsChecked.GetValueOrDefault(true),
                RenderAnnouncements = checkAnnouncements.IsChecked.GetValueOrDefault(true),
                RenderRaidNotices = checkRaids.IsChecked.GetValueOrDefault(true),
                RenderChannelPointRedemptions = checkChannelPoints.IsChecked.GetValueOrDefault(true),
                RenderHypeChat = checkHypeChat.IsChecked.GetValueOrDefault(true),
                RenderPowerUps = checkPowerUps.IsChecked.GetValueOrDefault(true),
                RenderSharedChatBadge = checkSharedChatBadge.IsChecked.GetValueOrDefault(true),
            };

            if (RadioEmojiNotoColor.IsChecked == true)
                options.EmojiVendor = EmojiVendor.GoogleNotoColor;
            else if (RadioEmojiTwemoji.IsChecked == true)
                options.EmojiVendor = EmojiVendor.TwitterTwemoji;
            else if (RadioEmojiNone.IsChecked == true)
                options.EmojiVendor = EmojiVendor.None;

            foreach (var item in comboBadges.SelectedItems)
            {
                options.ChatBadgeMask += (int)((CheckComboBoxItem)item).Tag;
            }

            return options;
        }

        private async Task<ChatRoot> GetOrLoadPreviewChatRootAsync(CancellationToken cancellationToken)
        {
            string primaryPath = FileNames.Length > 0 ? FileNames[0] : null;
            if (string.IsNullOrWhiteSpace(primaryPath) || !File.Exists(primaryPath))
            {
                _cachedPreviewChatRoot = null;
                _cachedPreviewJsonPath = null;
                return null;
            }

            if (_cachedPreviewChatRoot is not null && string.Equals(_cachedPreviewJsonPath, primaryPath, StringComparison.OrdinalIgnoreCase))
            {
                return _cachedPreviewChatRoot;
            }

            SetPreviewLoadingState(true, "Loading JSON...");
            var loaded = await Task.Run(
                () => ChatJson.DeserializeAsync(primaryPath, true, false, true, cancellationToken),
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            _cachedPreviewChatRoot = loaded;
            _cachedPreviewJsonPath = primaryPath;
            return loaded;
        }

        private async Task RefreshPreviewAsync(bool autoStartPlayback = false)
        {
            if (!IsInitialized || _isLoadingSettings || imgPreview is null)
            {
                return;
            }

            int generationId = Interlocked.Increment(ref _previewGenerationId);

            try { _previewCts?.Cancel(); } catch { }
            try { _previewCts?.Dispose(); } catch { }
            _previewCts = new CancellationTokenSource();
            var ct = _previewCts.Token;

            bool shouldRenderClip = _isClipPreviewMode || autoStartPlayback;
            StopPreviewPlayback(keepMode: true);

            try
            {
                var options = BuildPreviewRenderOptions();
                var sourceRoot = await GetOrLoadPreviewChatRootAsync(ct);
                ct.ThrowIfCancellationRequested();

                var request = new ChatPreviewRequest
                {
                    OutputType = shouldRenderClip ? PreviewOutputType.Video : PreviewOutputType.Image,
                    Position = _previewPositionSpec,
                    DurationSeconds = 5.0,
                    CompositeAlphaCheckerboard = true,
                    RawAlpha = false
                };

                if (shouldRenderClip)
                {
                    SetPreviewLoadingState(true, "Rendering 5s clip...");
                    var sequence = await ChatPreviewRenderer.RenderSequenceAsync(
                        sourceRoot,
                        options,
                        request,
                        maxPlaybackFps: 24,
                        onFrameProgress: null,
                        progress: null,
                        cancellationToken: ct);

                    if (generationId != _previewGenerationId || ct.IsCancellationRequested)
                    {
                        sequence.Dispose();
                        return;
                    }

                    _previewSequence?.Dispose();
                    _previewSequence = sequence;
                    _lastBlittedSequenceBitmap = null;
                    _lastPreviewWindow = sequence.Window;

                    if (sequence.KeyFrames.Count > 0)
                    {
                        BlitSkBitmapToPreview(sequence.KeyFrames[0].Bitmap);
                    }

                    SyncPreviewReadout(sequence.Window);
                    SetPreviewLoadingState(false);

                    if (autoStartPlayback || _isClipPreviewMode)
                    {
                        StartPreviewPlayback();
                    }
                }
                else
                {
                    SetPreviewLoadingState(true, "Rendering...");
                    var (bitmap, window) = await ChatPreviewRenderer.RenderStaticImageAsync(
                        sourceRoot,
                        options,
                        request,
                        progress: null,
                        cancellationToken: ct);

                    using (bitmap)
                    {
                        if (generationId != _previewGenerationId || ct.IsCancellationRequested)
                        {
                            return;
                        }

                        _previewSequence?.Dispose();
                        _previewSequence = null;
                        _lastBlittedSequenceBitmap = null;
                        _lastPreviewWindow = window;

                        BlitSkBitmapToPreview(bitmap);
                        SyncPreviewReadout(window);
                    }

                    SetPreviewLoadingState(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Expected when superseded by a newer scrub or setting edit
            }
            catch (Exception ex)
            {
                if (generationId == _previewGenerationId)
                {
                    SetPreviewLoadingState(false);
                    AppendLog("Preview warning: " + ex.Message);
                }
            }
        }

        private void BlitSkBitmapToPreview(SKBitmap skBitmap)
        {
            if (skBitmap is null)
            {
                return;
            }

            int width = skBitmap.Width;
            int height = skBitmap.Height;
            if (width <= 0 || height <= 0)
            {
                return;
            }

            if (_previewBitmap is null || _previewBitmap.PixelWidth != width || _previewBitmap.PixelHeight != height)
            {
                _previewBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
                imgPreview.Source = _previewBitmap;
                _previewInspector?.SetBitmapSource(_previewBitmap, width, height);
            }

            _previewBitmap.WritePixels(
                new Int32Rect(0, 0, width, height),
                skBitmap.GetPixels(),
                width * height * 4,
                width * 4);
        }

        private void SyncPreviewReadout(ResolvedPreviewWindow window)
        {
            _isUpdatingPreviewControls = true;
            try
            {
                string sourceLabel = window.IsDummySource ? "Sample Chat" : "VOD Chat";
                txtPreviewSource.Text = sourceLabel;

                string formattedTime = FormatPreviewTime(window.PreviewStartSeconds);
                string timeReadout = $"{window.ResolvedPercent:0.#}% • {formattedTime}";
                txtPreviewTime.Text = timeReadout;

                if (!_isScrubbingSlider)
                {
                    sliderPreviewPos.Value = Math.Clamp(window.ResolvedPercent, 0, 100);
                }

                if (!textPreviewJump.IsKeyboardFocused)
                {
                    textPreviewJump.Text = window.ResolvedFromKind == PreviewPositionKind.Percentage
                        ? FormattableString.Invariant($"{window.ResolvedPercent:0.#}%")
                        : formattedTime;
                }

                _previewInspector?.UpdateStatus(sourceLabel, timeReadout, _isPlayingPreview, _isLoadingPreview);
            }
            finally
            {
                _isUpdatingPreviewControls = false;
            }
        }

        private void SetPreviewLoadingState(bool isLoading, string message = "Rendering...")
        {
            _isLoadingPreview = isLoading;
            borderPreviewLoading.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
            txtPreviewLoading.Text = message;

            string srcLabel = _lastPreviewWindow?.IsDummySource == false ? "VOD Chat" : "Sample Chat";
            string timeLabel = txtPreviewTime.Text;
            _previewInspector?.UpdateStatus(srcLabel, timeLabel, _isPlayingPreview, isLoading, message);
        }

        private void StartPreviewPlayback()
        {
            if (_previewSequence is null || _previewSequence.KeyFrames.Count == 0)
            {
                return;
            }

            _isPlayingPreview = true;
            _lastBlittedSequenceBitmap = null;
            _previewPlaybackWatch.Restart();
            _previewPlaybackTimer?.Start();
            UpdatePlayPauseVisuals();
        }

        private void StopPreviewPlayback(bool keepMode = true)
        {
            _isPlayingPreview = false;
            _previewPlaybackTimer?.Stop();
            _previewPlaybackWatch.Stop();
            progressPreviewClip.Visibility = Visibility.Collapsed;
            progressPreviewClip.Value = 0;
            _previewInspector?.UpdateClipProgress(false, 0);
            if (!keepMode)
            {
                SetPreviewModeButtons(isClipMode: false);
            }
            UpdatePlayPauseVisuals();
        }

        private void UpdatePlayPauseVisuals()
        {
            iconPreviewPlayPause.Icon = _isPlayingPreview ? EFontAwesomeIcon.Solid_Pause : EFontAwesomeIcon.Solid_Play;
            txtPreviewPlayPause.Text = _isPlayingPreview ? "Pause" : "Play";

            string srcLabel = _lastPreviewWindow?.IsDummySource == false ? "VOD Chat" : "Sample Chat";
            _previewInspector?.UpdateStatus(srcLabel, txtPreviewTime.Text, _isPlayingPreview, _isLoadingPreview);
        }

        private void SetPreviewModeButtons(bool isClipMode)
        {
            _isClipPreviewMode = isClipMode;
            btnPreviewStatic.IsChecked = !isClipMode;
            btnPreviewClip.IsChecked = isClipMode;
        }

        private void PreviewPlaybackTimer_Tick(object sender, EventArgs e)
        {
            if (!_isPlayingPreview || _previewSequence is null || _previewSequence.Disposed)
            {
                return;
            }

            double elapsed = _previewPlaybackWatch.Elapsed.TotalSeconds;
            double totalDur = _previewSequence.TotalDurationSeconds;
            double pct = totalDur > 0 ? ((elapsed % totalDur) / totalDur) * 100.0 : 0;

            progressPreviewClip.Visibility = Visibility.Visible;
            progressPreviewClip.Value = Math.Clamp(pct, 0, 100);
            _previewInspector?.UpdateClipProgress(true, pct);

            var bmp = _previewSequence.GetBitmapForElapsedSeconds(elapsed, out _);
            if (bmp is not null && !ReferenceEquals(bmp, _lastBlittedSequenceBitmap))
            {
                _lastBlittedSequenceBitmap = bmp;
                BlitSkBitmapToPreview(bmp);
            }
        }

        private static string FormatPreviewTime(double totalSeconds)
        {
            if (!double.IsFinite(totalSeconds) || totalSeconds < 0)
            {
                totalSeconds = 0;
            }

            var ts = TimeSpan.FromSeconds(totalSeconds);
            int totalHours = (int)ts.TotalHours;
            return $"{totalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}";
        }

        private void SliderPreviewPos_DragStarted(object sender, DragStartedEventArgs e)
        {
            _isScrubbingSlider = true;
            StopPreviewPlayback(keepMode: true);
        }

        private void SliderPreviewPos_DragCompleted(object sender, DragCompletedEventArgs e)
        {
            _isScrubbingSlider = false;
            _previewPositionSpec = FormattableString.Invariant($"{sliderPreviewPos.Value:0.#}%");
            SchedulePreviewRefresh(immediate: true);
        }

        private void SliderPreviewPos_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!IsInitialized || _isUpdatingPreviewControls)
            {
                return;
            }

            double pct = Math.Clamp(e.NewValue, 0, 100);
            if (_lastPreviewWindow is not null && _lastPreviewWindow.TotalRenderDurationSeconds > 0)
            {
                double estSeconds = _lastPreviewWindow.EffectiveRenderStartSeconds + (pct / 100.0) * _lastPreviewWindow.TotalRenderDurationSeconds;
                txtPreviewTime.Text = $"{pct:0.#}% • {FormatPreviewTime(estSeconds)}";
            }
            else
            {
                txtPreviewTime.Text = $"{pct:0.#}%";
            }

            if (!_isScrubbingSlider)
            {
                _previewPositionSpec = FormattableString.Invariant($"{pct:0.#}%");
                SchedulePreviewRefresh();
            }
        }

        private void TextPreviewJump_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ApplyJumpText();
                e.Handled = true;
            }
        }

        private void TextPreviewJump_LostFocus(object sender, RoutedEventArgs e)
        {
            if (!_isUpdatingPreviewControls)
            {
                ApplyJumpText();
            }
        }

        private void ApplyJumpText()
        {
            string raw = textPreviewJump.Text?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            if (PreviewPositionSpec.TryParse(raw, out _))
            {
                if (!string.Equals(_previewPositionSpec, raw, StringComparison.OrdinalIgnoreCase))
                {
                    _previewPositionSpec = raw;
                    SchedulePreviewRefresh(immediate: true);
                }
            }
            else if (_lastPreviewWindow is not null)
            {
                // Revert invalid input back to the last valid position
                SyncPreviewReadout(_lastPreviewWindow);
            }
        }

        private void BtnPreviewAuto_Click(object sender, RoutedEventArgs e)
        {
            _previewPositionSpec = "auto";
            SchedulePreviewRefresh(immediate: true);
        }

        private void BtnPreviewStatic_Click(object sender, RoutedEventArgs e)
        {
            SetPreviewModeButtons(isClipMode: false);
            StopPreviewPlayback(keepMode: true);
            SchedulePreviewRefresh(immediate: true);
        }

        private void BtnPreviewClip_Click(object sender, RoutedEventArgs e)
        {
            SetPreviewModeButtons(isClipMode: true);
            _ = RefreshPreviewAsync(autoStartPlayback: true);
        }

        private void BtnPreviewPlayPause_Click(object sender, RoutedEventArgs e)
        {
            if (_isPlayingPreview)
            {
                StopPreviewPlayback(keepMode: true);
                return;
            }

            if (!_isClipPreviewMode || _previewSequence is null || _previewSequence.Disposed)
            {
                SetPreviewModeButtons(isClipMode: true);
                _ = RefreshPreviewAsync(autoStartPlayback: true);
            }
            else
            {
                StartPreviewPlayback();
            }
        }

        private void BtnPreviewPopOut_Click(object sender, RoutedEventArgs e)
        {
            if (_previewInspector is not null)
            {
                _previewInspector.Activate();
                return;
            }

            _previewInspector = new WindowPreviewInspector
            {
                Owner = Application.Current.MainWindow,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };

            _previewInspector.PlayPauseRequested += (_, _) => BtnPreviewPlayPause_Click(this, new RoutedEventArgs());
            _previewInspector.AutoJumpRequested += (_, _) => BtnPreviewAuto_Click(this, new RoutedEventArgs());
            _previewInspector.SaveImageRequested += (_, _) => BtnSavePreviewImage_Click(this, new RoutedEventArgs());
            _previewInspector.SaveVideoRequested += (_, _) => BtnSavePreviewVideo_Click(this, new RoutedEventArgs());
            _previewInspector.Closed += (_, _) => _previewInspector = null;

            if (_previewBitmap is not null)
            {
                _previewInspector.SetBitmapSource(_previewBitmap, _previewBitmap.PixelWidth, _previewBitmap.PixelHeight);
            }
            string srcLabel = _lastPreviewWindow?.IsDummySource == false ? "VOD Chat" : "Sample Chat";
            _previewInspector.UpdateStatus(srcLabel, txtPreviewTime.Text, _isPlayingPreview, _isLoadingPreview);
            _previewInspector.Show();
        }

        private async void BtnSavePreviewImage_Click(object sender, RoutedEventArgs e)
        {
            string baseName = FileNames.Length > 0 && File.Exists(FileNames[0])
                ? Path.GetFileNameWithoutExtension(FileNames[0].Replace(".gz", ""))
                : "sample_chat";

            var saveDialog = new SaveFileDialog
            {
                Filter = "PNG Image (*.png)|*.png|WebP Image (*.webp)|*.webp|JPEG Image (*.jpg)|*.jpg",
                FileName = $"{baseName}_preview.png"
            };

            if (saveDialog.ShowDialog() != true)
            {
                return;
            }

            try
            {
                SetPreviewLoadingState(true, "Saving image...");
                var options = BuildPreviewRenderOptions(saveDialog.FileName);
                var sourceRoot = await GetOrLoadPreviewChatRootAsync(CancellationToken.None);
                var request = new ChatPreviewRequest
                {
                    OutputType = PreviewOutputType.Image,
                    Position = _previewPositionSpec,
                    CompositeAlphaCheckerboard = true,
                    RawAlpha = false
                };

                var window = await ChatPreviewRenderer.SaveStaticImageAsync(
                    sourceRoot,
                    options,
                    request,
                    saveDialog.FileName,
                    progress: null,
                    cancellationToken: CancellationToken.None);

                AppendLog($"Saved preview image at {FormatPreviewTime(window.PreviewStartSeconds)} ({window.ResolvedPercent:0.#}%) -> {Path.GetFileName(saveDialog.FileName)}");
            }
            catch (Exception ex)
            {
                AppendLog(Translations.Strings.ErrorLog + "Failed to save preview image: " + ex.Message);
            }
            finally
            {
                SetPreviewLoadingState(false);
            }
        }

        private async void BtnSavePreviewVideo_Click(object sender, RoutedEventArgs e)
        {
            string fileFormat = comboFormat.SelectedItem?.ToString() ?? "MP4";
            string ext = fileFormat.ToLowerInvariant();
            string baseName = FileNames.Length > 0 && File.Exists(FileNames[0])
                ? Path.GetFileNameWithoutExtension(FileNames[0].Replace(".gz", ""))
                : "sample_chat";

            var saveDialog = new SaveFileDialog
            {
                Filter = $"{fileFormat} Files (*.{ext})|*.{ext}|All Files (*.*)|*.*",
                FileName = $"{baseName}_preview_5s.{ext}"
            };

            if (saveDialog.ShowDialog() != true)
            {
                return;
            }

            try
            {
                SetPreviewLoadingState(true, "Encoding 5s video...");
                SetStatus("Encoding 5s preview...");
                var options = BuildPreviewRenderOptions(saveDialog.FileName);
                var sourceRoot = await GetOrLoadPreviewChatRootAsync(CancellationToken.None);
                var request = new ChatPreviewRequest
                {
                    OutputType = PreviewOutputType.Video,
                    Position = _previewPositionSpec,
                    DurationSeconds = 5.0
                };

                var previewProgress = new WpfTaskProgress(
                    (LogLevel)Settings.Default.LogLevels,
                    SetPercent,
                    SetStatus,
                    AppendLog,
                    s => { lock (ffmpegLog) ffmpegLog.Add(s); });

                var window = await ChatPreviewRenderer.RenderVideoClipAsync(
                    sourceRoot,
                    options,
                    request,
                    previewProgress,
                    CancellationToken.None);

                SetStatus(Translations.Strings.StatusDone);
                AppendLog($"Saved 5s preview video ({FormatPreviewTime(window.PreviewStartSeconds)} -> {FormatPreviewTime(window.PreviewEndSeconds)}) -> {Path.GetFileName(saveDialog.FileName)}");
            }
            catch (Exception ex)
            {
                SetStatus(Translations.Strings.StatusError);
                AppendLog(Translations.Strings.ErrorLog + "Failed to save preview video: " + ex.Message);
                if (Settings.Default.VerboseErrors)
                {
                    MessageBox.Show(Application.Current.MainWindow!, ex.ToString(), Translations.Strings.VerboseErrorOutput, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            finally
            {
                SetPercent(0);
                SetPreviewLoadingState(false);
            }
        }
    }

    public class VideoContainer
    {
        public string Name;
        public List<Codec> SupportedCodecs;

        public override string ToString()
        {
            return Name;
        }
    }

    public class Codec
    {
        public string Name;
        public string InputArgs;
        public string OutputArgs;
        public bool SupportsTransparency;

        public override string ToString()
        {
            return Name;
        }
    }
}