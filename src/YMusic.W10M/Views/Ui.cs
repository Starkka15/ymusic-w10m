// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// Small shared pieces: navigation, the bottom notice, sharing, and the theme.
using System;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation.Metadata;
using Windows.UI;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;
using YMusic.W10M.Models;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    public static class Ui
    {
        public static Frame Frame { get { return Window.Current.Content as Frame; } }

        public static Brush Brush(string key) { return (Brush)Application.Current.Resources[key]; }

        /// <summary>Opens whatever an item's app link leads to: a playlist, album, artist, channel or feed.</summary>
        public static void Open(string url, string title, string thumb = null)
        {
            if (string.IsNullOrEmpty(url) || Frame == null) return;
            Frame.Navigate(typeof(BrowsePage), new BrowseTarget { Url = url, Title = title, Thumb = thumb });
        }

        // ---- notice ----

        private static Popup notice;
        private static DispatcherTimer noticeTimer;

        /// <summary>A line of text above the bottom edge for two seconds.</summary>
        public static void Notify(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            if (notice != null) notice.IsOpen = false;
            var bounds = Window.Current.Bounds;
            var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Colors.White), FontSize = 14 };
            var border = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(240, 0x33, 0x33, 0x3D)), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(16, 10, 16, 10), Child = text, Width = Math.Max(200, bounds.Width - 32),
            };
            notice = new Popup { Child = border, HorizontalOffset = 16, VerticalOffset = Math.Max(0, bounds.Height - 150), IsLightDismissEnabled = false };
            notice.IsOpen = true;
            if (noticeTimer == null)
            {
                noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
                noticeTimer.Tick += (sender, e) => { noticeTimer.Stop(); if (notice != null) notice.IsOpen = false; };
            }
            noticeTimer.Stop();
            noticeTimer.Start();
        }

        // ---- share ----

        private static string shareLink, shareTitle;
        private static bool shareWired;

        public static void Share(string link, string title)
        {
            if (string.IsNullOrEmpty(link)) return;
            shareLink = link;
            shareTitle = string.IsNullOrEmpty(title) ? "YMusic" : title;
            try
            {
                if (!shareWired)
                {
                    shareWired = true;
                    DataTransferManager.GetForCurrentView().DataRequested += (sender, args) =>
                    {
                        args.Request.Data.Properties.Title = shareTitle;
                        args.Request.Data.SetWebLink(new Uri(shareLink));
                        args.Request.Data.SetText(shareLink);
                    };
                }
                DataTransferManager.ShowShareUI();
            }
            catch (Exception) { Copy(link); }
        }

        public static void Copy(string link)
        {
            if (string.IsNullOrEmpty(link)) return;
            var package = new DataPackage();
            package.SetText(link);
            try { Clipboard.SetContent(package); Notify("Link copied"); }
            catch (Exception error) { AppLog.Warn("ui", "copy failed: " + error.Message); }
        }

        public static string ShareLinkFor(FeedItem item) { return item == null ? "" : item.ShareLink; }

        // ---- theme ----

        public const string DefaultAccent = "FF4E6B";
        public static readonly string[] AccentPresets = { "FF4E6B", "E8732A", "D32F2F", "C2185B", "7B1FA2", "341C9A", "1565C0", "00796B", "2E7D32" };

        private static Color Hex(string rgb, Color fallback)
        {
            try
            {
                if (!string.IsNullOrEmpty(rgb) && rgb.Length == 6)
                    return Color.FromArgb(255, Convert.ToByte(rgb.Substring(0, 2), 16), Convert.ToByte(rgb.Substring(2, 2), 16), Convert.ToByte(rgb.Substring(4, 2), 16));
            }
            catch (Exception) { }
            return fallback;
        }

        private static void Paint(string key, Color color)
        {
            var brush = Application.Current.Resources[key] as SolidColorBrush;
            if (brush != null) brush.Color = color;
        }

        /// <summary>Recolors the shared brushes in place, so every page on screen follows at once.</summary>
        public static void ApplyTheme()
        {
            string theme = AppSettings.Instance.Theme;
            bool light = theme == "light";
            Color page, panel, dim, art;
            if (light) { page = Hex("F6F6F8", Colors.White); panel = Hex("E6E6EC", Colors.White); dim = Hex("5E5E6C", Colors.Gray); art = Hex("D4D4DE", Colors.Gray); }
            else if (theme == "amoled") { page = Colors.Black; panel = Hex("101014", Colors.Black); dim = Hex("9A9AA8", Colors.Gray); art = Hex("1E1E26", Colors.Black); }
            else { page = Hex("16161C", Colors.Black); panel = Hex("22222B", Colors.Black); dim = Hex("9A9AA8", Colors.Gray); art = Hex("2E2E3A", Colors.Black); }
            Paint("PageBrush", page);
            Paint("PanelBrush", panel);
            Paint("DimBrush", dim);
            Paint("ArtBrush", art);
            string accent = AppSettings.Instance.Accent;
            Paint("AccentBrush", Hex(string.IsNullOrEmpty(accent) ? DefaultAccent : accent, Hex(DefaultAccent, Colors.Red)));
            var frame = Frame;
            if (frame != null) frame.RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark;
            if (ApiInformation.IsTypePresent("Windows.UI.ViewManagement.StatusBar"))
            {
                var bar = StatusBar.GetForCurrentView();
                bar.BackgroundColor = page;
                bar.BackgroundOpacity = 1;
                bar.ForegroundColor = light ? Colors.Black : Colors.White;
            }
        }
    }
}
