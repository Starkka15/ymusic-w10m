// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The platform half of the Media Source host: hands the demuxed audio the player's JS buffered to
// the system decoder through a MediaStreamSource, and reports MediaPlayer's clock back as currentTime.
using System;
using System.Threading.Tasks;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;
using Windows.Storage.Streams;
using YMusic.Core.Media;

namespace YMusic.W10M.Services
{
    public sealed class UwpMediaOutput : IMediaOutput
    {
        // MF_MT_USER_DATA: the codec's setup bytes (OpusHead for Opus).
        private static readonly Guid UserData = new Guid("b6bc765f-4c3b-40a4-bd51-2535b66fe09d");

        private readonly object gate = new object();
        private readonly MediaPlayer player;
        private readonly Func<bool> opusEnabled;
        private readonly Action<string, string> log;
        private MseCore core;

        private MediaStreamSource source;
        private MediaPlaybackItem item;
        private TrackInfo sourceTrack;
        private MediaSample last;         // the sample handed out last; null right after a start or seek
        private double nextTime;          // where the next sample must begin
        private bool started;             // the source has had its first Starting
        private double startAt;           // position before the source starts
        private bool wantPlay;
        private bool seeking;
        private double seekTarget;
        private DateTime seekAt;
        private double rate = 1.0;
        private MediaStreamSourceSampleRequest pending;
        private MediaStreamSourceSampleRequestDeferral pendingDeferral;
        private string title = "", artist = "", thumb;
        private RandomAccessStreamReference thumbData;
        // Silence played while no song is loaded, so the phone keeps counting the app as playing (see KeepAlive).
        private MediaPlaybackItem silentItem;
        private bool silent;

        // Video (off unless the user turns it on): a second, H.264 stream beside the audio.
        private readonly Func<bool> videoEnabled;
        private bool videoRested;                 // the player's JS asked for the picture to rest (audio only)
        private TrackInfo sourceVideo;            // null: the source has no video stream
        private MediaSample lastV;
        private double nextTimeV;
        private MediaStreamSourceSampleRequest pendingV;
        private MediaStreamSourceSampleRequestDeferral pendingDeferralV;
        private DateTime videoWaitSince = DateTime.MinValue;

        public MediaPlayer Player { get { return player; } }
        public bool HasVideo { get { lock (gate) return sourceVideo != null; } }
        /// <summary>The source gained or lost its picture. Raised off the UI thread.</summary>
        public event Action VideoChanged;

        public event Action PlayRequested;
        public event Action PauseRequested;
        public event Action NextRequested;
        public event Action PreviousRequested;
        /// <summary>The decoder gave up; the argument is the codec ("opus", "mp4a").</summary>
        public event Action<string, string> Failed;

        /// <param name="opusEnabled">Whether Opus is offered to the page right now.</param>
        /// <param name="log">(level, message).</param>
        public UwpMediaOutput(Func<bool> opusEnabled, Func<bool> videoEnabled, Action<string, string> log)
        {
            this.opusEnabled = opusEnabled;
            this.videoEnabled = videoEnabled;
            this.log = log;
            player = new MediaPlayer { AutoPlay = false, AudioCategory = MediaPlayerAudioCategory.Media };
            SoundService.Instance.Attach(player);
            player.MediaFailed += OnMediaFailed;
            player.PlaybackSession.SeekCompleted += (session, args) => { lock (gate) seeking = false; };
            // The transport buttons go through the player's JS (it owns play state), not straight to MediaPlayer.
            var commands = player.CommandManager;
            commands.IsEnabled = true;
            commands.NextBehavior.EnablingRule = MediaCommandEnablingRule.Always;
            commands.PreviousBehavior.EnablingRule = MediaCommandEnablingRule.Always;
            commands.PlayReceived += (sender, args) => { args.Handled = true; Raise(PlayRequested); };
            commands.PauseReceived += (sender, args) => { args.Handled = true; Raise(PauseRequested); };
            commands.NextReceived += (sender, args) => { args.Handled = true; Raise(NextRequested); };
            commands.PreviousReceived += (sender, args) => { args.Handled = true; Raise(PreviousRequested); };
        }

