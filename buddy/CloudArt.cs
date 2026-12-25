using System;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MurmurBuddy
{
    // One low-resolution sprite for every page. Sample the puffs on the same
    // grid, then light their shared edge rather than outlining each puff.
    internal static class CloudArt
    {
        private const int Width = 152, Height = 76;
        private static readonly int[,] Puffs = {
            // centre x, centre y, horizontal and vertical radii
            {25,17,17,13}, {46,15,17,13}, {74,17,24,17}, {104,17,20,15}, {127,18,17,13},
            {16,23,16,12}, {14,39,13,11}, {17,53,17,13},
            {136,24,15,12}, {138,39,13,11}, {135,53,17,13},
            {24,59,18,13}, {49,61,21,14}, {78,61,22,15}, {104,60,17,14}, {127,60,18,14}
        };

        private static BitmapSource Sprite(int width, int height, uint[] pixels)
        {
            var image = BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);
            image.Freeze();
            return image;
        }

        internal static readonly BitmapSource Body = DrawBody(false), DayBody = DrawBody(true);
        internal static readonly BitmapSource Tail = DrawTail(false), DayTail = DrawTail(true);

        private static bool Inside(int x, int y)
        {
            if (x >= 13 && x < 139 && y >= 11 && y < 65) return true;
            for (int i = 0; i < Puffs.GetLength(0); i++)
            {
                double dx = (x+.5-Puffs[i,0])/Puffs[i,2], dy = (y+.5-Puffs[i,1])/Puffs[i,3];
                if (dx*dx + dy*dy <= 1) return true;
            }
            return false;
        }

        private static BitmapSource DrawBody(bool daylight)
        {
            // A transparent margin lets the same stencil work at every edge.
            var mask = new bool[Width+16,Height+16];
            for (int y=0; y<Height; y++)
                for (int x=0; x<Width; x++) mask[x+8,y+8] = Inside(x,y);
            var pixels = new uint[Width*Height];
            for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int u=x+8, v=y+8;
                if (!mask[u,v]) continue;

                // Broad quiet midtones behind the type. Restrict the patterned
                // transition between colour bands to the outermost few cells.
                double sun = .33*x/Width + .67*y/Height;
                uint tone = daylight ? (sun < .28 ? 0xfffbf7ff : sun < .50 ? 0xfff8f2ff :
                    sun < .73 ? 0xfff5edfd : 0xfff1e7fb) :
                    (sun < .28 ? 0xff544871 : sun < .50 ? 0xff50456d : sun < .73 ? 0xff4d4169 : 0xff493e64);
                int dither = (x+y)&1;
                bool rim = !mask[u,v-1] || !mask[u-1,v] || !mask[u,v+1] || !mask[u+1,v];
                if (rim)
                    tone = y < 18 && !mask[u-4,v-1] ? (daylight ? 0xffc4a9e4 : 0xffa890cc) :
                        y > 57 || (x > 139 && y > 20) ? (daylight ? 0xffa28ac6 : 0xff69588b) : (daylight ? 0xffb69cd8 : 0xff8874ae);
                else if (!mask[u-1,v-2] || (x < 9 && !mask[u-2,v])) tone = daylight ? 0xfffffefa : 0xff776598;
                else if (!mask[u-2,v-3] || (x < 10 && !mask[u-3,v])) tone = daylight ? 0xfffffcff : 0xff675787;
                else if (!mask[u-3,v-5+dither] || (x < 11 && !mask[u-5+dither,v]))
                    // Soften only the alternating last row of the upper light band.
                    tone = y < 18 && mask[u-3,v-4] && !mask[u-3,v-5] ? (daylight ? 0xfffcf8ff : 0xff5a4d78) : (daylight ? 0xfffefaff : 0xff5d4f7b);
                else if (!mask[u+2,v+3] || !mask[u+3,v]) tone = daylight ? 0xffcfb9e9 : 0xff3a2f54;
                else if (!mask[u+3+dither,v+5] || !mask[u+5,v]) tone = daylight ? 0xffe4d5f5 : 0xff44385e;
                pixels[y*Width+x] = tone;
            }
            return Sprite(Width,Height,pixels);
        }

        private static BitmapSource DrawTail(bool daylight)
        {
            string[] rows = {
                "..aaaa........", ".abbccd.......", "abcccccd......", "acccccee......",
                ".dcccee.......", "..dddd........", "..............", "..............",
                "..........aaa.", ".........abccd", ".........accce", ".........dccee", "..........ddd."
            };
            uint[] colors = daylight ? new uint[] { 0,0xffb79cda,0xfffffcff,0xfff7eeff,0xffa28ac6,0xffd5c3ed } :
                new uint[] { 0,0xffa38ac8,0xff79669e,0xff594b76,0xff756096,0xff3d3257 };
            var pixels = new uint[14*13];
            for (int y=0; y<rows.Length; y++)
                for (int x=0; x<14; x++) pixels[y*14+x] = colors[".abcde".IndexOf(rows[y][x])];
            return Sprite(14,13,pixels);
        }
    }
}
