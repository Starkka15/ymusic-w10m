// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// WebM (Matroska subset) parsing for Media Source appends: init segment (Info + Tracks), then clusters.
using System;
using System.Text;

namespace YMusic.Core.Media
{
    /// <summary>Incremental parser with the same contract as <see cref="Fmp4Demuxer"/>.</summary>
    public sealed class WebmDemuxer
    {
        private const uint IdEbml = 0x1A45DFA3, IdSegment = 0x18538067, IdInfo = 0x1549A966, IdTracks = 0x1654AE6B,
            IdCluster = 0x1F43B675, IdTimestampScale = 0x2AD7B1, IdTrackEntry = 0xAE, IdTrackType = 0x83,
            IdCodecId = 0x86, IdCodecPrivate = 0x63A2, IdCodecDelay = 0x56AA, IdDefaultDuration = 0x23E383,
            IdAudio = 0xE1, IdSamplingFrequency = 0xB5, IdChannels = 0x9F, IdVideo = 0xE0, IdPixelWidth = 0xB0,
            IdPixelHeight = 0xBA, IdTimestamp = 0xE7, IdSimpleBlock = 0xA3, IdBlockGroup = 0xA0, IdBlock = 0xA1,
            IdBlockDuration = 0x9B, IdReferenceBlock = 0xFB;

        private byte[] pending = new byte[0];
        private TrackInfo track;
        private ulong timestampScale = 1000000;   // nanoseconds per tick
        private double defaultDuration;           // seconds; 0 when the track declares none
        private ulong clusterTime;
        private MediaSample previous;             // its duration is corrected when the next block arrives

        public TrackInfo Track { get { return track; } }
        public bool HasPending { get { return pending.Length > 0; } }

        public static bool LooksLikeWebm(byte[] data)
        {
            if (data.Length < 4) return false;
            uint id = (uint)(data[0] << 24 | data[1] << 16 | data[2] << 8 | data[3]);
            return id == IdEbml || id == IdCluster || id == IdSegment;
        }

        public void Abort()
        {
            pending = new byte[0];
            previous = null;
        }

        public void Feed(byte[] data, Action<TrackInfo> onInit, Action<MediaSample> onSample)
        {
            if (pending.Length == 0) pending = data;
            else
            {
                var joined = new byte[pending.Length + data.Length];
                Buffer.BlockCopy(pending, 0, joined, 0, pending.Length);
                Buffer.BlockCopy(data, 0, joined, pending.Length, data.Length);
                pending = joined;
            }
            int pos = 0;
            while (true)
            {
                int at = pos;
                uint id;
                long size;
                if (!ReadId(pending, ref at, pending.Length, out id)) break;
                if (!ReadSize(pending, ref at, pending.Length, out size)) break;
                // Masters whose children are handled one by one, as they arrive.
                if (id == IdSegment || id == IdCluster)
                {
                    if (id == IdCluster) previous = null;
                    pos = at;
                    continue;
                }
                if (size < 0) throw new Fmp4Exception("webm element " + id.ToString("X") + " has no size");
                if (size > 64 * 1024 * 1024) throw new Fmp4Exception("webm element " + id.ToString("X") + " too large");
                if (pending.Length - at < size) break;
                int end = at + (int)size;
                switch (id)
                {
                    case IdInfo:
                        ParseInfo(at, end);
                        break;
                    case IdTracks:
                        ParseTracks(at, end);
                        if (track != null) onInit(track);
                        break;
                    case IdTimestamp:
                        clusterTime = UInt(pending, at, end);
                        break;
                    case IdSimpleBlock:
                        Block(at, end, -1, null, onSample);
                        break;
                    case IdBlockGroup:
                        BlockGroup(at, end, onSample);
                        break;
                }
                pos = end;
            }
            if (pos == pending.Length) pending = new byte[0];
            else if (pos > 0)
            {
                var rest = new byte[pending.Length - pos];
                Buffer.BlockCopy(pending, pos, rest, 0, rest.Length);
                pending = rest;
            }
        }

        private void ParseInfo(int pos, int end)
        {
            timestampScale = 1000000;
            while (pos < end)
            {
                uint id; long size;
                if (!ReadId(pending, ref pos, end, out id) || !ReadSize(pending, ref pos, end, out size) || size < 0 || pos + size > end) break;
                if (id == IdTimestampScale)
                {
                    timestampScale = UInt(pending, pos, pos + (int)size);
                    if (timestampScale == 0) timestampScale = 1000000;
                }
                pos += (int)size;
            }
        }

