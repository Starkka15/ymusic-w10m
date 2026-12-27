// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The download queue. As upstream without FFmpeg: the song's AAC stream, fetched with the SABR client
// under the player's own session, saved as it comes as an .m4a in the phone's Music folder.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.ApplicationModel.Core;
using Windows.Storage;
using Windows.UI.Core;
using YMusic.Core.Media;
using YMusic.W10M.Models;

namespace YMusic.W10M.Services
{
    public sealed class DownloadTask : INotifyPropertyChanged
    {
        public string Id { get; set; }
        public string Title { get; set; } = "";
        public string Artist { get; set; } = "";
        public string Thumb { get; set; }
        /// <summary>queued, preparing, downloading, completed, paused, failed.</summary>
        public string State { get; set; } = "queued";
        public long Bytes { get; set; }
        public long Total { get; set; }
        public string Path { get; set; }
        public string Error { get; set; } = "";

        public event PropertyChangedEventHandler PropertyChanged;

        public bool Done { get { return State == "completed"; } }
        public double Percent { get { return Done ? 100 : Total > 0 ? Math.Min(100.0, Bytes * 100.0 / Total) : 0; } }
        public Windows.UI.Xaml.Visibility BarVisibility { get { return State == "downloading" || State == "preparing" ? Windows.UI.Xaml.Visibility.Visible : Windows.UI.Xaml.Visibility.Collapsed; } }

        public string Line
        {
            get
            {
                switch (State)
                {
                    case "queued": return Artist + " · waiting";
                    case "preparing": return Artist + " · getting ready";
                    case "downloading": return Artist + " · " + Size(Bytes) + " of " + Size(Total);
                    case "completed": return Artist + (Total > 0 ? " · " + Size(Total) : "");
                    case "paused": return Artist + " · paused";
                    default: return string.IsNullOrEmpty(Error) ? "Failed" : Error;
                }
            }
        }

        private static string Size(long bytes) { return (bytes / 1048576.0).ToString("0.0") + " MB"; }

