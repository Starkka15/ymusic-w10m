// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The vtable the bundle's __mse* natives call (quickjs/native/qjs_mse_vt.h), filled from C#.
using System;
using System.Runtime.InteropServices;

namespace YMusic.Core.Engine
{
    /// <summary>
    /// What the JS MediaSource / SourceBuffer / HTMLMediaElement stubs drive. Every call arrives
    /// synchronously on the engine thread and must not block on it.
    /// </summary>
    public interface IMseHost
    {
        double CurrentTime { get; set; }
        double Duration { get; set; }
        bool Paused { get; }
        /// <summary>HTMLMediaElement.readyState, 0..4.</summary>
        int ReadyState { get; }
        void Play();
        void Pause();
        void Reset();
        /// <summary>One appendBuffer: container bytes for the audio or the video SourceBuffer.</summary>
        bool Append(bool audio, byte[] data, double timestampOffset, double windowStart, double windowEnd);
        void Remove(bool audio, double start, double end);
        void Abort(bool audio);
        /// <summary>Buffered ranges as start,end pairs in seconds.</summary>
        double[] Buffered(bool audio);
        bool VideoSize(out int width, out int height);
        void ChangeType(bool audio);
        void RestVideo(bool on);
        void SetSpeed(double speed, double tempo);
        double PlaybackRate { get; }
        bool Ended { get; }
        void EndOfStream();
        /// <summary>True when <paramref name="bytes"/> more fit (after evicting played media).</summary>
        bool PrepareAppend(bool audio, int bytes);
        void SetPitch(double pitch);
        /// <summary>MediaCapabilities bits: 1 supported, 2 smooth, 4 powerEfficient; -1 = no table.</summary>
        int DecodingInfo(string contentType, int width, int height, double fps, double bitrate);
        void VideoQuality(out int total, out int dropped);
    }

