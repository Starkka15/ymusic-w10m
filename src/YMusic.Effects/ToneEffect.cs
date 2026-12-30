// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The sound settings as an audio effect on the system's players: YMusicV4's own audio_fx.c
// (ten-band equalizer, bass, virtualizer, preamp with its limiter, and pitch) runs on the
// decoded sound of both the streaming player and the file player.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.Media;
using Windows.Media.Effects;
using Windows.Media.MediaProperties;

namespace YMusic.Effects
{
    /// <summary>The sound settings every running effect follows. Set from the app; read on the audio thread.</summary>
    public static class Tone
    {
        internal static readonly object Gate = new object();
        internal static float[] Bands = new float[10];
        internal static float BassDb, PreampDb;
        internal static float Width = 1f, Pitch = 1f;
        internal static int Version;
        internal static volatile bool Neutral = true;
        internal static volatile int Failures;

        /// <param name="bandsDb">Ten bands (31 Hz to 16 kHz), each -12..12 dB.</param>
        /// <param name="width">Stereo width: 1 is unchanged, 0 mono, 2 widest.</param>
        /// <param name="pitch">1 is unchanged; 0.5 an octave down, 2 an octave up.</param>
        public static void Set([ReadOnlyArray] float[] bandsDb, float bassDb, float width, float preampDb, float pitch)
        {
            lock (Gate)
            {
                bool flat = true;
                for (int i = 0; i < Bands.Length; i++)
                {
                    Bands[i] = bandsDb != null && i < bandsDb.Length ? bandsDb[i] : 0f;
                    if (Math.Abs(Bands[i]) >= 0.05f) flat = false;
                }
                BassDb = bassDb;
                Width = width;
                PreampDb = preampDb;
                Pitch = pitch <= 0 ? 1f : pitch;
                Neutral = flat && Math.Abs(bassDb) < 0.05f && Math.Abs(width - 1f) < 0.02f && Math.Abs(preampDb) < 0.05f && Math.Abs(Pitch - 1f) < 0.005f;
                Version++;
            }
        }

        /// <summary>How many times an effect could not run (the sound then passes through unchanged).</summary>
        public static int FailureCount { get { return Failures; } }
    }

