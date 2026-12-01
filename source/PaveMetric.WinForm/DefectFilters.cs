using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PaveMetric
{
    // Pixels in the analysis raster have a known scale along/across the road.
    // Code 1 is a dark ridge, bits 2 and 4 are compact dark and bright regions. These are preview labels.
    internal sealed class DefectFilters : IDisposable
    {
        public Bitmap Road { get; }
        public byte[] Labels { get; }
        public int Cracks { get; private set; }
        public int Potholes { get; private set; }
        public int BrightSpots { get; private set; }
        private readonly int width, height;
        private readonly double scale;
        private readonly byte[] pixels;

        public DefectFilters(Bitmap source, PerspectiveCorrection pc)
        {
            if (!pc.Normalized || !pc.HasUsableCoordinates) throw new InvalidOperationException("Először normalizálja a fotót.");
            scale = Math.Min(100, 1600 / Math.Max(pc.Length, pc.PavementWidth));
            if (scale < 30 || Math.Min(pc.Length, pc.PavementWidth) * scale < 8)
                throw new InvalidOperationException("Ez a szelvényméret kívül esik a szűrő mérési tartományán.");
            width = 1 + (int)Math.Round(pc.PavementWidth * scale);
            height = 1 + (int)Math.Round(pc.Length * scale);
            pixels = Rectify(source, pc);
            Labels = new byte[width * height];
            Detect();
            Road = MakeImage(pixels);
        }

        private unsafe byte[] Rectify(Bitmap source, PerspectiveCorrection pc)
        {
            var result = new byte[width * height * 4];
            var locked = source.LockBits(new Rectangle(0, 0, source.Width, source.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < height; y++)
                {
                    double station = pc.Length * (1 - y / (height - 1d));
                    Pos left = pc.GetScreenPosition(new Pos(0, station));
                    Pos mid = pc.GetScreenPosition(new Pos(pc.PavementWidth / 2, station));
                    Pos right = pc.GetScreenPosition(new Pos(pc.PavementWidth, station));
                    double dx = right.X - left.X, dy = right.Y - left.Y;
                    // One cross-section maps by a 1D projectivity, determined by these three points.
                    double m = ((mid.X - left.X) * dx + (mid.Y - left.Y) * dy) / (dx * dx + dy * dy);
                    if (!(m > 0 && m < 1)) continue;
                    for (int x = 0; x < width; x++)
                    {
                        double u = x / (width - 1d);
                        double t = m * u / ((1 - m) * (1 - u) + m * u);
                        double sx = left.X + dx * t, sy = left.Y + dy * t;
                        if (!(sx >= 0 && sx < source.Width - 1 && sy >= 0 && sy < source.Height - 1)) continue;
                        int ix = (int)sx, iy = (int)sy, dest = (y * width + x) * 4;
                        byte* a = (byte*)locked.Scan0 + iy * locked.Stride + ix * 4;
                        byte* b = a + locked.Stride;
                        double fx = sx - ix, fy = sy - iy;
                        for (int c = 0; c < 3; c++)
                            result[dest + c] = (byte)Math.Round((1 - fy) * ((1 - fx) * a[c] + fx * a[c + 4])
                                + fy * ((1 - fx) * b[c] + fx * b[c + 4]));
                        result[dest + 3] = 255;
                    }
                }
            }
            finally { source.UnlockBits(locked); }
            return result;
        }

        private void Detect()
        {
            int size = width * height, stride = width + 1;
            var count = new int[stride * (height + 1)];
            var sum = new int[count.Length];
            for (int y = 0; y < height; y++)
            {
                int rowCount = 0, rowSum = 0;
                for (int x = 0; x < width; x++)
                {
                    int p = 4 * (y * width + x), i = (y + 1) * stride + x + 1;
                    if (pixels[p + 3] > 0)
                    {
                        rowSum += (29 * pixels[p] + 150 * pixels[p + 1] + 77 * pixels[p + 2]) >> 8;
                        rowCount++;
                    }
                    sum[i] = sum[i - stride] + rowSum; count[i] = count[i - stride] + rowCount;
                }
            }
            int Mean(int x, int y, int radius)
            {
                int l = Math.Max(0, x - radius), r = Math.Min(width, x + radius + 1);
                int a = Math.Max(0, y - radius), b = Math.Min(height, y + radius + 1);
                int Box(int[] data) => data[b * stride + r] - data[a * stride + r] - data[b * stride + l] + data[a * stride + l];
                int n = Box(count);
                return n == 0 || n < .85 * (r - l) * (b - a) ? -1 : Box(sum) / n;
            }
            var smooth = new int[size];
            for (int i = 0; i < size; i++) smooth[i] = Mean(i % width, i / width, 1);
            var thin = new bool[size]; var dark = new bool[size]; var bright = new bool[size];
            int radius = Math.Max(2, (int)Math.Round(scale * .035));
            int inner = Math.Max(1, (int)Math.Round(scale * .045)), outer = (int)Math.Round(scale * .50);
            int[] offsets = { radius, radius * width, radius * (width + 1), radius * (width - 1) };
            for (int y = radius; y < height - radius; y++)
            for (int x = radius; x < width - radius; x++)
            {
                int i = y * width + x;
                if (smooth[i] < 0 || pixels[i * 4 + 3] == 0) continue;
                int background = Mean(x, y, outer);
                if (background < 0) continue;
                foreach (int delta in offsets)
                {
                    int contrast = Math.Min(smooth[i - delta], smooth[i + delta]) - smooth[i];
                    if (contrast >= Math.Max(8, background * .09)) { thin[i] = true; break; }
                }
                int center = Mean(x, y, inner);
                if (center < 0) continue;
                double threshold = Math.Max(15, background * .15);
                dark[i] = background - center >= threshold;
                bright[i] = center - background >= threshold;
            }
            Cracks = Components(thin, 1);
            Potholes = Components(dark, 2);
            BrightSpots = Components(bright, 4);
        }

        private int Components(bool[] mask, byte type)
        {
            int accepted = 0;
            var component = new List<int>();
            for (int seed = 0; seed < mask.Length; seed++)
            {
                if (!mask[seed]) continue;
                component.Clear(); component.Add(seed); mask[seed] = false;
                double xx = 0, xy = 0, yy = 0, sx = 0, sy = 0;
                int minX = width, maxX = 0, minY = height, maxY = 0;
                for (int k = 0; k < component.Count; k++)
                {
                    int p = component[k], x = p % width, y = p / width;
                    sx += x; sy += y; xx += x * x; xy += x * y; yy += y * y;
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                    // Candidate pixels have an empty margin of at least two pixels.
                    for (int v = -1; v <= 1; v++)
                    for (int u = -1; u <= 1; u++)
                    {
                        int next = p + v * width + u;
                        if (mask[next]) { mask[next] = false; component.Add(next); }
                    }
                }
                int n = component.Count;
                xx = xx / n - sx * sx / n / n; yy = yy / n - sy * sy / n / n; xy = xy / n - sx * sy / n / n;
                double axis = Math.Sqrt((xx - yy) * (xx - yy) + 4 * xy * xy);
                double ratio = Math.Sqrt((xx + yy + axis + 1) / Math.Max(1, xx + yy - axis + 1));
                int w = maxX - minX + 1, h = maxY - minY + 1;
                if (type == 1)
                {
                    if (n < 8 || Math.Max(w, h) < .16 * scale || ratio < 3 || n / (double)Math.Max(w, h) > .07 * scale) continue;
                }
                else if (n < .018 * scale * scale || n > 1.3 * scale * scale || ratio > 2.8 || n < .35 * w * h) continue;
                foreach (int p in component) Labels[p] |= type;
                accepted++;
            }
            return accepted;
        }

        public Bitmap Overlay(bool cracks, bool potholes, bool brightSpots = false)
        {
            var result = (byte[])pixels.Clone();
            for (int i = 0; i < Labels.Length; i++)
            {
                bool line = cracks && (Labels[i] & 1) != 0, patch = potholes && (Labels[i] & 2) != 0;
                bool bright = brightSpots && (Labels[i] & 4) != 0;
                if (!line && !patch && !bright) continue;
                Color c = line && (patch || bright) ? Color.White : line ? Color.Cyan : bright ? Color.Violet : Color.OrangeRed;
                result[4*i] = (byte)((result[4*i] + 3*c.B)/4);
                result[4*i+1] = (byte)((result[4*i+1] + 3*c.G)/4);
                result[4*i+2] = (byte)((result[4*i+2] + 3*c.R)/4);
            }
            return MakeImage(result);
        }

        public void Dispose() => Road.Dispose();

        private Bitmap MakeImage(byte[] data)
        {
            var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            var bits = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try { Marshal.Copy(data, 0, bits.Scan0, data.Length); }
            finally { bmp.UnlockBits(bits); }
            return bmp;
        }
    }

}
