using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MurmurBuddy
{
    public sealed partial class BuddyController
    {
        private sealed class PlayingCard
        {
            internal CalendarFeed.Entry Task;
            internal Button Button;
            internal Image Back;
            internal readonly TranslateTransform Shadow = new TranslateTransform();
            internal readonly MatrixTransform Pose = new MatrixTransform();
            internal double Position, Lift;
            internal int Depth;
        }

        private readonly List<PlayingCard> _hand = new List<PlayingCard>();
        private readonly Stopwatch _dealClock = new Stopwatch(), _flipClock = new Stopwatch();
        private bool _cardsOpen, _cardRendering, _faceUp;
        private double _lastCardFrame, _calendarScroll, _faceWidth, _dealProgress;
        private PlayingCard _chosen;
        private ScrollViewer _cardTitleScroll;
        private Canvas _table;
        private Button _pickButton, _cardsBack, _again, _startCard;
        private StackPanel _actions;
        private TextBlock _hint;

        private void InitializeCards()
        {
            _table = Find<Canvas>("CardTable");
            _pickButton = Find<Button>("PickACardButton");
            _cardsBack = Find<Button>("BackFromCards");
            _again = Find<Button>("PickAgain");
            _startCard = Find<Button>("StartCard");
            _actions = Find<StackPanel>("CardActions");
            _hint = Find<TextBlock>("CardHint");
            _pickButton.Click += delegate
            {
                if (_morphing || !_bubbleOpen || _cardsOpen) return;
                _hoverTimer.Stop();
                _hoverDay = null;
                _calendarScroll = _detailDay.HasValue ? _weekScroll : Find<ScrollViewer>("CheckInScroll").VerticalOffset;
                _cardsOpen = true;
                Find<Image>("EmptyBuddy").Source = CardArt.Mascot;
                Find<DockPanel>("CalendarPage").Visibility = Visibility.Collapsed;
                Find<Viewbox>("GamePage").Visibility = Visibility.Visible;
                // The backdrop is static while the fan moves; don't re-run its effects per card.
                _sky.CacheMode = new BitmapCache();
                UpdateBubblePosition();
                DealCards();
            };
            _cardsBack.Click += delegate { CloseCards(true); };
            _again.Click += delegate { if (_cardsOpen && _faceUp) DealCards(); };
            _startCard.Click += delegate
            {
                if (!_cardsOpen || !_faceUp || _chosen == null) return;
                AcceptTask(_chosen.Task);
                HideBubble(true);
            };
        }

        private void CloseCards(bool returnToWeek)
        {
            if (!_cardsOpen) return;
            _cardsOpen = false;
            StopCardFrames();
            _sky.CacheMode = null;
            _table.Children.Clear();
            _hand.Clear();
            _chosen = null;
            _cardTitleScroll = null;
            Find<Viewbox>("GamePage").Visibility = Visibility.Collapsed;
            Find<DockPanel>("CalendarPage").Visibility = Visibility.Visible;
            if (!returnToWeek) return;
            SetDatePage(null);
            RenderWeek();
            _pickButton.Focus();
            Find<ScrollViewer>("CheckInScroll").ScrollToVerticalOffset(_calendarScroll);
        }

        private Button[] GameButtons()
        {
            var buttons = new List<Button> { _cardsBack, _cardThemeToggle };
            if (_chosen == null) buttons.AddRange(_hand.Select(c => c.Button));
            else if (_faceUp) { buttons.Add(_again); buttons.Add(_startCard); }
            return buttons.ToArray();
        }

        // Time factors in hundredths, indexed by local days until due (0 through 14).
        private static readonly int[] DueWeights = {
            200, 175, 150, 125, 100, 100, 80, 80, 55, 55, 55, 40, 40, 40, 40
        };

        internal static List<CalendarFeed.Entry> DrawHand(IEnumerable<CalendarFeed.Entry> tasks, DateTime today, Random random)
        {
            var pool = new List<KeyValuePair<CalendarFeed.Entry, int>>();
            int total = 0;
            foreach (var task in tasks)
            {
                int days = Math.Max(0, (task.Date - today).Days);
                if (task.Date != DateTime.MaxValue && days >= DueWeights.Length) continue;
                int urgency = task.Date == DateTime.MaxValue ? 25 : DueWeights[days];
                int importance = task.priority == "high" ? 3 : task.priority == "low" ? 1 : 2;
                int weight = urgency * importance;
                pool.Add(new KeyValuePair<CalendarFeed.Entry, int>(task, weight));
                total += weight;
            }

            var hand = new List<CalendarFeed.Entry>(3);
            while (hand.Count < 3 && pool.Count > 0)
            {
                int ticket = random.Next(total);
                int index = 0;
                while (ticket >= pool[index].Value)
                {
                    ticket -= pool[index].Value;
                    index++;
                }
                var selected = pool[index];
                total -= selected.Value;
                pool.RemoveAt(index);
                // Randomize seats too: the left card shouldn't always be the first weighted draw.
                hand.Insert(random.Next(hand.Count + 1), selected.Key);
            }
            return hand;
        }

        private void DealCards()
        {
            _table.Children.Clear();
            _hand.Clear();
            _chosen = null;
            _cardTitleScroll = null;
            _faceUp = false;
            _actions.Visibility = Visibility.Collapsed;
            _hint.Opacity = 1;
            // Refreshes replace _tasks. Keep the selected entries, not indices into the live feed.
            RefreshCalendar(false, true);
            var hand = DrawHand(_tasks, _calendarDay, _random);
            int count = hand.Count;
            Find<StackPanel>("ClearDeck").Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _hint.Text = count == 0 ? "" : count == 1 ? "Turn over your card." : "Choose a card to find your next task.";
            for (int i = 0; i < count; i++)
            {
                var card = new PlayingCard { Task = hand[i], Position = i - (count - 1) / 2.0 };
                card.Depth = 3 - (int)Math.Abs(2 * card.Position);
                card.Back = new Image { Source = CardArt.Back, Width = 112, Height = 164 };
                RenderOptions.SetBitmapScalingMode(card.Back, BitmapScalingMode.NearestNeighbor);
                var layers = new Grid { Background = Brushes.Transparent };
                // Keep the original bottom edge hittable as the card rises under a stationary mouse.
                layers.Children.Add(new Border { Background = Brushes.Transparent, Margin = new Thickness(0,0,0,-15) });
                layers.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(88,28,15,48)),
                    CornerRadius = new CornerRadius(8), RenderTransform = card.Shadow, IsHitTestVisible = false });
                layers.Children.Add(card.Back);
                var button = card.Button = new Button { Content = layers, Style = (Style)_bubbleRoot.FindResource("PlayingCard"),
                    RenderTransform = card.Pose, Opacity = 0 };
                Canvas.SetLeft(button,255); Canvas.SetTop(button,115);
                AutomationProperties.SetAutomationId(button,"Card-" + (i+1));
                AutomationProperties.SetName(button,"Face-down card " + (i+1));
                button.MouseEnter += CardHover;
                button.MouseLeave += CardHover;
                button.IsKeyboardFocusedChanged += delegate { CardHover(button,null); };
                button.Click += delegate
                {
                    if (!_cardsOpen || _chosen != null || !_hand.Contains(card)) return;
                    _chosen = card;
                    Panel.SetZIndex(button,20);
                    _flipClock.Restart();
                    RequestCardFrames();
                };
                _table.Children.Add(button);
                _hand.Add(card);
            }
            _bubbleRoot.Focus();
            if (count == 0) { _cardsBack.Focus(); StopCardFrames(); return; }
            _dealProgress = 0;
            _lastCardFrame = 0;
            _dealClock.Restart();
            RequestCardFrames();
        }

        private void CardHover(object sender, EventArgs args)
        {
            if (_cardsOpen && _chosen == null) RequestCardFrames();
        }

        private void RequestCardFrames()
        {
            if (_cardRendering) return;
            _cardRendering = true;
            _lastCardFrame = _dealClock.Elapsed.TotalMilliseconds;
            CompositionTarget.Rendering += OnCardFrame;
        }

        private void StopCardFrames()
        {
            _cardRendering = false;
            CompositionTarget.Rendering -= OnCardFrame;
        }

        private void OnCardFrame(object sender, EventArgs args)
        {
            double now = _dealClock.Elapsed.TotalMilliseconds;
            double elapsed = Math.Max(0, now - _lastCardFrame);
            // A slow window resize on entry must not skip the entire first half of the deal.
            _dealProgress += Math.Min(40,elapsed);
            double step = elapsed / 145;
            _lastCardFrame = now;
            double flip = _chosen == null ? 0 : Math.Min(1, _flipClock.Elapsed.TotalMilliseconds / 410);
            bool active = _chosen != null && flip < 1;
            if (flip >= .5 && !_faceUp) RevealCard();
            for (int i = 0; i < _hand.Count; i++)
            {
                var card = _hand[i];
                bool hot = _chosen == null && (_table.IsKeyboardFocusWithin ? card.Button.IsKeyboardFocused : card.Button.IsMouseOver);
                if (_chosen == null)
                {
                    card.Lift = LimitValue(card.Lift + (hot ? step : -step),0,1);
                    active |= card.Lift != (hot ? 1 : 0);
                    card.Back.Source = hot ? CardArt.Raised : CardArt.Back;
                    Panel.SetZIndex(card.Button, hot ? 10 : card.Depth);
                }
                double deal = Smooth((_dealProgress - i * 30) / 255);
                active |= deal < 1;
                double lift = Smooth(card.Lift);
                card.Shadow.Y = 3 + lift * 5;
                double pos = card.Position;
                double x = pos * 103 * deal, y = (1 - deal) * 22 + pos * pos * 9 - lift * 13;
                double angle = pos * 13 * deal;
                double scale = .82 + .18 * deal + lift * .025;
                double sx = 1, opacity = Smooth(deal * 2);
                bool front = card == _chosen && _faceUp;
                if (card == _chosen)
                {
                    double move = Smooth(flip / .74);
                    x *= 1 - move; y *= 1 - move; angle *= 1 - move;
                    sx = Math.Abs(Math.Cos(Math.PI * Smooth(flip)));
                    scale = front ? .82 + .18 * Smooth((flip-.5)/.32) + .034 * Math.Sin(Math.PI * (flip-.5)*2) : scale + .08 * move;
                }
                else if (_chosen != null)
                {
                    double away = Smooth(flip / .82);
                    scale *= 1 - .14 * away;
                    opacity *= 1 - .76 * away;
                    y += 7 * away;
                }
                var matrix = Matrix.Identity;
                matrix.Translate(front ? -_faceWidth / 2 : -56, front ? -109 : -82);
                matrix.Scale(Math.Max(.001,sx) * scale,scale);
                matrix.Rotate(angle);
                matrix.Translate(x,y);
                card.Pose.Matrix = matrix;
                card.Button.Opacity = opacity;
            }
            if (_chosen != null)
            {
                _hint.Opacity = 1 - Smooth(flip * 3);
                if (_faceUp) _actions.Opacity = Smooth((flip - .62) / .38);
                if (flip >= 1 && !_actions.IsKeyboardFocusWithin && !_cardsBack.IsKeyboardFocused) _again.Focus();
            }
            if (!active) StopCardFrames();
        }

        private void RevealCard()
        {
            _faceUp = true;
            var task = _chosen.Task;
            bool longTitle = task.title.Length > 50;
            _faceWidth = longTitle ? 336 : 248;
            var face = new Grid { Width = _faceWidth, Height = 218 };
            face.Children.Add(new Image { Source = CardArt.Face, Stretch = Stretch.Fill });
            var mascot = new Image { Source = CardArt.Mascot, Width = 39, Height = 36,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0,19,0,0) };
            RenderOptions.SetBitmapScalingMode(mascot,BitmapScalingMode.NearestNeighbor);
            face.Children.Add(mascot);
            var title = Label(task.title, longTitle ? 15 : 17, new SolidColorBrush(Color.FromRgb(47,33,71)), true);
            title.TextWrapping = TextWrapping.Wrap;
            title.Measure(new Size(_faceWidth - 46,double.PositiveInfinity));
            bool tall = title.DesiredSize.Height > 80;
            if (tall) mascot.Visibility = Visibility.Collapsed;
            _cardTitleScroll = new ScrollViewer { Content = title, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Margin = new Thickness(22,tall ? 32 : 59,22,78),
                VerticalContentAlignment = VerticalAlignment.Center };
            _cardTitleScroll.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] =
                Find<ScrollViewer>("CheckInScroll").Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)];
            face.Children.Add(_cardTitleScroll);
            face.Children.Add(new Border { Height = 1, Width = 136, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0,0,0,72), Background = new SolidColorBrush(Color.FromRgb(224,190,135)) });
            string due = task.Date == DateTime.MaxValue ? "No date" : task.Date.ToString("ddd, MMM d",CultureInfo.InvariantCulture);
            string priority = PaperWear.PriorityName(task);
            string category = task.category == "task" ? "Academic / Work" : task.category == "request" ? "Request" : "Uncertain";
            var ink = new SolidColorBrush(Color.FromRgb(105,65,94));
            var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0,0,0,25) };
            var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var dateInk = task.Date < _calendarDay ? new SolidColorBrush(Color.FromRgb(149,58,68)) :
                task.Date == _calendarDay ? new SolidColorBrush(Color.FromRgb(131,75,25)) : ink;
            line.Children.Add(Label(due, 13, dateInk, true));
            line.Children.Add(Label("  \u00b7  " + priority + " priority", 13, ink, true));
            meta.Children.Add(line);
            meta.Children.Add(Label(category, 13, ink, true));
            face.Children.Add(meta);
            _chosen.Button.Content = PaperWear.Wrap(face, task, _calendarDay, 36);
            _chosen.Button.Cursor = Cursors.Arrow;
            AutomationProperties.SetName(_chosen.Button, task.title + ", " + due + ", " + priority + " priority, " + category);
            foreach (var card in _hand)
                if (card != _chosen) card.Button.IsEnabled = false;
            _actions.Visibility = Visibility.Visible;
        }
    }
}