        private void ParseTracks(int pos, int end)
        {
            while (pos < end)
            {
                uint id; long size;
                if (!ReadId(pending, ref pos, end, out id) || !ReadSize(pending, ref pos, end, out size) || size < 0 || pos + size > end) break;
                if (id == IdTrackEntry)
                {
                    ParseTrackEntry(pos, pos + (int)size);
                    return;   // a SourceBuffer carries one track
                }
                pos += (int)size;
            }
        }

        private void ParseTrackEntry(int pos, int end)
        {
            var info = new TrackInfo { Timescale = 1000 };
            defaultDuration = 0;
            ulong type = 0;
            while (pos < end)
            {
                uint id; long size;
                if (!ReadId(pending, ref pos, end, out id) || !ReadSize(pending, ref pos, end, out size) || size < 0 || pos + size > end) break;
                int stop = pos + (int)size;
                switch (id)
                {
                    case IdTrackType: type = UInt(pending, pos, stop); break;
                    case IdCodecId:
                        {
                            string codec = Encoding.ASCII.GetString(pending, pos, (int)size).TrimEnd('\0');
                            if (codec == "A_OPUS") info.Codec = "opus";
                            else if (codec == "A_VORBIS") info.Codec = "vorbis";
                            else if (codec == "V_VP9") info.Codec = "vp09";
                            else if (codec == "V_VP8") info.Codec = "vp08";
                            else if (codec == "V_AV1") info.Codec = "av01";
                            else info.Codec = codec;
                            break;
                        }
                    case IdCodecPrivate:
                        info.CodecPrivate = new byte[size];
                        Buffer.BlockCopy(pending, pos, info.CodecPrivate, 0, (int)size);
                        break;
                    case IdCodecDelay: info.CodecDelay = UInt(pending, pos, stop) / 1e9; break;
                    case IdDefaultDuration: defaultDuration = UInt(pending, pos, stop) / 1e9; break;
                    case IdAudio:
                        for (int p = pos; p < stop;)
                        {
                            uint cid; long csize;
                            if (!ReadId(pending, ref p, stop, out cid) || !ReadSize(pending, ref p, stop, out csize) || csize < 0 || p + csize > stop) break;
                            if (cid == IdSamplingFrequency) info.SampleRate = (int)Math.Round(Float(pending, p, (int)csize));
                            else if (cid == IdChannels) info.Channels = (int)UInt(pending, p, p + (int)csize);
                            p += (int)csize;
                        }
                        break;
                    case IdVideo:
                        for (int p = pos; p < stop;)
                        {
                            uint cid; long csize;
                            if (!ReadId(pending, ref p, stop, out cid) || !ReadSize(pending, ref p, stop, out csize) || csize < 0 || p + csize > stop) break;
                            if (cid == IdPixelWidth) info.Width = (int)UInt(pending, p, p + (int)csize);
                            else if (cid == IdPixelHeight) info.Height = (int)UInt(pending, p, p + (int)csize);
                            p += (int)csize;
                        }
                        break;
                }
                pos = stop;
            }
            info.Audio = type == 2;
            if (info.Audio && info.SampleRate == 0) info.SampleRate = 48000;
            if (info.Audio && info.Channels == 0) info.Channels = 1;
            track = info;
            previous = null;
        }

        private void BlockGroup(int pos, int end, Action<MediaSample> onSample)
        {
            int blockAt = -1, blockEnd = -1;
            long duration = -1;
            bool key = true;
            while (pos < end)
            {
                uint id; long size;
                if (!ReadId(pending, ref pos, end, out id) || !ReadSize(pending, ref pos, end, out size) || size < 0 || pos + size > end) break;
                if (id == IdBlock) { blockAt = pos; blockEnd = pos + (int)size; }
                else if (id == IdBlockDuration) duration = (long)UInt(pending, pos, pos + (int)size);
                else if (id == IdReferenceBlock) key = false;
                pos += (int)size;
            }
            if (blockAt >= 0) Block(blockAt, blockEnd, duration, key, onSample);
        }

