// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// MP4 stores H.264 frames as length-prefixed units with the parameter sets kept apart in the avcC
// record; the system decoder wants the byte-stream form (start codes, parameter sets in front of
// each key frame).
using System;
using System.IO;

namespace YMusic.Core.Media
{
    public static class H264
    {
        private static readonly byte[] Start = { 0, 0, 0, 1 };

        /// <summary>The avcC record's parameter sets as start-code units; empty when there are none (avc3 carries them in the frames).</summary>
        public static byte[] ParameterSets(byte[] avcC, out int lengthSize)
        {
            lengthSize = 4;
            if (avcC == null || avcC.Length < 7 || avcC[0] != 1) return new byte[0];
            lengthSize = (avcC[4] & 3) + 1;
            var sets = new MemoryStream();
            int p = 5;
            for (int pass = 0; pass < 2; pass++)
            {
                if (p >= avcC.Length) break;
                int count = pass == 0 ? avcC[p] & 0x1F : avcC[p];
                p++;
                for (int i = 0; i < count; i++)
                {
                    if (p + 2 > avcC.Length) return sets.ToArray();
                    int length = (avcC[p] << 8) | avcC[p + 1];
                    p += 2;
                    if (p + length > avcC.Length) return sets.ToArray();
                    sets.Write(Start, 0, 4);
                    sets.Write(avcC, p, length);
                    p += length;
                }
            }
            return sets.ToArray();
        }

        /// <summary>One frame in byte-stream form; a key frame gets the parameter sets in front.</summary>
        public static byte[] ToByteStream(MediaSample sample)
        {
            int lengthSize;
            byte[] sets = ParameterSets(sample.Track != null ? sample.Track.CodecPrivate : null, out lengthSize);
            byte[] data = sample.Data;
            var result = new MemoryStream(data.Length + sets.Length + 32);
            if (sample.Sync && sets.Length > 0) result.Write(sets, 0, sets.Length);
            int p = 0;
            while (p + lengthSize <= data.Length)
            {
                int length = 0;
                for (int i = 0; i < lengthSize; i++) length = (length << 8) | data[p + i];
                p += lengthSize;
                if (length <= 0 || p + length > data.Length) break;
                result.Write(Start, 0, 4);
                result.Write(data, p, length);
                p += length;
            }
            return result.ToArray();
        }
    }
}
