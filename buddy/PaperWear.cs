using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MurmurBuddy
{
    // Shared pixel sprites for the calendar, date details and card reveal.
    // The calendar supplies its local day, so all the tiles roll over together.
    internal static class PaperWear
    {
        private static BitmapSource Sprite(int width, int height, uint[] pixels)
        {
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            image.Freeze();
            return image;
        }

        private static BitmapSource Pin(string[] rows, params uint[] palette)
        {
            var pixels = new uint[15 * 15];
            for (int y = 0; y < rows.Length; y++)
                for (int x = 0; x < rows[y].Length; x++)
                    if (rows[y][x] != '.') pixels[y * 15 + x] = palette[rows[y][x] - '0'];
            return Sprite(15, 15, pixels);
        }

        private static readonly BitmapSource Seal = Pin(new[] {
            ".....00000.....", "...001111100...", "..01222222210..", "..02333333310..",
            ".0123334333310.", ".0123344433310.", ".0133444443310.", ".0133344433310.",
            "..01333433310..", "..00111111100..", "...500000005...", "..06550005560..",
            "..0560...0650..", ".0550.....0550.", ".000.......000."
        }, 0xff915835, 0xffc4843b, 0xffffe0a1, 0xffedb860, 0xffffecc0, 0xffa55371, 0xffdc8f98);
        private static readonly BitmapSource Silver = Pin(new[] {
            "", ".....00000.....", "....0111110....", "...012222110...", "..01231111310..",
            "..01211331110..", "..01111331110..", "..01111111110..", "...011111110...",
            "....0111110....", ".....00000.....", "......013......", "......013......", "......01......."
        }, 0xff82789e, 0xffaaa8c9, 0xffe9e5ff, 0xffd2cfee);
        private static readonly BitmapSource Stud = Pin(new[] {
            "", "", "", "", ".....00000.....", "....0111110....", "....0122220....",
            "....0222220....", "....0222220....", "....0222220....", ".....00000....."
        }, 0xff847898, 0xffe0d9ef, 0xffb5aac7);

        private static Image Icon(BitmapSource source, int height, string name)
        {
            var image = new Image { Source = source, Height = height, Width = Math.Round(height * source.Width / source.Height),
                Stretch = Stretch.Fill, SnapsToDevicePixels = true, VerticalAlignment = VerticalAlignment.Center, ToolTip = name };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            AutomationProperties.SetName(image,name);
            return image;
        }

        internal static string PriorityName(CalendarFeed.Entry task)
        {
            return task.priority == "high" ? "High" : task.priority == "low" ? "Low" : "Medium";
        }

        internal static Image Priority(CalendarFeed.Entry task, int size)
        {
            return Icon(task.priority == "high" ? Seal : task.priority == "low" ? Stud : Silver,
                size, PriorityName(task) + " priority");
        }

        // The same row widths cut out the silhouette and paint its exposed edge.
        // One sprite per wear level; changing the card size only moves its corner.
        private const int Side = 12;
        private sealed class Corner
        {
            internal readonly int[] Cuts = new int[Side];
            internal readonly BitmapSource Art;

            internal Corner(int fold, bool outlined = false)
            {
                var pixels = new uint[Side * Side];
                if (fold < 0)
                {
                    Cuts = new[] { 0, 0, 4, 4, 2, 2, 8, 8, 6, 6, 10, 10 };
                    for (int y = 0; y < Side; y++)
                    {
                        int edge = (y + 1) * Side - Cuts[y] - 1;
                        int span = y == Side - 1 ? 1 : Math.Max(1, Cuts[y + 1] - Cuts[y]);
                        for (int i = 0; i < span; i++) pixels[edge - i] = 0xffe6b599;
                        pixels[edge - span] = 0xffba8076;
                    }
                }
                else
                {
                    for (int y = Side - fold; y < Side; y++)
                    {
                        Cuts[y] = y - (Side - fold);
                        for (int x = Side - fold; x < Side - Cuts[y]; x++)
                            pixels[y * Side + x] = outlined && x >= Side - Cuts[y] - 2 ? 0xffd4bcff :
                                x == Side - fold || y == Side - fold ? 0xffa57264 :
                                x == Side - Cuts[y] - 1 ? 0xfff1c88d : 0xffdda773;
                    }
                }
                Art = Sprite(Side, Side, pixels);
            }

            internal Geometry Outline(Size size, double length)
            {
                var path = new StreamGeometry();
                using (var pen = path.Open())
                {
                    pen.BeginFigure(new Point(), true, true);
                    pen.LineTo(new Point(size.Width, 0), false, false);
                    double right = size.Width;
                    for (int y = 0; y < Side; y++)
                    {
                        double top = size.Height - (Side - y) * length / Side;
                        pen.LineTo(new Point(right, top), false, false);
                        right = size.Width - Cuts[y] * length / Side;
                        pen.LineTo(new Point(right, top), false, false);
                    }
                    pen.LineTo(new Point(right, size.Height), false, false);
                    pen.LineTo(new Point(0, size.Height), false, false);
                }
                path.Freeze();
                return path;
            }
        }

        private static readonly Corner Torn = new Corner(-1), Today = new Corner(12),
            OutlinedToday = new Corner(12, true), Soon = new Corner(7), Later = new Corner(4), Clean = new Corner(0);

        internal static string Urgency(CalendarFeed.Entry task, DateTime today)
        {
            if (task.Date == DateTime.MaxValue) return "No date";
            int days = (task.Date - today).Days;
            return days < 0 ? "Overdue" : days == 0 ? "Due today" : days == 1 ? "Due tomorrow" : "Due in " + days + " days";
        }

        internal static Grid Wrap(FrameworkElement paper, CalendarFeed.Entry task, DateTime today, int length, bool outlined = false)
        {
            int days = (task.Date - today).Days;
            Corner corner = task.Date == DateTime.MaxValue ? Clean : days < 0 ? Torn :
                days == 0 ? (outlined ? OutlinedToday : Today) : days <= 2 ? Soon : Later;
            var stack = new Grid { Margin = paper.Margin };
            paper.Margin = new Thickness(0);
            stack.Children.Add(paper);
            var edge = Icon(corner.Art, length, Urgency(task, today));
            edge.HorizontalAlignment = HorizontalAlignment.Right;
            edge.VerticalAlignment = VerticalAlignment.Bottom;
            edge.IsHitTestVisible = false;
            stack.Children.Add(edge);
            if (corner != Clean)
                paper.SizeChanged += delegate(object sender, SizeChangedEventArgs e) { paper.Clip = corner.Outline(e.NewSize, length); };
            return stack;
        }
    }
}
