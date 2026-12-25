using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MurmurBuddy
{
    public sealed partial class BuddyController
    {
        private DateTime? _detailDay;
        private double _weekScroll;
        private readonly List<Button> _acceptButtons = new List<Button>();

        private Button DateButton(DateTime date, Border block)
        {
            block.Margin = new Thickness(0);
            var button = new Button { Content = block, Tag = date,
                Style = (Style)_bubbleRoot.FindResource("DayButton") };
            AutomationProperties.SetName(button, "Open " + date.ToString("ddd, MMM d", CultureInfo.InvariantCulture));
            AutomationProperties.SetAutomationId(button, "Day-" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            // Clicking an exposed sheet must not scroll its date out from under
            // the pointer before Click. Tab navigation still brings it into view.
            button.RequestBringIntoView += delegate(object sender, RequestBringIntoViewEventArgs e)
            {
                if (button.IsMouseOver && System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed)
                    e.Handled = true;
            };
            button.Click += delegate
            {
                if (!_bubbleOpen || !_expanded || _morphing || _detailDay.HasValue) return;
                _hoverTimer.Stop();
                _weekScroll = Find<ScrollViewer>("CheckInScroll").VerticalOffset;
                SetDatePage(date);
                RenderDate();
                Find<ScrollViewer>("CheckInScroll").ScrollToTop();
                Find<Button>("BackToWeek").Focus();
                FadePage();
            };
            return button;
        }

        private void SetDatePage(DateTime? date)
        {
            _detailDay = date;
            var visibility = date.HasValue ? Visibility.Visible : Visibility.Collapsed;
            Find<Grid>("DateHeader").Visibility = visibility;
            Find<StackPanel>("DateTasks").Visibility = visibility;
            Find<StackPanel>("WeekPage").Visibility = date.HasValue ? Visibility.Collapsed : Visibility.Visible;
            if (!date.HasValue)
            {
                _acceptButtons.Clear();
                Find<StackPanel>("DateTasks").Children.Clear();
            }
        }

        private void FadePage()
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            Find<DockPanel>("CalendarPage").BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(145)) { FillBehavior = FillBehavior.Stop });
        }

        private void BackToWeek()
        {
            if (!_detailDay.HasValue) return;
            DateTime date = _detailDay.Value;
            SetDatePage(null);
            RenderWeek();
            var selected = Find<UniformGrid>("Week").Children.OfType<Button>().FirstOrDefault(b => date.Equals(b.Tag));
            (selected ?? Find<Button>("WeekTitle")).Focus();
            // Keyboard focus posts a BringIntoView. Restore the previous week
            // position after it, including when the bottom sheet was clicked.
            var scroll = Find<ScrollViewer>("CheckInScroll");
            var week = _weekOffset;
            scroll.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(delegate
            {
                if (_bubbleOpen && _expanded && !_detailDay.HasValue && _weekOffset == week && !_cardsOpen)
                    scroll.ScrollToVerticalOffset(_weekScroll);
            }));
            FadePage();
        }

        private Button[] CalendarButtons()
        {
            var buttons = new List<Button>();
            if (_detailDay.HasValue)
            {
                buttons.Add(Find<Button>("BackToWeek"));
                buttons.AddRange(_acceptButtons);
            }
            else
            {
                buttons.Add(Find<Button>("PrevWeek"));
                buttons.Add(Find<Button>("WeekTitle"));
                buttons.Add(Find<Button>("NextWeek"));
                if (_queue.Count > 0) buttons.Add(_cancelCurrent);
                if (!_morphing) buttons.AddRange(Find<UniformGrid>("Week").Children.OfType<Button>());
            }
            buttons.AddRange(new[] { _dashboardButton, Find<Button>("PickACardButton"), _remindButton, _recordButton, _discardButton, _themeToggle, _exitButton });
            return buttons.ToArray();
        }

        private static TextBlock Paragraph(string text, int size, Brush color, bool bold, int gap)
        {
            var line = Label(text, size, color, bold);
            line.TextAlignment = TextAlignment.Left;
            line.TextWrapping = TextWrapping.Wrap;
            line.Margin = new Thickness(0, gap, 0, 0);
            return line;
        }

        private FrameworkElement DateAction(CalendarFeed.Entry task, int row)
        {
            int position = QueuePosition(task);
            if (position >= 0)
            {
                string state = position == 0 ? "Doing now" : "Queued \u00b7 " + position;
                var status = Label(state, 14, position == 0 ? TodayDate : Lavender, true);
                AutomationProperties.SetAutomationId(status, "TaskStatus-" + row);
                AutomationProperties.SetName(status, state + ": " + task.title);
                var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                if (position == 0)
                    line.Children.Add(new System.Windows.Shapes.Path {
                        Data = Geometry.Parse("M7,0h2v4h2v2h2v1h3v2h-3v1h-2v2H9v4H7v-4H5v-2H3V9H0V7h3V6h2V4h2Z"),
                        Fill = TodayDate, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
                    });
                line.Children.Add(status);
                return new Border { Child = line, Width = 122, Height = 44 };
            }

            var button = new Button { Content = "+  Accept task", Width = 122, Tag = row,
                Style = (Style)_bubbleRoot.FindResource("QueueAction") };
            AutomationProperties.SetAutomationId(button, "AcceptTask-" + row);
            AutomationProperties.SetName(button, "Accept task: " + task.title);
            button.ToolTip = _queue.Count == 0 ? "Start this task" : "Add to the end of the queue";
            button.Click += delegate
            {
                if (!_bubbleOpen || _cardsOpen || _morphing || _detailDay != task.Date || !_acceptButtons.Contains(button)) return;
                bool focused = button.IsKeyboardFocused;
                AcceptTask(task);
                RenderDate(); // Also updates any duplicate feed rows with the same identity.
                if (focused)
                {
                    var next = _acceptButtons.FirstOrDefault(b => (int)b.Tag > row);
                    (next ?? Find<Button>("BackToWeek")).Focus();
                }
            };
            _acceptButtons.Add(button);
            return button;
        }

        private void RenderDate()
        {
            var date = _detailDay.Value;
            var tasks = _tasks.Where(t => t.Date == date).ToList();
            Find<TextBlock>("DateTitle").Text = date.ToString("dddd, MMMM d", CultureInfo.InvariantCulture);
            Find<TextBlock>("DateTitle").Foreground = tasks.Count == 0 ? Cream : DateInk(date, Cream);
            Find<TextBlock>("DateCount").Text = tasks.Count + (tasks.Count == 1 ? " task" : " tasks");
            Find<TextBlock>("DashboardLabel").Text = "Open dashboard";
            Find<Border>("WeekFooter").Padding = new Thickness(27, 4, 27, 0);
            var list = Find<StackPanel>("DateTasks");
            _acceptButtons.Clear();
            list.Children.Clear();
            if (tasks.Count == 0)
            {
                var empty = Label("A clear sky on this day", 16, Muted, false);
                empty.Margin = new Thickness(0, 55, 0, 55);
                list.Children.Add(empty);
            }
            foreach (var task in tasks)
            {
                var row = new DockPanel();
                var meta = new StackPanel { Width = 146, Margin = new Thickness(0, 2, 0, 0) };
                string category = task.category == "task" ? "Academic / Work" : task.category == "request" ? "Request" : "Uncertain";
                meta.Children.Add(Paragraph(category, 13, Lavender, true, 0));
                var priority = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
                priority.Children.Add(PaperWear.Priority(task, 16));
                priority.Children.Add(Label(" " + PaperWear.PriorityName(task) + " priority", 13, Muted, false));
                meta.Children.Add(priority);
                row.Children.Add(meta);
                var action = DateAction(task, list.Children.Count + 1);
                DockPanel.SetDock(action, Dock.Right);
                row.Children.Add(action);
                var due = new Border { Child = Label(PaperWear.Urgency(task, _calendarDay), 13, DateInk(date, Lavender), false),
                    Background = TileFill, CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 4, 9, 4),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 28, 0) };
                DockPanel.SetDock(due, Dock.Right);
                row.Children.Add(due);
                var body = new StackPanel();
                body.Children.Add(Paragraph(task.title, 16, Cream, true, 0));
                if (task.details.Length > 0) body.Children.Add(Paragraph(task.details, 14, Cream, false, 5));
                if (task.requester.Length > 0) body.Children.Add(Paragraph("Requested by " + task.requester, 13, Muted, false, 6));
                row.Children.Add(body);
                var paper = new Border { Child = row, Background = date < _calendarDay ? WornDay : date == _calendarDay ? TodayDay : DayFill,
                    CornerRadius = new CornerRadius(11, 11, 0, 11),
                    Padding = new Thickness(17, 9, 29, 9), Margin = new Thickness(0, 0, 4, 6),
                    ToolTip = PaperWear.Urgency(task, _calendarDay) };
                list.Children.Add(PaperWear.Wrap(paper, task, _calendarDay, 24));
            }
            UpdateBubblePosition();
        }
    }
}
