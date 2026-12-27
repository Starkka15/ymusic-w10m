// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using Newtonsoft.Json.Linq;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using YMusic.W10M.Models;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    /// <summary>A playlist, album, artist, channel or account feed: whatever an item's app link opens.</summary>
    public sealed partial class BrowsePage : Page
    {
        private BrowseTarget target;
        private FeedPage page;

        public BrowsePage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled;
            Feed.PageLoaded += OnPageLoaded;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            if (e.NavigationMode == NavigationMode.Back) return;
            target = (BrowseTarget)e.Parameter;
            page = null;
            TitleText.Text = target.Title ?? "";
            SubtitleText.Visibility = Visibility.Collapsed;
            ShowCover(target.Thumb, target.Url.StartsWith("/channel") || target.Url.Contains("browse?id=UC"));
            PlayButton.Visibility = ShuffleButton.Visibility = QueueButton.Visibility = DownloadButton.Visibility = SubscribeButton.Visibility = SaveButton.Visibility = Visibility.Collapsed;
            bool list = target.Url.StartsWith("/playlist") || target.Url.StartsWith("/ytmusic/browse");
            Feed.SourceUrl = target.Url.StartsWith("/playlist") ? target.Url : null;
            Feed.SourceTitle = target.Title;
            Feed.FallbackThumb = target.Url.StartsWith("/ytmusic/browse") ? target.Thumb : null;
            Feed.NeedsAccount = target.Url.StartsWith("/feed/") || target.Url == "/playlist?list=WL" || target.Url == "/playlist?list=LL";
            Feed.Load(ItemMenu.CommandFor(target.Url), new JObject { ["url"] = target.Url });
        }

        private void OnPageLoaded(FeedPage loaded)
        {
            page = loaded;
            if (!string.IsNullOrEmpty(loaded.Title)) { TitleText.Text = loaded.Title; Feed.SourceTitle = loaded.Title; }
            SubtitleText.Text = loaded.Subtitle ?? "";
            SubtitleText.Visibility = string.IsNullOrEmpty(loaded.Subtitle) ? Visibility.Collapsed : Visibility.Visible;
            bool tracks = Feed.Tracks.Count > 1;
            PlayButton.Visibility = ShuffleButton.Visibility = QueueButton.Visibility = DownloadButton.Visibility = tracks ? Visibility.Visible : Visibility.Collapsed;
            ShowFollowState();
        }

        // The picture of the card that led here, and a wash of its color behind the header.
        private async void ShowCover(string thumb, bool round)
        {
            var picture = Ui.Picture(thumb, 184);
            CoverFrame.Visibility = picture != null ? Visibility.Visible : Visibility.Collapsed;
            CoverFrame.CornerRadius = CoverFace.CornerRadius = new CornerRadius(round ? 46 : 8);
            Cover.ImageSource = picture;
            Backdrop.Fill = Ui.Brush("PageBrush");
            var shown = target;
            var tint = await Ui.TintAsync(thumb);
            if (shown == target) Backdrop.Fill = Ui.Backdrop(tint);
        }

        private void ShowFollowState()
        {
            bool channel = page != null && !string.IsNullOrEmpty(page.ChannelId);
            SubscribeButton.Visibility = channel ? Visibility.Visible : Visibility.Collapsed;
            if (channel) SubscribeButton.Content = page.Subscribed == true ? "Subscribed ✓" : "Subscribe";
            bool savable = page != null && !string.IsNullOrEmpty(page.SavePlaylistId);
            SaveButton.Visibility = savable ? Visibility.Visible : Visibility.Collapsed;
            if (savable) SaveButton.Content = page.Saved == true ? "Saved ✓" : "Save to library";
        }

        private void OnPlay(object sender, RoutedEventArgs e)
        {
            var tracks = Feed.Tracks;
            if (tracks.Count > 0) PlayerService.Instance.Play(tracks, 0, TitleText.Text, Feed.SourceUrl, Feed.HasMore);
        }

        private void OnShuffle(object sender, RoutedEventArgs e)
        {
            var tracks = Feed.Tracks;
            if (tracks.Count == 0) return;
            var player = PlayerService.Instance;
            if (!player.Shuffle) player.ToggleShuffle();
            player.Play(tracks, new Random().Next(tracks.Count), TitleText.Text, Feed.SourceUrl, Feed.HasMore);
        }

        private void OnQueue(object sender, RoutedEventArgs e) { PlayerService.Instance.AddToQueue(Feed.Tracks); }

        private async void OnDownload(object sender, RoutedEventArgs e)
        {
            var tracks = Feed.Tracks;
            if (tracks.Count == 0) return;
            var dialog = new ContentDialog { Title = "Download", Content = "Download the " + tracks.Count + " songs shown here to this phone?", PrimaryButtonText = "Download", SecondaryButtonText = "Cancel" };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) ItemMenu.Download(tracks);
        }

        private void OnShare(object sender, RoutedEventArgs e)
        {
            if (target == null) return;
            var item = new FeedItem { Kind = "playlist", Url = target.Url, Title = TitleText.Text };
            Ui.Share(item.ShareLink, TitleText.Text);
        }

        private async void OnSubscribe(object sender, RoutedEventArgs e)
        {
            if (page == null) return;
            if (!AccountService.Instance.SignedIn) { Ui.Notify("Sign in to subscribe"); Frame.Navigate(typeof(SignInPage)); return; }
            bool want = page.Subscribed != true;
            SubscribeButton.IsEnabled = false;
            try
            {
                await EngineHost.Instance.FeedAsync("yt/channel/subscribe", new JObject { ["channelId"] = page.ChannelId, ["subscribed"] = want });
                page.Subscribed = want;
            }
            catch (Exception error) { Ui.Notify(ItemMenu.Describe(error)); }
            SubscribeButton.IsEnabled = true;
            ShowFollowState();
        }

        private async void OnSave(object sender, RoutedEventArgs e)
        {
            if (page == null) return;
            if (!AccountService.Instance.SignedIn) { Ui.Notify("Sign in to save playlists"); Frame.Navigate(typeof(SignInPage)); return; }
            bool want = page.Saved != true;
            SaveButton.IsEnabled = false;
            try
            {
                await EngineHost.Instance.FeedAsync("yt/playlist/save", new JObject { ["playlistId"] = page.SavePlaylistId, ["saved"] = want });
                page.Saved = want;
                Ui.Notify(want ? "Saved to your library" : "Removed from your library");
            }
            catch (Exception error) { Ui.Notify(ItemMenu.Describe(error)); }
            SaveButton.IsEnabled = true;
            ShowFollowState();
        }
    }
}
