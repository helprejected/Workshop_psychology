using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace MurmurBuddy
{
    internal sealed class CalendarFeed
    {
        internal sealed class Entry
        {
            public string title { get; set; }
            public string due { get; set; }
            public string priority { get; set; }
            public string category { get; set; }
            public string details { get; set; }
            public string requester { get; set; }
            internal DateTime Date;

            public bool Matches(Entry other)
            {
                return Date == other.Date && priority == other.priority && title == other.title &&
                    category == other.category && details == other.details && requester == other.requester;
            }
        }

        public Entry[] tasks { get; set; }

        internal static string FileName()
        {
            string root = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (string.IsNullOrWhiteSpace(root))
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Local");
            return Path.Combine(root, "MurmurBuddy", "calendar.json");
        }

        internal static DateTime LastWrite()
        {
            try { return File.GetLastWriteTimeUtc(FileName()); }
            catch { return DateTime.MinValue; }
        }

        internal static List<Entry> Read()
        {
            var items = new List<Entry>();
            try
            {
                var serializer = new JavaScriptSerializer { RecursionLimit = 8 };
                using (var file = File.Open(FileName(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(file))
                {
                    if (file.Length > serializer.MaxJsonLength) return null;
                    var feed = serializer.Deserialize<CalendarFeed>(reader.ReadToEnd());
                    if (feed == null || feed.tasks == null) return null;
                    foreach (var item in feed.tasks)
                    {
                        if (item == null || string.IsNullOrWhiteSpace(item.title)) continue;
                        if (item.category != "task" && item.category != "request" && item.category != "uncertain") continue;
                        item.title = item.title.Trim().Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
                        item.details = (item.details ?? "").Trim().Replace("\r\n", "\n").Replace('\r', '\n');
                        item.requester = Regex.Replace((item.requester ?? "").Trim(), @"\s+", " ");
                        if (string.IsNullOrEmpty(item.due)) item.Date = DateTime.MaxValue;
                        else if (!DateTime.TryParseExact(item.due, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out item.Date)) continue;
                        items.Add(item);
                    }
                }
            }
            catch (FileNotFoundException) { return items; }
            catch (DirectoryNotFoundException) { return items; }
            catch { return null; } // Retry a partial write without clearing the last good week.
            return items.Where(t => t.Date != DateTime.MaxValue).OrderBy(t => t.Date)
                .ThenBy(t => t.priority == "high" ? 0 : t.priority == "medium" ? 1 : 2)
                .ThenBy(t => t.title, StringComparer.CurrentCultureIgnoreCase)
                .Concat(items.Where(t => t.Date == DateTime.MaxValue)).ToList();
        }
    }

    public sealed partial class BuddyController
    {
        private DateTime _calendarDay, _calendarWrite;
        private List<CalendarFeed.Entry> _tasks = new List<CalendarFeed.Entry>();
        private FileSystemWatcher _calendarWatcher;
        private readonly DispatcherTimer _calendarDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(85) };
        private bool _retryCalendar;
        private int _weekOffset;
        private bool _expanded;
        private Border _hoverDay;
        private const int AgendaLabelWidth = 88;
        private readonly System.Windows.Threading.DispatcherTimer _hoverTimer =
            new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };

        private void InitializeCalendar()
        {
            InitializeQueue();
            _calendarDebounce.Tick += delegate
            {
                _calendarDebounce.Stop();
                RefreshCalendar(false, true);
            };
            Find<Button>("BackToWeek").Click += delegate { BackToWeek(); };
            _bubbleRoot.MouseLeave += delegate
            {
                if (!_bubbleOpen || !_expanded || _cardsOpen) return;
                if (!_morphing) _hoverTimer.Start();
            };
            _bubbleRoot.MouseEnter += delegate { if (_expanded) _hoverTimer.Stop(); };
            _hoverTimer.Tick += delegate
            {
                _hoverTimer.Stop();
                if (!_bubbleOpen || _morphing || _cardsOpen) return;
                if (!_expanded && _hoverDay != null && _hoverDay.IsMouseOver && _hoverDay.Parent != null)
                    SetExpanded(true, true);
                else if (_expanded && !_bubbleRoot.IsMouseOver)
                {
                    // A transparent gap near a scallop or the thought tail may not
                    // receive mouse messages. Don't collapse while still in the frame.
                    if (PointerInPopup()) _hoverTimer.Start();
                    else SetExpanded(false, true);
                }
            };
            Find<Button>("PrevWeek").Click += delegate { ChangeWeek(-1); };
            Find<Button>("NextWeek").Click += delegate { ChangeWeek(1); };
            Find<Button>("WeekTitle").Click += delegate
            {
                if (_weekOffset != 0) ChangeWeek(-_weekOffset);
                else SetExpanded(!_expanded);
            };
        }

        private void ChangeWeek(int delta)
        {
            _weekOffset = Math.Max(-5200, Math.Min(5200, _weekOffset + delta));
            RenderWeek();
        }

        private void OnDayEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_bubbleOpen || _expanded || _morphing) return;
            _hoverDay = (Border)sender;
            _hoverTimer.Stop();
            _hoverTimer.Start();
        }

        private void OnDayLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (sender != _hoverDay) return;
            _hoverDay = null;
            _hoverTimer.Stop();
        }

        private static TextBlock Label(string text, int size, Brush color, bool bold)
        {
            return new TextBlock { Text = text, FontSize = size, Foreground = color,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
        }

        // Only bind short word/number pairs in the tile. Keep the feed and tooltip unchanged.
        private static string TileTitle(string title)
        {
            return Regex.Replace(title, @"(?<!\S)([\p{L}\p{N}]{1,10}) (#?\d{1,3}[a-zA-Z]?)\z", "$1\u00A0$2");
        }

        private void WatchCalendar()
        {
            if (_calendarWatcher != null) return;
            try
            {
                string path = CalendarFeed.FileName();
                if (!Directory.Exists(Path.GetDirectoryName(path))) return;
                _calendarWatcher = new FileSystemWatcher(Path.GetDirectoryName(path), Path.GetFileName(path));
                _calendarWatcher.Changed += CalendarChanged;
                _calendarWatcher.Created += CalendarChanged;
                _calendarWatcher.Deleted += CalendarChanged;
                _calendarWatcher.Renamed += CalendarChanged;
                _calendarWatcher.Error += CalendarChanged;
                _calendarWatcher.EnableRaisingEvents = true;
            }
            catch (IOException) { StopWatchingCalendar(); }
            catch (UnauthorizedAccessException) { StopWatchingCalendar(); }
            catch (ArgumentException) { StopWatchingCalendar(); }
        }

        private void CalendarChanged(object sender, EventArgs e)
        {
            _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
            {
                if (sender != _calendarWatcher) return;
                if (e is System.IO.ErrorEventArgs) StopWatchingCalendar();
                _calendarDebounce.Stop();
                _calendarDebounce.Start();
            }));
        }

        private void StopWatchingCalendar()
        {
            _calendarDebounce.Stop();
            if (_calendarWatcher != null) _calendarWatcher.Dispose();
            _calendarWatcher = null;
        }

        private void RefreshCalendar(bool force, bool notified = false)
        {
            WatchCalendar();
            DateTime today = DateTime.Today, stamp = CalendarFeed.LastWrite();
            if (!force && !notified && !_retryCalendar && today == _calendarDay && stamp == _calendarWrite) return;
            var items = CalendarFeed.Read();
            _retryCalendar = items == null;
            if (items == null) items = _tasks;
            _calendarWrite = stamp;
            if (!force && today == _calendarDay && items.Count == _tasks.Count &&
                items.Zip(_tasks, (a, b) => a.Matches(b)).All(same => same)) return;
            _calendarDay = today;
            _tasks = items;
            if (_bubbleOpen || force) RenderWeek();
        }

        // Progress from lavender to muted terracotta. The date ink and the
        // lavender today outline are independent of the number of sheets.
        private const int SheetStep = 4, MaxSheets = 8;

        private Border PaperStack(Border face, int sheets, int tier)
        {
            // Only the painted layers participate in hit testing; in particular
            // the open space either side of a narrower bottom leaf is not a day.
            var layers = new Grid();
            for (int i = sheets; i > 0; i--)
            {
                layers.Children.Add(new Border {
                    Height = 15, VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(2 * i, 0, 2 * i, (sheets - i) * SheetStep),
                    Background = SheetColors[tier], BorderBrush = SheetLines[tier],
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(0, 0, 9, 9)
                });
            }
            face.Margin = new Thickness(0, 0, 0, sheets * SheetStep);
            layers.Children.Add(face);
            return new Border { Child = layers };
        }

        private void RenderWeek(bool preparingMorph = false)
        {
            if (_cardsOpen) return;
            if (_morphing && !preparingMorph)
            {
                _refreshAfterMorph = true;
                return;
            }
            if (_detailDay.HasValue)
            {
                RenderDate();
                return;
            }
            if (_hoverDay != null)
            {
                _hoverTimer.Stop();
                _hoverDay = null;
            }
            RenderQueue();
            var week = Find<UniformGrid>("Week");
            var agenda = Find<StackPanel>("Agenda");
            bool banner = _queue.Count > 0;
            bool condensed = _expanded && banner && _stage.Height < 680;
            Find<Grid>("WeekNavigation").Margin = new Thickness(3, 0, 3, condensed ? 4 : 7);
            Find<Border>("WeekFooter").Padding = new Thickness(0, banner ? 7 : 4, 0, 0);
            agenda.Margin = new Thickness(5, banner ? 8 : 6, 5, banner ? 8 : 6);
            var focused = week.Children.OfType<Button>().FirstOrDefault(b => b.IsKeyboardFocused);
            week.Children.Clear();
            agenda.Children.Clear();
            var culture = CultureInfo.InvariantCulture;
            DateTime start = _calendarDay.AddDays(_weekOffset * 7 - ((int)_calendarDay.DayOfWeek + 6) % 7);
            var end = start.AddDays(6);
            var title = Find<Button>("WeekTitle");
            string caption = _weekOffset == 0 ? "This week" : start.ToString("MMM d", culture) + " – " + end.ToString("MMM d, yyyy", culture);
            Find<TextBlock>("WeekCaption").Text = caption;
            Find<System.Windows.Shapes.Path>("WeekIcon").Data = Geometry.Parse(_weekOffset != 0 ?
                "M6,1 L1,6 L6,11 M1,6 H9 Q13,6 13,10 V13" : _expanded ?
                "M13,1 L8,6 V1 M8,6 H13 M1,13 L6,8 V13 M6,8 H1" :
                "M7,1 H13 V7 M13,1 L8,6 M1,7 V13 H7 M1,13 L6,8");
            title.ToolTip = _weekOffset != 0 ? "Return to this week" : _expanded ? "Compact week" : "Expand week";
            System.Windows.Automation.AutomationProperties.SetName(title, caption + ", " + title.ToolTip);
            var within = _tasks.Where(t => t.Date >= start && t.Date <= end).ToList();
            var days = within.ToLookup(t => t.Date);
            int maxSheets = Math.Min(MaxSheets, days.Select(g => g.Count()).DefaultIfEmpty().Max());
            int hidden = 0;
            for (int i = 0; i < 7; i++)
            {
                DateTime date = start.AddDays(i);
                var tasks = days[date].ToList();
                int sheets = Math.Min(tasks.Count, MaxSheets);
                int tier = Math.Min(sheets, SheetColors.Length) - 1;
                bool today = date == _calendarDay;
                var day = new StackPanel();
                var ink = tasks.Count == 0 ? (today ? Lavender : Cream) : DateInk(date, Cream);
                var heading = Label(date.ToString(_expanded ? "ddd, MMM d" : "ddd", culture), 13, ink, true);
                day.Children.Add(heading);
                if (_expanded)
                {
                    heading.TextAlignment = TextAlignment.Left;
                    heading.Margin = new Thickness(3, 0, 0, condensed ? 0 : 4);
                    int shown = Math.Min(tasks.Count, condensed ? 1 : 2);
                    // On a short stage the queue takes the space of the second preview.
                    // Keep the full-width dates and use the existing +N count for the rest.
                    foreach (var task in tasks.Take(shown))
                    {
                        var name = Label(TileTitle(task.title), 13, Cream, false);
                        name.TextAlignment = TextAlignment.Left;
                        name.TextWrapping = TextWrapping.Wrap;
                        name.TextTrimming = TextTrimming.CharacterEllipsis;
                        bool busy = tasks.Count > 1;
                        name.MaxHeight = busy ? 39 : 57;
                        var tile = new StackPanel();
                        tile.Children.Add(name);
                        var pin = PaperWear.Priority(task, condensed ? 14 : 16);
                        AutomationProperties.SetHelpText(name, PaperWear.PriorityName(task) + " priority");
                        pin.HorizontalAlignment = HorizontalAlignment.Left;
                        if (task.priority == "low") pin.Visibility = Visibility.Hidden;
                        pin.Margin = new Thickness(0, condensed ? 1 : busy ? 4 : 9, 0, 0);
                        tile.Children.Add(pin);
                        var paper = new Border { Background = date < _calendarDay ? WornFill : today ? TodayFill : TileFill,
                            CornerRadius = new CornerRadius(7, 7, 0, 7), Padding = condensed ? new Thickness(6, 3, 6, 3) : new Thickness(6, 5, 6, 5),
                            Margin = new Thickness(0, condensed ? 3 : 5, 0, 0), Child = tile,
                            ToolTip = task.title + " \u00b7 " + pin.ToolTip + " \u00b7 " + PaperWear.Urgency(task, _calendarDay) };
                        day.Children.Add(PaperWear.Wrap(paper, task, _calendarDay, 21));
                    }
                    if (tasks.Count > shown)
                    {
                        hidden += tasks.Count - shown;
                        day.Children.Add(Label("+" + (tasks.Count - shown) + " more", 12, Lavender, false));
                    }
                }
                else
                {
                    var dayDate = Label(date.ToString("MMM d", culture), 14, ink, true);
                    dayDate.Margin = new Thickness(0, 2, 0, 0);
                    day.Children.Add(dayDate);
                    // Entries on the same day are already sorted by priority.
                    if (tasks.Count > 0)
                    {
                        var marks = new StackPanel { Orientation = Orientation.Horizontal, Height = 22,
                            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
                        marks.Children.Add(PaperWear.Priority(tasks[0], tasks[0].priority == "low" ? 12 : 15));
                        if (tasks.Count > 1) marks.Children.Add(Label(tasks.Count > 10 ? "9+" : "+" + (tasks.Count - 1), 11, Muted, false));
                        day.Children.Add(marks);
                    }
                }
                var block = new Border { Child = day, CornerRadius = new CornerRadius(10),
                    BorderBrush = today ? TodayOutline : DayLine, Background = sheets == 0 ? DayFill : LoadedDays[tier],
                    BorderThickness = today ? new Thickness(2, 2, 2, 5) : new Thickness(1, 1, 1, 3),
                    MinHeight = condensed ? 112 : _expanded ? 136 : 78, Padding = _expanded ? new Thickness(5, today ? 7 : 8, 5, 6) :
                        new Thickness(1, today ? 5 : 6, 1, 3),
                    Margin = new Thickness(3, 0, 3, 0) };
                // Keep the original rounded hover target, independent of the torn pixels.
                if (!_expanded && tasks.Count > 0)
                {
                    block.CornerRadius = new CornerRadius(10, 10, 0, 10);
                    // Extend the face over the old 3-DIP shadow so the first leaf
                    // exposes the same four DIPs as every subsequent one.
                    var inset = today ? new Thickness(0) : new Thickness(1, 1, 1, 0);
                    if (!today)
                    {
                        block.BorderThickness = new Thickness(0);
                        block.MinHeight -= inset.Top;
                        block.Padding = new Thickness(1, 6, 1, 6);
                    }
                    var paper = PaperWear.Wrap(block, tasks[0], _calendarDay, 12, today);
                    block = new Border { Child = paper, Margin = paper.Margin, CornerRadius = new CornerRadius(10),
                        Background = Brushes.Transparent, ToolTip = PaperWear.Urgency(tasks[0], _calendarDay) };
                    // The normal day border blends into the cloud. Fold the visible paper inside it.
                    paper.Margin = inset;
                }
                if (sheets != 0) block = PaperStack(block, sheets, tier);
                block.MouseEnter += OnDayEnter;
                block.MouseLeave += OnDayLeave;
                // UniformGrid gives every column the same height. Reserve the
                // unused sheet depth outside the button and its hover target.
                FrameworkElement cell = _expanded ? (FrameworkElement)DateButton(date, block) : block;
                cell.Margin = new Thickness(3, 0, 3, (maxSheets - sheets) * SheetStep);
                week.Children.Add(cell);
            }
            if (focused != null && _expanded)
            {
                var replacement = week.Children.OfType<Button>().FirstOrDefault(b => Equals(b.Tag, focused.Tag));
                if (replacement != null) replacement.Focus();
            }
            var next = within.FirstOrDefault(t => t.Date >= _calendarDay) ??
                (_weekOffset == 0 ? _tasks.FirstOrDefault(t => t.Date >= _calendarDay && t.Date != DateTime.MaxValue) : null)
                ?? within.FirstOrDefault() ?? (_weekOffset == 0 ? _tasks.FirstOrDefault() : null);
            var someday = _tasks.Where(t => t.Date == DateTime.MaxValue).ToList();
            bool primaryUndated = next != null && next.Date == DateTime.MaxValue;
            if (next == null)
            {
                var empty = Label("A clear sky  ·  No tasks this week", 14, Muted, false);
                empty.Margin = new Thickness(0, 8, 0, 8);
                agenda.Children.Add(empty);
            }
            else
            {
                string when = next.Date == DateTime.MaxValue ? "Someday" : next.Date == _calendarDay ? "Today" :
                    next.Date == _calendarDay.AddDays(1) ? "Tomorrow" : next.Date.ToString("MMM d", culture);
                var row = new DockPanel { Height = 35 };
                var count = Label(within.Count + (within.Count == 1 ? " task" : " tasks") + (_weekOffset == 0 ? " this week" : ""), 13, Muted, false);
                if (!_expanded && primaryUndated && someday.Count > 1) count.Text = "+" + (someday.Count - 1) + " more";
                DockPanel.SetDock(count, Dock.Right);
                row.Children.Add(count);
                var due = Label(when, 15, DateInk(next.Date, Lavender), true);
                if (_expanded || someday.Count > 0)
                {
                    due.Width = AgendaLabelWidth;
                    due.TextAlignment = TextAlignment.Left;
                }
                else due.Margin = new Thickness(0, 0, 12, 0);
                row.Children.Add(due);
                AddAgendaPriority(row, next, due);
                var name = Label(next.title, 15, Cream, true);
                name.TextAlignment = TextAlignment.Left;
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                name.Margin = new Thickness(0, 0, 12, 0);
                AutomationProperties.SetHelpText(name, PaperWear.PriorityName(next) + " priority");
                name.ToolTip = next.title + " \u00b7 " + PaperWear.PriorityName(next) + " priority";
                row.Children.Add(name);
                agenda.Children.Add(row);
            }
            if (_expanded && _weekOffset == 0)
            {
                foreach (var group in _tasks.Where(t => t != next && t.Date != DateTime.MaxValue &&
                    (t.Date < start || t.Date > end)).GroupBy(t => t.Date < start ? "Earlier" : "Later"))
                {
                    var first = group.First();
                    AddAgendaRow(agenda, first, group.Key, first.Date.ToString("MMM d", culture) + "  \u00b7  " + first.title, 0);
                    hidden += group.Count() - 1;
                }
            }
            if (_weekOffset == 0)
            {
                int shown = Math.Min(someday.Count, _expanded ? 2 : 1);
                int more = someday.Count - shown;
                for (int i = primaryUndated ? 1 : 0; i < shown; i++)
                    AddAgendaRow(agenda, someday[i], i == 0 ? "Someday" : "", someday[i].title, _expanded ? 0 : more);
                if (_expanded) hidden += more;
            }
            Find<TextBlock>("DashboardLabel").Text = hidden == 0 ? "Open dashboard" : "+" + hidden + " more in dashboard";
            if (_bubbleOpen && !preparingMorph) UpdateBubblePosition();
        }

        private Brush DateInk(DateTime date, Brush normal)
        {
            return date == DateTime.MaxValue ? Muted : date < _calendarDay ? PastDate : date == _calendarDay ? TodayDate : normal;
        }

        // The date already states urgency here. Leave the low-priority slot empty
        // so task titles stay aligned without repeating decoration in every row.
        private void AddAgendaPriority(DockPanel row, CalendarFeed.Entry task, TextBlock date)
        {
            string urgency = PaperWear.Urgency(task, _calendarDay);
            date.ToolTip = urgency;
            AutomationProperties.SetHelpText(date, urgency);
            var pin = PaperWear.Priority(task, 15);
            pin.Margin = new Thickness(0, 0, 7, 0);
            if (task.priority == "low") pin.Visibility = Visibility.Hidden;
            row.Children.Add(pin);
        }

        private void AddAgendaRow(StackPanel agenda, CalendarFeed.Entry task, string caption, string value, int more)
        {
            var row = new DockPanel { Height = 26 };
            if (more > 0)
            {
                var count = Label("+" + more + " more", 13, Muted, false);
                DockPanel.SetDock(count, Dock.Right);
                row.Children.Add(count);
            }
            var label = Label(caption, 14, DateInk(task.Date, Muted), false);
            label.Width = AgendaLabelWidth;
            label.TextAlignment = TextAlignment.Left;
            row.Children.Add(label);
            AddAgendaPriority(row, task, label);
            var line = Label(value, 14, Muted, false);
            AutomationProperties.SetHelpText(line, PaperWear.PriorityName(task) + " priority");
            row.ToolTip = value + " \u00b7 " + PaperWear.PriorityName(task) + " priority";
            line.TextAlignment = TextAlignment.Left;
            line.TextTrimming = TextTrimming.CharacterEllipsis;
            line.Margin = new Thickness(0, 0, 12, 0);
            row.Children.Add(line);
            agenda.Children.Add(row);
        }
    }
}
