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
            UnhandledException += (sender, args) =>
            {
                AppLog.Warn("app", "unhandled: " + args.Exception);
                args.Handled = true;
            };
        }

        protected override void OnLaunched(LaunchActivatedEventArgs args)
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
                    if (frame.CanGoBack)
                    {
                        back.Handled = true;
                        frame.GoBack();
                    }
                };
                if (ApiInformation.IsTypePresent("Windows.UI.ViewManagement.StatusBar"))
                {
                    var bar = StatusBar.GetForCurrentView();
                    bar.BackgroundColor = Color.FromArgb(255, 0x16, 0x16, 0x1C);
                    bar.BackgroundOpacity = 1;
                    bar.ForegroundColor = Colors.White;
                }
            }
            if (frame.Content == null) frame.Navigate(typeof(MainPage), args.Arguments);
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
