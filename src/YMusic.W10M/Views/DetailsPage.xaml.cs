// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// A video's description and its comments (upstream's "details and comments" dialog).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;
using YMusic.W10M.Models;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    public sealed partial class DetailsPage : Page
    {
        private FeedItem item;
        private string channelUrl, channelTitle;
        private string createToken;
        private Button moreButton;

        public DetailsPage() { InitializeComponent(); }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            if (e.NavigationMode == NavigationMode.Back) return;
            item = (FeedItem)e.Parameter;
            TitleText.Text = item.Title ?? "";
            ChannelText.Text = item.ChannelTitle ?? item.Subtitle ?? "";
            channelUrl = item.ChannelUrl;
            channelTitle = ChannelText.Text;
            var ignored = LoadAsync();
        }

        private async Task LoadAsync()
        {
            try
            {
                var details = await EngineHost.Instance.FeedAsync("yt/video-details", new JObject { ["videoId"] = item.Id });
                if (!string.IsNullOrEmpty((string)details["title"])) TitleText.Text = (string)details["title"];
                if (!string.IsNullOrEmpty((string)details["channelTitle"])) ChannelText.Text = channelTitle = (string)details["channelTitle"];
                if (!string.IsNullOrEmpty((string)details["channelUrl"])) channelUrl = (string)details["channelUrl"];
                var facts = new List<string>();
                if (!string.IsNullOrEmpty((string)details["subscribers"])) facts.Add((string)details["subscribers"]);
                foreach (var fact in details["factoids"] as JArray ?? new JArray()) facts.Add((string)fact["value"] + " " + (string)fact["label"]);
                if (!string.IsNullOrEmpty((string)details["likeCount"]) && !facts.Any(fact => fact.ToLowerInvariant().Contains("like"))) facts.Add((string)details["likeCount"] + " likes");
                FactsText.Text = string.Join("  ·  ", facts);
                DescriptionText.Text = (string)details["description"] ?? "";
                string comments = (string)details["commentsContinuation"];
                if (!string.IsNullOrEmpty((string)details["commentsCount"])) CommentsTab.Header = "comments (" + (string)details["commentsCount"] + ")";
                if (!string.IsNullOrEmpty(comments)) await LoadCommentsAsync(comments, CommentHost, true);
                else CommentHost.Children.Add(Dim("Comments are turned off or not available."));
            }
            catch (Exception error) { DescriptionText.Text = ItemMenu.Describe(error); }
            Spinner.IsActive = false;
        }

        private static TextBlock Dim(string text)
        {
            return new TextBlock { Text = text, Foreground = Ui.Brush("DimBrush"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
        }

        private async Task LoadCommentsAsync(string continuation, StackPanel host, bool top)
        {
            try
            {
                var page = await EngineHost.Instance.FeedAsync("yt/comments", new JObject { ["continuation"] = continuation });
                if (top)
                {
                    string token = (string)page["createToken"];
                    if (!string.IsNullOrEmpty(token)) { createToken = token; Composer.Visibility = Visibility.Visible; }
                }
                if (top && moreButton != null) { host.Children.Remove(moreButton); moreButton = null; }
                var comments = page["comments"] as JArray ?? new JArray();
                foreach (var comment in comments) host.Children.Add(Row((JObject)comment, !top));
                if (comments.Count == 0 && host.Children.Count == 0) host.Children.Add(Dim("No comments yet."));
                string next = (string)page["continuation"];
                if (!string.IsNullOrEmpty(next))
                {
                    var more = new Button { Content = top ? "More comments" : "More replies", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 8) };
                    more.Click += async (sender, e) => { more.IsEnabled = false; host.Children.Remove(more); await LoadCommentsAsync(next, host, top); };
                    if (top) moreButton = more;
                    host.Children.Add(more);
                }
            }
            catch (Exception error) { host.Children.Add(Dim(ItemMenu.Describe(error))); }
        }

        private UIElement Row(JObject comment, bool reply)
        {
            var panel = new StackPanel { Margin = new Thickness(reply ? 20 : 0, 8, 0, 8) };
            string badge = ((bool?)comment["pinned"] ?? false) ? "  · pinned" : "";
            if ((bool?)comment["byCreator"] ?? false) badge += "  · creator";
            panel.Children.Add(new TextBlock
            {
                Text = (string)comment["author"] + "  ·  " + (string)comment["published"] + badge, FontSize = 12, Foreground = Ui.Brush("DimBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            panel.Children.Add(new TextBlock { Text = (string)comment["text"] ?? "", FontSize = 14, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Margin = new Thickness(0, 2, 0, 2) });
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            bool liked = (bool?)comment["liked"] ?? false;
            var like = new Button { Padding = new Thickness(6, 2, 6, 2), FontSize = 12, Background = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.Transparent) };
            Action showLike = () =>
            {
                string count = (string)(liked ? comment["likesLiked"] ?? comment["likes"] : comment["likes"]) ?? "";
                like.Content = (liked ? "♥ " : "♡ ") + count;
                like.Foreground = liked ? Ui.Brush("AccentBrush") : Ui.Brush("DimBrush");
            };
            showLike();
            like.Click += async (sender, e) =>
            {
                string token = (string)comment[liked ? "unlikeToken" : "likeToken"];
                if (string.IsNullOrEmpty(token)) { Ui.Notify("Sign in to like comments"); return; }
                try
                {
                    await EngineHost.Instance.FeedAsync("yt/comment/action", new JObject { ["token"] = token });
                    liked = !liked;
                    showLike();
                }
                catch (Exception error) { Ui.Notify(ItemMenu.Describe(error)); }
            };
            actions.Children.Add(like);
            string replies = (string)comment["repliesContinuation"];
            if (!string.IsNullOrEmpty(replies))
            {
                var replyHost = new StackPanel();
                var show = new Button
                {
                    Content = ((string)comment["replyCount"] ?? "") + " replies", Padding = new Thickness(6, 2, 6, 2), FontSize = 12, Margin = new Thickness(8, 0, 0, 0),
                    Background = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.Transparent), Foreground = Ui.Brush("AccentBrush"),
                };
                show.Click += async (sender, e) => { show.IsEnabled = false; await LoadCommentsAsync(replies, replyHost, false); show.Visibility = Visibility.Collapsed; };
                actions.Children.Add(show);
                panel.Children.Add(actions);
                panel.Children.Add(replyHost);
            }
            else panel.Children.Add(actions);
            string deleteToken = (string)comment["deleteToken"];
            if (!string.IsNullOrEmpty(deleteToken))
            {
                var delete = new Button { Content = "Delete", Padding = new Thickness(6, 2, 6, 2), FontSize = 12, Margin = new Thickness(8, 0, 0, 0), Background = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.Transparent) };
                delete.Click += async (sender, e) =>
                {
                    try { await EngineHost.Instance.FeedAsync("yt/comment/action", new JObject { ["token"] = deleteToken }); panel.Visibility = Visibility.Collapsed; }
                    catch (Exception error) { Ui.Notify(ItemMenu.Describe(error)); }
                };
                actions.Children.Add(delete);
            }
            return panel;
        }

        private async void OnPost(object sender, RoutedEventArgs e)
        {
            string text = ComposerBox.Text.Trim();
            if (text.Length == 0 || string.IsNullOrEmpty(createToken)) return;
            try
            {
                var posted = await EngineHost.Instance.FeedAsync("yt/comment/create", new JObject { ["token"] = createToken, ["text"] = text });
                ComposerBox.Text = "";
                if (posted is JObject) CommentHost.Children.Insert(0, Row((JObject)posted, false));
            }
            catch (Exception error) { Ui.Notify(ItemMenu.Describe(error)); }
        }

        private void OnChannel(object sender, TappedRoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(channelUrl)) Ui.Open(channelUrl, channelTitle);
        }
    }
}
