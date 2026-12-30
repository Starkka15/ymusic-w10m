// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// Song pictures: a cover kept on the phone per video id (so a downloaded song shows its picture offline, whatever
// its file format carries), and the fetch the lock screen uses, which falls back to the video's own thumbnail.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Streams;

namespace YMusic.W10M.Services
{
    public sealed class ArtCache
    {
        public static readonly ArtCache Instance = new ArtCache();

        private static readonly Windows.Web.Http.HttpClient client = new Windows.Web.Http.HttpClient();
        private static readonly Regex Sized = new Regex(@"=w\d+-h\d+", RegexOptions.Compiled);
        private readonly object gate = new object();
        private readonly Dictionary<string, Task<string>> running = new Dictionary<string, Task<string>>();
        private HashSet<string> have;

        private ArtCache() { }

        public static bool IsVideoId(string id)
        {
            if (id == null || id.Length != 11) return false;
            foreach (char c in id) if (!(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '-' || c == '_')) return false;
            return true;
        }

        /// <summary>The video's own thumbnail, which exists for every video.</summary>
        public static string Remote(string videoId) { return "https://i.ytimg.com/vi/" + videoId + "/hqdefault.jpg"; }

        /// <summary>A music cover link asked for at a size worth keeping; other links come back as they are.</summary>
        public static string Larger(string url)
        {
            if (string.IsNullOrEmpty(url) || url.IndexOf("googleusercontent.com", StringComparison.OrdinalIgnoreCase) < 0) return url;
            return Sized.Replace(url, "=w544-h544", 1);
        }

        // Video ids differ by letter case and file names here do not, so the name is a hash of the id.
        private static string Name(string videoId)
        {
            ulong hash = 14695981039346656037UL;
            foreach (char c in videoId) { hash ^= c; hash *= 1099511628211UL; }
            return "v-" + hash.ToString("x16") + ".jpg";
        }

        private void List()
        {
            lock (gate)
            {
                if (have != null) return;
                have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    string folder = Path.Combine(ApplicationData.Current.LocalFolder.Path, "art");
                    if (Directory.Exists(folder))
                        foreach (string file in Directory.EnumerateFiles(folder, "v-*.jpg")) have.Add(Path.GetFileName(file));
                }
                catch (Exception) { }
            }
        }

        /// <summary>The kept cover for this video as a link the pages can show, or null.</summary>
        public string Cached(string videoId)
        {
            if (!IsVideoId(videoId)) return null;
            List();
            string name = Name(videoId);
            lock (gate) return have.Contains(name) ? "ms-appdata:///local/art/" + name : null;
        }

        /// <summary>The first of these links that gives a picture, or null.</summary>
        public static async Task<byte[]> FetchAsync(params string[] urls)
        {
            foreach (string url in urls)
            {
                Uri uri;
                if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out uri) || !uri.Scheme.StartsWith("http")) continue;
                // More than one try: after the phone has slept, the first sends go to connections it has dropped.
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        var buffer = await client.GetBufferAsync(uri);
                        if (buffer.Length == 0) break;
                        byte[] bytes = new byte[buffer.Length];
                        DataReader.FromBuffer(buffer).ReadBytes(bytes);
                        return bytes;
                    }
                    catch (Exception error)
                    {
                        if (clock.ElapsedMilliseconds < 1500 && attempt < 3) { await Task.Delay(100).ConfigureAwait(false); continue; }
                        AppLog.Info("art", "no picture at " + url + ": 0x" + error.HResult.ToString("x8"));
                        break;
                    }
                }
            }
            return null;
        }

        /// <summary>Keeps a cover for this video (the given bytes, or fetched) and returns its link; null if none could be had.</summary>
        public Task<string> EnsureAsync(string videoId, string preferredUrl = null, byte[] bytes = null)
        {
            if (!IsVideoId(videoId)) return Task.FromResult<string>(null);
            string known = bytes == null ? Cached(videoId) : null;
            if (known != null) return Task.FromResult(known);
            lock (gate)
            {
                Task<string> task;
                if (running.TryGetValue(videoId, out task)) return task;
                task = SaveAsync(videoId, preferredUrl, bytes);
                running[videoId] = task;
                return task;
            }
        }

        private async Task<string> SaveAsync(string videoId, string preferredUrl, byte[] bytes)
        {
            await Task.Yield();
            try
            {
                if (bytes == null) bytes = await FetchAsync(Larger(preferredUrl), Remote(videoId)).ConfigureAwait(false);
                if (bytes == null) return null;
                List();
                string name = Name(videoId);
                var folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("art", CreationCollisionOption.OpenIfExists);
                var file = await folder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteBytesAsync(file, bytes);
                lock (gate) have.Add(name);
                return "ms-appdata:///local/art/" + name;
            }
            catch (Exception error) { AppLog.Warn("art", "cover for " + videoId + " not kept: " + error.Message); return null; }
            finally { lock (gate) running.Remove(videoId); }
        }

        /// <summary>The picture for the lock screen and volume flyout, loaded here so the system never has to fetch it.</summary>
        public static async Task<RandomAccessStreamReference> ReferenceAsync(string url, string videoId)
        {
            Uri uri;
            if (!string.IsNullOrEmpty(url) && Uri.TryCreate(url, UriKind.Absolute, out uri) && !uri.Scheme.StartsWith("http"))
                return RandomAccessStreamReference.CreateFromUri(uri);
            string kept = Instance.Cached(videoId);
            if (kept != null) return RandomAccessStreamReference.CreateFromUri(new Uri(kept));
            byte[] bytes = await FetchAsync(url, IsVideoId(videoId) ? Remote(videoId) : null).ConfigureAwait(false);
            if (bytes == null) return null;
            var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            return RandomAccessStreamReference.CreateFromStream(stream);
        }
    }
}
