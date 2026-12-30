// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The local library: the phone's music, indexed once and kept in library.json, plus local playlists.
// Follows upstream's media-store + media-scanner: songs keyed by a content code (the YouTube id, or
// "@size:seconds"), so a playlist survives moves, renames and rescans; folders can be excluded.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Storage.FileProperties;
using Windows.Storage.Search;
using YMusic.W10M.Models;

namespace YMusic.W10M.Services
{
    public sealed class LocalTrack
    {
        public string Path, Title, Artist, Album, Genre, VideoId;
        public int TrackNumber, Year;
        public long DurationMs, Size, Modified, Added;

        public string Folder { get { return System.IO.Path.GetDirectoryName(Path) ?? ""; } }
        /// <summary>Upstream's playlistCode: the YouTube id if the file carries one, else size and length.</summary>
        public string Code { get { return !string.IsNullOrEmpty(VideoId) ? VideoId : "@" + Size + ":" + (DurationMs / 1000); } }
        public string ArtistOrUnknown { get { return string.IsNullOrEmpty(Artist) ? "Unknown artist" : Artist; } }
        public string AlbumOrUnknown { get { return string.IsNullOrEmpty(Album) ? "Unknown album" : Album; } }
        public string GenreOrUnknown { get { return string.IsNullOrEmpty(Genre) ? "Unknown genre" : Genre; } }
        public string AlbumKey { get { return (AlbumOrUnknown + "\n" + ArtistOrUnknown).ToLowerInvariant(); } }
        public long DateAdded { get { return Modified > 0 ? Modified : Added; } }

        public JObject ToJson()
        {
            return new JObject
            {
                ["p"] = Path, ["t"] = Title, ["ar"] = Artist, ["al"] = Album, ["g"] = Genre, ["v"] = VideoId,
                ["n"] = TrackNumber, ["y"] = Year, ["d"] = DurationMs, ["s"] = Size, ["m"] = Modified, ["c"] = Added,
            };
        }

        public static LocalTrack From(JToken raw)
        {
            return new LocalTrack
            {
                Path = (string)raw["p"], Title = (string)raw["t"] ?? "", Artist = (string)raw["ar"], Album = (string)raw["al"], Genre = (string)raw["g"],
                VideoId = (string)raw["v"], TrackNumber = (int?)raw["n"] ?? 0, Year = (int?)raw["y"] ?? 0, DurationMs = (long?)raw["d"] ?? 0,
                Size = (long?)raw["s"] ?? 0, Modified = (long?)raw["m"] ?? 0, Added = (long?)raw["c"] ?? 0,
            };
        }
    }

    public sealed class LocalPlaylist
    {
        public string Id, Name;
        public long Created;
        public List<string> Codes = new List<string>();

        public JObject ToJson() { return new JObject { ["id"] = Id, ["name"] = Name, ["created"] = Created, ["codes"] = new JArray(Codes) }; }

        public static LocalPlaylist From(JToken raw)
        {
            var list = new LocalPlaylist { Id = (string)raw["id"] ?? Guid.NewGuid().ToString("N"), Name = (string)raw["name"] ?? "Playlist", Created = (long?)raw["created"] ?? 0 };
            foreach (var code in raw["codes"] as JArray ?? new JArray()) { string text = (string)code; if (!string.IsNullOrEmpty(text) && !list.Codes.Contains(text)) list.Codes.Add(text); }
            return list;
        }
    }

    public sealed class LibraryFolder
    {
        public string Path, Token;
        public bool Excluded;
        public string Name { get { string name = System.IO.Path.GetFileName(Path.TrimEnd('\\')); return string.IsNullOrEmpty(name) ? Path : name; } }
    }

    public sealed class LibraryService
    {
        public static readonly LibraryService Instance = new LibraryService();

