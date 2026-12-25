using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MurmurBuddy
{
    public sealed partial class BuddyController
    {
        private Window _voiceSettings;

        private void OnVoiceSettings(object sender, EventArgs e)
        {
            HideBubble(false);
            if (_voiceSettings != null)
            {
                _voiceSettings.Activate();
                return;
            }
            var view = ((DataTemplate)_window.Resources["VoiceSettingsView"]).LoadContent();
            var dialog = new Window
            {
                Title = "Murmur buddy - OpenRouter settings", Owner = _window, Topmost = true,
                Width = 398, MaxWidth = SystemParameters.WorkArea.Width,
                MaxHeight = SystemParameters.WorkArea.Height, SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterScreen, ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush(Color.FromRgb(253, 252, 255)), Content = view
            };
            _voiceSettings = dialog;
            var key = (PasswordBox)LogicalTreeHelper.FindLogicalNode(view, "KeyBox");
            var model = (TextBox)LogicalTreeHelper.FindLogicalNode(view, "ModelBox");
            var hint = (TextBlock)LogicalTreeHelper.FindLogicalNode(view, "KeyHint");
            var status = (TextBlock)LogicalTreeHelper.FindLogicalNode(view, "SettingsStatus");
            var clear = (Button)LogicalTreeHelper.FindLogicalNode(view, "ClearKey");
            var save = (Button)LogicalTreeHelper.FindLogicalNode(view, "SaveKey");
            var close = (Button)LogicalTreeHelper.FindLogicalNode(view, "CloseSettings");
            Action refresh = delegate
            {
                try
                {
                    model.Text = VoiceAI.Model;
                    hint.Text = VoiceAI.HasKey ? "Key saved. Leave blank to keep it." : "No key saved.";
                }
                catch { status.Text = "Could not read OpenRouter settings."; }
            };
            refresh();
            clear.Click += delegate
            {
                key.Clear();
                try { VoiceAI.Clear(); status.Text = "Key cleared."; refresh(); }
                catch { status.Text = "Could not clear the saved key."; }
            };
            save.Click += delegate
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(model.Text)) { status.Text = "Enter an audio model ID."; return; }
                    if (string.IsNullOrWhiteSpace(key.Password) && !VoiceAI.HasKey)
                    {
                        status.Text = "Enter your OpenRouter API key.";
                        return;
                    }
                    VoiceAI.Configure(model.Text.Trim(), key.Password.Trim());
                    dialog.Close();
                }
                catch { status.Text = "Could not save. Check your key and model ID."; }
            };
            close.Click += delegate { dialog.Close(); };
            dialog.Closed += delegate { key.Clear(); _voiceSettings = null; };
            dialog.Show();
            key.Focus();
        }
    }
}
