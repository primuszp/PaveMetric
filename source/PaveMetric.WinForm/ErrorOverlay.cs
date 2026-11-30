using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace PaveMetric
{
    internal static class ErrorOverlay
    {
        private static readonly DashStyle[] Patterns =
        {
            DashStyle.Solid, DashStyle.Dash, DashStyle.Dot, DashStyle.DashDot, DashStyle.DashDotDot
        };

        // Use the same stroke widths in display pixels, regardless of photo zoom.
        // For JPEGs the caller scales to the size of the full-resolution frame.
        public static void Draw(Graphics graphics, Point[] polygon, int code, Color color, float scale)
        {
            if (polygon.Length < 3) return;
            using var fill = new SolidBrush(Color.FromArgb(72, color));
            graphics.FillPolygon(fill, polygon);
            using var path = new GraphicsPath();
            path.AddPolygon(polygon);
            Stroke(graphics, path, code, color, scale);
        }

        public static void DrawSwatch(Graphics graphics, Rectangle bounds, int code, Color color, float scale)
        {
            using var path = new GraphicsPath();
            float y = bounds.Top + bounds.Height / 2f;
            path.AddLine(bounds.Left + 2 * scale, y, bounds.Right - 3 * scale, y);
            Stroke(graphics, path, code, color, scale);
        }

        private static void Stroke(Graphics graphics, GraphicsPath path, int code, Color color, float scale)
        {
            // Choose the casing on luminance so dark custom colours also remain legible.
            double Linear(byte value)
            {
                double v = value / 255d;
                return v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
            }
            double luminance = .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
            using var casing = new Pen(luminance > .179 ? Color.Black : Color.White, 4.5f * scale)
                { LineJoin = LineJoin.Round };
            using var stroke = new Pen(Color.FromArgb(255, color), 2.25f * scale)
                { LineJoin = LineJoin.Round, DashStyle = Patterns[(int)((uint)code % Patterns.Length)] };
            graphics.DrawPath(casing, path);
            graphics.DrawPath(stroke, path);
        }
    }
}
