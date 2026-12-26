// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The play queue and transport: sends player/* commands to the player engine and follows its status pushes.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.ApplicationModel.Core;
using Windows.UI.Core;
using YMusic.Core.Engine;
using YMusic.W10M.Models;

namespace YMusic.W10M.Services
{
    public sealed class PlayerService : INotifyPropertyChanged
    {
        public static readonly PlayerService Instance = new PlayerService();

        private readonly SemaphoreSlim commandLock = new SemaphoreSlim(1, 1);
        private CancellationTokenSource listenStop;
        private bool wired;
        private int loadSerial;
        private string loadedId;
        private bool opusRetried;

        public event PropertyChangedEventHandler PropertyChanged;

        public ObservableCollection<FeedItem> Queue { get; } = new ObservableCollection<FeedItem>();
        public int Index { get; private set; } = -1;
        public FeedItem Current { get; private set; }
        /// <summary>idle, loading, buffering, ready, ended, error.</summary>
        public string State { get; private set; } = "idle";
        public bool PlayWhenReady { get; private set; }
        public long PositionMs { get; private set; }
        public long DurationMs { get; private set; }
        public long BufferedMs { get; private set; }
        public string Error { get; private set; } = "";

        public bool HasTrack { get { return Current != null; } }
        public bool Busy { get { return State == "loading" || State == "buffering"; } }

        private static CoreDispatcher Dispatcher { get { return CoreApplication.MainView.CoreWindow.Dispatcher; } }

        private static void OnUi(Action action)
        {
            var dispatcher = CoreApplication.MainView.Dispatcher;
            if (dispatcher.HasThreadAccess) action();
            else { var ignored = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => action()); }
        }

