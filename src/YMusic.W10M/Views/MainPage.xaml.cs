// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The shell: upstream's sections (YouTube Music, Discover, Play again, Settings) behind a side menu.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Newtonsoft.Json.Linq;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;
using YMusic.W10M.Models;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    public sealed partial class MainPage : Page
    {
        private sealed class Tab
        {
            public string Header, Command;
            public bool NeedsAccount, TopTracks, AccountLinks;
            public FeedView View;
        }

        private readonly List<Tab> musicTabs = new List<Tab>
        {
            new Tab { Header = "home", Command = "ytmusic/home" },
            new Tab { Header = "explore", Command = "ytmusic/explore" },
            new Tab { Header = "new releases", Command = "ytmusic/new-releases" },
            new Tab { Header = "charts", Command = "ytmusic/charts" },
            new Tab { Header = "library", Command = "ytmusic/library", NeedsAccount = true },
        };
        private readonly List<Tab> discoverTabs = new List<Tab>
        {
            new Tab { Header = "home", Command = "yt/home" },
            new Tab { Header = "music", Command = "yt/trending" },
            new Tab { Header = "recommended", Command = "yt/recommended" },
            new Tab { Header = "top tracks", TopTracks = true },
            new Tab { Header = "account", Command = "yt/library", NeedsAccount = true, AccountLinks = true },
        };
        private string section = "";
        private StackPanel accountLinks;

        public MainPage()
        {
            InitializeComponent();
            KeepAlive.Instance.Attach();
            NavigationCacheMode = NavigationCacheMode.Required;
            Build(MusicTabs, musicTabs);
            Build(DiscoverTabs, discoverTabs);
            Loaded += (sender, e) =>
            {
                if (section.Length == 0) ShowSection(AppSettings.Instance.LastSection);
                var ignored = AccountService.Instance.StartAsync();
                if (LinkOpener.Pending != null)
                {
                    string link = LinkOpener.Pending;
                    LinkOpener.Pending = null;
                    if (!LinkOpener.TryOpen(link)) Ui.Notify("That link is not something YMusic can open");
                }
            };
            AccountService.Instance.PropertyChanged += OnAccount;
            AccountService.Instance.AccountChanged += OnAccountChanged;
            HistoryStore.Instance.SessionsChanged += () => { var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () => { if (section == "play_again") ShowSessions(); }); };
            PlayerService.Instance.Notice += Ui.Notify;
        }

        private void Build(Pivot pivot, List<Tab> tabs)
        {
            foreach (var tab in tabs)
            {
                tab.View = new FeedView { NeedsAccount = tab.NeedsAccount };
                var item = new PivotItem { Header = tab.Header, Margin = new Thickness(0), Tag = tab };
                if (tab.AccountLinks)
                {
                    var grid = new Grid();
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                    accountLinks = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 8, 4) };
                    grid.Children.Add(new ScrollViewer
                    {
                        Content = accountLinks, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                        VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    });
                    Grid.SetRow(tab.View, 1);
                    grid.Children.Add(tab.View);
                    item.Content = grid;
                }
                else item.Content = tab.View;
                pivot.Items.Add(item);
            }
        }

        // The account's own pages, as upstream's account tab lists them.
        private void ShowAccountLinks()
        {
            if (accountLinks == null) return;
            accountLinks.Children.Clear();
            var account = AccountService.Instance;
            if (!account.SignedIn) return;
            var links = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("Liked videos", "/playlist?list=LL"),
                new KeyValuePair<string, string>("Watch later", "/playlist?list=WL"),
                new KeyValuePair<string, string>("History", "/feed/history"),
                new KeyValuePair<string, string>("Subscriptions", "/feed/subscriptions"),
                new KeyValuePair<string, string>("Playlists", "/feed/playlists"),
            };
            if (!string.IsNullOrEmpty(account.ChannelId)) links.Add(new KeyValuePair<string, string>("My channel", "/channel/" + account.ChannelId));
            foreach (var link in links)
            {
                var button = new Button { Content = link.Key, Margin = new Thickness(4, 0, 4, 0), Style = Ui.Look("Pill"), Height = 32, FontSize = 13 };
                string url = link.Value, title = link.Key;
                button.Click += (sender, e) => Ui.Open(url, title);
                accountLinks.Children.Add(button);
            }
        }

        private void ShowSection(string key)
        {
            if (key != "ytmusic" && key != "discover" && key != "library" && key != "play_again" && key != "downloads" && key != "settings") key = "ytmusic";
            section = key;
            AppSettings.Instance.LastSection = key;
            MusicTabs.Visibility = key == "ytmusic" ? Visibility.Visible : Visibility.Collapsed;
            DiscoverTabs.Visibility = key == "discover" ? Visibility.Visible : Visibility.Collapsed;
            PlayAgainPanel.Visibility = key == "play_again" ? Visibility.Visible : Visibility.Collapsed;
            SettingsPanel.Visibility = key == "settings" ? Visibility.Visible : Visibility.Collapsed;
            DownloadsPanel.Visibility = key == "downloads" ? Visibility.Visible : Visibility.Collapsed;
            LibraryPanel.Visibility = key == "library" ? Visibility.Visible : Visibility.Collapsed;
            SectionTitle.Text = key == "ytmusic" ? "YouTube Music" : key == "discover" ? "Discover" : key == "library" ? "Library" : key == "play_again" ? "Play again" : key == "downloads" ? "Downloads" : "Settings";
            foreach (ListViewItem item in SectionList.Items) if ((string)item.Tag == key) SectionList.SelectedItem = item;
            if (key == "ytmusic") LoadTab(MusicTabs);
            else if (key == "discover") LoadTab(DiscoverTabs);
            else if (key == "library") LibraryPanel.Show();
            else if (key == "play_again") ShowSessions();
            else if (key == "downloads") ShowDownloads();
            else SettingsPanel.Show();
        }

        private void LoadTab(Pivot pivot)
        {
            var item = pivot.SelectedItem as PivotItem;
            var tab = item != null ? item.Tag as Tab : null;
            if (tab == null) return;
            if (tab.AccountLinks) ShowAccountLinks();
            if (tab.TopTracks) { tab.View.LoadLocal("Most played", () => HistoryStore.Instance.TopTracks(100)); return; }
            if (!tab.View.HasFeed) tab.View.Load(tab.Command, null);
        }

        private void OnTabChanged(object sender, SelectionChangedEventArgs e)
        {
            var pivot = (Pivot)sender;
            if (pivot.Visibility == Visibility.Visible) LoadTab(pivot);
        }

        private void OnMenu(object sender, RoutedEventArgs e) { Shell.IsPaneOpen = !Shell.IsPaneOpen; }

        private void OnSectionClick(object sender, ItemClickEventArgs e)
        {
            Shell.IsPaneOpen = false;
            foreach (ListViewItem item in SectionList.Items)
                if (ReferenceEquals(item.Content, e.ClickedItem)) { ShowSection((string)item.Tag); return; }
        }

        private void OnSearch(object sender, RoutedEventArgs e) { Frame.Navigate(typeof(SearchPage), section == "discover" ? "yt" : "ytmusic"); }

        // ---- account ----

        private void OnAccount(object sender, PropertyChangedEventArgs e)
        {
            var account = AccountService.Instance;
            AccountLine.Text = account.SignedIn ? (string.IsNullOrEmpty(account.Name) ? "Signed in" : account.Name) : "Not signed in · tap to sign in";
            ShowAccountLinks();
        }

        private void OnAccountChanged()
        {
            // Everything fetched under the old account is stale.
            foreach (var tab in musicTabs.Concat(discoverTabs)) if (tab.View.HasFeed && !tab.TopTracks) tab.View.Reload();
            ShowAccountLinks();
        }

        private void OnAccountTapped(object sender, TappedRoutedEventArgs e)
        {
            Shell.IsPaneOpen = false;
            if (AccountService.Instance.SignedIn) ShowSection("settings");
            else Frame.Navigate(typeof(SignInPage));
        }

        // ---- downloads ----

        private void ShowDownloads()
        {
            var downloads = DownloadService.Instance;
            downloads.Load();
            if (DownloadList.ItemsSource == null)
            {
                DownloadList.ItemsSource = downloads.Tasks;
                downloads.Tasks.CollectionChanged += (sender, e) => DownloadsEmpty.Visibility = downloads.Tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            DownloadsEmpty.Visibility = downloads.Tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static List<FeedItem> Downloaded()
        {
            return DownloadService.Instance.Tasks.Where(task => task.Done).Select(task => task.ToItem()).ToList();
        }

        private void OnDownloadClick(object sender, ItemClickEventArgs e)
        {
            var task = (DownloadTask)e.ClickedItem;
            if (!task.Done) { if (task.State == "failed" || task.State == "paused") DownloadService.Instance.Retry(task); return; }
            var all = Downloaded();
            int index = Math.Max(0, all.FindIndex(item => item.Id == task.Id));
            PlayerService.Instance.Play(all, index, "Downloads");
        }

        private void OnDownloadsPlay(object sender, RoutedEventArgs e)
        {
            var all = Downloaded();
            if (all.Count == 0) { Ui.Notify("Nothing downloaded yet"); return; }
            PlayerService.Instance.Play(all, 0, "Downloads");
        }

        private void OnDownloadsShuffle(object sender, RoutedEventArgs e)
        {
            var all = Downloaded();
            if (all.Count == 0) { Ui.Notify("Nothing downloaded yet"); return; }
            if (!PlayerService.Instance.Shuffle) PlayerService.Instance.ToggleShuffle();
            PlayerService.Instance.Play(all, new Random().Next(all.Count), "Downloads");
        }

        private void OnDownloadsResume(object sender, RoutedEventArgs e) { DownloadService.Instance.ResumeAll(); }

        private void OnDownloadMore(object sender, RoutedEventArgs e)
        {
            var anchor = (FrameworkElement)sender;
            var task = anchor.DataContext as DownloadTask;
            if (task == null) return;
            var downloads = DownloadService.Instance;
            var menu = new MenuFlyout();
            Action<string, Action> add = (text, action) =>
            {
                var entry = new MenuFlyoutItem { Text = text };
                entry.Click += (s, args) => action();
                menu.Items.Add(entry);
            };
            if (task.Done)
            {
                add("Play", () => PlayerService.Instance.Play(new List<FeedItem> { task.ToItem() }, 0));
                add("Play next", () => PlayerService.Instance.PlayNext(task.ToItem()));
                add("Add to queue", () => PlayerService.Instance.AddToQueue(task.ToItem()));
                add("Add to playlist", () => { var ignored = PlaylistDialogs.AddToPlaylistAsync(task.Id); });
                add("Share", () => Ui.Share("https://www.youtube.com/watch?v=" + task.Id, task.Title));
                add("Remove from list", () => { var ignored = downloads.RemoveAsync(task, false); });
                add("Delete from phone", async () =>
                {
                    var dialog = new ContentDialog { Title = "Delete", Content = "Delete \"" + task.Title + "\" from this phone?", PrimaryButtonText = "Delete", SecondaryButtonText = "Cancel" };
                    if (await dialog.ShowAsync() == ContentDialogResult.Primary) await downloads.RemoveAsync(task, true);
                });
            }
            else
            {
                if (task.State == "downloading" || task.State == "preparing" || task.State == "encoding" || task.State == "queued") add("Pause", () => downloads.Pause(task));
                else add(task.State == "paused" ? "Resume" : "Retry", () => downloads.Retry(task));
                add("Cancel", () => { var ignored = downloads.RemoveAsync(task, false); });
            }
            menu.ShowAt(anchor);
        }

        // ---- play again ----

        private void ShowSessions()
        {
            var sessions = HistoryStore.Instance.Sessions();
            SessionList.ItemsSource = sessions;
            SessionEmpty.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnSessionClick(object sender, ItemClickEventArgs e)
        {
            PlayerService.Instance.Resume((PlaySession)e.ClickedItem, false);
        }

        private void OnSessionMore(object sender, RoutedEventArgs e)
        {
            var anchor = (FrameworkElement)sender;
            var session = anchor.DataContext as PlaySession;
            if (session == null) return;
            var menu = new MenuFlyout();
            var resume = new MenuFlyoutItem { Text = "Resume" };
            resume.Click += (s, args) => PlayerService.Instance.Resume(session, false);
            var restart = new MenuFlyoutItem { Text = "Play from the beginning" };
            restart.Click += (s, args) => PlayerService.Instance.Resume(session, true);
            var remove = new MenuFlyoutItem { Text = "Remove" };
            remove.Click += (s, args) => { HistoryStore.Instance.RemoveSession(session.Id); ShowSessions(); };
            menu.Items.Add(resume);
            menu.Items.Add(restart);
            menu.Items.Add(remove);
            menu.ShowAt(anchor);
        }
    }
}
