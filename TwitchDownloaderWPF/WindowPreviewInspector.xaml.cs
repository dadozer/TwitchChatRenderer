#nullable enable
using FontAwesome5;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TwitchDownloaderWPF
{
    public partial class WindowPreviewInspector : Window
    {
        public event EventHandler? PlayPauseRequested;
        public event EventHandler? AutoJumpRequested;
        public event EventHandler? SaveImageRequested;
        public event EventHandler? SaveVideoRequested;

        public WindowPreviewInspector()
        {
            InitializeComponent();
        }

        public void SetBitmapSource(ImageSource? source, int pixelWidth, int pixelHeight)
        {
            imgInspector.Source = source;
            if (pixelWidth > 0 && pixelHeight > 0)
            {
                txtInspectorDimensions.Text = $"{pixelWidth}×{pixelHeight}";
            }
        }

        public void UpdateStatus(string sourceLabel, string timeLabel, bool isPlaying, bool isLoading, string? loadingText = null)
        {
            txtInspectorSource.Text = sourceLabel;
            txtInspectorInfo.Text = timeLabel;
            iconInspectorPlayPause.Icon = isPlaying ? EFontAwesomeIcon.Solid_Pause : EFontAwesomeIcon.Solid_Play;
            borderInspectorLoading.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
            if (!string.IsNullOrEmpty(loadingText))
            {
                txtInspectorLoading.Text = loadingText;
            }
        }

        public void UpdateClipProgress(bool visible, double percent)
        {
            progressInspectorClip.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            progressInspectorClip.Value = Math.Clamp(percent, 0, 100);
        }

        private void BtnZoomNative_Changed(object sender, RoutedEventArgs e)
        {
            bool native = btnZoomNative.IsChecked == true;
            if (native)
            {
                imgInspector.Stretch = Stretch.None;
                RenderOptions.SetBitmapScalingMode(imgInspector, BitmapScalingMode.NearestNeighbor);
                scrollInspector.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
                scrollInspector.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
            else
            {
                imgInspector.Stretch = Stretch.Uniform;
                RenderOptions.SetBitmapScalingMode(imgInspector, BitmapScalingMode.HighQuality);
                scrollInspector.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                scrollInspector.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            }
        }

        private void BtnInspectorPlayPause_Click(object sender, RoutedEventArgs e) => PlayPauseRequested?.Invoke(this, EventArgs.Empty);
        private void BtnInspectorAuto_Click(object sender, RoutedEventArgs e) => AutoJumpRequested?.Invoke(this, EventArgs.Empty);
        private void BtnInspectorSaveImage_Click(object sender, RoutedEventArgs e) => SaveImageRequested?.Invoke(this, EventArgs.Empty);
        private void BtnInspectorSaveVideo_Click(object sender, RoutedEventArgs e) => SaveVideoRequested?.Invoke(this, EventArgs.Empty);
    }
}
