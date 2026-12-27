// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// Sign-in as upstream's phones do it: Google's own page in a web view, whose cookies are then handed to the
// engine. The second tab is upstream's cookie-paste screen, for when Google turns this phone's browser away.
using System;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    public sealed partial class SignInPage : Page
    {
        private bool switching;
        private bool finished;
        private DispatcherTimer poll;

        public SignInPage() { InitializeComponent(); }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            switching = e.Parameter as string == "switch";
            finished = false;
            if (switching) StatusText.Text = "Pick the account or channel to use, then go back.";
            try
            {
                var answer = await EngineHost.Instance.FeedAsync(switching ? "yt/login/switch-url" : "yt/login/url", new JObject());
                string url = (string)answer["url"];
                if (!switching) AccountService.ClearWebViewCookies();
                Browser.Navigate(new Uri(url));
            }
            catch (Exception error)
            {
                Spinner.IsActive = false;
                StatusText.Text = ItemMenu.Describe(error);
            }
            // Cookies can land without a page load (a redirect chain finishing in script).
            poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            poll.Tick += (sender, args) => { var ignored = CheckAsync(); };
            if (!switching) poll.Start();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            if (poll != null) poll.Stop();
            if (switching && !finished)
            {
                // Leaving the switcher is the "done": take whatever account it left selected.
                finished = true;
                AccountService.Instance.ImportFromWebView();
                var ignored = AccountService.Instance.RefreshAsync();
            }
            Browser.NavigateToString("");
        }

        private void OnNavigated(WebView sender, WebViewNavigationCompletedEventArgs args)
        {
            Spinner.IsActive = false;
            if (!switching) { var ignored = CheckAsync(); }
        }

        private void OnNavigationFailed(object sender, WebViewNavigationFailedEventArgs e)
        {
            Spinner.IsActive = false;
            StatusText.Text = "The page did not load (" + e.WebErrorStatus + "). Check the connection, or use the cookies tab.";
        }

        private bool checking;

        private async Task CheckAsync()
        {
            if (finished || checking) return;
            checking = true;
            try
            {
                // Only a visit that reached YouTube can have its sign-in cookies.
                var at = Browser.Source;
                if (at == null || !at.Host.EndsWith("youtube.com")) return;
                AccountService.Instance.ImportFromWebView();
                if (!await AccountService.Instance.CheckSignedInAsync()) return;
                await FinishAsync();
            }
            catch (Exception error) { AppLog.Warn("signin", "check failed: " + error.Message); }
            finally { checking = false; }
        }

        private async Task FinishAsync()
        {
            if (finished) return;
            finished = true;
            if (poll != null) poll.Stop();
            StatusText.Text = "Signed in. Loading your account…";
            Spinner.IsActive = true;
            await AccountService.Instance.RefreshAsync();
            Ui.Notify(AccountService.Instance.SignedIn ? "Signed in as " + AccountService.Instance.Name : "Signed in");
            if (Frame.CanGoBack) Frame.GoBack();
        }

        // ---- cookies tab ----

        private async Task UseTextAsync(string text)
        {
            CookieStatus.Text = "";
            int stored = AccountService.Instance.ImportText(text);
            if (stored == 0)
            {
                CookieStatus.Text = "No YouTube sign-in cookies in that text. It needs cookies such as SAPISID, SID and LOGIN_INFO from youtube.com.";
                return;
            }
            try
            {
                if (!await AccountService.Instance.CheckSignedInAsync())
                {
                    CookieStatus.Text = "YouTube did not accept those cookies.";
                    return;
                }
            }
            catch (Exception error) { CookieStatus.Text = ItemMenu.Describe(error); return; }
            await FinishAsync();
        }

        private async void OnUseText(object sender, RoutedEventArgs e) { await UseTextAsync(CookieBox.Text); }

        private async void OnPasteClipboard(object sender, RoutedEventArgs e)
        {
            try
            {
                var content = Clipboard.GetContent();
                if (!content.Contains(StandardDataFormats.Text)) { CookieStatus.Text = "The clipboard has no text."; return; }
                await UseTextAsync(await content.GetTextAsync());
            }
            catch (Exception error) { CookieStatus.Text = error.Message; }
        }

        private async void OnImportFile(object sender, RoutedEventArgs e)
        {
            try
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads };
                picker.FileTypeFilter.Add(".txt");
                picker.FileTypeFilter.Add(".json");
                picker.FileTypeFilter.Add("*");
                var file = await picker.PickSingleFileAsync();
                if (file == null) return;
                await UseTextAsync(await FileIO.ReadTextAsync(file));
            }
            catch (Exception error) { CookieStatus.Text = error.Message; }
        }
    }
}
