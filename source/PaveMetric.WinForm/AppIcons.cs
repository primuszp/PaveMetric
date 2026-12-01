using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace PaveMetric
{
    internal static class AppIcons
    {
        private static readonly Dictionary<string, Bitmap> icons = new();

        public static Bitmap Get(string name)
        {
            if (icons.TryGetValue(name, out var cached)) return cached;
            if (name == "Mark" || name == "Edit")
            {
                var marker = new Bitmap(16, 16, PixelFormat.Format32bppArgb);
                using var canvas = Graphics.FromImage(marker);
                using var fill = new SolidBrush(Color.FromArgb(52, 48, 108, 182));
                using var edge = new Pen(Color.FromArgb(49, 88, 143)) { DashStyle = DashStyle.Dash };
                canvas.FillRectangle(fill, 1, 2, 11, 9);
                canvas.DrawRectangle(edge, 1, 2, 11, 9);
                Point[] pencil = { new(5, 14), new(6, 10), new(12, 4), new(15, 7), new(9, 13) };
                canvas.FillPolygon(Brushes.Goldenrod, pencil);
                canvas.DrawPolygon(Pens.DarkSlateGray, pencil);
                canvas.DrawLine(Pens.White, 7, 10, 12, 5);
                return icons[name] = marker;
            }
            string asset = name switch
            {
                "Top" or "Fit" or "Layers" or "Detect" or "Review" or "Dense" or "Sparse" => "RoadNet.bmp",
                "Measure" => "Measure_Ruler.png", "Export" => "Export.png", "Previous" => "Section_Prev.png",
                "Save" => "Project_Save.png", "Folder" => "Project_Open.png",
                "Add" => "Section_Add.png", "Remove" => "Section_Delete.png", "Accept" or "Apply" => "Measure_Ok.png",
                "Stop" => "Measure_Scan_Stop.png", "Next" => "Section_Next.png", "Rename" => "Project_SaveAs.png",
                "Pending" => "Project_New.png", "Progress" => "Measure_Scan.png",
                "Near" => "NearDistance.bmp", "Far" => "FarDistance.bmp", "Left" => "LeftEdge.bmp", "Right" => "RightEdge.bmp",
                "Flag" => "RoadBase.bmp", _ => throw new ArgumentOutOfRangeException(nameof(name))
            };
            using var stream = typeof(AppIcons).Assembly.GetManifestResourceStream("PaveMetric.Icons." + asset);
            using var original = new Bitmap(stream);
            if (asset.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase)) original.MakeTransparent(Color.Magenta);
            var icon = new Bitmap(16, 16, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(icon);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(original, 0, 0, 16, 16);
            // Use the existing road/grid artwork as the base for calibration commands.
            switch (name)
            {
                case "Top":
                    g.FillRectangle(Brushes.DimGray, 3, 1, 10, 14);
                    using (var grid = new Pen(Color.White))
                    {
                        g.DrawRectangle(grid, 3, 1, 10, 14);
                        g.DrawLine(grid, 8, 1, 8, 15);
                        for (int y = 5; y < 15; y += 5) g.DrawLine(grid, 3, y, 13, y);
                    }
                    break;
                case "Fit":
                    g.FillEllipse(Brushes.White, 6, 6, 9, 9);
                    g.DrawEllipse(Pens.RoyalBlue, 6, 6, 8, 8);
                    g.DrawLine(Pens.RoyalBlue, 10, 5, 10, 15); g.DrawLine(Pens.RoyalBlue, 5, 10, 15, 10);
                    break;
                case "Layers":
                    int x = 1;
                    foreach (var color in new[] { Color.SteelBlue, Color.Goldenrod, Color.Firebrick })
                    {
                        using var brush = new SolidBrush(color);
                        g.FillRectangle(brush, x, 9, 4, 6); g.DrawRectangle(Pens.White, x, 9, 4, 6); x += 5;
                    }
                    break;
                case "Detect":
                    using (var pen = new Pen(Color.Cyan, 2)) g.DrawLines(pen, new[] { new Point(5, 15), new Point(9, 9), new Point(7, 7), new Point(11, 2) });
                    break;
                case "Review": g.DrawImage(Get("Accept"), 7, 7, 9, 9); break;
                case "Dense": g.DrawImage(Get("Add"), 7, 7, 9, 9); break;
                case "Sparse":
                    g.FillRectangle(Brushes.White, 6, 9, 10, 5); g.FillRectangle(Brushes.Firebrick, 7, 10, 8, 3); break;
                case "Flag":
                    g.DrawLine(Pens.Black, 7, 2, 7, 12);
                    g.FillPolygon(Brushes.OrangeRed, new[] { new Point(7, 1), new Point(15, 3), new Point(7, 7) }); break;
            }
            return icons[name] = icon;
        }

        public static void Set(Button button, string name)
        {
            button.Image = Get(name);
            button.TextImageRelation = TextImageRelation.ImageBeforeText;
        }
    }
}
