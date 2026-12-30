// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using YMusic.Core.Engine;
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
        // The like button's state, for the song it was fetched for.
        private string ratedId;
        private string likeStatus;
        private JObject rateTokens;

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
            PlayerService.Instance.Notice += Ui.Notify;
            Refresh();
            EnterVideo();
            if (AppSettings.Instance.Captions) StartCaptions();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            PlayerService.Instance.PropertyChanged -= OnChanged;
            PlayerService.Instance.Notice -= Ui.Notify;
            LeaveVideo();
            StopCaptions();
            if (PlayerService.Instance.Arranging)
            {
                QueueList.ReorderMode = ListViewReorderMode.Disabled;
                QueueList.CanReorderItems = false;
                QueueList.IsItemClickEnabled = true;
                ArrangeButton.Label = "arrange queue";
                PlayerService.Instance.Arranging = false;
            }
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
            string thumb = track != null ? Ui.ThumbOr(track.ThumbLarge ?? track.Thumb, track.Id) : null;
            if (shownThumb != thumb)
            {
                shownThumb = thumb;
                var wash = ShowBackdropAsync(thumb);
                Art.ImageSource = Ui.Cover(thumb, track != null ? track.Id : null, 640, () => shownThumb == thumb, picture => Art.ImageSource = picture);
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

            ShuffleIcon.Foreground = player.Shuffle ? Ui.Brush("AccentBrush") : Ui.Brush("DimBrush");
            RepeatIcon.Symbol = player.Repeat == RepeatMode.One ? Symbol.RepeatOne : Symbol.RepeatAll;
            RepeatIcon.Foreground = player.Repeat == RepeatMode.None ? Ui.Brush("DimBrush") : Ui.Brush("AccentBrush");

            if (player.SleepArmed)
            {
                var left = player.SleepLeft;
                SleepText.Text = player.SleepAtEndOfTrack ? "Stops at the end of this song"
                    : "Stops in " + (int)left.TotalMinutes + ":" + Math.Max(0, left.Seconds).ToString("00");
                SleepText.Visibility = Visibility.Visible;
            }
            else SleepText.Visibility = Visibility.Collapsed;
            if (Math.Abs(player.Speed - 1.0) > 0.001 && track != null) SubtitleText.Text = (track.Subtitle ?? "") + "  ·  " + player.Speed.ToString("0.##") + "x";

            QueueFootText.Text = player.LoadingMore ? "Loading more…" : player.HasMore ? "" : player.Queue.Count > 0 ? "End of queue" : "";
            QueueMoreButton.Visibility = player.HasMore && !player.LoadingMore ? Visibility.Visible : Visibility.Collapsed;

            string id = track != null ? track.Id : null;
            if (id != ratedId)
            {
                ratedId = id;
                likeStatus = null;
                rateTokens = null;
                ShowLike();
                if (id != null && id[0] != '@' && AccountService.Instance.SignedIn) { var ignored = LoadRatingAsync(id); }
            }
        }

        // ---- transport ----

        private void OnToggle(object sender, RoutedEventArgs e) { PlayerService.Instance.Toggle(); }
        private void OnNext(object sender, RoutedEventArgs e) { PlayerService.Instance.Next(); }
        private void OnPrevious(object sender, RoutedEventArgs e) { PlayerService.Instance.Previous(); }
        private void OnShuffle(object sender, RoutedEventArgs e) { PlayerService.Instance.ToggleShuffle(); }

        private void OnRepeat(object sender, RoutedEventArgs e)
        {
            var player = PlayerService.Instance;
            player.CycleRepeat();
            Ui.Notify(player.Repeat == RepeatMode.None ? "Repeat off" : player.Repeat == RepeatMode.All ? "Repeat all" : "Repeat this song");
        }

        // ---- queue ----

        private void OnQueueClick(object sender, ItemClickEventArgs e)
        {
            int index = PlayerService.Instance.Queue.IndexOf((FeedItem)e.ClickedItem);
            if (index >= 0) PlayerService.Instance.PlayAt(index);
        }

        private void OnQueueMore(object sender, RoutedEventArgs e) { PlayerService.Instance.EnsureAhead(true); }

        private void OnQueueRowMore(object sender, RoutedEventArgs e)
        {
            var anchor = (FrameworkElement)sender;
            var item = anchor.DataContext as FeedItem;
            var player = PlayerService.Instance;
            if (item == null) return;
            var menu = new MenuFlyout();
            Action<string, Action> add = (text, action) =>
            {
                var entry = new MenuFlyoutItem { Text = text };
                entry.Click += (s, args) => action();
                menu.Items.Add(entry);
            };
            add("Play next", () => player.MoveToPlayNext(player.Queue.IndexOf(item)));
            add("Remove from queue", () => player.RemoveAt(player.Queue.IndexOf(item)));
            if (!item.LocalOnly) add("Start radio", () => player.StartRadio(item));
            add("Add to playlist", () => { var ignored = PlaylistDialogs.AddToPlaylistAsync(item.Id); });
            if (!string.IsNullOrEmpty(item.ChannelUrl)) add("Go to artist", () => Ui.Open(item.ChannelUrl, item.ChannelTitle ?? item.Subtitle));
            if (!item.LocalOnly) add("Share", () => Ui.Share(item.ShareLink, item.Title));
            menu.ShowAt(anchor);
        }

        private const string OnlyOnPhone = "This song is only a file on this phone, not on YouTube";

        // ---- like ----

        private void ShowLike()
        {
            bool liked = likeStatus == "LIKE";
            LikeButton.Label = liked ? "liked" : "like";
            LikeButton.Foreground = liked ? Ui.Brush("AccentBrush") : new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.White);
            if (AppSettings.Instance.Theme == "light" && !liked) LikeButton.ClearValue(ForegroundProperty);
        }

        private async Task LoadRatingAsync(string videoId)
        {
            try
            {
                var details = await EngineHost.Instance.FeedAsync("yt/video-details", new JObject { ["videoId"] = videoId });
                if (ratedId != videoId) return;
                likeStatus = (string)details["likeStatus"];
                rateTokens = details["rateTokens"] as JObject;
                ShowLike();
            }
            catch (Exception error) { AppLog.Warn("nowplaying", "rating lookup failed: " + error.Message); }
        }

        private async void OnLike(object sender, RoutedEventArgs e)
        {
            var track = PlayerService.Instance.Current;
            if (track == null) return;
            if (track.LocalOnly) { Ui.Notify(OnlyOnPhone); return; }
            if (!AccountService.Instance.SignedIn) { Ui.Notify("Sign in to like songs"); Frame.Navigate(typeof(SignInPage)); return; }
            if (rateTokens == null) { await LoadRatingAsync(track.Id); if (rateTokens == null) { Ui.Notify("Could not reach YouTube for this song"); return; } }
            // Tapping the rating it already has takes it back.
            string want = likeStatus == "LIKE" ? "INDIFFERENT" : "LIKE";
            try
            {
                await EngineHost.Instance.FeedAsync("yt/video/rate", new JObject { ["videoId"] = track.Id, ["status"] = want, ["token"] = rateTokens[want] });
                if (ratedId == track.Id) { likeStatus = want; ShowLike(); }
                Ui.Notify(want == "LIKE" ? "Added to your liked songs" : "Removed from your liked songs");
            }
            catch (Exception error) { Ui.Notify(ItemMenu.Describe(error)); }
        }

        // ---- the bar ----

        private void OnAddToPlaylist(object sender, RoutedEventArgs e)
        {
            var track = PlayerService.Instance.Current;
            if (track != null) { var ignored = PlaylistDialogs.AddToPlaylistAsync(track.Id); }
        }

        private void OnShare(object sender, RoutedEventArgs e)
        {
            var track = PlayerService.Instance.Current;
            if (track != null && track.LocalOnly) { Ui.Notify(OnlyOnPhone); return; }
            if (track != null) Ui.Share(track.ShareLink, track.Title);
        }

        private void OnRadio(object sender, RoutedEventArgs e)
        {
            var track = PlayerService.Instance.Current;
            if (track != null) { PlayerService.Instance.StartRadio(track); Ui.Notify("Radio started from this song"); }
        }

        private void OnArtist(object sender, RoutedEventArgs e) { GoToArtist(); }
        private void OnArtistTapped(object sender, TappedRoutedEventArgs e) { GoToArtist(); }

        private void GoToArtist()
        {
            var player = PlayerService.Instance;
            if (player.Current == null) return;
            string url = !string.IsNullOrEmpty(player.Current.ChannelUrl) ? player.Current.ChannelUrl : player.CurrentChannelUrl;
            if (string.IsNullOrEmpty(url) && !string.IsNullOrEmpty(player.Current.LocalPath) && !string.IsNullOrEmpty(player.Current.Subtitle))
            {
                Frame.Navigate(typeof(LocalListPage), new LocalTarget { Kind = "artist", Key = player.Current.Subtitle, Title = player.Current.Subtitle });
                return;
            }
            if (string.IsNullOrEmpty(url)) { Ui.Notify("No artist page for this song"); return; }
            Ui.Open(url, player.Current.ChannelTitle ?? player.Current.Subtitle);
        }

        private void OnDetails(object sender, RoutedEventArgs e)
        {
            var track = PlayerService.Instance.Current;
            if (track != null && track.LocalOnly) { Ui.Notify(OnlyOnPhone); return; }
            if (track != null) Frame.Navigate(typeof(DetailsPage), track);
        }

        private async void OnLyrics(object sender, RoutedEventArgs e)
        {
            var track = PlayerService.Instance.Current;
            if (track == null) return;
            string query = (track.Subtitle + " " + track.Title + " lyrics").Trim();
            await Windows.System.Launcher.LaunchUriAsync(new Uri("https://www.google.com/search?q=" + Uri.EscapeDataString(query)));
        }

        private async Task ShowBackdropAsync(string thumb)
        {
            var tint = await Ui.TintAsync(thumb);
            if (thumb == shownThumb) Backdrop.Fill = Ui.Backdrop(tint);
        }

        // The cover stays square and as large as the space above the controls allows.
        private void OnArtHostSized(object sender, SizeChangedEventArgs e)
        {
            double side = Math.Max(0, Math.Min(Math.Min(e.NewSize.Width, e.NewSize.Height), 360));
            ArtFrame.Width = ArtFrame.Height = side;
        }

        private void OnDownload(object sender, RoutedEventArgs e)
        {
            var track = PlayerService.Instance.Current;
            if (track != null && track.LocalOnly) { Ui.Notify("This song is already a file on this phone"); return; }
            if (track != null) ItemMenu.Download(new[] { track });
        }

        // ---- captions ----

        private System.Threading.CancellationTokenSource captionStop;

        // The engine sends the lines to show as the song moves along.
        private async void StartCaptions()
        {
            StopCaptions();
            var stop = captionStop = new System.Threading.CancellationTokenSource();
            try
            {
                var engine = await EngineHost.Instance.PlayerAsync();
                if (stop.IsCancellationRequested) return;
                await engine.ListenAsync("player/caption", value =>
                {
                    var lines = value["lines"] as JArray;
                    string text = lines == null ? "" : string.Join("\n", lines.Select(line => (string)line["text"]).Where(line => !string.IsNullOrWhiteSpace(line)));
                    var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                    {
                        if (!ReferenceEquals(captionStop, stop)) return;
                        CaptionText.Text = text;
                        CaptionBox.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                    });
                }, stop.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { AppLog.Warn("captions", "caption session ended: " + error.Message); }
        }

        private void StopCaptions()
        {
            if (captionStop != null) { try { captionStop.Cancel(); } catch (Exception) { } }
            captionStop = null;
            CaptionBox.Visibility = Visibility.Collapsed;
            CaptionText.Text = "";
        }

        private async void OnCaptions(object sender, RoutedEventArgs e)
        {
            var player = PlayerService.Instance;
            if (player.Current == null || player.Current.LocalOnly || !string.IsNullOrEmpty(player.Current.LocalPath)) { Ui.Notify("Captions are for songs that stream"); return; }
            JArray tracks;
            DynamicEngine engine;
            try
            {
                engine = await EngineHost.Instance.PlayerAsync();
                tracks = (await engine.JsonCommandAsync("player/captions", new JObject()))["tracks"] as JArray;
            }
            catch (Exception error) { Ui.Notify(ItemMenu.Describe(error)); return; }
            if (tracks == null || tracks.Count == 0) { Ui.Notify("This one has no captions"); return; }
            var menu = new MenuFlyout();
            var off = new MenuFlyoutItem { Text = AppSettings.Instance.Captions ? "Off" : "Off (current)" };
            off.Click += async (s, a) =>
            {
                AppSettings.Instance.Captions = false;
                StopCaptions();
                try { await engine.JsonCommandAsync("player/setCaption", new JObject { ["vssId"] = null, ["visible"] = false }); } catch (Exception) { }
            };
            menu.Items.Add(off);
            foreach (var track in tracks)
            {
                string vss = (string)track["vssId"];
                string kind = (string)track["kind"] ?? "";
                var entry = new MenuFlyoutItem { Text = ((string)track["displayName"] ?? (string)track["languageCode"] ?? vss) + (kind.StartsWith("asr") && !((string)track["displayName"] ?? "").Contains("auto") ? " (automatic)" : "") };
                entry.Click += async (s, a) =>
                {
                    try
                    {
                        await engine.JsonCommandAsync("player/setCaption", new JObject { ["vssId"] = vss, ["visible"] = true });
                        AppSettings.Instance.Captions = true;
                        StartCaptions();
                    }
                    catch (Exception error) { Ui.Notify(ItemMenu.Describe(error)); }
                };
                menu.Items.Add(entry);
            }
            menu.ShowAt(ArtHost);
        }

        // ---- video ----

        private UwpMediaOutput videoOutput;
        private Windows.System.Display.DisplayRequest awake;

        private void EnterVideo()
        {
            VideoButton.Label = AppSettings.Instance.Video ? "audio only" : "show video";
            App.BackIntercept = () =>
            {
                if (!VideoView.IsFullWindow) return false;
                VideoView.IsFullWindow = false;
                return true;
            };
            videoOutput = EngineHost.Instance.Output;
            if (videoOutput == null) return;
            videoOutput.VideoChanged += OnVideoChanged;
            ShowVideo();
        }

        private void LeaveVideo()
        {
            App.BackIntercept = null;
            if (videoOutput != null) videoOutput.VideoChanged -= OnVideoChanged;
            videoOutput = null;
            VideoView.IsFullWindow = false;
            VideoView.SetMediaPlayer(null);
            VideoView.Visibility = Visibility.Collapsed;
            ArtFrame.Visibility = Visibility.Visible;
            KeepAwake(false);
        }

        private void OnVideoChanged()
        {
            var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, ShowVideo);
        }

        private void ShowVideo()
        {
            if (videoOutput == null) return;
            bool on = videoOutput.HasVideo;
            if (on) VideoView.SetMediaPlayer(videoOutput.Player);
            else { VideoView.IsFullWindow = false; VideoView.SetMediaPlayer(null); }
            VideoView.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            ArtFrame.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            KeepAwake(on);
        }

        // The screen stays on while a picture is showing.
        private void KeepAwake(bool on)
        {
            try
            {
                if (on && awake == null) { awake = new Windows.System.Display.DisplayRequest(); awake.RequestActive(); }
                else if (!on && awake != null) { awake.RequestRelease(); awake = null; }
            }
            catch (Exception) { awake = null; }
        }

        private void OnVideoTapped(object sender, TappedRoutedEventArgs e) { VideoView.IsFullWindow = !VideoView.IsFullWindow; }

        private void OnVideoToggle(object sender, RoutedEventArgs e)
        {
            var player = PlayerService.Instance;
            if (player.Current != null && (player.Current.LocalOnly || !string.IsNullOrEmpty(player.Current.LocalPath)) && !AppSettings.Instance.Video)
                Ui.Notify("Video will show for songs that stream; this one plays from the phone");
            AppSettings.Instance.Video = !AppSettings.Instance.Video;
            VideoButton.Label = AppSettings.Instance.Video ? "audio only" : "show video";
            player.ApplyVideo();
        }

        // Drag the songs of up next into a new order; tap the button again when done.
        private void OnArrangeQueue(object sender, RoutedEventArgs e)
        {
            var player = PlayerService.Instance;
            bool on = !player.Arranging;
            if (on && player.Queue.Count < 2) { Ui.Notify("Nothing to arrange"); return; }
            if (on) Tabs.SelectedIndex = 1;
            QueueList.CanReorderItems = on;
            QueueList.AllowDrop = on;
            QueueList.ReorderMode = on ? ListViewReorderMode.Enabled : ListViewReorderMode.Disabled;
            QueueList.IsItemClickEnabled = !on;
            player.Arranging = on;
            ArrangeButton.Label = on ? "done arranging" : "arrange queue";
            Ui.Notify(on ? "Drag songs by their handles, then choose \"done arranging\"" : "Queue order saved");
        }

        private void OnSaveQueue(object sender, RoutedEventArgs e)
        {
            var player = PlayerService.Instance;
            var ids = player.Queue.Where(item => !item.LocalOnly).Select(item => item.Id).Distinct().ToList();
            if (ids.Count == 0) { Ui.Notify("The queue is empty"); return; }
            var ignored = PlaylistDialogs.CreateAsync(ids, "");
        }

        private async void OnReload(object sender, RoutedEventArgs e)
        {
            var player = PlayerService.Instance;
            if (player.Current == null) return;
            await EngineHost.Instance.ResetPlayerAsync();
            player.PlayAt(player.Index);
        }

        private async void OnSleep(object sender, RoutedEventArgs e)
        {
            var player = PlayerService.Instance;
            var panel = new StackPanel();
            var slider = new Slider { Minimum = 5, Maximum = 180, StepFrequency = 5, Value = Math.Max(5, Math.Min(180, AppSettings.Instance.SleepMinutes)), Header = "" };
            Action label = () => slider.Header = "Stop after " + (int)slider.Value + " minutes";
            slider.ValueChanged += (s, args) => label();
            label();
            panel.Children.Add(slider);
            var presets = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (int minutes in new[] { 15, 30, 45, 60, 90 })
            {
                int value = minutes;
                var preset = new Button { Content = value.ToString(), Margin = new Thickness(0, 0, 6, 0), MinWidth = 44, Padding = new Thickness(6, 4, 6, 4) };
                preset.Click += (s, args) => slider.Value = value;
                presets.Children.Add(preset);
            }
            panel.Children.Add(presets);
            var dialog = new ContentDialog { Title = "Sleep timer", Content = panel, PrimaryButtonText = "Start", SecondaryButtonText = "Cancel" };
            bool endOfTrack = false, off = false, addFive = false;
            var end = new Button { Content = "At the end of this song", Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
            end.Click += (s, args) => { endOfTrack = true; dialog.Hide(); };
            panel.Children.Add(end);
            if (player.SleepArmed)
            {
                if (!player.SleepAtEndOfTrack)
                {
                    var more = new Button { Content = "+5 minutes", Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
                    more.Click += (s, args) => { addFive = true; dialog.Hide(); };
                    panel.Children.Add(more);
                }
                var stop = new Button { Content = "Turn off", Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
                stop.Click += (s, args) => { off = true; dialog.Hide(); };
                panel.Children.Add(stop);
            }
            var result = await dialog.ShowAsync();
            if (off) { player.SleepOff(); Ui.Notify("Sleep timer off"); }
            else if (addFive) player.SleepAddMinutes(5);
            else if (endOfTrack) player.SleepAtTrackEnd();
            else if (result == ContentDialogResult.Primary) player.SleepIn((int)slider.Value);
        }

        private void OnSound(object sender, RoutedEventArgs e) { Frame.Navigate(typeof(SoundPage)); }

        private async void OnSpeed(object sender, RoutedEventArgs e)
        {
            var player = PlayerService.Instance;
            var panel = new StackPanel();
            var slider = new Slider { Minimum = 0.25, Maximum = 3, StepFrequency = 0.05, Value = player.Speed };
            Action label = () => slider.Header = "Speed " + slider.Value.ToString("0.00") + "x";
            slider.ValueChanged += (s, args) => label();
            label();
            panel.Children.Add(slider);
            var presets = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (double speed in new[] { 0.5, 0.75, 1, 1.25, 1.5, 2 })
            {
                double value = speed;
                var preset = new Button { Content = value.ToString("0.##"), Margin = new Thickness(0, 0, 4, 0), MinWidth = 40, Padding = new Thickness(4) };
                preset.Click += (s, args) => slider.Value = value;
                presets.Children.Add(preset);
            }
            panel.Children.Add(presets);
            var dialog = new ContentDialog { Title = "Playback speed", Content = panel, PrimaryButtonText = "Set", SecondaryButtonText = "Cancel" };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) player.SetSpeed(slider.Value);
        }
    }
}
