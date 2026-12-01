using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace PaveMetric
{
    internal sealed class MeasurementCanvas : Control
    {
        private Bitmap bitmap, backdrop;
        private RectangleF backdropPhotoBounds;
        private Color backdropBackground;
        private PaneGeometry currentGeometry, originalGeometry;

        // Calibration and area outlines are read-only while the modal measurement window is open.
        // Store photo coordinates so zoom, pan and resizing only change the display transform.
        private sealed class PaneGeometry
        {
            public Line[] Grid { get; }
            public (int Code, Pos[] Outline)[] Areas { get; }
            public PaneGeometry(PavementPhoto photo, bool includeAreas)
            {
                var pc = photo.PerspectiveCorrection;
                Grid = pc.GetNet().Concat(pc.GetScreenPolyline(0, 0, 0, pc.Length, Color.Green, 1))
                    .Concat(pc.GetScreenPolyline(pc.PavementWidth, 0, pc.PavementWidth, pc.Length, Color.Green, 1))
                    .Concat(pc.GetScreenPolyline(0, 0, pc.PavementWidth, 0, Color.Green, 1))
                    .Concat(pc.GetScreenPolyline(0, pc.Length, pc.PavementWidth, pc.Length, Color.Green, 1)).ToArray();
                Areas = includeAreas ? photo.Errors.Select(e => (e.ErrorCode, e.GetImageOutline(pc, photo.Section))).ToArray() : [];
            }

            public static PaneGeometry For(PavementPhoto photo, bool includeAreas) =>
                photo?.PerspectiveCorrection is { Normalized: true, HasUsableCoordinates: true } ? new(photo, includeAreas) : null;
        }
        private PavementPhoto current, original;
        private readonly Dictionary<int, Color> colors = ErrorCatalog.Defaults().ToDictionary(t => t.Code, t => t.Color);
        private bool compare, dragging;
        private float zoom = 1;
        private PointF pan;
        private Point previous;
        public List<Pos> DraftPoints { get; } = new();
        public RoadMeasurement Selected { get; set; }
        public event Action<Pos> Picked;
        public bool HasImage => bitmap != null;
        public bool ShowGrid { get; set; } = true;

        public MeasurementCanvas()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            Dock = DockStyle.Fill;
            BackColor = Color.FromArgb(34, 36, 39);
            TabStop = true;
        }

        public void ShowPhoto(Project source, PavementPhoto photo, bool comparison = false, PavementPhoto reference = null, Project referenceProject = null)
        {
            bitmap?.Dispose();
            bitmap = null;
            backdrop?.Dispose();
            backdrop = null;
            foreach (var layer in source.ErrorLayers) colors[layer.ErrorCode] = layer.LayerColor;
            current = photo; original = reference; compare = comparison;
            string filename = (photo ?? reference).PhotoFileName + ".jpg";
            try
            {
                string path = Path.Combine(source.ProjectPath ?? "", filename);
                if (!File.Exists(path) && referenceProject?.ProjectPath != null) path = Path.Combine(referenceProject.ProjectPath, filename);
                bitmap = new Bitmap(path);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or OutOfMemoryException or UnauthorizedAccessException) { }
            currentGeometry = bitmap == null ? null : PaneGeometry.For(photo, comparison);
            originalGeometry = bitmap == null ? null : PaneGeometry.For(reference, comparison);
            ResetView();
        }

        internal Pos NearestPoint(IReadOnlyList<Pos> points, Pos click)
        {
            double threshold = Math.Pow(10 / ScaleFactor, 2);
            Pos closest = null;
            for (int i = 1; i < points.Count; i++)
            {
                var a = points[i - 1]; var b = points[i];
                double dx = b.X - a.X, dy = b.Y - a.Y, length2 = dx * dx + dy * dy;
                if (length2 == 0) continue;
                double t = Math.Clamp(((click.X - a.X) * dx + (click.Y - a.Y) * dy) / length2, 0, 1);
                var point = new Pos(a.X + t * dx, a.Y + t * dy);
                double distance2 = Math.Pow(point.X - click.X, 2) + Math.Pow(point.Y - click.Y, 2);
                if (distance2 <= threshold) { threshold = distance2; closest = point; }
            }
            return closest;
        }

        public void ResetView() { zoom = 1; pan = PointF.Empty; Invalidate(); }
        private int PaneWidth => compare ? ClientSize.Width / 2 : ClientSize.Width;
        private float ScaleFactor => zoom * Math.Min((float)PaneWidth / bitmap.Width, (float)ClientSize.Height / bitmap.Height);
        private PointF Origin => new((PaneWidth - bitmap.Width * ScaleFactor) / 2 + pan.X,
            (Height - bitmap.Height * ScaleFactor) / 2 + pan.Y);

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (bitmap == null || PaneWidth < 1 || Height < 1)
            {
                TextRenderer.DrawText(e.Graphics, "A fénykép nem érhető el.", Font, ClientRectangle,
                    Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            PrepareBackdrop();
            if (compare) PaintPane(e.Graphics, original, originalGeometry, 0, "Eredeti");
            PaintPane(e.Graphics, current, currentGeometry, compare ? PaneWidth : 0, compare ? "Aktuális" : "");
        }

        private void PrepareBackdrop()
        {
            var size = new Size(PaneWidth, ClientSize.Height);
            float scale = ScaleFactor;
            var bounds = new RectangleF(Origin, new SizeF(bitmap.Width * scale, bitmap.Height * scale));
            if (backdrop?.Size == size && bounds == backdropPhotoBounds && BackColor == backdropBackground) return;
            if (backdrop?.Size != size)
            {
                backdrop?.Dispose();
                backdrop = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            }
            using var g = Graphics.FromImage(backdrop);
            g.Clear(BackColor);
            g.DrawImage(bitmap, bounds);
            backdropPhotoBounds = bounds;
            backdropBackground = BackColor;
        }

        private void PaintPane(Graphics g, PavementPhoto photo, PaneGeometry geometry, int offset, string title)
        {
            var state = g.Save();
            g.TranslateTransform(offset, 0);
            g.SetClip(new Rectangle(0, 0, PaneWidth, Height));
            float scale = ScaleFactor;
            var origin = Origin;
            Point ToView(Pos p) => new((int)Math.Round(origin.X + p.X * scale), (int)Math.Round(origin.Y + p.Y * scale));
            g.DrawImageUnscaled(backdrop, 0, 0);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (photo != null)
            {
                if (geometry != null)
                {
                    if (ShowGrid)
                    {
                        using var grid = new Pen(Color.FromArgb(195, Color.LimeGreen));
                        foreach (var line in geometry.Grid)
                            g.DrawLine(grid, ToView(line.P0), ToView(line.P1));
                    }
                    foreach (var (code, outline) in geometry.Areas)
                    {
                        var color = colors.GetValueOrDefault(code, Color.Yellow);
                        ErrorOverlay.Draw(g, Array.ConvertAll(outline, ToView), code, color, 1);
                    }
                }
                foreach (var m in photo.Measurements)
                {
                    var points = m.Pixels.Select(ToView).ToArray();
                    RoadMeasurement.Draw(g, points, m.Stroke);
                    if (m == Selected)
                        foreach (var p in points) g.FillEllipse(Brushes.White, p.X - 3, p.Y - 3, 6, 6);
                }
                if (!compare)
                {
                    var path = DraftPoints.Select(ToView).ToArray();
                    RoadMeasurement.Draw(g, path, Color.Lime);
                    foreach (var p in path) g.FillEllipse(Brushes.Lime, p.X - 3, p.Y - 3, 6, 6);
                }
            }
            if (compare)
            {
                if (photo == null) title += " · nincs ilyen fotó a projektben";
                else if (photo.Draft != null) title += " · függő kalibráció";
                var label = g.MeasureString(title, Font);
                g.FillRectangle(Brushes.Black, 5, 5, label.Width + 6, label.Height + 4);
                g.DrawString(title, Font, Brushes.White, 8, 7);
                g.DrawLine(Pens.White, 0, 0, 0, Height);
            }
            g.Restore(state);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (bitmap == null || PaneWidth <= 0) return;
            float x = e.X - (compare && e.X >= PaneWidth ? PaneWidth : 0) - PaneWidth / 2f, y = e.Y - Height / 2f;
            float next = Math.Clamp(zoom * (e.Delta > 0 ? 1.4f : 1 / 1.4f), 1, 32);
            float ratio = next / zoom;
            pan = next == 1 ? PointF.Empty : new(x - (x - pan.X) * ratio, y - (y - pan.Y) * ratio);
            zoom = next;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (bitmap == null) return;
            if (e.Button is MouseButtons.Right or MouseButtons.Middle || compare && e.Button == MouseButtons.Left)
            { previous = e.Location; dragging = true; Capture = true; return; }
            if (e.Button != MouseButtons.Left) return;
            Pos pixel = new((e.X - Origin.X) / ScaleFactor, (e.Y - Origin.Y) / ScaleFactor);
            if (pixel.X >= 0 && pixel.X < bitmap.Width && pixel.Y >= 0 && pixel.Y < bitmap.Height) Picked?.Invoke(pixel);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            pan = new(pan.X + e.X - previous.X, pan.Y + e.Y - previous.Y);
            previous = e.Location; Invalidate();
        }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); dragging = false; }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Capture = false; }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                bitmap?.Dispose();
                backdrop?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
