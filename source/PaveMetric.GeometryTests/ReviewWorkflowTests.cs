using PaveMetric;
using System.Drawing;

internal static class ReviewWorkflowTests
{
    internal static void Run()
    {
        static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        static PerspectiveCorrection Geometry(int nearY)
        {
            var pc = new PerspectiveCorrection();
            pc.NormalizeCurved([new(10, nearY), new(10, 10)], [new(210, nearY), new(210, 10)], 3, 2);
            return pc;
        }
        var original = Geometry(310);
        var photo = new PavementPhoto { PhotoFileName = "0+00", PerspectiveCorrection = original,
            Assessment = AssessmentState.Closed, NeedsReview = true, ReviewNote = "Kontroll" };
        var project = new Project();
        project.Photos.Add(photo);
        var error = new SurfaceError { ErrorCode = 12, Left = -.9, Right = -.35, StartSection = 1, EndSection = 3.06,
            NeedsReview = true, ReviewNote = "Határ" };
        photo.Errors.Add(error);
        photo.FitPoints.Add(new FitPoint { Side = RoadBoundary.Near, Pixel = new Pos(80, 306), OriginalDistance = 4 });
        string file = Path.GetTempFileName();
        try
        {
            project.Save(file);
            var reopened = Project.Open(file);
            var saved = reopened.ActualPhoto;
            Check(saved.Assessment == AssessmentState.Closed && saved.ReviewNote == "Kontroll" && saved.Errors.Single().ReviewNote == "Határ"
                && saved.FitPoints.Single().Pixel.X == 80, "PPR review and probe round trip.");
            Check(ReviewEntry.Find(reopened).Count() == 2 && ReviewEntry.Find(reopened).Last().Reason.Contains("6"),
                "A flagged overrun should produce one defect entry and the separate section flag.");
            saved.PerspectiveCorrection = Geometry(308);
            var probe = new BoundaryProbe(saved, RoadBoundary.Near);
            Check(probe.Count == 1 && Math.Abs(probe.Rms - 2) < 1e-6 && probe.OriginalRms == 4, "Saved photographic control did not reproject.");
            saved.Assessment = AssessmentState.Unconfirmed;
            saved.Errors.Clear();
            reopened.SetErrorTypeEnabled(12, true);
            reopened.ExportErrors(file);
            Check(File.ReadAllLines(file)[1].EndsWith('\t'), "An empty unconfirmed photo must not export zero.");
            saved.Assessment = AssessmentState.Closed;
            reopened.ExportErrors(file);
            Check(File.ReadAllLines(file)[1].EndsWith("\t0"), "An explicitly closed clean photo must export zero.");

            using var src = new Bitmap(230, 330);
            using (var g = Graphics.FromImage(src)) g.Clear(Color.Gray);
            using (var clean = new DefectFilters(src, original))
                Check(clean.Cracks == 0 && clean.Potholes == 0 && clean.BrightSpots == 0, "Uniform pavement produced candidates.");
            using (var g = Graphics.FromImage(src))
            {
                g.FillRectangle(Brushes.Black, 60, 45, 3, 95);
                g.FillEllipse(Brushes.Black, 115, 195, 38, 35);
                g.FillEllipse(Brushes.White, 135, 65, 30, 36);
            }
            using var filtered = new DefectFilters(src, original);
            Check(filtered.Cracks > 0 && filtered.Potholes > 0 && filtered.BrightSpots > 0, "The deterministic filters missed the synthetic stripe or spot.");
            using var off = filtered.Overlay(false, false);
            Check(off.GetPixel(51, 72) == filtered.Road.GetPixel(51, 72), "Disabling overlays changed the image.");
        }
        finally { File.Delete(file); }
        Console.WriteLine("Section review, saved control points, export states and classical image filters passed.");
    }
}
