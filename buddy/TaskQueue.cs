using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace MurmurBuddy
{
    public sealed partial class BuddyController
    {
        // The dashboard doesn't assign IDs. Keep only the three identifying fields,
        // not a live reference to a feed row (or a copy of its private notes).
        private sealed class QueuedTask
        {
            public string title { get; set; }
            public string due { get; set; }
            public string category { get; set; }

            internal bool Valid()
            {
                DateTime date;
                return !string.IsNullOrWhiteSpace(title) && title.IndexOfAny(new[] { '\n', '\r', '\t' }) < 0 &&
                    (category == "task" || category == "request" || category == "uncertain") &&
                    (due == "" || DateTime.TryParseExact(due, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date));
            }
        }

        private readonly List<QueuedTask> _queue = new List<QueuedTask>();
        private readonly string _queueFile = Path.Combine(Path.GetDirectoryName(CalendarFeed.FileName()), "task-queue.json");
        private Button _cancelCurrent;
        private Grid _queueItems;

        private void InitializeQueue()
        {
            _queueItems = Find<Grid>("QueueItems");
            _queueItems.SizeChanged += delegate(object sender, SizeChangedEventArgs e)
            {
                if (e.WidthChanged) RenderWaiting(e.NewSize.Width);
            };
            _cancelCurrent = Find<Button>("CancelCurrentTask");
            _cancelCurrent.Click += delegate
            {
                if (!_bubbleOpen || _morphing || _cardsOpen || _detailDay.HasValue || _queue.Count == 0) return;
                _queue.RemoveAt(0);
                SaveQueue();
                if (_queue.Count == 0 && _cancelCurrent.IsKeyboardFocused) Find<Button>("WeekTitle").Focus();
                RenderWeek();
            };

            try
            {
                if (!File.Exists(_queueFile)) return;
                var data = new JavaScriptSerializer { RecursionLimit = 5 }.Deserialize<QueuedTask[]>(File.ReadAllText(_queueFile));
                if (data == null || data.Any(t => t == null || !t.Valid())) return;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in data)
                    if (seen.Add(item.category + "\n" + item.due + "\n" + item.title)) _queue.Add(item);
            }
            catch (Exception) { _queue.Clear(); } // A missing, unreadable or invalid snapshot starts empty.
        }

        private void SaveQueue()
        {
            string temp = _queueFile + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_queueFile));
                File.WriteAllText(temp, new JavaScriptSerializer().Serialize(_queue));
                if (File.Exists(_queueFile)) File.Replace(temp, _queueFile, null);
                else File.Move(temp, _queueFile);
            }
            catch (Exception)
            {
                ShowTrayBalloon("Task queue", "Couldn't save the queue. Your change will last for this session only.",
                    System.Windows.Forms.ToolTipIcon.Warning);
            }
        }

        private int QueuePosition(CalendarFeed.Entry task)
        {
            return _queue.FindIndex(t => t.due == (task.due ?? "") && t.category == task.category &&
                string.Equals(t.title, task.title, StringComparison.OrdinalIgnoreCase));
        }

        private void AcceptTask(CalendarFeed.Entry task)
        {
            if (QueuePosition(task) >= 0) return;
            _queue.Add(new QueuedTask { title = task.title, due = task.due ?? "", category = task.category });
            SaveQueue();
        }

        private void RenderQueue()
        {
            var banner = Find<GroupBox>("TaskBanner");
            banner.Visibility = _queue.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (_queue.Count == 0) return;

            var title = Find<TextBlock>("CurrentTaskTitle");
            title.FontSize = _expanded ? 20 : 18;
            title.Text = _queue[0].title;
            title.ToolTip = title.Text;
            AutomationProperties.SetName(title, title.Text);
            AutomationProperties.SetName(banner, "Doing now: " + title.Text);
            AutomationProperties.SetName(_cancelCurrent, "Cancel current task: " + title.Text);
            _cancelCurrent.ToolTip = "Cancel \u201c" + title.Text + "\u201d and keep it in the calendar.";
            var count = Find<TextBlock>("QueueCount");
            count.Text = (_queue.Count - 1) + " waiting";
            AutomationProperties.SetName(count, count.Text);
            RenderWaiting(_queueItems.ActualWidth);
        }

        private void RenderWaiting(double width)
        {
            _queueItems.Children.Clear();
            _queueItems.ColumnDefinitions.Clear();
            if (_queue.Count < 2 || width <= 0) return;
            int font = _expanded ? 14 : 13;
            double used = 0;
            var more = Label("", font, (Brush)_bubbleRoot.FindResource("QueueAccent"), true);
            for (int i = 1; i < _queue.Count; i++)
            {
                string title = _queue[i].title;
                var item = new DockPanel { Margin = new Thickness(0, 0, _expanded ? 24 : 14, 0), ToolTip = title };
                item.Children.Add(new Border {
                    Background = (Brush)_bubbleRoot.FindResource("QueueChip"), CornerRadius = new CornerRadius(5),
                    MinWidth = 18, Height = 18, Padding = new Thickness(3, 0, 3, 0), Margin = new Thickness(0, 0, 6, 0),
                    Child = Label(i.ToString(), 12, Cream, true)
                });
                var text = Label(title, font, Cream, false);
                text.TextAlignment = TextAlignment.Left;
                text.TextTrimming = TextTrimming.CharacterEllipsis;
                AutomationProperties.SetAutomationId(text, "QueueItem-" + i);
                AutomationProperties.SetName(text, "Queued " + i + ": " + title);
                item.Children.Add(text);

                // Measure natural widths, reserving a summary for any remaining titles.
                // Star columns share a shortage so even two long names both stay visible.
                var unconstrained = new Size(double.PositiveInfinity, double.PositiveInfinity);
                item.Measure(unconstrained);
                double natural = Math.Ceiling(item.DesiredSize.Width) + 2;
                int left = _queue.Count - i - 1;
                more.Text = left == 0 ? "" : "+" + left + " more";
                more.Measure(unconstrained);
                if (i > 2 && used + natural + more.DesiredSize.Width > width)
                {
                    more.Text = "+" + (left + 1) + " more";
                    more.ToolTip = string.Join("\n", _queue.Skip(i).Select(t => t.title));
                    AutomationProperties.SetAutomationId(more, "QueueMore");
                    AutomationProperties.SetName(more, more.Text + ": " + string.Join(", ", _queue.Skip(i).Select(t => t.title)));
                    _queueItems.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(more, i - 1);
                    _queueItems.Children.Add(more);
                    break;
                }
                _queueItems.ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = natural });
                Grid.SetColumn(item, i - 1);
                _queueItems.Children.Add(item);
                used += natural;
            }
        }
    }
}