        private static void Raise(Action handler)
        {
            if (handler != null) handler();
        }

        public void Attach(MseCore mse) { core = mse; }

        // ---- IMediaOutput ----

        public double Position
        {
            get
            {
                lock (gate)
                {
                    if (source == null || !started) return startAt;
                    if (seeking)
                    {
                        if ((DateTime.UtcNow - seekAt).TotalSeconds < 3) return seekTarget;
                        seeking = false;
                    }
                }
                try { return player.PlaybackSession.Position.TotalSeconds; }
                catch (Exception) { return startAt; }
            }
        }

        public bool Starving
        {
            get { lock (gate) return pending != null && wantPlay; }
        }

        public void Play()
        {
            bool live;
            lock (gate)
            {
                wantPlay = true;
                live = source != null;
            }
            if (live) Try(() => player.Play());
        }

        public void Pause()
        {
            bool live;
            lock (gate)
            {
                wantPlay = false;
                live = source != null;
            }
            if (live) Try(() => player.Pause());
        }

        public void Seek(double seconds)
        {
            bool live;
            lock (gate)
            {
                startAt = seconds;
                live = source != null && started;
                if (live)
                {
                    seeking = true;
                    seekTarget = seconds;
                    seekAt = DateTime.UtcNow;
                }
                else
                {
                    nextTime = seconds;
                    last = null;
                }
            }
            if (live) Try(() => player.PlaybackSession.Position = TimeSpan.FromSeconds(seconds));
        }

        // The picture's track when video is on and decodable here, else null.
        private TrackInfo WantedVideoLocked()
        {
            if (videoRested || !videoEnabled()) return null;
            var track = core.VideoTrack.Track;
            return track != null && (track.Codec == "avc1" || track.Codec == "avc3") && track.Width > 0 ? track : null;
        }

        public void Fed(bool audio)
        {
            if (core == null) return;
            bool create = false;
            lock (gate)
            {
                var track = core.AudioTrack.Track;
                if (track == null) return;
                var video = WantedVideoLocked();
                if (source == null)
                {
                    // With video on, hold the source a moment for the picture's first bytes so it starts with both.
                    if (video == null && !videoRested && videoEnabled())
                    {
                        if (videoWaitSince == DateTime.MinValue) videoWaitSince = DateTime.UtcNow;
                        if ((DateTime.UtcNow - videoWaitSince).TotalSeconds < 5) return;
                    }
                    create = true;
                }
                else if (!SameFormat(track, sourceTrack))
                {
                    log("I", "audio format changed to " + track.Codec + ", rebuilding the source");
                    create = true;
                }
                else if ((video != null) != (sourceVideo != null))
                {
                    log("I", video != null ? "picture arrived, rebuilding the source with video" : "picture off, rebuilding the source as audio only");
                    create = true;
                }
            }
            if (create) CreateSource();
            else FulfilPending();
        }

        public void SetRate(double value)
        {
            lock (gate) rate = value;
            Try(() => player.PlaybackSession.PlaybackRate = value);
        }

        /// <summary>0..1: the player's loudness leveling (the phone's volume keys set the rest).</summary>
        public void SetVolume(double value)
        {
            Try(() => player.Volume = Math.Max(0, Math.Min(1, value)));
        }

        public void Reset()
        {
            MediaStreamSourceSampleRequestDeferral deferral;
            bool had;
            lock (gate)
            {
                had = source != null;
                deferral = DropSourceLocked();
                startAt = 0;
                nextTime = 0;
                nextTimeV = 0;
                videoWaitSince = DateTime.MinValue;
                wantPlay = false;
            }
            if (had) Raise(VideoChanged);
            if (deferral != null) Try(() => deferral.Complete());
            if (KeepAlive.Wanted) { lock (gate) silent = true; StartSilence(); }
            else if (had) Try(() => player.Source = null);
        }

