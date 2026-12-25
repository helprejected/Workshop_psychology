using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MurmurBuddy
{
    public sealed partial class BuddyController
    {
        private const double CompactWidth = 698, ExpandedWidth = 1120;
        private const double CompactRim = 28, ExpandedRim = 40;
        private const int ShadowBleed = 20, TailSpace = 28;
        private const int GutterX = 2 * ShadowBleed, GutterY = GutterX + TailSpace;
        private static readonly Thickness Roomy = new Thickness(99, 69, 99, 69);
        private Thickness _defaultPadding, _compactPadding, _expandedPadding;
        private Grid _cloud, _cardFrame;
        private Canvas _thought, _stage, _sky, _stars;
        private Image _previousCard, _bloom;
        private readonly MatrixTransform _liveTransform = new MatrixTransform();
        private readonly MatrixTransform _previousTransform = new MatrixTransform();
        private readonly ScaleTransform _tailDirection = new ScaleTransform();
        private Size _compactSize, _expandedSize;
        private DateTime? _departingDate;
        private double _departingScroll;
        private bool _morphing, _liveExpanded, _followPointer, _refreshAfterMorph;
        private double _amount, _segmentStart, _duration;
        private readonly Stopwatch _morphClock = new Stopwatch();

        private void InitializePopupLayout()
        {
            _cloud = Find<Grid>("Cloud");
            _stage = Find<Canvas>("PopupStage");
            _sky = Find<Canvas>("Sky");
            _stars = Find<Canvas>("CloudStars");
            _bloom = Find<Image>("Bloom");
            _cardFrame = Find<Grid>("CardFrame");
            _defaultPadding = _compactPadding = _cardFrame.Margin;
            _sky.Loaded += delegate
            {
                // One silhouette including its own halo, never two translucent edges.
                if (_bloom.Source == null && !_morphing) _bloom.Source = Snapshot(_sky, ShadowBleed);
            };
            _thought = Find<Canvas>("Thought");
            _previousCard = Find<Image>("PreviousCard");
            InitializePopupTheme();
            _bubbleCard.RenderTransform = _liveTransform;
            _previousCard.RenderTransform = _previousTransform;
            _thought.RenderTransform = _tailDirection;
            _bubbleCard.SizeChanged += delegate
            {
                if (_bubbleOpen && !_morphing) UpdateBubblePosition();
            };
        }

        private double StageWidth(Rect work)
        {
            return Math.Min(work.Width, ExpandedWidth + (_queue.Count > 0 ? 2 * ExpandedRim : 0));
        }

        private double StageHeight(Rect work)
        {
            double spriteTop = _window.Top + TrailHeight;
            double available = Math.Max(spriteTop - work.Top, work.Bottom - spriteTop - SpriteSize) - AnchorGap;
            // WPF limits a Popup to 75% of the monitor area.
            return Math.Max(190, Math.Min(available, work.Height * 0.74 * work.Width / StageWidth(work)));
        }

        private Size MeasurePopup(Rect work)
        {
            bool banner = !_cardsOpen && !_detailDay.HasValue && _queue.Count > 0;
            // Widen the sky, never steal the extra rim from the calendar on small screens.
            double width = Math.Min(work.Width, _expanded ? ExpandedWidth : CompactWidth);
            double rim = banner ? Math.Min((work.Width - width) / 2, _expanded ? ExpandedRim : CompactRim) : 0;
            width += 2 * rim;
            if (!_expanded) _compactPadding = banner ? new Thickness(_defaultPadding.Left + rim, 51, _defaultPadding.Right + rim, 62) : _defaultPadding;
            var padding = _expanded ? Roomy : _compactPadding;
            double limit = StageHeight(work);
            if (_expanded && !_cardsOpen && (_detailDay.HasValue || banner))
                padding = new Thickness(Roomy.Left + rim, banner ? 52 : 62, Roomy.Right + rim, 62);
            if (_expanded)
            {
                // Match the compact body, not its fixed shadow and thought-tail gutters.
                double growth = (width - GutterX) / (_compactSize.Width - GutterX);
                limit = Math.Min(limit, GutterY + (_compactSize.Height - GutterY) * growth);
            }
            double insetY = padding.Top + padding.Bottom + GutterY;
            _bubbleCard.Width = Math.Max(1, width - padding.Left - padding.Right - GutterX);
            // Let a busy week borrow a few DIPs below the footer before it needs a scrollbar.
            double reserve = _expanded && !_cardsOpen && !banner ? 18 : 0;
            _bubbleCard.MaxHeight = Math.Max(1, limit - insetY + reserve);
            _bubbleCard.Child.InvalidateMeasure();
            _bubbleCard.InvalidateMeasure();
            _bubbleCard.Measure(new Size(_bubbleCard.Width, _bubbleCard.MaxHeight));
            double height = _bubbleCard.DesiredSize.Height + insetY;
            if (_expanded)
            {
                // Center shorter weeks. Long weeks use the existing scroll viewer.
                double extra = limit - height;
                double above = Math.Max(0, extra / 2);
                padding.Top += above;
                padding.Bottom += extra - above;
                _expandedPadding = padding;
                height = limit;
            }
            _cardFrame.Margin = padding;
            return new Size(width, height);
        }

        // One geometry path for drag, refresh, voice and animation. Only measure at rest
        // or when preparing an endpoint; intermediate layout must not reflow the week.
        private void UpdateBubblePosition()
        {
            Rect work = SystemParameters.WorkArea;
            Size frame;
            if (_morphing)
            {
                frame = new Size(_compactSize.Width + (_expandedSize.Width - _compactSize.Width) * _amount,
                    _compactSize.Height + (_expandedSize.Height - _compactSize.Height) * _amount);
            }
            else frame = MeasurePopup(work);

            double spriteTop = _window.Top + TrailHeight;
            bool up = spriteTop - work.Top >= work.Bottom - spriteTop - SpriteSize;
            double center = _window.Left + SpriteSize / 2.0;
            double left = LimitValue(center - frame.Width / 2.0, work.Left, work.Right - frame.Width);
            // Keep the transparent HWND still. Move and resize the actual hit-testable
            // popup inside it atomically, including the tail, on each composition frame.
            _stage.Width = StageWidth(work);
            _stage.Height = StageHeight(work);
            double stageLeft = LimitValue(center - _stage.Width / 2.0, work.Left, work.Right - _stage.Width);
            _bubblePopup.HorizontalOffset = stageLeft - _window.Left;
            _bubblePopup.VerticalOffset = up ? TrailHeight - AnchorGap - _stage.Height : TrailHeight + SpriteSize + AnchorGap;
            Canvas.SetLeft(_bubbleRoot, left - stageLeft);
            Canvas.SetTop(_bubbleRoot, up ? _stage.Height - frame.Height : 0);
            _bubbleRoot.Width = frame.Width;
            _bubbleRoot.Height = frame.Height;
            _cloud.Margin = new Thickness(ShadowBleed, ShadowBleed + (up ? 0 : TailSpace),
                ShadowBleed, ShadowBleed + (up ? TailSpace : 0));
            double starTravel = _queue.Count > 0 && !_detailDay.HasValue && !_cardsOpen ? 10 : 20;
            _stars.Margin = new Thickness(0, 15 + starTravel * (_morphing ? _amount : _expanded ? 1 : 0), 0, 0);
            bool right = center - work.Left >= _stage.Width / 2.0;
            double tailLeft = LimitValue(center - left - (right ? 36 : 6), 74, frame.Width - 116);
            if (_morphing)
            {
                if (_bloom.Source != null)
                {
                    double dx = ShadowBleed * (frame.Width - GutterX) / (_bloom.Source.Width - 2 * ShadowBleed);
                    double dy = ShadowBleed * (frame.Height - GutterY) / (_bloom.Source.Height - 2 * ShadowBleed);
                    _bloom.Margin = new Thickness(-dx, -dy, -dx, -dy);
                }
                // The center of the first thought bubble is fixed in screen space.
                // Project each card's actual resting position about that same point.
                double pivot = tailLeft + (right ? 12.5 : _thought.Width - 12.5) - ShadowBleed;
                double compactLeft = LimitValue(center - _compactSize.Width / 2, work.Left, work.Right - _compactSize.Width);
                double expandedLeft = LimitValue(center - _expandedSize.Width / 2, work.Left, work.Right - _expandedSize.Width);
                BloomLayer(false, frame, pivot, compactLeft - left, up);
                BloomLayer(true, frame, pivot, expandedLeft - left, up);
            }
            _thought.VerticalAlignment = up ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            _thought.Margin = new Thickness(tailLeft, 6, 0, 6);
            _tailDirection.ScaleX = right ? 1 : -1;
            _tailDirection.ScaleY = up ? 1 : -1;
        }

        // Both cards follow the sky's scale. Use one factor per card even when a
        // short work area forces the outer cloud to stop growing vertically.
        private void BloomLayer(bool large, Size frame, double pivot, double offset, bool up)
        {
            var size = large ? _expandedSize : _compactSize;
            var padding = large ? _expandedPadding : _compactPadding;
            double scale = Math.Min((frame.Width - GutterX) / (size.Width - GutterX),
                (frame.Height - GutterY) / (size.Height - GutterY));
            double x = pivot + scale * (offset + padding.Left - pivot);
            double y = (up ? frame.Height - GutterY - scale * (size.Height - GutterY) : 0) + scale * padding.Top;
            // Keep the arrows inside the scallops when only one endpoint hits a screen edge.
            double width = scale * (size.Width - GutterX - padding.Left - padding.Right);
            x = LimitValue(x, 48, frame.Width - GutterX - width - 48);
            bool live = large == _liveExpanded;
            var transform = live ? _liveTransform : _previousTransform;
            transform.Matrix = new Matrix(scale, 0, 0, scale,
                x - _cardFrame.Margin.Left, y - _cardFrame.Margin.Top);
            double mix = Smooth((_amount - 0.34) / 0.40);
            double opacity = large ? mix * mix : (1 - mix) * (1 - mix);
            if (live) _bubbleCard.Opacity = opacity;
            else _previousCard.Opacity = opacity;
        }

        private static double Smooth(double x)
        {
            x = LimitValue(x, 0, 1);
            return x * x * (3 - 2 * x);
        }

        private static BitmapSource Snapshot(FrameworkElement visual, int bleed)
        {
            var source = PresentationSource.FromVisual(visual);
            if (source == null || visual.ActualWidth < 1 || visual.ActualHeight < 1) return null;
            var scale = source.CompositionTarget.TransformToDevice;
            var bounds = new Rect(visual.RenderSize);
            bounds.Inflate(bleed, bleed);
            var image = new RenderTargetBitmap((int)Math.Ceiling(bounds.Width * scale.M11),
                (int)Math.Ceiling(bounds.Height * scale.M22), 96 * scale.M11, 96 * scale.M22, PixelFormats.Pbgra32);
            var copy = new DrawingVisual();
            using (var dc = copy.RenderOpen())
                dc.DrawRectangle(new VisualBrush(visual) { ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = bounds, AutoLayoutContent = false }, null, new Rect(bounds.Size));
            image.Render(copy);
            image.Freeze();
            return image;
        }

        private void SetExpanded(bool expanded, bool followPointer = false)
        {
            if (!_bubbleOpen || _expanded == expanded) return;
            _hoverTimer.Stop();
            _hoverDay = null;
            _followPointer = followPointer || (expanded && _bubbleRoot.IsMouseOver);
            _expanded = expanded;
            if (!_morphing)
            {
                _morphing = true;
                _liveExpanded = expanded;
                var previous = new Size(_bubbleRoot.Width, _bubbleRoot.Height);
                // The incoming card remains live and hit-testable as it fades in.
                _previousCard.Source = Snapshot(_bubbleCard, 0);
                _previousCard.Width = _bubbleCard.ActualWidth;
                _previousCard.Height = _bubbleCard.ActualHeight;
                _previousCard.Visibility = Visibility.Visible;
                if (_bloom.Source == null) _bloom.Source = Snapshot(_sky, ShadowBleed);
                if (_bloom.Source != null)
                {
                    _sky.Visibility = Visibility.Hidden;
                    _bloom.Visibility = Visibility.Visible;
                }
                if (_detailDay.HasValue)
                {
                    _departingDate = _detailDay;
                    _departingScroll = Find<ScrollViewer>("CheckInScroll").VerticalOffset;
                    SetDatePage(null);
                    Find<ScrollViewer>("CheckInScroll").ScrollToTop();
                }
                RenderWeek(true);
                if (expanded) _compactSize = previous;
                else _expandedSize = previous;
                var target = MeasurePopup(SystemParameters.WorkArea);
                if (expanded) _expandedSize = target;
                else _compactSize = target;
                _amount = expanded ? 0 : 1;
                UpdateBubblePosition();
                CompositionTarget.Rendering += OnMorphFrame;
            }
            // A reversal reuses both layers and starts at the last displayed frame.
            _segmentStart = _amount;
            _duration = Math.Max(1, (expanded ? 300 : 260) * Math.Sqrt(expanded ? 1 - _amount : _amount));
            _morphClock.Restart();
        }

        private bool PointerInPopup()
        {
            var cursor = System.Windows.Forms.Cursor.Position;
            Point p = _bubbleRoot.PointFromScreen(new Point(cursor.X, cursor.Y));
            return new Rect(_bubbleRoot.RenderSize).Contains(p);
        }

        private void OnMorphFrame(object sender, EventArgs e)
        {
            if (!_morphing) return;
            if (_followPointer)
            {
                // A disappearing child is not a pointer exit. Use the live cloud frame.
                bool inside = PointerInPopup();
                if (inside != _expanded) SetExpanded(inside, true);
            }
            double t = Math.Min(1, _morphClock.Elapsed.TotalMilliseconds / _duration);
            _amount = _expanded ? 1 - (1 - _segmentStart) * (1 - t) * (1 - t) : _segmentStart * (1 - Smooth(t));
            UpdateBubblePosition();
            if (t < 1) return;
            bool rebuild = _expanded != _liveExpanded || _refreshAfterMorph;
            var restore = _expanded ? _departingDate : null;
            ResetMorph();
            if (restore.HasValue)
            {
                SetDatePage(restore);
                RenderDate();
                Find<ScrollViewer>("CheckInScroll").ScrollToVerticalOffset(_departingScroll);
            }
            else if (rebuild) RenderWeek();
            else UpdateBubblePosition();
            if (_expanded && _followPointer && !_bubbleRoot.IsMouseOver) _hoverTimer.Start();
        }

        private void ResetMorph()
        {
            _hoverTimer.Stop();
            _hoverDay = null;
            if (!_morphing) return;
            CompositionTarget.Rendering -= OnMorphFrame;
            _morphClock.Reset();
            _departingDate = null;
            _morphing = _refreshAfterMorph = false;
            _previousCard.Visibility = Visibility.Collapsed;
            _previousCard.Source = null;
            _bloom.Visibility = Visibility.Collapsed;
            _sky.Visibility = Visibility.Visible;
            _liveTransform.Matrix = Matrix.Identity;
            _bubbleCard.Opacity = 1;
        }
    }
}
