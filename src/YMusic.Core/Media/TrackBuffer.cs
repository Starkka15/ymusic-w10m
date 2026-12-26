// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using System.Collections.Generic;

namespace YMusic.Core.Media
{
    /// <summary>One SourceBuffer: demuxed samples ordered by time, with MSE's range bookkeeping.</summary>
    public sealed class TrackBuffer
    {
        // Two samples further apart than this start a new buffered range.
        private const double GapTolerance = 0.12;

        private readonly object gate = new object();
        private readonly List<MediaSample> samples = new List<MediaSample>();
        private readonly Fmp4Demuxer mp4 = new Fmp4Demuxer();
        private readonly WebmDemuxer webm = new WebmDemuxer();
        private bool isWebm;
        private bool midSegment;   // a partial element is waiting for the next append

        public bool Audio { get; }
        public long Bytes { get; private set; }
        /// <summary>Bumped on every init segment and removal: readers re-sync when it changes.</summary>
        public int Generation { get; private set; }
        public TrackInfo Track { get; private set; }
        public object Gate { get { return gate; } }

        public TrackBuffer(bool audio) { Audio = audio; }

        /// <summary>appendBuffer. Returns the number of samples taken; throws on malformed media.</summary>
        public int Append(byte[] data, double timestampOffset, double windowStart, double windowEnd)
        {
            int added = 0;
            lock (gate)
            {
                // The container is read off the first bytes of a segment; changeType() may switch it.
                if (!midSegment && data.Length >= 8)
                {
                    if (WebmDemuxer.LooksLikeWebm(data)) isWebm = true;
                    else if (LooksLikeMp4(data)) isWebm = false;
                }
                Action<TrackInfo> onInit = track =>
                {
                    Track = track;
                    Generation++;
                };
                Action<MediaSample> onSample = sample =>
                {
                    sample.Pts += timestampOffset;
                    sample.Dts += timestampOffset;
                    if (sample.Pts < windowStart - 1e-6) return;
                    if (!double.IsInfinity(windowEnd) && !double.IsNaN(windowEnd) && sample.Pts + sample.Duration > windowEnd + 1e-6) return;
                    Insert(sample);
                    added++;
                };
                if (isWebm) { webm.Feed(data, onInit, onSample); midSegment = webm.HasPending; }
                else { mp4.Feed(data, onInit, onSample); midSegment = mp4.HasPending; }
            }
            return added;
        }

        private static bool LooksLikeMp4(byte[] data)
        {
            string type = System.Text.Encoding.ASCII.GetString(data, 4, 4);
            return type == "ftyp" || type == "styp" || type == "moov" || type == "moof" || type == "sidx" || type == "emsg" || type == "prft";
        }

        private void Insert(MediaSample sample)
        {
            int index = LowerBound(sample.Dts);
            // A re-append of the same time replaces what was there (quality switch, refetch).
            while (index < samples.Count && Math.Abs(samples[index].Dts - sample.Dts) < 1e-4)
            {
                Bytes -= samples[index].Data.Length;
                samples.RemoveAt(index);
            }
            samples.Insert(index, sample);
            Bytes += sample.Data.Length;
        }

