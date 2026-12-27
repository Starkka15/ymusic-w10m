// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// Shows one engine feed page: tabs, chips, sections of cards or rows, and "more" when the feed continues.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.Devices.Input;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using YMusic.Core.Engine;
using YMusic.W10M.Models;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    public sealed partial class FeedView : UserControl
    {
        private string command;
        private JObject arguments;
        private Func<List<FeedItem>> localItems;
        private string localTitle;
        private int serial;
        private string continuation;
        private Button moreButton;
        private readonly List<FeedItem> shown = new List<FeedItem>();

        /// <summary>Raised with each first page (not continuations): the title, the follow and save state, the tabs.</summary>
        public event Action<FeedPage> PageLoaded;

        /// <summary>The playlist or album this view shows, when it is one; queues started here continue from it.</summary>
        public string SourceUrl { get; set; }
        public string SourceTitle { get; set; }
        /// <summary>Shown in place of the engine's message when the feed needs an account.</summary>
        public bool NeedsAccount { get; set; }
        /// <summary>The picture for songs that come without one (an album's tracks).</summary>
        public string FallbackThumb { get; set; }

        public FeedView()
        {
            InitializeComponent();
            Spinner.IsActive = false;
        }

        public bool HasFeed { get { return command != null || localItems != null; } }
        /// <summary>Every playable item on screen, in order.</summary>
        public List<FeedItem> Tracks { get { return shown.Where(item => item.Playable).ToList(); } }
        public bool HasMore { get { return !string.IsNullOrEmpty(continuation); } }
        /// <summary>The first page as the engine sent it, for parts this view does not draw (search filters).</summary>
        public JToken LastRaw { get; private set; }

        /// <summary>Loads <paramref name="feedCommand"/> ("ytmusic/home", "yt/playlist", ...) with its arguments.</summary>
        public void Load(string feedCommand, JObject feedArguments)
        {
            localItems = null;
            command = feedCommand;
            arguments = feedArguments ?? new JObject();
            var ignored = FetchAsync(arguments, false);
        }

        /// <summary>Shows a list kept on the phone (listening history) in the same layout.</summary>
        public void LoadLocal(string title, Func<List<FeedItem>> items)
        {
            command = null;
            localItems = items;
            localTitle = title;
            Reload();
        }

        public void Reload()
        {
            if (localItems != null)
            {
                serial++;
                Problem.Visibility = Visibility.Collapsed;
                Spinner.IsActive = false;
                var page = new FeedPage { EmptyMessage = "Nothing here yet. Songs you play will show up." };
                var section = new FeedSection { Title = localTitle };
                section.Items.AddRange(localItems());
                if (section.Items.Count > 0) page.Sections.Add(section);
                Show(page, false);
                return;
            }
            if (command != null) { var ignored = FetchAsync(arguments, false); }
        }

        private void OnRetry(object sender, RoutedEventArgs e) { Reload(); }

        private async Task FetchAsync(JObject args, bool append)
        {
            int mine = ++serial;
            Problem.Visibility = Visibility.Collapsed;
            if (!append)
            {
                Host.Children.Clear();
                shown.Clear();
                Spinner.IsActive = true;
            }
            else if (moreButton != null) moreButton.IsEnabled = false;
            if (NeedsAccount && !AccountService.Instance.SignedIn)
            {
                Spinner.IsActive = false;
                ShowSignIn();
                return;
            }
            try
            {
                var raw = await EngineHost.Instance.FeedAsync(command, args);
                if (mine != serial) return;
                if (!append) LastRaw = raw;
                Show(FeedPage.From(raw), append);
            }
            catch (Exception error)
            {
                if (mine != serial) return;
                AppLog.Warn("feed", command + " failed: " + error);
                if (append)
                {
                    if (moreButton != null) { moreButton.IsEnabled = true; moreButton.Content = "Try again"; }
                }
                else
                {
                    ProblemText.Text = ItemMenu.Describe(error);
                    Problem.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                if (mine == serial) Spinner.IsActive = false;
            }
        }

        private void ShowSignIn()
        {
            Host.Children.Clear();
            var panel = new StackPanel { Margin = new Thickness(24, 48, 24, 24) };
            panel.Children.Add(new TextBlock { Text = "Sign in to YouTube to see your library here.", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Foreground = Ui.Brush("DimBrush") });
            var button = new Button { Content = "Sign in", Style = Ui.Look("PrimaryPill"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0), MinWidth = 160 };
            button.Click += (sender, e) => { if (Ui.Frame != null) Ui.Frame.Navigate(typeof(SignInPage)); };
            panel.Children.Add(button);
            Host.Children.Add(panel);
        }

        private void Show(FeedPage page, bool append)
        {
            if (moreButton != null)
            {
                Host.Children.Remove(moreButton);
                moreButton = null;
            }
            if (!append)
            {
                Host.Children.Clear();
                shown.Clear();
                if (page.Tabs.Count > 1) Host.Children.Add(Strip(page.Tabs.Select(tab => new KeyValuePair<string, Action>(tab.Title, () => OpenTab(tab))).ToList(), page.Tabs.FindIndex(tab => tab.Selected)));
                if (page.Chips.Count > 0) Host.Children.Add(Strip(page.Chips.Select(chip => new KeyValuePair<string, Action>(chip.Title, () => { var ignored = FetchAsync(new JObject { ["continuation"] = chip.Token }, false); })).ToList(), -1));
                if (page.Sections.Count == 0)
                {
                    Host.Children.Add(new TextBlock
                    {
                        Text = string.IsNullOrEmpty(page.EmptyMessage) ? "Nothing here." : page.EmptyMessage, Margin = new Thickness(24), TextWrapping = TextWrapping.Wrap,
                        TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Ui.Brush("DimBrush"),
                    });
                }
            }
            foreach (var section in page.Sections) AddSection(section);
            continuation = page.Continuation;
            if (!string.IsNullOrEmpty(continuation))
            {
                moreButton = new Button { Content = "More", Style = Ui.Look("Pill"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0), MinWidth = 160 };
                moreButton.Click += (sender, e) => LoadMore();
                Host.Children.Add(moreButton);
            }
            if (!append && PageLoaded != null) PageLoaded(page);
        }

        private void LoadMore()
        {
            if (string.IsNullOrEmpty(continuation) || command == null) return;
            var args = new JObject { ["continuation"] = continuation };
            // Pages reached by a link page on with the link beside the token.
            if (arguments != null && arguments["url"] != null) args["url"] = arguments["url"];
            var ignored = FetchAsync(args, true);
        }

        private void OpenTab(FeedTab tab)
        {
            var args = new JObject { ["url"] = tab.Url };
            if (!string.IsNullOrEmpty(tab.Params)) args["params"] = tab.Params;
            arguments = args;
            var ignored = FetchAsync(args, false);
        }

        // A sideways row of buttons: chips, or a channel's tabs with the current one marked.
        private UIElement Strip(List<KeyValuePair<string, Action>> entries, int selected)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 4, 8, 4) };
            for (int i = 0; i < entries.Count; i++)
            {
                var button = new Button { Content = entries[i].Key, Margin = new Thickness(4, 0, 4, 0), Style = Ui.Look(i == selected ? "PrimaryPill" : "Pill"), Height = 32, FontSize = 13 };
                Action action = entries[i].Value;
                button.Click += (sender, e) => action();
                row.Children.Add(button);
            }
            return new ScrollViewer
            {
                Content = row, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
        }

        private void AddSection(FeedSection section)
        {
            foreach (var item in section.Items)
            {
                if (!item.Playable || !string.IsNullOrEmpty(item.Thumb)) continue;
                item.Thumb = item.ThumbLarge = !string.IsNullOrEmpty(FallbackThumb) ? FallbackThumb : "https://i.ytimg.com/vi/" + item.Id + "/mqdefault.jpg";
            }
            shown.AddRange(section.Items);
            if (!string.IsNullOrEmpty(section.Title))
            {
                var heading = new Grid { Margin = new Thickness(12, 16, 4, 8) };
                heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                heading.Children.Add(new TextBlock
                {
                    Text = section.Title, FontSize = 21, FontWeight = Windows.UI.Text.FontWeights.Bold,
                    TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                });
                if (!string.IsNullOrEmpty(section.MoreUrl))
                {
                    var all = new Button { Content = string.IsNullOrEmpty(section.MoreText) ? "See all" : section.MoreText, FontSize = 13, Background = new SolidColorBrush(Windows.UI.Colors.Transparent), Foreground = Ui.Brush("AccentBrush") };
                    string url = section.MoreUrl, title = section.Title;
                    all.Click += (sender, e) => Ui.Open(url, title);
                    Grid.SetColumn(all, 1);
                    heading.Children.Add(all);
                }
                Host.Children.Add(heading);
            }
            var list = new ListView
            {
                ItemsSource = section.Items, IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None, IsHoldingEnabled = true,
                ItemTemplate = (DataTemplate)Resources[section.Cards ? "CardTemplate" : "RowTemplate"],
                ItemContainerStyle = (Style)Resources[section.Cards ? "CardContainer" : "RowContainer"],
            };
            if (section.Cards)
            {
                list.ItemsPanel = (ItemsPanelTemplate)Resources["SidewaysPanel"];
                list.Padding = new Thickness(8, 0, 8, 0);
                ScrollViewer.SetHorizontalScrollMode(list, ScrollMode.Enabled);
                ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Hidden);
                ScrollViewer.SetVerticalScrollMode(list, ScrollMode.Disabled);
                ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            }
            else
            {
                // The page scrolls, not the list.
                ScrollViewer.SetVerticalScrollMode(list, ScrollMode.Disabled);
                ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            }
            list.ItemClick += (sender, e) => Open((FeedItem)e.ClickedItem, section);
            list.Holding += (sender, e) =>
            {
                if (e.HoldingState != Windows.UI.Input.HoldingState.Started) return;
                var element = e.OriginalSource as FrameworkElement;
                var item = element != null ? element.DataContext as FeedItem : null;
                if (item == null) return;
                e.Handled = true;
                ShowMenu(element, item, section);
            };
            list.RightTapped += (sender, e) =>
            {
                if (e.PointerDeviceType == PointerDeviceType.Touch) return;      // touch already had its Holding
                var element = e.OriginalSource as FrameworkElement;
                var item = element != null ? element.DataContext as FeedItem : null;
                if (item != null) ShowMenu(element, item, section);
            };
            Host.Children.Add(list);
        }

        private void OnRowMore(object sender, RoutedEventArgs e)
        {
            var element = (FrameworkElement)sender;
            var item = element.DataContext as FeedItem;
            if (item != null) ShowMenu(element, item, null);
        }

        private void ShowMenu(FrameworkElement anchor, FeedItem item, FeedSection section)
        {
            ItemMenu.Show(anchor, item, () => Reload());
        }

        private void Open(FeedItem item, FeedSection section)
        {
            if (item.Playable)
            {
                // A list of songs plays on from the one tapped; a lone song continues into its radio.
                var tracks = section.Cards ? new List<FeedItem> { item } : section.Items.Where(other => other.Playable).ToList();
                int index = Math.Max(0, tracks.IndexOf(item));
                if (tracks.Count > 1 && tracks.Count < section.Items.Count / 2) { tracks = new List<FeedItem> { item }; index = 0; }
                bool whole = !string.IsNullOrEmpty(SourceUrl) && tracks.Count > 1;
                PlayerService.Instance.Play(tracks, index, whole ? SourceTitle : null, whole ? SourceUrl : null, whole && HasMore);
                return;
            }
            Ui.Open(item.Url, item.Title, item.ThumbLarge ?? item.Thumb);
        }
    }

    public sealed class BrowseTarget
    {
        public string Url;
        public string Title;
        /// <summary>The picture of the card that led here; album tracks carry none of their own.</summary>
        public string Thumb;
    }
}
