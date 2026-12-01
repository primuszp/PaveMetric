using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PaveMetric
{
    public partial class MainForm
    {
        private readonly ToolStripDropDownButton assessmentMenu = new("Értékelés");
        private readonly ToolStripMenuItem filterPreview = new("Repedés- és kátyújelöltek keresése…");
        private readonly ToolStripMenuItem photoFlag = new("Szelvény megjelölése…");
        private readonly ToolStripMenuItem defectFlag = new("Kijelölt hiba megjelölése…");

        private static string StateName(AssessmentState state) => state switch
        {
            AssessmentState.NotStarted => "Nincs értékelve",
            AssessmentState.InProgress => "Folyamatban",
            AssessmentState.Closed => "Lezárva",
            _ => "Megerősítésre vár"
        };

        private void InitializeReviewMenu()
        {
            assessmentMenu.Image = AppIcons.Get("Review"); filterPreview.Image = AppIcons.Get("Detect");
            photoFlag.Image = AppIcons.Get("Flag"); defectFlag.Image = AppIcons.Get("Flag");
            toolStrip1.Items.Insert(toolStrip1.Items.IndexOf(_fitCheck), assessmentMenu);
            foreach (var state in new[] { AssessmentState.NotStarted, AssessmentState.InProgress, AssessmentState.Closed })
            {
                var choice = new ToolStripMenuItem(StateName(state)) { Tag = state,
                    Image = AppIcons.Get(state == AssessmentState.Closed ? "Accept" : state == AssessmentState.InProgress ? "Progress" : "Pending") };
                choice.Click += (s, e) =>
                {
                    var photo = _project.ActualPhoto;
                    var previous = photo.Assessment;
                    if (previous == state) return;
                    photo.Assessment = state;
                    RecordOperation(() => photo.Assessment = previous, () => photo.Assessment = state);
                    RefreshAssessmentMenu();
                };
                assessmentMenu.DropDownItems.Add(choice);
            }
            var nextOpen = new ToolStripMenuItem { Image = AppIcons.Get("Next") };
            nextOpen.Click += (s, e) =>
            {
                int count = _project.Photos.Count;
                int start = _project.Photos.IndexOf(_project.ActualPhoto);
                for (int step = 1; step <= count; step++)
                {
                    int index = (start + step) % count;
                    if (_project.Photos[index].Assessment == AssessmentState.Closed) continue;
                    combo_Section.SelectedIndex = index;
                    break;
                }
            };
            assessmentMenu.DropDownItems.Add(nextOpen);
            assessmentMenu.DropDownItems.Add(new ToolStripSeparator());
            assessmentMenu.DropDownItems.Add(photoFlag);
            assessmentMenu.DropDownItems.Add(defectFlag);
            var linkArea = new ToolStripMenuItem("Kijelölt területi hiba kapcsolása…", AppIcons.Get("Layers"), (_, _) => LinkArea());
            assessmentMenu.DropDownItems.Add(linkArea);
            photoFlag.Click += (s, e) => EditFlag(false);
            defectFlag.Click += (s, e) => EditFlag(true);
            assessmentMenu.DropDownItems.Add("Felülvizsgálati lista és szomszédos fotó…", AppIcons.Get("Review"), (s, e) =>
            {
                using var review = new SectionReview(_project);
                if (review.ShowDialog(this) != DialogResult.OK || review.Selected == null) return;
                combo_Section.SelectedIndex = review.Selected.Index;
                drawingArea.Command = 0;
                if (_perspectiveBitmap != null && _project.ActualPhoto.PerspectiveCorrection.Normalized)
                    drawingArea.SelectError(review.Selected.Error);
            });
            assessmentMenu.DropDownItems.Add("Összehasonlítás eredeti projekttel…", AppIcons.Get("Layers"), (_, _) =>
            {
                using var dlg = new OpenFileDialog { Filter = "PaveMetric projekt (*.ppr)|*.ppr", Title = "Eredeti értékelés kiválasztása",
                    InitialDirectory = _project.ProjectPath };
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    using var comparison = new MeasurementForm(_project, Project.Open(dlg.FileName));
                    comparison.ShowDialog(this);
                }
                catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException or UnauthorizedAccessException)
                { MessageBox.Show(this, ex.GetBaseException().Message, "A projekt nem nyitható meg"); }
            });
            assessmentMenu.DropDownItems.Add(filterPreview);
            filterPreview.Click += (s, e) =>
            {
                var photo = _project.ActualPhoto;
                if (photo?.PerspectiveCorrection.Normalized != true || _perspectiveBitmap == null) return;
                try
                {
                    UseWaitCursor = true;
                    using var filters = new DefectFilters(_perspectiveBitmap, photo.PerspectiveCorrection);
                    UseWaitCursor = false;
                    using var preview = new FilterPreview(filters, photo.PhotoFileName);
                    preview.ShowDialog(this);
                }
                catch (InvalidOperationException ex) { MessageBox.Show(this, ex.Message, "Hibajelöltek keresése"); }
                finally { UseWaitCursor = false; }
            };
            assessmentMenu.DropDownOpening += (s, e) =>
            {
                var photo = _project.ActualPhoto;
                if (photo == null) return;
                foreach (var item in assessmentMenu.DropDownItems)
                    if (item is ToolStripMenuItem { Tag: AssessmentState state } choice)
                    {
                        choice.Checked = photo.Assessment == state;
                        choice.Enabled = state != AssessmentState.Closed || photo.Draft == null && (photo.PerspectiveCorrection.Normalized || photo.Errors.Count > 0);
                    }
                int closed = _project.Photos.Count(p => p.Assessment == AssessmentState.Closed);
                nextOpen.Text = $"Következő lezáratlan szelvény (lezárva {closed}/{_project.Photos.Count})";
                nextOpen.Enabled = closed < _project.Photos.Count;
                filterPreview.Enabled = _perspectiveBitmap != null && photo.PerspectiveCorrection.Normalized;
                photoFlag.Checked = photo.NeedsReview;
                defectFlag.Enabled = drawingArea.SelectedError != null;
                linkArea.Enabled = drawingArea.SelectedError != null && photo.Draft == null && photo.PerspectiveCorrection.Normalized;
                defectFlag.Checked = drawingArea.SelectedError?.NeedsReview == true;
            };
        }

        private readonly ToolStripDropDownButton measurementsMenu = new("Mérések");

        private void InitializeMeasurementsMenu()
        {
            measurementsMenu.Image = AppIcons.Get("Measure");
            measurementsMenu.Overflow = ToolStripItemOverflow.Never;
            toolStrip1.Items.Insert(toolStrip1.Items.IndexOf(button_FarDistance), measurementsMenu);
            var widthMenu = new ToolStripMenuItem("Szélesség kalibrálása (mm)", AppIcons.Get("Measure"));
            measurementsMenu.DropDownItems.Add(widthMenu);
            label_Measure.Text = "Ismert keresztirányú távolság (mm)";
            textBox_MeasureBase.AccessibleName = label_Measure.Text;
            button_Measure.Text = "Végpontok kijelölése";
            widthMenu.DropDownItems.AddRange(new ToolStripItem[] { label_Measure, textBox_MeasureBase, button_Measure });
            toolStrip1.Items.Remove(toolStripSeparator4);
            toolStripSeparator4.Dispose();
            toolStrip1.Items.Remove(labelUnit);
            labelUnit.Dispose();
            measurementsMenu.DropDownItems.Add("Repedéshossz (m)…", AppIcons.Get("Detect"), (_, _) => OpenMeasurements(false));
            measurementsMenu.DropDownItems.Add("Kontrolltávolság (m)…", AppIcons.Get("Measure"), (_, _) => OpenMeasurements(true));
            measurementsMenu.DropDownOpening += (_, _) => widthMenu.Enabled = CanCalibrateWidth;
            // Keep the fit check reachable alongside the grid tools on smaller windows.
            void FitToolbar()
            {
                _fitCheck.DisplayStyle = toolStrip1.ClientSize.Width < 1120 * DeviceDpi / 96
                    ? ToolStripItemDisplayStyle.Image : ToolStripItemDisplayStyle.ImageAndText;
            }
            toolStrip1.SizeChanged += (_, _) => FitToolbar();
            FitToolbar();
        }

        private void OpenMeasurements(bool controlDistance)
        {
            using var form = new MeasurementForm(_project);
            if (controlDistance) form.FocusReferenceOnOpen();
            form.ShowDialog(this);
            if (form.HasEdits)
            {
                var history = form.CaptureEdits();
                RecordOperation(() => { history.Undo(); RefreshAssessmentMenu(); },
                    () => { history.Redo(); RefreshAssessmentMenu(); });
            }
            RefreshAssessmentMenu(); drawingArea.Render();
        }

        private void RefreshAssessmentMenu()
        {
            var photo = _project.ActualPhoto;
            measurementsMenu.Enabled = assessmentMenu.Enabled = photo != null;
            assessmentMenu.Text = photo == null ? "Értékelés" : StateName(photo.Assessment) + (photo.NeedsReview ? " ⚑" : "");
            assessmentMenu.ToolTipText = "Szelvény értékelése · " + assessmentMenu.Text;
        }

        private void RecordDefectOperation(Action undo, Action redo)
        {
            var photo = _project.ActualPhoto;
            var old = photo.Assessment;
            photo.Assessment = AssessmentState.InProgress;
            RecordOperation(() => { undo(); photo.Assessment = old; },
                () => { redo(); photo.Assessment = AssessmentState.InProgress; });
            RefreshAssessmentMenu();
        }

        private void LinkArea()
        {
            var photo = _project.ActualPhoto;
            var error = drawingArea.SelectedError;
            if (error == null) return;
            var candidates = DefectLinkForm.Candidates(_project, photo, error).ToArray();
            if (candidates.Length == 0)
            {
                string group = string.IsNullOrEmpty(error.GroupId) ? "" : $"Kapcsolt azonosító: {error.GroupId}. ";
                MessageBox.Show(this, group + "Nincs további azonos típusú jelölés a szomszéd szelvény közös határán, 30 cm oldalirányú távolságon belül.", "Hibák kapcsolása");
                return;
            }
            using var form = new DefectLinkForm(_project, photo, error, candidates);
            if (form.ShowDialog(this) != DialogResult.OK) return;
            var other = form.Choice.Error;
            string keep = error.GroupId ?? other.GroupId ?? Guid.NewGuid().ToString("N");
            var changed = _project.Photos.SelectMany(p => p.Errors)
                .Where(e => e == other || e == error || other.GroupId != null && e.GroupId == other.GroupId)
                .Select(e => (Error: e, Old: e.GroupId)).ToArray();
            void Apply(bool forward) { foreach (var part in changed) part.Error.GroupId = forward ? keep : part.Old; }
            Apply(true); RecordOperation(() => Apply(false), () => Apply(true));
        }

        private void EditFlag(bool defect)
        {
            var photo = _project.ActualPhoto;
            var error = defect ? drawingArea.SelectedError : null;
            if (photo == null || defect && error == null) return;
            bool oldFlag = error?.NeedsReview ?? photo.NeedsReview;
            string oldNote = error == null ? photo.ReviewNote : error.ReviewNote;
            using var editor = new Form { Text = photo.PhotoFileName + (error == null ? " · Szelvény" : $" · {error.ErrorCode}. hiba"),
                StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(450, 175), MinimizeBox = false, MaximizeBox = false };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(8) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var flag = new CheckBox { Text = "Felülvizsgálandó", Checked = true, AutoSize = true };
            var note = new TextBox { Text = oldNote, Multiline = true, Dock = DockStyle.Fill, MaxLength = 1500 };
            var ok = new Button { Text = "Mentés", DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Mégse", DialogResult = DialogResult.Cancel };
            AppIcons.Set(ok, "Save"); AppIcons.Set(cancel, "Remove");
            var actions = new FlowLayoutPanel { AutoSize = true };
            actions.Controls.AddRange(new Control[] { ok, cancel });
            layout.Controls.Add(flag); layout.Controls.Add(new Label { Text = "Megjegyzés", AutoSize = true });
            layout.Controls.Add(note); layout.Controls.Add(actions); editor.Controls.Add(layout);
            editor.AcceptButton = ok; editor.CancelButton = cancel;
            if (editor.ShowDialog(this) != DialogResult.OK) return;
            void Apply(bool marked, string text)
            {
                if (error == null) { photo.NeedsReview = marked; photo.ReviewNote = text; }
                else { error.NeedsReview = marked; error.ReviewNote = text; }
            }
            bool next = flag.Checked; string message = note.Text.Trim();
            Apply(next, message);
            RecordOperation(() => Apply(oldFlag, oldNote), () => Apply(next, message));
            RefreshAssessmentMenu();
        }
    }
}
