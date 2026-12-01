using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;

namespace PaveMetric
{
    public enum MeasurementKind { Crack, DistanceCheck }

    public class RoadMeasurement
    {
        public MeasurementKind Kind { get; set; }
        public string GroupId { get; set; }
        public double ReferenceMeters { get; set; }
        public bool ShouldSerializeReferenceMeters() => Kind == MeasurementKind.DistanceCheck;
        public List<Pos> Pixels { get; set; } = new();

        internal static bool IsInside(PerspectiveCorrection pc, Pos p)
        {
            if (p == null || !double.IsFinite(p.X + p.Y)) return false;
            var real = pc.GetRealPosition(p);
            const double tolerance = 0.00001;
            if (!(real.X >= -tolerance && real.X <= pc.PavementWidth + tolerance &&
                real.Y >= -tolerance && real.Y <= pc.Length + tolerance)) return false;
            var back = pc.GetScreenPosition(real);
            return Math.Abs(back.X - p.X) <= .5 && Math.Abs(back.Y - p.Y) <= .5;
        }

        internal double? Length(PavementPhoto photo)
        {
            var pc = photo.PerspectiveCorrection;
            if (photo.Draft != null || !pc.Normalized || !pc.HasUsableCoordinates || Pixels == null ||
                Pixels.Count < 2 || Kind == MeasurementKind.DistanceCheck && Pixels.Count != 2 ||
                Pixels.Any(p => !IsInside(pc, p))) return null;
            var ground = pc.GetPhysicalImageOutline(Pixels);
            double total = 0;
            for (int i = 1; i < ground.Count; i++)
            {
                double dx = ground[i].X - ground[i - 1].X, dy = ground[i].Y - ground[i - 1].Y;
                total += Math.Sqrt(dx * dx + dy * dy);
            }
            return total > 0 && double.IsFinite(total) ? total : null;
        }

        internal double? DifferenceCm(PavementPhoto photo) => DifferenceFromReference(Length(photo));
        internal double? DifferenceFromReference(double? measuredLength) => Kind == MeasurementKind.DistanceCheck &&
            double.IsFinite(ReferenceMeters) && ReferenceMeters > 0 ? (measuredLength - ReferenceMeters) * 100 : null;

        internal Pos ContinuationStart(PavementPhoto from, PavementPhoto to)
        {
            if (Kind != MeasurementKind.Crack || Length(from) == null || to.Draft != null) return null;
            var a = from.PerspectiveCorrection;
            var b = to.PerspectiveCorrection;
            if (!b.Normalized || !b.HasUsableCoordinates) return null;
            bool next = to.Section > from.Section;
            double end = next ? a.Length : 0, start = next ? 0 : b.Length;
            if (Math.Abs(from.Section + end - to.Section - start) > .01) return null;
            var candidates = new[] { Pixels[0], Pixels[^1] }.Select(a.GetRealPosition)
                .Where(p => Math.Abs(p.Y - end) <= .050001).OrderBy(p => Math.Abs(p.Y - end)).ToArray();
            if (candidates.Length == 0) return null;
            double offset = candidates[0].X - a.PavementWidth / 2 + b.PavementWidth / 2;
            if (offset < 0 || offset > b.PavementWidth) return null;
            var pixel = b.GetScreenPosition(new Pos(offset, start));
            return IsInside(b, pixel) ? pixel : null;
        }

        internal bool CanLink(PavementPhoto from, PavementPhoto to, RoadMeasurement other)
        {
            var seed = ContinuationStart(from, to);
            if (seed == null || other.Kind != MeasurementKind.Crack || other.Length(to) == null ||
                string.IsNullOrEmpty(GroupId) || string.IsNullOrEmpty(other.GroupId) || GroupId == other.GroupId) return false;
            var pc = to.PerspectiveCorrection;
            var join = pc.GetRealPosition(seed);
            return new[] { other.Pixels[0], other.Pixels[^1] }.Select(pc.GetRealPosition)
                .Any(p => Math.Abs(p.Y - join.Y) <= .050001 && Math.Abs(p.X - join.X) <= .300001);
        }

