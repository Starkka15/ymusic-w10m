// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// Fragmented MP4 demux for the Media Source host: what the JS player appends becomes a list of
// timed samples the platform's decoders pull from.
using System;
using System.Collections.Generic;

namespace YMusic.Core.Media
{
    public sealed class TrackInfo
    {
        public bool Audio;
        public uint Timescale = 1;
        /// <summary>"mp4a", "avc1", "avc3" from MP4; "opus", "vorbis", "vp09", "vp08", "av01" from WebM.</summary>
        public string Codec = "";
        public int SampleRate;
        public int Channels;
        public int Width;
        public int Height;
        /// <summary>AudioSpecificConfig (mp4a), the avcC record (avc1) or OpusHead (opus).</summary>
        public byte[] CodecPrivate = new byte[0];
        /// <summary>Seconds the decoder drops at the start (Opus pre-skip); 0 for MP4 tracks.</summary>
        public double CodecDelay;
        public uint DefaultSampleDuration;
        public uint DefaultSampleSize;
        public uint DefaultSampleFlags;
    }

    public sealed class MediaSample
    {
        /// <summary>Presentation time in seconds, timestampOffset applied.</summary>
        public double Pts;
        public double Dts;
        public double Duration;
        public bool Sync;
        public byte[] Data;
        /// <summary>The init segment this sample decodes with.</summary>
        public TrackInfo Track;
    }

    public sealed class Fmp4Exception : Exception
    {
        public Fmp4Exception(string message) : base(message) { }
    }

    /// <summary>Incremental parser: feed append-sized chunks, collect init segments and samples.</summary>
    public sealed class Fmp4Demuxer
    {
        private byte[] pending = new byte[0];
        private TrackInfo track;
        private List<Fragment> fragments = new List<Fragment>();
        private long consumed;          // file offset of pending[0] within the current segment run
        private long moofStart;

        private sealed class Fragment
        {
            public long DataOffset;      // absolute offset (same origin as consumed) of the first sample
            public List<SampleEntry> Samples = new List<SampleEntry>();
            public ulong BaseDecodeTime;
        }

        private struct SampleEntry
        {
            public uint Duration;
            public uint Size;
            public uint Flags;
            public int CompositionOffset;
        }

        public TrackInfo Track { get { return track; } }
        public bool HasPending { get { return pending.Length > 0; } }

        /// <summary>Drops a partly received box (SourceBuffer.abort()).</summary>
        public void Abort()
        {
            pending = new byte[0];
            fragments.Clear();
        }

