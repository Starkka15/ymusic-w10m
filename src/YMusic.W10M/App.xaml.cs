// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using Windows.ApplicationModel.Activation;
using Windows.Foundation.Metadata;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using YMusic.W10M.Services;
using YMusic.W10M.Views;

namespace YMusic.W10M
{
    public sealed partial class App : Application
    {
        public App()
        {
            InitializeComponent();
            // Kept in the log so a stall with the screen off can be told apart from the app being put to sleep.
            EnteredBackground += (sender, args) => AppLog.Info("app", "in the background");
            LeavingBackground += (sender, args) => AppLog.Info("app", "back in front");
            Suspending += (sender, args) => AppLog.Info("app", "suspending");
            Resuming += (sender, args) => AppLog.Info("app", "resumed");
            UnhandledException += (sender, args) =>
            {
                AppLog.Warn("app", "unhandled: " + args.Exception);
                args.Handled = true;
            };
        }

        protected override void OnLaunched(LaunchActivatedEventArgs args)
        {
            Start(args.Arguments);
        }

        /// <summary>A ymusic: or vnd.youtube: link was opened.</summary>
        protected override void OnActivated(IActivatedEventArgs args)
        {
            var protocol = args as ProtocolActivatedEventArgs;
            bool fresh = Window.Current.Content == null;
            Start("");
            if (protocol == null) return;
            string link = protocol.Uri.OriginalString;
            // On a cold start the engine and the main page are not up yet; the main page picks it up.
            if (fresh) LinkOpener.Pending = link;
            else if (!LinkOpener.TryOpen(link)) Ui.Notify("That link is not something YMusic can open");
        }

        /// <summary>Another app shared a link: hand it to the main window and finish.</summary>
        protected override async void OnShareTargetActivated(ShareTargetActivatedEventArgs args)
        {
            var operation = args.ShareOperation;
            Window.Current.Content = new Grid
            {
                Background = new Windows.UI.Xaml.Media.SolidColorBrush(Color.FromArgb(255, 0x16, 0x16, 0x1C)),
                Children = { new TextBlock { Text = "Opening in YMusic", Foreground = new Windows.UI.Xaml.Media.SolidColorBrush(Colors.White), FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } },
            };
            Window.Current.Activate();
            try
            {
                string link = null;
                var data = operation.Data;
                if (data.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.WebLink)) link = (await data.GetWebLinkAsync()).AbsoluteUri;
                else if (data.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)) link = await data.GetTextAsync();
                if (!string.IsNullOrEmpty(link)) await Windows.System.Launcher.LaunchUriAsync(new Uri("ymusic:open?u=" + Uri.EscapeDataString(link)));
            }
            catch (Exception error) { AppLog.Warn("share", "shared link not opened: " + error.Message); }
            operation.ReportCompleted();
        }

        /// <summary>A page that wants the back button first (leaving full-screen video); true when it used it.</summary>
        public static Func<bool> BackIntercept;

        private void Start(string arguments)
        {
            var frame = Window.Current.Content as Frame;
            if (frame == null)
            {
                AppLog.Start();
                AppLog.Verbose = AppSettings.Instance.VerboseLog;
                frame = new Frame();
                frame.Navigated += OnNavigated;
                Window.Current.Content = frame;
                SystemNavigationManager.GetForCurrentView().BackRequested += (sender, back) =>
                {
                    if (BackIntercept != null && BackIntercept()) { back.Handled = true; return; }
                    if (frame.CanGoBack)
                    {
                        back.Handled = true;
                        frame.GoBack();
                    }
                };
            }
            Ui.ApplyTheme();
            if (frame.Content == null) frame.Navigate(typeof(MainPage), arguments);
            Window.Current.Activate();
        }

        private static void OnNavigated(object sender, NavigationEventArgs args)
        {
            var frame = (Frame)sender;
            SystemNavigationManager.GetForCurrentView().AppViewBackButtonVisibility =
                frame.CanGoBack ? AppViewBackButtonVisibility.Visible : AppViewBackButtonVisibility.Collapsed;
        }
    }
}