        /// <summary>Plays silence while no song is loaded (on), or stops doing so (off).</summary>
        public void HoldSilence(bool on)
        {
            bool start = false, stop = false;
            lock (gate)
            {
                if (on) { if (source == null && !silent) { silent = true; start = true; } }
                else if (silent) { silent = false; stop = source == null; }
            }
            if (start) StartSilence();
            if (stop) Try(() => { player.IsLoopingEnabled = false; player.Source = null; log("I", "silence off"); });
        }

        private void StartSilence()
        {
            Try(() =>
            {
                if (silentItem == null)
                {
                    // A WAV file of digital silence: 8 kHz, mono, 16 bit, ten seconds, looped.
                    const int hz = 8000;
                    int data = hz * 2 * 10;
                    var memory = new System.IO.MemoryStream();
                    var writer = new System.IO.BinaryWriter(memory);
                    writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + data);
                    writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
                    writer.Write((short)1); writer.Write((short)1); writer.Write(hz); writer.Write(hz * 2); writer.Write((short)2); writer.Write((short)16);
                    writer.Write(System.Text.Encoding.ASCII.GetBytes("data")); writer.Write(data); writer.Write(new byte[data]);
                    writer.Flush();
                    var stream = new InMemoryRandomAccessStream();
                    stream.WriteAsync(memory.ToArray().AsBuffer()).AsTask().Wait();
                    stream.Seek(0);
                    silentItem = new MediaPlaybackItem(MediaSource.CreateFromStream(stream, "audio/wav"));
                }
                lock (gate) if (!silent || source != null) return;
                ApplyDisplay(silentItem);
                player.IsLoopingEnabled = true;
                player.PlaybackSession.PlaybackRate = 1.0;
                player.Source = silentItem;
                player.Play();
                log("I", "silence on");
            });
        }

        public void RestVideo(bool on)
        {
            lock (gate)
            {
                if (videoRested == on) return;
                videoRested = on;
            }
            Fed(false);
        }

        public bool VideoSize(out int width, out int height)
        {
            lock (gate)
            {
                width = sourceVideo != null ? sourceVideo.Width : 0;
                height = sourceVideo != null ? sourceVideo.Height : 0;
                return sourceVideo != null;
            }
        }

        // Bits: 1 supported, 2 smooth, 4 power efficient.
        public int DecodingInfo(string contentType, int width, int height, double fps, double bitrate)
        {
            string type = (contentType ?? "").ToLowerInvariant();
            if (type.Contains("mp4a")) return 7;
            if (type.Contains("opus")) return opusEnabled() ? 7 : 0;
            // This build plays audio only, but YouTube's player still wants a video ladder to exist.
            if (type.Contains("avc1") || type.Contains("avc3"))
            {
                // With video on, nothing above the quality the user picked is offered, so YouTube cannot climb past it.
                int cap = 1080;
                if (videoEnabled())
                {
                    switch (AppSettings.Instance.VideoQuality) { case "small": cap = 240; break; case "large": cap = 480; break; case "hd720": cap = 720; break; default: cap = 360; break; }
                }
                return height <= cap && width <= cap * 16 / 9 + 16 ? 7 : 0;
            }
            return 0;
        }

        // ---- the source ----

        private static bool SameFormat(TrackInfo a, TrackInfo b)
        {
            return b != null && a.Codec == b.Codec && a.SampleRate == b.SampleRate && a.Channels == b.Channels;
        }