    public sealed class MseVtable : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate double GetDouble(IntPtr h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetDouble(IntPtr h, double v);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetInt(IntPtr h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Act(IntPtr h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int AppendFn(IntPtr h, int audio, IntPtr p, int n, double ts, double ws, double we);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void RemoveFn(IntPtr h, int audio, double start, double end);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void TrackFn(IntPtr h, int audio);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int BufferedFn(IntPtr h, int audio, IntPtr pairs, int maxPairs);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int VideoSizeFn(IntPtr h, IntPtr w, IntPtr hgt);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SpeedFn(IntPtr h, double speed, double tempo);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int PrepareFn(IntPtr h, int audio, int n);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DecodingFn(IntPtr contentType, int w, int hgt, double fps, double bitrate);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void QualityFn(IntPtr h, IntPtr total, IntPtr dropped);

        private const int Slots = 24;
        // decoding_info carries no host pointer: the table is process-wide.
        private static IMseHost capsHost;

        private readonly IMseHost host;
        private readonly Delegate[] keep = new Delegate[Slots];
        private readonly Action<string> onError;

        public IntPtr Table { get; private set; }
        /// <summary>Any non-null value: the natives treat a null host as "no MSE session".</summary>
        public IntPtr Host { get { return new IntPtr(1); } }

        public MseVtable(IMseHost host, Action<string> onError)
        {
            this.host = host;
            this.onError = onError;
            capsHost = host;
            Table = Marshal.AllocHGlobal(IntPtr.Size * Slots);
            int slot = 0;
            Put(slot++, new GetDouble(h => Guard(() => host.CurrentTime, 0.0)));
            Put(slot++, new SetDouble((h, v) => Guard(() => host.CurrentTime = v)));
            Put(slot++, new GetDouble(h => Guard(() => host.Duration, double.NaN)));
            Put(slot++, new GetInt(h => Guard(() => host.Paused ? 1 : 0, 1)));
            Put(slot++, new GetInt(h => Guard(() => host.ReadyState, 0)));
            Put(slot++, new Act(h => Guard(() => host.Play())));
            Put(slot++, new Act(h => Guard(() => host.Pause())));
            Put(slot++, new Act(h => Guard(() => host.Reset())));
            Put(slot++, new AppendFn((h, audio, p, n, ts, ws, we) => Guard(() =>
            {
                var data = new byte[n];
                if (n > 0) Marshal.Copy(p, data, 0, n);
                return host.Append(audio != 0, data, ts, ws, we) ? 1 : 0;
            }, 0)));
            Put(slot++, new RemoveFn((h, audio, start, end) => Guard(() => host.Remove(audio != 0, start, end))));
            Put(slot++, new TrackFn((h, audio) => Guard(() => host.Abort(audio != 0))));
            Put(slot++, new SetDouble((h, v) => Guard(() => host.Duration = v)));
            Put(slot++, new BufferedFn((h, audio, pairs, maxPairs) => Guard(() =>
            {
                var ranges = host.Buffered(audio != 0) ?? new double[0];
                int count = Math.Min(ranges.Length / 2, maxPairs);
                if (count > 0) Marshal.Copy(ranges, 0, pairs, count * 2);
                return count;
            }, 0)));
            Put(slot++, new VideoSizeFn((h, w, hgt) => Guard(() =>
            {
                int width, height;
                if (!host.VideoSize(out width, out height)) return 0;
                Marshal.WriteInt32(w, width);
                Marshal.WriteInt32(hgt, height);
                return 1;
            }, 0)));
            Put(slot++, new TrackFn((h, audio) => Guard(() => host.ChangeType(audio != 0))));
            Put(slot++, new TrackFn((h, on) => Guard(() => host.RestVideo(on != 0))));
            Put(slot++, new SpeedFn((h, speed, tempo) => Guard(() => host.SetSpeed(speed, tempo))));
            Put(slot++, new GetDouble(h => Guard(() => host.PlaybackRate, 1.0)));
            Put(slot++, new GetInt(h => Guard(() => host.Ended ? 1 : 0, 0)));
            Put(slot++, new Act(h => Guard(() => host.EndOfStream())));
            Put(slot++, new PrepareFn((h, audio, n) => Guard(() => host.PrepareAppend(audio != 0, n) ? 1 : 0, 1)));
            Put(slot++, new SetDouble((h, v) => Guard(() => host.SetPitch(v))));
            Put(slot++, new DecodingFn((contentType, w, hgt, fps, bitrate) => Guard(() =>
            {
                var caps = capsHost;
                return caps == null ? -1 : caps.DecodingInfo(Utf8(contentType), w, hgt, fps, bitrate);
            }, -1)));
            Put(slot++, new QualityFn((h, total, dropped) => Guard(() =>
            {
                int t, d;
                host.VideoQuality(out t, out d);
                Marshal.WriteInt32(total, t);
                Marshal.WriteInt32(dropped, d);
            })));
        }

        private void Put(int slot, Delegate fn)
        {
            keep[slot] = fn;
            Marshal.WriteIntPtr(Table, slot * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(fn));
        }

        private static string Utf8(IntPtr p)
        {
            if (p == IntPtr.Zero) return "";
            int len = 0;
            while (Marshal.ReadByte(p, len) != 0) len++;
            var bytes = new byte[len];
            Marshal.Copy(p, bytes, 0, len);
            return System.Text.Encoding.UTF8.GetString(bytes, 0, len);
        }

        private T Guard<T>(Func<T> body, T fallback)
        {
            try { return body(); }
            catch (Exception error)
            {
                if (onError != null) onError(error.ToString());
                return fallback;
            }
        }

        private void Guard(Action body)
        {
            try { body(); }
            catch (Exception error)
            {
                if (onError != null) onError(error.ToString());
            }
        }

        public void Dispose()
        {
            if (Table != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(Table);
                Table = IntPtr.Zero;
            }
            if (ReferenceEquals(capsHost, host)) capsHost = null;
        }
    }
}
