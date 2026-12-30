// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// Plays files on the phone (downloads): the system's player on a file, with the same lock-screen controls.
using System;
using System.Threading.Tasks;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;

namespace YMusic.W10M.Services
{
    public sealed class LocalPlayer
    {
        private readonly MediaPlayer player;
        private int serial;

        public event Action PlayRequested, PauseRequested, NextRequested, PreviousRequested;
        public event Action Ended;
        public event Action<string> Failed;

        public bool Active { get; private set; }

        public LocalPlayer()
        {
            player = new MediaPlayer { AutoPlay = false, AudioCategory = MediaPlayerAudioCategory.Media };
            SoundService.Instance.Attach(player);
            var commands = player.CommandManager;
            commands.IsEnabled = true;
            commands.NextBehavior.EnablingRule = MediaCommandEnablingRule.Always;
            commands.PreviousBehavior.EnablingRule = MediaCommandEnablingRule.Always;
            commands.PlayReceived += (sender, args) => { args.Handled = true; Raise(PlayRequested); };
            commands.PauseReceived += (sender, args) => { args.Handled = true; Raise(PauseRequested); };
            commands.NextReceived += (sender, args) => { args.Handled = true; Raise(NextRequested); };
            commands.PreviousReceived += (sender, args) => { args.Handled = true; Raise(PreviousRequested); };
            player.MediaEnded += (sender, args) => { if (Active) Raise(Ended); };
            player.MediaFailed += (sender, args) =>
            {
                if (!Active) return;
                var handler = Failed;
                if (handler != null) handler(args.Error + " " + args.ErrorMessage);
            };
        }

        private static void Raise(Action handler) { if (handler != null) handler(); }

        public async Task OpenAsync(string path, string title, string artist, string thumb, string videoId, long startMs, bool play, double rate)
        {
            int mine = ++serial;
            Active = true;
            var file = await StorageFile.GetFileFromPathAsync(path);
            if (mine != serial) return;
            var item = new MediaPlaybackItem(MediaSource.CreateFromStorageFile(file));
            var display = item.GetDisplayProperties();
            display.Type = MediaPlaybackType.Music;
            display.MusicProperties.Title = title ?? "";
            display.MusicProperties.Artist = artist ?? "";
            item.ApplyDisplayProperties(display);
            player.Source = item;
            var cover = ShowCoverAsync(item, mine, thumb, videoId);
            player.PlaybackSession.PlaybackRate = rate;
            if (startMs > 0) player.PlaybackSession.Position = TimeSpan.FromMilliseconds(startMs);
            if (play) player.Play();
        }

        // The picture for the lock screen arrives after the song has started, so a slow fetch never holds playback.
        private async Task ShowCoverAsync(MediaPlaybackItem item, int mine, string thumb, string videoId)
        {
            try
            {
                var picture = await ArtCache.ReferenceAsync(thumb, videoId);
                if (picture == null || mine != serial) return;
                var display = item.GetDisplayProperties();
                display.Thumbnail = picture;
                item.ApplyDisplayProperties(display);
            }
            catch (Exception error) { AppLog.Warn("art", "lock screen cover: " + error.Message); }
        }

        public void Play() { if (Active) player.Play(); }
        public void Pause() { if (Active) player.Pause(); }
        public void Seek(long positionMs) { if (Active) player.PlaybackSession.Position = TimeSpan.FromMilliseconds(Math.Max(0, positionMs)); }
        public void SetRate(double rate) { if (Active) player.PlaybackSession.PlaybackRate = rate; }

        public void Stop()
        {
            serial++;
            if (!Active) return;
            Active = false;
            try { player.Pause(); player.Source = null; } catch (Exception) { }
        }

        public long PositionMs { get { try { return (long)player.PlaybackSession.Position.TotalMilliseconds; } catch (Exception) { return 0; } } }
        public long DurationMs { get { try { return (long)player.PlaybackSession.NaturalDuration.TotalMilliseconds; } catch (Exception) { return 0; } } }
        public bool Buffering { get { try { var s = player.PlaybackSession.PlaybackState; return s == MediaPlaybackState.Opening || s == MediaPlaybackState.Buffering; } catch (Exception) { return false; } } }
    }
}