        private int LowerBound(double dts)
        {
            int lo = 0, hi = samples.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (samples[mid].Dts < dts - 1e-4) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        public void Abort()
        {
            lock (gate) { mp4.Abort(); webm.Abort(); midSegment = false; }
        }

        public void Clear()
        {
            lock (gate)
            {
                samples.Clear();
                Bytes = 0;
                { mp4.Abort(); webm.Abort(); midSegment = false; }
                Generation++;
            }
        }

        public void Remove(double start, double end)
        {
            lock (gate)
            {
                int removed = samples.RemoveAll(s =>
                {
                    bool hit = s.Pts >= start - 1e-6 && s.Pts < end;
                    if (hit) Bytes -= s.Data.Length;
                    return hit;
                });
                if (removed > 0) Generation++;
            }
        }

        /// <summary>Drops samples that end before <paramref name="time"/> until <paramref name="need"/> bytes are free.</summary>
        public void EvictBefore(double time, long need)
        {
            lock (gate)
            {
                int count = 0;
                long freed = 0;
                while (count < samples.Count && freed < need && samples[count].Pts + samples[count].Duration <= time)
                {
                    freed += samples[count].Data.Length;
                    count++;
                }
                // Video can only be cut at a key frame, or the rest of its group is undecodable.
                if (!Audio)
                {
                    while (count > 0 && count < samples.Count && !samples[count].Sync)
                    {
                        count--;
                        freed -= samples[count].Data.Length;
                    }
                }
                if (count == 0) return;
                samples.RemoveRange(0, count);
                Bytes -= freed;
            }
        }

        /// <summary>Drops samples from the far end, never nearer than <paramref name="time"/>.</summary>
        public void EvictAhead(double time, long need)
        {
            lock (gate)
            {
                long freed = 0;
                int index = samples.Count;
                while (index > 0 && freed < need && samples[index - 1].Pts >= time)
                {
                    index--;
                    freed += samples[index].Data.Length;
                }
                if (index == samples.Count) return;
                samples.RemoveRange(index, samples.Count - index);
                Bytes -= freed;
                Generation++;
            }
        }

        public double[] Buffered()
        {
            lock (gate)
            {
                var ranges = new List<double>();
                double start = 0, end = 0;
                bool open = false;
                foreach (var sample in samples)
                {
                    double sampleEnd = sample.Pts + sample.Duration;
                    if (!open)
                    {
                        start = sample.Pts;
                        end = sampleEnd;
                        open = true;
                    }
                    else if (sample.Pts <= end + GapTolerance)
                    {
                        if (sampleEnd > end) end = sampleEnd;
                    }
                    else
                    {
                        ranges.Add(start);
                        ranges.Add(end);
                        start = sample.Pts;
                        end = sampleEnd;
                    }
                }
                if (open)
                {
                    ranges.Add(start);
                    ranges.Add(end);
                }
                return ranges.ToArray();
            }
        }

        /// <summary>End of the buffered range that holds <paramref name="time"/>, or NaN when it is in a gap.</summary>
        public double BufferedEndAt(double time)
        {
            var ranges = Buffered();
            for (int i = 0; i + 1 < ranges.Length; i += 2)
            {
                if (time >= ranges[i] - GapTolerance && time < ranges[i + 1]) return ranges[i + 1];
            }
            return double.NaN;
        }

        public double LastEnd()
        {
            lock (gate)
            {
                if (samples.Count == 0) return 0;
                var last = samples[samples.Count - 1];
                return last.Pts + last.Duration;
            }
        }

        /// <summary>Index of the sample to start decoding from for a playhead at <paramref name="time"/> (a key frame for video); -1 if none.</summary>
        public int IndexAt(double time)
        {
            lock (gate)
            {
                int index = -1;
                for (int i = 0; i < samples.Count; i++)
                {
                    if (samples[i].Pts + samples[i].Duration > time + 1e-6)
                    {
                        index = i;
                        break;
                    }
                }
                if (index < 0) return -1;
                if (samples[index].Pts > time + GapTolerance) return -1;
                if (!Audio)
                {
                    while (index > 0 && !samples[index].Sync) index--;
                }
                return index;
            }
        }

        /// <summary>The first sample at or after decode time <paramref name="afterDts"/> (exclusive), contiguous with it; null when not buffered yet.</summary>
        public MediaSample NextAfter(MediaSample previous)
        {
            lock (gate)
            {
                int index = LowerBound(previous.Dts);
                while (index < samples.Count && samples[index].Dts <= previous.Dts + 1e-4) index++;
                if (index >= samples.Count) return null;
                var next = samples[index];
                if (next.Dts > previous.Dts + previous.Duration + GapTolerance) return null;
                return next;
            }
        }

        public MediaSample At(int index)
        {
            lock (gate) return index >= 0 && index < samples.Count ? samples[index] : null;
        }
    }
}