        /// <summary>
        /// Parses every complete box in what has been fed so far.
        /// <paramref name="onInit"/> fires for a new init segment, <paramref name="onSample"/> per sample
        /// (Pts/Dts in track time, before any timestampOffset).
        /// </summary>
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
                if (pending.Length - pos < 8) break;
                long size = U32(pending, pos);
                string type = Type(pending, pos + 4);
                int header = 8;
                if (size == 1)
                {
                    if (pending.Length - pos < 16) break;
                    size = (long)U64(pending, pos + 8);
                    header = 16;
                }
                if (size < header) throw new Fmp4Exception("bad box size for '" + type + "'");
                if (size > 256L * 1024 * 1024) throw new Fmp4Exception("box '" + type + "' too large");
                if (pending.Length - pos < size) break;
                int end = pos + (int)size;
                switch (type)
                {
                    case "moov":
                        track = ParseMoov(pending, pos + header, end);
                        fragments.Clear();
                        if (onInit != null) onInit(track);
                        break;
                    case "moof":
                        moofStart = consumed + pos;
                        ParseMoof(pending, pos + header, end);
                        break;
                    case "mdat":
                        EmitSamples(pending, pos + header, end, consumed + pos + header, onSample);
                        break;
                }
                pos = end;
            }
            if (pos > 0)
            {
                consumed += pos;
                var rest = new byte[pending.Length - pos];
                Buffer.BlockCopy(pending, pos, rest, 0, rest.Length);
                pending = rest;
            }
        }

        private void EmitSamples(byte[] d, int start, int end, long startOffset, Action<MediaSample> onSample)
        {
            if (track == null) throw new Fmp4Exception("media segment before an init segment");
            foreach (var fragment in fragments)
            {
                long offset = fragment.DataOffset - startOffset + start;
                ulong dts = fragment.BaseDecodeTime;
                foreach (var entry in fragment.Samples)
                {
                    if (offset < start || offset + entry.Size > end) throw new Fmp4Exception("sample outside its mdat");
                    var data = new byte[entry.Size];
                    Buffer.BlockCopy(d, (int)offset, data, 0, (int)entry.Size);
                    // sample_is_non_sync_sample is bit 16 of the flags.
                    bool sync = (entry.Flags & 0x00010000) == 0;
                    if (onSample != null)
                    {
                        onSample(new MediaSample
                        {
                            Dts = dts / (double)track.Timescale,
                            Pts = ((long)dts + entry.CompositionOffset) / (double)track.Timescale,
                            Duration = entry.Duration / (double)track.Timescale,
                            Sync = track.Audio || sync,
                            Data = data,
                            Track = track,
                        });
                    }
                    offset += entry.Size;
                    dts += entry.Duration;
                }
            }
            fragments.Clear();
        }

        private void ParseMoof(byte[] d, int start, int end)
        {
            if (track == null) throw new Fmp4Exception("moof before an init segment");
            foreach (var box in Boxes(d, start, end))
            {
                if (box.Type != "traf") continue;
                uint defaultDuration = track.DefaultSampleDuration, defaultSize = track.DefaultSampleSize,
                    defaultFlags = track.DefaultSampleFlags;
                ulong baseTime = 0;
                long baseDataOffset = moofStart;
                foreach (var inner in Boxes(d, box.Body, box.End))
                {
                    int p = inner.Body;
                    if (inner.Type == "tfhd")
                    {
                        uint flags = U32(d, p) & 0xFFFFFF;
                        p += 8; // version/flags + track_ID
                        if ((flags & 0x1) != 0) { baseDataOffset = (long)U64(d, p); p += 8; }
                        if ((flags & 0x2) != 0) p += 4;
                        if ((flags & 0x8) != 0) { defaultDuration = U32(d, p); p += 4; }
                        if ((flags & 0x10) != 0) { defaultSize = U32(d, p); p += 4; }
                        if ((flags & 0x20) != 0) { defaultFlags = U32(d, p); p += 4; }
                    }
                    else if (inner.Type == "tfdt")
                    {
                        byte version = d[p];
                        baseTime = version == 1 ? U64(d, p + 4) : U32(d, p + 4);
                    }
                    else if (inner.Type == "trun")
                    {
                        byte version = d[p];
                        uint flags = U32(d, p) & 0xFFFFFF;
                        uint count = U32(d, p + 4);
                        p += 8;
                        var fragment = new Fragment { BaseDecodeTime = baseTime, DataOffset = baseDataOffset };
                        if ((flags & 0x1) != 0) { fragment.DataOffset = baseDataOffset + (int)U32(d, p); p += 4; }
                        uint firstFlags = defaultFlags;
                        bool hasFirstFlags = (flags & 0x4) != 0;
                        if (hasFirstFlags) { firstFlags = U32(d, p); p += 4; }
                        if (count > 1000000) throw new Fmp4Exception("trun sample count");
                        for (uint i = 0; i < count; i++)
                        {
                            var entry = new SampleEntry { Duration = defaultDuration, Size = defaultSize, Flags = defaultFlags };
                            if ((flags & 0x100) != 0) { entry.Duration = U32(d, p); p += 4; }
                            if ((flags & 0x200) != 0) { entry.Size = U32(d, p); p += 4; }
                            if ((flags & 0x400) != 0) { entry.Flags = U32(d, p); p += 4; }
                            else if (i == 0 && hasFirstFlags) entry.Flags = firstFlags;
                            if ((flags & 0x800) != 0)
                            {
                                entry.CompositionOffset = version == 0 ? (int)Math.Min(U32(d, p), int.MaxValue) : (int)U32(d, p);
                                p += 4;
                            }
                            fragment.Samples.Add(entry);
                            baseTime += entry.Duration;
                        }
                        fragments.Add(fragment);
                    }
                }
            }
        }

        private static TrackInfo ParseMoov(byte[] d, int start, int end)
        {
            var info = new TrackInfo();
            foreach (var box in Boxes(d, start, end))
            {
                if (box.Type == "trak")
                {
                    foreach (var trak in Boxes(d, box.Body, box.End))
                    {
                        if (trak.Type != "mdia") continue;
                        foreach (var mdia in Boxes(d, trak.Body, trak.End))
                        {
                            if (mdia.Type == "mdhd")
                            {
                                byte version = d[mdia.Body];
                                info.Timescale = U32(d, mdia.Body + (version == 1 ? 20 : 12));
                                if (info.Timescale == 0) info.Timescale = 1;
                            }
                            else if (mdia.Type == "minf")
                            {
                                foreach (var minf in Boxes(d, mdia.Body, mdia.End))
                                {
                                    if (minf.Type != "stbl") continue;
                                    foreach (var stbl in Boxes(d, minf.Body, minf.End))
                                    {
                                        if (stbl.Type == "stsd") ParseStsd(d, stbl.Body, stbl.End, info);
                                    }
                                }
                            }
                        }
                    }
                }
                else if (box.Type == "mvex")
                {
                    foreach (var mvex in Boxes(d, box.Body, box.End))
                    {
                        if (mvex.Type != "trex") continue;
                        info.DefaultSampleDuration = U32(d, mvex.Body + 12);
                        info.DefaultSampleSize = U32(d, mvex.Body + 16);
                        info.DefaultSampleFlags = U32(d, mvex.Body + 20);
                    }
                }
            }
            return info;
        }

        private static void ParseStsd(byte[] d, int start, int end, TrackInfo info)
        {
            int p = start + 8; // version/flags + entry_count
            if (p + 8 > end) return;
            int size = (int)U32(d, p);
            string type = Type(d, p + 4);
            int entryEnd = Math.Min(end, p + size);
            info.Codec = type;
            if (type == "mp4a" || type == "Opus" || type == "ac-3" || type == "ec-3")
            {
                info.Audio = true;
                info.Channels = U16(d, p + 24);
                info.SampleRate = (int)(U32(d, p + 32) >> 16);
                foreach (var child in Boxes(d, p + 36, entryEnd))
                {
                    if (child.Type == "esds") ParseEsds(d, child.Body + 4, child.End, info);
                }
            }
            else
            {
                info.Audio = false;
                info.Width = U16(d, p + 32);
                info.Height = U16(d, p + 34);
                foreach (var child in Boxes(d, p + 86, entryEnd))
                {
                    if (child.Type == "avcC" || child.Type == "hvcC" || child.Type == "vpcC" || child.Type == "av1C")
                    {
                        info.CodecPrivate = new byte[child.End - child.Body];
                        Buffer.BlockCopy(d, child.Body, info.CodecPrivate, 0, info.CodecPrivate.Length);
                    }
                }
            }
        }

        // ES_Descriptor (0x03) > DecoderConfigDescriptor (0x04) > DecoderSpecificInfo (0x05).
        private static void ParseEsds(byte[] d, int p, int end, TrackInfo info)
        {
            while (p + 2 <= end)
            {
                int tag = d[p++];
                int length = 0;
                for (int i = 0; i < 4 && p < end; i++)
                {
                    int b = d[p++];
                    length = (length << 7) | (b & 0x7F);
                    if ((b & 0x80) == 0) break;
                }
                if (tag == 0x03)
                {
                    int flags = d[p + 2];
                    p += 3;
                    if ((flags & 0x80) != 0) p += 2;
                    if ((flags & 0x40) != 0) p += 1 + d[p];
                    if ((flags & 0x20) != 0) p += 2;
                }
                else if (tag == 0x04)
                {
                    p += 13;
                }
                else if (tag == 0x05)
                {
                    length = Math.Min(length, end - p);
                    info.CodecPrivate = new byte[length];
                    Buffer.BlockCopy(d, p, info.CodecPrivate, 0, length);
                    ApplyAudioSpecificConfig(info);
                    return;
                }
                else
                {
                    p += length;
                }
            }
        }

        private static readonly int[] AacRates = { 96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350 };

        // The sample entry's rate is unreliable for HE-AAC; the config is the truth.
        private static void ApplyAudioSpecificConfig(TrackInfo info)
        {
            var c = info.CodecPrivate;
            if (c.Length < 2) return;
            int objectType = c[0] >> 3;
            int rateIndex = ((c[0] & 0x07) << 1) | (c[1] >> 7);
            int channels = (c[1] >> 3) & 0x0F;
            if (objectType == 31) return;
            if (rateIndex < AacRates.Length) info.SampleRate = AacRates[rateIndex];
            if (channels > 0 && channels < 7) info.Channels = channels;
            else if (channels == 7) info.Channels = 8;
        }

        private struct Box
        {
            public string Type;
            public int Body;
            public int End;
        }

        private static IEnumerable<Box> Boxes(byte[] d, int start, int end)
        {
            int p = start;
            while (p + 8 <= end)
            {
                long size = U32(d, p);
                int header = 8;
                if (size == 1)
                {
                    if (p + 16 > end) yield break;
                    size = (long)U64(d, p + 8);
                    header = 16;
                }
                else if (size == 0)
                {
                    size = end - p;
                }
                if (size < header || p + size > end) yield break;
                yield return new Box { Type = Type(d, p + 4), Body = p + header, End = p + (int)size };
                p += (int)size;
            }
        }

        private static uint U32(byte[] d, int p)
        {
            return ((uint)d[p] << 24) | ((uint)d[p + 1] << 16) | ((uint)d[p + 2] << 8) | d[p + 3];
        }

        private static ulong U64(byte[] d, int p)
        {
            return ((ulong)U32(d, p) << 32) | U32(d, p + 4);
        }

        private static int U16(byte[] d, int p)
        {
            return (d[p] << 8) | d[p + 1];
        }

        private static string Type(byte[] d, int p)
        {
            return new string(new[] { (char)d[p], (char)d[p + 1], (char)d[p + 2], (char)d[p + 3] });
        }
    }
}