        private static readonly string[] Extensions = { ".mp3", ".m4a", ".aac", ".flac", ".wav", ".wma", ".ogg", ".opus", ".mka", ".webm", ".mp4", ".3gp", ".amr" };
        private static readonly Regex IdInName = new Regex(@"\s*\[([a-zA-Z0-9\-_]{11})]\s*([-_()\[\]\d]+)?\s*(\.\w+)?$");
        private static readonly Regex OwnDownload = new Regex(@"-([a-zA-Z0-9\-_]{11})(?: \(\d+\))?\.\w+$");
        private static readonly Regex IdInComposer = new Regex(@"^([a-zA-Z0-9\-_]{11})(\||$)");

        private readonly JsonFile indexFile = new JsonFile("library.json");
        private readonly JsonFile playlistFile = new JsonFile("local-playlists.json");
        private readonly object gate = new object();
        private List<LocalTrack> tracks = new List<LocalTrack>();
        private Dictionary<string, LocalTrack> byCode = new Dictionary<string, LocalTrack>();
        private readonly List<string> excluded = new List<string>();
        private readonly List<LibraryFolder> extraFolders = new List<LibraryFolder>();
        private readonly Dictionary<string, bool> art = new Dictionary<string, bool>();
        private readonly List<LocalPlaylist> playlists = new List<LocalPlaylist>();
        private bool loaded, artRunning, artAgain;

        /// <summary>Raised (on any thread) when songs, folders or playlists changed.</summary>
        public event Action Changed;
        public bool Scanning { get; private set; }
        public int ScanCount { get; private set; }
        public bool EverScanned { get; private set; }

        private void Raise() { var handler = Changed; if (handler != null) handler(); }
        private static long Now { get { return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); } }

        // ---- storage ----

        public void Load()
        {
            lock (gate)
            {
                if (loaded) return;
                loaded = true;
                var index = indexFile.Read() as JObject;
                if (index != null)
                {
                    EverScanned = true;
                    foreach (var raw in index["tracks"] as JArray ?? new JArray()) { var track = LocalTrack.From(raw); if (!string.IsNullOrEmpty(track.Path)) tracks.Add(track); }
                    foreach (var path in index["excluded"] as JArray ?? new JArray()) excluded.Add((string)path);
                    foreach (var raw in index["folders"] as JArray ?? new JArray()) extraFolders.Add(new LibraryFolder { Path = (string)raw["path"], Token = (string)raw["token"] });
                    // "No cover" answers from before the cover pass tried harder are asked again.
                    bool current = (int?)index["artv"] == ArtVersion;
                    foreach (var pair in index["art"] as JObject ?? new JObject()) { bool has = (bool?)pair.Value ?? false; if (has || current) art[pair.Key] = has; }
                }
                foreach (var raw in playlistFile.Read() as JArray ?? new JArray()) playlists.Add(LocalPlaylist.From(raw));
                Reindex();
            }
        }

        private void Reindex()
        {
            var map = new Dictionary<string, LocalTrack>();
            foreach (var track in tracks) if (!map.ContainsKey(track.Code)) map[track.Code] = track;
            byCode = map;
        }

        private void SaveIndex()
        {
            var index = new JObject();
            var list = new JArray();
            foreach (var track in tracks) list.Add(track.ToJson());
            index["tracks"] = list;
            index["excluded"] = new JArray(excluded);
            var folders = new JArray();
            foreach (var folder in extraFolders) folders.Add(new JObject { ["path"] = folder.Path, ["token"] = folder.Token });
            index["folders"] = folders;
            var pictures = new JObject();
            foreach (var pair in art) pictures[pair.Key] = pair.Value;
            index["art"] = pictures;
            index["artv"] = ArtVersion;
            indexFile.Write(index);
        }

        private void SavePlaylists()
        {
            var list = new JArray();
            foreach (var playlist in playlists) list.Add(playlist.ToJson());
            playlistFile.Write(list);
        }

        // ---- queries ----

