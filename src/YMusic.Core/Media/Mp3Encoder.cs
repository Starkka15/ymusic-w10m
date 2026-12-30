// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// PCM (a 16-bit WAV file) to MP3 with LAME (ymlame.dll, built by tools/build-lame.sh), in upstream's
// three encodings, with an ID3v2.3 tag (title, artist, the video id as composer, cover).
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace YMusic.Core.Media
{
    public static class Mp3Encoder
    {
        private const string Dll = "ymlame.dll";
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr lame_init();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int lame_set_in_samplerate(IntPtr lame, int rate);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int lame_set_num_channels(IntPtr lame, int channels);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int lame_set_quality(IntPtr lame, int quality);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int lame_set_VBR(IntPtr lame, int mode);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int lame_set_VBR_q(IntPtr lame, int quality);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int lame_set_VBR_mean_bitrate_kbps(IntPtr lame, int kbps);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern void lame_set_write_id3tag_automatic(IntPtr lame, int on);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int lame_set_bWriteVbrTag(IntPtr lame, int on);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int lame_init_params(IntPtr lame);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int lame_encode_buffer_interleaved(IntPtr lame, short[] pcm, int frames, byte[] output, int size);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int lame_encode_buffer(IntPtr lame, short[] left, short[] right, int frames, byte[] output, int size);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int lame_encode_flush(IntPtr lame, byte[] output, int size);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int lame_get_lametag_frame(IntPtr lame, byte[] output, int size);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int lame_close(IntPtr lame);

        private const int VbrAbr = 3, VbrMtrh = 4;

        /// <summary>Upstream's Mp3Encoding: save = ABR 128, medium = VBR V0 (about 256), best = ABR 320.</summary>
        public static int Kbps(string quality) { return quality == "save" ? 128 : quality == "medium" ? 256 : 320; }

        /// <param name="progress">0..1 of the encoding.</param>
        public static void Encode(string wavePath, string targetPath, string quality, string title, string artist, string videoId, byte[] cover, Action<double> progress, CancellationToken cancel)
        {
            using (var input = new FileStream(wavePath, FileMode.Open, FileAccess.Read))
            using (var reader = new BinaryReader(input))
            {
                int rate, channels, bits;
                long dataLength = ReadWaveHeader(reader, out rate, out channels, out bits);
                if (bits != 16 || channels < 1 || channels > 2) throw new IOException("Unexpected decoded audio (" + bits + " bit, " + channels + " channels).");
                IntPtr lame = lame_init();
                if (lame == IntPtr.Zero) throw new IOException("The MP3 encoder did not start.");
                try
                {
                    lame_set_in_samplerate(lame, rate);
                    lame_set_num_channels(lame, channels);
                    lame_set_quality(lame, 2);
                    if (quality == "medium") { lame_set_VBR(lame, VbrMtrh); lame_set_VBR_q(lame, 0); }
                    else { lame_set_VBR(lame, VbrAbr); lame_set_VBR_mean_bitrate_kbps(lame, Kbps(quality)); }
                    lame_set_bWriteVbrTag(lame, 1);
                    lame_set_write_id3tag_automatic(lame, 0);
                    if (lame_init_params(lame) < 0) throw new IOException("The MP3 encoder refused these settings.");
                    using (var output = new FileStream(targetPath, FileMode.Create, FileAccess.ReadWrite))
                    {
                        byte[] tag = Id3(title, artist, videoId, cover);
                        output.Write(tag, 0, tag.Length);
                        long audioStart = output.Position;
                        const int Frames = 8192;
                        var bytes = new byte[Frames * channels * 2];
                        var pcm = new short[Frames * channels];
                        var mp3 = new byte[Frames * 5 / 4 + 7200 + 16384];
                        long left = dataLength, total = Math.Max(1, dataLength);
                        while (left > 0)
                        {
                            cancel.ThrowIfCancellationRequested();
                            int want = (int)Math.Min(bytes.Length, left);
                            int got = input.Read(bytes, 0, want);
                            if (got <= 0) break;
                            left -= got;
                            int frames = got / (channels * 2);
                            Buffer.BlockCopy(bytes, 0, pcm, 0, frames * channels * 2);
                            int written = channels == 2 ? lame_encode_buffer_interleaved(lame, pcm, frames, mp3, mp3.Length) : lame_encode_buffer(lame, pcm, null, frames, mp3, mp3.Length);
                            if (written < 0) throw new IOException("MP3 encoding failed (" + written + ").");
                            output.Write(mp3, 0, written);
                            if (progress != null) progress((double)(total - left) / total);
                        }
                        int tail = lame_encode_flush(lame, mp3, mp3.Length);
                        if (tail > 0) output.Write(mp3, 0, tail);
                        // The first frame was a placeholder for the VBR header; now that the totals are known, fill it in.
                        int header = lame_get_lametag_frame(lame, mp3, mp3.Length);
                        if (header > 0 && header <= mp3.Length) { output.Position = audioStart; output.Write(mp3, 0, header); }
                    }
                }
                finally { lame_close(lame); }
            }
        }

        /// <summary>Leaves the stream at the first sample; returns the byte length of the samples.</summary>
        private static long ReadWaveHeader(BinaryReader reader, out int rate, out int channels, out int bits)
        {
            rate = channels = bits = 0;
            if (new string(reader.ReadChars(4)) != "RIFF") throw new IOException("Not a WAV file.");
            reader.ReadUInt32();
            if (new string(reader.ReadChars(4)) != "WAVE") throw new IOException("Not a WAV file.");
            while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
            {
                string id = new string(reader.ReadChars(4));
                long size = reader.ReadUInt32();
                if (id == "fmt ")
                {
                    reader.ReadUInt16();
                    channels = reader.ReadUInt16();
                    rate = (int)reader.ReadUInt32();
                    reader.ReadUInt32();
                    reader.ReadUInt16();
                    bits = reader.ReadUInt16();
                    reader.BaseStream.Position += size - 16;
                }
                else if (id == "data")
                {
                    long rest = reader.BaseStream.Length - reader.BaseStream.Position;
                    return size == 0 || size > rest ? rest : size;
                }
                else reader.BaseStream.Position += size + (size & 1);
            }
            throw new IOException("The decoded audio has no samples.");
        }

        // ---- ID3v2.3 ----

        private static byte[] Id3(string title, string artist, string videoId, byte[] cover)
        {
            var frames = new MemoryStream();
            TextFrame(frames, "TIT2", title);
            TextFrame(frames, "TPE1", artist);
            // Upstream keeps the video id in the composer tag; the library scan reads it back from there.
            TextFrame(frames, "TCOM", videoId);
            if (cover != null && cover.Length > 0)
            {
                var body = new MemoryStream();
                body.WriteByte(0);
                byte[] mime = Encoding.ASCII.GetBytes(cover.Length > 3 && cover[0] == 0x89 ? "image/png" : "image/jpeg");
                body.Write(mime, 0, mime.Length);
                body.WriteByte(0);
                body.WriteByte(3);      // front cover
                body.WriteByte(0);      // empty description
                body.Write(cover, 0, cover.Length);
                Frame(frames, "APIC", body.ToArray());
            }
            byte[] payload = frames.ToArray();
            var tag = new MemoryStream();
            tag.Write(new byte[] { (byte)'I', (byte)'D', (byte)'3', 3, 0, 0 }, 0, 6);
            int size = payload.Length;
            tag.Write(new[] { (byte)((size >> 21) & 0x7F), (byte)((size >> 14) & 0x7F), (byte)((size >> 7) & 0x7F), (byte)(size & 0x7F) }, 0, 4);
            tag.Write(payload, 0, payload.Length);
            return tag.ToArray();
        }

        private static void TextFrame(Stream into, string id, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            var body = new List<byte> { 1, 0xFF, 0xFE };      // UTF-16 with a byte order mark
            body.AddRange(Encoding.Unicode.GetBytes(text));
            Frame(into, id, body.ToArray());
        }

        private static void Frame(Stream into, string id, byte[] body)
        {
            byte[] name = Encoding.ASCII.GetBytes(id);
            into.Write(name, 0, 4);
            into.Write(new[] { (byte)(body.Length >> 24), (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length }, 0, 4);
            into.WriteByte(0);
            into.WriteByte(0);
            into.Write(body, 0, body.Length);
        }
    }
}