        private void Changed()
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(""));
        }

        // ---- queue ----

        /// <summary>Plays <paramref name="tracks"/> from <paramref name="index"/>. A single track continues into its YouTube radio.</summary>
        public void Play(IList<FeedItem> tracks, int index)
        {
            Queue.Clear();
            foreach (var track in tracks) Queue.Add(track);
            Index = Math.Max(0, Math.Min(index, Queue.Count - 1));
            var ignored = LoadCurrentAsync();
            if (Queue.Count == 1) ignored = ExtendWithRadioAsync(Queue[0].Id);
        }

        public void PlayAt(int index)
        {
            if (index < 0 || index >= Queue.Count) return;
            Index = index;
            var ignored = LoadCurrentAsync();
        }

        public void Next()
        {
            if (Index + 1 < Queue.Count) PlayAt(Index + 1);
        }

        public void Previous()
        {
            if (PositionMs > 4000 || Index <= 0) Seek(0);
            else PlayAt(Index - 1);
        }

        private async Task ExtendWithRadioAsync(string videoId)
        {
            try
            {
                var raw = await EngineHost.Instance.FeedAsync("yt/queue", new JObject { ["videoId"] = videoId });
                var page = FeedPage.From(raw);
                OnUi(() =>
                {
                    if (Queue.Count != 1 || Queue[0].Id != videoId) return;
                    foreach (var section in page.Sections)
                        foreach (var item in section.Items)
                            if (item.Playable && item.Id != videoId) Queue.Add(item);
                    Changed();
                });
            }
            catch (Exception error) { AppLog.Warn("player", "radio for " + videoId + " failed: " + error.Message); }
        }

        // ---- transport ----

        private async Task LoadCurrentAsync()
        {
            int serial = ++loadSerial;
            var track = Queue[Index];
            Current = track;
            loadedId = track.Id;
            State = "loading";
            PlayWhenReady = true;
            PositionMs = 0;
            DurationMs = 0;
            BufferedMs = 0;
            Error = "";
            Changed();
            await commandLock.WaitAsync();
            try
            {
                if (serial != loadSerial) return;   // a newer tap replaced this one while it waited
                var player = await EngineHost.Instance.PlayerAsync();
                Wire(player);
                EngineHost.Instance.Output.SetNowPlaying(track.Title, track.Subtitle, track.ThumbLarge ?? track.Thumb);
                var result = await player.JsonCommandAsync("player/load", new JObject
                {
                    ["videoId"] = track.Id, ["audioOnly"] = true, ["playWhenReady"] = true,
                    ["speed"] = "1.0", ["pitch"] = "1.0", ["loop"] = false,
                });
                AppLog.Info("player", "load " + track.Id + " -> " + result.ToString(Newtonsoft.Json.Formatting.None));
            }
            catch (Exception error)
            {
                AppLog.Warn("player", "load " + track.Id + " failed: " + error);
                if (serial == loadSerial)
                {
                    State = "error";
                    Error = Describe(error);
                    PlayWhenReady = false;
                    Changed();
                }
            }
            finally { commandLock.Release(); }
        }

        private static string Describe(Exception error)
        {
            var engine = error as EngineException;
            return engine != null && !string.IsNullOrEmpty(engine.UserMessage) ? engine.UserMessage : error.Message;
        }

        private void Wire(DynamicEngine player)
        {
            if (wired) return;
            wired = true;
            var output = EngineHost.Instance.Output;
            output.PlayRequested += () => OnUi(() => { if (!PlayWhenReady) Toggle(); });
            output.PauseRequested += () => OnUi(() => { if (PlayWhenReady) Toggle(); });
            output.NextRequested += () => OnUi(Next);
            output.PreviousRequested += () => OnUi(Previous);
            output.Failed += (codec, detail) => OnUi(() => OnDecoderFailed(codec, detail));
            listenStop = new CancellationTokenSource();
            var token = listenStop.Token;
            Task.Run(async () =>
            {
                try { await player.ListenAsync("listen/player/status", value => OnUi(() => OnStatus(value)), token); }
                catch (Exception error) { AppLog.Warn("player", "status stream ended: " + error.Message); }
            });
        }

        private async Task CommandAsync(string command, JObject args)
        {
            await commandLock.WaitAsync();
            try
            {
                var player = await EngineHost.Instance.PlayerAsync();
                await player.JsonCommandAsync(command, args);
            }
            catch (Exception error) { AppLog.Warn("player", command + " failed: " + error.Message); }
            finally { commandLock.Release(); }
        }

        public void Toggle()
        {
            if (Current == null) return;
            if (State == "ended" || State == "error" || State == "idle")
            {
                var reload = LoadCurrentAsync();
                return;
            }
            PlayWhenReady = !PlayWhenReady;
            Changed();
            var ignored = CommandAsync(PlayWhenReady ? "player/play" : "player/pause", new JObject());
        }

        public void Seek(long positionMs)
        {
            if (Current == null) return;
            PositionMs = positionMs;
            Changed();
            var ignored = CommandAsync("player/seek", new JObject { ["positionMs"] = positionMs });
        }

        // ---- status ----

        private void OnStatus(JToken value)
        {
            var details = value["details"] as JObject;
            var progress = value["progress"] as JObject;
            var state = value["state"] as JObject;
            // Pushes for a video that is no longer the current one (the previous track winding down) are dropped.
            string about = progress != null ? (string)progress["videoId"] : details != null ? (string)details["videoId"] : null;
            if (!string.IsNullOrEmpty(about) && about != loadedId) return;
            if (progress != null)
            {
                PositionMs = (long?)progress["positionMs"] ?? PositionMs;
                long duration = (long?)progress["durationMs"] ?? 0;
                if (duration > 0) DurationMs = duration;
                BufferedMs = (long?)progress["bufferedMs"] ?? BufferedMs;
            }
            if (state != null && State != "loading" || state != null && (string)state["newState"] != "idle")
            {
                string next = (string)state["newState"] ?? State;
                bool wasEnded = State == "ended";
                State = next;
                PlayWhenReady = (bool?)state["playWhenReady"] ?? PlayWhenReady;
                if (next == "error")
                {
                    string message = (string)state["userMessage"];
                    if (string.IsNullOrEmpty(message)) message = (string)state["message"];
                    if (string.IsNullOrEmpty(message)) message = (string)state["code"];
                    Error = message ?? "Playback failed";
                    AppLog.Warn("player", "error state: " + state.ToString(Newtonsoft.Json.Formatting.None));
                }
                else Error = "";
                if (next == "ready") opusRetried = false;
                if (next == "ended" && !wasEnded)
                {
                    if (Index + 1 < Queue.Count) { Next(); return; }
                    PlayWhenReady = false;
                }
            }
            if (value["poRejected"] != null) AppLog.Warn("player", "YouTube rejected the session token");
            Changed();
        }

        // The phone has no working decoder for what was offered: fall back from Opus to AAC once, for good.
        private async void OnDecoderFailed(string codec, string detail)
        {
            if (codec == "opus" && AppSettings.Instance.Opus && !opusRetried)
            {
                opusRetried = true;
                AppSettings.Instance.Opus = false;
                AppLog.Warn("player", "Opus did not decode on this phone; switching to AAC");
                try
                {
                    var player = await EngineHost.Instance.PlayerAsync();
                    await PlayerShims.SetOpusAsync(player.Runtime, false);
                }
                catch (Exception error) { AppLog.Warn("player", "codec switch failed: " + error.Message); }
                if (Current != null) await LoadCurrentAsync();
                return;
            }
            State = "error";
            Error = "This phone could not decode the audio (" + codec + ").";
            PlayWhenReady = false;
            Changed();
        }
    }
}
