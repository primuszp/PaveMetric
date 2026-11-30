using System;
using System.Collections.Generic;

namespace PaveMetric
{
    internal enum RoadBoundary { Near, Far, Left, Right }

    internal sealed class BoundaryProbe
    {
        private readonly IReadOnlyList<Pos> boundary;
        private double sumSquared;
        public Pos Sample { get; private set; }
        public Pos Closest { get; private set; }
        public double Distance { get; private set; }
        public bool BeyondEndpoint { get; private set; }
        public double Maximum { get; private set; }
        public int Count { get; private set; }
        public double Rms => Count == 0 ? 0 : Math.Sqrt(sumSquared / Count);
        public RoadBoundary Side { get; }
        public static string NameOf(RoadBoundary side) => side switch
        {
            RoadBoundary.Near => "Közeli szelvényhatár",
            RoadBoundary.Far => "Távoli szelvényhatár",
            RoadBoundary.Left => "Bal burkolatszél",
            RoadBoundary.Right => "Jobb burkolatszél",
            _ => throw new ArgumentOutOfRangeException(nameof(side))
        };

        public BoundaryProbe(PerspectiveCorrection pc, RoadBoundary side)
        {
            Side = side;
            boundary = pc.GetImageBoundary(side);
        }

        public void Measure(Pos sample)
        {
            double best = double.PositiveInfinity;
            Pos closest = null;
            bool beyond = false;
            for (int i = 1; i < boundary.Count; i++)
            {
                Pos a = boundary[i - 1], b = boundary[i];
                double dx = b.X - a.X, dy = b.Y - a.Y, lengthSquared = dx * dx + dy * dy;
                if (lengthSquared <= 0) continue;
                double along = ((sample.X - a.X) * dx + (sample.Y - a.Y) * dy) / lengthSquared;
                double t = Math.Clamp(along, 0, 1);
                double x = a.X + t * dx, y = a.Y + t * dy;
                double ex = x - sample.X, ey = y - sample.Y, squared = ex * ex + ey * ey;
                if (squared < best)
                {
                    best = squared;
                    closest = new Pos(x, y);
                    beyond = (i == 1 && along < -1e-9) || (i == boundary.Count - 1 && along > 1 + 1e-9);
                }
            }
            if (closest == null) return;
            Closest = closest;
            Sample = sample;
            Distance = Math.Sqrt(best);
            BeyondEndpoint = beyond;
            if (beyond) return;
            Maximum = Math.Max(Maximum, Distance);
            sumSquared += best;
            Count++;
        }
    }
}
