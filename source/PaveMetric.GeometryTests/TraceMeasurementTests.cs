using PaveMetric;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

internal static class TraceMeasurementTests
{
    static void Check(bool ok, string detail) { if (!ok) throw new InvalidOperationException(detail); }
    static void Close(double? value, double expected) => Check(value.HasValue && Math.Abs(value.Value - expected) < .00001,
        $"Expected {expected}, measured {value}.");

    private static void CheckPhotoSwitch(Project project, PavementPhoto first, PavementPhoto second)
    {
        using var canvas = new MeasurementCanvas { Size = new Size(440, 320), ShowGrid = false };
        using var frame = new Bitmap(440, 320);
        Color Pixel(int x, int y)
        {
            canvas.DrawToBitmap(frame, canvas.ClientRectangle);
            return frame.GetPixel(x, y);
        }
        canvas.ShowPhoto(project, first, true, first, project);
        Check(Pixel(110, 150).R > 245 && Pixel(330, 150).R > 245, "Comparison panes must share the same photo.");
        canvas.ShowPhoto(project, second);
        Check(Pixel(220, 150).B > 245, "Photo switch reused previous backdrop.");
        canvas.Size = new Size(220, 160);
        Check(Pixel(110, 80).B > 245 && Pixel(10, 80).ToArgb() == canvas.BackColor.ToArgb(), "Resize left a stale image transform.");
        canvas.ShowPhoto(project, new PavementPhoto { PhotoFileName = "missing" });
        Check(!canvas.HasImage && Pixel(5, 5).ToArgb() == canvas.BackColor.ToArgb(), "Missing photo retained a previous frame.");
    }

