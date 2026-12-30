// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// One list of library rows (songs, albums, artists, genres, folders, playlists) with upstream's
// sort, find, multi-select and arrange, shared by the Library tabs and the pages they open.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using YMusic.W10M.Models;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    public sealed class LibraryRow
    {
        /// <summary>track, album, artist, genre, folder, playlist or auto.</summary>
        public string Kind;
        public string Key;
        public LocalTrack Track;
        public List<LocalTrack> Group;
        public bool Excluded, ExtraRoot;
        public long SortDate;
        public int SortNumber;

        public string Title { get; set; }
        public string Line { get; set; }
        public string Side { get; set; }
        public string Thumb { get; set; }
        public string Glyph { get; set; }
        public bool Round { get; set; }
        public double Fade { get { return Excluded ? 0.4 : 1.0; } }
        public CornerRadius Corner { get { return new CornerRadius(Round ? 200 : 4); } }
    }

    /// <summary>What a library page shows: an album, artist, genre, folder, playlist or automatic list.</summary>
    public sealed class LocalTarget
    {
        public string Kind, Key, Title;
    }

    /// <summary>Builds the rows of each library view from the index.</summary>
    public static class LibraryRows
    {
        private static LibraryService Library { get { return LibraryService.Instance; } }

        private static string Count(int n, string one, string many) { return n + " " + (n == 1 ? one : many); }

        public static LibraryRow Song(LocalTrack track, int number = 0)
        {
            return new LibraryRow
            {
                Kind = "track", Key = track.Code, Track = track, Title = track.Title,
                Line = string.IsNullOrEmpty(track.Album) ? track.ArtistOrUnknown : track.ArtistOrUnknown + " • " + track.Album,
                Side = LibraryService.Clock(track.DurationMs), Thumb = Library.ArtFor(track) ?? YoutubeArt(track), Glyph = "\uE8D6",
                SortDate = track.DateAdded, SortNumber = number > 0 ? number : track.TrackNumber,
            };
        }

        private static string YoutubeArt(LocalTrack track) { return string.IsNullOrEmpty(track.VideoId) ? null : "https://i.ytimg.com/vi/" + track.VideoId + "/mqdefault.jpg"; }

        public static List<LibraryRow> Songs(IEnumerable<LocalTrack> tracks) { return tracks.Select(track => Song(track)).ToList(); }

        public static List<LibraryRow> Albums(IEnumerable<LocalTrack> tracks)
        {
            return tracks.GroupBy(track => track.AlbumKey).Select(group =>
            {
                var first = group.First();
                var withArt = group.FirstOrDefault(track => Library.ArtFor(track) != null) ?? first;
                return new LibraryRow
                {
                    Kind = "album", Key = group.Key, Group = group.ToList(), Title = first.AlbumOrUnknown,
                    Line = first.ArtistOrUnknown + " • " + Count(group.Count(), "song", "songs"),
                    Thumb = Library.ArtFor(withArt) ?? YoutubeArt(first), Glyph = "\uE93C", SortDate = group.Max(track => track.DateAdded), SortNumber = group.Max(track => track.Year),
                };
            }).OrderBy(row => row.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static List<LibraryRow> Artists(IEnumerable<LocalTrack> tracks)
        {
            return tracks.GroupBy(track => track.ArtistOrUnknown, StringComparer.CurrentCultureIgnoreCase).Select(group =>
            {
                var withArt = group.FirstOrDefault(track => Library.ArtFor(track) != null);
                int albums = group.Select(track => track.AlbumKey).Distinct().Count();
                return new LibraryRow
                {
                    Kind = "artist", Key = group.Key, Group = group.ToList(), Title = group.Key, Round = true,
                    Line = Count(albums, "album", "albums") + " • " + Count(group.Count(), "song", "songs"),
                    Thumb = withArt != null ? Library.ArtFor(withArt) : null, Glyph = "\uE77B", SortDate = group.Max(track => track.DateAdded),
                };
            }).OrderBy(row => row.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static List<LibraryRow> Genres(IEnumerable<LocalTrack> tracks)
        {
            return tracks.GroupBy(track => track.GenreOrUnknown, StringComparer.CurrentCultureIgnoreCase).Select(group => new LibraryRow
            {
                Kind = "genre", Key = group.Key, Group = group.ToList(), Title = group.Key, Line = Count(group.Count(), "song", "songs"),
                Glyph = "\uE8EC", SortDate = group.Max(track => track.DateAdded),
            }).OrderBy(row => row.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static LibraryRow Folder(LibraryFolder folder, bool root)
        {
            var inside = folder.Excluded ? new List<LocalTrack>() : Library.Under(folder.Path);
            return new LibraryRow
            {
                Kind = "folder", Key = folder.Path, Group = inside, Title = folder.Name, Excluded = folder.Excluded,
                ExtraRoot = root && Library.IsExtraFolder(folder.Path),
                Line = folder.Excluded ? "Excluded" : root ? folder.Path + " • " + Count(inside.Count, "song", "songs") : Count(inside.Count, "song", "songs"),
                Glyph = "\uE8B7", SortDate = inside.Count > 0 ? inside.Max(track => track.DateAdded) : 0,
            };
        }

        public static List<LibraryRow> Playlists()
        {
            var rows = new List<LibraryRow>
            {
                Auto("recent_added", "Recently added", "The newest songs on this phone", "\uE823"),
                Auto("recent_play", "Recently played", "What you listened to last", "\uE81C"),
                Auto("top", "Top tracks", "What you play the most", "\uE734"),
            };
            foreach (var playlist in Library.Playlists().OrderBy(list => list.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var songs = Library.PlaylistTracks(playlist.Id);
                var withArt = songs.FirstOrDefault(track => Library.ArtFor(track) != null);
                rows.Add(new LibraryRow
                {
                    Kind = "playlist", Key = playlist.Id, Title = playlist.Name, Line = Count(songs.Count, "song", "songs"), Group = songs,
                    Thumb = withArt != null ? Library.ArtFor(withArt) : null, Glyph = "\uE90B", SortDate = playlist.Created,
                });
            }
            return rows;
        }

        private static LibraryRow Auto(string key, string title, string line, string glyph)
        {
            return new LibraryRow { Kind = "auto", Key = key, Title = title, Line = line, Glyph = glyph, SortDate = long.MaxValue };
        }

        /// <summary>The songs an automatic playlist holds right now.</summary>
        public static List<LocalTrack> AutoTracks(string key)
        {
            if (key == "recent_added") return Library.Tracks().OrderByDescending(track => track.DateAdded).Take(100).ToList();
            var played = key == "top" ? HistoryStore.Instance.TopTracks(500) : HistoryStore.Instance.RecentTracks(500);
            var result = new List<LocalTrack>();
            foreach (var item in played)
            {
                var track = Library.Find(item.Id) ?? (string.IsNullOrEmpty(item.LocalPath) ? null : Library.FindByPath(item.LocalPath));
                if (track != null && !result.Contains(track)) result.Add(track);
                if (result.Count >= 100) break;
            }
            return result;
        }

        /// <summary>The songs behind any row, in play order.</summary>
        public static List<LocalTrack> TracksOf(LibraryRow row)
        {
            if (row.Kind == "track") return new List<LocalTrack> { row.Track };
            if (row.Kind == "auto") return AutoTracks(row.Key);
            if (row.Kind == "playlist") return Library.PlaylistTracks(row.Key);
            var list = row.Group ?? new List<LocalTrack>();
            if (row.Kind == "album") return list.OrderBy(track => track.TrackNumber).ThenBy(track => track.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
            return list;
        }

        /// <summary>The rows of a page opened from a row.</summary>
        public static List<LibraryRow> For(LocalTarget target)
        {
            var all = Library.Tracks();
            switch (target.Kind)
            {
                case "album":
                    return all.Where(track => track.AlbumKey == target.Key).OrderBy(track => track.TrackNumber).ThenBy(track => track.Title, StringComparer.CurrentCultureIgnoreCase).Select(track => Song(track)).ToList();
                case "artist":
                {
                    var mine = all.Where(track => string.Equals(track.ArtistOrUnknown, target.Key, StringComparison.CurrentCultureIgnoreCase)).ToList();
                    var rows = Albums(mine);
                    rows.AddRange(Songs(mine));
                    return rows;
                }
                case "genre":
                    return Songs(all.Where(track => string.Equals(track.GenreOrUnknown, target.Key, StringComparison.CurrentCultureIgnoreCase)));
                case "folder":
                {
                    List<LibraryFolder> folders;
                    List<LocalTrack> songs;
                    Library.Children(target.Key, out folders, out songs);
                    var rows = folders.Select(folder => Folder(folder, false)).ToList();
                    rows.AddRange(Songs(songs));
                    return rows;
                }
                case "playlist":
                {
                    int number = 0;
                    return Library.PlaylistTracks(target.Key).Select(track => Song(track, ++number)).ToList();
                }
                case "auto":
                {
                    int number = 0;
                    return AutoTracks(target.Key).Select(track => Song(track, ++number)).ToList();
                }
            }
            return new List<LibraryRow>();
        }
    }

    public sealed partial class LocalList : UserControl
    {
        private Func<List<LibraryRow>> source;
        private List<LibraryRow> rows = new List<LibraryRow>();
        private ObservableCollection<LibraryRow> arranging;
        private bool selecting;

        /// <summary>The name of the queue songs from this list play under.</summary>
        public string QueueTitle { get; set; }
        /// <summary>Set when the list is a local playlist: rows can be removed and arranged.</summary>
        public string PlaylistId { get; set; }
        /// <summary>Where the sort choice of this list is remembered; null keeps the source's own order.</summary>
        public string SortKey { get; set; }
        /// <summary>name, date, track, manual: which sort choices this list offers, the first being its default.</summary>
        public string[] Sorts { get; set; } = { "name", "date" };
        public string EmptyText { get; set; } = "Nothing here.";
        public event Action Shown;

        public LocalList() { InitializeComponent(); }

        private static LibraryService Library { get { return LibraryService.Instance; } }
        private static PlayerService Player { get { return PlayerService.Instance; } }

        public bool HasSource { get { return source != null; } }
        public List<LibraryRow> Rows { get { return rows; } }
        public List<LocalTrack> Tracks { get { return rows.Where(row => row.Kind == "track").Select(row => row.Track).ToList(); } }
        public bool Arranging { get { return arranging != null; } }

        /// <summary>Null forgets the list, so its tab builds it again when next shown.</summary>
        public void Show(Func<List<LibraryRow>> provider)
        {
            source = provider;
            if (provider == null) { rows = new List<LibraryRow>(); List.ItemsSource = null; return; }
            Refresh();
        }

        // ---- sorting ----

        public string Sort
        {
            get { string saved = SortKey == null ? null : AppSettings.Instance.AppString("library.sort." + SortKey, null); return saved != null && Sorts.Contains(saved) ? saved : Sorts[0]; }
            set { if (SortKey != null) AppSettings.Instance.AppSet("library.sort." + SortKey, value); Refresh(); }
        }

        public bool Descending
        {
            get { return SortKey != null && AppSettings.Instance.AppBool("library.sortDesc." + SortKey, false); }
            set { if (SortKey != null) AppSettings.Instance.AppSet("library.sortDesc." + SortKey, value); Refresh(); }
        }

        private static string SortName(string sort) { return sort == "date" ? "Date added" : sort == "track" ? "Track number" : sort == "manual" ? "Playlist order" : "Name"; }

        public void ShowSortMenu(FrameworkElement anchor)
        {
            var menu = new MenuFlyout();
            foreach (string sort in Sorts)
            {
                string choice = sort;
                var entry = new ToggleMenuFlyoutItem { Text = SortName(sort), IsChecked = Sort == sort };
                entry.Click += (sender, e) => Sort = choice;
                menu.Items.Add(entry);
            }
            menu.Items.Add(new MenuFlyoutSeparator());
            var ascending = new ToggleMenuFlyoutItem { Text = "Ascending", IsChecked = !Descending };
            ascending.Click += (sender, e) => Descending = false;
            var descending = new ToggleMenuFlyoutItem { Text = "Descending", IsChecked = Descending };
            descending.Click += (sender, e) => Descending = true;
            menu.Items.Add(ascending);
            menu.Items.Add(descending);
            menu.ShowAt(anchor);
        }

        private List<LibraryRow> Sorted(List<LibraryRow> list)
        {
            if (SortKey == null) return list;
            string sort = Sort;
            // Groups (albums in an artist, subfolders in a folder) stay above the songs.
            var groups = list.Where(row => row.Kind != "track").ToList();
            var songs = list.Where(row => row.Kind == "track").ToList();
            Func<List<LibraryRow>, List<LibraryRow>> order = part =>
            {
                IEnumerable<LibraryRow> result = part;
                if (sort == "name") result = part.OrderBy(row => row.Title, StringComparer.CurrentCultureIgnoreCase);
                else if (sort == "date") result = part.OrderBy(row => row.SortDate);
                else if (sort == "track") result = part.OrderBy(row => row.SortNumber).ThenBy(row => row.Title, StringComparer.CurrentCultureIgnoreCase);
                var ordered = result.ToList();
                if (Descending) ordered.Reverse();
                return ordered;
            };
            // Automatic playlists stay on top of the playlists tab whatever the order.
            var pinned = groups.Where(row => row.Kind == "auto").ToList();
            var rest = order(groups.Where(row => row.Kind != "auto").ToList());
            return pinned.Concat(rest).Concat(order(songs)).ToList();
        }

        // ---- showing ----

        public void Refresh()
        {
            if (source == null || Arranging) return;
            List<LibraryRow> list;
            try { list = Sorted(source()); }
            catch (Exception error) { AppLog.Warn("library", "list failed: " + error.Message); list = new List<LibraryRow>(); }
            string filter = FilterBox.Visibility == Visibility.Visible ? FilterBox.Text.Trim() : "";
            if (filter.Length > 0)
                list = list.Where(row => Contains(row.Title, filter) || Contains(row.Line, filter)).ToList();
            rows = list;
            List.ItemsSource = rows;
            Empty.Text = filter.Length > 0 ? "Nothing matches \"" + filter + "\"." : EmptyText;
            Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var handler = Shown;
            if (handler != null) handler();
        }

        private static bool Contains(string text, string part) { return !string.IsNullOrEmpty(text) && text.IndexOf(part, StringComparison.CurrentCultureIgnoreCase) >= 0; }

        public void ToggleFilter()
        {
            bool show = FilterBox.Visibility != Visibility.Visible;
            FilterBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) FilterBox.Focus(FocusState.Programmatic);
            else { FilterBox.Text = ""; Refresh(); }
        }

        private void OnFilterChanged(object sender, TextChangedEventArgs e) { Refresh(); }

        // ---- taps ----

        private void OnClick(object sender, ItemClickEventArgs e)
        {
            if (selecting || Arranging) return;
            var row = (LibraryRow)e.ClickedItem;
            if (row.Kind == "track")
            {
                var tracks = Tracks;
                Player.Play(Library.ToItems(tracks), Math.Max(0, tracks.IndexOf(row.Track)), QueueTitle);
                return;
            }
            if (row.Excluded) { Ui.Notify("This folder is excluded. Use its menu to include it again."); return; }
            if (Ui.Frame != null) Ui.Frame.Navigate(typeof(LocalListPage), new LocalTarget { Kind = row.Kind, Key = row.Key, Title = row.Title });
        }

        private static MenuFlyoutItem Entry(string text, Action action)
        {
            var entry = new MenuFlyoutItem { Text = text };
            entry.Click += (sender, e) => action();
            return entry;
        }

        private void OnMore(object sender, RoutedEventArgs e)
        {
            var anchor = (FrameworkElement)sender;
            var row = anchor.DataContext as LibraryRow;
            if (row == null || Arranging) return;
            var menu = new MenuFlyout();
            if (row.Kind == "folder" && row.Excluded)
            {
                menu.Items.Add(Entry("Include folder", () => Library.SetExcluded(row.Key, false)));
                menu.ShowAt(anchor);
                return;
            }
            Func<List<FeedItem>> items = () => Library.ToItems(LibraryRows.TracksOf(row));
            if (row.Kind == "track")
            {
                var track = row.Track;
                var item = Library.ToItem(track);
                menu.Items.Add(Entry("Play this only", () => Player.Play(new List<FeedItem> { item }, 0)));
                menu.Items.Add(Entry("Play next", () => Player.PlayNext(item)));
                menu.Items.Add(Entry("Add to queue", () => Player.AddToQueue(item)));
                menu.Items.Add(Entry("Add to playlist", () => { var ignored = LocalPlaylistDialogs.AddAsync(new[] { track.Code }); }));
                if (!string.IsNullOrEmpty(track.Album))
                    menu.Items.Add(Entry("Go to album", () => Ui.Frame.Navigate(typeof(LocalListPage), new LocalTarget { Kind = "album", Key = track.AlbumKey, Title = track.AlbumOrUnknown })));
                menu.Items.Add(Entry("Go to artist", () => Ui.Frame.Navigate(typeof(LocalListPage), new LocalTarget { Kind = "artist", Key = track.ArtistOrUnknown, Title = track.ArtistOrUnknown })));
                if (!item.LocalOnly)
                {
                    menu.Items.Add(Entry("Start radio", () => Player.StartRadio(item)));
                    menu.Items.Add(Entry("Share", () => Ui.Share(item.ShareLink, item.Title)));
                }
                if (PlaylistId != null) menu.Items.Add(Entry("Remove from playlist", () => Library.RemoveFromPlaylist(PlaylistId, new[] { track.Code })));
                menu.Items.Add(Entry("Delete from phone", () => { var ignored = DeleteAsync(new List<LocalTrack> { track }); }));
            }
            else
            {
                menu.Items.Add(Entry("Play", () => PlayAll(items(), false, row.Title)));
                menu.Items.Add(Entry("Shuffle", () => PlayAll(items(), true, row.Title)));
                menu.Items.Add(Entry("Play next", () => { var list = items(); list.Reverse(); foreach (var item in list) Player.PlayNext(item); }));
                menu.Items.Add(Entry("Add to queue", () => Player.AddToQueue(items())));
                menu.Items.Add(Entry("Add to playlist", () => { var ignored = LocalPlaylistDialogs.AddAsync(LibraryRows.TracksOf(row).Select(track => track.Code).ToList()); }));
                if (row.Kind == "playlist")
                {
                    menu.Items.Add(Entry("Rename", () => { var ignored = LocalPlaylistDialogs.RenameAsync(row.Key); }));
                    menu.Items.Add(Entry("Delete playlist", () => { var ignored = LocalPlaylistDialogs.DeleteAsync(row.Key); }));
                }
                if (row.Kind == "folder")
                {
                    menu.Items.Add(Entry("Exclude folder", () => Library.SetExcluded(row.Key, true)));
                    if (row.ExtraRoot) menu.Items.Add(Entry("Remove folder", () => Library.RemoveFolder(row.Key)));
                }
            }
            menu.ShowAt(anchor);
        }

        public static void PlayAll(List<FeedItem> items, bool shuffle, string title)
        {
            if (items.Count == 0) { Ui.Notify("No songs here"); return; }
            if (shuffle != Player.Shuffle) Player.ToggleShuffle();
            Player.Play(items, shuffle ? new Random().Next(items.Count) : 0, title);
        }

        private static async Task DeleteAsync(List<LocalTrack> tracks)
        {
            if (tracks.Count == 0) return;
            string what = tracks.Count == 1 ? "\"" + tracks[0].Title + "\"" : tracks.Count + " songs";
            var dialog = new ContentDialog { Title = "Delete from phone", Content = "Delete " + what + " from this phone? The files are removed for good.", PrimaryButtonText = "Delete", SecondaryButtonText = "Cancel" };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            int removed = await Library.DeleteFromDiskAsync(tracks);
            Ui.Notify(removed == tracks.Count ? "Deleted" : removed + " of " + tracks.Count + " deleted");
        }

        // ---- multi-select ----

        public void BeginSelect()
        {
            if (Arranging) return;
            selecting = true;
            List.SelectionMode = ListViewSelectionMode.Multiple;
            List.IsItemClickEnabled = false;
            SelectedRemove.Visibility = PlaylistId != null ? Visibility.Visible : Visibility.Collapsed;
            SelectionBar.Visibility = Visibility.Visible;
        }

        private void EndSelect()
        {
            selecting = false;
            List.SelectionMode = ListViewSelectionMode.None;
            List.IsItemClickEnabled = true;
            SelectionBar.Visibility = Visibility.Collapsed;
        }

        private List<LocalTrack> Selected()
        {
            var result = new List<LocalTrack>();
            // In the order shown, not the order tapped.
            foreach (var row in rows) if (List.SelectedItems.Contains(row)) foreach (var track in LibraryRows.TracksOf(row)) if (!result.Contains(track)) result.Add(track);
            if (result.Count == 0) Ui.Notify("Nothing selected");
            return result;
        }

        private void OnSelectAll(object sender, RoutedEventArgs e)
        {
            if (List.SelectedItems.Count == rows.Count) List.SelectedItems.Clear();
            else List.SelectAll();
        }

        private void OnSelectedPlayNext(object sender, RoutedEventArgs e)
        {
            var items = Library.ToItems(Selected());
            if (items.Count == 0) return;
            items.Reverse();
            foreach (var item in items) Player.PlayNext(item);
            EndSelect();
        }

        private void OnSelectedQueue(object sender, RoutedEventArgs e)
        {
            var items = Library.ToItems(Selected());
            if (items.Count == 0) return;
            Player.AddToQueue(items);
            EndSelect();
        }

        private async void OnSelectedPlaylist(object sender, RoutedEventArgs e)
        {
            var tracks = Selected();
            if (tracks.Count == 0) return;
            await LocalPlaylistDialogs.AddAsync(tracks.Select(track => track.Code).ToList());
            EndSelect();
        }

        private void OnSelectedRemove(object sender, RoutedEventArgs e)
        {
            var tracks = Selected();
            if (tracks.Count == 0 || PlaylistId == null) return;
            EndSelect();
            Library.RemoveFromPlaylist(PlaylistId, tracks.Select(track => track.Code).ToList());
        }

        private async void OnSelectedDelete(object sender, RoutedEventArgs e)
        {
            var tracks = Selected();
            if (tracks.Count == 0) return;
            EndSelect();
            await DeleteAsync(tracks);
        }

        // ---- arrange (a playlist's own order) ----

        public void BeginArrange()
        {
            if (PlaylistId == null || selecting) return;
            if (FilterBox.Visibility == Visibility.Visible) ToggleFilter();
            int number = 0;
            arranging = new ObservableCollection<LibraryRow>(Library.PlaylistTracks(PlaylistId).Select(track => LibraryRows.Song(track, ++number)));
            List.ItemsSource = arranging;
            List.IsItemClickEnabled = false;
            List.CanReorderItems = true;
            List.AllowDrop = true;
            List.ReorderMode = ListViewReorderMode.Enabled;
            foreach (var child in ((StackPanel)SelectionBar.Children[0]).Children) child.Visibility = Visibility.Collapsed;
            SelectionBar.Visibility = Visibility.Visible;
            Ui.Notify("Drag songs into the order you want, then tap Done");
        }

        private void OnDone(object sender, RoutedEventArgs e)
        {
            if (Arranging)
            {
                var order = arranging.Select(row => row.Key).ToList();
                arranging = null;
                List.ReorderMode = ListViewReorderMode.Disabled;
                List.CanReorderItems = false;
                List.AllowDrop = false;
                List.IsItemClickEnabled = true;
                SelectionBar.Visibility = Visibility.Collapsed;
                foreach (var child in ((StackPanel)SelectionBar.Children[0]).Children) child.Visibility = Visibility.Visible;
                // Arranging by hand means wanting to see that order.
                if (SortKey != null) { AppSettings.Instance.AppSet("library.sort." + SortKey, "manual"); AppSettings.Instance.AppSet("library.sortDesc." + SortKey, false); }
                Library.ReorderPlaylist(PlaylistId, order);
                Refresh();
                return;
            }
            EndSelect();
        }
    }

    /// <summary>The dialogs of local playlists: pick one, name one, delete one.</summary>
    public static class LocalPlaylistDialogs
    {
        private static bool open;
        private static LibraryService Library { get { return LibraryService.Instance; } }

        /// <summary>Asks for a playlist name; null when cancelled. Refuses a name already in use.</summary>
        public static async Task<string> NameAsync(string title, string initial, string exceptId = null)
        {
            var box = new TextBox { Text = initial ?? "", PlaceholderText = "Playlist name", MaxLength = 100 };
            box.SelectAll();
            var dialog = new ContentDialog { Title = title, Content = box, PrimaryButtonText = "OK", SecondaryButtonText = "Cancel" };
            while (true)
            {
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
                string name = box.Text.Trim();
                if (name.Length == 0) continue;
                if (Library.NameTaken(name, exceptId)) { box.Header = "A playlist with this name already exists"; continue; }
                return name;
            }
        }

        public static async Task<LocalPlaylist> CreateAsync(IList<string> codes = null)
        {
            if (open) return null;
            open = true;
            try
            {
                string name = await NameAsync("New playlist", "");
                if (name == null) return null;
                var playlist = Library.CreatePlaylist(name);
                if (codes != null && codes.Count > 0) Library.AddToPlaylist(playlist.Id, codes);
                Ui.Notify(codes != null && codes.Count > 0 ? "Added to " + name : "Playlist created");
                return playlist;
            }
            finally { open = false; }
        }

        public static async Task AddAsync(IList<string> codes)
        {
            if (open || codes == null || codes.Count == 0) return;
            var lists = Library.Playlists().OrderBy(list => list.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (lists.Count == 0) { await CreateAsync(codes); return; }
            open = true;
            LocalPlaylist chosen = null;
            bool create = false;
            try
            {
                var names = new List<string> { "+ New playlist" };
                names.AddRange(lists.Select(list => list.Name));
                var picker = new ListView { ItemsSource = names, IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None, MaxHeight = 320 };
                var dialog = new ContentDialog { Title = "Add to playlist", Content = picker, SecondaryButtonText = "Cancel" };
                picker.ItemClick += (sender, e) =>
                {
                    int index = names.IndexOf((string)e.ClickedItem);
                    if (index == 0) create = true; else if (index > 0) chosen = lists[index - 1];
                    dialog.Hide();
                };
                await dialog.ShowAsync();
            }
            finally { open = false; }
            if (create) { await CreateAsync(codes); return; }
            if (chosen == null) return;
            int added = Library.AddToPlaylist(chosen.Id, codes);
            Ui.Notify(added == 0 ? "Already in " + chosen.Name : added == 1 ? "Added to " + chosen.Name : added + " songs added to " + chosen.Name);
        }

        public static async Task RenameAsync(string id)
        {
            var playlist = Library.Playlist(id);
            if (playlist == null || open) return;
            open = true;
            try
            {
                string name = await NameAsync("Rename playlist", playlist.Name, id);
                if (name != null) Library.RenamePlaylist(id, name);
            }
            finally { open = false; }
        }

        /// <summary>Returns true when the playlist was deleted.</summary>
        public static async Task<bool> DeleteAsync(string id)
        {
            var playlist = Library.Playlist(id);
            if (playlist == null || open) return false;
            open = true;
            try
            {
                var dialog = new ContentDialog { Title = "Delete playlist", Content = "Delete \"" + playlist.Name + "\"? The songs stay on the phone.", PrimaryButtonText = "Delete", SecondaryButtonText = "Cancel" };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;
                Library.DeletePlaylist(id);
                return true;
            }
            finally { open = false; }
        }
    }
}