        internal string Caption(PavementPhoto photo)
        {
            double? measured = Length(photo);
            string length = measured.HasValue ? $"{measured:F2} m" : "nem mérhető";
            if (Kind == MeasurementKind.Crack) return $"Repedés {ShortId} · {length}";
            return DifferenceFromReference(measured) is double cm
                ? $"Kontroll · {length} / {ReferenceMeters:F2} m · {cm:+0.0;-0.0;0.0} cm"
                : $"Kontroll · {length} · referencia {ReferenceMeters:F2} m";
        }
        internal string ShortId => string.IsNullOrEmpty(GroupId) ? "?" : GroupId[..Math.Min(8, GroupId.Length)];

        internal static void Draw(Graphics g, Point[] points, Color color, float scale = 1)
        {
            if (points.Length < 2) return;
            using var rim = new Pen(Color.Black, 5 * scale) { LineJoin = LineJoin.Round };
            using var pen = new Pen(color, 2.5f * scale) { LineJoin = LineJoin.Round };
            g.DrawLines(rim, points);
            g.DrawLines(pen, points);
        }
        internal Color Stroke => Kind == MeasurementKind.Crack ? Color.Gold : Color.Aqua;
    }

    public partial class Project
    {
        internal IEnumerable<(PavementPhoto Photo, RoadMeasurement Line)> CrackParts(string id) =>
            Photos.SelectMany(p => p.Measurements.Where(m => m.Kind == MeasurementKind.Crack &&
                !string.IsNullOrEmpty(id) && m.GroupId == id).Select(m => (p, m)));

        internal static double? Total(IEnumerable<(PavementPhoto Photo, RoadMeasurement Line)> parts) =>
            SumLengths(parts.Select(part => part.Line.Length(part.Photo)));

        private static double? SumLengths(IEnumerable<double?> lengths)
        {
            double total = 0;
            foreach (double? length in lengths)
            {
                if (!length.HasValue) return null;
                total += length.Value;
            }
            return total;
        }

        internal void ExportMeasurements(string filename) => WriteTextFileAtomically(filename, writer =>
        {
            writer.WriteLine("Sor\tFotó\tHibaazonosító\tHossz [m]\tTerepi referencia [m]\tEltérés [cm]");
            var cracks = new List<(PavementPhoto Photo, string GroupId, double? Length)>();
            foreach (var photo in Photos)
                foreach (var m in photo.Measurements)
                {
                    var length = m.Length(photo);
                    if (m.Kind == MeasurementKind.DistanceCheck)
                        writer.WriteLine($"Kontroll\t{photo.PhotoFileName}\t\t{length:F3}\t{m.ReferenceMeters:F3}\t{m.DifferenceFromReference(length):F1}");
                    else
                    {
                        writer.WriteLine($"Vonal\t{photo.PhotoFileName}\t{m.GroupId}\t{length:F3}\t\t");
                        cracks.Add((photo, m.GroupId, length));
                    }
                }

            foreach (var photo in Photos)
                foreach (var error in photo.Errors.Where(e => !string.IsNullOrEmpty(e.GroupId)))
                    writer.WriteLine($"Területi hiba ({error.ErrorCode})\t{photo.PhotoFileName}\t{error.GroupId}\t\t\t");
            foreach (var group in cracks.GroupBy(part => part.GroupId))
            {
                foreach (var section in group.GroupBy(pair => pair.Photo))
                    writer.WriteLine($"Szelvényösszeg\t{section.Key.PhotoFileName}\t{group.Key}\t{SumLengths(section.Select(part => part.Length)):F3}\t\t");
                writer.WriteLine($"Repedés összesen\t\t{group.Key}\t{SumLengths(group.Select(part => part.Length)):F3}\t\t");
            }
        });
    }
}