    internal static void Run()
    {
        var folder = Directory.CreateTempSubdirectory("PaveTrace-");
        try
        {
            var project = new Project { ProjectPath = folder.FullName };
            foreach (var name in new[] { "0+00", "0+03" })
            {
                project.AddPhoto(name);
                var p = project.Photos.Last();
                p.PerspectiveCorrection.NormalizeCurved([new(10,310),new(10,10)], [new(210,310),new(210,10)], 3, 2);
                using var bitmap = new Bitmap(220,320);
                using (var g = Graphics.FromImage(bitmap)) g.Clear(name == "0+00" ? Color.Red : Color.Blue);
                bitmap.Save(Path.Combine(folder.FullName, name + ".jpg"), System.Drawing.Imaging.ImageFormat.Jpeg);
            }
            project.MoveToFirstPhoto();
            var a = project.ActualPhoto; var b = project.Photos.Last(); var pc = a.PerspectiveCorrection;
            CheckPhotoSwitch(project, a, b);
            Pos P(double x, double y) => pc.GetScreenPosition(new Pos(x, y));
            var crack = new RoadMeasurement { GroupId = "group", Pixels = [P(.2,1), P(.8,1.8), P(.8,3)] };
            var check = new RoadMeasurement { Kind = MeasurementKind.DistanceCheck, Pixels = [P(.2,1), P(.8,1.8)], ReferenceMeters = .98 };
            a.Measurements.AddRange([crack, check]);
            Close(crack.Length(a), 2.2); Close(check.Length(a), 1); Close(check.DifferenceCm(a), 2);
            var join = crack.ContinuationStart(a,b); Check(join != null,"Missing shared boundary.");
            var part = new RoadMeasurement { GroupId = "other", Pixels = [join!, P(.8,1)] };
            Check(crack.CanLink(a,b,part), "Matching existing traces must link.");
            b.Measurements.Add(part); part.GroupId = "group";
            Close(Project.Total(project.CrackParts("group")), 3.2);
            a.Draft = new CalibrationDraft(); Check(Project.Total(project.CrackParts("group")) == null, "Draft leaked partial totals.");
            a.Draft = null;
            var outside = new RoadMeasurement { Pixels = [P(0,0), new(-70,-80)] };
            Check(outside.Length(a) == null, "Outside road section accepted.");
            b.Section = 4; Check(crack.ContinuationStart(a,b) == null, "Gap treated as contiguous."); b.Section = 3;
            string file = Path.Combine(folder.FullName,"test.ppr"), export = Path.Combine(folder.FullName,"report.tsv");
            project.Save(file); var loaded = Project.Open(file);
            Close(Project.Total(loaded.CrackParts("group")),3.2); Close(loaded.ActualPhoto.Measurements[1].DifferenceCm(loaded.ActualPhoto),2);
            project.ExportMeasurements(export); Check(File.ReadAllLines(export).Length == 7, "Missing measurement rows.");
            var area = new SurfaceError { StartSection = 2, EndSection = 3, Left = -.9, Right = -.4, ErrorCode = 12 };
            var continuedArea = new SurfaceError { StartSection = 3, EndSection = 3.8, Left = -.7, Right = -.5, ErrorCode = 12 };
            var unrelated = new SurfaceError { StartSection = 3, EndSection = 3.8, Left = .5, Right = .8, ErrorCode = 12 };
            a.Errors.Add(area); b.Errors.Add(continuedArea); b.Errors.Add(unrelated);
            Check(DefectLinkForm.Candidates(project,a,area).Single().Error == continuedArea, "Wrong cross-boundary area candidate.");
            area.GroupId = continuedArea.GroupId = "shared-area";
            Check(!DefectLinkForm.Candidates(project,a,area).Any(), "Duplicate link offered.");
            project.ExportMeasurements(export);
            Check(File.ReadAllLines(export).Where(row => row.StartsWith("Területi")).All(row => row.Split('\t').Length == 6),
                "Malformed area links in measurement export.");
            project.Save(file); Check(Project.Open(file).ActualPhoto.Errors.Single().GroupId == "shared-area", "Missing saved area group.");
            var changed = new PerspectiveCorrection();
            changed.NormalizeCurved([new(10,310),new(10,10)], [new(210,310),new(210,10)], 6, 4);
            Check(a.TryReplaceCorrection(changed, out _), "Recalibration failed.");
            Close(crack.Length(a),4.4); Close(check.DifferenceCm(a),102);
            a.PerspectiveCorrection = pc;
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            using var form = new MeasurementForm(project);
            T Field<T>(string name) => (T)typeof(MeasurementForm).GetField(name, priv)!.GetValue(form)!;
            void Call(string name, params object?[] args) => typeof(MeasurementForm).GetMethod(name,priv)!.Invoke(form,args);
            Call("Begin", MeasurementKind.Crack, null); Call("Pick",P(.3,1)); Call("Pick",P(.3,2)); Call("Back"); Call("Pick", P(.3,3)); Call("Commit");
            var drawn = a.Measurements.Last(); Close(drawn.Length(a),2);
            string neighbor = Path.Combine(folder.FullName, b.PhotoFileName + ".jpg");
            File.Move(neighbor, neighbor + ".bak");
            Call("Continue",1);
            Check(Field<ComboBox>("sections").SelectedIndex == 0 && Field<ComboBox>("lines").SelectedIndex == a.Measurements.IndexOf(drawn),
                "Unreadable neighbor lost the selected trace.");
            File.Move(neighbor + ".bak", neighbor);
            Call("Continue",1); Call("Pick",P(.3,.4)); Call("Commit");
            Close(Project.Total(project.CrackParts(drawn.GroupId)),2.4);
            Field<ComboBox>("sections").SelectedIndex = 0;
            Field<ComboBox>("lines").SelectedIndex = a.Measurements.IndexOf(drawn);
            Call("Begin",MeasurementKind.Crack, drawn); Call("Pick",P(.3,2)); Call("Pick",P(.7,2)); Call("Commit");
            Close(Project.Total(project.CrackParts(drawn.GroupId)),2.8);
            Call("Begin",MeasurementKind.DistanceCheck,null); Call("Pick",P(.2,1)); Call("Pick",P(.8,1.8));
            Close(a.Measurements.Last().DifferenceCm(a),0);
            Call("Remove"); Call("Undo"); Check(a.Measurements.Last().Kind == MeasurementKind.DistanceCheck,"Undo deletion failed.");
            var history = form.CaptureEdits(); form.Dispose();
            history.Undo(); Check(a.Measurements.Count == 2 && b.Measurements.Count == 1, "Undo multi-photo changes failed.");
            history.Redo(); Close(Project.Total(project.CrackParts(drawn.GroupId)),2.8);
            using var comparison = new MeasurementForm(project, loaded);
            comparison.ShowInTaskbar = false; comparison.Opacity = 0; comparison.Show(); comparison.PerformLayout();
            using var snapshot = new Bitmap(1180,790);
            comparison.DrawToBitmap(snapshot,new Rectangle(0,0,1180,790));
            Check(MeasurementForm.CompareSummary(loaded.ActualPhoto,a).Contains("m²"),"Missing area comparison.");
        }
        finally { folder.Delete(true); }
        Console.WriteLine("Trace length, branches, cross-section joins, control differences, recalibration, persistence, export and measurement UI passed.");
    }
}
