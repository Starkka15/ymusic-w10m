// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The play queue and transport: sends player/* commands to the player engine and follows its status pushes.
// Queue rules (shuffle, repeat, play next, auto-extension, sleep timer) follow upstream's player module.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.ApplicationModel.Core;
using Windows.UI.Core;
using Windows.UI.Xaml;
using YMusic.Core.Engine;
using YMusic.W10M.Models;

namespace YMusic.W10M.Services
{
    public enum RepeatMode { None, All, One }

    public sealed class PlayerService : INotifyPropertyChanged
    {
        public static readonly PlayerService Instance = new PlayerService();

        /// <summary>The queue asks for its next page once fewer than this many songs remain.</summary>
        private const int LoadAhead = 10;

        private readonly SemaphoreSlim commandLock = new SemaphoreSlim(1, 1);
        private readonly Random random = new Random();
        private CancellationTokenSource listenStop;
        private DynamicEngine listening;
        private bool outputWired;
        private int loadSerial;
        private string loadedId;
        private bool opusRetried;

        // queue bookkeeping
        private string sessionId = "";
        private string sessionTitle = "";
        private JObject moreArgs;                 // yt/queue arguments for the next page; null when the queue is complete
        private bool loadingMore;
        private string moreFailedFor;             // the song during which the last page fetch failed (one retry per song)
        private int playNextCount;                // songs right after the current one that play before any shuffle pick
        private readonly List<FeedItem> shuffleTrail = new List<FeedItem>();
        private readonly HashSet<FeedItem> shufflePlayed = new HashSet<FeedItem>();

        // per-song bookkeeping
        private double gain = 1.0;
        private string preloadedFor;
        private long watchFrom = -1, watchAccrued;
        private DateTime lastSessionSave = DateTime.MinValue;
        private long lastSavedPosition = -1;
        private List<SkipSegment> segments = new List<SkipSegment>();
        private string segmentsFor;

        // sleep timer
        private DispatcherTimer sleepTimer;
        private DateTime sleepAt;

        public event PropertyChangedEventHandler PropertyChanged;
        /// <summary>A short notice for the user ("Added to queue").</summary>
        public event Action<string> Notice;

        public ObservableCollection<FeedItem> Queue { get; } = new ObservableCollection<FeedItem>();
        public int Index { get; private set; } = -1;
        public FeedItem Current { get; private set; }

        private static int VideoHeight()
        {
            if (!AppSettings.Instance.Video) return 360;
            switch (AppSettings.Instance.VideoQuality) { case "small": return 240; case "large": return 480; case "hd720": return 720; default: return 360; }
        }
        private static int VideoWidth() { return VideoHeight() * 16 / 9; }

        /// <summary>Turns the picture on or off (or changes its quality) for the song playing now and the ones after.</summary>
        public void ApplyVideo()
        {
            if (Current == null || Current.LocalOnly || !string.IsNullOrEmpty(Current.LocalPath)) return;
            bool on = AppSettings.Instance.Video;
            var ignored = CommandAsync("player/setViewport", new JObject { ["width"] = VideoWidth(), ["height"] = VideoHeight() });
            ignored = CommandAsync("player/setQuality", new JObject { ["quality"] = on ? AppSettings.Instance.VideoQuality : "medium", ["audioOnly"] = !on });
        }

        private bool arranging;
        /// <summary>On while the up-next list is being dragged into a new order; the list moves the songs itself.</summary>
        public bool Arranging
        {
            get { return arranging; }
            set
            {
                if (arranging == value) return;
                if (value) Queue.CollectionChanged += OnArranged; else Queue.CollectionChanged -= OnArranged;
                arranging = value;
                if (!value) { playNextCount = 0; Changed(); }
            }
        }

        private void OnArranged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            int at = Current == null ? -1 : Queue.IndexOf(Current);
            if (at >= 0) Index = at;
        }
        /// <summary>idle, loading, buffering, ready, ended, error.</summary>
        public string State { get; private set; } = "idle";
        public bool PlayWhenReady { get; private set; }
        public long PositionMs { get; private set; }
        public long DurationMs { get; private set; }
        public long BufferedMs { get; private set; }
        public string Error { get; private set; } = "";
        public bool Shuffle { get; private set; }
        public RepeatMode Repeat { get; private set; }
        public double Speed { get; private set; } = 1.0;
        public bool SleepArmed { get; private set; }
        public bool SleepAtEndOfTrack { get; private set; }
        public bool LoadingMore { get { return loadingMore; } }
        public bool HasMore { get { return moreArgs != null; } }
        /// <summary>The channel behind the current song, as the player reported it.</summary>
        public string CurrentChannelUrl { get; private set; }