        // Caller holds the gate. Returns a deferral to complete outside it.
        private MediaStreamSourceSampleRequestDeferral DropSourceLocked()
        {
            var deferral = pendingDeferral;
            if (source != null)
            {
                source.Starting -= OnStarting;
                source.SampleRequested -= OnSampleRequested;
            }
            source = null;
            item = null;
            sourceTrack = null;
            pending = null;
            pendingDeferral = null;
            last = null;
            if (pendingDeferralV != null) { try { pendingDeferralV.Complete(); } catch (Exception) { } }
            pendingV = null;
            pendingDeferralV = null;
            lastV = null;
            sourceVideo = null;
            started = false;
            seeking = false;
            return deferral;
        }

        private void CreateSource()
        {
            double at = Position;
            MediaStreamSourceSampleRequestDeferral deferral;
            MediaStreamSource created;
            MediaPlaybackItem createdItem;
            bool play;
            double speed;
            lock (gate)
            {
                var track = core.AudioTrack.Track;
                if (track == null) return;
                deferral = DropSourceLocked();
                AudioEncodingProperties properties;
                if (track.Codec == "opus")
                {
                    properties = new AudioEncodingProperties
                    {
                        Subtype = "OPUS", SampleRate = 48000, ChannelCount = (uint)Math.Max(1, track.Channels), BitsPerSample = 16,
                    };
                    if (track.CodecPrivate.Length > 0) properties.Properties[UserData] = track.CodecPrivate;
                }
                else if (track.Codec == "mp4a")
                {
                    properties = AudioEncodingProperties.CreateAac((uint)track.SampleRate, (uint)Math.Max(1, track.Channels), 128000);
                }
                else
                {
                    log("W", "no decoder mapping for " + track.Codec);
                    return;
                }
                var video = WantedVideoLocked();
                if (video != null)
                {
                    var picture = VideoEncodingProperties.CreateH264();
                    picture.Width = (uint)video.Width;
                    picture.Height = (uint)video.Height;
                    created = new MediaStreamSource(new AudioStreamDescriptor(properties), new VideoStreamDescriptor(picture));
                }
                else created = new MediaStreamSource(new AudioStreamDescriptor(properties));
                created.CanSeek = true;
                created.BufferTime = TimeSpan.Zero;
                double duration = core.DeclaredDuration;
                if (duration > 0 && !double.IsInfinity(duration)) created.Duration = TimeSpan.FromSeconds(duration);
                created.Starting += OnStarting;
                created.SampleRequested += OnSampleRequested;
                createdItem = new MediaPlaybackItem(MediaSource.CreateFromMediaStreamSource(created));
                source = created;
                item = createdItem;
                silent = false;
                sourceTrack = track;
                sourceVideo = video;
                videoWaitSince = DateTime.MinValue;
                startAt = at;
                nextTime = at;
                nextTimeV = at;
                if (video != null) log("I", "video " + video.Codec + " " + video.Width + "x" + video.Height);
                play = wantPlay;
                speed = rate;
                log("I", "source " + track.Codec + " " + track.SampleRate + " Hz x" + track.Channels + " at " + at.ToString("F2") + " s, play=" + play);
            }
            if (deferral != null) Try(() => deferral.Complete());
            Raise(VideoChanged);
            ApplyDisplay(createdItem);
            Try(() =>
            {
                player.IsLoopingEnabled = false;
                player.Source = createdItem;
                if (Math.Abs(speed - 1.0) > 0.001) player.PlaybackSession.PlaybackRate = speed;
                if (play) player.Play();
            });
        }

