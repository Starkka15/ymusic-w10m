// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// One album, artist, genre, folder or playlist of the local library.
using System;
using System.Linq;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    public sealed partial class LocalListPage : Page
    {
        private LocalTarget target;
        private string shownCover;

        public LocalListPage()
        {
            InitializeComponent();
            Songs.Shown += OnShown;
        }

        private static LibraryService Library { get { return LibraryService.Instance; } }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            target = (LocalTarget)e.Parameter;
            Library.Changed += OnLibraryChanged;
            TitleText.Text = target.Title ?? "";
            bool playlist = target.Kind == "playlist";
            Songs.QueueTitle = target.Title;
            Songs.PlaylistId = playlist ? target.Key : null;
            Songs.SortKey = target.Kind == "auto" ? null : target.Kind;
            Songs.Sorts = target.Kind == "album" ? new[] { "track", "name", "date" } : playlist ? new[] { "manual", "name", "date" } : new[] { "name", "date" };
            Songs.EmptyText = playlist ? "This playlist is empty. Use Add to playlist in a song's menu." : target.Kind == "auto" ? "Nothing yet." : "No songs here.";
            SortButton.Visibility = target.Kind == "auto" ? Visibility.Collapsed : Visibility.Visible;
            ArrangeButton.Visibility = playlist ? Visibility.Visible : Visibility.Collapsed;
            MoreButton.Visibility = playlist || target.Kind == "folder" ? Visibility.Visible : Visibility.Collapsed;
            CoverFrame.CornerRadius = CoverFace.CornerRadius = new CornerRadius(target.Kind == "artist" ? 46 : 8);
            CoverGlyph.Glyph = target.Kind == "artist" ? "\uE77B" : target.Kind == "folder" ? "\uE8B7" : target.Kind == "genre" ? "\uE8EC" : target.Kind == "album" ? "\uE93C" : "\uE90B";
            shownCover = null;
            Cover.ImageSource = null;
            Backdrop.Fill = Ui.Brush("PageBrush");
            Songs.Show(() => LibraryRows.For(target));
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e) { Library.Changed -= OnLibraryChanged; }

        private void OnLibraryChanged()
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
            {
                if (target.Kind == "playlist")
                {
                    var playlist = Library.Playlist(target.Key);
                    if (playlist == null) { if (Frame.CanGoBack) Frame.GoBack(); return; }
                    target.Title = TitleText.Text = Songs.QueueTitle = playlist.Name;
                }
                Songs.Refresh();
            });
        }

        private async void OnShown()
        {
            var tracks = Songs.Tracks;
            long total = tracks.Sum(track => track.DurationMs);
            string count = tracks.Count + (tracks.Count == 1 ? " song" : " songs");
            string line = target.Kind == "folder" ? target.Key : target.Kind == "album" && tracks.Count > 0 ? tracks[0].ArtistOrUnknown : "";
            SubtitleText.Text = (line.Length > 0 ? line + "\n" : "") + count + (total > 0 ? " • " + Length(total) : "");
            string cover = Songs.Rows.Select(row => row.Thumb).FirstOrDefault(thumb => !string.IsNullOrEmpty(thumb));
            if (cover == shownCover) return;
            shownCover = cover;
            Cover.ImageSource = Ui.Picture(cover, 184);
            var tint = await Ui.TintAsync(cover);
            if (shownCover == cover) Backdrop.Fill = Ui.Backdrop(tint);
        }

        private static string Length(long milliseconds)
        {
            long minutes = milliseconds / 60000;
            return minutes >= 60 ? (minutes / 60) + " h " + (minutes % 60) + " min" : minutes + " min";
        }

        private System.Collections.Generic.List<Models.FeedItem> Items()
        {
            // Everything below this page: a folder or artist plays its subfolders and albums too.
            var tracks = Songs.Tracks;
            if (tracks.Count == 0) foreach (var row in Songs.Rows) tracks.AddRange(LibraryRows.TracksOf(row).Where(track => !tracks.Contains(track)));
            return Library.ToItems(tracks);
        }

        private void OnPlay(object sender, RoutedEventArgs e) { LocalList.PlayAll(Items(), false, target.Title); }
        private void OnShuffle(object sender, RoutedEventArgs e) { LocalList.PlayAll(Items(), true, target.Title); }
        private void OnSort(object sender, RoutedEventArgs e) { Songs.ShowSortMenu((FrameworkElement)sender); }
        private void OnFind(object sender, RoutedEventArgs e) { Songs.ToggleFilter(); }
        private void OnSelect(object sender, RoutedEventArgs e) { Songs.BeginSelect(); }
        private void OnArrange(object sender, RoutedEventArgs e) { Songs.BeginArrange(); }

        private void OnMore(object sender, RoutedEventArgs e)
        {
            var menu = new MenuFlyout();
            Action<string, Action> add = (text, action) =>
            {
                var entry = new MenuFlyoutItem { Text = text };
                entry.Click += (s, args) => action();
                menu.Items.Add(entry);
            };
            if (target.Kind == "playlist")
            {
                add("Rename", () => { var ignored = LocalPlaylistDialogs.RenameAsync(target.Key); });
                add("Delete playlist", () => { var ignored = LocalPlaylistDialogs.DeleteAsync(target.Key); });
            }
            else if (target.Kind == "folder")
            {
                add("Exclude folder", () => { Library.SetExcluded(target.Key, true); if (Frame.CanGoBack) Frame.GoBack(); });
            }
            menu.ShowAt((FrameworkElement)sender);
        }
    }
}
