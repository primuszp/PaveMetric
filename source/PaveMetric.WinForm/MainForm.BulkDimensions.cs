using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace PaveMetric
{
    public partial class MainForm
    {
        private void button_ApplyToAll_Click(object sender, EventArgs e)
        {
            if (!ValidateNormalizeInputs(out double length, out double width)) return;
            int rows = (int)numericUpDown_Row.Value, columns = (int)numericUpDown_Col.Value;
            var changes = new List<(PavementPhoto Photo, EditOperation Edit)>();
            var skipped = new List<string>();
            foreach (var photo in _project.Photos)
            {
                var change = PlanDimensions(photo, length, width, textBox_SectionLength.Text,
                    textBox_PavementWidth.Text, rows, columns, out var reason);
                if (reason != null) skipped.Add(photo.PhotoFileName + " – " + reason);
                if (change != null) changes.Add((photo, change));
            }
            string message = $"Szakaszhossz: {length:G} m   ·   Burkolatszélesség: {width:G} m\n" +
                $"Hálókiosztás: {rows} sor × {columns} oszlop\n\n" +
                $"Módosuló szelvények: {changes.Count} / {_project.Photos.Count}.";
            if (skipped.Count > 0) message += $"\nKihagyva: {skipped.Count}.\n" + string.Join("\n", skipped.Take(5)) +
                (skipped.Count > 5 ? $"\n… és további {skipped.Count - 5}." : "");
            if (changes.Count == 0)
            {
                MessageBox.Show(this, message, "Nincs alkalmazható módosítás", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            message += "\n\nA méretváltás újraszámítja az érintett hibák méreteit. Alkalmazza a módosításokat?";
            if (MessageBox.Show(this, message, "Méretek és háló másolása", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            CommitDimensions(changes);
        }

        // Calculate reprojections on detached defects so showing or cancelling the preview is read-only.
        private static EditOperation PlanDimensions(PavementPhoto photo, double length, double width,
            string lengthText, string widthText, int rows, int columns, out string reason)
        {
            reason = null;
            var before = photo.PerspectiveCorrection;
            var after = before;
            var draft = photo.Draft;
            var originalAssessment = photo.Assessment;
            double oldLength = before.Length, oldWidth = before.PavementWidth;
            int oldRows = before.RowCount, oldCols = before.ColCount;
            string oldLengthText = draft?.LengthText, oldWidthText = draft?.WidthText;
            bool resize = (draft == null || !before.HasUsableCoordinates) && (oldLength != length || oldWidth != width);
            bool changeDraft = draft != null && (oldLengthText != lengthText || oldWidthText != widthText);
            if (!resize && !changeDraft && rows == oldRows && columns == oldCols) return null;

            SurfaceError[] original = null, projected = null;
            if (resize && draft == null && before.HasUsableCoordinates)
            {
                var staged = new PavementPhoto { Section = photo.Section, PerspectiveCorrection = before };
                original = photo.Errors.Select(e => e.Clone()).ToArray();
                staged.Errors.AddRange(original.Select(e => e.Clone()));
                after = before.WithDimensions(length, width);
                if (!before.Normalized || !staged.TryReplaceCorrection(after, out reason))
                {
                    reason ??= "A szelvényt előbb normalizálni kell.";
                    return null;
                }
                projected = staged.Errors.ToArray();
            }

            var defects = projected == null ? null : photo.Errors.ToArray();
            void Apply(bool forward)
            {
                var pc = photo.PerspectiveCorrection = forward ? after : before;
                if (resize && before == after)
                {
                    pc.Length = forward ? length : oldLength;
                    pc.PavementWidth = forward ? width : oldWidth;
                }
                if (original != null)
                    for (int i = 0; i < defects.Length; i++)
                        defects[i].CopyBoundsFrom(forward ? projected[i] : original[i]);
                if (changeDraft)
                {
                    draft.LengthText = forward ? lengthText : oldLengthText;
                    draft.WidthText = forward ? widthText : oldWidthText;
                }
                pc.RowCount = forward ? rows : oldRows;
                pc.ColCount = forward ? columns : oldCols;
                if (resize && draft == null && originalAssessment == AssessmentState.Closed)
                    photo.Assessment = forward ? AssessmentState.InProgress : originalAssessment;
            }
            return new EditOperation(() => Apply(false), () => Apply(true));
        }

        private void CommitDimensions(List<(PavementPhoto Photo, EditOperation Edit)> changes)
        {
            void Apply(bool forward)
            {
                foreach (var change in changes)
                    if (forward) change.Edit.Redo(); else change.Edit.Undo();
                if (changes.Any(change => change.Photo == _project.ActualPhoto)) UpdateDrawing();
            }
            Apply(true);
            _undoStack.Push(new EditOperation(() => Apply(false), () => Apply(true)) { AcrossSections = true });
            _redoStack.Clear();
        }
    }
}
