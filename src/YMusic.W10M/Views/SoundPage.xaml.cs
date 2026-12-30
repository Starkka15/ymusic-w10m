// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// Upstream's sound sheet: equalizer presets and bands, preamp, bass, stereo width, speed and pitch.
using System;
using System.Collections.Generic;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Navigation;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    public sealed partial class SoundPage : Page
    {
        private readonly List<Slider> bandSliders = new List<Slider>();
        private readonly List<TextBlock> bandValues = new List<TextBlock>();
        private readonly List<Button> presetButtons = new List<Button>();
        // True while the sliders are being set from code: before the page is built (a slider whose
        // minimum is above zero reports a change while the page loads) and while values are shown.
        private bool showing = true;

        public SoundPage()
        {
            InitializeComponent();
            for (int i = 0; i < SoundService.BandCount; i++)
            {
                BandGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var column = new Grid();
                column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var value = new TextBlock { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Ui.Brush("DimBrush") };
                var slider = new Slider
                {
                    Orientation = Orientation.Vertical, Minimum = -SoundService.MaxDb, Maximum = SoundService.MaxDb, StepFrequency = 1,
                    HorizontalAlignment = HorizontalAlignment.Center, IsThumbToolTipEnabled = false, Tag = i,
                };
                slider.ValueChanged += OnBand;
                var label = new TextBlock { Text = SoundService.BandLabels[i], FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Ui.Brush("DimBrush") };
                Grid.SetRow(slider, 1);
                Grid.SetRow(label, 2);
                column.Children.Add(value);
                column.Children.Add(slider);
                column.Children.Add(label);
                Grid.SetColumn(column, i);
                BandGrid.Children.Add(column);
                bandSliders.Add(slider);
                bandValues.Add(value);
            }
            foreach (var preset in SoundService.Presets)
            {
                var chosen = preset;
                var button = new Button { Content = preset.Name, Margin = new Thickness(4, 0, 4, 0), Height = 34, FontSize = 13 };
                button.Click += (sender, e) => { SoundService.Instance.SetBands(chosen.Bands); Show(); };
                PresetRow.Children.Add(button);
                presetButtons.Add(button);
            }
        }

        protected override void OnNavigatedTo(NavigationEventArgs e) { Show(); }

        private static string Db(double value) { return (value > 0 ? "+" : "") + value.ToString("0") + " dB"; }

        private void Show()
        {
            showing = true;
            var sound = SoundService.Instance;
            var bands = sound.Bands;
            for (int i = 0; i < bandSliders.Count; i++)
            {
                bandSliders[i].Value = bands[i];
                bandValues[i].Text = (bands[i] > 0 ? "+" : "") + bands[i].ToString("0");
            }
            string preset = sound.PresetName;
            foreach (var button in presetButtons) button.Style = Ui.Look((string)button.Content == preset ? "PrimaryPill" : "Pill");
            PreampSlider.Value = sound.PreampDb;
            BassSlider.Value = sound.BassDb;
            WidthSlider.Value = sound.Width;
            SpeedSlider.Value = PlayerService.Instance.Speed;
            PitchSlider.Value = sound.Pitch;
            ShowLabels();
            showing = false;
        }

        private void ShowLabels()
        {
            PreampSlider.Header = "Volume trim  " + Db(PreampSlider.Value);
            BassSlider.Header = "Bass  " + Db(BassSlider.Value);
            WidthSlider.Header = "Stereo width  " + WidthSlider.Value.ToString("0.00") + (Math.Abs(WidthSlider.Value - 1) < 0.02 ? " (normal)" : "");
            SpeedSlider.Header = "Speed  " + SpeedSlider.Value.ToString("0.00") + "x";
            PitchSlider.Header = "Pitch  " + PitchSlider.Value.ToString("0.00") + "x";
        }

        private void OnBand(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (showing) return;
            var slider = (Slider)sender;
            SoundService.Instance.SetBand((int)slider.Tag, (float)slider.Value);
            Show();
        }

        private void OnPreamp(object sender, RangeBaseValueChangedEventArgs e) { if (showing) return; SoundService.Instance.SetPreamp((float)e.NewValue); ShowLabels(); }
        private void OnBass(object sender, RangeBaseValueChangedEventArgs e) { if (showing) return; SoundService.Instance.SetBass((float)e.NewValue); ShowLabels(); }
        private void OnWidth(object sender, RangeBaseValueChangedEventArgs e) { if (showing) return; SoundService.Instance.SetWidth((float)e.NewValue); ShowLabels(); }
        private void OnPitch(object sender, RangeBaseValueChangedEventArgs e) { if (showing) return; SoundService.Instance.SetPitch((float)e.NewValue); ShowLabels(); }
        private void OnSpeed(object sender, RangeBaseValueChangedEventArgs e) { if (showing) return; PlayerService.Instance.SetSpeed(e.NewValue); ShowLabels(); }

        private void OnReset(object sender, RoutedEventArgs e)
        {
            SoundService.Instance.Reset();
            PlayerService.Instance.SetSpeed(1.0);
            Show();
        }
    }
}
