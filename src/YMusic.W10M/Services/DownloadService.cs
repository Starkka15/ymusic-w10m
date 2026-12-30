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
        /// <summary>m4a, mp3 or opus.</summary>
        public string Format { get; set; } = "m4a";
        /// <summary>best, medium or save.</summary>
        public string Quality { get; set; } = "best";
        /// <summary>The file name the user asked for (no extension); empty for the usual one.</summary>
        public string Name { get; set; } = "";

        public event PropertyChangedEventHandler PropertyChanged;

        public bool Done { get { return State == "completed"; } }
        public double Percent { get { return Done ? 100 : Total > 0 ? Math.Min(100.0, Bytes * 100.0 / Total) : 0; } }
        public Windows.UI.Xaml.Visibility BarVisibility { get { return State == "downloading" || State == "preparing" || State == "encoding" ? Windows.UI.Xaml.Visibility.Visible : Windows.UI.Xaml.Visibility.Collapsed; } }

        public string Line
        {
            get
            {
                switch (State)
                {
                    case "queued": return Artist + " · waiting";
                    case "preparing": return Artist + " · getting ready";
                    case "encoding": return Artist + " · making the MP3";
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
                ["format"] = Format, ["quality"] = Quality, ["name"] = Name,
            };
        }

        public static DownloadTask From(JToken raw)
        {
            return new DownloadTask
            {
                Id = (string)raw["id"], Title = (string)raw["title"] ?? "", Artist = (string)raw["artist"] ?? "", Thumb = (string)raw["thumb"],
                State = (string)raw["state"] ?? "failed", Bytes = (long?)raw["bytes"] ?? 0, Total = (long?)raw["total"] ?? 0, Path = (string)raw["path"], Error = (string)raw["error"] ?? "",
                Format = (string)raw["format"] ?? "m4a", Quality = (string)raw["quality"] ?? "best", Name = (string)raw["name"] ?? "",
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
                if (task.State == "downloading" || task.State == "preparing" || task.State == "encoding" || task.State == "queued") { task.State = "paused"; task.Bytes = 0; }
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

        /// <summary>The video a finished download at this path came from, or null.</summary>
        public string IdForPath(string path)
        {
            Load();
            foreach (var task in Tasks.ToList()) if (task.Done && string.Equals(task.Path, path, StringComparison.OrdinalIgnoreCase)) return task.Id;
            return null;
        }

        public bool Has(string videoId)
        {
            Load();
            return Tasks.Any(task => task.Id == videoId && task.State != "failed");
        }

        /// <summary>Returns how many were added (songs already in the list are skipped).</summary>
        public int Enqueue(IEnumerable<FeedItem> items, string format = null, string quality = null, string name = null)
        {
            Load();
            int added = 0;
            format = format ?? AppSettings.Instance.DownloadFormat;
            quality = quality ?? AppSettings.Instance.DownloadQuality;
            foreach (var item in items)
            {
                if (item == null || !item.Playable || item.Live || item.LocalOnly) continue;
                var old = Tasks.FirstOrDefault(task => task.Id == item.Id);
                if (old != null)
                {
                    if (old.State != "failed" && old.State != "paused") continue;
                    old.State = "queued";
                    old.Error = "";
                    old.Format = format;
                    old.Quality = quality;
                    if (!string.IsNullOrEmpty(name)) old.Name = name;
                    old.Raise();
                    added++;
                    continue;
                }
                Tasks.Insert(0, new DownloadTask { Id = item.Id, Title = item.Title ?? "", Artist = item.Subtitle ?? item.ChannelTitle ?? "", Thumb = item.Thumb, Format = format, Quality = quality, Name = name ?? "" });
                added++;
            }
            if (added > 0) { Save(); Pump(); }
            return added;
        }

        public void Retry(DownloadTask task)
        {
            if (task.State == "completed" || task.State == "downloading" || task.State == "preparing" || task.State == "encoding") return;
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
            // An MP3 is encoded from the best source; an M4A is saved as YouTube made it, at the size asked for.
            bool mp3 = task.Format == "mp3";
            bool opus = task.Format == "opus";
            var audio = spec.PickAudio(opus ? "opus" : "mp4a", mp3 || task.Quality == "best" ? 2 : task.Quality == "medium" ? 1 : 0);
            if (audio == null && opus) throw new IOException("This video has no Opus audio; try M4A.");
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
                var session = new SabrSession(message => AppLog.Info("download", message));
                string cursorPath = partPath + ".cursor";
                try
                {
                    using (var part = new FileStream(partPath, FileMode.OpenOrCreate, FileAccess.ReadWrite))
                    {
                        // A paused or interrupted download carries on from its last whole segment.
                        string kept = File.Exists(cursorPath) ? File.ReadAllText(cursorPath) : null;
                        if (part.Length > 0 && session.RestoreCursor(kept, audio, part)) AppLog.Info("download", task.Id + ": resuming at " + part.Length + " of " + audio.ContentLength + " bytes");
                        else part.SetLength(0);
                        var cursorSaved = DateTime.UtcNow;
                        Action<long, long> tracked = (done, total) =>
                        {
                            progress(done, total);
                            if (DateTime.UtcNow - cursorSaved < TimeSpan.FromSeconds(3)) return;
                            cursorSaved = DateTime.UtcNow;
                            SaveCursor(session, cursorPath);
                        };
                        try { await session.DownloadAsync(host.Http, spec, audio, part, tracked, cancel).ConfigureAwait(false); }
                        catch (Exception) { part.Flush(); SaveCursor(session, cursorPath); throw; }
                    }
                    try { File.Delete(cursorPath); } catch (Exception) { }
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
            // The cover is kept by the app as well as in the tag: M4A and Opus files here carry none of their own.
            byte[] cover = await CoverAsync(task).ConfigureAwait(false);
            if (cover != null) await ArtCache.Instance.EnsureAsync(task.Id, null, cover).ConfigureAwait(false);
            else AppLog.Warn("download", task.Id + ": no cover found");
            if (opus)
            {
                // YouTube's Opus comes in WebM; it is saved as Ogg Opus, as upstream does.
                var target = await music.CreateFileAsync(FileName(task) + ".opus", CreationCollisionOption.GenerateUniqueName);
                try
                {
                    await Task.Run(() =>
                    {
                        using (var input = new FileStream(partPath, FileMode.Open, FileAccess.Read))
                        using (var output = new FileStream(target.Path, FileMode.Create, FileAccess.ReadWrite))
                            OggOpus.FromWebm(input, output, task.Title, task.Artist, task.Id);
                    }, cancel).ConfigureAwait(false);
                }
                catch (Exception) { try { await target.DeleteAsync(); } catch (Exception) { } throw; }
                finally { try { await done2.DeleteAsync(); } catch (Exception) { } }
                string made = target.Path;
                await OnUiAsync(() => { task.Path = made; task.Bytes = task.Total; }).ConfigureAwait(false);
                var listed = LibraryService.Instance.AddFileAsync(made, task.Id);
                return;
            }
            if (mp3)
            {
                await OnUiAsync(() => { task.State = "encoding"; task.Raise(); }).ConfigureAwait(false);
                var encodeShown = DateTime.MinValue;
                Action<double> encodeProgress = fraction =>
                {
                    if (DateTime.UtcNow - encodeShown < TimeSpan.FromMilliseconds(500)) return;
                    encodeShown = DateTime.UtcNow;
                    var shown = OnUiAsync(() => { task.Bytes = (long)(task.Total * fraction); task.Raise(); });
                };
                // The decoder goes by the file's extension.
                await done2.RenameAsync(task.Id + ".m4a", NameCollisionOption.ReplaceExisting);
                var target = await music.CreateFileAsync(FileName(task) + ".mp3", CreationCollisionOption.GenerateUniqueName);
                try
                {
                    await Mp3Writer.EncodeAsync(done2, target.Path, task.Quality, task.Title, task.Artist, task.Id, cover, encodeProgress, cancel).ConfigureAwait(false);
                }
                catch (Exception) { try { await target.DeleteAsync(); } catch (Exception) { } throw; }
                finally { try { await done2.DeleteAsync(); } catch (Exception) { } }
                string made = target.Path;
                await OnUiAsync(() => { task.Path = made; task.Bytes = task.Total; }).ConfigureAwait(false);
                var listed = LibraryService.Instance.AddFileAsync(made, task.Id);
                return;
            }
            await done2.MoveAsync(music, FileName(task) + ".m4a", NameCollisionOption.GenerateUniqueName);
            try
            {
                var tags = await done2.Properties.GetMusicPropertiesAsync();
                tags.Title = task.Title;
                tags.Artist = task.Artist;
                // Upstream keeps the video id in the composer tag; the library scan reads it back from there.
                tags.Composers.Clear();
                tags.Composers.Add(task.Id);
                await tags.SavePropertiesAsync();
            }
            catch (Exception error) { AppLog.Info("download", "tags not written: " + error.Message); }
            string saved = done2.Path;
            await OnUiAsync(() => { task.Path = saved; task.Bytes = task.Total; }).ConfigureAwait(false);
            var indexed = LibraryService.Instance.AddFileAsync(saved, task.Id);
        }

        private static void SaveCursor(SabrSession session, string path)
        {
            try
            {
                string cursor = session.SaveCursor();
                if (cursor != null) File.WriteAllText(path, cursor);
            }
            catch (Exception) { }
        }

        /// <summary>The video's cover picture for the file's tag, or null.</summary>
        private static Task<byte[]> CoverAsync(DownloadTask task)
        {
            // The song's own cover first (square for music), then the video's thumbnail, which always exists.
            return ArtCache.FetchAsync(ArtCache.Larger(task.Thumb), ArtCache.Remote(task.Id));
        }

        // Upstream's rule: the title with anything but letters, digits, space, - and _ turned to _, then -<video id>.
        private static string FileName(DownloadTask task)
        {
            if (!string.IsNullOrWhiteSpace(task.Name))
            {
                var custom = new StringBuilder();
                foreach (char c in task.Name.Trim()) custom.Append(System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c);
                string given = custom.ToString().Trim().TrimEnd('.');
                if (given.Length > 0) return given.Length > 120 ? given.Substring(0, 120).Trim() : given;
            }
            var name = new StringBuilder();
            foreach (char c in task.Title ?? "")
                name.Append(char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_' ? c : '_');
            string stem = name.ToString().Trim();
            if (stem.Length > 80) stem = stem.Substring(0, 80).Trim();
            return (stem.Length > 0 ? stem + "-" : "") + task.Id;
        }
    }
}
