// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using System.ComponentModel;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Imaging;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    public sealed partial class MiniPlayer : UserControl
    {
        private string shownThumb;

        public MiniPlayer()
        {
            InitializeComponent();
            Loaded += (sender, e) =>
            {
                PlayerService.Instance.PropertyChanged += OnChanged;
                Refresh();
            };
            Unloaded += (sender, e) => PlayerService.Instance.PropertyChanged -= OnChanged;
        }

        private void OnChanged(object sender, PropertyChangedEventArgs e) { Refresh(); }

        private async System.Threading.Tasks.Task ShowWashAsync(string thumb)
        {
            var tint = await Ui.TintAsync(thumb);
            if (thumb == shownThumb) Bar.Background = Ui.Backdrop(tint, true, "PanelBrush");
        }

        private void Refresh()
        {
            var player = PlayerService.Instance;
            var track = player.Current;
            Bar.Visibility = track != null ? Visibility.Visible : Visibility.Collapsed;
            if (track == null) return;
            TitleText.Text = track.Title ?? "";
            SubtitleText.Text = player.State == "error" ? player.Error : track.Subtitle ?? "";
            if (shownThumb != track.Thumb)
            {
                shownThumb = track.Thumb;
                Uri uri;
                var wash = ShowWashAsync(shownThumb);
                Art.ImageSource = !string.IsNullOrEmpty(shownThumb) && Uri.TryCreate(shownThumb, UriKind.Absolute, out uri)
                    ? new BitmapImage(uri) { DecodePixelWidth = 88, DecodePixelType = DecodePixelType.Logical } : null;
            }
            Ring.IsActive = player.Busy;
            PlayButton.Opacity = player.Busy ? 0.35 : 1;
            PlayIcon.Symbol = player.PlayWhenReady && player.State != "ended" && player.State != "error" ? Symbol.Pause : Symbol.Play;
            Progress.Maximum = Math.Max(1, player.DurationMs);
            Progress.Value = Math.Min(player.PositionMs, Progress.Maximum);
        }

        private void OnToggle(object sender, RoutedEventArgs e) { PlayerService.Instance.Toggle(); }
        private void OnNext(object sender, RoutedEventArgs e) { PlayerService.Instance.Next(); }

        private void OnOpen(object sender, TappedRoutedEventArgs e)
        {
            if (e.OriginalSource is FrameworkElement && FindButton((FrameworkElement)e.OriginalSource)) return;
            var frame = Window.Current.Content as Frame;
            if (frame != null && !(frame.Content is NowPlayingPage)) frame.Navigate(typeof(NowPlayingPage));
        }

        // A tap that landed on one of the bar's buttons is that button's, not "open the player".
        private bool FindButton(FrameworkElement element)
        {
            DependencyObject at = element;
            while (at != null && at != Bar)
            {
                if (at is Button) return true;
                at = Windows.UI.Xaml.Media.VisualTreeHelper.GetParent(at);
            }
            return false;
        }
    }
}
