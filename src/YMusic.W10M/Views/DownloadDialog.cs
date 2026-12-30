// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// Upstream's download sheet: format, quality and file name for one song, and for a playlist the
// checklist of which songs to fetch.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using YMusic.W10M.Models;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    public static class DownloadDialog
    {
        private static bool open;

        private static ComboBoxItem Choice(string text, string tag) { return new ComboBoxItem { Content = text, Tag = tag }; }

        private static void Select(ComboBox box, string tag)
        {
            foreach (ComboBoxItem item in box.Items) if ((string)item.Tag == tag) box.SelectedItem = item;
            if (box.SelectedItem == null) box.SelectedIndex = 0;
        }

        /// <summary>Starts the downloads, asking first unless quick download is on.</summary>
        /// <param name="checklist">Show the songs as a checklist (a playlist or album) even with quick download on.</param>
        public static async Task StartAsync(IEnumerable<FeedItem> source, bool checklist = false)
        {
            var items = source.Where(item => item != null && item.Playable && !item.Live && !item.LocalOnly).ToList();
            if (items.Count == 0) { Ui.Notify("Nothing here can be downloaded"); return; }
            var settings = AppSettings.Instance;
            var downloads = DownloadService.Instance;
            if (settings.DownloadQuick && !checklist) { Report(downloads.Enqueue(items)); return; }
            if (open) return;
            open = true;
            try
            {
                var panel = new StackPanel();
                TextBox nameBox = null;
                ListView list = null;
                if (items.Count == 1)
                {
                    nameBox = new TextBox { Header = "File name", PlaceholderText = items[0].Title, MaxLength = 120, Margin = new Thickness(0, 0, 0, 8) };
                    panel.Children.Add(nameBox);
                }
                else
                {
                    var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
                    var all = new Button { Content = "All", Style = Ui.Look("Pill"), Height = 32, FontSize = 13, Margin = new Thickness(0, 0, 8, 0) };
                    var missing = new Button { Content = "Not downloaded", Style = Ui.Look("Pill"), Height = 32, FontSize = 13, Margin = new Thickness(0, 0, 8, 0) };
                    var none = new Button { Content = "None", Style = Ui.Look("Pill"), Height = 32, FontSize = 13 };
                    buttons.Children.Add(all);
                    buttons.Children.Add(missing);
                    buttons.Children.Add(none);
                    panel.Children.Add(buttons);
                    list = new ListView { SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 220, ItemsSource = items.Select(item => (downloads.Has(item.Id) ? "✓ " : "") + item.Title).ToList() };
                    panel.Children.Add(list);
                    Action<Func<FeedItem, bool>> check = wanted =>
                    {
                        list.SelectedItems.Clear();
                        for (int i = 0; i < items.Count; i++) if (wanted(items[i])) list.SelectedItems.Add(list.Items[i]);
                    };
                    all.Click += (sender, e) => check(item => true);
                    missing.Click += (sender, e) => check(item => !downloads.Has(item.Id));
                    none.Click += (sender, e) => check(item => false);
                    list.Loaded += (sender, e) => check(item => !downloads.Has(item.Id));
                }
                var format = new ComboBox { Header = "Format", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 4, 0, 0) };
                format.Items.Add(Choice("M4A (AAC, as YouTube made it)", "m4a"));
                format.Items.Add(Choice("MP3 (encoded on this phone, slower)", "mp3"));
                format.Items.Add(Choice("Opus (YouTube's best audio, saved as .opus)", "opus"));
                Select(format, settings.DownloadFormat);
                var quality = new ComboBox { Header = "Quality", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 8, 0, 0) };
                Action fillQuality = () =>
                {
                    string chosen = quality.SelectedItem is ComboBoxItem ? (string)((ComboBoxItem)quality.SelectedItem).Tag : settings.DownloadQuality;
                    bool mp3 = (string)((ComboBoxItem)format.SelectedItem).Tag == "mp3";
                    quality.Items.Clear();
                    quality.Items.Add(Choice(mp3 ? "Best (320 kbps)" : "Best", "best"));
                    quality.Items.Add(Choice(mp3 ? "Medium (about 256 kbps)" : "Medium", "medium"));
                    quality.Items.Add(Choice(mp3 ? "Data saver (128 kbps)" : "Data saver (smallest)", "save"));
                    Select(quality, chosen);
                };
                fillQuality();
                format.SelectionChanged += (sender, e) => { if (format.SelectedItem != null) fillQuality(); };
                panel.Children.Add(format);
                panel.Children.Add(quality);
                var remember = new CheckBox { Content = "Don't ask again (quick download)", Margin = new Thickness(0, 8, 0, 0) };
                panel.Children.Add(remember);
                var dialog = new ContentDialog
                {
                    Title = items.Count == 1 ? "Download" : "Download " + items.Count + " songs", Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                    PrimaryButtonText = "Download", SecondaryButtonText = "Cancel",
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                string pickedFormat = (string)((ComboBoxItem)format.SelectedItem).Tag, pickedQuality = (string)((ComboBoxItem)quality.SelectedItem).Tag;
                settings.DownloadFormat = pickedFormat;
                settings.DownloadQuality = pickedQuality;
                if (remember.IsChecked == true) settings.DownloadQuick = true;
                var chosenItems = items;
                if (list != null)
                {
                    chosenItems = new List<FeedItem>();
                    for (int i = 0; i < items.Count; i++) if (list.SelectedItems.Contains(list.Items[i])) chosenItems.Add(items[i]);
                    if (chosenItems.Count == 0) { Ui.Notify("No songs were checked"); return; }
                }
                Report(downloads.Enqueue(chosenItems, pickedFormat, pickedQuality, nameBox != null ? nameBox.Text.Trim() : null));
            }
            finally { open = false; }
        }

        private static void Report(int added)
        {
            Ui.Notify(added == 0 ? "Already in your downloads" : added == 1 ? "Download started" : added + " downloads started");
        }
    }
}