        public void Raise()
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(""));
        }

        public FeedItem ToItem()
        {
            return new FeedItem { Kind = "video", Id = Id, Title = Title, Subtitle = Artist, ChannelTitle = Artist, Thumb = Thumb, ThumbLarge = Thumb, Duration = "", LocalPath = Done ? Path : null };
        }

        public JObject ToJson()
        {
            return new JObject
            {
                ["id"] = Id, ["title"] = Title, ["artist"] = Artist, ["thumb"] = Thumb, ["state"] = State, ["bytes"] = Bytes, ["total"] = Total, ["path"] = Path, ["error"] = Error,
            };
        }

        public static DownloadTask From(JToken raw)
        {
            return new DownloadTask
            {
                Id = (string)raw["id"], Title = (string)raw["title"] ?? "", Artist = (string)raw["artist"] ?? "", Thumb = (string)raw["thumb"],
                State = (string)raw["state"] ?? "failed", Bytes = (long?)raw["bytes"] ?? 0, Total = (long?)raw["total"] ?? 0, Path = (string)raw["path"], Error = (string)raw["error"] ?? "",
            };
        }
    }

    public sealed class DownloadService
    {
        public static readonly DownloadService Instance = new DownloadService();
        private const string FolderName = "YMusic";

        private readonly JsonFile file = new JsonFile("downloads.json");
        private bool loaded, working;
        private CancellationTokenSource running;
        private DownloadTask runningTask;
        private DateTime lastResponseAt = DateTime.MinValue;

        /// <summary>Newest first. Touched on the UI thread only.</summary>
        public ObservableCollection<DownloadTask> Tasks { get; } = new ObservableCollection<DownloadTask>();

        private static CoreDispatcher Dispatcher { get { return CoreApplication.MainView.Dispatcher; } }

        private static Task OnUiAsync(Action action)
        {
            if (Dispatcher.HasThreadAccess) { action(); return Task.CompletedTask; }
            return Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => action()).AsTask();
        }

        /// <summary>Reads the saved list. Anything that was mid-download when the app closed comes back paused.</summary>
        public void Load()
        {
            if (loaded) return;
            loaded = true;
            foreach (var raw in file.Read() as JArray ?? new JArray())
            {
                var task = DownloadTask.From(raw);
                if (string.IsNullOrEmpty(task.Id)) continue;
                if (task.State == "downloading" || task.State == "preparing" || task.State == "queued") { task.State = "paused"; task.Bytes = 0; }
                Tasks.Add(task);
            }
        }

        private void Save()
        {
            var list = new JArray();
            foreach (var task in Tasks) list.Add(task.ToJson());
            file.Write(list);
        }

        /// <summary>The file of a finished download of this video, or null.</summary>
        public string PathFor(string videoId)
        {
            Load();
            foreach (var task in Tasks) if (task.Id == videoId && task.Done && !string.IsNullOrEmpty(task.Path)) return task.Path;
            return null;
        }

        public bool Has(string videoId)
        {
            Load();
            return Tasks.Any(task => task.Id == videoId && task.State != "failed");
        }

        /// <summary>Returns how many were added (songs already in the list are skipped).</summary>
        public int Enqueue(IEnumerable<FeedItem> items)
        {
            Load();
            int added = 0;
            foreach (var item in items)
            {
                if (item == null || !item.Playable || item.Live) continue;
                var old = Tasks.FirstOrDefault(task => task.Id == item.Id);
                if (old != null)
                {
                    if (old.State != "failed" && old.State != "paused") continue;
                    old.State = "queued";
                    old.Error = "";
                    old.Raise();
                    added++;
                    continue;
                }
                Tasks.Insert(0, new DownloadTask { Id = item.Id, Title = item.Title ?? "", Artist = item.Subtitle ?? item.ChannelTitle ?? "", Thumb = item.Thumb });
                added++;
            }
            if (added > 0) { Save(); Pump(); }
            return added;
        }

        public void Retry(DownloadTask task)
        {
            if (task.State == "completed" || task.State == "downloading" || task.State == "preparing") return;
            task.State = "queued";
            task.Error = "";
            task.Bytes = 0;
            task.Raise();
            Save();
            Pump();
        }

        public void ResumeAll()
        {
            foreach (var task in Tasks) if (task.State == "paused" || task.State == "failed") { task.State = "queued"; task.Error = ""; task.Raise(); }
            Save();
            Pump();
        }

        public void Pause(DownloadTask task)
        {
            if (task.State == "queued") { task.State = "paused"; task.Raise(); Save(); return; }
            if (ReferenceEquals(task, runningTask) && running != null) running.Cancel();
        }

        /// <summary>Takes it off the list; with <paramref name="deleteFile"/> the saved song goes too.</summary>
        public async Task RemoveAsync(DownloadTask task, bool deleteFile)
        {
            if (ReferenceEquals(task, runningTask) && running != null) running.Cancel();
            Tasks.Remove(task);
            Save();
            if (deleteFile && !string.IsNullOrEmpty(task.Path))
            {
                try { var saved = await StorageFile.GetFileFromPathAsync(task.Path); await saved.DeleteAsync(); }
                catch (Exception error) { AppLog.Warn("download", "file not deleted: " + error.Message); }
            }
        }

        private void Pump()
        {
            if (working) return;
            working = true;
            var ignored = WorkAsync();
        }

        private async Task WorkAsync()
        {
            try
            {
                while (true)
                {
                    var task = Tasks.LastOrDefault(each => each.State == "queued");      // oldest request first
                    if (task == null) return;
                    runningTask = task;
                    running = new CancellationTokenSource();
                    task.State = "preparing";
                    task.Bytes = 0;
                    task.Raise();
                    try
                    {
                        await Task.Run(() => DownloadAsync(task, running.Token));
                        task.State = "completed";
                        task.Error = "";
                        AppLog.Info("download", task.Id + " saved to " + task.Path);
                    }
                    catch (OperationCanceledException)
                    {
                        if (Tasks.Contains(task)) task.State = "paused";
                    }
                    catch (Exception error)
                    {
                        AppLog.Warn("download", task.Id + " failed: " + error);
                        task.State = "failed";
                        task.Error = Views.ItemMenu.Describe(error);
                    }
                    runningTask = null;
                    task.Raise();
                    Save();
                }
            }
            finally { working = false; }
        }

        private async Task DownloadAsync(DownloadTask task, CancellationToken cancel)
        {
            var host = EngineHost.Instance;
            var player = await host.PlayerAsync().ConfigureAwait(false);
            // Upstream spaces player-response fetches three seconds apart.
            var wait = lastResponseAt.AddSeconds(3) - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, cancel).ConfigureAwait(false);
            lastResponseAt = DateTime.UtcNow;
            var response = await player.JsonCommandAsync("player/playerResponse", new JObject { ["videoId"] = task.Id }, cancel).ConfigureAwait(false);
            var minted = await player.JsonCommandAsync("player/mintPo", new JObject { ["videoId"] = task.Id }, cancel).ConfigureAwait(false);
            string token = (string)minted["contentPoToken"];
            var spec = SabrSpec.From(task.Id, response, token);
            var audio = spec.PickAudio("mp4a", 2);
            if (audio == null) throw new IOException("This video has no AAC audio to save.");
            await OnUiAsync(() =>
            {
                if (!string.IsNullOrEmpty(spec.Title) && string.IsNullOrEmpty(task.Title)) task.Title = spec.Title;
                if (!string.IsNullOrEmpty(spec.Author)) task.Artist = spec.Author;
                task.State = "downloading";
                task.Total = audio.ContentLength;
                task.Raise();
            }).ConfigureAwait(false);

            var scratch = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync("downloads", CreationCollisionOption.OpenIfExists);
            string partPath = System.IO.Path.Combine(scratch.Path, task.Id + ".part");
            var lastShown = DateTime.MinValue;
            Action<long, long> progress = (done, total) =>
            {
                if (DateTime.UtcNow - lastShown < TimeSpan.FromMilliseconds(400)) return;
                lastShown = DateTime.UtcNow;
                var ignored = OnUiAsync(() => { task.Bytes = done; task.Raise(); });
            };
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using (var part = new FileStream(partPath, FileMode.Create, FileAccess.ReadWrite))
                        await new SabrSession(message => AppLog.Info("download", message)).DownloadAsync(host.Http, spec, audio, part, progress, cancel).ConfigureAwait(false);
                    break;
                }
                catch (SabrPoTokenInvalidException) when (attempt == 0)
                {
                    // One fresh token, as upstream.
                    AppLog.Warn("download", task.Id + ": token refused, minting another");
                    var again = await player.JsonCommandAsync("player/remintPo", new JObject { ["videoId"] = task.Id }, cancel).ConfigureAwait(false);
                    string fresh = (string)again["contentPoToken"];
                    if (string.IsNullOrEmpty(fresh)) throw;
                    spec.PoToken = SabrSpec.Base64(fresh);
                }
            }

            var music = await KnownFolders.MusicLibrary.CreateFolderAsync(FolderName, CreationCollisionOption.OpenIfExists);
            var done2 = await StorageFile.GetFileFromPathAsync(partPath);
            await done2.MoveAsync(music, FileName(task) + ".m4a", NameCollisionOption.GenerateUniqueName);
            try
            {
                var tags = await done2.Properties.GetMusicPropertiesAsync();
                tags.Title = task.Title;
                tags.Artist = task.Artist;
                await tags.SavePropertiesAsync();
            }
            catch (Exception error) { AppLog.Info("download", "tags not written: " + error.Message); }
            string saved = done2.Path;
            await OnUiAsync(() => { task.Path = saved; task.Bytes = task.Total; }).ConfigureAwait(false);
        }

        // Upstream's rule: the title with anything but letters, digits, space, - and _ turned to _, then -<video id>.
        private static string FileName(DownloadTask task)
        {
            var name = new StringBuilder();
            foreach (char c in task.Title ?? "")
                name.Append(char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_' ? c : '_');
            string stem = name.ToString().Trim();
            if (stem.Length > 80) stem = stem.Substring(0, 80).Trim();
            return (stem.Length > 0 ? stem + "-" : "") + task.Id;
        }
    }
}
