// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The press-and-hold menu of a song, playlist or channel, after upstream's feed item menu.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using YMusic.Core.Engine;
using YMusic.W10M.Models;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    public static class ItemMenu
    {
        private static MenuFlyoutItem Entry(string text, Action action)
        {
            var entry = new MenuFlyoutItem { Text = text };
            entry.Click += (sender, e) => action();
            return entry;
        }

        /// <param name="removedFromPlaylist">Called after the row was taken out of the user's playlist it is shown in.</param>
        public static void Show(FrameworkElement anchor, FeedItem item, Action removedFromPlaylist = null)
        {
            if (item == null || anchor == null) return;
            var menu = new MenuFlyout();
            var player = PlayerService.Instance;
            if (item.Playable)
            {
                menu.Items.Add(Entry("Play this only", () => player.Play(new List<FeedItem> { item }, 0)));
                if (!item.LocalOnly) menu.Items.Add(Entry("Start radio", () => player.StartRadio(item)));
                menu.Items.Add(Entry("Play next", () => player.PlayNext(item)));
                menu.Items.Add(Entry("Add to queue", () => player.AddToQueue(item)));
                menu.Items.Add(Entry("Add to playlist", () => { var ignored = PlaylistDialogs.AddToPlaylistAsync(item.Id); }));
                if (!string.IsNullOrEmpty(item.ChannelUrl))
                    menu.Items.Add(Entry("Go to artist", () => Ui.Open(item.ChannelUrl, item.ChannelTitle ?? item.Subtitle)));
                if (!item.LocalOnly)
                {
                    menu.Items.Add(Entry(DownloadService.Instance.Has(item.Id) ? "Downloaded ✓" : "Download", () => Download(new[] { item })));
                    menu.Items.Add(Entry("Details and comments", () => { if (Ui.Frame != null) Ui.Frame.Navigate(typeof(DetailsPage), item); }));
                }
                if (!string.IsNullOrEmpty(item.RemoveToken))
                    menu.Items.Add(Entry("Remove from playlist", () => { var ignored = RemoveFromPlaylistAsync(item, removedFromPlaylist); }));
            }
            else
            {
                menu.Items.Add(Entry("Open", () => Ui.Open(item.Url, item.Title, item.ThumbLarge ?? item.Thumb)));
                if (item.Kind == "playlist" && !string.IsNullOrEmpty(item.Url))
                {
                    menu.Items.Add(Entry("Play", () => { var ignored = PlayListAsync(item, false, false); }));
                    menu.Items.Add(Entry("Shuffle", () => { var ignored = PlayListAsync(item, true, false); }));
                    menu.Items.Add(Entry("Add to queue", () => { var ignored = PlayListAsync(item, false, true); }));
                }
            }
            if (!item.LocalOnly)
            {
                menu.Items.Add(Entry("Share", () => Ui.Share(item.ShareLink, item.Title)));
                menu.Items.Add(Entry("Copy link", () => Ui.Copy(item.ShareLink)));
            }
            menu.ShowAt(anchor);
        }

        /// <param name="checklist">The songs of a playlist or album: ask which ones.</param>
        public static void Download(IEnumerable<FeedItem> items, bool checklist = false)
        {
            var ignored = DownloadDialog.StartAsync(items, checklist);
        }

        public static string CommandFor(string url)
        {
            if (url.StartsWith("/ytmusic/browse")) return "ytmusic/browse";
            if (url.StartsWith("/playlist")) return "yt/playlist";
            return "yt/channel";
        }

        // Plays a playlist or album straight from its card, without opening it.
        private static async Task PlayListAsync(FeedItem list, bool shuffle, bool enqueue)
        {
            try
            {
                var raw = await EngineHost.Instance.FeedAsync(CommandFor(list.Url), new JObject { ["url"] = list.Url });
                var page = FeedPage.From(raw);
                var tracks = page.Sections.SelectMany(section => section.Items).Where(item => item.Playable).ToList();
                if (tracks.Count == 0) { Ui.Notify("Nothing to play there"); return; }
                var player = PlayerService.Instance;
                if (enqueue) { player.AddToQueue(tracks); return; }
                if (shuffle && !player.Shuffle) player.ToggleShuffle();
                int start = shuffle ? new Random().Next(tracks.Count) : 0;
                player.Play(tracks, start, list.Title, list.Url, !string.IsNullOrEmpty(page.Continuation));
            }
            catch (Exception error) { Ui.Notify(Describe(error)); }
        }

        private static async Task RemoveFromPlaylistAsync(FeedItem item, Action removed)
        {
            try
            {
                await EngineHost.Instance.FeedAsync("yt/playlist/remove", new JObject { ["token"] = item.RemoveToken });
                Ui.Notify("Removed from playlist");
                if (removed != null) removed();
            }
            catch (Exception error) { Ui.Notify(Describe(error)); }
        }

        public static string Describe(Exception error)
        {
            var engine = error as EngineException;
            return engine != null && !string.IsNullOrEmpty(engine.UserMessage) ? engine.UserMessage : error.Message;
        }
    }

    /// <summary>"Add to playlist" and "new playlist", for the signed-in account's YouTube playlists.</summary>
    public static class PlaylistDialogs
    {
        private static bool open;

        private static async Task<bool> NeedSignInAsync(string why)
        {
            if (AccountService.Instance.SignedIn) return false;
            var dialog = new ContentDialog { Title = "Sign in", Content = why, PrimaryButtonText = "Sign in", SecondaryButtonText = "Cancel" };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && Ui.Frame != null) Ui.Frame.Navigate(typeof(SignInPage));
            return true;
        }

        public static async Task AddToPlaylistAsync(string videoId)
        {
            if (open || string.IsNullOrEmpty(videoId)) return;
            // A file with no YouTube id can only go in a playlist kept on this phone.
            if (videoId[0] == '@') { await LocalPlaylistDialogs.AddAsync(new[] { videoId }); return; }
            open = true;
            try
            {
                if (await NeedSignInAsync("Sign in to YouTube to add songs to your playlists.")) return;
                JToken raw;
                try { raw = await EngineHost.Instance.FeedAsync("yt/playlist/targets", new JObject { ["videoId"] = videoId }); }
                catch (Exception error) { Ui.Notify(ItemMenu.Describe(error)); return; }
                var list = new ListView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, MaxHeight = 320 };
                var rows = new List<JObject>();
                foreach (var target in raw["playlists"] as JArray ?? new JArray())
                {
                    bool has = (bool?)target["containsVideo"] ?? false;
                    rows.Add((JObject)target);
                    list.Items.Add(new TextBlock
                    {
                        Text = (has ? "✓ " : "") + (string)target["title"], Tag = target, Opacity = has ? 0.5 : 1.0,
                        TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 8, 0, 8),
                    });
                }
                var dialog = new ContentDialog { Title = "Add to playlist", Content = list, PrimaryButtonText = "New playlist", SecondaryButtonText = "Cancel" };
                JObject picked = null;
                list.ItemClick += (sender, e) =>
                {
                    var target = (JObject)((TextBlock)e.ClickedItem).Tag;
                    if ((bool?)target["containsVideo"] ?? false) return;
                    picked = target;
                    dialog.Hide();
                };
                var result = await dialog.ShowAsync();
                if (picked != null)
                {
                    try
                    {
                        await EngineHost.Instance.FeedAsync("yt/playlist/add", new JObject { ["playlistId"] = picked["playlistId"], ["videoId"] = videoId });
                        Ui.Notify("Added to " + (string)picked["title"]);
                    }
                    catch (Exception error) { Ui.Notify(ItemMenu.Describe(error)); }
                }
                else if (result == ContentDialogResult.Primary)
                {
                    open = false;
                    await CreateAsync(new List<string> { videoId }, "");
                }
            }
            finally { open = false; }
        }

        /// <summary>Asks for a name and who may see it, then creates the playlist holding <paramref name="videoIds"/>.</summary>
        public static async Task CreateAsync(IList<string> videoIds, string suggestedName)
        {
            if (open) return;
            open = true;
            try
            {
                if (await NeedSignInAsync("Sign in to YouTube to create playlists.")) return;
                var name = new TextBox { Header = "Name", Text = suggestedName ?? "", MaxLength = 150 };
                var privacy = new ComboBox { Header = "Who can see it", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 12, 0, 0) };
                privacy.Items.Add("Private");
                privacy.Items.Add("Unlisted");
                privacy.Items.Add("Public");
                privacy.SelectedIndex = 0;
                var panel = new StackPanel();
                panel.Children.Add(name);
                panel.Children.Add(privacy);
                var dialog = new ContentDialog { Title = "New playlist", Content = panel, PrimaryButtonText = "Create", SecondaryButtonText = "Cancel" };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                string title = name.Text.Trim();
                if (title.Length == 0) { Ui.Notify("The playlist needs a name"); return; }
                string[] levels = { "PRIVATE", "UNLISTED", "PUBLIC" };
                try
                {
                    await EngineHost.Instance.FeedAsync("yt/playlist/create", new JObject
                    {
                        ["title"] = title, ["privacy"] = levels[Math.Max(0, privacy.SelectedIndex)],
                        ["videoIds"] = new JArray(videoIds.Distinct().ToArray()),
                    });
                    Ui.Notify("Playlist created");
                }
                catch (Exception error) { Ui.Notify(ItemMenu.Describe(error)); }
            }
            finally { open = false; }
        }
    }
}
