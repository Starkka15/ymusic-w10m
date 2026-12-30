// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// Upstream's Library: the phone's own music as songs, albums, artists, genres, folders and playlists.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    public sealed partial class LibraryView : UserControl
    {
        private List<LibraryFolder> roots = new List<LibraryFolder>();
        private bool started, refreshQueued;

        public LibraryView()
        {
            InitializeComponent();
            const string NoSongs = "No music found on this phone yet. Put songs in the Music folder, or use More > Add folder.";
            SongList.SortKey = "songs"; SongList.QueueTitle = "Library"; SongList.EmptyText = NoSongs;
            AlbumList.SortKey = "albums"; AlbumList.EmptyText = "No albums.";
            ArtistList.SortKey = "artists"; ArtistList.EmptyText = "No artists.";
            GenreList.SortKey = "genres"; GenreList.EmptyText = "No genres.";
            FolderList.EmptyText = "No folders.";
            PlaylistList.SortKey = "playlists"; PlaylistList.EmptyText = "No playlists.";
        }

        private static LibraryService Library { get { return LibraryService.Instance; } }

        private LocalList Current
        {
            get
            {
                switch (Tabs.SelectedIndex)
                {
                    case 1: return AlbumList;
                    case 2: return ArtistList;
                    case 3: return GenreList;
                    case 4: return FolderList;
                    case 5: return PlaylistList;
                    default: return SongList;
                }
            }
        }

        /// <summary>Called when the Library section comes on screen.</summary>
        public void Show()
        {
            if (!started)
            {
                started = true;
                Library.Load();
                Library.Changed += OnLibraryChanged;
                int tab = AppSettings.Instance.AppInt("library.tab", 0);
                if (tab > 0 && tab < Tabs.Items.Count) Tabs.SelectedIndex = tab;
                // The first visit indexes the phone's music; later visits only pick up what changed.
                var scan = Library.ScanAsync();
            }
            ShowTab();
            ShowScan();
        }

        private void OnLibraryChanged()
        {
            // Scans report often: fold bursts into one refresh.
            if (refreshQueued) return;
            refreshQueued = true;
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
            {
                refreshQueued = false;
                ShowScan();
                if (Visibility != Visibility.Visible) return;
                // While a scan runs the lists would jump under the finger; show them once it is done.
                if (Library.Scanning && Current.Rows.Count > 0) return;
                foreach (var list in new[] { SongList, AlbumList, ArtistList, GenreList, FolderList, PlaylistList }) if (!ReferenceEquals(list, Current)) list.Show(null);
                ShowTab();
            });
        }

        private void ShowScan()
        {
            ScanLine.Visibility = Library.Scanning ? Visibility.Visible : Visibility.Collapsed;
            ScanText.Text = Library.ScanCount == 0 ? "Looking for music…" : "Looking for music… " + Library.ScanCount + " songs";
        }

        private void OnTabChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!started) return;
            AppSettings.Instance.AppSet("library.tab", Tabs.SelectedIndex);
            ShowTab();
        }

        private async void ShowTab()
        {
            var list = Current;
            if (ReferenceEquals(list, FolderList))
            {
                roots = await Library.RootsAsync();
                FolderList.Show(() => roots.Select(root => LibraryRows.Folder(root, true)).ToList());
                return;
            }
            if (list.HasSource) { list.Refresh(); return; }
            if (ReferenceEquals(list, SongList)) list.Show(() => LibraryRows.Songs(Library.Tracks()));
            else if (ReferenceEquals(list, AlbumList)) list.Show(() => LibraryRows.Albums(Library.Tracks()));
            else if (ReferenceEquals(list, ArtistList)) list.Show(() => LibraryRows.Artists(Library.Tracks()));
            else if (ReferenceEquals(list, GenreList)) list.Show(() => LibraryRows.Genres(Library.Tracks()));
            else list.Show(LibraryRows.Playlists);
        }

        private void OnShuffleAll(object sender, RoutedEventArgs e) { LocalList.PlayAll(Library.ToItems(Library.Tracks()), true, "Library"); }
        private void OnSort(object sender, RoutedEventArgs e) { if (Current.SortKey == null) Ui.Notify("Folders are listed as they are on the phone"); else Current.ShowSortMenu((FrameworkElement)sender); }
        private void OnFind(object sender, RoutedEventArgs e) { Current.ToggleFilter(); }
        private void OnSelect(object sender, RoutedEventArgs e) { Current.BeginSelect(); }

        private void OnMore(object sender, RoutedEventArgs e)
        {
            var menu = new MenuFlyout();
            Action<string, Action> add = (text, action) =>
            {
                var entry = new MenuFlyoutItem { Text = text };
                entry.Click += (s, args) => action();
                menu.Items.Add(entry);
            };
            add("Rescan", () => { if (Library.Scanning) Ui.Notify("Already looking for music"); else { var scan = Library.ScanAsync(); } });
            add("Add folder", () => { var ignored = AddFolderAsync(); });
            add("New playlist", () => { var ignored = LocalPlaylistDialogs.CreateAsync(); });
            add("Import a playlist file", () => { var ignored = ImportAsync(); });
            add("Back up playlists", () => { var ignored = BackupAsync(); });
            add("Restore playlists", () => { var ignored = RestoreAsync(); });
            menu.ShowAt((FrameworkElement)sender);
        }

        private async Task AddFolderAsync()
        {
            try
            {
                var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
                picker.FileTypeFilter.Add("*");
                var folder = await picker.PickSingleFolderAsync();
                if (folder == null) return;
                bool added = await Library.AddFolderAsync(folder);
                Ui.Notify(added ? "Folder added" : "That folder is already in the library");
            }
            catch (Exception error) { Ui.Notify("Could not add the folder: " + error.Message); }
        }

        // Upstream imports the playlists Android keeps; on this phone they are .m3u and .wpl files.
        private async Task ImportAsync()
        {
            try
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
                picker.FileTypeFilter.Add(".m3u");
                picker.FileTypeFilter.Add(".m3u8");
                picker.FileTypeFilter.Add(".wpl");
                var file = await picker.PickSingleFileAsync();
                if (file == null) return;
                var tracks = await Library.ReadDevicePlaylistAsync(file);
                if (tracks.Count == 0) { Ui.Notify("None of that playlist's songs are in the library"); return; }
                string name = System.IO.Path.GetFileNameWithoutExtension(file.Name);
                string unique = name;
                for (int n = 2; Library.NameTaken(unique); n++) unique = name + " (" + n + ")";
                var playlist = Library.CreatePlaylist(unique);
                Library.AddToPlaylist(playlist.Id, tracks.Select(track => track.Code).ToList());
                Ui.Notify(tracks.Count + (tracks.Count == 1 ? " song" : " songs") + " imported into " + unique);
            }
            catch (Exception error) { Ui.Notify("Could not read the playlist: " + error.Message); }
        }

        private async Task BackupAsync()
        {
            try
            {
                if (Library.Playlists().Count == 0) { Ui.Notify("There are no playlists to back up"); return; }
                var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = "YMusic playlists " + DateTime.Now.ToString("yyyy-MM-dd") };
                picker.FileTypeChoices.Add("YMusic playlist backup", new List<string> { ".json" });
                var file = await picker.PickSaveFileAsync();
                if (file == null) return;
                await FileIO.WriteTextAsync(file, Library.Backup().ToString());
                Ui.Notify("Playlists backed up");
            }
            catch (Exception error) { Ui.Notify("Backup failed: " + error.Message); }
        }

        private async Task RestoreAsync()
        {
            try
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                picker.FileTypeFilter.Add(".json");
                var file = await picker.PickSingleFileAsync();
                if (file == null) return;
                JToken document;
                try { document = JToken.Parse(await FileIO.ReadTextAsync(file)); }
                catch (Exception) { Ui.Notify("That file is not a playlist backup"); return; }
                bool replace = false;
                if (Library.Playlists().Count > 0)
                {
                    var dialog = new ContentDialog
                    {
                        Title = "Restore playlists",
                        Content = "Merge adds the backup's songs to playlists with the same name and keeps the rest. Replace deletes the playlists on this phone first.",
                        PrimaryButtonText = "Merge", SecondaryButtonText = "Replace",
                    };
                    replace = await dialog.ShowAsync() == ContentDialogResult.Secondary;
                }
                int count = Library.Restore(document, replace);
                Ui.Notify(count < 0 ? "That file is not a playlist backup" : count + (count == 1 ? " playlist restored" : " playlists restored"));
            }
            catch (Exception error) { Ui.Notify("Restore failed: " + error.Message); }
        }
    }
}
