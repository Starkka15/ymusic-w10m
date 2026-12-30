// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The sound settings (upstream's equalizer sheet): kept in the app's settings and handed to the
// audio effect that both players carry.
using System;
using System.Globalization;
using System.Linq;
using Windows.Media.Playback;

namespace YMusic.W10M.Services
{
    public sealed class SoundService
    {
        public static readonly SoundService Instance = new SoundService();

        public const int BandCount = 10;
        public const float MaxDb = 12f;
        public static readonly string[] BandLabels = { "31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k" };

        public sealed class Preset
        {
            public string Name;
            public float[] Bands;
        }

        /// <summary>Upstream's presets, in its order.</summary>
        public static readonly Preset[] Presets =
        {
            new Preset { Name = "Flat", Bands = new float[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 } },
            new Preset { Name = "Bass", Bands = new float[] { 6, 5, 3, 1, 0, 0, 0, 0, 0, 0 } },
            new Preset { Name = "Treble", Bands = new float[] { 0, 0, 0, 0, 0, 0, 1, 3, 5, 6 } },
            new Preset { Name = "Voice", Bands = new float[] { -4, -3, -1, 1, 3, 4, 3, 1, 0, -1 } },
            new Preset { Name = "Jazz", Bands = new float[] { 4, 3, 1, 2, -2, -2, 0, 1, 3, 4 } },
            new Preset { Name = "Rock", Bands = new float[] { 5, 4, 3, 1, -1, -1, 1, 3, 4, 5 } },
            new Preset { Name = "Pop", Bands = new float[] { -1, 2, 4, 4, 1, -1, -2, -2, 1, 2 } },
            new Preset { Name = "Classical", Bands = new float[] { 5, 4, 3, 2, -1, -1, 0, 2, 3, 4 } },
            new Preset { Name = "Electronic", Bands = new float[] { 4, 3, 1, 0, -2, 2, 1, 2, 3, 4 } },
        };

        private readonly float[] bands = new float[BandCount];
        private bool loaded;

        public float BassDb { get; private set; }
        public float PreampDb { get; private set; }
        /// <summary>Stereo width, 0.5 to 2; 1 leaves the sound as it is.</summary>
        public float Width { get; private set; } = 1f;
        /// <summary>0.5 to 2; 1 leaves the pitch as it is.</summary>
        public float Pitch { get; private set; } = 1f;

        private static AppSettings Settings { get { return AppSettings.Instance; } }

        private void Load()
        {
            if (loaded) return;
            loaded = true;
            string saved = Settings.AppString("sound.eq", "");
            var parts = saved.Split(',');
            for (int i = 0; i < BandCount && i < parts.Length; i++)
            {
                float value;
                if (float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out value)) bands[i] = Clamp(value, -MaxDb, MaxDb);
            }
            BassDb = Clamp((float)Settings.AppDouble("sound.bass", 0), -MaxDb, MaxDb);
            PreampDb = Clamp((float)Settings.AppDouble("sound.preamp", 0), -MaxDb, MaxDb);
            Width = Clamp((float)Settings.AppDouble("sound.width", 1), 0.5f, 2f);
            Pitch = Clamp((float)Settings.AppDouble("sound.pitch", 1), 0.5f, 2f);
        }

        private static float Clamp(float value, float low, float high) { return value < low ? low : value > high ? high : value; }

        public float[] Bands { get { Load(); return (float[])bands.Clone(); } }

        /// <summary>The preset the bands match, or "Custom".</summary>
        public string PresetName
        {
            get
            {
                Load();
                foreach (var preset in Presets) if (preset.Bands.SequenceEqual(bands)) return preset.Name;
                return "Custom";
            }
        }

        public bool Neutral { get { Load(); return bands.All(db => db == 0) && BassDb == 0 && PreampDb == 0 && Math.Abs(Width - 1f) < 0.02f && Math.Abs(Pitch - 1f) < 0.005f; } }

        /// <summary>Hands the current settings to the effect. Call once at start, and after every change.</summary>
        public void Apply()
        {
            Load();
            try { YMusic.Effects.Tone.Set(bands, BassDb, Width, PreampDb, Pitch); }
            catch (Exception error) { AppLog.Warn("sound", "settings not applied: " + error.Message); }
        }

        private void Save()
        {
            Settings.AppSet("sound.eq", string.Join(",", bands.Select(db => db.ToString("0.#", CultureInfo.InvariantCulture))));
            Settings.AppSet("sound.bass", (double)BassDb);
            Settings.AppSet("sound.preamp", (double)PreampDb);
            Settings.AppSet("sound.width", (double)Width);
            Settings.AppSet("sound.pitch", (double)Pitch);
            Apply();
        }

        public void SetBand(int index, float db) { Load(); if (index < 0 || index >= BandCount) return; bands[index] = Clamp((float)Math.Round(db), -MaxDb, MaxDb); Save(); }
        public void SetBands(float[] values) { Load(); for (int i = 0; i < BandCount; i++) bands[i] = Clamp(values[i], -MaxDb, MaxDb); Save(); }
        public void SetBass(float db) { Load(); BassDb = Clamp((float)Math.Round(db), -MaxDb, MaxDb); Save(); }
        public void SetPreamp(float db) { Load(); PreampDb = Clamp((float)Math.Round(db), -MaxDb, MaxDb); Save(); }
        public void SetWidth(float width) { Load(); Width = Clamp((float)Math.Round(width * 20) / 20f, 0.5f, 2f); Save(); }
        public void SetPitch(float pitch) { Load(); Pitch = Clamp((float)Math.Round(pitch * 20) / 20f, 0.5f, 2f); Save(); }

        public void Reset()
        {
            Load();
            Array.Clear(bands, 0, BandCount);
            BassDb = PreampDb = 0;
            Width = Pitch = 1f;
            Save();
        }

        /// <summary>Puts the effect on a player. Playback goes on without it if the phone will not load it.</summary>
        public void Attach(MediaPlayer player)
        {
            try
            {
                player.AddAudioEffect(typeof(YMusic.Effects.ToneEffect).FullName, true, null);
                Apply();
            }
            catch (Exception error) { AppLog.Warn("sound", "effect not attached: " + error.Message); }
        }
    }
}
