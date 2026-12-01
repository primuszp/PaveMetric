using System;
using System.Collections.Generic;
using System.Linq;

namespace PaveMetric
{
    public enum AssessmentState { Unconfirmed, NotStarted, InProgress, Closed }

    public class FitPoint
    {
        public RoadBoundary Side { get; set; }
        public Pos Pixel { get; set; }
        public double OriginalDistance { get; set; }
    }

    public class CalibrationDraft
    {
        public Line[] Boundaries { get; set; }
        public List<Pos> Left { get; set; }
        public List<Pos> Right { get; set; }
        public string LengthText { get; set; }
        public string WidthText { get; set; }
    }

    [Serializable]
    public class PavementPhoto
    {
        private PerspectiveCorrection _perspectiveCorrection = new PerspectiveCorrection();
        private List<SurfaceError> _errors = new List<SurfaceError>();

        public List<SurfaceError> Errors => _errors;

        public PerspectiveCorrection PerspectiveCorrection
        {
            get => _perspectiveCorrection;
            set => _perspectiveCorrection = value;
        }

        public CalibrationDraft Draft { get; set; }
        public AssessmentState Assessment { get; set; }
        public bool NeedsReview { get; set; }
        public string ReviewNote { get; set; }
        public List<RoadMeasurement> Measurements { get; } = new();
        public bool ShouldSerializeMeasurements() => Measurements.Count > 0;
        public List<FitPoint> FitPoints { get; } = new();
        public bool ShouldSerializeFitPoints() => FitPoints.Count > 0;
        public bool ShouldSerializeNeedsReview() => NeedsReview;
        public bool ShouldSerializeReviewNote() => !string.IsNullOrEmpty(ReviewNote);

        internal void ReopenAfterGeometryChange()
        {
            if (Assessment == AssessmentState.Closed) Assessment = AssessmentState.InProgress;
        }

        public string PhotoFileName { get; set; }
        public double Section { get; set; }

        /// <summary>Replace geometry and reproject every defect atomically, preserving its photo footprint.</summary>
        public bool TryReplaceCorrection(PerspectiveCorrection replacement, out string reason)
        {
            reason = null;
            if (replacement == null || !replacement.Normalized || !replacement.HasUsableCoordinates)
            {
                reason = "Ellenőrizze a két határ sorrendjét és az útszéleket. A vonalak nem keresztezhetik önmagukat vagy egymást a szelvényen belül.";
                return false;
            }
            bool firstCalibration = !PerspectiveCorrection.HasUsableCoordinates;
            if (firstCalibration && Errors.Any(error => error.Anchor == DefectAnchor.Photo && !error.HasImageOutline))
            {
                reason = "A korábbi geometria alapján a rögzített hibák képi helye nem határozható meg.";
                return false;
            }
            var updated = new List<SurfaceError>();
            foreach (SurfaceError error in Errors)
            {
                if (error.Anchor == DefectAnchor.Road)
                {
                    if (!double.IsFinite(error.Left) || !double.IsFinite(error.Right)
                        || !double.IsFinite(error.StartSection) || !double.IsFinite(error.EndSection)
                        || error.Right < error.Left || error.EndSection < error.StartSection)
                    {
                        reason = "Érvénytelen sávhatár vagy szelvénytartomány.";
                        return false;
                    }
                    var road = error.Clone();
                    road.ImageOutline = null;
                    updated.Add(road);
                    continue;
                }
                Pos[] outline = error.GetImageOutline(firstCalibration ? replacement : PerspectiveCorrection, Section);
                if (outline.Length < 3) { reason = "Hiányos hibakörvonal."; return false; }
                var mapped = new List<Pos>();
                foreach (Pos point in outline)
                {
                    Pos real = replacement.GetRealPosition(point);
                    Pos back = replacement.GetScreenPosition(real);
                    if (!double.IsFinite(real.X + real.Y + point.X + point.Y + back.X + back.Y)
                        || Math.Abs(back.X - point.X) > 0.5 || Math.Abs(back.Y - point.Y) > 0.5)
                    {
                        reason = "Egy rögzített hiba az új geometria mérhető tartományán kívülre kerülne. " +
                            "A geometria és a hibák nem módosultak.";
                        return false;
                    }
                    mapped.Add(real);
                }
                var next = error.Clone();
                next.Left = mapped.Min(p => p.X) - replacement.PavementWidth / 2;
                next.Right = mapped.Max(p => p.X) - replacement.PavementWidth / 2;
                next.StartSection = mapped.Min(p => p.Y) + Section;
                next.EndSection = mapped.Max(p => p.Y) + Section;
                next.ImageOutline = outline.Select(p => new Pos(p.X, p.Y)).ToList();
                bool hadArea = error.Right > error.Left && error.EndSection > error.StartSection;
                if (error.Right < error.Left || error.EndSection < error.StartSection
                    || (hadArea && (next.Right <= next.Left || next.EndSection <= next.StartSection)))
                {
                    reason = "Az átvetítés érvénytelen hibahatárokat eredményezne.";
                    return false;
                }
                updated.Add(next);
            }
            for (int i = 0; i < Errors.Count; i++) Errors[i].CopyBoundsFrom(updated[i]);
            PerspectiveCorrection = replacement;
            Draft = null;
            ReopenAfterGeometryChange();
            return true;
        }
    }
}
