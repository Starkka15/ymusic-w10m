// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.ApplicationModel;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using YMusic.Core.Engine;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    public sealed partial class MainPage : Page
    {
        private int suggestSerial;
        private bool settingsShown;

        public MainPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Required;
            Loaded += (sender, e) => { if (!HomeFeed.HasFeed) HomeFeed.Load("ytmusic/home", null); };
            var version = Package.Current.Id.Version;
            VersionText.Text = "Version " + version.Major + "." + version.Minor + "." + version.Build + " · engine from YMusic 4.0.30";
        }

        private void OnTabChanged(object sender, SelectionChangedEventArgs e)
        {
            switch (Tabs.SelectedIndex)
            {
                case 0: if (!HomeFeed.HasFeed) HomeFeed.Load("ytmusic/home", null); break;
                case 1: if (!ExploreFeed.HasFeed) ExploreFeed.Load("ytmusic/explore", null); break;
                case 2: if (!ChartsFeed.HasFeed) ChartsFeed.Load("ytmusic/charts", null); break;
                case 4:
                    if (!settingsShown)
                    {
                        OpusSwitch.IsOn = AppSettings.Instance.Opus;
                        VerboseSwitch.IsOn = AppSettings.Instance.VerboseLog;
                        settingsShown = true;
                    }
                    break;
            }
        }

        private async void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            int mine = ++suggestSerial;
            string text = sender.Text.Trim();
            if (text.Length < 2)
            {
                sender.ItemsSource = null;
                return;
            }
            await Task.Delay(250);
            if (mine != suggestSerial) return;
            try
            {
                var raw = await EngineHost.Instance.FeedAsync("ytmusic/suggest", new JObject { ["query"] = text });
                if (mine != suggestSerial) return;
                var suggestions = new List<string>();
                Collect(raw, suggestions);
                sender.ItemsSource = suggestions;
            }
            catch (Exception error) { AppLog.Warn("search", "suggest failed: " + error.Message); }
        }

        // Suggestions arrive as strings, or objects carrying the text.
        private static void Collect(JToken token, List<string> into)
        {
            if (token == null || into.Count >= 8) return;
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

        private void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        {
            suggestSerial++;
            string query = (args.ChosenSuggestion as string ?? args.QueryText ?? "").Trim();
            if (query.Length == 0) return;
            sender.Text = query;
            sender.ItemsSource = null;
            SearchFeed.Load("ytmusic/search", new JObject { ["query"] = query });
            // Drops the keyboard.
            Focus(FocusState.Programmatic);
        }

        private async void OnOpusToggled(object sender, RoutedEventArgs e)
        {
            if (!settingsShown || AppSettings.Instance.Opus == OpusSwitch.IsOn) return;
            AppSettings.Instance.Opus = OpusSwitch.IsOn;
            try
            {
                var player = await EngineHost.Instance.PlayerAsync();
                await PlayerShims.SetOpusAsync(player.Runtime, OpusSwitch.IsOn);
            }
            catch (Exception error) { AppLog.Warn("settings", "codec switch failed: " + error.Message); }
        }

        private void OnVerboseToggled(object sender, RoutedEventArgs e)
        {
            if (!settingsShown) return;
            AppSettings.Instance.VerboseLog = VerboseSwitch.IsOn;
            AppLog.Verbose = VerboseSwitch.IsOn;
        }

        private void OnViewLog(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(LogPage));
        }
    }
}