        private void OnStarting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args)
        {
            lock (gate)
            {
                if (sender != source) return;
                var asked = args.Request.StartPosition;
                double at;
                if (!started)
                {
                    // First start: begin where the page's clock already is (a resume position).
                    at = asked.HasValue && asked.Value.TotalSeconds > 0.01 ? asked.Value.TotalSeconds : startAt;
                    started = true;
                }
                else at = asked.HasValue ? asked.Value.TotalSeconds : nextTime;
                nextTime = at;
                last = null;
                nextTimeV = at;
                lastV = null;
                args.Request.SetActualStartPosition(TimeSpan.FromSeconds(at));
            }
            FulfilPending();
        }

        private void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
        {
            if (args.Request.StreamDescriptor is VideoStreamDescriptor) { OnVideoRequested(sender, args); return; }
            MediaSample sample;
            MediaStreamSourceSampleRequestDeferral stale = null;
            lock (gate)
            {
                if (sender != source) return;
                sample = TakeNextLocked();
                if (sample == null && !AtEndLocked())
                {
                    // Nothing buffered here yet: hold the request until the page appends more.
                    stale = pendingDeferral;
                    pending = args.Request;
                    pendingDeferral = args.Request.GetDeferral();
                }
            }
            if (stale != null) Try(() => stale.Complete());
            if (sample != null) args.Request.Sample = Wrap(sample);
        }

        private void OnVideoRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
        {
            MediaSample sample;
            MediaStreamSourceSampleRequestDeferral stale = null;
            lock (gate)
            {
                if (sender != source) return;
                sample = TakeNextVideoLocked();
                if (sample == null && !VideoAtEndLocked())
                {
                    stale = pendingDeferralV;
                    pendingV = args.Request;
                    pendingDeferralV = args.Request.GetDeferral();
                }
            }
            if (stale != null) Try(() => stale.Complete());
            if (sample != null) args.Request.Sample = WrapVideo(sample);
        }

        private void FulfilPendingVideo()
        {
            MediaStreamSourceSampleRequest request;
            MediaStreamSourceSampleRequestDeferral deferral;
            MediaSample sample;
            lock (gate)
            {
                if (pendingV == null) return;
                sample = TakeNextVideoLocked();
                if (sample == null && !VideoAtEndLocked()) return;
                request = pendingV;
                deferral = pendingDeferralV;
                pendingV = null;
                pendingDeferralV = null;
            }
            Try(() =>
            {
                if (sample != null) request.Sample = WrapVideo(sample);
                deferral.Complete();
            });
        }

        // Frames go out in decode order; after a start or a seek the first one is the key frame at or before the playhead.
        private MediaSample TakeNextVideoLocked()
        {
            var buffer = core.VideoTrack;
            MediaSample sample = lastV != null ? buffer.NextAfter(lastV) : null;
            if (sample == null) sample = buffer.At(buffer.IndexAt(nextTimeV));
            if (sample == null) return null;
            if (lastV != null && sample.Dts <= lastV.Dts + 1e-5) return null;
            if (lastV == null && !sample.Sync) return null;
            lastV = sample;
            nextTimeV = sample.Dts + sample.Duration;
            return sample;
        }

        private bool VideoAtEndLocked()
        {
            if (core.StreamEnded) return true;
            double duration = core.DeclaredDuration;
            return duration > 0 && nextTimeV >= duration - 0.3;
        }

        private static MediaStreamSample WrapVideo(MediaSample sample)
        {
            var wrapped = MediaStreamSample.CreateFromBuffer(H264.ToByteStream(sample).AsBuffer(), TimeSpan.FromSeconds(Math.Max(0, sample.Pts)));
            wrapped.DecodeTimestamp = TimeSpan.FromSeconds(Math.Max(0, sample.Dts));
            wrapped.Duration = TimeSpan.FromSeconds(sample.Duration);
            wrapped.KeyFrame = sample.Sync;
            return wrapped;
        }

        private void FulfilPending()
        {
            FulfilPendingVideo();
            MediaStreamSourceSampleRequest request;
            MediaStreamSourceSampleRequestDeferral deferral;
            MediaSample sample;
            lock (gate)
            {
                if (pending == null) return;
                sample = TakeNextLocked();
                if (sample == null && !AtEndLocked()) return;
                request = pending;
                deferral = pendingDeferral;
                pending = null;
                pendingDeferral = null;
            }
            Try(() =>
            {
                if (sample != null) request.Sample = Wrap(sample);
                deferral.Complete();
            });
        }

        private MediaSample TakeNextLocked()
        {
            var buffer = core.AudioTrack;
            MediaSample sample = last != null ? buffer.NextAfter(last) : null;
            if (sample == null) sample = buffer.At(buffer.IndexAt(nextTime));
            if (sample == null) return null;
            if (last != null && sample.Dts <= last.Dts + 1e-4) return null;
            last = sample;
            nextTime = sample.Dts + sample.Duration;
            return sample;
        }

        private bool AtEndLocked()
        {
            if (core.StreamEnded) return true;
            double duration = core.DeclaredDuration;
            return duration > 0 && nextTime >= duration - 0.3;
        }

        private static MediaStreamSample Wrap(MediaSample sample)
        {
            var wrapped = MediaStreamSample.CreateFromBuffer(sample.Data.AsBuffer(), TimeSpan.FromSeconds(sample.Pts));
            wrapped.Duration = TimeSpan.FromSeconds(sample.Duration);
            wrapped.KeyFrame = true;
            return wrapped;
        }

        private void OnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
        {
            string codec;
            bool quiet;
            lock (gate) { codec = sourceTrack != null ? sourceTrack.Codec : ""; quiet = source == null; }
            if (quiet) { log("W", "silence failed: " + args.Error + " " + args.ErrorMessage); return; }
            string detail = args.Error + " " + args.ErrorMessage + " 0x" + (args.ExtendedErrorCode != null ? args.ExtendedErrorCode.HResult.ToString("X8") : "0");
            log("W", "media failed (" + codec + "): " + detail);
            var handler = Failed;
            if (handler != null) handler(codec, detail);
        }

        // ---- lock screen / volume flyout ----

        public void SetNowPlaying(string newTitle, string newArtist, string newThumb, string videoId = null)
        {
            MediaPlaybackItem current;
            string key = (newThumb ?? "") + "|" + (videoId ?? "");
            bool same;
            lock (gate)
            {
                title = newTitle ?? "";
                artist = newArtist ?? "";
                same = thumb == key && thumbData != null;
                if (!same) thumbData = null;
                thumb = key;
                current = item ?? (silent ? silentItem : null);
            }
            if (current != null) ApplyDisplay(current);
            if (!same) { var loading = LoadThumbAsync(key, newThumb, videoId); }
        }

        // The system's own fetch of a web picture does not always come through; the app loads it and hands over the bytes.
        private async Task LoadThumbAsync(string key, string url, string videoId)
        {
            RandomAccessStreamReference loaded = null;
            try { loaded = await ArtCache.ReferenceAsync(url, videoId).ConfigureAwait(false); }
            catch (Exception error) { log("W", "cover: " + error.Message); }
            if (loaded == null) { log("W", "no cover for the lock screen: " + key); return; }
            MediaPlaybackItem current;
            lock (gate)
            {
                if (thumb != key) return;   // another song by now
                thumbData = loaded;
                current = item ?? (silent ? silentItem : null);
            }
            if (current != null) ApplyDisplay(current);
        }

        private void ApplyDisplay(MediaPlaybackItem target)
        {
            string showTitle, showArtist;
            RandomAccessStreamReference showThumb;
            lock (gate)
            {
                showTitle = title;
                showArtist = artist;
                showThumb = thumbData;
            }
            Try(() =>
            {
                var display = target.GetDisplayProperties();
                display.Type = MediaPlaybackType.Music;
                display.MusicProperties.Title = showTitle;
                display.MusicProperties.Artist = showArtist;
                display.Thumbnail = showThumb;
                target.ApplyDisplayProperties(display);
            });
        }

        private void Try(Action action)
        {
            try { action(); }
            catch (Exception error) { log("W", error.GetType().Name + ": " + error.Message); }
        }
    }
}
