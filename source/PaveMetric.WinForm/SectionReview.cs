using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace PaveMetric
{
    internal sealed record ReviewEntry(int Index, PavementPhoto Photo, SurfaceError Error, string Reason)
    {
        public override string ToString() => $"{Photo.PhotoFileName}  ·  {(Error == null ? "" : $"{Error.ErrorCode}  ·  ")}{Reason}";

        public static IEnumerable<ReviewEntry> Find(Project project)
        {
            for (int index = 0; index < project.Photos.Count; index++)
            {
                var photo = project.Photos[index];
                if (photo.NeedsReview) yield return new(index, photo, null, Note(photo.ReviewNote));
                var pc = photo.PerspectiveCorrection;
                foreach (var error in photo.Errors)
                {
                    double over = pc.Normalized ? Math.Max(Math.Max(-pc.PavementWidth / 2 - error.Left,
                        error.Right - pc.PavementWidth / 2), Math.Max(photo.Section - error.StartSection,
                        error.EndSection - (photo.Section + pc.Length))) : 0;
                    bool outside = over > .050000001;
                    if (error.NeedsReview || outside)
                    {
                        string reason = outside ? $"{over * 100:F1} cm túlnyúlás" : "";
                        if (error.NeedsReview) reason += (outside ? " · " : "") + Note(error.ReviewNote);
                        yield return new(index, photo, error, reason);
                    }
                }
            }
        }
        private static string Note(string value) => string.IsNullOrWhiteSpace(value) ? "Kézi felülvizsgálat" : value;
    }

    internal sealed class SectionReview : Form
    {
        private readonly Project project;
        private readonly ListBox items = new() { Dock = DockStyle.Fill, HorizontalScrollbar = true };
        private readonly PictureBox current = Picture(), neighbor = Picture();
        private readonly Label currentTitle = Caption(), neighborTitle = Caption();
        private readonly ComboBox direction = new() { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly Button open = new() { Text = "Megnyitás szerkesztésre", AutoSize = true };
        public ReviewEntry Selected => items.SelectedItem as ReviewEntry;

        public SectionReview(Project project)
        {
            this.project = project;
            AppIcons.Set(open, "Edit");
            Text = "Felülvizsgálati lista"; Size = new Size(1060, 700); MinimumSize = new Size(650, 420);
            StartPosition = FormStartPosition.CenterParent;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4, Padding = new Padding(8) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 70));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);
            layout.Controls.Add(items, 0, 0); layout.SetColumnSpan(items, 2);
            layout.Controls.Add(currentTitle, 0, 1); layout.Controls.Add(neighborTitle, 1, 1);
            layout.Controls.Add(current, 0, 2); layout.Controls.Add(neighbor, 1, 2);
            layout.Controls.Add(open, 0, 3); layout.Controls.Add(direction, 1, 3);
            direction.Items.AddRange(new object[] { "Előző fotó", "Következő fotó" });
            items.Items.AddRange(ReviewEntry.Find(project).ToArray());
            open.Enabled = items.Items.Count > 0;
            open.Click += (s, e) => DialogResult = DialogResult.OK;
            items.DoubleClick += (s, e) => { if (Selected != null) DialogResult = DialogResult.OK; };
            items.SelectedIndexChanged += (s, e) =>
            {
                var row = Selected;
                if (row == null) return;
                Replace(current, Preview(row.Photo, row.Error));
                currentTitle.Text = row.Photo.PhotoFileName + (current.Image == null ? " · Hiányzó fotó" : "");
                bool preferPrevious = row.Error != null && row.Error.StartSection < row.Photo.Section;
                int next = row.Index > 0 && (preferPrevious || row.Index == project.Photos.Count - 1) ? 0 : 1;
                if (direction.SelectedIndex == next) ShowNeighbor();
                else direction.SelectedIndex = next;
            };
            direction.AccessibleName = "Szomszédos szelvény iránya";
            direction.SelectedIndexChanged += (s, e) => ShowNeighbor();
            if (open.Enabled) items.SelectedIndex = 0;
            else currentTitle.Text = "Nincs megjelölt szelvény vagy 5 cm-nél nagyobb túlnyúlás.";
        }

        private static Label Caption() => new() { AutoSize = true, Padding = new Padding(3) };
        private static PictureBox Picture() => new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
        private void ShowNeighbor()
        {
            if (Selected == null) return;
            int i = Selected.Index + (direction.SelectedIndex == 0 ? -1 : 1);
            var photo = i >= 0 && i < project.Photos.Count ? project.Photos[i] : null;
            Replace(neighbor, photo == null ? null : Preview(photo, null));
            neighborTitle.Text = photo == null ? "Ebben az irányban nincs szomszéd." : photo.PhotoFileName
                + (neighbor.Image == null ? " · Hiányzó fotó" : "");
        }
        private Bitmap Preview(PavementPhoto photo, SurfaceError error) => Preview(project, photo, error);
        internal static Bitmap Preview(Project project, PavementPhoto photo, SurfaceError error)
        {
            string path = Path.Combine(project.ProjectPath ?? "", photo.PhotoFileName + ".jpg");
            if (!File.Exists(path)) return null;
            try
            {
                using var input = Image.FromFile(path);
                double scale = Math.Min(1, 1000.0 / Math.Max(input.Width, input.Height));
                var thumb = new Bitmap(input, Math.Max(1, (int)Math.Round(input.Width * scale)), Math.Max(1, (int)Math.Round(input.Height * scale)));
                if (error != null && photo.PerspectiveCorrection.HasUsableCoordinates)
                {
                    var polygon = error.GetImageOutline(photo.PerspectiveCorrection, photo.Section);
                    if (polygon.Length >= 3)
                    {
                        using var g = Graphics.FromImage(thumb);
                        var points = polygon.Select(p => new Point((int)Math.Round(p.X * scale), (int)Math.Round(p.Y * scale))).ToArray();
                        var color = project.ErrorLayers.FirstOrDefault(l => l.ErrorCode == error.ErrorCode)?.LayerColor
                            ?? ErrorCatalog.Defaults().FirstOrDefault(t => t.Code == error.ErrorCode)?.Color ?? Color.Yellow;
                        ErrorOverlay.Draw(g, points, error.ErrorCode, color, 1);
                    }
                }
                return thumb;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or OutOfMemoryException) { return null; }
        }
        private static void Replace(PictureBox box, Image image) { var previous = box.Image; box.Image = image; previous?.Dispose(); }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { Replace(current, null); Replace(neighbor, null); }
            base.Dispose(disposing);
        }
    }
}