        public List<LocalTrack> Tracks() { Load(); lock (gate) return tracks.ToList(); }
        public int Count { get { Load(); lock (gate) return tracks.Count; } }
        public LocalTrack Find(string code) { Load(); lock (gate) { LocalTrack track; return code != null && byCode.TryGetValue(code, out track) ? track : null; } }
        public LocalTrack FindByPath(string path) { Load(); lock (gate) return tracks.FirstOrDefault(track => string.Equals(track.Path, path, StringComparison.OrdinalIgnoreCase)); }

        public bool IsExcluded(string folder)
        {
            lock (gate) return excluded.Any(root => Under(folder, root));
        }

        private static bool Under(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
            root = root.TrimEnd('\\');
            return path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The library's top folders: Music on the phone and card, and the ones the user added.</summary>
        public async Task<List<LibraryFolder>> RootsAsync()
        {
            Load();
            var roots = new List<LibraryFolder>();
            try
            {
                var library = await StorageLibrary.GetLibraryAsync(KnownLibraryId.Music);
                foreach (var folder in library.Folders) roots.Add(new LibraryFolder { Path = folder.Path });
            }
            catch (Exception error) { AppLog.Warn("library", "music library unavailable: " + error.Message); }
            lock (gate) foreach (var folder in extraFolders) if (!roots.Any(root => root.Path.Equals(folder.Path, StringComparison.OrdinalIgnoreCase))) roots.Add(folder);
            foreach (var root in roots) root.Excluded = IsExcluded(root.Path);
            return roots;
        }

        public bool IsExtraFolder(string path) { lock (gate) return extraFolders.Any(folder => folder.Path.Equals(path, StringComparison.OrdinalIgnoreCase)); }

        /// <summary>Subfolders (that hold songs somewhere below, or are excluded) and the songs directly in a folder.</summary>
        public void Children(string folder, out List<LibraryFolder> folders, out List<LocalTrack> songs)
        {
            Load();
            folder = folder.TrimEnd('\\');
            var names = new SortedDictionary<string, LibraryFolder>(StringComparer.OrdinalIgnoreCase);
            songs = new List<LocalTrack>();
            lock (gate)
            {
                foreach (var track in tracks)
                {
                    string parent = track.Folder;
                    if (parent.Equals(folder, StringComparison.OrdinalIgnoreCase)) { songs.Add(track); continue; }
                    if (!parent.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                    string rest = parent.Substring(folder.Length + 1);
                    int cut = rest.IndexOf('\\');
                    string child = folder + "\\" + (cut < 0 ? rest : rest.Substring(0, cut));
                    if (!names.ContainsKey(child)) names[child] = new LibraryFolder { Path = child };
                }
                foreach (var root in excluded)
                {
                    string parent = System.IO.Path.GetDirectoryName(root.TrimEnd('\\')) ?? "";
                    if (parent.Equals(folder, StringComparison.OrdinalIgnoreCase) && !names.ContainsKey(root)) names[root] = new LibraryFolder { Path = root, Excluded = true };
                }
            }
            folders = names.Values.ToList();
        }

        public List<LocalTrack> Under(string folder) { Load(); lock (gate) return tracks.Where(track => Under(track.Folder, folder)).ToList(); }

        // ---- scanning ----

        public async Task ScanAsync()
        {
            Load();
            if (Scanning) return;
            Scanning = true;
            ScanCount = 0;
            Raise();
            try
            {
                var known = new Dictionary<string, LocalTrack>(StringComparer.OrdinalIgnoreCase);
                lock (gate) foreach (var track in tracks) known[track.Path] = track;
                var found = new List<LocalTrack>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var roots = new List<StorageFolder>();
                try { var library = await StorageLibrary.GetLibraryAsync(KnownLibraryId.Music); roots.AddRange(library.Folders); }
                catch (Exception error) { AppLog.Warn("library", "music library unavailable: " + error.Message); }
                List<LibraryFolder> extras;
                lock (gate) extras = extraFolders.ToList();
                foreach (var extra in extras)
                {
                    try { roots.Add(await StorageApplicationPermissions.FutureAccessList.GetFolderAsync(extra.Token)); }
                    catch (Exception error) { AppLog.Warn("library", "folder " + extra.Path + " unavailable: " + error.Message); }
                }
                foreach (var root in roots) await ScanRootAsync(root, known, found, seen);
                lock (gate)
                {
                    tracks = found.OrderBy(track => track.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
                    Reindex();
                    EverScanned = true;
                    SaveIndex();
                }
                AppLog.Info("library", "scan done: " + found.Count + " songs in " + roots.Count + " folders");
            }
            catch (Exception error) { AppLog.Warn("library", "scan failed: " + error); }
            finally { Scanning = false; Raise(); }
            var pictures = FillArtAsync();
        }

        private async Task ScanRootAsync(StorageFolder root, Dictionary<string, LocalTrack> known, List<LocalTrack> found, HashSet<string> seen)
        {
            var options = new QueryOptions(CommonFileQuery.DefaultQuery, Extensions) { FolderDepth = FolderDepth.Deep, IndexerOption = IndexerOption.UseIndexerWhenAvailable };
            options.SetPropertyPrefetch(PropertyPrefetchOptions.MusicProperties | PropertyPrefetchOptions.BasicProperties, new[] { "System.Music.Composer" });
            var query = root.CreateFileQueryWithOptions(options);
            const uint Page = 100;
            for (uint start = 0; ; start += Page)
            {
                var files = await query.GetFilesAsync(start, Page);
                if (files.Count == 0) break;
                foreach (var file in files)
                {
                    if (!seen.Add(file.Path)) continue;
                    if (IsExcluded(System.IO.Path.GetDirectoryName(file.Path))) continue;
                    try
                    {
                        var basic = await file.GetBasicPropertiesAsync();
                        long size = (long)basic.Size, modified = basic.DateModified.ToUnixTimeMilliseconds();
                        LocalTrack old;
                        // Unchanged size and time: the file was not touched, keep what is known.
                        if (known.TryGetValue(file.Path, out old) && old.Size == size && old.Modified == modified) { found.Add(old); }
                        else
                        {
                            var track = await ReadAsync(file, size, modified);
                            if (track == null) continue;
                            track.Added = old != null ? old.Added : Now;
                            found.Add(track);
                        }
                        ScanCount = found.Count;
                    }
                    catch (Exception error) { AppLog.Warn("library", file.Path + " skipped: " + error.Message); }
                }
                Raise();
                if (files.Count < Page) break;
            }
        }

        private static async Task<LocalTrack> ReadAsync(StorageFile file, long size, long modified)
        {
            var music = await file.Properties.GetMusicPropertiesAsync();
            // A video file with no sound track length is not a song.
            string extension = (file.FileType ?? "").ToLowerInvariant();
            if ((extension == ".mp4" || extension == ".webm" || extension == ".3gp") && music.Duration == TimeSpan.Zero) return null;
            string videoId = null;
            try
            {
                var extra = await file.Properties.RetrievePropertiesAsync(new[] { "System.Music.Composer" });
                object value;
                if (extra.TryGetValue("System.Music.Composer", out value))
                {
                    var composers = value as string[];
                    string composer = composers != null && composers.Length > 0 ? composers[0] : value as string;
                    if (!string.IsNullOrEmpty(composer)) { var match = IdInComposer.Match(composer); if (match.Success) videoId = match.Groups[1].Value; }
                }
            }
            catch (Exception) { }
            if (videoId == null) { var match = IdInName.Match(file.Name); if (match.Success) videoId = match.Groups[1].Value; }
            if (videoId == null) videoId = DownloadService.Instance.IdForPath(file.Path);
            // Our own downloads end in -<video id>.
            if (videoId == null && string.Equals(System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(file.Path)), "YMusic", StringComparison.OrdinalIgnoreCase))
            {
                var match = OwnDownload.Match(file.Name);
                if (match.Success) videoId = match.Groups[1].Value;
            }
            string title = string.IsNullOrWhiteSpace(music.Title) ? System.IO.Path.GetFileNameWithoutExtension(file.Name) : music.Title.Trim();
            string artist = !string.IsNullOrWhiteSpace(music.Artist) ? music.Artist.Trim() : !string.IsNullOrWhiteSpace(music.AlbumArtist) ? music.AlbumArtist.Trim() : null;
            return new LocalTrack
            {
                Path = file.Path, Title = title, Artist = artist,
                Album = string.IsNullOrWhiteSpace(music.Album) ? null : music.Album.Trim(),
                Genre = music.Genre != null && music.Genre.Count > 0 && !string.IsNullOrWhiteSpace(music.Genre[0]) ? music.Genre[0].Trim() : null,
                TrackNumber = (int)music.TrackNumber, Year = (int)music.Year, DurationMs = (long)music.Duration.TotalMilliseconds,
                Size = size, Modified = modified, VideoId = videoId,
            };
        }

        /// <summary>Adds one file right away (a download that just finished).</summary>
        public async Task AddFileAsync(string path, string videoId = null)
        {
            Load();
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(path);
                var basic = await file.GetBasicPropertiesAsync();
                var track = await ReadAsync(file, (long)basic.Size, basic.DateModified.ToUnixTimeMilliseconds());
                if (track == null) return;
                if (!string.IsNullOrEmpty(videoId)) track.VideoId = videoId;
                track.Added = Now;
                lock (gate)
                {
                    tracks.RemoveAll(other => other.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
                    tracks.Add(track);
                    tracks = tracks.OrderBy(other => other.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
                    Reindex();
                    SaveIndex();
                }
                Raise();
                var pictures = FillArtAsync();
            }
            catch (Exception error) { AppLog.Warn("library", path + " not added: " + error.Message); }
        }

        // ---- album art ----

        private static string ArtName(string albumKey)
        {
            // A stable name without hashing APIs: FNV-1a over the key.
            ulong hash = 14695981039346656037UL;
            foreach (char c in albumKey) { hash ^= c; hash *= 1099511628211UL; }
            return hash.ToString("x16") + ".jpg";
        }

        /// <summary>The album's cover as a link the list templates can show, or null if the files carry none.</summary>
        public string ArtFor(LocalTrack track)
        {
            if (track == null) return null;
            string key = ArtKey(track);
            bool has;
            lock (gate) if (art.TryGetValue(key, out has) && has) return "ms-appdata:///local/art/" + ArtName(key);
            return ArtCache.Instance.Cached(track.VideoId);
        }

        private const int ArtVersion = 2;

        // Songs with no album tag are not one album: each keeps its own picture.
        private static string ArtKey(LocalTrack track)
        {
            return string.IsNullOrEmpty(track.Album) ? "file\n" + track.Path.ToLowerInvariant() : track.AlbumKey;
        }

        private static async Task<byte[]> EmbeddedArtAsync(string path)
        {
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(path);
                using (var thumb = await file.GetThumbnailAsync(ThumbnailMode.MusicView, 400, ThumbnailOptions.ResizeThumbnail))
                {
                    if (thumb == null || thumb.Type != ThumbnailType.Image || thumb.Size == 0) return null;
                    var bytes = new byte[thumb.Size];
                    using (var input = thumb.AsStreamForRead())
                    {
                        int read = 0;
                        while (read < bytes.Length) { int n = await input.ReadAsync(bytes, read, bytes.Length - read); if (n <= 0) break; read += n; }
                    }
                    return bytes;
                }
            }
            catch (Exception) { return null; }
        }

        private async Task FillArtAsync()
        {
            if (artRunning) { artAgain = true; return; }
            artRunning = true;
            try
            {
                // Up to three files per album are asked for a cover: the first one is not always the tagged one.
                List<KeyValuePair<string, List<LocalTrack>>> groups;
                lock (gate) groups = tracks.GroupBy(ArtKey).Where(group => !art.ContainsKey(group.Key))
                    .Select(group => new KeyValuePair<string, List<LocalTrack>>(group.Key, group.Take(3).ToList())).ToList();
                if (groups.Count == 0) return;
                var folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("art", CreationCollisionOption.OpenIfExists);
                int done = 0;
                foreach (var group in groups)
                {
                    bool has = false;
                    try
                    {
                        foreach (var track in group.Value)
                        {
                            // A download keeps its cover with the app; nothing more to find out.
                            if (ArtCache.Instance.Cached(track.VideoId) != null && string.IsNullOrEmpty(track.Album)) break;
                            byte[] bytes = await EmbeddedArtAsync(track.Path);
                            if (bytes == null) continue;
                            var target = await folder.CreateFileAsync(ArtName(group.Key), CreationCollisionOption.ReplaceExisting);
                            await FileIO.WriteBytesAsync(target, bytes);
                            has = true;
                            break;
                        }
                        // A song from YouTube with no cover in its file gets the video's picture, kept for offline.
                        if (!has) foreach (var track in group.Value) if (ArtCache.IsVideoId(track.VideoId)) await ArtCache.Instance.EnsureAsync(track.VideoId);
                    }
                    catch (Exception) { }
                    lock (gate) art[group.Key] = has;
                    if (++done % 20 == 0) { lock (gate) SaveIndex(); Raise(); }
                }
                lock (gate) SaveIndex();
                Raise();
            }
            catch (Exception error) { AppLog.Warn("library", "cover pass failed: " + error.Message); }
            finally
            {
                artRunning = false;
                if (artAgain) { artAgain = false; var again = FillArtAsync(); }
            }
        }

        // ---- queue items ----

        public FeedItem ToItem(LocalTrack track)
        {
            string picture = ArtFor(track);
            if (picture == null && !string.IsNullOrEmpty(track.VideoId)) picture = "https://i.ytimg.com/vi/" + track.VideoId + "/mqdefault.jpg";
            return new FeedItem
            {
                Kind = "video", Id = track.Code, Title = track.Title, Subtitle = track.ArtistOrUnknown, Album = track.Album,
                Thumb = picture, ThumbLarge = picture, DurationMs = track.DurationMs, Duration = Clock(track.DurationMs), LocalPath = track.Path,
            };
        }

        public List<FeedItem> ToItems(IEnumerable<LocalTrack> list) { return list.Select(ToItem).ToList(); }

        public static string Clock(long milliseconds)
        {
            if (milliseconds <= 0) return "";
            long seconds = milliseconds / 1000;
            return seconds >= 3600 ? string.Format("{0}:{1:00}:{2:00}", seconds / 3600, seconds / 60 % 60, seconds % 60) : string.Format("{0}:{1:00}", seconds / 60, seconds % 60);
        }

        // ---- folders ----

        public async Task<bool> AddFolderAsync(StorageFolder folder)
        {
            Load();
            if (folder == null) return false;
            lock (gate)
            {
                if (extraFolders.Any(other => other.Path.Equals(folder.Path, StringComparison.OrdinalIgnoreCase))) return false;
                string token = StorageApplicationPermissions.FutureAccessList.Add(folder);
                extraFolders.Add(new LibraryFolder { Path = folder.Path, Token = token });
                SaveIndex();
            }
            await ScanAsync();
            return true;
        }

        public void RemoveFolder(string path)
        {
            lock (gate)
            {
                var folder = extraFolders.FirstOrDefault(other => other.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (folder == null) return;
                try { StorageApplicationPermissions.FutureAccessList.Remove(folder.Token); } catch (Exception) { }
                extraFolders.Remove(folder);
                tracks.RemoveAll(track => Under(track.Folder, path));
                Reindex();
                SaveIndex();
            }
            Raise();
        }

        /// <summary>Hides a folder's songs; rescans skip it until it is included again.</summary>
        public void SetExcluded(string path, bool exclude)
        {
            Load();
            lock (gate)
            {
                excluded.RemoveAll(root => root.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (exclude)
                {
                    excluded.Add(path);
                    tracks.RemoveAll(track => Under(track.Folder, path));
                    Reindex();
                }
                SaveIndex();
            }
            Raise();
            if (!exclude) { var scan = ScanAsync(); }
        }

        /// <summary>Deletes the files from the phone. Returns how many went.</summary>
        public async Task<int> DeleteFromDiskAsync(IEnumerable<LocalTrack> list)
        {
            int removed = 0;
            foreach (var track in list.ToList())
            {
                try
                {
                    var file = await StorageFile.GetFileFromPathAsync(track.Path);
                    await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
                }
                catch (FileNotFoundException) { }
                catch (Exception error) { AppLog.Warn("library", track.Path + " not deleted: " + error.Message); continue; }
                lock (gate) tracks.Remove(track);
                removed++;
            }
            lock (gate) { Reindex(); SaveIndex(); }
            Raise();
            return removed;
        }

        // ---- playlists ----

        public List<LocalPlaylist> Playlists() { Load(); lock (gate) return playlists.ToList(); }
        public LocalPlaylist Playlist(string id) { Load(); lock (gate) return playlists.FirstOrDefault(list => list.Id == id); }
        public bool NameTaken(string name, string exceptId = null) { lock (gate) return playlists.Any(list => list.Id != exceptId && string.Equals(list.Name, name, StringComparison.CurrentCultureIgnoreCase)); }

        public LocalPlaylist CreatePlaylist(string name)
        {
            Load();
            var playlist = new LocalPlaylist { Id = Guid.NewGuid().ToString("N"), Name = name.Trim(), Created = Now };
            lock (gate) { playlists.Add(playlist); SavePlaylists(); }
            Raise();
            return playlist;
        }

        public void RenamePlaylist(string id, string name)
        {
            lock (gate) { var playlist = playlists.FirstOrDefault(list => list.Id == id); if (playlist == null) return; playlist.Name = name.Trim(); SavePlaylists(); }
            Raise();
        }

        public void DeletePlaylist(string id)
        {
            lock (gate) { playlists.RemoveAll(list => list.Id == id); SavePlaylists(); }
            Raise();
        }

        /// <summary>Appends songs by code; ones already in the playlist are skipped. Returns how many were added.</summary>
        public int AddToPlaylist(string id, IEnumerable<string> codes)
        {
            int added = 0;
            lock (gate)
            {
                var playlist = playlists.FirstOrDefault(list => list.Id == id);
                if (playlist == null) return 0;
                foreach (string code in codes) if (!string.IsNullOrEmpty(code) && !playlist.Codes.Contains(code)) { playlist.Codes.Add(code); added++; }
                SavePlaylists();
            }
            Raise();
            return added;
        }

        public void RemoveFromPlaylist(string id, IEnumerable<string> codes)
        {
            var gone = new HashSet<string>(codes);
            lock (gate) { var playlist = playlists.FirstOrDefault(list => list.Id == id); if (playlist == null) return; playlist.Codes.RemoveAll(gone.Contains); SavePlaylists(); }
            Raise();
        }

        /// <summary>Sets a new order for the songs that are on the phone; codes with no file keep their place at the end.</summary>
        public void ReorderPlaylist(string id, IList<string> ordered)
        {
            lock (gate)
            {
                var playlist = playlists.FirstOrDefault(list => list.Id == id);
                if (playlist == null) return;
                var rest = playlist.Codes.Where(code => !ordered.Contains(code)).ToList();
                playlist.Codes = ordered.Concat(rest).ToList();
                SavePlaylists();
            }
            Raise();
        }

        /// <summary>The playlist's songs that are on the phone, in order.</summary>
        public List<LocalTrack> PlaylistTracks(string id)
        {
            Load();
            lock (gate)
            {
                var playlist = playlists.FirstOrDefault(list => list.Id == id);
                var result = new List<LocalTrack>();
                if (playlist == null) return result;
                foreach (string code in playlist.Codes) { LocalTrack track; if (byCode.TryGetValue(code, out track)) result.Add(track); }
                return result;
            }
        }

        public JObject Backup()
        {
            Load();
            var list = new JArray();
            lock (gate) foreach (var playlist in playlists) list.Add(playlist.ToJson());
            return new JObject { ["format"] = "ymusic-w10m-playlists", ["version"] = 1, ["playlists"] = list };
        }

        /// <summary>Returns how many playlists were read, or -1 if the file is not a backup.</summary>
        public int Restore(JToken document, bool replaceAll)
        {
            Load();
            var list = document != null && document.Type == JTokenType.Object ? document["playlists"] as JArray : null;
            if (list == null) return -1;
            lock (gate)
            {
                if (replaceAll) playlists.Clear();
                foreach (var raw in list)
                {
                    var incoming = LocalPlaylist.From(raw);
                    var existing = playlists.Where(other => string.Equals(other.Name, incoming.Name, StringComparison.CurrentCultureIgnoreCase)).OrderBy(other => other.Created).FirstOrDefault();
                    if (existing == null) { if (playlists.Any(other => other.Id == incoming.Id)) incoming.Id = Guid.NewGuid().ToString("N"); playlists.Add(incoming); }
                    else foreach (string code in incoming.Codes) if (!existing.Codes.Contains(code)) existing.Codes.Add(code);
                }
                SavePlaylists();
            }
            Raise();
            return list.Count;
        }

        /// <summary>Reads an .m3u, .m3u8 or .wpl list and returns the songs of it that are in the library.</summary>
        public async Task<List<LocalTrack>> ReadDevicePlaylistAsync(StorageFile file)
        {
            Load();
            string text = await FileIO.ReadTextAsync(file);
            string folder = System.IO.Path.GetDirectoryName(file.Path) ?? "";
            var entries = new List<string>();
            if ((file.FileType ?? "").ToLowerInvariant() == ".wpl")
                foreach (Match match in Regex.Matches(text, "<media\\s+src=\"([^\"]+)\"", RegexOptions.IgnoreCase)) entries.Add(System.Net.WebUtility.HtmlDecode(match.Groups[1].Value));
            else
                foreach (string line in text.Split('\n')) { string entry = line.Trim(); if (entry.Length > 0 && !entry.StartsWith("#")) entries.Add(entry); }
            var result = new List<LocalTrack>();
            List<LocalTrack> all;
            lock (gate) all = tracks.ToList();
            foreach (string entry in entries)
            {
                string path = entry.Replace('/', '\\');
                if (path.StartsWith("file:\\\\\\")) path = Uri.UnescapeDataString(path.Substring(8));
                string full = path;
                try { if (!System.IO.Path.IsPathRooted(path)) full = System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, path)); } catch (Exception) { }
                var hit = all.FirstOrDefault(track => track.Path.Equals(full, StringComparison.OrdinalIgnoreCase));
                // A list written on another device: match by file name.
                if (hit == null) { string name = System.IO.Path.GetFileName(path); hit = all.FirstOrDefault(track => System.IO.Path.GetFileName(track.Path).Equals(name, StringComparison.OrdinalIgnoreCase)); }
                if (hit != null && !result.Contains(hit)) result.Add(hit);
            }
            return result;
        }
    }
}
