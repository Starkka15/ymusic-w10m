// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// Shows one engine feed page: chips, sections of cards or rows, and "more" when the feed continues.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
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
        private int serial;
        private string continuation;
        private Button moreButton;

        /// <summary>Raised with the page's own title, when the feed has one (a playlist or album name).</summary>
        public event Action<string> TitleFound;

        public FeedView()
        {
            InitializeComponent();
            Spinner.IsActive = false;
        }

        public bool HasFeed { get { return command != null; } }

        /// <summary>Loads <paramref name="feedCommand"/> ("ytmusic/home", "yt/playlist", ...) with its arguments.</summary>
        public void Load(string feedCommand, JObject feedArguments)
        {
            command = feedCommand;
            arguments = feedArguments ?? new JObject();
            var ignored = FetchAsync(arguments, false);
        }

        private void OnRetry(object sender, RoutedEventArgs e)
        {
            if (command != null) { var ignored = FetchAsync(arguments, false); }
        }

        private async Task FetchAsync(JObject args, bool append)
        {
            int mine = ++serial;
            Problem.Visibility = Visibility.Collapsed;
            if (!append)
            {
                Host.Children.Clear();
                Spinner.IsActive = true;
            }
            else if (moreButton != null) moreButton.IsEnabled = false;
            try
            {
                var raw = await EngineHost.Instance.FeedAsync(command, args);
                if (mine != serial) return;
                Show(FeedPage.From(raw), append);
            }
            catch (Exception error)
            {
                if (mine != serial) return;
                AppLog.Warn("feed", command + " failed: " + error);
                var engine = error as EngineException;
                string message = engine != null && !string.IsNullOrEmpty(engine.UserMessage) ? engine.UserMessage : error.Message;
                if (append)
                {
                    if (moreButton != null) { moreButton.IsEnabled = true; moreButton.Content = "Try again"; }
                }
                else
                {
                    ProblemText.Text = message;
                    Problem.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                if (mine == serial) Spinner.IsActive = false;
            }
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
                if (!string.IsNullOrEmpty(page.Title) && TitleFound != null) TitleFound(page.Title);
                if (page.Chips.Count > 0) Host.Children.Add(Chips(page.Chips));
                if (page.Sections.Count == 0)
                {
                    Host.Children.Add(new TextBlock
                    {
                        Text = "Nothing here.", Margin = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Center,
                        Foreground = (Brush)Application.Current.Resources["DimBrush"],
                    });
                }
            }
            foreach (var section in page.Sections) AddSection(section);
            continuation = page.Continuation;
            if (!string.IsNullOrEmpty(continuation))
            {
                moreButton = new Button { Content = "More", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0), MinWidth = 160 };
                moreButton.Click += (sender, e) => { var ignored = FetchAsync(new JObject { ["continuation"] = continuation }, true); };
                Host.Children.Add(moreButton);
            }
        }

        private UIElement Chips(List<FeedChip> chips)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 4, 8, 4) };
            foreach (var chip in chips)
            {
                var button = new Button { Content = chip.Title, Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(12, 4, 12, 4), FontSize = 13 };
                string token = chip.Token;
                button.Click += (sender, e) => { var ignored = FetchAsync(new JObject { ["continuation"] = token }, false); };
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
            if (!string.IsNullOrEmpty(section.Title))
            {
                Host.Children.Add(new TextBlock
                {
                    Text = section.Title, FontSize = 20, FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                    Margin = new Thickness(12, 16, 12, 8), TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }
            var list = new ListView
            {
                ItemsSource = section.Items, IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None,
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
            Host.Children.Add(list);
        }

        private void Open(FeedItem item, FeedSection section)
        {
            if (item.Playable)
            {
                // A list of songs plays on from the one tapped; a lone song continues into its radio.
                var tracks = section.Cards ? new List<FeedItem> { item } : section.Items.Where(other => other.Playable).ToList();
                int index = Math.Max(0, tracks.IndexOf(item));
                if (tracks.Count > 1 && tracks.Count < section.Items.Count / 2) { tracks = new List<FeedItem> { item }; index = 0; }
                PlayerService.Instance.Play(tracks, index);
                return;
            }
            if (string.IsNullOrEmpty(item.Url)) return;
            var frame = Window.Current.Content as Frame;
            if (frame != null) frame.Navigate(typeof(BrowsePage), new BrowseTarget { Url = item.Url, Title = item.Title });
        }
    }

    public sealed class BrowseTarget
    {
        public string Url;
        public string Title;
    }
}
