using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace MurmurBuddy
{
    public sealed partial class BuddyController
    {
        private Button _recordButton, _discardButton;
        private TextBlock _micStatus, _voiceNotice, _voiceStatus;
        private Border _recordingBadge;
        private readonly Stopwatch _elapsed = new Stopwatch();
        private DispatcherTimer _voiceTimer;
        private MicCapture _capture;
        private string _endpoint, _micName, _result;
        private bool _busy, _failed;

        private void InitializeVoice()
        {
            _recordButton = Find<Button>("RecordButton");
            _discardButton = Find<Button>("DiscardButton");
            _micStatus = Find<TextBlock>("MicStatus");
            _voiceNotice = Find<TextBlock>("VoiceNotice");
            _voiceStatus = Find<TextBlock>("VoiceStatus");
            _recordingBadge = Find<Border>("RecordingBadge");
            _voiceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _voiceTimer.Tick += delegate
            {
                if (_capture == null) return;
                string error = CaptureError();
                if (error != null) FinishRecording(false, error);
                else ShowElapsed();
            };
            _recordButton.Click += delegate
            {
                if (_busy) return;
                if (_capture == null) StartRecording();
                else FinishRecording(true, null);
            };
            _discardButton.Click += delegate { FinishRecording(false, null); };
        }

        // Match the tray's stable numbering when two endpoints share a name.
        private string CheckInput(out string id, out string name)
        {
            id = name = null;
            try
            {
                string selected = AudioInputs.Load();
                if (string.IsNullOrEmpty(selected)) return "Choose a microphone in the tray menu.";
                var devices = AudioInputs.ListActive();
                string label;
                if (!devices.TryGetValue(selected, out label))
                {
                    name = AudioInputs.SavedName();
                    return "Microphone disconnected. Check Input device in the tray menu.";
                }
                var matches = devices.Where(d => StringComparer.CurrentCultureIgnoreCase.Equals(d.Value, label))
                    .Select(d => d.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
                name = label;
                if (matches.Count > 1) name += " (" + (1 + matches.FindIndex(k => StringComparer.OrdinalIgnoreCase.Equals(k, selected))) + ")";
                id = selected;
            }
            catch { return "Could not check your microphone. Reopen to retry."; }
            try
            {
                if (!VoiceAI.HasKey || string.IsNullOrWhiteSpace(VoiceAI.Model))
                    return "Set up OpenRouter settings in the tray menu.";
            }
            catch { return "Could not read OpenRouter settings."; }
            return null;
        }

        private void RefreshVoice()
        {
            bool recording = _capture != null;
            bool active = recording || _busy;
            if (!active) CheckInput(out _endpoint, out _micName);
            bool show = active || !string.IsNullOrEmpty(_result);
            Find<Border>("VoicePanel").Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            _micStatus.Text = "Mic: " + _micName;
            _micStatus.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
            _voiceNotice.Text = _busy ? "Waiting for OpenRouter..." :
                "Stop & analyze sends your audio to OpenRouter. At 5 minutes, unsent audio is discarded.";
            _voiceNotice.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            DockPanel.SetDock(Find<StackPanel>("VoiceActions"), Dock.Right);
            string action = recording ? "Stop & analyze" : _busy ? "Analyzing..." : "Start recording";
            _recordButton.Content = active ? action : "\uE720";
            _recordButton.FontFamily = new FontFamily(active ? "Segoe UI" : "Segoe MDL2 Assets");
            _recordButton.FontSize = active ? 14 : 16;
            _recordButton.ToolTip = action;
            System.Windows.Automation.AutomationProperties.SetName(_recordButton, action);
            _recordButton.IsEnabled = !_busy;
            _discardButton.Visibility = _recordingBadge.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
            if (_notifyIcon != null) _notifyIcon.Text = recording ? "Murmur buddy - Recording" : "Murmur buddy";
            _voiceStatus.Foreground = recording ? RecordingInk : Cream;
            _voiceStatus.Text = _result;
            _voiceStatus.Visibility = recording || !string.IsNullOrEmpty(_result) ? Visibility.Visible : Visibility.Collapsed;
            if (recording) ShowElapsed();
            string feedback = null;
            if (show && !active && !_failed && _result != "Recording discarded. Nothing sent.")
            {
                try { feedback = VoiceAI.LatestFeedback(); }
                catch { feedback = "Could not read your latest feedback."; }
            }
            Find<TextBlock>("FeedbackText").Text = feedback;
            Find<Border>("FeedbackCard").Visibility = string.IsNullOrWhiteSpace(feedback) ? Visibility.Collapsed : Visibility.Visible;
            if (_bubbleOpen)
            {
                UpdateBubblePosition();
                if (show) Find<ScrollViewer>("CheckInScroll").ScrollToBottom();
            }
            UpdateTrayMenuState();
        }

        private void ShowElapsed()
        {
            _voiceStatus.Text = "Recording   " + _elapsed.Elapsed.ToString(@"mm\:ss") + " / 05:00";
        }

        private void StartRecording()
        {
            string id, name;
            string problem = CheckInput(out id, out name);
            if (problem != null)
            {
                ReportVoice(problem, true);
                return;
            }
            if (id != _endpoint || name != _micName)
            {
                ReportVoice("Settings changed. Check the microphone before starting.", true);
                return;
            }
            try
            {
                _capture = new MicCapture();
                _elapsed.Restart();
                _capture.Start(id);
            }
            catch
            {
                ReleaseCapture();
                ReportVoice("Could not start. Check the microphone and Windows permissions.", true);
                return;
            }
            _result = null;
            _voiceTimer.Start();
            RefreshVoice();
        }

        private string CaptureError()
        {
            if (_elapsed.Elapsed >= TimeSpan.FromMinutes(5)) return "5-minute limit reached. Recording discarded.";
            try { if (string.IsNullOrEmpty(_capture.Error)) return null; }
            catch { }
            return "Microphone interrupted. Recording discarded.";
        }

        private void ReleaseCapture()
        {
            _voiceTimer.Stop();
            _elapsed.Stop();
            if (_capture == null) return;
            try { _capture.Dispose(); }
            catch { }
            _capture = null;
        }

        private void ShutdownVoice()
        {
            _closing = true;
            ReleaseCapture();
        }

        private void FinishRecording(bool send, string error)
        {
            if (_capture == null) return;
            byte[] wav = null;
            try
            {
                if (send && (error = CaptureError()) == null)
                {
                    wav = _capture.Stop();
                    error = CaptureError();
                    if (wav == null || wav.Length == 0) error = "No audio received. Recording discarded.";
                }
            }
            catch { error = "Could not finish recording. Audio discarded."; }
            finally { ReleaseCapture(); }
            if (!send || error != null)
            {
                if (wav != null) Array.Clear(wav, 0, wav.Length);
                ReportVoice(error ?? "Recording discarded. Nothing sent.", error != null);
                return;
            }

            _busy = true;
            _result = null;
            RefreshVoice();
            Dispatcher dispatcher = _window.Dispatcher;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string message;
                bool failed = false;
                try { message = VoiceAI.Analyze(wav); }
                catch (Exception ex) { failed = true; message = "Analysis failed. " + ex.Message; }
                finally { Array.Clear(wav, 0, wav.Length); }
                if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_closing) return;
                    _busy = false;
                    ReportVoice(message, failed);
                }));
            });
        }

        private void ReportVoice(string message, bool failed)
        {
            _result = message;
            _failed = failed;
            RefreshVoice();
            if (!_bubbleOpen) ShowTrayBalloon("Murmur buddy", failed ? message : "Check-in complete. Open your buddy for feedback.",
                failed ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
        }
    }
}
