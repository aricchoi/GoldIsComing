using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace GoldIsComing
{
    internal sealed class SpriteFrame : IDisposable
    {
        internal readonly Bitmap Image;
        internal readonly float PivotX;
        private readonly byte[] alpha;

        internal int Width { get { return Image.Width; } }
        internal int Height { get { return Image.Height; } }

        internal SpriteFrame(Bitmap image, float pivotX)
        {
            Image = image;
            PivotX = pivotX;
            alpha = new byte[checked(image.Width * image.Height)];
            BitmapData data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                byte[] row = new byte[image.Width * 4];
                for (int y = 0; y < image.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    for (int x = 0; x < image.Width; x++)
                        alpha[y * image.Width + x] = row[x * 4 + 3];
                }
            }
            finally
            {
                image.UnlockBits(data);
            }
        }

        internal bool Hits(RectangleF box, Point point)
        {
            if (!box.Contains(point.X, point.Y))
                return false;
            int x = (int)((point.X - box.X) * Width / box.Width);
            int y = (int)((point.Y - box.Y) * Height / box.Height);
            return x >= 0 && x < Width && y >= 0 && y < Height && alpha[y * Width + x] >= 42;
        }

        public void Dispose()
        {
            Image.Dispose();
        }
    }

    internal sealed class AssetStore : IDisposable
    {
        internal const int Ingot = 0;
        internal const int Coin = 4;
        internal const int Cat = 8;
        internal const int Caishen = 11;
        internal const int Lantern = 14;

        private static readonly string[] ArtNames = {
            "ingot_01", "ingot_02", "ingot_03", "ingot_04",
            "coin_01", "coin_02", "coin_03", "coin_04",
            "cat_idle", "cat_wave", "cat_panic", "god_idle", "god_wave", "god_panic", "lantern"
        };
        private static readonly string[] AudioNames = {
            "coin_clink_1", "coin_clink_2", "coin_clink_3", "cascade", "summon", "burst"
        };
        private static readonly int[] IngotSizes = { 12, 16, 18, 20, 22, 24, 26, 28, 32, 36, 44, 52, 60, 68 };
        private static readonly int[] CoinSizes = { 8, 10, 12, 14, 16, 18, 20, 22, 24, 28, 32 };
        private static readonly int[] CharacterSizes = { 96, 100, 104, 108, 112 };
        private static readonly int[] LanternSizes = { 28, 30, 32, 34 };
        private readonly SpriteFrame[][] frames = new SpriteFrame[ArtNames.Length][];
        internal readonly byte[][] Audio = new byte[AudioNames.Length][];
        internal Icon TrayIcon { get; private set; }

        internal AssetStore()
        {
            try
            {
                for (int id = 0; id < ArtNames.Length; id++)
                    LoadArt(id);
                for (int i = 0; i < AudioNames.Length; i++)
                {
                    using (Stream stream = Open("audio." + AudioNames[i] + ".wav"))
                    using (MemoryStream data = new MemoryStream())
                    {
                        stream.CopyTo(data);
                        Audio[i] = data.ToArray();
                    }
                }
                using (Stream stream = Open("app.ico"))
                using (Icon decoder = new Icon(stream, 32, 32))
                    TrayIcon = (Icon)decoder.Clone();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static Stream Open(string part)
        {
            string name = "GoldIsComing." + part;
            Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (stream == null)
                throw new InvalidDataException("Missing embedded file: " + name);
            return stream;
        }

        private static int[] Sizes(int id)
        {
            if (id < Coin)
                return IngotSizes;
            if (id < Cat)
                return CoinSizes;
            return id == Lantern ? LanternSizes : CharacterSizes;
        }

        private void LoadArt(int id)
        {
            using (Stream stream = Open("sprites." + ArtNames[id] + ".png"))
            using (Image original = Image.FromStream(stream, false, true))
            using (Bitmap master = new Bitmap(original.Width, original.Height, PixelFormat.Format32bppPArgb))
            {
                int expected = id < Coin ? 128 : id < Cat ? 96 : id == Lantern ? 64 : 256;
                if (master.Width != expected || master.Height != expected)
                    throw new InvalidDataException("Unexpected sprite dimensions: " + ArtNames[id]);
                using (Graphics graphics = Graphics.FromImage(master))
                {
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.DrawImageUnscaled(original, 0, 0);
                }
                Rectangle ink = FindInk(master);
                if ((id >= Cat && id < Lantern && ink.Bottom != 248) ||
                    (id == Lantern && ink.Top != 2))
                    throw new InvalidDataException("Invalid sprite contact line: " + ArtNames[id]);

                // Crop the transparent padding for drawing. Width/height requests refer to visible ink.
                using (Bitmap cutout = master.Clone(ink, PixelFormat.Format32bppPArgb))
                {
                    int[] sizes = Sizes(id);
                    frames[id] = new SpriteFrame[sizes.Length];
                    for (int i = 0; i < sizes.Length; i++)
                    {
                        // Coin height stays constant as its face turns edge-on. All ingot views
                        // share the authored 97px scale, retaining the balanced Alpha areas.
                        double scale = (double)sizes[i] / (id >= Coin ? ink.Height : 97);
                        int width = Math.Max(1, (int)Math.Round(ink.Width * scale));
                        int height = Math.Max(1, (int)Math.Round(ink.Height * scale));
                        Bitmap scaled = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
                        try
                        {
                            using (Graphics graphics = Graphics.FromImage(scaled))
                            using (ImageAttributes wrap = new ImageAttributes())
                            {
                                graphics.CompositingMode = CompositingMode.SourceCopy;
                                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                wrap.SetWrapMode(WrapMode.TileFlipXY);
                                graphics.DrawImage(cutout, new Rectangle(0, 0, width, height),
                                    0, 0, cutout.Width, cutout.Height, GraphicsUnit.Pixel, wrap);
                            }
                            float pivot = id >= Cat && id < Lantern ? (128 - ink.Left) * width / (float)ink.Width : width * .5f;
                            frames[id][i] = new SpriteFrame(scaled, pivot);
                        }
                        catch
                        {
                            scaled.Dispose();
                            throw;
                        }
                    }
                }
            }
        }

        private static Rectangle FindInk(Bitmap image)
        {
            BitmapData data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            int left = image.Width, top = image.Height, right = -1, bottom = -1;
            try
            {
                byte[] row = new byte[image.Width * 4];
                for (int y = 0; y < image.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    for (int x = 0; x < image.Width; x++)
                    {
                        if (row[x * 4 + 3] == 0)
                            continue;
                        left = Math.Min(left, x);
                        right = Math.Max(right, x);
                        top = Math.Min(top, y);
                        bottom = Math.Max(bottom, y);
                    }
                }
            }
            finally
            {
                image.UnlockBits(data);
            }
            if (right < left)
                throw new InvalidDataException("Empty sprite.");
            return Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
        }

        internal SpriteFrame Frame(int id, int inkSize)
        {
            int[] sizes = Sizes(id);
            int i = Array.BinarySearch(sizes, inkSize);
            if (i < 0)
            {
                i = ~i;
                if (i == sizes.Length || (i > 0 && inkSize - sizes[i - 1] <= sizes[i] - inkSize))
                    i--;
            }
            return frames[id][i];
        }

        public void Dispose()
        {
            foreach (SpriteFrame[] list in frames)
            {
                if (list == null)
                    continue;
                foreach (SpriteFrame frame in list)
                    if (frame != null)
                        frame.Dispose();
            }
            if (TrayIcon != null)
            {
                TrayIcon.Dispose();
                TrayIcon = null;
            }
        }
    }
}