    [ComImport]
    [Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal unsafe interface IMemoryBufferByteAccess
    {
        void GetBuffer(out byte* buffer, out uint capacity);
    }

    public sealed class ToneEffect : IBasicAudioEffect
    {
        [DllImport("ymqjs.dll", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr audio_fx_create();
        [DllImport("ymqjs.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void audio_fx_destroy(IntPtr fx);
        [DllImport("ymqjs.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void audio_fx_reset(IntPtr fx);
        [DllImport("ymqjs.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void audio_fx_set_rate(IntPtr fx, int rate);
        [DllImport("ymqjs.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void audio_fx_set_eq(IntPtr fx, float[] bandsDb);
        [DllImport("ymqjs.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void audio_fx_set_bass(IntPtr fx, float db);
        [DllImport("ymqjs.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void audio_fx_set_virtualizer(IntPtr fx, float width);
        [DllImport("ymqjs.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void audio_fx_set_preamp(IntPtr fx, float db);
        [DllImport("ymqjs.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void audio_fx_set_speed(IntPtr fx, float speed);
        [DllImport("ymqjs.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void audio_fx_set_pitch(IntPtr fx, float pitch);
        [DllImport("ymqjs.dll", CallingConvention = CallingConvention.Cdecl)] private static extern unsafe void audio_fx_color(IntPtr fx, short* samples, int frames, int channels);
        [DllImport("ymqjs.dll", CallingConvention = CallingConvention.Cdecl)] private static extern unsafe int audio_fx_stretch(IntPtr fx, short* input, int inputFrames, short* output, int outputCapacity, int channels);

        private IntPtr fx;
        private int rate = 48000, channels = 2, applied = -1;
        private float pitch = 1f;
        private bool broken;
        private short[] work = new short[0], stretched = new short[0], fifo = new short[0];
        private int fifoCount;

        public bool UseInputFrameForOutput { get { return true; } }
        public bool TimeIndependent { get { return false; } }

        public IReadOnlyList<AudioEncodingProperties> SupportedEncodingProperties
        {
            get
            {
                var list = new List<AudioEncodingProperties>();
                foreach (uint sampleRate in new uint[] { 48000, 44100 })
                    foreach (uint count in new uint[] { 2, 1 })
                    {
                        var properties = AudioEncodingProperties.CreatePcm(sampleRate, count, 32);
                        properties.Subtype = MediaEncodingSubtypes.Float;
                        list.Add(properties);
                    }
                return list;
            }
        }

        public void SetEncodingProperties(AudioEncodingProperties encodingProperties)
        {
            rate = (int)encodingProperties.SampleRate;
            channels = (int)encodingProperties.ChannelCount;
            applied = -1;
            fifoCount = 0;
            if (fx != IntPtr.Zero) { audio_fx_set_rate(fx, rate); audio_fx_reset(fx); }
        }

        public void SetProperties(IPropertySet configuration) { }

        public void DiscardQueuedFrames()
        {
            fifoCount = 0;
            if (fx != IntPtr.Zero) audio_fx_reset(fx);
        }

        public void Close(MediaEffectClosedReason reason)
        {
            if (fx != IntPtr.Zero) { audio_fx_destroy(fx); fx = IntPtr.Zero; }
        }

        private void Apply()
        {
            if (fx == IntPtr.Zero)
            {
                fx = audio_fx_create();
                if (fx == IntPtr.Zero) { broken = true; return; }
                audio_fx_set_rate(fx, rate);
                audio_fx_set_speed(fx, 1f);
            }
            float[] bands = new float[10];
            float bass, width, preamp;
            lock (Tone.Gate)
            {
                Array.Copy(Tone.Bands, bands, 10);
                bass = Tone.BassDb; width = Tone.Width; preamp = Tone.PreampDb; pitch = Tone.Pitch;
                applied = Tone.Version;
            }
            audio_fx_set_eq(fx, bands);
            audio_fx_set_bass(fx, bass);
            audio_fx_set_virtualizer(fx, width);
            audio_fx_set_preamp(fx, preamp);
            audio_fx_set_pitch(fx, pitch);
        }

        public unsafe void ProcessFrame(ProcessAudioFrameContext context)
        {
            if (broken) return;
            // Nothing set and nothing still sounding from a pitch change: leave the sound untouched.
            if (Tone.Neutral && applied == Tone.Version && fifoCount == 0) return;
            if (channels < 1 || channels > 2) return;
            try
            {
                if (applied != Tone.Version) Apply();
                if (broken) return;
                using (AudioBuffer buffer = context.InputFrame.LockBuffer(AudioBufferAccessMode.ReadWrite))
                using (IMemoryBufferReference reference = buffer.CreateReference())
                {
                    byte* data;
                    uint capacity;
                    ((IMemoryBufferByteAccess)reference).GetBuffer(out data, out capacity);
                    int count = (int)buffer.Length / sizeof(float);
                    int frames = count / channels;
                    if (frames <= 0) return;
                    count = frames * channels;
                    float* samples = (float*)data;
                    if (work.Length < count) work = new short[count];
                    for (int i = 0; i < count; i++)
                    {
                        float value = samples[i] * 32767f;
                        work[i] = value > 32767f ? (short)32767 : value < -32768f ? (short)-32768 : (short)value;
                    }
                    fixed (short* pcm = work)
                    {
                        audio_fx_color(fx, pcm, frames, channels);
                        bool shifting = Math.Abs(pitch - 1f) >= 0.005f;
                        if (!shifting && fifoCount == 0)
                        {
                            for (int i = 0; i < count; i++) samples[i] = pcm[i] / 32768f;
                            return;
                        }
                        // Pitch: the stretcher gives back about as many frames as it takes, in uneven
                        // portions. A short queue evens them out so each frame goes back the same length.
                        int room = (frames + 4096) * channels;
                        if (stretched.Length < room) stretched = new short[room];
                        int produced;
                        fixed (short* output = stretched) produced = audio_fx_stretch(fx, pcm, frames, output, room / channels, channels);
                        Push(stretched, produced * channels);
                        int have = Math.Min(fifoCount, count);
                        // Early on the queue is short: lead with silence rather than a gap in the middle.
                        int lead = count - have;
                        for (int i = 0; i < lead; i++) samples[i] = 0f;
                        for (int i = 0; i < have; i++) samples[lead + i] = fifo[i] / 32768f;
                        Pop(have);
                        // Never let the queue run away (a quarter second is plenty).
                        int limit = rate / 4 * channels;
                        if (fifoCount > limit) Pop((fifoCount - limit / 2) / channels * channels);
                    }
                }
            }
            catch (Exception)
            {
                // A missing native library or an odd buffer must not stop playback: pass the sound through.
                broken = true;
                Tone.Failures++;
            }
        }

        private void Push(short[] source, int count)
        {
            if (count <= 0) return;
            if (fifo.Length < fifoCount + count) Array.Resize(ref fifo, (fifoCount + count) * 2);
            Array.Copy(source, 0, fifo, fifoCount, count);
            fifoCount += count;
        }

        private void Pop(int count)
        {
            if (count <= 0) return;
            if (count >= fifoCount) { fifoCount = 0; return; }
            Array.Copy(fifo, count, fifo, 0, fifoCount - count);
            fifoCount -= count;
        }
    }
}
