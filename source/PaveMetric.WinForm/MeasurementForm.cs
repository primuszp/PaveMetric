using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace PaveMetric
{
    internal sealed class MeasurementForm : Form
    {
        private readonly Project project, baseline;
        private readonly MeasurementCanvas canvas = new();
        private readonly ComboBox sections = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 95 };
        private readonly ComboBox lines = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 255 };
        private readonly NumericUpDown reference = new() { DecimalPlaces = 3, Minimum = .001m, Maximum = 10000, Value = 1, Width = 77 };
        private readonly Label info = new() { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(6), MaximumSize = new Size(1250, 0) };
        private readonly FlowLayoutPanel commands = Bar();
        private readonly List<(Action Undo, Action Redo)> edits = new();
        private readonly Button crack, check, finish, back, cancel, branch, prev, next, link, remove, undo;
        private RoadMeasurement active, parent;
        private bool pickJunction;
        private double? sharedStation;
        private int index;
        private readonly List<string> comparisonSections = new();
        private PavementPhoto Photo => project.Photos[index];
        private RoadMeasurement Selected => lines.SelectedIndex >= 0 && lines.SelectedIndex < Photo.Measurements.Count
            ? Photo.Measurements[lines.SelectedIndex] : null;
        internal bool HasEdits => edits.Count > 0;
        internal (Action Undo, Action Redo) CaptureEdits()
        {
            // Main-window undo survives the dialog. Retain the operations without its photo and controls.
            var completed = edits.ToArray();
            void UndoAll() { for (int i = completed.Length - 1; i >= 0; i--) completed[i].Undo(); }
            void RedoAll() { foreach (var edit in completed) edit.Redo(); }
            return (UndoAll, RedoAll);
        }

        private static FlowLayoutPanel Bar() => new() { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Padding = new Padding(2) };
        private static Button Add(FlowLayoutPanel row, string label, string icon, Action click)
        {
            var b = new Button { AutoSize = true, Text = label };
            AppIcons.Set(b, icon);
            b.Click += (_, _) => click(); row.Controls.Add(b); return b;
        }

        internal MeasurementForm(Project project, Project baseline = null)
        {
            this.project = project; this.baseline = baseline;
            Text = baseline == null ? "Repedésvonalak és kontrollmérések" : "Értékelések összehasonlítása";
            Size = new Size(1180, 790); MinimumSize = new Size(740, 480);
            StartPosition = FormStartPosition.CenterParent; KeyPreview = true;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle()); layout.RowStyles.Add(new RowStyle());
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle());
            var head = Bar();
            layout.Controls.Add(head, 0, 0); layout.Controls.Add(commands, 0, 1);
            layout.Controls.Add(canvas, 0, 2); layout.Controls.Add(info, 0, 3); Controls.Add(layout);
            head.Controls.Add(new Label { Text = "Szelvény", AutoSize = true, Anchor = AnchorStyles.Left });
            reference.AccessibleName = "Terepi referenciahossz méterben";
            head.Controls.Add(sections);
            var grid = new CheckBox { Text = "Háló", Checked = true, AutoSize = true, Anchor = AnchorStyles.Left };
            head.Controls.Add(grid); grid.CheckedChanged += (_, _) => { canvas.ShowGrid = grid.Checked; canvas.Invalidate(); };
            Add(head, "Teljes kép", "Top", canvas.ResetView);
            if (baseline == null) sections.Items.AddRange(project.Photos.Select(p => (object)p.PhotoFileName).ToArray());
            else
            {
                comparisonSections.AddRange(project.Photos.Concat(baseline.Photos).OrderBy(p => p.Section)
                    .Select(p => p.PhotoFileName).Distinct(StringComparer.OrdinalIgnoreCase));
                sections.Items.AddRange(comparisonSections.ToArray());
            }
            sections.SelectedIndexChanged += (_, _) => OpenSection(sections.SelectedIndex);
            if (baseline == null)
            {
                head.Controls.Add(lines);
                lines.SelectedIndexChanged += (_, _) => { canvas.Selected = Selected; RefreshTools(); };
                Add(head, "Mérések exportja…", "Export", Export);
                crack = Add(commands, "Új repedés", "Detect", () => Begin(MeasurementKind.Crack));
                branch = Add(commands, "Új ág", "Add", () => Begin(MeasurementKind.Crack, Selected));
                prev = Add(commands, "Folytatás előzőn", "Previous", () => Continue(-1));
                next = Add(commands, "Folytatás következőn", "Next", () => Continue(1));
                link = Add(commands, "Meglévő vonalak kapcsolása…", "Layers", LinkExisting);
                commands.Controls.Add(new Label { Text = "Terepi hossz (m)", AutoSize = true, Anchor = AnchorStyles.Left });
                commands.Controls.Add(reference);
                check = Add(commands, "Kétpontos kontroll", "Measure", () => Begin(MeasurementKind.DistanceCheck));
                finish = Add(commands, "Vonal kész", "Accept", Commit);
                back = Add(commands, "Utolsó pont vissza", "Previous", Back);
                cancel = Add(commands, "Rajz elvetése", "Stop", Stop);
                remove = Add(commands, "Kijelölt törlése", "Remove", Remove);
                undo = Add(commands, "Módosítás vissza", "Previous", Undo);
                canvas.Picked += Pick;
                FormClosing += (_, e) =>
                {
                    if (active != null && canvas.DraftPoints.Count > 0 && MessageBox.Show(this,
                        "Elveti a még befejezetlen vonalat?", Text, MessageBoxButtons.YesNo) != DialogResult.Yes) e.Cancel = true;
                };
            }
            else head.Controls.Add(new Label { AutoSize = true, Anchor = AnchorStyles.Left,
                Text = $"Eredeti: {Path.GetFileName(baseline.ProjectFileName)}   |   Aktuális: {Path.GetFileName(project.ProjectFileName)}" });
            sections.SelectedIndex = baseline == null ? Math.Max(0, project.Photos.IndexOf(project.ActualPhoto))
                : Math.Max(0, comparisonSections.IndexOf(project.ActualPhoto?.PhotoFileName));
        }

        internal void FocusReferenceOnOpen()
        {
            Shown += (_, _) =>
            {
                if (!check.Enabled) return;
                reference.Focus();
                reference.Select(0, reference.Text.Length);
                info.Text = "Adja meg a terepen mért hosszt méterben, majd válassza a Kétpontos kontroll gombot.";
            };
        }

        private void OpenSection(int newIndex)
        {
            index = newIndex;
            if (baseline == null) { canvas.ShowPhoto(project, Photo); Reload(); return; }
            string name = comparisonSections[index];
            PavementPhoto Find(Project p) => p.Photos.FirstOrDefault(x => string.Equals(name, x.PhotoFileName, StringComparison.OrdinalIgnoreCase));
            var current = Find(project); var other = Find(baseline);
            canvas.ShowPhoto(project, current, true, other, baseline);
            info.Text = CompareSummary(other, current) + "   ·   Görgő: közös nagyítás. Húzás: közös mozgatás.";
        }

        internal static string CompareSummary(PavementPhoto before, PavementPhoto after)
        {
            if (after == null) return "Ez a szelvény csak az eredeti értékelésben szerepel.";
            if (before == null) return "Ehhez a fotóhoz nincs eredeti értékelés.";
            double? Area(PavementPhoto p) => p.Draft == null && p.PerspectiveCorrection.Normalized && p.PerspectiveCorrection.HasUsableCoordinates
                ? p.Errors.Sum(e => e.GetArea(p.PerspectiveCorrection, p.Section)) : null;
            double? Length(PavementPhoto p) => p.Draft == null && p.PerspectiveCorrection.Normalized && p.PerspectiveCorrection.HasUsableCoordinates
                ? Project.Total(p.Measurements.Where(m => m.Kind == MeasurementKind.Crack).Select(m => (p, m))) : null;
            string Diff(double? a, double? b, string unit) => a.HasValue && b.HasValue
                ? $"{a:F2} → {b:F2} {unit} (Δ {b-a:+0.00;-0.00;0.00})" : "nem mérhető";
            bool HasTrace(PavementPhoto p) => p.Measurements.Any(m => m.Kind == MeasurementKind.Crack);
            string Trace(PavementPhoto p) => !HasTrace(p) ? "nincs vonal" : Length(p) is double m ? $"{m:F2} m" : "nem mérhető";
            string traceChange = HasTrace(before) && HasTrace(after) ? Diff(Length(before), Length(after), "m") : $"{Trace(before)} → {Trace(after)}";
            return $"Hibajelölések: {before.Errors.Count} → {after.Errors.Count} db.   Jelölések területösszege (átfedésekkel): {Diff(Area(before), Area(after), "m²")}.   " +
                $"Berajzolt repedéshossz: {traceChange}.";
        }

        private void Reload(int selection = 0)
        {
            canvas.Selected = null; lines.Items.Clear();
            lines.Items.AddRange(Photo.Measurements.Select(m => (object)m.Caption(Photo)).ToArray());
            if (lines.Items.Count > 0) lines.SelectedIndex = Math.Clamp(selection, 0, lines.Items.Count - 1);
            RefreshTools();
        }

        private void RefreshTools()
        {
            if (crack == null) return;
            bool idle = active == null;
            bool usable = canvas.HasImage && Photo.Draft == null && Photo.PerspectiveCorrection.Normalized &&
                Photo.PerspectiveCorrection.HasUsableCoordinates;
            sections.Enabled = lines.Enabled = idle;
            crack.Enabled = check.Enabled = reference.Enabled = idle && usable;
            branch.Enabled = idle && usable && Selected?.Kind == MeasurementKind.Crack && Selected.Length(Photo).HasValue;
            prev.Enabled = branch.Enabled && Seed(-1) != null;
            next.Enabled = branch.Enabled && Seed(1) != null;
            link.Enabled = branch.Enabled && LinkCandidates().Any();
            remove.Enabled = idle && Selected != null;
            undo.Enabled = idle && edits.Count > 0;
            back.Enabled = !idle && canvas.DraftPoints.Count > 0;
            cancel.Enabled = !idle;
            finish.Enabled = !idle && canvas.DraftPoints.Count >= 2 && active.Kind == MeasurementKind.Crack;
            string controls = "Görgő: nagyítás. Jobb gombbal húzás: mozgatás.";
            if (!usable) info.Text = "A méréshez elérhető fénykép és érvényes, normalizált szelvény szükséges.";
            else if (!idle) info.Text = (pickJunction ? "Kattintson a kijelölt repedés elágazási pontjára."
                : active.Kind == MeasurementKind.DistanceCheck ? $"Jelölje a kalibrálástól független, terepen mért {active.ReferenceMeters:F3} m-es szakasz két végpontját."
                : $"Kattintson a repedés töréspontjaira, majd a Vonal kész gombra. Pontok: {canvas.DraftPoints.Count}.") + " " + controls;
            else if (Selected?.Kind == MeasurementKind.Crack)
            {
                var parts = project.CrackParts(Selected.GroupId).ToList();
                string M(double? value) => value.HasValue ? $"{value:F2} m" : "nem mérhető";
                info.Text = $"{Selected.Caption(Photo)}. Ezen a szelvényen: {M(Project.Total(parts.Where(p => p.Photo == Photo)))}. " +
                    $"Kapcsolt ágak összesen: {M(Project.Total(parts))}. Folytatáshoz a végpont legfeljebb 5 cm-re lehet a közös határtól. " + controls;
            }
            else info.Text = (Selected?.Caption(Photo) ?? "Válasszon mérést, vagy indítson új vonalat.") + "   " + controls;
            if (usable && Photo.PerspectiveCorrection.UsesApproximateRoadDistances)
                info.Text += " Íves szelvény: közelítő távolság szelvény- és keresztirányú koordinátákból.";
            canvas.Invalidate();
        }

        private Pos Seed(int step) => index + step >= 0 && index + step < project.Photos.Count
            ? Selected?.ContinuationStart(Photo, project.Photos[index + step]) : null;

        private void Continue(int step)
        {
            var seed = Seed(step);
            if (seed == null) return;
            var line = Selected;
            int departure = index;
            int selectedLine = lines.SelectedIndex;
            sections.SelectedIndex = index + step;
            if (!canvas.HasImage)
            {
                string missing = Photo.PhotoFileName;
                sections.SelectedIndex = departure;
                lines.SelectedIndex = selectedLine;
                info.Text = $"A folytatáshoz szükséges fotó nem olvasható: {missing}.";
                return;
            }
            Begin(MeasurementKind.Crack);
            active.GroupId = line.GroupId;
            sharedStation = step > 0 ? 0 : Photo.PerspectiveCorrection.Length;
            canvas.DraftPoints.Add(seed);
            RefreshTools();
            info.Text = "A közös szelvényhatár becsült csatlakozási pontja zöld. Ellenőrizze a fotón; az Utolsó pont vissza gombbal újra kijelölheti.";
        }

        private IEnumerable<(PavementPhoto Photo, RoadMeasurement Line)> LinkCandidates()
        {
            foreach (int i in new[] { index - 1, index + 1 })
                if (i >= 0 && i < project.Photos.Count)
                    foreach (var other in project.Photos[i].Measurements)
                        if (Selected?.CanLink(Photo, project.Photos[i], other) == true)
                            yield return (project.Photos[i], other);
        }

        private void LinkExisting()
        {
            var candidates = LinkCandidates().ToList();
            if (candidates.Count == 0) return;
            using var dialog = new Form { Text = "Kapcsolás a szomszéd szelvényen", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(490, 170) };
            var box = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8) };
            box.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(460, 0), Text =
                "Válassza ki ugyanannak a repedésnek a folytatását. A listában a határtól 5 cm-en belül végződő, oldalirányban legfeljebb 30 cm-re eső vonalak láthatók." });
            var choices = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 435 };
            choices.Items.AddRange(candidates.Select(c => (object)(c.Photo.PhotoFileName + " · " + c.Line.Caption(c.Photo))).ToArray());
            choices.SelectedIndex = 0; box.Controls.Add(choices);
            Add(box, "Kapcsolás", "Accept", () => dialog.DialogResult = DialogResult.OK);
            Add(box, "Mégse", "Stop", () => dialog.DialogResult = DialogResult.Cancel);
            dialog.Controls.Add(box);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            string keep = Selected.GroupId, replace = candidates[choices.SelectedIndex].Line.GroupId;
            var members = project.CrackParts(replace).ToList();
            void Set(string id) { foreach (var part in members) part.Line.GroupId = id; }
            Set(keep); edits.Add((() => Set(replace), () => Set(keep))); Reload(lines.SelectedIndex);
        }

        private void Begin(MeasurementKind kind, RoadMeasurement junction = null)
        {
            active = new() { Kind = kind, GroupId = kind == MeasurementKind.Crack ? junction?.GroupId ?? Guid.NewGuid().ToString("N") : null,
                ReferenceMeters = kind == MeasurementKind.DistanceCheck ? (double)reference.Value : 0 };
            parent = junction; pickJunction = junction != null; canvas.DraftPoints.Clear(); RefreshTools();
        }

        private void Pick(Pos point)
        {
            if (active == null) return;
            if (pickJunction)
            {
                var nearest = canvas.NearestPoint(parent.Pixels, point);
                if (nearest == null) { info.Text = "Kattintson közelebb a kijelölt repedés vonalához."; return; }
                point = nearest;
            }
            if (sharedStation.HasValue && canvas.DraftPoints.Count == 0)
            {
                var pc = Photo.PerspectiveCorrection;
                var real = pc.GetRealPosition(point);
                if (Math.Abs(real.Y - sharedStation.Value) > .05)
                { info.Text = "A folytatás első pontját a közös szelvényhatáron jelölje ki."; return; }
                point = pc.GetScreenPosition(new Pos(real.X, sharedStation.Value));
            }
            if (!RoadMeasurement.IsInside(Photo.PerspectiveCorrection, point))
            { info.Text = "A pont a kalibrált burkolaton kívül esik. Jelölje ki újra."; return; }
            if (canvas.DraftPoints.LastOrDefault() is Pos last && Math.Abs(last.X - point.X) + Math.Abs(last.Y - point.Y) < .5) return;
            pickJunction = false;
            canvas.DraftPoints.Add(point); RefreshTools();
            if (active.Kind == MeasurementKind.DistanceCheck && canvas.DraftPoints.Count == 2) Commit();
        }

        private void Back()
        {
            if (canvas.DraftPoints.Count == 0) return;
            canvas.DraftPoints.RemoveAt(canvas.DraftPoints.Count - 1);
            pickJunction = parent != null && canvas.DraftPoints.Count == 0; RefreshTools();
        }

        private void Stop() { sharedStation = null; active = null; parent = null; pickJunction = false; canvas.DraftPoints.Clear(); RefreshTools(); }

        private void Commit()
        {
            if (active == null || canvas.DraftPoints.Count < 2) return;
            active.Pixels = canvas.DraftPoints.ToList();
            if (!active.Length(Photo).HasValue) { info.Text = "A pontokból nem számítható érvényes hossz."; return; }
            var line = active; var photo = Photo;
            Change(photo, line, true);
            Stop(); Reload(photo.Measurements.IndexOf(line));
        }
        private void Remove()
        {
            if (Selected == null) return;
            Change(Photo, Selected, false); Reload();
        }
        private void Change(PavementPhoto p, RoadMeasurement line, bool add)
        {
            int at = add ? p.Measurements.Count : p.Measurements.IndexOf(line);
            var old = p.Assessment;
            void Apply(bool forward)
            {
                if (forward == add) p.Measurements.Insert(at, line); else p.Measurements.Remove(line);
                if (line.Kind == MeasurementKind.Crack) p.Assessment = forward ? AssessmentState.InProgress : old;
            }
            Apply(true); edits.Add((() => Apply(false), () => Apply(true)));
        }
        private void Undo()
        {
            if (edits.Count == 0) return;
            edits[^1].Undo(); edits.RemoveAt(edits.Count - 1); Reload();
        }
        private void Export()
        {
            using var dlg = new SaveFileDialog { Filter = "Tabulátoros mérési jegyzék (*.tsv)|*.tsv", FileName = "Meresek.tsv" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try { project.ExportMeasurements(dlg.FileName); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.Show(this, ex.Message, Text); }
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (active != null)
            {
                if (keyData == Keys.Back) { Back(); return true; }
                if (keyData == Keys.Escape) { Stop(); return true; }
                if (keyData == Keys.Enter && finish.Enabled) { Commit(); return true; }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
