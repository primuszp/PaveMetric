using System;
using System.Globalization;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace PaveMetric
{
    public partial class RenameForm : Form
    {
        private string _sourcePath;
        private string _targetPath;

        public RenameForm()
        {
            InitializeComponent();
            Theme.Apply(this);
            AppIcons.Set(buttonSourcePath, "Folder"); AppIcons.Set(buttonTargetPath, "Folder"); AppIcons.Set(buttonRename, "Rename");
        }

        private void buttonSourcePath_Click(object sender, EventArgs e)
        {
            using (var fbd = new FolderBrowserDialog())
            {
                var result = fbd.ShowDialog();

                if (result == DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
                {
                    _sourcePath = fbd.SelectedPath;
                    labelSourcePath.Text = _sourcePath;
                }
            }
        }

        private void buttonTargetPath_Click(object sender, EventArgs e)
        {
            using (var fbd = new FolderBrowserDialog())
            {
                var result = fbd.ShowDialog();

                if (result == DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
                {
                    _targetPath = fbd.SelectedPath;
                    labelTargetPath.Text = _targetPath;
                }
            }
        }

        internal static int CopyPhotos(string source, string target, string format, double start, double step)
        {
            if (!Directory.Exists(source) || !Directory.Exists(target))
                throw new ArgumentException("Válasszon forrás- és célmappát.");
            if (!double.IsFinite(start) || !double.IsFinite(step) || step <= 0 || string.IsNullOrWhiteSpace(format))
                throw new ArgumentException("Adjon meg érvényes kezdőszelvényt, pozitív lépésközt és fájlnévformátumot.");
            var files = Directory.EnumerateFiles(source)
                .Where(f => string.Equals(Path.GetExtension(f), ".jpg", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetExtension(f), ".jpeg", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
            if (files.Length == 0) throw new ArgumentException("A forrásmappában nincs JPEG-fotó.");
            var plan = new List<(string Source, string Target)>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files.Length; i++)
            {
                double station = start + i * step;
                string name = station.ToString(format, CultureInfo.InvariantCulture);
                if (!double.IsFinite(station) || name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new ArgumentException("A formátum érvénytelen fájlnevet eredményez.");
                string destination = Path.Combine(target, name + ".jpg");
                if (!names.Add(destination) || File.Exists(destination))
                    throw new IOException("Ütköző célfájlnév: " + destination);
                plan.Add((files[i], destination));
            }
            int copied = 0;
            foreach (var item in plan)
            {
                string temporary = Path.Combine(target, Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.Copy(item.Source, temporary);
                    File.Move(temporary, item.Target);
                    copied++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new IOException($"Elkészült {copied} / {plan.Count} kép. {ex.Message}", ex);
                }
                finally { File.Delete(temporary); }
            }
            return copied;
        }

        private void buttonRename_Click(object sender, EventArgs e)
        {
            try
            {
                if (!MainForm.TryParseDouble(textBoxStart.Text, out double start)
                    || !MainForm.TryParseDouble(textBoxDelta.Text, out double step))
                    throw new ArgumentException("A kezdőszelvény és a lépésköz szám legyen.");
                int count = CopyPhotos(_sourcePath, _targetPath, textBoxFormat.Text, start, step);
                MessageBox.Show(this, $"{count} fotó elkészült a célmappában.", "Fotók átnevezése");
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or FormatException)
            {
                MessageBox.Show(this, ex.Message, "Fotók átnevezése", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
