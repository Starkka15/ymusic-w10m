// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.ApplicationModel;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using YMusic.Core.Engine;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    public sealed class LocaleChoice
    {
        public string Code { get; set; }
        public string Label { get; set; }
    }

    public sealed partial class SettingsView : UserControl
    {
        private bool shown;          // switches are being set from the stored values, not by the user
        private bool localesLoaded;

        public SettingsView()
        {
            InitializeComponent();
            AccountService.Instance.PropertyChanged += (sender, e) => ShowAccount();
            var version = Package.Current.Id.Version;
            VersionText.Text = "Version " + version.Major + "." + version.Minor + "." + version.Build + " · engine from YMusic 4.0.30";
        }

        /// <summary>Called when the section comes on screen.</summary>
        private void OnSound(object sender, Windows.UI.Xaml.RoutedEventArgs e) { if (Ui.Frame != null) Ui.Frame.Navigate(typeof(SoundPage)); }

        private void OnQuick(object sender, Windows.UI.Xaml.RoutedEventArgs e) { if (shown) AppSettings.Instance.DownloadQuick = QuickSwitch.IsOn; }
        private void OnDownloadFormat(object sender, SelectionChangedEventArgs e) { var item = FormatBox.SelectedItem as ComboBoxItem; if (shown && item != null) AppSettings.Instance.DownloadFormat = (string)item.Tag; }
        private void OnDownloadQuality(object sender, SelectionChangedEventArgs e) { var item = QualityBox.SelectedItem as ComboBoxItem; if (shown && item != null) AppSettings.Instance.DownloadQuality = (string)item.Tag; }

        private void OnVideo(object sender, Windows.UI.Xaml.RoutedEventArgs e) { if (!shown) return; AppSettings.Instance.Video = VideoSwitch.IsOn; PlayerService.Instance.ApplyVideo(); }
        private void OnVideoQuality(object sender, SelectionChangedEventArgs e)
        {
            var item = VideoQualityBox.SelectedItem as ComboBoxItem;
            if (!shown || item == null) return;
            AppSettings.Instance.VideoQuality = (string)item.Tag;
            if (AppSettings.Instance.Video) PlayerService.Instance.ApplyVideo();
        }

        public void Show()
        {
            shown = false;
            var settings = AppSettings.Instance;
            foreach (ComboBoxItem item in ThemeBox.Items) if ((string)item.Tag == settings.Theme) ThemeBox.SelectedItem = item;
            if (ThemeBox.SelectedItem == null) ThemeBox.SelectedIndex = 0;
            StableSwitch.IsOn = settings.StableVolume;
            SponsorSwitch.IsOn = settings.SponsorBlock;
            OpusSwitch.IsOn = settings.Opus;
            VerboseSwitch.IsOn = settings.VerboseLog;
            VideoSwitch.IsOn = settings.Video;
            foreach (ComboBoxItem item in VideoQualityBox.Items) if ((string)item.Tag == settings.VideoQuality) VideoQualityBox.SelectedItem = item;
            QuickSwitch.IsOn = settings.DownloadQuick;
            foreach (ComboBoxItem item in FormatBox.Items) if ((string)item.Tag == settings.DownloadFormat) FormatBox.SelectedItem = item;
            foreach (ComboBoxItem item in QualityBox.Items) if ((string)item.Tag == settings.DownloadQuality) QualityBox.SelectedItem = item;
            ShowAccents();
            ShowAccount();
            shown = true;
            if (!localesLoaded) { var ignored = LoadLocalesAsync(); }
        }

        // ---- account ----

        private void ShowAccount()
        {
            var account = AccountService.Instance;
            if (account.SignedIn)
            {
                var parts = new[] { account.Name, account.Handle, account.Email }.Where(part => !string.IsNullOrEmpty(part));
                AccountText.Text = "Signed in to YouTube: " + string.Join(" · ", parts);
            }
            else AccountText.Text = "Not signed in. Signing in brings your library, playlists, likes and subscriptions.";
            SignInButton.Visibility = account.SignedIn ? Visibility.Collapsed : Visibility.Visible;
            SwitchButton.Visibility = SignOutButton.Visibility = account.SignedIn ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnSignIn(object sender, RoutedEventArgs e) { if (Ui.Frame != null) Ui.Frame.Navigate(typeof(SignInPage)); }
        private void OnSwitch(object sender, RoutedEventArgs e) { if (Ui.Frame != null) Ui.Frame.Navigate(typeof(SignInPage), "switch"); }

        private async void OnSignOut(object sender, RoutedEventArgs e)
        {
            var dialog = new ContentDialog { Title = "Sign out", Content = "Sign out of YouTube on this phone?", PrimaryButtonText = "Sign out", SecondaryButtonText = "Cancel" };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            await AccountService.Instance.SignOutAsync();
            Ui.Notify("Signed out");
        }

        // ---- appearance ----

        private void OnTheme(object sender, SelectionChangedEventArgs e)
        {
            var item = ThemeBox.SelectedItem as ComboBoxItem;
            if (!shown || item == null) return;
            AppSettings.Instance.Theme = (string)item.Tag;
            Ui.ApplyTheme();
        }

        private void ShowAccents()
        {
            AccentRow.Children.Clear();
            string current = AppSettings.Instance.Accent;
            if (string.IsNullOrEmpty(current)) current = Ui.DefaultAccent;
            foreach (string preset in Ui.AccentPresets)
            {
                string value = preset;
                var color = Color.FromArgb(255, Convert.ToByte(value.Substring(0, 2), 16), Convert.ToByte(value.Substring(2, 2), 16), Convert.ToByte(value.Substring(4, 2), 16));
                var swatch = new Button
                {
                    Width = 40, Height = 40, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0), Background = new SolidColorBrush(color),
                    BorderThickness = new Thickness(value == current ? 3 : 0), BorderBrush = new SolidColorBrush(Colors.White),
                };
                swatch.Click += (sender, e) =>
                {
                    AppSettings.Instance.Accent = value == Ui.DefaultAccent ? "" : value;
                    Ui.ApplyTheme();
                    ShowAccents();
                };
                AccentRow.Children.Add(swatch);
            }
        }

        // ---- content language and region ----

        private async Task LoadLocalesAsync()
        {
            LocaleStatus.Text = "Loading YouTube's languages and regions…";
            try
            {
                var locales = await EngineHost.Instance.FeedAsync("yt/locales", new JObject());
                bool was = shown;
                shown = false;
                var languages = new List<LocaleChoice> { new LocaleChoice { Code = "", Label = "Automatic" } };
                foreach (var each in locales["languages"] as JArray ?? new JArray()) languages.Add(new LocaleChoice { Code = (string)each["code"], Label = (string)each["label"] });
                var regions = new List<LocaleChoice> { new LocaleChoice { Code = "", Label = "Automatic" } };
                foreach (var each in locales["regions"] as JArray ?? new JArray()) regions.Add(new LocaleChoice { Code = (string)each["code"], Label = (string)each["label"] });
                LanguageBox.ItemsSource = languages;
                RegionBox.ItemsSource = regions;
                string language = AppSettings.Instance.UiLanguage, region = AppSettings.Instance.AppString("content.region", "");
                LanguageBox.SelectedItem = languages.FirstOrDefault(each => each.Code == language) ?? languages[0];
                RegionBox.SelectedItem = regions.FirstOrDefault(each => each.Code == region) ?? regions[0];
                string gl = (string)locales["gl"];
                LocaleStatus.Text = string.IsNullOrEmpty(gl) ? "" : "YouTube is serving the region " + gl + ".";
                localesLoaded = true;
                shown = was;
            }
            catch (Exception error) { LocaleStatus.Text = ItemMenu.Describe(error); }
        }

        private async Task ApplyLocaleAsync(JObject args)
        {
            LocaleStatus.Text = "Applying…";
            try
            {
                await EngineHost.Instance.FeedAsync("yt/locale/apply", args);
                await EngineHost.Instance.ResetPlayerAsync();
                LocaleStatus.Text = "Applied. Pages reload in the new language or region as you open them.";
                AccountService.Instance.NotifyContentChanged();
            }
            catch (Exception error) { LocaleStatus.Text = ItemMenu.Describe(error); }
        }

        private void OnLanguage(object sender, SelectionChangedEventArgs e)
        {
            var choice = LanguageBox.SelectedItem as LocaleChoice;
            if (!shown || choice == null) return;
            // The engine reads the language from settings; it must be stored before the apply.
            AppSettings.Instance.UiLanguage = choice.Code;
            var ignored = ApplyLocaleAsync(new JObject());
        }

        private void OnRegion(object sender, SelectionChangedEventArgs e)
        {
            var choice = RegionBox.SelectedItem as LocaleChoice;
            if (!shown || choice == null) return;
            AppSettings.Instance.AppSet("content.region", choice.Code);
            var ignored = ApplyLocaleAsync(new JObject { ["gl"] = choice.Code });
        }

        // ---- playback ----

        private void OnStable(object sender, RoutedEventArgs e)
        {
            if (!shown) return;
            AppSettings.Instance.StableVolume = StableSwitch.IsOn;
            Ui.Notify("Takes effect from the next song");
        }

        private void OnSponsor(object sender, RoutedEventArgs e)
        {
            if (shown) AppSettings.Instance.SponsorBlock = SponsorSwitch.IsOn;
        }

        private async void OnOpus(object sender, RoutedEventArgs e)
        {
            if (!shown || AppSettings.Instance.Opus == OpusSwitch.IsOn) return;
            AppSettings.Instance.Opus = OpusSwitch.IsOn;
            try
            {
                var player = await EngineHost.Instance.PlayerAsync();
                await PlayerShims.SetOpusAsync(player.Runtime, OpusSwitch.IsOn);
            }
            catch (Exception error) { AppLog.Warn("settings", "codec switch failed: " + error.Message); }
        }

        // ---- about ----

        private void OnVerbose(object sender, RoutedEventArgs e)
        {
            if (!shown) return;
            AppSettings.Instance.VerboseLog = VerboseSwitch.IsOn;
            AppLog.Verbose = VerboseSwitch.IsOn;
        }

        private void OnViewLog(object sender, RoutedEventArgs e) { if (Ui.Frame != null) Ui.Frame.Navigate(typeof(LogPage)); }
        private async void OnSource(object sender, RoutedEventArgs e) { await Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/Starkka15/ymusic-w10m")); }
        private async void OnUpstream(object sender, RoutedEventArgs e) { await Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/ymusic-io/YMusicV4")); }

        private async void OnLicenses(object sender, RoutedEventArgs e)
        {
            var text = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, FontSize = 13,
                Text = "YMusic (engine, player glue): GNU GPL 3.0, ymusic-io.\n\nQuickJS: MIT, Fabrice Bellard and Charlie Gordon.\n\n" +
                       "LAME 3.100 (MP3 encoding, shipped as its own library ymlame.dll): LGPL 2.0 or later, The LAME Project.\n\nNewtonsoft.Json: MIT, James Newton-King.\n\nSponsorBlock data: CC BY-NC-SA 4.0, sponsor.ajay.app.\n\nThis port: GNU GPL 3.0.",
            };
            await new ContentDialog { Title = "Open-source licenses", Content = new ScrollViewer { Content = text }, PrimaryButtonText = "Close" }.ShowAsync();
        }
    }
}
