// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// Small shared pieces: navigation, the bottom notice, sharing, and the theme.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI.Xaml.Media.Imaging;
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

        // ---- color taken from cover art ----

        private static readonly Dictionary<string, Color> tints = new Dictionary<string, Color>();

        /// <summary>The cover's leading color, toned to sit behind text in the current theme; null when it cannot be read.</summary>
        /// <summary>The song's picture link, or the video's own thumbnail when it has none.</summary>
        public static string ThumbOr(string url, string id)
        {
            if (!string.IsNullOrEmpty(url)) return url;
            return ArtCache.Instance.Cached(id) ?? (ArtCache.IsVideoId(id) ? ArtCache.Remote(id) : null);
        }

        /// <summary>A song's picture. When the link is missing or does not load, the video's own thumbnail is shown instead.</summary>
        public static ImageSource Cover(string url, string id, int width, Func<bool> stillShown, Action<ImageSource> swap)
        {
            string fallback = ArtCache.Instance.Cached(id) ?? (ArtCache.IsVideoId(id) ? ArtCache.Remote(id) : null);
            Uri uri;
            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out uri))
            {
                if (fallback == null) return null;
                url = fallback;
                uri = new Uri(fallback);
            }
            var image = new BitmapImage(uri) { DecodePixelWidth = width };
            string shown = url;
            image.ImageFailed += (sender, e) =>
            {
                AppLog.Warn("art", "picture did not load (" + e.ErrorMessage + "): " + shown);
                if (fallback == null || fallback == shown || !stillShown()) return;
                swap(new BitmapImage(new Uri(fallback)) { DecodePixelWidth = width });
            };
            return image;
        }

        public static async Task<Color?> TintAsync(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            Color known;
            if (tints.TryGetValue(url, out known)) return Tone(known);
            try
            {
                Uri uri;
                if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || !(uri.Scheme.StartsWith("http") || uri.Scheme == "ms-appdata")) return null;
                using (var stream = await RandomAccessStreamReference.CreateFromUri(uri).OpenReadAsync())
                {
                    var decoder = await BitmapDecoder.CreateAsync(stream);
                    var transform = new BitmapTransform { ScaledWidth = 8, ScaledHeight = 8, InterpolationMode = BitmapInterpolationMode.Fant };
                    var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
                    byte[] pixels = data.DetachPixelData();
                    // Colorful pixels count for more, so a cover with one strong color on gray reads as that color.
                    double r = 0, g = 0, b = 0, total = 0;
                    for (int i = 0; i + 3 < pixels.Length; i += 4)
                    {
                        int pb = pixels[i], pg = pixels[i + 1], pr = pixels[i + 2];
                        int spread = Math.Max(pr, Math.Max(pg, pb)) - Math.Min(pr, Math.Min(pg, pb));
                        double weight = 12 + spread;
                        r += pr * weight; g += pg * weight; b += pb * weight; total += weight;
                    }
                    if (total <= 0) return null;
                    known = Color.FromArgb(255, (byte)(r / total), (byte)(g / total), (byte)(b / total));
                }
                if (tints.Count > 200) tints.Clear();
                tints[url] = known;
                return Tone(known);
            }
            catch (Exception) { return null; }
        }

        private static Color Tone(Color color)
        {
            if (AppSettings.Instance.Theme == "light")
                return Color.FromArgb(255, (byte)(color.R + (255 - color.R) * 0.62), (byte)(color.G + (255 - color.G) * 0.62), (byte)(color.B + (255 - color.B) * 0.62));
            double peak = Math.Max(1, (int)Math.Max(color.R, Math.Max(color.G, color.B)));
            double scale = 118 / peak;
            return Color.FromArgb(255, (byte)Math.Min(255, color.R * scale), (byte)Math.Min(255, color.G * scale), (byte)Math.Min(255, color.B * scale));
        }

        /// <summary>A wash of the cover's color fading into the page; the plain page color when there is none.</summary>
        public static Brush Backdrop(Color? tint, bool sideways = false, string into = "PageBrush")
        {
            var page = ((SolidColorBrush)Brush(into)).Color;
            if (tint == null) return new SolidColorBrush(page);
            var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = sideways ? new Windows.Foundation.Point(1, 0) : new Windows.Foundation.Point(0, 1) };
            brush.GradientStops.Add(new GradientStop { Color = tint.Value, Offset = 0 });
            brush.GradientStops.Add(new GradientStop { Color = page, Offset = sideways ? 0.85 : 1 });
            return brush;
        }

        public static ImageSource Picture(string url, int width)
        {
            Uri uri;
            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out uri)) return null;
            return new BitmapImage(uri) { DecodePixelWidth = width, DecodePixelType = DecodePixelType.Logical };
        }

        public static Style Look(string key) { return (Style)Application.Current.Resources[key]; }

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
            if (theme == "system")
            {
                // The phone's own light or dark setting, read from its background color.
                var back = new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
                theme = back.R + back.G + back.B > 380 ? "light" : "dark";
            }
            bool light = theme == "light";
            Color page, panel, dim, art, chip;
            if (light) { page = Hex("F6F6F8", Colors.White); panel = Hex("E6E6EC", Colors.White); dim = Hex("5E5E6C", Colors.Gray); art = Hex("D4D4DE", Colors.Gray); chip = Hex("DADAE4", Colors.Gray); }
            else if (theme == "amoled") { page = Colors.Black; panel = Hex("101014", Colors.Black); dim = Hex("9A9AA8", Colors.Gray); art = Hex("1E1E26", Colors.Black); chip = Hex("1C1C24", Colors.Black); }
            else { page = Hex("16161C", Colors.Black); panel = Hex("22222B", Colors.Black); dim = Hex("9A9AA8", Colors.Gray); art = Hex("2E2E3A", Colors.Black); chip = Hex("2B2B36", Colors.Black); }
            Paint("PageBrush", page);
            Paint("PanelBrush", panel);
            Paint("DimBrush", dim);
            Paint("ArtBrush", art);
            Paint("ChipBrush", chip);
            string accent = AppSettings.Instance.Accent;
            var accentColor = Hex(string.IsNullOrEmpty(accent) ? DefaultAccent : accent, Hex(DefaultAccent, Colors.Red));
            foreach (string key in new[] { "AccentBrush", "SystemControlHighlightAccentBrush", "SystemControlForegroundAccentBrush", "SystemControlBackgroundAccentBrush", "SystemControlHighlightListAccentLowBrush", "SystemControlHighlightListAccentMediumBrush", "SystemControlHighlightListAccentHighBrush" })
                Paint(key, accentColor);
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
