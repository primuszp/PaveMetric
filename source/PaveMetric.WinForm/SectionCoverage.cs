using Clipper2Lib;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PaveMetric
{
    // Fractions use the physical area of this section. The export applies the
    // neighbour-averaged pavement area only after calculating these fractions.
    internal sealed class SectionCoverage
    {
        private readonly Dictionary<int, Paths64> _byCode = new();
        private readonly double _pavementArea;

        public SectionCoverage(PavementPhoto photo)
        {
            var pc = photo.PerspectiveCorrection;
            if (!PerspectiveCorrection.ValidDimensions(pc.Length, pc.PavementWidth) || photo.Errors.Count == 0)
                return;
            var pavement = new Paths64 { ToPath(pc.GetPhysicalRoadOutline(0, pc.PavementWidth, 0, pc.Length)) };
            _pavementArea = Clipper.Area(pavement);
            if (_pavementArea <= 0) return;
            foreach (var group in photo.Errors.GroupBy(e => e.ErrorCode))
            {
                var paths = new Paths64();
                foreach (var error in group)
                {
                    var outline = error.ImageOutline?.Count >= 3
                        ? pc.GetPhysicalImageOutline(error.ImageOutline)
                        : pc.GetPhysicalRoadOutline(Math.Max(0, error.Left + pc.PavementWidth / 2),
                            Math.Min(pc.PavementWidth, error.Right + pc.PavementWidth / 2),
                            Math.Max(0, error.StartSection - photo.Section),
                            Math.Min(pc.Length, error.EndSection - photo.Section));
                    var path = ToPath(outline);
                    if (path.Count >= 3) paths.Add(path);
                }
                // NonZero on equally oriented subject rings counts their overlap once.
                _byCode[group.Key] = Clipper.Intersect(paths, pavement, FillRule.NonZero);
            }
        }

        private static Path64 ToPath(IEnumerable<Pos> outline)
        {
            const double unitsPerMeter = 1_000_000;
            var path = new Path64();
            foreach (var p in outline)
            {
                double x = p.X * unitsPerMeter, y = p.Y * unitsPerMeter;
                if (!double.IsFinite(x) || !double.IsFinite(y) || Math.Abs(x) >= 1L << 61 || Math.Abs(y) >= 1L << 61)
                    throw new InvalidOperationException("A hibakörvonal koordinátája kívül esik a számítható tartományon.");
                path.Add(new Point64(x, y));
            }
            if (!Clipper.IsPositive(path)) path.Reverse();
            return path;
        }

        public double Fraction(int code) => _byCode.TryGetValue(code, out var paths)
            ? Clipper.Area(paths) / _pavementArea : 0;

        public double CombinedFraction(params int[] codes)
        {
            var paths = new Paths64();
            foreach (int code in codes)
                if (_byCode.TryGetValue(code, out var covered)) paths.AddRange(covered);
            return paths.Count == 0 ? 0 : Clipper.Area(Clipper.Union(paths, FillRule.NonZero)) / _pavementArea;
        }
    }
}
