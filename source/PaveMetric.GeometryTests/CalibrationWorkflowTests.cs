using PaveMetric;
using System.Drawing;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Forms;

internal static class CalibrationWorkflowTests
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, Private)!.GetValue(target)!;
    private static object? Call(object target, string name, params object[] args) =>
        target.GetType().GetMethod(name, Private)!.Invoke(target, args);
    private static void Check(bool ok, string detail) { if (!ok) throw new InvalidOperationException(detail); }

    internal static void Run()
    {
        Exception? error = null;
        var thread = new Thread(() => { try { TryWorkflows(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        Console.WriteLine("96 calibration input sequences, draft persistence, undo, scale, crossed edges, limits and file handling passed.");
    }

    private static void CheckBulkDimensions()
    {
        var project = new Project();
        project.AddPhoto("8+40");
        var photo = project.Photos[0];
        photo.PerspectiveCorrection.NormalizeCurved([new(10,310),new(10,10)], [new(210,310),new(210,10)], 3, 2);
        photo.PerspectiveCorrection.RowCount = 4;
        photo.PerspectiveCorrection.ColCount = 5;
        photo.Assessment = AssessmentState.Closed;
        var error = new SurfaceError { StartSection = 840.5, EndSection = 842, Left = -.5, Right = .5 };
        photo.Errors.Add(error);
        var plan = typeof(MainForm).GetMethod("PlanDimensions", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? Plan(double length, double width, int rows, int cols, out string? reason)
        {
            object?[] args = [photo, length, width, length.ToString(), width.ToString(), rows, cols, null];
            var op = plan.Invoke(null, args);
            reason = args[^1] as string;
            return op;
        }
        void Apply(object operation, string method) => ((Action)operation.GetType().GetProperty(method)!.GetValue(operation)!)();
        var before = project.ContentStamp();
        var change = Plan(6,4,8,7,out var problem);
        Check(change != null && problem == null && before.SequenceEqual(project.ContentStamp()), "Bulk preview modified calibrated data.");
        Apply(change!, "Redo");
        var after = project.ContentStamp();
        Check(photo.Assessment == AssessmentState.InProgress && photo.Errors[0] == error && error.ImageOutline?.Count > 0,
            "Bulk reprojection lost the defect identity or assessment.");
        Apply(change!, "Undo");
        Check(before.SequenceEqual(project.ContentStamp()), "Bulk undo did not restore original geometry, grid, assessment and errors.");
        Apply(change!, "Redo");
        Check(after.SequenceEqual(project.ContentStamp()), "Bulk redo differs from the accepted result.");
        Check(Plan(6,4,8,7,out problem) == null && problem == null, "Identical settings counted as a change.");
        photo.Draft = new CalibrationDraft { LengthText = "5", WidthText = "4" };
        before = project.ContentStamp();
        change = Plan(7,3,2,2,out problem);
        Apply(change!, "Redo");
        Check(photo.Draft.LengthText == "7" && photo.PerspectiveCorrection.Length == 6, "Bulk draft lost its accepted dimensions.");
        Apply(change!, "Undo");
        Check(before.SequenceEqual(project.ContentStamp()), "Bulk undo did not restore pending draft text.");
        photo.Draft = null;
        photo.PerspectiveCorrection.Normalized = false;
        before = project.ContentStamp();
        Check(Plan(7,3,2,2,out problem) == null && problem != null && before.SequenceEqual(project.ContentStamp()),
            "Ineligible section accepted or mutated by the preview.");
        photo.PerspectiveCorrection = new PerspectiveCorrection();
        before = project.ContentStamp();
        change = Plan(10,3,20,24,out problem);
        Apply(change!, "Redo"); Apply(change!, "Undo");
        Check(before.SequenceEqual(project.ContentStamp()), "Bulk undo failed on uncalibrated photo.");
    }

    private static void TryWorkflows()
    {
        CheckBulkDimensions();
        using var main = new MainForm();
        Call(main, "MainForm_Load", main, EventArgs.Empty);
        var project = Field<Project>(main, "_project");
        var area = Field<DrawingArea>(main, "drawingArea");
        var picker = Field<ToolStripComboBox>(main, "combo_Section");
        var folder = Directory.CreateTempSubdirectory("PaveCalibration-");
        try
        {
            using (var bitmap = new Bitmap(220, 180))
                bitmap.Save(Path.Combine(folder.FullName, "0+00.jpg"), System.Drawing.Imaging.ImageFormat.Jpeg);
            File.WriteAllText(Path.Combine(folder.FullName, "0+20.jpg"), "Damaged JPEG");
            project.ProjectPath = folder.FullName;
            foreach (string name in new[] { "0+00", "0+10", "0+20" }) project.AddPhoto(name);
            Call(main, "UpdateControls");
            var photo = project.ActualPhoto;
            void Click(int x, int y)
            {
                var mouse = new MouseEventArgs(MouseButtons.Left, 1, x, y, 0);
                Call(area, "DrawingArea_MouseDown", area, mouse);
                Call(area, "DrawingArea_MouseUp", area, mouse);
            }
            void Pick(int tool, bool reverse)
            {
                area.Command = tool;
                if (tool <= 2) { Click(90, tool == 1 ? 35 : 145); return; }
                int left = tool == 3 ? 34 : 174, far = tool == 3 ? 64 : 152;
                if (reverse) { Click(far, 70); Click(left, 130); }
                else { Click(left, 130); Click(far, 70); }
            }
            bool Normalize() => (bool)Call(main, "Normalize")!;
            for (int a = 1; a <= 4; a++)
            for (int b = 1; b <= 4; b++)
            for (int c = 1; c <= 4; c++)
            {
                if (a == b || a == c || b == c) continue;
                int d = 10 - a - b - c;
                foreach (bool reverseLeft in new[] { false, true })
                foreach (bool reverseRight in new[] { false, true })
                {
                    photo.PerspectiveCorrection = new() { PavementWidth = 4, Length = 10 };
                    photo.Draft = null;
                    Call(main, "UpdateDrawing"); area.ResetView();
                    Check(!Normalize(), "An empty section was accepted.");
                    foreach (int tool in new[] { a, b, c, d }) Pick(tool, tool == 3 ? reverseLeft : reverseRight);
                    Check(Normalize(), $"Failed order {a},{b},{c},{d}, left {reverseLeft}, right {reverseRight}");
                    var pc = photo.PerspectiveCorrection;
                    Check(pc.Normalized && photo.Draft == null && Math.Abs(pc.LeftEdge.P0.X - 26.5) < 1e-8
                        && Math.Abs(pc.RightEdge.P1.Y - 35) < 1e-8, "Corners differ from analytical intersections.");
                }
            }

            var error = new SurfaceError { Left = -.5, Right = .7, StartSection = 2, EndSection = 8, ErrorCode = 12 };
            photo.Errors.Add(error);
            var original = photo.PerspectiveCorrection;
            var footprint = error.GetImageOutline(original, photo.Section);
            var pivot = (Pos)Call(area, "GetBoundaryPivot", 0)!;
            int x = (int)Math.Round(pivot.X), y = (int)Math.Round(pivot.Y);
            var tiltStart = new MouseEventArgs(MouseButtons.Left, 1, x, y, 0);
            var tiltEnd = new MouseEventArgs(MouseButtons.Left, 1, x, y + 20, 0);
            Call(area, "DrawingArea_MouseDown", area, tiltStart);
            Call(area, "DrawingArea_MouseMove", area, tiltEnd);
            Check(Math.Abs(area.Lines[0].P1.Y - area.Lines[0].P0.Y) > 1, "Tilt gesture missed its handle.");
            area.CancelActiveEdit();
            Check(original.Normalized && photo.Draft == null && Math.Abs(area.Lines[0].P0.Y - 35) < 1e-8,
                "Escape during a tilt failed to restore the accepted cross-section.");
            area.Command = 3; Click(1, 1);
            Check(!Normalize() && original.Normalized, "A half-finished edge must block normalization.");
            area.Command = 0;
            Check(original.Normalized && photo.Draft == null, "Cancelling a one-click edge must not change the grid.");
            area.Command = 1; Click(80, 28);
            Check(!original.Normalized && photo.Draft?.Boundaries[0].P0.Y == 28, "Dirty boundary must persist.");
            Call(main, "Undo"); Check(original.Normalized && photo.Draft == null, "Undo the entire boundary edit.");
            Call(main, "Redo"); Check(!original.Normalized && photo.Draft != null, "Redo must restore draft.");
            Field<TextBox>(main,"textBox_PavementWidth").Text = "4,25";
            string file = Path.Combine(folder.CreateSubdirectory("projects").FullName, "work.ppr");
            project.Save(file);
            var reopened = Project.Open(file);
            var draft = reopened.ActualPhoto.Draft!;
            Check(draft.WidthText == "4,25" && draft.Boundaries[0].P0.Y == 28 && reopened.ActualPhoto.Errors.Count == 1,
                "The saved draft lost its edit.");
            Check(reopened.ProjectPath == project.ProjectPath && File.Exists(Path.Combine(reopened.ProjectPath, "0+00.jpg")),
                "Save As to another folder broke photo links.");
            typeof(MainForm).GetField("_project", Private)!.SetValue(main, reopened);
            Call(main, "UpdateControls");
            Check(area.Photo != null && Normalize() && reopened.ActualPhoto.PerspectiveCorrection.PavementWidth == 4.25,
                "Could not re-normalize the restored project in the editor.");
            typeof(MainForm).GetField("_project", Private)!.SetValue(main, project);
            Call(main, "UpdateControls");
            foreach (int index in new[] { 1, 2 })
            {
                picker.SelectedIndex = index;
                Check(area.Photo == null && !Field<ToolStripButton>(main,"button_Normalize").Enabled, "Missing/corrupt JPEG should disable calibration.");
            }
            picker.SelectedIndex = 0;
            Check(area.Lines[0].P0.Y == 28 && Field<TextBox>(main,"textBox_PavementWidth").Text == "4,25",
                "Switching photos discarded a draft.");
            Check(Normalize() && photo.PerspectiveCorrection.PavementWidth == 4.25, "Draft must re-normalize.");
            Check(footprint.Zip(error.GetImageOutline(photo.PerspectiveCorrection, 0)).All(p=>p.First.X==p.Second.X && p.First.Y==p.Second.Y),
                "A pending edit moved a previous photo defect.");
            Call(main, "ScaleSection", 2d);
            Check(photo.PerspectiveCorrection.PavementWidth == 8.5 && error.HasImageOutline, "Scale must reproject.");
            Call(main,"Undo"); Check(photo.PerspectiveCorrection.PavementWidth == 4.25, "Undo scale.");
            CheckAnchorWorkflows(main, area, photo, project, folder.FullName);
            var invalid = new PerspectiveCorrection();
            invalid.NormalizeCurved([new(5,100),new(95,55),new(20,10)], [new(90,100),new(10,55),new(80,10)],10,4);
            Check(!invalid.Normalized, "Crossing edges with three control points were accepted.");
            photo.PerspectiveCorrection.RowCount = int.MaxValue;
            Call(main, "UpdateDrawing");
            Check(photo.PerspectiveCorrection.RowCount == (int)Field<NumericUpDown>(main, "numericUpDown_Row").Maximum,
                "Corrupt grid count reached the renderer.");
            using (var source = new Bitmap(220,180))
            {
                var longRoad = photo.PerspectiveCorrection.WithDimensions(1e8, 1);
                using var raster = longRoad.CreateTopView(source);
                Check(raster == null, "An excessively narrow top view was rendered.");
            }
            string log = Path.Combine(folder.FullName, "errors.log");
            File.WriteAllText(log, "  0 5 1 1 1\n5 5 1 1 1\n7 5 4 1 1");
            int prior = photo.Errors.Count;
            try { project.ImportFRODO(log); throw new Exception("Invalid FRODO input accepted."); }
            catch (InvalidDataException ex) { Check(ex.Message.Contains("3."), "Missing import error line."); }
            Check(photo.Errors.Count == prior, "Bad import partially changed the section.");
            File.WriteAllText(log, "  0 5 1 1 1\n\n5 5 1 1 1");
            project.ImportFRODO(log);
            Check(photo.Errors.Count == prior + 1, "Valid FRODO interval with whitespace lost.");
            var survey = new Project();
            survey.AddPhoto("0+00");
            survey.Photos[0].PerspectiveCorrection.Length = 10;
            survey.ImportFRODO(log);
            var firstPhoto = survey.Photos[0];
            Check(firstPhoto.Errors.Single().SurveyCoordinatesOnly, "Survey interval has no previous photo footprint.");
            Check(firstPhoto.TryReplaceCorrection(photo.PerspectiveCorrection.WithDimensions(10, 4), out string reason), reason);
            Check(!firstPhoto.Errors[0].HasImageOutline && firstPhoto.Errors[0].Anchor == DefectAnchor.Road
                && Math.Abs(firstPhoto.Errors[0].EndSection - 5) < 1e-8, "First calibration moved the survey interval.");
            photo.PerspectiveCorrection = new PerspectiveCorrection { Normalized = true };
            Call(main, "UpdateDrawing");
            Check(!photo.PerspectiveCorrection.Normalized && !Field<ToolStripButton>(main, "button_ToggleView").Enabled,
                "An unusable calibration from a project file enabled top view.");
            var target = folder.CreateSubdirectory("renamed");
            Check(RenameForm.CopyPhotos(folder.FullName, target.FullName, "0+00", 0, 10) == 2, "Rename must skip non-JPEG files.");
            try { RenameForm.CopyPhotos(folder.FullName,target.FullName,"0+00",0,10); throw new Exception("Rename overwrote a file."); }
            catch (IOException) { }
        }
        finally
        {
            area.Photo = null;
            Field<Bitmap?>(main,"_perspectiveBitmap")?.Dispose();
            Field<Bitmap?>(main,"_topViewBitmap")?.Dispose();
            Field<Bitmap?>(main,"_prefetchBitmap")?.Dispose();
            Field<Form>(main, "_errorTypeToolbox").Dispose();
            folder.Delete(true);
        }
    }

    private static void CheckAnchorWorkflows(MainForm main, DrawingArea area, PavementPhoto photo, Project project, string folder)
    {
        area.Command = 0;
        area.ResetView();
        var layer = Field<ErrorLayerGroup>(main, "errorLayerGroup").ErrorLayers.First(l => l.ErrorCode == 12);
        var selector = Field<ComboBox>(main, "anchorPicker");
        void Choose(DefectAnchor mode)
        {
            selector.SelectedIndex = (int)mode;
            Call(main, "CommitAnchorChoice");
        }
        void Mark() => Call(main, "ErrorLayer_OnActionButtonClick", layer, EventArgs.Empty);
        void Mouse(string eventName, int x, int y, int clicks = 1) =>
            Call(area, eventName, area, new MouseEventArgs(MouseButtons.Left, clicks, x, y, 0));
        void Point(int x, int y)
        {
            Mouse("DrawingArea_MouseDown", x, y);
            Mouse("DrawingArea_MouseUp", x, y);
        }
        var originalState = project.ContentStamp();
        int initial = photo.Errors.Count;
        Mark();
        Point(80, 68); Point(97, 88); Point(80, 88); Point(97, 68);
        area.FinishOutline();
        Check(photo.Errors.Count == initial, "A self-intersecting outline was accepted.");
        area.RemoveOutlineVertex();
        Mouse("DrawingArea_MouseDown", 80, 88, 2);
        Mouse("DrawingArea_MouseUp", 80, 88, 2);
        var traced = photo.Errors.Last();
        Check(photo.Errors.Count == initial + 1 && traced.ImageOutline?.Count == 3 && area.OutlineVertexCount == 0,
            "Closing the traced triangle should add exactly one defect.");
        var pixels = traced.ImageOutline!.Select(p => (p.X, p.Y)).ToArray();
        Choose(DefectAnchor.Road);
        Check(traced.Anchor == DefectAnchor.Road && !traced.HasImageOutline, "Selected defect did not change mode.");
        Call(main, "Undo");
        Check(traced.Anchor == DefectAnchor.Photo && traced.ImageOutline!.Select(p => (p.X,p.Y)).SequenceEqual(pixels),
            "Undo lost the traced shape.");
        Choose(DefectAnchor.Road);
        Mark();
        Mouse("DrawingArea_MouseDown", 92, 80);
        Mouse("DrawingArea_MouseUp", 115, 115);
        var band = photo.Errors.Last();
        Check(band.Anchor == DefectAnchor.Road && band != traced, "New road band ignored the selected mode.");
        var metric = (band.Left, band.Right, band.StartSection, band.EndSection);
        var oldPixels = band.GetImageOutline(photo.PerspectiveCorrection, photo.Section).Select(p => (p.X, p.Y)).ToArray();
        Call(main,"ScaleSection",2d);
        Check(metric == (band.Left, band.Right, band.StartSection, band.EndSection)
            && !band.GetImageOutline(photo.PerspectiveCorrection, photo.Section).Select(p => (p.X, p.Y)).SequenceEqual(oldPixels)
            && traced.ImageOutline!.Select(p => (p.X,p.Y)).SequenceEqual(pixels), "Mixed anchors drifted on rescale.");
        var path = Path.Combine(folder, "modes.ppr");
        project.Save(path);
        var restored = Project.Open(path).ActualPhoto;
        Check(restored.Errors.Last().Anchor == DefectAnchor.Road && restored.Errors[^2].HasImageOutline,
            "Saving lost a defect anchor.");
        Check(!originalState.SequenceEqual(project.ContentStamp()), "Project change detection missed the new defects.");
        Call(main, "Undo");
        photo.Errors.Remove(traced);
        photo.Errors.Remove(band);
        area.ClearErrorSelection();
        Choose(DefectAnchor.Photo);
        Mark(); Point(80, 80);
        Call(main, "MainForm_KeyDown", main, new KeyEventArgs(Keys.Escape));
        Check(area.OutlineVertexCount == 0 && photo.Errors.Count == initial, "Escape committed an unfinished trace.");
    }
}
