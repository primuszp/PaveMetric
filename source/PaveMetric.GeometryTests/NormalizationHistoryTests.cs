using PaveMetric;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Forms;

internal static class NormalizationHistoryTests
{
    public static void Run()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunOnUiThread(); } catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        Console.WriteLine("Normalization history: automatic UI reprojection and undo/redo across prior edits passed.");
    }

    private static object Field(object target, string name) => target.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static object? Invoke(object target, string name, params object[] args) => target.GetType()
        .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);

    private static void RunOnUiThread()
    {
        using var main = new MainForm();
        Invoke(main, "MainForm_Load", main, EventArgs.Empty);
        try
        {
            var project = (Project)Field(main, "_project");
            var drawing = (DrawingArea)Field(main, "drawingArea");
            var old = ErrorReprojectionTests.Correction(true);
            var photo = new PavementPhoto { PhotoFileName = "10+00", Section = 1000, PerspectiveCorrection = old };
            var error = new SurfaceError { ErrorCode = 12, Left = -1.5, Right = .75, StartSection = 1002, EndSection = 1008 };
            photo.Errors.Add(error); project.Photos.Add(photo); project.MoveToFirstPhoto(); drawing.PavementPhoto = photo;
            drawing.Lines.Clear();
            drawing.LeftEdgeCurvePoints.AddRange(old.LeftEdgePoints.Select(p => new Pos(p.X, p.Y)));
            drawing.RightEdgeCurvePoints.AddRange(old.RightEdgePoints.Select(p => new Pos(p.X, p.Y)));
            drawing.Lines.Add(new Line { P0 = old.LeftEdge.P1, P1 = old.RightEdge.P1 });
            drawing.Lines.Add(new Line { P0 = old.LeftEdge.P0, P1 = old.RightEdge.P0 });
            drawing.Lines.Add(new Line { P0 = old.LeftEdge.P0, P1 = old.LeftEdge.P1 });
            drawing.Lines.Add(new Line { P0 = old.RightEdge.P0, P1 = old.RightEdge.P1 });
            ((TextBox)Field(main, "textBox_SectionLength")).Text = "10";
            ((TextBox)Field(main, "textBox_PavementWidth")).Text = "4";
            SurfaceError beforeEdit = error.Clone();
            error.Right = .8;
            SurfaceError afterEdit = error.Clone();
            Invoke(main, "RecordOperation", (Action)(() => error.CopyBoundsFrom(beforeEdit)),
                (Action)(() => error.CopyBoundsFrom(afterEdit)));
            Pos[] footprint = error.GetImageOutline(old, photo.Section);
            Check((bool)Invoke(main, "Normalize")!, "UI normalization must succeed.");
            var current = photo.PerspectiveCorrection;
            Check(!ReferenceEquals(old, current) && current.RoadModelVersion == PerspectiveCorrection.CurrentRoadModelVersion && current.Normalized, "New geometry must commit.");
            Check(error.ImageOutline?.Count == footprint.Length, "UI must automatically retain the old footprint.");
            for (int i = 0; i < footprint.Length; i++)
                Check(Math.Abs(footprint[i].X - error.ImageOutline![i].X) < 1e-9
                    && Math.Abs(footprint[i].Y - error.ImageOutline[i].Y) < 1e-9, "UI migration changed the image boundary.");
            // A later edge edit can invalidate the live correction. Redo must restore the
            // captured normalization state rather than this later mutable flag.
            current.Normalized = false;
            Invoke(main, "Undo");
            Check(ReferenceEquals(old, photo.PerspectiveCorrection) && old.Normalized
                && error.ImageOutline == null && error.Right == .8, "Undo must restore the old model and old error bounds.");
            Invoke(main, "Undo");
            Check(error.Right == .75, "Prior edit history must still use its original coordinate system.");
            Invoke(main, "Redo");
            Check(error.Right == .8, "Prior edit redo must remain available.");
            Invoke(main, "Redo");
            Check(ReferenceEquals(current, photo.PerspectiveCorrection) && current.Normalized
                && error.ImageOutline?.Count == footprint.Length, "Redo must restore the complete new normalization state.");
            SurfaceError normalized = error.Clone();
            Check((bool)Invoke(main, "Normalize")!, "Repeated UI normalization must succeed.");
            Check(Math.Abs(error.Left - normalized.Left) < 1e-8 && Math.Abs(error.StartSection - normalized.StartSection) < 1e-8,
                "Repeated UI normalization must not drift.");
            // Switching the checked button off must unlock boundary editing, also
            // when the displayed lines currently belong to the top-view bitmap.
            drawing.TopViewEnabled = true;
            drawing.Lines.Clear();
            for (int i = 0; i < 4; i++) drawing.Lines.Add(new Line { P0 = new Pos(-100, -100), P1 = new Pos(-50, -50) });
            Invoke(main, "button_Normalize_Click", main, EventArgs.Empty);
            Check(!photo.PerspectiveCorrection.Normalized && !drawing.TopViewEnabled,
                "Switching normalization off must return to editable perspective view.");
            Check(!((ToolStripButton)Field(main, "button_Normalize")).Checked
                && !((ToolStripButton)Field(main, "button_ToggleView")).Enabled,
                "Unchecked normalization must disable the stale top view.");
            Check(drawing.Lines.Count == 4 && drawing.Lines[0].P0.X == photo.PerspectiveCorrection.LeftEdge.P1.X,
                "Editing must retain photo-coordinate boundaries, not top-view lines.");
            Check(((ToolStripButton)Field(main, "button_NearDistance")).Enabled
                && ((ToolStripButton)Field(main, "button_FarDistance")).Enabled
                && ((ToolStripButton)Field(main, "button_LeftEdge")).Enabled
                && ((ToolStripButton)Field(main, "button_RightEdge")).Enabled,
                "Every boundary tool must be enabled.");
            Invoke(main, "Undo");
            Check(photo.PerspectiveCorrection.Normalized, "Switching off must be undoable.");
            Invoke(main, "Redo");
            Check(!photo.PerspectiveCorrection.Normalized, "Switching off must be redoable.");
            Invoke(main, "button_NearDistance_Click", main, EventArgs.Empty);
            Check(drawing.Command == 2, "Near boundary must be selectable after switching off.");
            drawing.Command = 0;
            drawing.LeftEdgeCurvePoints[2].X += 1;
            Invoke(main, "button_Normalize_Click", main, EventArgs.Empty);
            Check(photo.PerspectiveCorrection.Normalized && drawing.Lines.Count > 4
                && ((ToolStripButton)Field(main, "button_ToggleView")).Enabled,
                "The next click must rebuild the grid and enable top view.");
            for (int i = 0; i < footprint.Length; i++)
                Check(footprint[i].X == error.ImageOutline![i].X && footprint[i].Y == error.ImageOutline[i].Y,
                    "Switch off, edit and rebuild must preserve defect footprints.");
            CheckTopViewDrawing(main, drawing, photo);
            CheckBoundaryProbe(main, drawing, photo);
        }
        finally { ((Form)Field(main, "_errorTypeToolbox")).Dispose(); }
    }

    private static void CheckTopViewDrawing(MainForm main, DrawingArea drawing, PavementPhoto photo)
    {
        var pc = photo.PerspectiveCorrection;
        using var bitmap = new System.Drawing.Bitmap(101, 201);
        typeof(MainForm).GetField("_topViewBitmap", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(main, bitmap);
        drawing.TopViewEnabled = true;
        drawing.Photo = bitmap;
        drawing.ResetView();
        ((NumericUpDown)Field(main, "numericUpDown_Row")).Value = 7;
        Check(drawing.Lines[0].P0.X == 0 && drawing.Lines[0].P0.Y == 0
            && drawing.Lines[0].P1.X == 100 && drawing.Lines[1].P0.Y == 200,
            "Changing top-view density must keep the grid on the bitmap.");
        void Drag(int x0, int y0, int x1, int y1)
        {
            drawing.Command = 10;
            drawing.ActualError = new SurfaceError { ErrorCode = 18, Anchor = DefectAnchor.Road };
            Invoke(drawing, "DrawingArea_MouseDown", drawing, new MouseEventArgs(MouseButtons.Left, 1, x0, y0, 0));
            Invoke(drawing, "DrawingArea_MouseUp", drawing, new MouseEventArgs(MouseButtons.Left, 1, x1, y1, 0));
        }
        int before = photo.Errors.Count;
        Drag(50, 60, -10, 225);
        var added = photo.Errors.Last();
        Check(photo.Errors.Count == before + 1 && added.ErrorCode == 18 && added.Left == -2
            && Math.Abs(added.Right) < .001 && added.StartSection == photo.Section
            && Math.Abs(added.EndSection - photo.Section - 7) < .03, "Reverse drag must clip and snap at the section boundary.");
        // Drag the selected rectangle from its interior beyond the opposite edges.
        using var layer = new ErrorLayerControl((ErrorLayerGroup)Field(main, "errorLayerGroup")) { ErrorCode = 18, IsVisible = true };
        drawing.ErrorLayers.Add(layer);
        Invoke(drawing, "DrawingArea_MouseDown", drawing, new MouseEventArgs(MouseButtons.Left, 1, 25, 100, 0));
        Invoke(drawing, "DrawingArea_MouseMove", drawing, new MouseEventArgs(MouseButtons.Left, 0, 220, -100, 0));
        Invoke(drawing, "DrawingArea_MouseUp", drawing, new MouseEventArgs(MouseButtons.Left, 1, 220, -100, 0));
        Check(Math.Abs(added.Right - 2) < .001 && Math.Abs(added.EndSection - photo.Section - pc.Length) < .001
            && Math.Abs(added.Right - added.Left - 2) < .001, "Moving must keep size and stop at the pavement edge.");
        drawing.ErrorLayers.Remove(layer);
        Drag(105, 60, 120, 150);
        Check(photo.Errors.Count == before + 1, "Dragging outside the pavement must not create a defect.");
        pc.Normalized = false;
        Drag(10, 20, 60, 120);
        Check(photo.Errors.Count == before + 1, "An uncalibrated photo must reject a new defect.");
        pc.Normalized = true;
        foreach (int delta in new[] { 120, 120, -120 })
        {
            Invoke(drawing, "DrawingArea_MouseWheel", drawing, new MouseEventArgs(MouseButtons.None, 0, 34, 86, delta));
            double scale = (double)Field(drawing, "zoom");
            Check(Math.Abs((double)Field(drawing, "x0") + 34 / scale - 34) < 1e-8
                && Math.Abs((double)Field(drawing, "y0") + 86 / scale - 86) < 1e-8, "Wheel anchor drifted.");
        }
        drawing.Command = 0;
        drawing.SelectError(added);
        var label = (ToolStripStatusLabel)Field(main, "label_Coords");
        Check((label.Text ?? "").Contains("Szelvényhez kötve"), "A grid-aligned selection must identify its origin.");
        Pos[] corners = (Pos[])Invoke(drawing, "GetErrorViewPolygon", added)!;
        Check(corners.Length == 4 && corners[0].Y == corners[1].Y && corners[1].X == corners[2].X,
            "An ordinary rectangle must align directly with top-view axes.");
        var preserved = new SurfaceError { ImageOutline = new[] { new Pos(1, 2), new Pos(2, 2.5), new Pos(2, 3) }
            .Select(pc.GetScreenPosition).ToList() };
        drawing.SelectError(preserved);
        var outline = (Pos[])Invoke(drawing, "GetErrorViewPolygon", preserved)!;
        Check((label.Text ?? "").Contains("Fotóhoz kötve") && outline.Length == 3 && Math.Abs(outline[0].Y - outline[1].Y) > 1,
            "A preserved photo polygon must keep its slant and be identified as such.");
        drawing.Photo = null;
    }

    private static void CheckBoundaryProbe(MainForm form, DrawingArea drawing, PavementPhoto photo)
    {
        var pc = new PerspectiveCorrection();
        pc.NormalizeCurved(new() { new Pos(10, 160), new Pos(10, 20) },
            new() { new Pos(130, 160), new Pos(130, 20) }, 10, 4);
        photo.PerspectiveCorrection = pc;
        using var original = new System.Drawing.Bitmap(161, 181);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(MainForm).GetField("_perspectiveBitmap", flags)!.SetValue(form, original);
        typeof(MainForm).GetField("_topViewBitmap", flags)!.SetValue(form, null);
        drawing.Photo = original;
        drawing.TopViewEnabled = false;
        drawing.SelectError(photo.Errors[0]);
        Invoke(form, "SetTopView", true);
        Check(drawing.TopViewEnabled && ReferenceEquals(drawing.SelectedError, photo.Errors[0]),
            "The same defect must stay selected across views.");
        var menu = (ToolStripDropDownButton)Field(form, "_fitCheck");
        var label = (ToolStripStatusLabel)Field(form, "label_Coords");
        int count = photo.Errors.Count;
        void Click(int x, int y) => Invoke(drawing, "DrawingArea_MouseDown", drawing,
            new MouseEventArgs(MouseButtons.Left, 1, x, y, 0));
        foreach (var (side, x, y) in new[] { (0, 70, 157), (1, 70, 23), (2, 13, 80), (3, 127, 80) })
        {
            menu.DropDownItems[side].PerformClick();
            drawing.ResetView();
            Check(!drawing.TopViewEnabled && drawing.Command == 12, "The fit check must use the source photo.");
            Click(x, y);
            Check((label.Text ?? "").Contains("1 pont") && (label.Text ?? "").Contains(3d.ToString("F1") + " px"),
                "Measured distance must be in source pixels for each boundary.");
        }
        menu.DropDownItems[0].PerformClick();
        Check(photo.FitPoints.Count == 4, "Each boundary keeps its own source pixel.");
        menu.DropDownItems[5].PerformClick();
        drawing.ResetView();
        Click(70, 157);
        Click(70, 156);
        Check((label.Text ?? "").Contains("2 pont") && (label.Text ?? "").Contains(Math.Sqrt(12.5).ToString("F1") + " px"),
            "Reported RMS must include both samples.");
        Click(145, 160);
        Check((label.Text ?? "").Contains("végén túl") && (label.Text ?? "").Contains("2 mért pont"),
            "A point beyond the boundary must not inflate the RMS.");
        Click(-2, 10);
        Check((label.Text ?? "").Contains("2 mért pont"), "Off-image clicks must be ignored.");
        Invoke(form, "MainForm_KeyDown", form, new KeyEventArgs(Keys.Escape));
        Check(drawing.Command == 0 && !(label.Text ?? "").Contains("Esc:") && pc.Normalized && photo.Errors.Count == count,
            "Leaving the fit check must clear the temporary readings and preserve the project.");
        drawing.Photo = null;
        ((System.Drawing.Bitmap)Field(form, "_topViewBitmap")).Dispose();
    }

    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
