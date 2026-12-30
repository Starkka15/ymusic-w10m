// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using YMusic.W10M.Models;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    /// <summary>Search over YouTube Music or YouTube, with suggestions, the page's own filters, and a history.</summary>
    public sealed partial class SearchPage : Page
    {
        private const int MaxHistory = 500;
        private int suggestSerial;
        private string query = "";
        private bool ready;

        public SearchPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Required;
            Results.PageLoaded += OnResults;
            Results.Visibility = Visibility.Collapsed;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            if (e.NavigationMode != NavigationMode.Back)
            {
                bool video = e.Parameter as string == "yt";
                ready = false;
                VideoScope.IsChecked = video;
                MusicScope.IsChecked = !video;
                ready = true;
            }
            ShowHistory();
            if (query.Length == 0) SearchBox.Focus(FocusState.Programmatic);
        }

        private bool Video { get { return VideoScope.IsChecked == true; } }
        private string Prefix { get { return Video ? "yt/" : "ytmusic/"; } }

        // ---- history ----

        private static List<string> History()
        {
            string saved = AppSettings.Instance.AppString("search.history", "");
            return saved.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        private static void Remember(string text)
        {
            var history = History();
            history.RemoveAll(each => string.Equals(each, text, StringComparison.OrdinalIgnoreCase));
            history.Insert(0, text);
            if (history.Count > MaxHistory) history.RemoveRange(MaxHistory, history.Count - MaxHistory);
            // One settings value holds 8 KB at most.
            string joined = string.Join("\n", history);
            while (joined.Length > 3500 && history.Count > 1) { history.RemoveAt(history.Count - 1); joined = string.Join("\n", history); }
            AppSettings.Instance.AppSet("search.history", joined);
        }

        private void ShowHistory()
        {
            var history = History();
            HistoryList.ItemsSource = history;
            HistoryList.Visibility = query.Length == 0 && history.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnHistoryClick(object sender, ItemClickEventArgs e) { Run((string)e.ClickedItem, null); }

        private void OnClearHistory(object sender, RoutedEventArgs e)
        {
            AppSettings.Instance.AppSet("search.history", "");
            ShowHistory();
        }

        private void OnBoxFocus(object sender, RoutedEventArgs e)
        {
            if (SearchBox.Text.Trim().Length == 0) { SearchBox.ItemsSource = History().Take(8).ToList(); }
        }

        // ---- suggestions ----

        private async void OnTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            int mine = ++suggestSerial;
            string text = sender.Text.Trim();
            if (text.Length == 0) { sender.ItemsSource = History().Take(8).ToList(); return; }
            var mineFirst = History().Where(each => each.StartsWith(text, StringComparison.OrdinalIgnoreCase)).Take(5).ToList();
            sender.ItemsSource = mineFirst;
            await Task.Delay(250);
            if (mine != suggestSerial) return;
            try
            {
                var raw = await EngineHost.Instance.FeedAsync(Prefix + "suggest", new JObject { ["query"] = text });
                if (mine != suggestSerial) return;
                var suggestions = new List<string>(mineFirst);
                Collect(raw, suggestions);
                sender.ItemsSource = suggestions.Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToList();
            }
            catch (Exception error) { AppLog.Warn("search", "suggest failed: " + error.Message); }
        }

        // Suggestions arrive as strings, or objects carrying the text.
        private static void Collect(JToken token, List<string> into)
        {
            if (token == null || into.Count >= 12) return;
            if (token.Type == JTokenType.String) into.Add((string)token);
            else if (token.Type == JTokenType.Array)
            {
                foreach (var child in token) Collect(child, into);
            }
            else if (token.Type == JTokenType.Object)
            {
                var text = token["text"] ?? token["query"] ?? token["title"];
                if (text != null && text.Type == JTokenType.String) into.Add((string)text);
                else foreach (var property in ((JObject)token).Properties()) Collect(property.Value, into);
            }
        }

        // ---- search ----

        private void OnSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        {
            Run((args.ChosenSuggestion as string ?? args.QueryText ?? "").Trim(), null);
        }

        private void Run(string text, string filterParams)
        {
            suggestSerial++;
            if (string.IsNullOrEmpty(text)) return;
            // A pasted YouTube link opens what it points to.
            if (filterParams == null && LinkOpener.TryOpen(text)) { SearchBox.Text = ""; return; }
            query = text;
            SearchBox.Text = text;
            SearchBox.ItemsSource = null;
            Remember(text);
            HistoryList.Visibility = Visibility.Collapsed;
            Results.Visibility = Visibility.Visible;
            FilterButton.Visibility = Visibility.Collapsed;
            var args = new JObject { ["query"] = text };
            if (!string.IsNullOrEmpty(filterParams)) args["params"] = filterParams;
            Results.Load(Prefix + "search", args);
            Focus(FocusState.Programmatic);      // drops the keyboard
        }

        private void OnScope(object sender, RoutedEventArgs e)
        {
            if (ready && query.Length > 0) Run(query, null);
        }

        private void OnResults(FeedPage page)
        {
            var groups = Results.LastRaw != null ? Results.LastRaw["filterGroups"] as JArray : null;
            FilterButton.Visibility = groups != null && groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnFilter(object sender, RoutedEventArgs e)
        {
            var groups = Results.LastRaw != null ? Results.LastRaw["filterGroups"] as JArray : null;
            if (groups == null) return;
            var menu = new MenuFlyout();
            foreach (var group in groups)
            {
                string title = (string)group["title"];
                MenuFlyoutSubItem sub = null;
                if (!string.IsNullOrEmpty(title) && groups.Count > 1) { sub = new MenuFlyoutSubItem { Text = title }; menu.Items.Add(sub); }
                foreach (var option in group["options"] as JArray ?? new JArray())
                {
                    string label = (string)option["label"], filter = (string)option["params"];
                    if (string.IsNullOrEmpty(label) || ((bool?)option["disabled"] ?? false)) continue;
                    var entry = new MenuFlyoutItem { Text = (((bool?)option["selected"] ?? false) ? "✓ " : "") + label };
                    entry.Click += (s, args) => Run(query, filter);
                    if (sub != null) sub.Items.Add(entry); else menu.Items.Add(entry);
                }
            }
            menu.ShowAt(FilterButton);
        }
    }
}
