using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace PaveMetric
{
    internal sealed class FilterPreview : Form
    {
        private readonly PictureBox overlay = ImageBox();
        public FilterPreview(DefectFilters filters, string section)
        {
            Text = section + " · Automatikus hibajelöltek";
            Size = new Size(900, 760); MinimumSize = new Size(620, 420); StartPosition = FormStartPosition.CenterParent;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 2, Padding = new Padding(6) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); Controls.Add(layout);
            var toolbar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
            var cracks = new CheckBox { Text = $"Repedésjelölt · türkiz ({filters.Cracks})", Checked = true, AutoSize = true };
            var holes = new CheckBox { Text = $"Sötét kátyújelölt · narancs ({filters.Potholes})", Checked = true, AutoSize = true };
            var bright = new CheckBox { Text = $"Világos folt · lila ({filters.BrightSpots})", AutoSize = true };
            var save = new Button { AutoSize = true, Text = "Jelölt kép mentése…" };
            AppIcons.Set(save, "Save");
            toolbar.Controls.AddRange(new Control[] { cracks, holes, bright, save });
            layout.Controls.Add(toolbar, 0, 0); layout.SetColumnSpan(toolbar, 2);
            layout.Controls.Add(new Label { Text = "Kalibrált útfelület", AutoSize = true }, 0, 1);
            layout.Controls.Add(new Label { Text = "Szűrőjavaslatok · az átfedés fehér", AutoSize = true }, 1, 1);
            var raw = ImageBox(); raw.Image = filters.Road;
            layout.Controls.Add(raw, 0, 2); layout.Controls.Add(overlay, 1, 2);
            void RefreshImage() { var old = overlay.Image; overlay.Image = filters.Overlay(cracks.Checked, holes.Checked, bright.Checked); old?.Dispose(); }
            cracks.CheckedChanged += (s, e) => RefreshImage(); holes.CheckedChanged += (s, e) => RefreshImage();
            bright.CheckedChanged += (s, e) => RefreshImage();
            save.Click += (s, e) =>
            {
                using var dialog = new SaveFileDialog { Filter = "PNG kép|*.png", FileName = section + "_hibajeloltek.png" };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { overlay.Image.Save(dialog.FileName, ImageFormat.Png); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
                { MessageBox.Show(this, ex.Message, "Képmentés"); }
            };
            RefreshImage();
        }
        private static PictureBox ImageBox() => new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
        protected override void Dispose(bool disposing)
        {
            if (disposing) { var image = overlay.Image; overlay.Image = null; image?.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
