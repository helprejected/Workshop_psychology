using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace MurmurBuddy
{
    public sealed partial class BuddyController
    {
        // A single clock composes the pose. No queued animations on repeated input.
        private enum Mood { Idle, Listening, Thinking, Success, Error }
        private Mood _mood;
        private readonly Stopwatch _clock = new Stopwatch();
        private readonly DispatcherTimer _motion = new DispatcherTimer(DispatcherPriority.Render);
        private double _moodStart, _blinkAt = 3, _lastLeft;
        private double _hello = -10, _hop = -10;
        private int _hopSize, _pull;
        private enum Antic { None, Peek, Yawn, Skip, Wish, Sway }
        private const double AnticInterval = 9;
        private static readonly Antic[] IdleLoop = { Antic.Peek, Antic.Skip, Antic.Wish, Antic.Sway, Antic.Yawn };
        private Antic _antic;
        private int _loopIndex, _side;
        private double _nextAntic = AnticInterval, _anticStart;
        private bool _doubleBlink, _dragging, _near;
        private string _seenResult;
        private System.Windows.Controls.Image _sprite;
        private readonly System.Windows.Media.Imaging.WriteableBitmap _bitmap =
            new System.Windows.Media.Imaging.WriteableBitmap(32, 32, 96, 96, PixelFormats.Bgra32, null);
        private readonly uint[] _pixels = new uint[32 * 32], _previous = new uint[32 * 32];
        private int _top, _lean;
        private readonly System.Windows.Media.Imaging.WriteableBitmap _trailBitmap =
            new System.Windows.Media.Imaging.WriteableBitmap(32, 48, 96, 96, PixelFormats.Bgra32, null);
        private readonly uint[] _trail = new uint[32 * 48];
        private int _trailFrame = -1;

        // One texel = 4 DIP (six physical pixels at 150%). The empty cells also
        // define the click-through area; particles never enlarge the target.
        private static readonly string[] Berry = {
            "...........####...........",
            "..........#hhhh#..........",
            ".........#hwwllv#.........",
            "........#hwwllllv#........",
            "........#hwlllllv#........",
            ".......#hllwlllllv#.......",
            "....###hllllllllllv###....",
            ".###hhhllllllllllllvvv###.",
            "#hhwwllllllllllllllllvvvs#",
            "#hwlllllllllllllllllllvvs#",
            "#hllllllllllllllllllllvvs#",
            "#vllllllllllllllllllllvss#",
            ".#vllllllllllllllllllvss#.",
            "..#vllllllllllllllllvss#..",
            "...#vllllllllllllllvss#...",
            "....#vllllllllllllvss#....",
            "....#vllllllllllllvss#....",
            "....#vlllllllllllvvss#....",
            "...#hvllllllllllvvvsss#...",
            "...#hvvlllllvvvvvvvsss#...",
            "...#vvvllvvvssvvvvssvs#...",
            "...#svvvvsss##sssssvvs#...",
            "....#svsss##..##sssvs#....",
            ".....#####......#####....."
        };
        private const uint Ink = 0xff39255f, Shade = 0xff7550ce, Violet = 0xffa083f5,
            Lilac = 0xffc5abff, Light = 0xffeddcff, White = 0xfffffaff,
            Pink = 0xffff86b1, Peach = 0xffffc6d5, Gold = 0xffffd568, Amber = 0xffad5f37;

        private void StartMotion()
        {
            _sprite = (System.Windows.Controls.Image)_buddyButton.Template.FindName("Moonberry", _buddyButton);
            _sprite.Source = _bitmap;
            Find<System.Windows.Controls.Image>("Stardust").Source = _trailBitmap;
            _motion.Tick += OnMotion;
            _window.IsVisibleChanged += OnVisibility;
            OnMotion(null, EventArgs.Empty);
            if (_window.IsVisible) { _clock.Start(); _motion.Start(); }
        }

        private void OnVisibility(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_window.IsVisible && !_closing) { _clock.Start(); _motion.Start(); }
            else { _motion.Stop(); _clock.Stop(); }
        }

        private void StopMotion()
        {
            _motion.Stop();
            _clock.Stop();
            _motion.Tick -= OnMotion;
            _window.IsVisibleChanged -= OnVisibility;
        }

        private void BeginTug(double dx)
        {
            _dragging = true;
            _lastLeft = _window.Left;
            _pull = dx < 0 ? -1 : 1;
        }

        private void EndTug()
        {
            _dragging = false;
            Hop(_clock.Elapsed.TotalSeconds, 1);
        }

        private void Hop(double now, int size) { _hop = now; _hopSize = size; }

        private void Greet()
        {
            _hello = _clock.Elapsed.TotalSeconds;
            Hop(_hello, 2);
        }

        private void ReadMood(double now, bool recording, bool busy, string result, bool failed)
        {
            Mood next = recording ? Mood.Listening : busy ? Mood.Thinking : Mood.Idle;
            if (!recording && !busy && result != null)
            {
                // A discard isn't a successful analysis. Reopening the popup isn't a new result.
                if (!object.ReferenceEquals(result, _seenResult))
                    next = failed ? Mood.Error : _mood == Mood.Thinking ? Mood.Success : Mood.Idle;
                else if (now - _moodStart < 2.25) next = _mood;
            }
            _seenResult = result;
            if (next == _mood) return;
            _mood = next;
            _moodStart = now;
            if (next == Mood.Success) Hop(now, 2);
        }

        private void OnMotion(object sender, EventArgs e)
        {
            if (_closing) return;
            double now = _clock.Elapsed.TotalSeconds;
            ReadMood(now, _capture != null, _busy, _result, _failed);
            double center = SpriteSize / 2.0;
            Point cursor = new Point(center, center);
            if (!_dragging && PresentationSource.FromVisual(_sprite) != null)
            {
                var p = Forms.Cursor.Position;
                cursor = _sprite.PointFromScreen(new Point(p.X, p.Y));
            }
            Pose(now, _buddyButton.IsMouseOver || _buddyButton.IsKeyboardFocused,
                cursor.X - center, cursor.Y - center, _buddyButton.IsPressed);
            int ms = _dragging || now - _hop < .6 ? 40 : 50;
            if (_motion.Interval.TotalMilliseconds != ms) _motion.Interval = TimeSpan.FromMilliseconds(ms);
        }

        private int RowLeft(int row) { return 3 + (row < 8 ? _lean : row >= 16 ? -_lean : 0); }

        private bool InsideBerry(Point p)
        {
            int row = (int)Math.Floor(p.Y / 4) - _top;
            int col = (int)Math.Floor(p.X / 4) - RowLeft(row);
            return row >= 0 && row < Berry.Length && col >= 0 && col < Berry[row].Length && Berry[row][col] != '.';
        }

        private void Block(int x, int y, int width, int height, uint color)
        {
            for (int j = y; j < y + height; j++)
                for (int i = x; i < x + width; i++) _pixels[j * 32 + i] = color;
        }

        private void Spark(int x, int y, bool large)
        {
            if (large)
            {
                Block(x, y - 3, 1, 7, Amber);
                Block(x - 3, y, 7, 1, Amber);
                Block(x - 1, y - 1, 3, 3, Amber);
            }
            int r = large ? 2 : 1;
            Block(x - r, y, 2 * r + 1, 1, Gold);
            Block(x, y - r, 1, 2 * r + 1, Gold);
            Block(x, y, 1, 1, White);
        }

        private void DrawBerry(int shine)
        {
            for (int y = 0; y < Berry.Length; y++)
            {
                for (int x = 0; x < Berry[y].Length; x++)
                {
                    uint color;
                    switch (Berry[y][x])
                    {
                        case '#': color = Ink; break;
                        case 'w': color = White; break;
                        case 'h': color = Light; break;
                        case 'l': color = x + y == shine ? Light : Lilac; break;
                        case 'v': color = Violet; break;
                        case 's': color = Shade; break;
                        default: continue;
                    }
                    _pixels[(y + _top) * 32 + RowLeft(y) + x] = color;
                }
            }
        }

        private void DrawFace(int x, int y, bool blink, bool joy, bool oh, bool sad)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                int eye = x + (side < 0 ? -6 : 3);
                if (joy)
                {
                    Block(eye, y + 2, 3, 1, Ink);
                    Block(eye + 1, y + 1, 1, 1, Ink);
                    Block(eye + 1, y + 2, 1, 1, Lilac);
                }
                else if (blink || sad)
                {
                    Block(eye, y + 2, 3, 1, Ink);
                    if (sad) Block(eye + (side < 0 ? 2 : 0), y + 1, 1, 1, Ink);
                }
                else
                {
                    Block(eye, y, 3, 4, Ink);
                    Block(eye, y + 1, 1, 1, White);
                    Block(eye + 1, y + 3, 1, 1, Shade);
                }
            }
            if (joy)
            {
                Block(x - 2, y + 3, 4, 2, Ink);
                Block(x - 1, y + 5, 2, 1, Ink);
                Block(x - 1, y + 4, 2, 1, Pink);
            }
            else if (oh) Block(x - 1, y + 3, 2, 2, Ink);
            else
            {
                Block(x - 2, y + (sad ? 4 : 3), 1, 1, Ink);
                Block(x + 1, y + (sad ? 4 : 3), 1, 1, Ink);
                Block(x - 1, y + (sad ? 3 : 4), 2, 1, Ink);
            }
        }

        private void Listening(int frame)
        {
            // Decorative sound waves, not an input level meter.
            for (int side = -1; side <= 1; side += 2)
            {
                int edge = side == -1 ? 3 : 28;
                for (int ring = 0; ring < 2; ring++)
                {
                    int x = edge + side * (1 + ring * 2);
                    int y = 11 - ring * 2;
                    uint color = (frame / 4) % 2 == ring ? Shade : Violet;
                    Block(x, y, 1, 34 - 2 * y, color);
                    Block(x - side, y - 1, 1, 1, color);
                    Block(x - side, 34 - y, 1, 1, color);
                }
            }
            for (int i = 0; i < 5; i++)
            {
                int h = 3 - Math.Abs(i - 2) + (int)Math.Round(Math.Sin(frame * .85 + i));
                Block(11 + 2 * i, 23 - h, 1, h + 1, Ink);
                Block(11 + 2 * i, 23 - h, 1, 1, White);
            }
        }

        // Anchor starts to visible time, not frame arrival or scene length.
        // Skip blocked beats without consuming a scene or queuing a catch-up.
        private void ScheduleAntic(double now, bool free)
        {
            if (!free) _antic = Antic.None;
            if (now >= _nextAntic)
            {
                _anticStart = Math.Floor(now / AnticInterval) * AnticInterval;
                _nextAntic = _anticStart + AnticInterval;
                if (!free) return;
                _antic = IdleLoop[_loopIndex];
                _loopIndex = (_loopIndex + 1) % IdleLoop.Length;
                _side = _random.Next(2) == 0 ? -1 : 1;
            }
            double duration = _antic == Antic.Yawn ? 2.2 : 1.8;
            if (now >= _anticStart + duration) _antic = Antic.None;
        }

        // Hold each cel for a tenth of a second. Move the same rows used by InsideBerry.
        private void Act(int t, ref int gaze, ref int vertical, ref bool blink, ref bool oh)
        {
            gaze = vertical = 0;
            blink = false;
            switch (_antic)
            {
                case Antic.Peek:
                    gaze = t < 10 ? _side : t < 12 ? 0 : t < 17 ? -_side : 0;
                    _lean = t >= 2 && t < 9 ? _side : t >= 13 && t < 16 ? -_side : 0;
                    _top = t >= 3 && t < 9 ? 3 : 4;
                    oh = t >= 4 && t < 9;
                    blink = t == 10;
                    break;
                case Antic.Yawn:
                    blink = t >= 2 && t < 19;
                    oh = t >= 4 && t < 14;
                    vertical = oh ? -1 : t >= 15 && t < 19 ? 1 : 0;
                    _top = t < 4 ? 4 : t < 12 ? 3 : t < 15 ? 4 : t < 19 ? 5 : 4;
                    break;
                case Antic.Skip:
                    // Two light steps with a pause between them, no wind-up.
                    int beat = t % 9;
                    _top = beat < 2 || beat >= 7 ? 4 : beat >= 4 && beat <= 5 ? 2 : 3;
                    _lean = _top < 4 ? (t < 9 ? _side : -_side) : 0;
                    blink = t >= 2 && t < 16;
                    break;
                case Antic.Wish:
                    gaze = t < 7 ? -_side : t < 10 || t >= 17 ? 0 : _side;
                    vertical = t < 16 ? -1 : 0;
                    oh = t >= 5 && t < 14;
                    _top = t >= 5 && t < 13 ? 5 : 4;
                    break;
                case Antic.Sway:
                    blink = t >= 1 && t < 16;
                    _lean = t < 2 || t >= 15 || t == 8 ? 0 : t < 8 ? _side : -_side;
                    _top = _lean == 0 ? 4 : 3;
                    gaze = _lean;
                    break;
            }
        }

        // Mirror a little loop in each pocket above the shoulders. The companions
        // hold each cel for different lengths, independent of the mascot's bob.
        private static readonly int[] OrbitX = { 4, 5, 6, 7, 8, 7, 6, 6, 5, 4, 4, 4 };
        private static readonly int[] OrbitY = { 5, 4, 3, 3, 3, 4, 4, 5, 5, 6, 6, 6 };

        private void Companion(int frame, bool right)
        {
            int hold = right ? 8 : 6;
            int phase = (frame + (right ? 6 * hold : 0)) % (36 * hold);
            int cel = phase / hold % 12;
            int x = OrbitX[cel], y = OrbitY[cel];
            bool skip = _antic == Antic.Skip;
            // Every third lap, take a faster, higher arc and shed two motes.
            int dash = phase - (right ? 12 : 24) * hold;
            if (!skip && dash >= 0 && dash < 3 * hold)
            {
                dash = dash * 3 / hold;
                int step = Math.Min(6, dash);
                x = 4 + step - Math.Min(2, Math.Max(0, dash - 6));
                y = Math.Max(2, 6 - step);
                if (dash >= 3 && dash <= 7)
                {
                    int head = right ? 31 - x : x, back = right ? 1 : -1;
                    Block(head + 3 * back, y + 1, 1, 1, Gold);
                    if (dash >= 5) Block(head + 5 * back, y + 3, 1, 1, Light);
                }
            }
            if (right) x = 31 - x;
            if (skip) y = Math.Min(5, y);
            bool flare = !skip && cel >= 5 && cel <= 8;
            Spark(x, y, flare);
            if (!skip && (cel == 4 || cel == 9))
            {
                Block(x, y - 2, 1, 1, Gold);
                Block(x, y + 2, 1, 1, Gold);
            }
        }

        private void DrawAccents(int t, int frame, bool joy, bool near, bool roam)
        {
            if (_antic == Antic.Wish)
            {
                // One of the usual stars sails over the crown, leaving a short trail.
                int step = Math.Max(0, Math.Min(12, t - 2));
                int x = 15 + _side * (step * 2 - 12);
                int y = 2 + (step - 6) * (step - 6) / 8;
                if (step >= 2 && t < 15)
                {
                    Block(x - 4 * _side, y, 1, 1, Light);
                    Block(x - 6 * _side, y, 1, 1, Gold);
                }
                Spark(x, y, y >= 4);
                return;
            }
            if (roam)
            {
                Companion(frame, false);
                Companion(frame, true);
            }
            else
            {
                Spark(24, 4, true);
                Spark(6, 4, joy);
            }
            if (near || joy) Spark(29, 7, false);
            if (_antic == Antic.Skip && _lean != 0)
                Spark(_lean > 0 ? 3 : 28, 26 - (t % 9 - 2) / 2, false);
            if (_antic == Antic.Sway && t >= 4 && t < 16)
            {
                int x = _side > 0 ? 29 : 2, y = 24 - (t - 4) / 3;
                Block(x - 2, y, 5, 2, Pink);
                Block(x - 1, y + 2, 3, 1, Pink);
                Block(x, y + 3, 1, 1, Pink);
                Block(x - 1, y - 1, 1, 1, Pink);
                Block(x + 1, y - 1, 1, 1, Pink);
                Block(x - 1, y, 1, 1, Peach);
            }
        }

        // At 10 fps the 2.4s flights give 2, 4 or 8 simultaneous stars.
        // Small keeps the original 12-frame cadence, including its launch phase.
        private int TrailInterval
        {
            get { return _tasks.Count < 3 ? 12 : _tasks.Count < 7 ? 6 : 3; }
        }

        // Reconstruct flights from visible time, even on the first frame.
        // No particle allocations or catch-up bursts.
        private static readonly int[] LaunchX = { 15, 22, 10, 18, 8, 16, 23, 12, 19, 9 };
        // Alternate sides in the open space above the sprite so denser flights stay distinct.
        private static readonly int[] SpacedX = { 10, 21, 5, 16, 26, 11, 22, 6, 17, 25 };
        private static readonly uint[] Starlight = { Gold, Lilac, Peach, Gold, Violet };

        private static int TrailIndex(int id, int age)
        {
            int launch = LaunchX[id % LaunchX.Length];
            int side = launch < 16 ? -1 : 1;
            int x = launch + side * (int)Math.Round(age * .14 + 1.5 * Math.Sin(age * .31 + id));
            int y = 22 + Math.Abs(launch - 16) / 2 - (age * 18 + 11) / 23;
            return y * 32 + x;
        }

        private void DrawTrail(int frame)
        {
            if (frame == _trailFrame) return;
            _trailFrame = frame;
            Array.Clear(_trail, 0, _trail.Length);
            int launchInterval = TrailInterval;
            for (int age = frame % launchInterval; age < 24; age += launchInterval)
            {
                int id = (frame - age) / launchInterval + LaunchX.Length;
                bool small = launchInterval == 12;
                int i;
                if (small) i = TrailIndex(id, age);
                else
                {
                    int x = SpacedX[id % SpacedX.Length] + (int)Math.Round(1.4 * Math.Sin(age * .25 + id));
                    int y = 18 - (age * 16 + 11) / 23;
                    i = y * 32 + x;
                }
                uint tint = Starlight[id % Starlight.Length];
                if (age >= 20)
                {
                    _trail[i] = (tint & 0xffffff) | ((uint)(24 - age) * 56 << 24);
                    continue;
                }
                // Offset the twinkle phase so three-frame launches never flare in unison.
                bool flare = (age + id * (small ? 3 : 8)) % 12 < 3;
                if (flare || (age + id) % 9 >= 3)
                {
                    _trail[i - 1] = _trail[i + 1] = _trail[i - 32] = _trail[i + 32] = tint;
                    if (flare) _trail[i - 64] = _trail[i + 64] = tint == Gold ? Amber : Shade;
                    _trail[i] = White;
                }
                else _trail[i] = tint;
            }
            _trailBitmap.WritePixels(new Int32Rect(0, 0, 32, 48), _trail, 128, 0);
        }

        private void Pose(double now, bool near, double dx, double dy, bool pressed)
        {
            bool thinking = _mood == Mood.Thinking, listening = _mood == Mood.Listening;
            bool idle = _mood == Mood.Idle, success = _mood == Mood.Success, sad = _mood == Mood.Error;
            bool joy = success || (idle && now - _hello < .85);
            if (near && !_near && idle && !_dragging && now - _hop > 1.4) Hop(now, 1);
            _near = near;
            int frame = (int)(now * 10);
            DrawTrail(frame);
            if (_dragging && _window.Left != _lastLeft)
            {
                _pull = Math.Sign(_window.Left - _lastLeft);
                _lastLeft = _window.Left;
            }
            _lean = _dragging ? _pull : 0;
            double age = now - _hop;
            int hop = age < .08 ? 1 : age < .24 ? -_hopSize : age < .34 ? -1 : age < .46 ? 1 : 0;
            // Float four pixels of the source grid, rocking once every two breaths.
            const int breath = 48; // 4.8 seconds at ten cels per second
            int bob = (int)Math.Round(-2 * Math.Sin(frame % breath * 2 * Math.PI / breath));
            if (idle && !_dragging && !pressed && age >= .46)
                _lean = (int)Math.Round(Math.Sin(frame % (2 * breath) * Math.PI / breath));
            _top = 4 + (_dragging ? -1 : pressed || sad ? 1 :
                listening ? -1 : age < .46 ? hop : bob);

            if (now > _blinkAt + .46)
            {
                _blinkAt = now + _random.Next(32, 69) * .1;
                _doubleBlink = _random.Next(4) == 0;
            }
            double since = now - _blinkAt;
            bool blink = (since >= 0 && since < .14) || (_doubleBlink && since >= .27 && since < .41);
            bool local = dx * dx + dy * dy < 340 * 340;
            int gaze = thinking ? 1 : local && Math.Abs(dx) > 22 ? Math.Sign(dx) : 0;
            int vertical = thinking ? -1 : local && Math.Abs(dy) > 35 ? Math.Sign(dy) : 0;
            if (_dragging || sad || joy) gaze = vertical = 0;
            if (listening) vertical = Math.Min(vertical, 0);
            bool roam = idle && !pressed && !_dragArmed && !_dragging && !_bubbleOpen && !joy;
            ScheduleAntic(now, roam);
            int cel = (int)((now - _anticStart) * 10);
            bool oh = thinking || _dragging;
            if (_antic != Antic.None)
            {
                _lean = 0;
                Act(cel, ref gaze, ref vertical, ref blink, ref oh);
            }

            Array.Clear(_pixels, 0, _pixels.Length);
            if (!listening) Block(9, 29, 14, 1, 0x4839255f);
            if (idle || success)
            {
                DrawAccents(cel, frame, joy, near, roam);
                if (success) { Spark(3, 23, true); Spark(28, 22, true); }
            }
            DrawBerry(thinking ? frame % 40 : -1);
            DrawFace(16 + gaze, _top + 10 + vertical + (sad ? 1 : 0), blink, joy, oh, sad);
            if (listening) Listening(frame);
            else if (thinking)
            {
                for (int i = 0; i < 3; i++)
                {
                    bool up = frame / 3 % 4 == i;
                    int y = 6 - i - (up ? 1 : 0);
                    Block(21 + i * 4, y, 3, 3, Shade);
                    Block(22 + i * 4, y + 1, 1, 1, up ? Gold : Light);
                }
            }
            for (int i = 0; i < _pixels.Length; i++)
            {
                if (_pixels[i] == _previous[i]) continue;
                _bitmap.WritePixels(new Int32Rect(0, 0, 32, 32), _pixels, 128, 0);
                Array.Copy(_pixels, _previous, _pixels.Length);
                break;
            }
        }
    }
}
