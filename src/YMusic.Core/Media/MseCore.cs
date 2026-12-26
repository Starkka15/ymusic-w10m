// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The Media Source host the player bundle drives through the __mse* natives. The semantics follow
// YMusicV4's C host (mse/native/mse_host.c); decoding and the clock belong to an IMediaOutput.
using System;
using YMusic.Core.Engine;

namespace YMusic.Core.Media
{
    /// <summary>The platform side: pulls samples from the buffers, plays them, and owns the clock.</summary>
    public interface IMediaOutput
    {
        /// <summary>Media time of what is being heard, in seconds.</summary>
        double Position { get; }
        /// <summary>True while it wants to play but has run out of buffered samples.</summary>
        bool Starving { get; }
        void Play();
        void Pause();
        void Seek(double seconds);
        /// <summary>New samples, a new init segment, or removed ranges: re-check what can be played.</summary>
        void Fed(bool audio);
        void SetRate(double rate);
        /// <summary>A new load: drop everything.</summary>
        void Reset();
        void RestVideo(bool on);
        bool VideoSize(out int width, out int height);
        int DecodingInfo(string contentType, int width, int height, double fps, double bitrate);
    }

    public sealed class MseCore : IMseHost
    {
        private const long AudioQuota = 12L * 1024 * 1024;
        private const long VideoQuota = 48L * 1024 * 1024;
        private const double KeepBehind = 30.0;

        private readonly object gate = new object();
        private readonly IMediaOutput output;
        private readonly Action<string> log;
        private double duration;
        private bool playing;
        private bool endOfStream;
        private double rate = 1.0;
        private double trimmedAt;

        public MseCore(IMediaOutput output, Action<string> log)
        {
            this.output = output;
            this.log = log;
            AudioTrack = new TrackBuffer(true);
            VideoTrack = new TrackBuffer(false);
        }

        public TrackBuffer AudioTrack { get; }
        public TrackBuffer VideoTrack { get; }
        /// <summary>endOfStream() was called and nothing was appended since.</summary>
        public bool StreamEnded { get { lock (gate) return endOfStream; } }
        /// <summary>The largest duration the page declared; 0 when unknown.</summary>
        public double DeclaredDuration { get { lock (gate) return duration; } }

        private TrackBuffer Of(bool audio) { return audio ? AudioTrack : VideoTrack; }

        public double CurrentTime
        {
            get { return output.Position; }
            set
            {
                double target = value < 0 ? 0 : value;
                if (Math.Abs(target - output.Position) < 0.05) return;
                output.Seek(target);
            }
        }

        public double Duration
        {
            get
            {
                lock (gate)
                {
                    if (duration > 0) return duration;
                }
                return Math.Max(AudioTrack.LastEnd(), VideoTrack.LastEnd());
            }
            set
            {
                lock (gate)
                {
                    if (value <= 0 || double.IsNaN(value)) duration = 0;
                    else if (value > duration && !double.IsInfinity(value)) duration = value;
                }
            }
        }

        public bool Paused { get { lock (gate) return !playing; } }

        public int ReadyState
        {
            get
            {
                if (output.Starving) return 2;
                return Math.Max(AudioTrack.LastEnd(), VideoTrack.LastEnd()) > 0 ? 4 : 1;
            }
        }

        public void Play()
        {
            lock (gate) playing = true;
            output.Play();
        }

        public void Pause()
        {
            lock (gate) playing = false;
            output.Pause();
        }

        public void Reset()
        {
            lock (gate)
            {
                playing = false;
                endOfStream = false;
                duration = 0;
                trimmedAt = 0;
            }
            AudioTrack.Clear();
            VideoTrack.Clear();
            output.Reset();
        }

        public bool Append(bool audio, byte[] data, double timestampOffset, double windowStart, double windowEnd)
        {
            if (data.Length == 0) return true;
            try
            {
                Of(audio).Append(data, timestampOffset, windowStart, windowEnd);
            }
            catch (Fmp4Exception error)
            {
                if (log != null) log("append failed a=" + (audio ? 1 : 0) + ": " + error.Message);
                return false;
            }
            lock (gate) endOfStream = false;
            output.Fed(audio);
            Trim();
            return true;
        }

        // Played media this far behind the playhead leaves the buffer; a backward seek past it refetches.
        private void Trim()
        {
            double clock = output.Position;
            double before = clock - KeepBehind;
            if (before <= 0) return;
            lock (gate)
            {
                if (clock >= trimmedAt && clock - trimmedAt < 5.0) return;
                trimmedAt = clock;
            }
            AudioTrack.EvictBefore(before, long.MaxValue);
            VideoTrack.EvictBefore(before, long.MaxValue);
        }

        public void Remove(bool audio, double start, double end)
        {
            Of(audio).Remove(start, end);
            output.Fed(audio);
        }

        public void Abort(bool audio)
        {
            Of(audio).Abort();
        }

        public double[] Buffered(bool audio)
        {
            return Of(audio).Buffered();
        }

        public bool VideoSize(out int width, out int height)
        {
            return output.VideoSize(out width, out height);
        }

        public void ChangeType(bool audio)
        {
            Of(audio).Abort();
        }

        public void RestVideo(bool on)
        {
            output.RestVideo(on);
        }

        public void SetSpeed(double speed, double tempo)
        {
            if (speed < 0.25) speed = 0.25;
            if (speed > 4) speed = 4;
            lock (gate) rate = speed;
            output.SetRate(speed);
        }

        public double PlaybackRate { get { lock (gate) return rate; } }

        public bool Ended
        {
            get
            {
                double last = AudioTrack.LastEnd();
                if (last <= 0) last = VideoTrack.LastEnd();
                if (last <= 0) return false;
                if (output.Position + 0.25 < last) return false;
                bool eos;
                double declared;
                lock (gate)
                {
                    eos = endOfStream;
                    declared = duration;
                }
                // An audio-only VOD may never get endOfStream(): reaching the declared duration counts too.
                bool nearDuration = declared > 0 && last + 1.5 >= declared && last <= declared + 0.75;
                return eos || nearDuration;
            }
        }

        public void EndOfStream()
        {
            lock (gate) endOfStream = true;
            output.Fed(true);
        }

        public bool PrepareAppend(bool audio, int bytes)
        {
            if (bytes <= 0) return true;
            var track = Of(audio);
            long cap = audio ? AudioQuota : VideoQuota;
            if (track.Bytes + bytes <= cap) return true;
            double clock = output.Position;
            track.EvictBefore(clock - 1.0, track.Bytes + bytes - cap);
            if (track.Bytes + bytes <= cap) return true;
            track.EvictAhead(clock + 1.0, track.Bytes + bytes - cap);
            if (track.Bytes + bytes <= cap) return true;
            if (log != null) log("quota a=" + (audio ? 1 : 0) + " have=" + track.Bytes + " need=" + bytes + " clock=" + clock.ToString("F3"));
            return false;
        }

        public void SetPitch(double pitch)
        {
        }

        public int DecodingInfo(string contentType, int width, int height, double fps, double bitrate)
        {
            return output.DecodingInfo(contentType, width, height, fps, bitrate);
        }

        public void VideoQuality(out int total, out int dropped)
        {
            total = 0;
            dropped = 0;
        }
    }
}
