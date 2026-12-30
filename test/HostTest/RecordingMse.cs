// A media output with no decoder: a wall clock that advances while audio is buffered under it.
using System;
using System.Diagnostics;
using System.IO;
using YMusic.Core.Engine;
using YMusic.Core.Media;

namespace HostTest
{
    internal sealed class RecordingMse : IMseHost, IMediaOutput
    {
        private readonly MseCore core;
        private readonly Action<string, string, string> sink;
        private readonly string directory;
        private readonly Stopwatch watch = new Stopwatch();
        private readonly object gate = new object();
        private double basePosition;
        private bool playing;
        private long audioBytes, videoBytes;
        private int audioAppends, videoAppends;
        private FileStream audioFile;

        public RecordingMse(string directory, Action<string, string, string> sink)
        {
            this.directory = directory;
            this.sink = sink;
            Directory.CreateDirectory(directory);
            core = new MseCore(this, message => sink("W", "mse", message));
        }

        public string Summary()
        {
            var a = core.AudioTrack.Buffered();
            var t = core.AudioTrack.Track;
            return "MSE: audio appends=" + audioAppends + " bytes=" + audioBytes + " video appends=" + videoAppends + " bytes=" + videoBytes
                + " audioBuffered=[" + string.Join(",", Array.ConvertAll(a, x => x.ToString("F2"))) + "]"
                + (t != null ? " codec=" + t.Codec + " rate=" + t.SampleRate + " ch=" + t.Channels + " delay=" + t.CodecDelay.ToString("F4") + " private=" + BitConverter.ToString(t.CodecPrivate) : "")
                + " position=" + Position.ToString("F2") + " duration=" + core.Duration.ToString("F2");
        }

        // ---- IMediaOutput ----
        public double Position
        {
            get
            {
                lock (gate)
                {
                    double position = basePosition + (playing ? watch.Elapsed.TotalSeconds : 0);
                    double end = core == null ? 0 : core.AudioTrack.BufferedEndAt(basePosition);
                    if (double.IsNaN(end)) return basePosition;
                    return Math.Min(position, end);
                }
            }
        }
        public bool Starving { get { return false; } }
        void IMediaOutput.Play() { lock (gate) { if (!playing) { playing = true; watch.Restart(); } } sink("I", "mse", "play"); }
        void IMediaOutput.Pause() { double p = Position; lock (gate) { basePosition = p; playing = false; watch.Reset(); } sink("I", "mse", "pause"); }
        public void Seek(double seconds) { lock (gate) { basePosition = seconds; if (playing) watch.Restart(); } sink("I", "mse", "seek " + seconds); }
        public void Fed(bool audio) { }
        public void SetRate(double rate) { }
        void IMediaOutput.Reset() { lock (gate) { basePosition = 0; playing = false; watch.Reset(); } sink("I", "mse", "reset"); }
        void IMediaOutput.RestVideo(bool on) { sink("I", "mse", "restVideo " + on); }
        bool IMediaOutput.VideoSize(out int width, out int height) { width = 0; height = 0; return false; }
        int IMediaOutput.DecodingInfo(string contentType, int width, int height, double fps, double bitrate)
        {
            bool ok = contentType.Contains("mp4a") || contentType.Contains("avc1") || contentType.Contains("opus");
            sink("I", "mse", "decodingInfo " + contentType + " " + width + "x" + height + " -> " + ok);
            return ok ? 7 : 0;
        }

        // ---- IMseHost: everything goes to the core, with the appends recorded ----
        public double CurrentTime { get { return core.CurrentTime; } set { core.CurrentTime = value; } }
        public double Duration { get { return core.Duration; } set { sink("I", "mse", "setDuration " + value); core.Duration = value; } }
        public bool Paused { get { return core.Paused; } }
        public int ReadyState { get { return core.ReadyState; } }
        public void Play() { core.Play(); }
        public void Pause() { core.Pause(); }
        public void Reset() { core.Reset(); }
        public bool Append(bool audio, byte[] data, double timestampOffset, double windowStart, double windowEnd)
        {
            if (audio)
            {
                audioAppends++;
                audioBytes += data.Length;
                if (audioFile == null) audioFile = new FileStream(Path.Combine(directory, "audio.bin"), FileMode.Create);
                audioFile.Write(data, 0, data.Length);
                audioFile.Flush();
            }
            else { videoAppends++; videoBytes += data.Length; }
            bool ok = core.Append(audio, data, timestampOffset, windowStart, windowEnd);
            sink("I", "mse", "append a=" + (audio ? 1 : 0) + " bytes=" + data.Length + " tsOff=" + timestampOffset + " ok=" + ok
                + " end=" + (audio ? core.AudioTrack : core.VideoTrack).LastEnd().ToString("F2"));
            return ok;
        }
        public YMusic.Core.Media.MseCore Core { get { return core; } }
        public void Remove(bool audio, double start, double end) { sink("I", "mse", "remove a=" + audio + " " + start + ".." + end); core.Remove(audio, start, end); }
        public void Abort(bool audio) { core.Abort(audio); }
        public double[] Buffered(bool audio) { return core.Buffered(audio); }
        public bool VideoSize(out int width, out int height) { return core.VideoSize(out width, out height); }
        public void ChangeType(bool audio) { sink("I", "mse", "changeType a=" + audio); core.ChangeType(audio); }
        public void RestVideo(bool on) { core.RestVideo(on); }
        public void SetSpeed(double speed, double tempo) { core.SetSpeed(speed, tempo); }
        public double PlaybackRate { get { return core.PlaybackRate; } }
        public bool Ended { get { return core.Ended; } }
        public void EndOfStream() { sink("I", "mse", "endOfStream"); core.EndOfStream(); }
        public bool PrepareAppend(bool audio, int bytes) { return core.PrepareAppend(audio, bytes); }
        public void SetPitch(double pitch) { }
        public int DecodingInfo(string contentType, int width, int height, double fps, double bitrate) { return core.DecodingInfo(contentType, width, height, fps, bitrate); }
        public void VideoQuality(out int total, out int dropped) { core.VideoQuality(out total, out dropped); }
    }
}
