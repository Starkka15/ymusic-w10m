// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The platform half of the Media Source host: hands the demuxed audio the player's JS buffered to
// the system decoder through a MediaStreamSource, and reports MediaPlayer's clock back as currentTime.
using System;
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

        public event Action PlayRequested;
        public event Action PauseRequested;
        public event Action NextRequested;
        public event Action PreviousRequested;
        /// <summary>The decoder gave up; the argument is the codec ("opus", "mp4a").</summary>
        public event Action<string, string> Failed;

        /// <param name="opusEnabled">Whether Opus is offered to the page right now.</param>
        /// <param name="log">(level, message).</param>
        public UwpMediaOutput(Func<bool> opusEnabled, Action<string, string> log)
        {
            this.opusEnabled = opusEnabled;
            this.log = log;
            player = new MediaPlayer { AutoPlay = false, AudioCategory = MediaPlayerAudioCategory.Media };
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

        public void Fed(bool audio)
        {
            if (!audio || core == null) return;
            bool create = false;
            lock (gate)
            {
                var track = core.AudioTrack.Track;
                if (track == null) return;
                if (source == null) create = true;
                else if (!SameFormat(track, sourceTrack))
                {
                    log("I", "audio format changed to " + track.Codec + ", rebuilding the source");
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
                wantPlay = false;
            }
            if (deferral != null) Try(() => deferral.Complete());
            if (had) Try(() => player.Source = null);
        }

        public void RestVideo(bool on) { }

        public bool VideoSize(out int width, out int height)
        {
            width = 0;
            height = 0;
            return false;
        }

        // Bits: 1 supported, 2 smooth, 4 power efficient.
        public int DecodingInfo(string contentType, int width, int height, double fps, double bitrate)
        {
            string type = (contentType ?? "").ToLowerInvariant();
            if (type.Contains("mp4a")) return 7;
            if (type.Contains("opus")) return opusEnabled() ? 7 : 0;
            // This build plays audio only, but YouTube's player still wants a video ladder to exist.
            if (type.Contains("avc1") || type.Contains("avc3")) return height <= 1080 && width <= 1920 ? 7 : 0;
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
                created = new MediaStreamSource(new AudioStreamDescriptor(properties)) { CanSeek = true, BufferTime = TimeSpan.Zero };
                double duration = core.DeclaredDuration;
                if (duration > 0 && !double.IsInfinity(duration)) created.Duration = TimeSpan.FromSeconds(duration);
                created.Starting += OnStarting;
                created.SampleRequested += OnSampleRequested;
                createdItem = new MediaPlaybackItem(MediaSource.CreateFromMediaStreamSource(created));
                source = created;
                item = createdItem;
                sourceTrack = track;
                startAt = at;
                nextTime = at;
                play = wantPlay;
                speed = rate;
                log("I", "source " + track.Codec + " " + track.SampleRate + " Hz x" + track.Channels + " at " + at.ToString("F2") + " s, play=" + play);
            }
            if (deferral != null) Try(() => deferral.Complete());
            ApplyDisplay(createdItem);
            Try(() =>
            {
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
                args.Request.SetActualStartPosition(TimeSpan.FromSeconds(at));
            }
            FulfilPending();
        }

        private void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
        {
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

        private void FulfilPending()
        {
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
            lock (gate) codec = sourceTrack != null ? sourceTrack.Codec : "";
            string detail = args.Error + " " + args.ErrorMessage + " 0x" + (args.ExtendedErrorCode != null ? args.ExtendedErrorCode.HResult.ToString("X8") : "0");
            log("W", "media failed (" + codec + "): " + detail);
            var handler = Failed;
            if (handler != null) handler(codec, detail);
        }

        // ---- lock screen / volume flyout ----

        public void SetNowPlaying(string newTitle, string newArtist, string newThumb)
        {
            MediaPlaybackItem current;
            lock (gate)
            {
                title = newTitle ?? "";
                artist = newArtist ?? "";
                thumb = newThumb;
                current = item;
            }
            if (current != null) ApplyDisplay(current);
        }

        private void ApplyDisplay(MediaPlaybackItem target)
        {
            string showTitle, showArtist, showThumb;
            lock (gate)
            {
                showTitle = title;
                showArtist = artist;
                showThumb = thumb;
            }
            Try(() =>
            {
                var display = target.GetDisplayProperties();
                display.Type = MediaPlaybackType.Music;
                display.MusicProperties.Title = showTitle;
                display.MusicProperties.Artist = showArtist;
                Uri uri;
                if (!string.IsNullOrEmpty(showThumb) && Uri.TryCreate(showThumb, UriKind.Absolute, out uri))
                    display.Thumbnail = RandomAccessStreamReference.CreateFromUri(uri);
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
