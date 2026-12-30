// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// YouTube's Opus audio arrives in WebM; upstream saves it as Ogg Opus (stream-copied through
// FFmpeg). This does the same copy directly: the WebM demuxer's packets into Ogg pages (RFC 7845).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace YMusic.Core.Media
{
    public static class OggOpus
    {
        private static readonly uint[] Crc = BuildCrc();

        private static uint[] BuildCrc()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint r = i << 24;
                for (int j = 0; j < 8; j++) r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1;
                table[i] = r;
            }
            return table;
        }

        private sealed class Writer
        {
            private readonly Stream output;
            private readonly uint serial;
            private uint sequence;
            private readonly List<byte[]> packets = new List<byte[]>();
            private int segments, bytes;

            public Writer(Stream output, uint serial) { this.output = output; this.serial = serial; }

            public int Segments { get { return segments; } }
            public int Bytes { get { return bytes; } }

            public void Add(byte[] packet)
            {
                packets.Add(packet);
                segments += packet.Length / 255 + 1;
                bytes += packet.Length;
            }

            /// <summary>Writes the gathered packets as one page (every packet whole on its page).</summary>
            public void Flush(long granule, int flags)
            {
                if (packets.Count == 0) return;
                var page = new MemoryStream(27 + segments + bytes);
                var head = new BinaryWriter(page);
                head.Write(Encoding.ASCII.GetBytes("OggS"));
                head.Write((byte)0);
                head.Write((byte)flags);
                head.Write(granule);
                head.Write(serial);
                head.Write(sequence++);
                head.Write(0u);                         // checksum, filled in below
                head.Write((byte)segments);
                foreach (var packet in packets)
                {
                    int left = packet.Length;
                    while (left >= 255) { head.Write((byte)255); left -= 255; }
                    head.Write((byte)left);
                }
                foreach (var packet in packets) head.Write(packet);
                byte[] raw = page.ToArray();
                uint crc = 0;
                for (int i = 0; i < raw.Length; i++) crc = (crc << 8) ^ Crc[((crc >> 24) ^ raw[i]) & 0xFF];
                raw[22] = (byte)crc; raw[23] = (byte)(crc >> 8); raw[24] = (byte)(crc >> 16); raw[25] = (byte)(crc >> 24);
                output.Write(raw, 0, raw.Length);
                packets.Clear();
                segments = 0;
                bytes = 0;
            }
        }

        private static void Comment(BinaryWriter into, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            into.Write(bytes.Length);
            into.Write(bytes);
        }

        /// <summary>Copies the Opus audio of a WebM file into an Ogg Opus file with title, artist and video id tags.</summary>
        public static void FromWebm(Stream webm, Stream ogg, string title, string artist, string videoId)
        {
            var demuxer = new WebmDemuxer();
            var writer = new Writer(ogg, (uint)new Random().Next(1, int.MaxValue));
            TrackInfo track = null;
            bool headersOut = false;
            long granule = 0;
            int preSkip = 0;
            Action<TrackInfo> onInit = info => { if (track == null) track = info; };
            Action<MediaSample> onSample = sample =>
            {
                if (track == null || track.Codec != "opus") throw new IOException("That file has no Opus audio.");
                if (!headersOut)
                {
                    byte[] headPacket = track.CodecPrivate;
                    if (headPacket.Length < 19 || Encoding.ASCII.GetString(headPacket, 0, 8) != "OpusHead") throw new IOException("The Opus setup data is missing.");
                    preSkip = headPacket[10] | (headPacket[11] << 8);
                    writer.Add(headPacket);
                    writer.Flush(0, 2);                 // beginning of stream
                    var tags = new MemoryStream();
                    var tagWriter = new BinaryWriter(tags);
                    tagWriter.Write(Encoding.ASCII.GetBytes("OpusTags"));
                    Comment(tagWriter, "YMusic");
                    var comments = new List<string>();
                    if (!string.IsNullOrEmpty(title)) comments.Add("TITLE=" + title);
                    if (!string.IsNullOrEmpty(artist)) comments.Add("ARTIST=" + artist);
                    // Upstream keeps the video id in the composer tag.
                    if (!string.IsNullOrEmpty(videoId)) comments.Add("COMPOSER=" + videoId);
                    tagWriter.Write(comments.Count);
                    foreach (string comment in comments) Comment(tagWriter, comment);
                    writer.Add(tags.ToArray());
                    writer.Flush(0, 0);
                    granule = preSkip;
                    headersOut = true;
                }
                // About a second of audio per page, never past the page's 255 size slots.
                if (writer.Segments + sample.Data.Length / 255 + 1 > 255 || writer.Bytes > 48000) writer.Flush(granule, 0);
                writer.Add(sample.Data);
                granule += (long)Math.Round(WebmDemuxer.OpusDuration(sample.Data) * 48000);
            };
            var buffer = new byte[256 * 1024];
            int read;
            while ((read = webm.Read(buffer, 0, buffer.Length)) > 0)
            {
                var chunk = new byte[read];
                Buffer.BlockCopy(buffer, 0, chunk, 0, read);
                demuxer.Feed(chunk, onInit, onSample);
            }
            if (!headersOut) throw new IOException("No audio was found in that file.");
            writer.Flush(granule, 4);                   // end of stream
        }
    }
}
