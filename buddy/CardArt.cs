using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MurmurBuddy
{
    public sealed partial class BuddyController
    {
        // Paint each pixel asset once. During a deal only the card transforms move.
        private static class CardArt
        {
            private static readonly Brush Night = Paint(0xff291c45), Honey = Paint(0xffffda86),
                Iris = Paint(0xffc7b0f7), Sky = Paint(0xff46316f), Paper = Paint(0xfffff3db);
            internal static readonly BitmapSource Mascot = Raster(26, 24, DrawMascot);
            internal static readonly BitmapSource Back = CardBack(false), Raised = CardBack(true);
            internal static readonly BitmapSource Face = Raster(248, 218, delegate(DrawingContext dc)
            {
                Rim(dc, 0, 0, 248, 218, Night);
                Rim(dc, 2, 2, 244, 214, Paint(0xffbc8055));
                Rim(dc, 2, 2, 244, 210, Honey);
                Rim(dc, 6, 6, 236, 202, Paper);
                Rim(dc, 11, 11, 226, 192, Paint(0xffedc782));
                Rim(dc, 13, 13, 222, 188, Paper);
                foreach (int x in new[] { 25, 223 }) Star(dc, x, 25, Paint(Shade));
            });

            private static Brush Paint(uint value)
            {
                var brush = new SolidColorBrush(Color.FromArgb(255, (byte)(value >> 16), (byte)(value >> 8), (byte)value));
                brush.Freeze();
                return brush;
            }

            private static BitmapSource Raster(int width, int height, Action<DrawingContext> draw)
            {
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen()) draw(dc);
                var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(visual);
                bmp.Freeze();
                return bmp;
            }

            private static void DrawMascot(DrawingContext dc)
            {
                const string keys = "#hwlvs";
                Brush[] colors = { Paint(Ink), Paint(Light), Paint(White), Paint(Lilac), Paint(Violet), Paint(Shade) };
                for (int y = 0; y < Berry.Length; y++)
                    for (int x = 0; x < Berry[y].Length; x++)
                    {
                        int i = keys.IndexOf(Berry[y][x]);
                        if (i >= 0) dc.DrawRectangle(colors[i], null, new Rect(x,y,1,1));
                    }
                foreach (int x in new[] { 7, 17 })
                {
                    dc.DrawRectangle(Night, null, new Rect(x,9,2,4));
                    dc.DrawRectangle(Brushes.White, null, new Rect(x,9,1,1));
                }
                dc.DrawRectangle(Night, null, new Rect(11,12,1,1));
                dc.DrawRectangle(Night, null, new Rect(14,12,1,1));
                dc.DrawRectangle(Night, null, new Rect(12,13,2,1));
            }

            private static void Rim(DrawingContext dc, int x, int y, int w, int h, Brush color)
            {
                dc.DrawRectangle(color,null,new Rect(x+8,y,w-16,h));
                dc.DrawRectangle(color,null,new Rect(x+4,y+4,w-8,h-8));
                dc.DrawRectangle(color,null,new Rect(x,y+8,w,h-16));
            }

            private static void Star(DrawingContext dc, int x, int y, Brush color)
            {
                dc.DrawRectangle(color,null,new Rect(x-1,y-5,2,10));
                dc.DrawRectangle(color,null,new Rect(x-5,y-1,10,2));
                dc.DrawRectangle(color,null,new Rect(x-3,y-3,6,6));
                dc.DrawRectangle(Paper,null,new Rect(x-1,y-1,2,2));
            }

            private static BitmapSource CardBack(bool raised)
            {
                return Raster(112, 164, delegate(DrawingContext dc)
                {
                    Brush edge = raised ? Honey : Iris;
                    Rim(dc,0,0,112,164,Night);
                    Rim(dc,2,2,108,160,raised ? Paint(0xffc88845) : Paint(0xff8567ae));
                    Rim(dc,2,2,108,156,edge);
                    Rim(dc,5,5,102,150,Night);
                    Rim(dc,9,9,94,142,raised ? Honey : Paint(0xff9273ce));
                    Rim(dc,11,11,90,138,new LinearGradientBrush(Color.FromRgb(48,34,79), Color.FromRgb(102,66,153),90));
                    int[] ridge = { 92,89,95,101,106,109,106,101,97,92 };
                    Brush[] banks = { Paint(0xffac8bdd), Paint(0xff8666be), Paint(0xff644397) };
                    for (int n = 0; n < ridge.Length; n++)
                        for (int layer = 0; layer < 3; layer++)
                        {
                            int top = ridge[n] + (layer == 0 ? 0 : layer == 1 ? 3 : 12);
                            dc.DrawRectangle(banks[layer],null,new Rect(11+9*n,top,9,141-top));
                        }
                    foreach (int x in new[] { 20, 92 })
                        foreach (int y in new[] { 20, 138 }) Star(dc,x,y,edge);
                    foreach (var p in new[] { new Point(32,34), new Point(72,27), new Point(89,65), new Point(26,90),
                        new Point(44,48), new Point(82,97), new Point(21,56), new Point(66,115) })
                        dc.DrawRectangle(Iris,null,new Rect(p,new Size(2,2)));
                    Star(dc,56,32,Honey); Star(dc,83,49,Honey); Star(dc,25,73,Honey);
                    dc.PushTransform(new TranslateTransform(30,55));
                    dc.PushTransform(new ScaleTransform(2,2));
                    DrawMascot(dc);
                    dc.Pop(); dc.Pop();
                    dc.DrawRectangle(Iris,null,new Rect(36,128,11,2));
                    dc.DrawRectangle(Iris,null,new Rect(65,128,11,2));
                    Star(dc,56,129,edge);
                });
            }

            internal static readonly BitmapSource Heading = DrawHeading(Night, Paper);
            internal static readonly BitmapSource DayHeading = DrawHeading(Paint(0xffcfb6f1), Paint(0xff49316c));

            private static BitmapSource DrawHeading(Brush shadow, Brush ink)
            {
                return Raster(60, 8, delegate(DrawingContext dc) {
                    string[] glyphs = { "E999E88", "E44444E", "7888887", "99ACA99", "699F999", "E99EA99", "E99999E" };
                    int x = 0;
                    foreach (char ch in "PICK A CARD")
                    {
                        if (ch == ' ') { x += 4; continue; }
                        string glyph = glyphs["PICKARD".IndexOf(ch)];
                        for (int y = 0; y < 7; y++)
                            for (int i = 0; i < 4; i++)
                                if ((Convert.ToInt32(glyph[y].ToString(),16) & (8 >> i)) != 0)
                                {
                                    dc.DrawRectangle(shadow,null,new Rect(x+i,y+1,1,1));
                                    dc.DrawRectangle(ink,null,new Rect(x+i,y,1,1));
                                }
                        x += 6;
                    }
                });
            }
        }
    }
}
