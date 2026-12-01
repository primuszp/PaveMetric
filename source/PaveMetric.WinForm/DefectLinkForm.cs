using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PaveMetric
{
    internal sealed record DefectPart(PavementPhoto Photo, SurfaceError Error)
    {
        public override string ToString() => $"{Photo.PhotoFileName} · {Error.ErrorCode}. típus · {Error.StartSection:F2}–{Error.EndSection:F2} m";
    }

    internal sealed class DefectLinkForm : Form
    {
        private readonly ComboBox choices = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly PictureBox left = Picture(), right = Picture();
        public DefectPart Choice => choices.SelectedItem as DefectPart;

        private static PictureBox Picture() => new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };

        internal static IEnumerable<DefectPart> Candidates(Project project, PavementPhoto photo, SurfaceError selected)
        {
            int index = project.Photos.IndexOf(photo);
            if (photo.Draft != null || !photo.PerspectiveCorrection.Normalized) yield break;
            foreach (int i in new[] { index - 1, index + 1 })
            {
                if (i < 0 || i >= project.Photos.Count) continue;
                var other = project.Photos[i];
                if (other.Draft != null || !other.PerspectiveCorrection.Normalized) continue;
                bool next = i > index;
                double edge = next ? photo.Section + photo.PerspectiveCorrection.Length : photo.Section;
                double otherEdge = next ? other.Section : other.Section + other.PerspectiveCorrection.Length;
                if (Math.Abs(edge - otherEdge) > .01) continue;
                var here = EdgeRange(photo, selected, edge);
                if (!here.HasValue) continue;
                foreach (var e in other.Errors.Where(e => e.ErrorCode == selected.ErrorCode &&
                    (string.IsNullOrEmpty(selected.GroupId) || selected.GroupId != e.GroupId)))
                {
                    var there = EdgeRange(other, e, otherEdge);
                    if (there.HasValue && here.Value.Left <= there.Value.Right + .30 && there.Value.Left <= here.Value.Right + .30)
                        yield return new(other, e);
                }
            }
        }

        // Lateral extent within a 5 cm band on either side of the common station.
        private static (double Left, double Right)? EdgeRange(PavementPhoto p, SurfaceError e, double edge)
        {
            var pc = p.PerspectiveCorrection;
            if (e.StartSection > edge + .05 || e.EndSection < edge - .05) return null;
            if (!e.HasImageOutline) return (e.Left, e.Right);
            var vertices = e.ImageOutline.Select(pc.GetRealPosition).ToArray();
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            void Add(double x) { min = Math.Min(min,x); max = Math.Max(max,x); }
            double y = edge - p.Section;
            for (int i = 0; i < vertices.Length; i++)
            {
                var a = vertices[i]; var b = vertices[(i+1) % vertices.Length];
                if (Math.Abs(a.Y-y) <= .050001) Add(a.X);
                foreach (double cut in new[] { y-.05,y+.05 })
                    if ((a.Y < cut) != (b.Y < cut)) Add(a.X + (b.X-a.X) * (cut-a.Y) / (b.Y-a.Y));
            }
            return min <= max ? (min - pc.PavementWidth/2, max - pc.PavementWidth/2) : null;
        }

        internal DefectLinkForm(Project project, PavementPhoto photo, SurfaceError selected, DefectPart[] candidates)
        {
            Text = "Területi hiba kapcsolása a szelvényhatáron"; Size = new Size(960,640);
            StartPosition = FormStartPosition.CenterParent;
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Padding = new Padding(6) };
            for (int i=0;i<2;i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            grid.RowStyles.Add(new RowStyle()); grid.RowStyles.Add(new RowStyle(SizeType.Percent,100)); grid.RowStyles.Add(new RowStyle());
            grid.Controls.Add(new Label { AutoSize=true, Text=$"Kijelölt hiba · {photo.PhotoFileName}" },0,0);
            grid.Controls.Add(choices,1,0); grid.Controls.Add(left,0,1); grid.Controls.Add(right,1,1);
            left.Image = SectionReview.Preview(project,photo,selected);
            choices.Items.AddRange(candidates);
            choices.SelectedIndexChanged += (_,_) => { var old = right.Image; right.Image = SectionReview.Preview(project,Choice.Photo,Choice.Error); old?.Dispose(); };
            choices.SelectedIndex = 0;
            var ok = new Button { AutoSize=true, Text="Ugyanaz a hiba · kapcsolás", DialogResult=DialogResult.OK };
            var cancel = new Button { AutoSize=true, Text="Mégse", DialogResult=DialogResult.Cancel };
            AppIcons.Set(ok,"Accept"); AppIcons.Set(cancel,"Stop"); grid.Controls.Add(ok,0,2); grid.Controls.Add(cancel,1,2);
            Controls.Add(grid); CancelButton=cancel;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { left.Image?.Dispose(); right.Image?.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