        // key == null: SimpleBlock, the keyframe bit is in its flags.
        private void Block(int pos, int end, long durationTicks, bool? key, Action<MediaSample> onSample)
        {
            if (track == null) throw new Fmp4Exception("webm block before the init segment");
            long number;
            if (!ReadSize(pending, ref pos, end, out number) || end - pos < 3) throw new Fmp4Exception("webm block truncated");
            short relative = (short)(pending[pos] << 8 | pending[pos + 1]);
            byte flags = pending[pos + 2];
            pos += 3;
            if ((flags & 0x06) != 0) throw new Fmp4Exception("webm lacing is not supported");
            var data = new byte[end - pos];
            Buffer.BlockCopy(pending, pos, data, 0, data.Length);
            double time = ((long)clusterTime + relative) * (double)timestampScale / 1e9;
            if (time < 0) time = 0;
            double duration;
            if (durationTicks >= 0) duration = durationTicks * (double)timestampScale / 1e9;
            else if (track.Codec == "opus") duration = OpusDuration(data);
            else duration = defaultDuration > 0 ? defaultDuration : 1.0 / 30;
            var sample = new MediaSample
            {
                Pts = time,
                Dts = time,
                Duration = duration,
                Sync = track.Audio || (key ?? (flags & 0x80) != 0),
                Data = data,
                Track = track,
            };
            // Without a declared duration a video frame lasts until the next one.
            if (previous != null && !track.Audio && durationTicks < 0 && defaultDuration <= 0 && time > previous.Dts)
                previous.Duration = time - previous.Dts;
            previous = sample;
            onSample(sample);
        }

        /// <summary>Seconds of audio in one Opus packet, from its TOC byte (RFC 6716 section 3.1).</summary>
        public static double OpusDuration(byte[] packet)
        {
            if (packet.Length == 0) return 0;
            int toc = packet[0];
            int config = toc >> 3;
            double frame;
            if (config < 12) frame = new[] { 0.010, 0.020, 0.040, 0.060 }[config & 3];
            else if (config < 16) frame = (config & 1) == 0 ? 0.010 : 0.020;
            else frame = new[] { 0.0025, 0.005, 0.010, 0.020 }[config & 3];
            int count;
            switch (toc & 3)
            {
                case 0: count = 1; break;
                case 1:
                case 2: count = 2; break;
                default: count = packet.Length > 1 ? packet[1] & 0x3F : 0; break;
            }
            return frame * count;
        }

        private static bool ReadId(byte[] b, ref int pos, int end, out uint id)
        {
            id = 0;
            if (pos >= end) return false;
            int first = b[pos];
            int length = first >= 0x80 ? 1 : first >= 0x40 ? 2 : first >= 0x20 ? 3 : first >= 0x10 ? 4 : 0;
            if (length == 0) throw new Fmp4Exception("webm: bad element id");
            if (end - pos < length) return false;
            for (int i = 0; i < length; i++) id = id << 8 | b[pos + i];
            pos += length;
            return true;
        }

        // size = -1 for the "unknown size" marker.
        private static bool ReadSize(byte[] b, ref int pos, int end, out long size)
        {
            size = 0;
            if (pos >= end) return false;
            int first = b[pos];
            int length = 1;
            int mask = 0x80;
            while (length <= 8 && (first & mask) == 0) { length++; mask >>= 1; }
            if (length > 8) throw new Fmp4Exception("webm: bad element size");
            if (end - pos < length) return false;
            long value = first & (mask - 1);
            bool allOnes = value == mask - 1;
            for (int i = 1; i < length; i++)
            {
                value = value << 8 | b[pos + i];
                if (b[pos + i] != 0xFF) allOnes = false;
            }
            pos += length;
            size = allOnes ? -1 : value;
            return true;
        }

        private static ulong UInt(byte[] b, int pos, int end)
        {
            ulong v = 0;
            for (int i = pos; i < end && i < pos + 8; i++) v = v << 8 | b[i];
            return v;
        }

        private static double Float(byte[] b, int pos, int size)
        {
            if (size == 4)
            {
                var four = new[] { b[pos + 3], b[pos + 2], b[pos + 1], b[pos] };
                return BitConverter.ToSingle(four, 0);
            }
            if (size == 8)
            {
                var eight = new byte[8];
                for (int i = 0; i < 8; i++) eight[i] = b[pos + 7 - i];
                return BitConverter.ToDouble(eight, 0);
            }
            return 0;
        }
    }
}
