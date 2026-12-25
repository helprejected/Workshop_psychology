using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace MurmurBuddy
{
    public sealed partial class BuddyController
    {
        private bool _lightPopup;
        private Button _themeToggle, _cardThemeToggle;
        private Brush Cream, Lavender, Muted, DayFill, WornFill, TodayFill, WornDay, TodayDay,
            PastDate, TodayDate, TodayOutline, TileFill, DayLine, RecordingInk;
        private Brush[] LoadedDays, SheetColors, SheetLines;

        // Keep presentation preferences independent of voice credentials and task data.
        private static string ThemeFile()
        {
            return Path.Combine(Path.GetDirectoryName(CalendarFeed.FileName()), "popup-theme.txt");
        }

        private void InitializePopupTheme()
        {
            _themeToggle = Find<Button>("ThemeToggle");
            _cardThemeToggle = Find<Button>("CardThemeToggle");
            _themeToggle.Click += SwitchPopupTheme;
            _cardThemeToggle.Click += SwitchPopupTheme;
            try
            {
                string file = ThemeFile();
                _lightPopup = File.Exists(file) && File.ReadAllText(file).Trim() == "light";
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            ApplyPopupTheme();
        }

        private void SwitchPopupTheme(object sender, RoutedEventArgs e)
        {
            // Do not keep even a single frame of the old cloud or faded-out calendar.
            if (_morphing) ResetMorph();
            _lightPopup = !_lightPopup;
            ApplyPopupTheme();
            if (!_cardsOpen) RenderWeek();
            try
            {
                string file = ThemeFile();
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, _lightPopup ? "light" : "dark");
            }
            catch (IOException) { ThemeNotSaved(); }
            catch (UnauthorizedAccessException) { ThemeNotSaved(); }
        }

        private void ThemeNotSaved()
        {
            foreach (var button in new[] { _themeToggle, _cardThemeToggle })
                button.ToolTip = AutomationProperties.GetName(button) + " (preference could not be saved)";
        }

        private static SolidColorBrush Tone(int rgb)
        {
            var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            brush.Freeze();
            return brush;
        }

        private static Brush[] Ramp(params int[] colors)
        {
            return Array.ConvertAll<int, Brush>(colors, rgb => Tone(rgb));
        }

        private Brush ThemeBrush(string key, int dark, int light)
        {
            var brush = Tone(_lightPopup ? light : dark);
            _bubbleRoot.Resources[key] = brush;
            return brush;
        }

        private void ApplyPopupTheme()
        {
            Cream = ThemeBrush("PopupInk", 0xfff8ef, 0x39255f);
            Lavender = ThemeBrush("PopupAccent", 0xd4bcff, 0x623c9d);
            Muted = ThemeBrush("PopupMuted", 0xd2c7e6, 0x625075);
            DayLine = ThemeBrush("DayLine", 0x514669, 0xcdbde0);
            TileFill = ThemeBrush("TileFill", 0x41365f, 0xfffdf9);
            ThemeBrush("ControlFill", 0x382f53, 0xe8dcf6);
            ThemeBrush("ScrollThumb", 0xbaa6dc, 0x9177b6);
            ThemeBrush("MiniCardFill", 0x4d4168, 0xf8efff);
            ThemeBrush("DiscardInk", 0xffb5cd, 0x983950);
            ThemeBrush("HoverFill", 0x50416e, 0xe1d3f6);
            ThemeBrush("FocusInk", 0xc3a2ff, 0x7550bc);
            ThemeBrush("GoldStar", 0xffda86, 0xd68c32);
            ThemeBrush("SmallStars", 0xc5abff, 0x956fcb);
            ThemeBrush("DayFocus", 0xffda86, 0x984d18);
            ThemeBrush("EmptyInk", 0xd9cbea, 0x65527c);
            ThemeBrush("CardHintInk", 0xe1d6f1, 0x56416e);
            ThemeBrush("VoiceInk", 0xe2d9f1, 0x65527c);
            ThemeBrush("QueueFill", 0x302642, 0xf9edcf);
            ThemeBrush("QueueEdge", 0x302642, 0xce9953);
            ThemeBrush("QueueAccent", 0xffdc8c, 0x52361b);
            ThemeBrush("QueueChip", 0x58476d, 0xecd09c);
            var tint = _lightPopup ? Tone(0x7544ae).Color : Tone(0xd4bcff).Color;
            _bubbleRoot.Resources["DayHover"] = new SolidColorBrush(tint) { Opacity = 0.07 };
            _bubbleRoot.Resources["DayPress"] = new SolidColorBrush(tint) { Opacity = 0.145 };
            DayFill = Tone(_lightPopup ? 0xebe4f7 : 0x2c2644);
            WornFill = Tone(_lightPopup ? 0xffeee7 : 0x503959);
            TodayFill = Tone(_lightPopup ? 0xfff8e9 : 0x48385c);
            WornDay = Tone(_lightPopup ? 0xffeee7 : 0x3c2a42);
            TodayDay = Tone(_lightPopup ? 0xfff8ef : 0x332944);
            PastDate = Tone(_lightPopup ? 0x993648 : 0xffb5af);
            TodayDate = Tone(_lightPopup ? 0x854a12 : 0xffd191);
            TodayOutline = Tone(_lightPopup ? 0x865ebd : 0xd4bcff);
            RecordingInk = Tone(_lightPopup ? 0x993648 : 0xffb6c1);

            // Depth keeps growing to eight, but the colors settle at five tasks.
            LoadedDays = _lightPopup ? Ramp(0xeee7fb,0xf2e7f6,0xf7e9f0,0xfbece9,0xfff0e8) :
                Ramp(0x2d2746,0x302845,0x342944,0x392a43,0x3e2c42);
            SheetColors = _lightPopup ? Ramp(0xd7c6f1,0xe1c7e4,0xe9c8d4,0xf0cabe,0xf6cdb7) :
                Ramp(0x9382b5,0x9c81a9,0xa77e98,0xaf7c87,0xb87972);
            SheetLines = _lightPopup ? Ramp(0x9e88c6,0xa987b2,0xb5839b,0xbf847f,0xc9876d) :
                Ramp(0x433556,0x453452,0x49334b,0x4d3247,0x51313e);

            foreach (var button in new[] { _themeToggle, _cardThemeToggle })
            {
                string action = _lightPopup ? "Switch to dark mode" : "Switch to light mode";
                button.Content = _lightPopup ? "\uE708" : "\uE706";
                button.ToolTip = action;
                AutomationProperties.SetName(button, action);
                AutomationProperties.SetHelpText(button, action);
            }
            _voiceStatus.Foreground = _capture != null ? RecordingInk : Cream;
            _remindButton.Background = _reminderActive ? TileFill : Brushes.Transparent;
            Find<Image>("CardHeading").Source = _lightPopup ? CardArt.DayHeading : CardArt.Heading;
            Find<Image>("CloudPixels").Source = _lightPopup ? CloudArt.DayBody : CloudArt.Body;
            Find<Image>("ThoughtPixels").Source = _lightPopup ? CloudArt.DayTail : CloudArt.Tail;
            _bloom.Source = null;
        }
    }
}
