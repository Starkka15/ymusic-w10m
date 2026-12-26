// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using System.ComponentModel;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using YMusic.W10M.Models;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    public sealed partial class NowPlayingPage : Page
    {
        private string shownThumb;
        private bool dragging;

        public NowPlayingPage()
        {
            InitializeComponent();
            QueueList.ItemsSource = PlayerService.Instance.Queue;
            // The slider follows playback except while a finger is on it; letting go seeks.
            Seek.AddHandler(PointerPressedEvent, new PointerEventHandler((sender, e) => dragging = true), true);
            Seek.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(OnSeekReleased), true);
            Seek.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnSeekReleased), true);
            Seek.ValueChanged += (sender, e) => { if (dragging) PositionText.Text = Clock((long)e.NewValue); };
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            PlayerService.Instance.PropertyChanged += OnChanged;
            Refresh();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            PlayerService.Instance.PropertyChanged -= OnChanged;
        }

        private void OnChanged(object sender, PropertyChangedEventArgs e) { Refresh(); }

        private void OnSeekReleased(object sender, PointerRoutedEventArgs e)
        {
            if (!dragging) return;
            dragging = false;
            PlayerService.Instance.Seek((long)Seek.Value);
        }

        private static string Clock(long milliseconds)
        {
            long seconds = Math.Max(0, milliseconds / 1000);
            return seconds >= 3600
                ? (seconds / 3600) + ":" + ((seconds / 60) % 60).ToString("00") + ":" + (seconds % 60).ToString("00")
                : (seconds / 60) + ":" + (seconds % 60).ToString("00");
        }

        private void Refresh()
        {
            var player = PlayerService.Instance;
            var track = player.Current;
            TitleText.Text = track != null ? track.Title ?? "" : "Nothing playing";
            SubtitleText.Text = track != null ? track.Subtitle ?? "" : "";
            ErrorText.Text = player.Error ?? "";
            ErrorText.Visibility = player.State == "error" && !string.IsNullOrEmpty(player.Error) ? Visibility.Visible : Visibility.Collapsed;
            string thumb = track != null ? track.ThumbLarge ?? track.Thumb : null;
            if (shownThumb != thumb)
            {
                shownThumb = thumb;
                Uri uri;
                Art.Source = !string.IsNullOrEmpty(thumb) && Uri.TryCreate(thumb, UriKind.Absolute, out uri)
                    ? new BitmapImage(uri) { DecodePixelWidth = 640 } : null;
            }
            Ring.IsActive = player.Busy;
            PlayIcon.Symbol = player.PlayWhenReady && player.State != "ended" && player.State != "error" ? Symbol.Pause : Symbol.Play;
            Seek.Maximum = Math.Max(1, player.DurationMs);
            Seek.IsEnabled = player.DurationMs > 0;
            if (!dragging)
            {
                Seek.Value = Math.Min(player.PositionMs, Seek.Maximum);
                PositionText.Text = Clock(player.PositionMs);
            }
            DurationText.Text = player.DurationMs > 0 ? Clock(player.DurationMs) : "";
            if (player.Index >= 0 && player.Index < player.Queue.Count && QueueList.SelectedIndex != player.Index)
                QueueList.SelectedIndex = player.Index;
        }

        private void OnToggle(object sender, RoutedEventArgs e) { PlayerService.Instance.Toggle(); }
        private void OnNext(object sender, RoutedEventArgs e) { PlayerService.Instance.Next(); }
        private void OnPrevious(object sender, RoutedEventArgs e) { PlayerService.Instance.Previous(); }

        private void OnQueueClick(object sender, ItemClickEventArgs e)
        {
            int index = PlayerService.Instance.Queue.IndexOf((FeedItem)e.ClickedItem);
            if (index >= 0) PlayerService.Instance.PlayAt(index);
        }
    }
}
