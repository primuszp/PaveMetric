using System;
using System.Xml.Serialization;
using System.Collections.Generic;
using System.Linq;

namespace PaveMetric
{
    public enum DefectAnchor { Photo, Road }

    [Serializable]
    public class SurfaceError
    {
        [XmlIgnore]
        public int ErrorCode { get; set; }

        /// <summary>
        /// XML form of <see cref="ErrorCode"/>. Written as a number; older projects stored the
        /// <see cref="ErrorCodes"/> enum name, which is still accepted on load.
        /// </summary>
        [XmlElement("ErrorCode")]
        public string ErrorCodeXml
        {
            get => ErrorCode.ToString();
            set
            {
                if (int.TryParse(value, out var code))
                    ErrorCode = code;
                else if (Enum.TryParse<ErrorCodes>(value, out var legacy))
                    ErrorCode = (int)legacy;
            }
        }

        public string GroupId { get; set; }
        public bool ShouldSerializeGroupId() => !string.IsNullOrEmpty(GroupId);

        public bool NeedsReview { get; set; }
        public string ReviewNote { get; set; }
        public bool ShouldSerializeNeedsReview() => NeedsReview;
        public bool ShouldSerializeReviewNote() => !string.IsNullOrEmpty(ReviewNote);

        public DefectAnchor Anchor { get; set; }
        public bool ShouldSerializeAnchor() => Anchor != DefectAnchor.Photo;

        // A short-lived earlier format recorded uncalibrated FRODO intervals with this flag.
        public bool SurveyCoordinatesOnly
        {
            get => Anchor == DefectAnchor.Road;
            set { if (value) Anchor = DefectAnchor.Road; }
        }
        public bool ShouldSerializeSurveyCoordinatesOnly() => false;

        public double StartSection { get; set; }
        public double EndSection { get; set; }
        public double Left { get; set; }
        public double Right { get; set; }

        /// <summary>Photo-pixel boundary retained when changing coordinate models.</summary>
        public List<Pos> ImageOutline { get; set; }
        [XmlIgnore] public bool HasImageOutline => Anchor == DefectAnchor.Photo && ImageOutline?.Count >= 3;
        public bool ShouldSerializeImageOutline() => HasImageOutline;

        public Pos[] GetImageOutline(PerspectiveCorrection correction, double section)
        {
            if (HasImageOutline)
                return ImageOutline.Select(p => new Pos(p.X, p.Y)).ToArray();
            return correction.GetScreenAreaPolygon(Left + correction.PavementWidth / 2,
                Right + correction.PavementWidth / 2, StartSection - section, EndSection - section);
        }

        internal bool TrySetPhotoOutline(List<Pos> pixels, PerspectiveCorrection pc, double section)
        {
            if (!pc.Normalized || pixels.Count < 3 || pixels.Any(p => !double.IsFinite(p.X + p.Y))
                || !PerspectiveCorrection.IsSimpleRing(pixels)) return false;
            var mapped = pixels.Select(pc.GetRealPosition).ToList();
            for (int i = 0; i < mapped.Count; i++)
            {
                if (!double.IsFinite(mapped[i].X + mapped[i].Y)) return false;
                var back = pc.GetScreenPosition(mapped[i]);
                if (!double.IsFinite(back.X + back.Y) || Math.Abs(back.X - pixels[i].X) > 0.5
                    || Math.Abs(back.Y - pixels[i].Y) > 0.5) return false;
            }
            if (!(pc.GetImagePolygonArea(pixels) > 1e-10)) return false;
            Anchor = DefectAnchor.Photo;
            Left = mapped.Min(p => p.X) - pc.PavementWidth / 2;
            Right = mapped.Max(p => p.X) - pc.PavementWidth / 2;
            StartSection = section + mapped.Min(p => p.Y);
            EndSection = section + mapped.Max(p => p.Y);
            ImageOutline = pixels.Select(p => new Pos(p.X, p.Y)).ToList();
            return true;
        }

        internal void ChangeAnchor(DefectAnchor next, PerspectiveCorrection correction, double section)
        {
            if (next == Anchor) return;
            ImageOutline = next == DefectAnchor.Photo ? GetImageOutline(correction, section).ToList() : null;
            Anchor = next;
        }

        public double GetArea(PerspectiveCorrection correction, double section) =>
            HasImageOutline ? correction.GetImagePolygonArea(ImageOutline)
                : correction.GetRoadArea(Left + correction.PavementWidth / 2,
                    Right + correction.PavementWidth / 2, StartSection - section, EndSection - section);

        public bool Contains(PerspectiveCorrection correction, double section, Pos imagePoint) =>
            ContainsPoint(GetImageOutline(correction, section), imagePoint);

        internal static bool ContainsPoint(Pos[] polygon, Pos imagePoint)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
            {
                Pos a = polygon[i], b = polygon[j];
                if ((a.Y > imagePoint.Y) != (b.Y > imagePoint.Y)
                    && imagePoint.X < (b.X - a.X) * (imagePoint.Y - a.Y) / (b.Y - a.Y) + a.X)
                    inside = !inside;
            }
            return inside;
        }

        /// <summary>Apply the handle's road-coordinate affine change to the preserved shape.</summary>
        public void TransformOutlineFrom(SurfaceError before, PerspectiveCorrection correction, double section)
        {
            if (before?.HasImageOutline != true) return;
            double oldWidth = before.Right - before.Left, oldLength = before.EndSection - before.StartSection;
            if (oldWidth <= 0 || oldLength <= 0) return;
            double halfWidth = correction.PavementWidth / 2;
            ImageOutline = before.ImageOutline.Select(point =>
            {
                Pos real = correction.GetRealPosition(point);
                double x = Left + (real.X - halfWidth - before.Left) / oldWidth * (Right - Left);
                double y = StartSection + (real.Y + section - before.StartSection) / oldLength * (EndSection - StartSection);
                return correction.GetScreenPosition(new Pos(x + halfWidth, y - section));
            }).ToList();
        }

        public SurfaceError Clone()
        {
            return new SurfaceError
            {
                ErrorCode = ErrorCode,
                GroupId = GroupId,
                NeedsReview = NeedsReview,
                ReviewNote = ReviewNote,
                Anchor = Anchor,
                StartSection = StartSection,
                EndSection = EndSection,
                Left = Left,
                Right = Right,
                ImageOutline = ImageOutline?.Select(p => new Pos(p.X, p.Y)).ToList()
            };
        }

        public void CopyBoundsFrom(SurfaceError source)
        {
            Anchor = source.Anchor;
            StartSection = source.StartSection;
            EndSection = source.EndSection;
            Left = source.Left;
            Right = source.Right;
            ImageOutline = source.ImageOutline?.Select(p => new Pos(p.X, p.Y)).ToList();
        }
    }
}