        public bool HasTrack { get { return Current != null; } }
        public bool Busy { get { return State == "loading" || State == "buffering"; } }
        public TimeSpan SleepLeft { get { return SleepArmed && !SleepAtEndOfTrack ? sleepAt - DateTime.UtcNow : TimeSpan.Zero; } }

        private PlayerService()
        {
            var settings = AppSettings.Instance;
            Shuffle = settings.Shuffle;
            RepeatMode mode;
            Repeat = Enum.TryParse(settings.LoopMode, out mode) ? mode : RepeatMode.None;
            Speed = Math.Max(0.25, Math.Min(3.0, settings.Speed));
        }

        private static void OnUi(Action action)
        {
            var dispatcher = CoreApplication.MainView.Dispatcher;
            if (dispatcher.HasThreadAccess) action();
            else { var ignored = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => action()); }
        }

        private void Changed()
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(""));
        }

        private void Tell(string message)
        {
            var handler = Notice;
            if (handler != null) handler(message);
        }

        // ---- queue ----

        /// <summary>
        /// Plays <paramref name="tracks"/> from <paramref name="index"/>. A single track continues into its YouTube radio;
        /// a playlist page that had more to load continues from <paramref name="playlistUrl"/>.
        /// </summary>
        public void Play(IList<FeedItem> tracks, int index, string title = null, string playlistUrl = null, bool playlistHasMore = false)
        {
            if (tracks == null || tracks.Count == 0) return;
            index = Math.Max(0, Math.Min(index, tracks.Count - 1));
            // The same tap twice only resumes.
            if (Current != null && tracks.Count == 1 && Queue.Count > 0 && Current.Id == tracks[index].Id && State != "error" && State != "ended")
            {
                if (!PlayWhenReady) Toggle();
                return;
            }
            FlushWatch();
            Queue.Clear();
            foreach (var track in tracks) Queue.Add(track);
            sessionId = Guid.NewGuid().ToString("N");
            sessionTitle = title ?? "";
            playNextCount = 0;
            ResetShuffle();
            moreFailedFor = null;
            moreArgs = null;
            if (tracks.Count == 1) moreArgs = new JObject { ["videoId"] = tracks[0].Id };
            else if (playlistHasMore && !string.IsNullOrEmpty(playlistUrl))
                moreArgs = new JObject { ["url"] = playlistUrl, ["videoId"] = tracks[tracks.Count - 1].Id, ["index"] = tracks.Count - 1 };
            Index = index;
            var ignored = LoadCurrentAsync(true, 0);
            EnsureAhead();
        }

        /// <summary>A song's radio, whatever was playing.</summary>
        public void StartRadio(FeedItem item)
        {
            if (item != null && item.LocalOnly) { var notice = Notice; if (notice != null) notice("Radio needs a song that is on YouTube"); return; }
            if (item == null || !item.Playable) return;
            if (Current != null && Current.Id == item.Id && Queue.Count > 0)
            {
                // Already playing: keep it going and rebuild the queue around it.
                for (int i = Queue.Count - 1; i >= 0; i--) if (i != Index) Queue.RemoveAt(i);
                Index = 0;
                playNextCount = 0;
                ResetShuffle();
                sessionId = Guid.NewGuid().ToString("N");
                moreArgs = new JObject { ["videoId"] = item.Id };
                Changed();
                EnsureAhead();
                return;
            }
            Play(new List<FeedItem> { item }, 0);
        }

        /// <summary>Brings back a saved session where it stopped.</summary>
        public void Resume(PlaySession session, bool fromStart)
        {
            if (session == null || session.Items.Count == 0) return;
            FlushWatch();
            Queue.Clear();
            foreach (var item in session.Items) Queue.Add(item);
            sessionId = session.Id;
            sessionTitle = session.Title;
            playNextCount = 0;
            ResetShuffle();
            moreFailedFor = null;
            moreArgs = session.More != null ? (JObject)session.More.DeepClone() : null;
            Index = fromStart ? 0 : Math.Max(0, Math.Min(session.Index, Queue.Count - 1));
            long remaining = session.DurationMs - session.PositionMs;
            // Mid-song resume is for long things only (five minutes or more still to go).
            long startAt = !fromStart && remaining >= 5 * 60 * 1000 ? session.PositionMs : 0;
            var ignored = LoadCurrentAsync(true, startAt);
            EnsureAhead();
        }

        public void PlayAt(int index)
        {
            if (index < 0 || index >= Queue.Count) return;
            FlushWatch();
            playNextCount = 0;
            Index = index;
            var ignored = LoadCurrentAsync(true, 0);
            EnsureAhead();
        }

        public void PlayNext(FeedItem item)
        {
            if (item == null || !item.Playable) return;
            if (Queue.Count == 0 || Current == null) { Play(new List<FeedItem> { item }, 0); return; }
            Queue.Insert(Math.Min(Queue.Count, Index + 1 + playNextCount), Clone(item));
            playNextCount++;
            Tell("Plays next");
            Changed();
        }

        public void AddToQueue(FeedItem item)
        {
            if (item == null || !item.Playable) return;
            if (Queue.Count == 0 || Current == null) { Play(new List<FeedItem> { item }, 0); return; }
            Queue.Add(Clone(item));
            Tell("Added to queue");
            Changed();
        }

        public void AddToQueue(IEnumerable<FeedItem> items)
        {
            var list = items.Where(item => item != null && item.Playable).ToList();
            if (list.Count == 0) return;
            if (Queue.Count == 0 || Current == null) { Play(list, 0); return; }
            foreach (var item in list) Queue.Add(Clone(item));
            Tell(list.Count + " added to queue");
            Changed();
        }

        /// <summary>A queue row's "play next": moves it right behind the current song.</summary>
        public void MoveToPlayNext(int index)
        {
            if (index < 0 || index >= Queue.Count || index == Index) return;
            var item = Queue[index];
            Queue.RemoveAt(index);
            if (index < Index) Index--;
            playNextCount = 0;
            Queue.Insert(Index + 1, item);
            playNextCount = 1;
            Changed();
        }

        public void RemoveAt(int index)
        {
            if (index < 0 || index >= Queue.Count) return;
            bool wasCurrent = index == Index;
            shufflePlayed.Remove(Queue[index]);
            shuffleTrail.Remove(Queue[index]);
            Queue.RemoveAt(index);
            playNextCount = 0;
            if (index < Index) Index--;
            if (wasCurrent)
            {
                FlushWatch();
                if (Queue.Count == 0) { Stop(); return; }
                if (Index >= Queue.Count) Index = Queue.Count - 1;
                var ignored = LoadCurrentAsync(PlayWhenReady, 0);
            }
            Changed();
            EnsureAhead();
        }

        public void Stop()
        {
            FlushWatch();
            loadSerial++;
            Queue.Clear();
            Index = -1;
            Current = null;
            loadedId = null;
            State = "idle";
            PlayWhenReady = false;
            PositionMs = DurationMs = BufferedMs = 0;
            moreArgs = null;
            Changed();
            if (localActive) { localActive = false; local.Stop(); return; }
            var ignored = CommandAsync("player/stop", new JObject());
        }

        // The same song may sit in the queue twice; each row needs its own object for the list and the shuffle set.
        private static FeedItem Clone(FeedItem item) { return FeedItem.From(item.ToJson()) ?? item; }

        private void ResetShuffle()
        {
            shuffleTrail.Clear();
            shufflePlayed.Clear();
        }

        /// <summary>Where "next" leads from here, or -1 at the end.</summary>
        private int PickNext()
        {
            if (Queue.Count == 0) return -1;
            if (playNextCount > 0 && Index + 1 < Queue.Count) return Index + 1;
            if (Shuffle)
            {
                var open = new List<int>();
                for (int i = 0; i < Queue.Count; i++) if (i != Index && !shufflePlayed.Contains(Queue[i])) open.Add(i);
                if (open.Count == 0)
                {
                    if (Repeat != RepeatMode.All || Queue.Count < 2) return Repeat == RepeatMode.All ? Index : -1;
                    shufflePlayed.Clear();          // a new round, not starting with the song just heard
                    for (int i = 0; i < Queue.Count; i++) if (i != Index) open.Add(i);
                }
                return open[random.Next(open.Count)];
            }
            if (Index + 1 < Queue.Count) return Index + 1;
            return Repeat == RepeatMode.All ? 0 : -1;
        }

        private void GoTo(int index, bool play)
        {
            if (playNextCount > 0 && index == Index + 1) playNextCount--;
            else playNextCount = 0;
            if (Current != null) { shufflePlayed.Add(Current); shuffleTrail.Add(Current); }
            FlushWatch();
            Index = index;
            var ignored = LoadCurrentAsync(play, 0);
            EnsureAhead();
        }

        /// <summary>The user's skip; moves on even under repeat-one.</summary>
        public void Next()
        {
            int next = PickNext();
            if (next >= 0) GoTo(next, true);
            else if (moreArgs != null) EnsureAhead();
        }

        public void Previous()
        {
            if (Current == null) return;
            if (PositionMs > 3000) { Seek(0); return; }
            playNextCount = 0;
            if (Shuffle)
            {
                while (shuffleTrail.Count > 0)
                {
                    var last = shuffleTrail[shuffleTrail.Count - 1];
                    shuffleTrail.RemoveAt(shuffleTrail.Count - 1);
                    int at = Queue.IndexOf(last);
                    if (at < 0) continue;
                    shufflePlayed.Remove(last);
                    FlushWatch();
                    Index = at;
                    var ignored = LoadCurrentAsync(true, 0);
                    return;
                }
                Seek(0);
                return;
            }
            if (Index > 0) { FlushWatch(); Index--; var ignored = LoadCurrentAsync(true, 0); }
            else if (Repeat == RepeatMode.All && Queue.Count > 1) { FlushWatch(); Index = Queue.Count - 1; var ignored = LoadCurrentAsync(true, 0); }
            else Seek(0);
        }

        public void ToggleShuffle()
        {
            Shuffle = !Shuffle;
            AppSettings.Instance.Shuffle = Shuffle;
            ResetShuffle();
            Changed();
        }

        /// <summary>Off, then all, then one.</summary>
        public void CycleRepeat()
        {
            Repeat = Repeat == RepeatMode.None ? RepeatMode.All : Repeat == RepeatMode.All ? RepeatMode.One : RepeatMode.None;
            AppSettings.Instance.LoopMode = Repeat.ToString();
            Changed();
            var ignored = CommandAsync("player/setLoop", new JObject { ["enable"] = WantLoop });
        }

        // Repeat-one is the player's own loop; it stands down while "sleep at end of track" waits for the end.
        private bool WantLoop { get { return Repeat == RepeatMode.One && !SleepAtEndOfTrack; } }

        // ---- the queue's next page ----

        /// <summary>Fetches the next page when the queue is running short. Called on every change of position in the queue.</summary>
        public void EnsureAhead(bool manual = false)
        {
            if (moreArgs == null || loadingMore || Current == null) return;
            if (!manual && Queue.Count - Index - 1 >= LoadAhead) return;
            if (!manual && moreFailedFor == Current.Id) return;
            var ignored = LoadMoreAsync(sessionId, (JObject)moreArgs.DeepClone());
        }

        private async Task LoadMoreAsync(string forSession, JObject args)
        {
            loadingMore = true;
            Changed();
            try
            {
                var raw = await EngineHost.Instance.FeedAsync("yt/queue", args);
                var page = FeedPage.From(raw);
                OnUi(() =>
                {
                    loadingMore = false;
                    if (forSession != sessionId) return;
                    var have = new HashSet<string>(Queue.Select(item => item.Id));
                    foreach (var section in page.Sections)
                        foreach (var item in section.Items)
                            if (item.Playable && have.Add(item.Id)) Queue.Add(item);
                    moreArgs = string.IsNullOrEmpty(page.Continuation) ? null : new JObject { ["continuation"] = page.Continuation };
                    moreFailedFor = null;
                    Changed();
                    SaveSession(true);
                });
            }
            catch (Exception error)
            {
                AppLog.Warn("player", "queue page failed: " + error.Message);
                OnUi(() =>
                {
                    loadingMore = false;
                    if (forSession == sessionId && Current != null) moreFailedFor = Current.Id;
                    Changed();
                });
            }
        }

        // ---- files on the phone ----

        private readonly LocalPlayer local = new LocalPlayer();
        private bool localActive;
        /// <summary>A file is playing on the file player, not a stream.</summary>
        public bool LocalActive { get { return localActive; } }
        private bool localWired;
        private DispatcherTimer localTimer;

        private void WireLocal()
        {
            if (localWired) return;
            localWired = true;
            local.PlayRequested += () => OnUi(() => { if (!PlayWhenReady) Toggle(); });
            local.PauseRequested += () => OnUi(() => { if (PlayWhenReady) Toggle(); });
            local.NextRequested += () => OnUi(Next);
            local.PreviousRequested += () => OnUi(Previous);
            local.Ended += () => OnUi(() =>
            {
                if (!localActive) return;
                State = "ended";
                if (Repeat == RepeatMode.One && !SleepAtEndOfTrack) { FlushWatch(); var again = LoadCurrentAsync(true, 0); return; }
                OnEnded();
            });
            local.Failed += detail => OnUi(() =>
            {
                if (!localActive || Current == null) return;
                if (Current.LocalOnly) { FileMissing(); return; }
                // The file is gone or unreadable: play the stream instead.
                AppLog.Warn("player", "local file failed (" + detail + "); streaming " + Current.Id);
                Current.LocalPath = null;
                skipLocalFor = Current.Id;
                var ignored = LoadCurrentAsync(PlayWhenReady, PositionMs);
            });
            localTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            localTimer.Tick += (sender, e) =>
            {
                if (!localActive || Current == null) { localTimer.Stop(); return; }
                if (State == "ended" || State == "error") return;
                PositionMs = local.PositionMs;
                long duration = local.DurationMs;
                if (duration > 0) DurationMs = duration;
                BufferedMs = DurationMs;
                State = local.Buffering ? "buffering" : "ready";
                TrackWatch();
                SaveSession(false);
                Changed();
            };
        }

        private string skipLocalFor;

        // A song that exists only as a file, and the file will not play: there is no stream to fall back to.
        private void FileMissing()
        {
            localActive = false;
            local.Stop();
            State = "error";
            Error = "This file is missing or cannot be played. Rescan the library if it was moved.";
            PlayWhenReady = false;
            Changed();
        }

        /// <summary>The file to play for a queue item: its own, or a finished download of the same song.</summary>
        private string LocalPathFor(FeedItem track)
        {
            if (skipLocalFor == track.Id) return null;
            return !string.IsNullOrEmpty(track.LocalPath) ? track.LocalPath : DownloadService.Instance.PathFor(track.Id);
        }

        private async Task<bool> LoadLocalAsync(FeedItem track, string path, bool play, long startMs, int serial)
        {
            WireLocal();
            try
            {
                // The streaming player lets go first, so two songs never sound at once.
                await CommandQuietAsync("player/stop");
                if (serial != loadSerial) return true;
                localActive = true;
                await local.OpenAsync(path, track.Title, track.Subtitle, track.ThumbLarge ?? track.Thumb, track.Id, startMs, play, Speed);
                if (serial != loadSerial) return true;
                State = "buffering";
                localTimer.Start();
                AppLog.Info("player", "playing file " + path);
                Changed();
                return true;
            }
            catch (Exception error)
            {
                AppLog.Warn("player", "file " + path + " would not open: " + error.Message);
                localActive = false;
                local.Stop();
                return false;
            }
        }

        private async Task CommandQuietAsync(string command)
        {
            if (!EngineHost.Instance.PlayerStarted) return;
            try { var player = await EngineHost.Instance.PlayerAsync(); await player.JsonCommandAsync(command, new JObject()); }
            catch (Exception) { }
        }

        // ---- transport ----

        private async Task LoadCurrentAsync(bool play, long startMs)
        {
            int serial = ++loadSerial;
            var track = Queue[Index];
            Current = track;
            loadedId = track.Id;
            CurrentChannelUrl = track.ChannelUrl;
            State = "loading";
            PlayWhenReady = play;
            PositionMs = startMs;
            DurationMs = track.DurationMs;
            BufferedMs = 0;
            Error = "";
            gain = 1.0;
            preloadedFor = null;
            watchFrom = -1;
            segments = new List<SkipSegment>();
            segmentsFor = null;
            Changed();
            SaveSession(true);
            string path = LocalPathFor(track);
            if (path != null)
            {
                if (await LoadLocalAsync(track, path, play, startMs, serial)) return;
                if (serial != loadSerial) return;
            }
            if (localActive) { localActive = false; local.Stop(); }
            if (track.LocalOnly) { FileMissing(); return; }
            if (AppSettings.Instance.SponsorBlock) { var lookup = LoadSegmentsAsync(track.Id); }
            await commandLock.WaitAsync();
            try
            {
                if (serial != loadSerial) return;   // a newer tap replaced this one while it waited
                var player = await EngineHost.Instance.PlayerAsync();
                Wire(player);
                var output = EngineHost.Instance.Output;
                output.SetVolume(1.0);
                output.SetNowPlaying(track.Title, track.Subtitle, track.ThumbLarge ?? track.Thumb, track.Id);
                var args = new JObject
                {
                    ["videoId"] = track.Id, ["audioOnly"] = !AppSettings.Instance.Video, ["playWhenReady"] = play,
                    ["quality"] = AppSettings.Instance.Video ? AppSettings.Instance.VideoQuality : "medium",
                    ["width"] = VideoWidth(), ["height"] = VideoHeight(),
                    ["speed"] = Speed.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), ["pitch"] = "1.0", ["loop"] = WantLoop,
                };
                var result = await player.JsonCommandAsync("player/load", args);
                AppLog.Info("player", "load " + track.Id + " -> " + result.ToString(Newtonsoft.Json.Formatting.None));
                if (startMs > 0 && serial == loadSerial)
                    await player.JsonCommandAsync("player/seek", new JObject { ["positionMs"] = startMs });
            }
            catch (Exception error)
            {
                AppLog.Warn("player", "load " + track.Id + " failed: " + error);
                if (serial == loadSerial)
                {
                    State = "error";
                    Error = Describe(error);
                    PlayWhenReady = false;
                    Changed();
                }
            }
            finally { commandLock.Release(); }
        }

        private async Task LoadSegmentsAsync(string videoId)
        {
            var found = await SponsorBlock.SegmentsAsync(videoId);
            OnUi(() =>
            {
                if (loadedId != videoId) return;
                segments = found;
                segmentsFor = videoId;
            });
        }

        private static string Describe(Exception error)
        {
            var engine = error as EngineException;
            return engine != null && !string.IsNullOrEmpty(engine.UserMessage) ? engine.UserMessage : error.Message;
        }

        private void Wire(DynamicEngine player)
        {
            if (!outputWired)
            {
                outputWired = true;
                var output = EngineHost.Instance.Output;
                output.PlayRequested += () => OnUi(() => { if (!PlayWhenReady) Toggle(); });
                output.PauseRequested += () => OnUi(() => { if (PlayWhenReady) Toggle(); });
                output.NextRequested += () => OnUi(Next);
                output.PreviousRequested += () => OnUi(Previous);
                output.Failed += (codec, detail) => OnUi(() => OnDecoderFailed(codec, detail));
            }
            if (ReferenceEquals(listening, player)) return;
            if (listenStop != null) listenStop.Cancel();
            listening = player;
            listenStop = new CancellationTokenSource();
            var token = listenStop.Token;
            Task.Run(async () =>
            {
                try { await player.ListenAsync("listen/player/status", value => OnUi(() => { if (ReferenceEquals(listening, player)) OnStatus(value); }), token); }
                catch (Exception error) { AppLog.Warn("player", "status stream ended: " + error.Message); }
            });
        }

        private async Task CommandAsync(string command, JObject args)
        {
            await commandLock.WaitAsync();
            try
            {
                var player = await EngineHost.Instance.PlayerAsync();
                await player.JsonCommandAsync(command, args);
            }
            catch (Exception error) { AppLog.Warn("player", command + " failed: " + error.Message); }
            finally { commandLock.Release(); }
        }

        public void Toggle()
        {
            if (Current == null) return;
            if (State == "ended" || State == "error" || State == "idle")
            {
                var reload = LoadCurrentAsync(true, 0);
                return;
            }
            PlayWhenReady = !PlayWhenReady;
            if (!PlayWhenReady) { FlushWatch(); SaveSession(true); }
            Changed();
            if (localActive)
            {
                if (PlayWhenReady) local.Play(); else local.Pause();
                return;
            }
            var ignored = CommandAsync(PlayWhenReady ? "player/play" : "player/pause", new JObject());
        }

        public void Pause()
        {
            if (Current != null && PlayWhenReady && State != "ended" && State != "error" && State != "idle") Toggle();
        }

        public void Seek(long positionMs)
        {
            if (Current == null) return;
            PositionMs = Math.Max(0, positionMs);
            watchFrom = -1;
            Changed();
            if (localActive) { local.Seek(PositionMs); return; }
            var ignored = CommandAsync("player/seek", new JObject { ["positionMs"] = PositionMs });
        }

        public void SeekBy(long deltaMs)
        {
            long target = PositionMs + deltaMs;
            if (DurationMs > 0) target = Math.Min(target, Math.Max(0, DurationMs - 1000));
            Seek(target);
        }

        /// <summary>0.25 to 3; the phone keeps the pitch.</summary>
        public void SetSpeed(double speed)
        {
            Speed = Math.Round(Math.Max(0.25, Math.Min(3.0, speed)), 2);
            AppSettings.Instance.Speed = Speed;
            Changed();
            if (localActive) { local.SetRate(Speed); return; }
            var ignored = CommandAsync("player/setSpeedPitch", new JObject { ["speed"] = Speed, ["pitch"] = 1.0 });
        }

        // ---- sleep timer ----

        public void SleepIn(int minutes)
        {
            minutes = Math.Max(1, minutes);
            AppSettings.Instance.SleepMinutes = minutes;
            bool hadEndOfTrack = SleepAtEndOfTrack;
            SleepAtEndOfTrack = false;
            SleepArmed = true;
            sleepAt = DateTime.UtcNow.AddMinutes(minutes);
            StartSleepTicks();
            Changed();
            if (hadEndOfTrack) { var ignored = CommandAsync("player/setLoop", new JObject { ["enable"] = WantLoop }); }
        }

        public void SleepAddMinutes(int minutes)
        {
            if (!SleepArmed || SleepAtEndOfTrack) return;
            sleepAt = sleepAt.AddMinutes(minutes);
            Changed();
        }

        public void SleepAtTrackEnd()
        {
            SleepArmed = true;
            SleepAtEndOfTrack = true;
            if (sleepTimer != null) sleepTimer.Stop();
            Changed();
            var ignored = CommandAsync("player/setLoop", new JObject { ["enable"] = false });
        }

        public void SleepOff()
        {
            bool hadEndOfTrack = SleepAtEndOfTrack;
            SleepArmed = false;
            SleepAtEndOfTrack = false;
            if (sleepTimer != null) sleepTimer.Stop();
            Changed();
            if (hadEndOfTrack) { var ignored = CommandAsync("player/setLoop", new JObject { ["enable"] = WantLoop }); }
        }

        private void StartSleepTicks()
        {
            if (sleepTimer == null)
            {
                sleepTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                sleepTimer.Tick += (sender, e) =>
                {
                    if (!SleepArmed || SleepAtEndOfTrack) { sleepTimer.Stop(); return; }
                    if (DateTime.UtcNow < sleepAt) { Changed(); return; }
                    sleepTimer.Stop();
                    SleepArmed = false;
                    AppLog.Info("player", "sleep timer: pausing");
                    Pause();
                    Changed();
                };
            }
            sleepTimer.Start();
        }

        // ---- history ----

        private void FlushWatch()
        {
            if (watchAccrued > 0 && Current != null) HistoryStore.Instance.AddWatchTime(Current, watchAccrued);
            watchAccrued = 0;
            watchFrom = -1;
        }

        private void TrackWatch()
        {
            bool playing = State == "ready" && PlayWhenReady;
            if (!playing) { watchFrom = -1; return; }
            if (watchFrom >= 0)
            {
                long delta = PositionMs - watchFrom;
                if (delta > 0 && delta < 5000) watchAccrued += delta;   // a jump is a seek, not listening
            }
            watchFrom = PositionMs;
            if (watchAccrued >= 30000) { var item = Current; long time = watchAccrued; watchAccrued = 0; HistoryStore.Instance.AddWatchTime(item, time); }
        }

        private void SaveSession(bool force)
        {
            if (Current == null || Queue.Count == 0) return;
            if (!force)
            {
                if (DateTime.UtcNow - lastSessionSave < TimeSpan.FromSeconds(30)) return;
                if (Math.Abs(PositionMs - lastSavedPosition) < 3000) return;
            }
            lastSessionSave = DateTime.UtcNow;
            lastSavedPosition = PositionMs;
            var session = new PlaySession
            {
                Id = sessionId, Title = string.IsNullOrEmpty(sessionTitle) ? Current.Title : sessionTitle,
                Subtitle = string.IsNullOrEmpty(sessionTitle) ? Current.Subtitle : Current.Title,
                Thumb = Current.Thumb, Index = Index, PositionMs = Current.Live ? 0 : PositionMs, DurationMs = DurationMs, More = moreArgs,
            };
            session.Items.AddRange(Queue);
            HistoryStore.Instance.SaveSession(session);
        }

        // ---- status ----

        private void OnStatus(JToken value)
        {
            if (localActive) return;        // the stream player winding down under a file that is playing
            var details = value["details"] as JObject;
            var progress = value["progress"] as JObject;
            var state = value["state"] as JObject;
            // Pushes for a video that is no longer the current one (the previous track winding down) are dropped.
            string about = progress != null ? (string)progress["videoId"] : details != null ? (string)details["videoId"] : null;
            if (!string.IsNullOrEmpty(about) && about != loadedId) return;
            if (details != null)
            {
                string channel = (string)details["channelUrl"];
                if (!string.IsNullOrEmpty(channel)) CurrentChannelUrl = channel;
            }
            var gainPush = value["gain"] as JObject;
            if (gainPush != null)
            {
                gain = Math.Max(0, Math.Min(1, (double?)gainPush["value"] ?? 1.0));
                // Upstream halves the player's loudness correction.
                EngineHost.Instance.Output.SetVolume(AppSettings.Instance.StableVolume ? 1 - (1 - gain) * 0.5 : 1.0);
            }
            var watchNext = value["watchNext"] as JObject;
            if (watchNext != null)
            {
                // Feeds the "recommended" page, which the engine builds from what the player saw.
                var feed = EngineHost.Instance.FeedAsync("yt/webview-next", new JObject { ["videoId"] = watchNext["videoId"], ["contents"] = watchNext["contents"] })
                    .ContinueWith(task => { var ignoredError = task.Exception; });
            }
            if (progress != null)
            {
                PositionMs = (long?)progress["positionMs"] ?? PositionMs;
                long duration = (long?)progress["durationMs"] ?? 0;
                if (duration > 0) DurationMs = duration;
                BufferedMs = (long?)progress["bufferedMs"] ?? BufferedMs;
            }
            if (state != null && State != "loading" || state != null && (string)state["newState"] != "idle")
            {
                string next = (string)state["newState"] ?? State;
                bool wasEnded = State == "ended";
                State = next;
                PlayWhenReady = (bool?)state["playWhenReady"] ?? PlayWhenReady;
                if (next == "error")
                {
                    string message = (string)state["userMessage"];
                    if (string.IsNullOrEmpty(message)) message = (string)state["message"];
                    if (string.IsNullOrEmpty(message)) message = (string)state["code"];
                    Error = message ?? "Playback failed";
                    AppLog.Warn("player", "error state: " + state.ToString(Newtonsoft.Json.Formatting.None));
                }
                else Error = "";
                if (next == "ready") opusRetried = false;
                if (next == "ended" && !wasEnded) { OnEnded(); return; }
            }
            if (value["poRejected"] != null) { OnSessionRejected(); return; }
            if (progress != null)
            {
                TrackWatch();
                SaveSession(false);
                SkipSegments();
                PreloadNext();
            }
            Changed();
        }

        private void OnEnded()
        {
            FlushWatch();
            bool sleep = SleepArmed && SleepAtEndOfTrack;
            if (sleep)
            {
                SleepArmed = false;
                SleepAtEndOfTrack = false;
                AppLog.Info("player", "sleep timer: end of track");
            }
            int next = PickNext();
            if (next >= 0 && !(next == Index && !sleep && Queue.Count == 1 && Repeat != RepeatMode.All))
            {
                // The queue still moves on under the sleep timer; it just does not play.
                GoTo(next, !sleep);
                return;
            }
            PlayWhenReady = false;
            Changed();
            if (moreArgs != null) EnsureAhead(true);
        }

        private void SkipSegments()
        {
            if (segmentsFor != loadedId || segments.Count == 0 || State != "ready" || !PlayWhenReady) return;
            double at = PositionMs / 1000.0;
            foreach (var segment in segments)
            {
                // Entered at its start (or just inside, when the list arrived late); a seek deeper in is the user's choice.
                if (at < segment.Start || at >= segment.Start + 3 || at >= segment.End - 0.5) continue;
                AppLog.Info("player", "skipping " + segment.Start.ToString("0.0") + "-" + segment.End.ToString("0.0"));
                if (DurationMs > 0 && segment.End * 1000 >= DurationMs - 1000)
                {
                    int next = PickNext();
                    if (Repeat == RepeatMode.One && !SleepAtEndOfTrack) Seek(IntroEndMs());
                    else if (next >= 0) GoTo(next, true);
                    else Seek(Math.Max(0, DurationMs - 500));
                }
                else Seek((long)(segment.End * 1000));
                return;
            }
        }

        private long IntroEndMs()
        {
            foreach (var segment in segments) if (segment.Start < 1) return (long)(segment.End * 1000);
            return 0;
        }

        // Warms the next song up about ten seconds before this one ends.
        private void PreloadNext()
        {
            if (Current == null || DurationMs <= 0 || preloadedFor == Current.Id || Repeat == RepeatMode.One) return;
            if (DurationMs - PositionMs > 10000 || State != "ready") return;
            preloadedFor = Current.Id;
            if (Shuffle && playNextCount == 0) return;       // the pick is not made until the song ends
            int next = Index + 1 < Queue.Count ? Index + 1 : Repeat == RepeatMode.All ? 0 : -1;
            if (next < 0 || next == Index) return;
            var ignored = CommandAsync("player/preload", new JObject { ["videoId"] = Queue[next].Id });
        }

        // YouTube stopped accepting this session's token: the player page starts over.
        private async void OnSessionRejected()
        {
            AppLog.Warn("player", "YouTube rejected the session token; restarting the player");
            long resumeAt = PositionMs;
            bool play = PlayWhenReady;
            State = "loading";
            Changed();
            try { await EngineHost.Instance.ResetPlayerAsync(); }
            catch (Exception error) { AppLog.Warn("player", "player restart failed: " + error.Message); }
            if (Current != null && Index >= 0 && Index < Queue.Count) await LoadCurrentAsync(play, resumeAt);
        }

        // The phone has no working decoder for what was offered: fall back from Opus to AAC once, for good.
        private async void OnDecoderFailed(string codec, string detail)
        {
            if (codec == "opus" && AppSettings.Instance.Opus && !opusRetried)
            {
                opusRetried = true;
                AppSettings.Instance.Opus = false;
                AppLog.Warn("player", "Opus did not decode on this phone; switching to AAC");
                try
                {
                    var player = await EngineHost.Instance.PlayerAsync();
                    await PlayerShims.SetOpusAsync(player.Runtime, false);
                }
                catch (Exception error) { AppLog.Warn("player", "codec switch failed: " + error.Message); }
                if (Current != null) await LoadCurrentAsync(true, PositionMs);
                return;
            }
            State = "error";
            Error = "This phone could not decode the audio (" + codec + ").";
            PlayWhenReady = false;
            Changed();
        }
    }
}
