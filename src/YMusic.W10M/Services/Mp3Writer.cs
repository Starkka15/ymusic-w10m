// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// MP3 downloads. Upstream hands the audio to FFmpeg with libmp3lame; here the phone's own decoder
// turns the downloaded AAC into PCM and LAME itself (ymlame.dll, built by tools\build-lame.sh)
// encodes it, with upstream's three encodings and an ID3v2.3 tag (title, artist, video id, cover).
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace YMusic.W10M.Services
{
    public static class Mp3Writer
    {
        /// <summary>Upstream's Mp3Encoding: save = ABR 128, medium = VBR V0 (about 256), best = ABR 320.</summary>
        public static int Kbps(string quality) { return YMusic.Core.Media.Mp3Encoder.Kbps(quality); }

        /// <param name="progress">0..1 of the encoding.</param>
        public static async Task EncodeAsync(StorageFile source, string targetPath, string quality, string title, string artist, string videoId, byte[] cover,
            Action<double> progress, CancellationToken cancel)
        {
            var scratch = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync("downloads", CreationCollisionOption.OpenIfExists);
            var wave = await scratch.CreateFileAsync(Path.GetFileNameWithoutExtension(source.Name) + ".wav", CreationCollisionOption.ReplaceExisting);
            try
            {
                var prepared = await new MediaTranscoder().PrepareFileTranscodeAsync(source, wave, MediaEncodingProfile.CreateWav(AudioEncodingQuality.High));
                if (!prepared.CanTranscode) throw new IOException("This phone could not decode the audio for MP3 (" + prepared.FailureReason + ").");
                var decoding = prepared.TranscodeAsync();
                decoding.Progress = (operation, percent) => { if (progress != null) progress(percent / 100.0 * 0.4); };
                using (cancel.Register(() => decoding.Cancel())) await decoding;
                cancel.ThrowIfCancellationRequested();
                Action<double> second = fraction => { if (progress != null) progress(0.4 + 0.6 * fraction); };
                await Task.Run(() => YMusic.Core.Media.Mp3Encoder.Encode(wave.Path, targetPath, quality, title, artist, videoId, cover, second, cancel), cancel);
            }
            finally
            {
                try { await wave.DeleteAsync(); } catch (Exception) { }
            }
        }

    }
}
