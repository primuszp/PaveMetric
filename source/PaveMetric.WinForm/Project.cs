using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Text;
using System.IO;
using System.Xml;
using System.Xml.Serialization;

namespace PaveMetric
{
    [Serializable]
    public partial class Project
    {
        [XmlIgnore] public string ProjectPath { get; set; }
        [XmlIgnore] public string ProjectFileName { get; set; }
        public string PhotoDirectory { get; set; }
        public bool ShouldSerializePhotoDirectory() => !string.IsNullOrEmpty(PhotoDirectory);

        List<PavementPhoto> _photos = new List<PavementPhoto>();

        [XmlIgnore]
        public List<ErrorLayerControl> ErrorLayers = new List<ErrorLayerControl>();

        /// <summary>
        /// Codes of the catalog types ticked for this project; only these appear in the palette.
        /// A new project starts with none, and is saved with the project file.
        /// </summary>
        [XmlIgnore]
        public List<int> ErrorTypeCodes { get; private set; } = new List<int>();

        /// <summary>XML form of <see cref="ErrorTypeCodes"/>; a missing element loads as no selection.</summary>
        [XmlArray("ErrorTypeCodes")]
        public int[] ErrorTypeCodesXml
        {
            get => ErrorTypeCodes.ToArray();
            set => ErrorTypeCodes = value?.Distinct().ToList() ?? new List<int>();
        }

        public bool IsErrorTypeEnabled(int code) => ErrorTypeCodes.Contains(code);

        public void SetErrorTypeEnabled(int code, bool enabled)
        {
            if (enabled && !ErrorTypeCodes.Contains(code))
                ErrorTypeCodes.Add(code);
            else if (!enabled)
                ErrorTypeCodes.Remove(code);
        }

        /// <summary>
        /// Ticks every type that already has recorded errors, so a project saved before the
        /// selection existed (or edited elsewhere) still shows the types it uses.
        /// </summary>
        public void EnableUsedErrorTypes()
        {
            foreach (int code in _photos.SelectMany(p => p.Errors).Select(e => e.ErrorCode).Distinct())
                SetErrorTypeEnabled(code, true);
        }

        /// <summary>Types that must stay in the palette: ticked, or already used by a recorded error.</summary>
        public bool IsErrorTypeShown(int code) =>
            IsErrorTypeEnabled(code) || _photos.Any(p => p.Errors.Any(e => e.ErrorCode == code));

        public List<PavementPhoto> Photos => _photos;

        int _actualPhotoIndex = -1;

        public PavementPhoto ActualPhoto
        {
            get
            {
                if (_actualPhotoIndex == -1 || _photos.Count == 0) return null;
                return _photos[_actualPhotoIndex];
            }
        }

        public void MoveToFirstPhoto()
        {
            _actualPhotoIndex = _photos.Count == 0 ? -1 : 0;
        }

        public void MoveToLastPhoto()
        {
            if (_photos.Count == 0) _actualPhotoIndex = -1;
            _actualPhotoIndex = _photos.Count - 1;
        }

        public void MoveToNextPhoto()
        {
            if (_photos.Count == 0)
            {
                _actualPhotoIndex = -1;
                return;
            }

            if (_actualPhotoIndex == -1) _actualPhotoIndex = 0;
            if (_actualPhotoIndex < _photos.Count - 1) _actualPhotoIndex++;
        }

        public void MoveToPreviousPhoto()
        {
            if (_photos.Count == 0)
            {
                _actualPhotoIndex = -1;
                return;
            }

            if (_actualPhotoIndex == -1) _actualPhotoIndex = 0;
            if (_actualPhotoIndex > 0) _actualPhotoIndex--;
        }

        public bool MoveToPhotoAt(int index)
        {
            if (index < 0 || index > _photos.Count - 1) return false;

            _actualPhotoIndex = index;
            return true;
        }

        public void AddPhoto(string photoFileName)
        {
            var newPhoto = new PavementPhoto { Assessment = AssessmentState.NotStarted };
            _photos.Add(newPhoto);
            newPhoto.PhotoFileName = photoFileName;

            var sectionString = photoFileName.Replace("+", "");
            double.TryParse(sectionString, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var section);
            newPhoto.Section = section;
        }

        public void LoadPhotos(string path)
        {
            _photos.Clear();
            _actualPhotoIndex = -1;

            if (!Directory.Exists(path)) return;

            ProjectPath = path;
            ProjectFileName = null;
            var files = Directory.GetFiles(path, "*.jpg");
            foreach (var fileName in files)
            {
                var file = Path.GetFileNameWithoutExtension(fileName);
                AddPhoto(file);
            }

            StartInSectionOrder();
        }

        public static Project Open(string fileName)
        {
            using var reader = File.OpenRead(fileName);
            var project = (Project)new XmlSerializer(typeof(Project)).Deserialize(reader);
            project.ProjectFileName = fileName;
            string directory = Path.GetDirectoryName(Path.GetFullPath(fileName));
            project.ProjectPath = Path.GetFullPath(project.PhotoDirectory ?? ".", directory);
            project.StartInSectionOrder();
            return project;
        }

        private void StartInSectionOrder()
        {
            // Older projects may list 10+00 between 1+90 and 2+00.
            _photos = _photos.OrderBy(photo => photo.Section).ToList();
            MoveToFirstPhoto();
        }

        private class LoadedError
        {
            public int ErrorCode = 1;
            public int SideCode = 1;
            public int Section = 0;
            public double Width = 0.0;
            public double Length = 0.0;
        }

        public void ImportFRODO(string fileName)
        {
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            var myErrorCode = 5;
            using var reader = new StreamReader(fileName);
            var loadedErrors = new List<LoadedError>();

            string line;
            int row = 0;
            while ((line = reader.ReadLine()) != null)
            {
                row++;
                if (string.IsNullOrWhiteSpace(line)) continue;
                var words = GetWords(line);
                var value = new LoadedError();
                if (words.Count < 5
                    || !int.TryParse(words[0], System.Globalization.NumberStyles.Integer, invariant, out value.Section)
                    || !int.TryParse(words[1], System.Globalization.NumberStyles.Integer, invariant, out value.ErrorCode)
                    || !int.TryParse(words[2], System.Globalization.NumberStyles.Integer, invariant, out value.SideCode)
                    || !double.TryParse(words[3], System.Globalization.NumberStyles.Float, invariant, out value.Width)
                    || !double.TryParse(words[4], System.Globalization.NumberStyles.Float, invariant, out value.Length)
                    || !double.IsFinite(value.Width) || !double.IsFinite(value.Length)
                    || (value.ErrorCode == myErrorCode && (value.SideCode < 0 || value.SideCode > 2)))
                    throw new InvalidDataException($"Érvénytelen FRODO-adat a(z) {row}. sorban.");
                if (value.ErrorCode == myErrorCode)
                    loadedErrors.Add(value);
            }

            var errors = new List<LoadedError>[3];
            errors[0] = new List<LoadedError>();
            errors[1] = new List<LoadedError>();
            errors[2] = new List<LoadedError>();
            var errorStarted = new bool[3];

            for (var i = 0; i < 3; i++) errorStarted[i] = false;

            foreach (var myError in loadedErrors)
            {
                var side = myError.SideCode;

                if (errorStarted[side])
                {
                    var n = errors[side].Count - 1;
                    var lastError = errors[side][n];
                    lastError.Length = (double)myError.Section - lastError.Section;
                    errorStarted[side] = false;
                }
                else
                {
                    var nError = new LoadedError
                    {
                        Section = myError.Section,
                        ErrorCode = myError.ErrorCode,
                        SideCode = side
                    };
                    errors[side].Add(nError);
                    errorStarted[side] = true;
                }
            }

            for (var side = 0; side < 3; side++)
            {
                foreach (var myError in errors[side])
                {
                    var startSection = myError.Section;
                    var endSection = startSection + myError.Length;

                    foreach (var myPhoto in _photos)
                    {
                        if (myPhoto.Section <= endSection &&
                            myPhoto.Section + myPhoto.PerspectiveCorrection.Length >= startSection)
                        {
                            double photoErrorStart = 0;
                            var photoErrorEnd = myPhoto.PerspectiveCorrection.Length;
                            if (startSection > myPhoto.Section)
                            {
                                photoErrorStart = startSection - myPhoto.Section;
                            }

                            if (endSection < myPhoto.Section + myPhoto.PerspectiveCorrection.Length)
                            {
                                photoErrorEnd = myPhoto.PerspectiveCorrection.Length -
                                                (myPhoto.Section + myPhoto.PerspectiveCorrection.Length - endSection);
                            }

                            if (photoErrorEnd > photoErrorStart)
                            {
                                var left = 0.0;
                                var right = 3.0;

                                if (Path.GetFileName(fileName).Contains("Left", StringComparison.OrdinalIgnoreCase))
                                {
                                    switch (side)
                                    {
                                        case 0:
                                            left = -1.0;
                                            right = 0.0;
                                            break;
                                        case 1:
                                            left = -3.0;
                                            right = -2.0;
                                            break;
                                        case 2:
                                            left = -2.0;
                                            right = -1.0;
                                            break;
                                    }
                                }
                                else
                                {
                                    switch (side)
                                    {
                                        case 0:
                                            left = 0.0;
                                            right = 1.0;
                                            break;
                                        case 1:
                                            left = 2.0;
                                            right = 3.0;
                                            break;
                                        case 2:
                                            left = 1.0;
                                            right = 2.0;
                                            break;
                                    }
                                }

                                var newSurfaceError = new SurfaceError
                                {
                                    Anchor = DefectAnchor.Road,
                                    StartSection = myPhoto.Section + photoErrorStart,
                                    EndSection = myPhoto.Section + photoErrorEnd,
                                    Left = left,
                                    Right = right
                                };

                                switch (myErrorCode)
                                {
                                    case 5:
                                        newSurfaceError.ErrorCode = (int)ErrorCodes.MapCrack;
                                        break;
                                    case 6:
                                        newSurfaceError.ErrorCode = (int)ErrorCodes.AlligatorCrack;
                                        break;
                                }

                                myPhoto.Errors.Add(newSurfaceError);
                                myPhoto.Assessment = AssessmentState.InProgress;
                            }
                        }
                    }
                }
            }
        }

        public static List<string> GetWords(string line) =>
            line.Split(new[] { '\t', ' ', '=' }, StringSplitOptions.RemoveEmptyEntries).ToList();

        /// <summary>Photos whose section length or pavement width is not set (area would be zero).</summary>
        public List<PavementPhoto> PhotosWithoutDimensions() =>
            _photos.Where(p => !HasDimensions(p)).ToList();

        static bool HasDimensions(PavementPhoto photo) =>
            PerspectiveCorrection.ValidDimensions(photo.PerspectiveCorrection.Length, photo.PerspectiveCorrection.PavementWidth);

        /// <summary>
        /// Pavement area of the photo, with the width averaged with the previous photo's when
        /// that one is usable. Returns 0 when the photo itself has no dimensions.
        /// </summary>
        double CorrectedPavementArea(int index)
        {
            var photo = _photos[index];
            if (!HasDimensions(photo))
                return 0.0;

            var width = photo.PerspectiveCorrection.PavementWidth;
            if (index > 0 && HasDimensions(_photos[index - 1]))
                width = 0.5 * (width + _photos[index - 1].PerspectiveCorrection.PavementWidth);
            return width * photo.PerspectiveCorrection.Length;
        }

        private static void WriteTextFileAtomically(string fileName, Action<StreamWriter> write)
        {
            string target = Path.GetFullPath(fileName);
            string temporary = Path.Combine(Path.GetDirectoryName(target), Path.GetRandomFileName());
            var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (stream)
                using (var writer = new StreamWriter(stream, Encoding.Default))
                    write(writer);
                File.Move(temporary, target, true);
            }
            finally { File.Delete(temporary); }
        }

        internal byte[] ContentStamp()
        {
            using var hash = System.Security.Cryptography.SHA256.Create();
            using (var stream = new System.Security.Cryptography.CryptoStream(Stream.Null, hash,
                System.Security.Cryptography.CryptoStreamMode.Write))
                new XmlSerializer(typeof(Project)).Serialize(stream, this);
            return hash.Hash;
        }

        public void Save(string fileName)
        {
            string path = Path.GetFullPath(fileName);
            string directory = Path.GetDirectoryName(path);
            string source = Path.GetFullPath(ProjectPath ?? directory);
            string previousDirectory = PhotoDirectory;
            string relative = Path.GetRelativePath(directory, source);
            PhotoDirectory = relative == "." ? null : relative;
            try
            {
                WriteTextFileAtomically(path, writer =>
                {
                    using var xml = XmlWriter.Create(writer, new XmlWriterSettings { Indent = true });
                    new XmlSerializer(typeof(Project)).Serialize(xml, this);
                });
            }
            catch
            {
                PhotoDirectory = previousDirectory;
                throw;
            }
            ProjectPath = source;
            ProjectFileName = path;
        }

        public void ExportErrors(string fileName) => WriteTextFileAtomically(fileName, WriteErrors);

        private void WriteErrors(StreamWriter writer)
        {
            var index = 0;

            // one column per type selected for this project, plus any code that occurs in the data
            var codes = ErrorTypeCodes
                .Concat(_photos.SelectMany(p => p.Errors).Select(e => e.ErrorCode))
                .Distinct().OrderBy(c => c).ToList();

            writer.Write("Start\tEnd");
            foreach (var code in codes)
            {
                var layer = ErrorLayers.FirstOrDefault(l => l.ErrorCode == code);
                writer.Write('\t' + (layer != null ? $"{code} {layer.LayerName}" : code.ToString()));
            }
            writer.WriteLine();

            foreach (var myPhoto in _photos)
            {
                writer.Write(myPhoto.Section.ToString("0.00") + '\t' + (myPhoto.Section + myPhoto.PerspectiveCorrection.Length).ToString("0.00"));
                if (myPhoto.Draft != null || (myPhoto.Assessment != AssessmentState.Closed && myPhoto.Errors.Count == 0) || !HasDimensions(myPhoto))
                {
                    writer.WriteLine(new string('\t', codes.Count));
                    index++;
                    continue;
                }
                var coverage = new SectionCoverage(myPhoto);
                double pavementArea = CorrectedPavementArea(index);
                foreach (var code in codes)
                {
                    double area = pavementArea * coverage.Fraction(code);
                    writer.Write('\t');
                    if (area > 0 || myPhoto.Assessment == AssessmentState.Closed)
                        writer.Write(area.ToString("0.###"));
                }
                writer.WriteLine();
                index++;
            }
        }

        public void ExportTechnology(string fileName) => WriteTextFileAtomically(fileName, WriteTechnology);

        private void WriteTechnology(StreamWriter writer)
        {

            for (int i = 0; i < _photos.Count; i++)
            {
                writer.Write(_photos[i].Section.ToString("0.00") + '\t' + (_photos[i].Section +
                    _photos[i].PerspectiveCorrection.Length).ToString("0.00") + '\t');
                if (_photos[i].Draft != null || _photos[i].Assessment != AssessmentState.Closed || !HasDimensions(_photos[i]))
                {
                    writer.WriteLine("\t\t\t" + CorrectedPavementArea(i).ToString("0.00"));
                    continue;
                }
                var coverage = new SectionCoverage(_photos[i]);
                int alligator = (int)ErrorCodes.AlligatorCrack;
                int patch = (int)ErrorCodes.FilledPothole;
                int map = (int)ErrorCodes.MapCrack;
                int pothole = (int)ErrorCodes.Pothole;

                var technoDecisionList = new double[4];
                bool hasDeformation = coverage.Fraction(alligator) > 0;
                double covered = coverage.CombinedFraction(alligator, patch, map, pothole);
                if (!hasDeformation && covered >= 0.45) technoDecisionList[0] = 0.5;
                if (hasDeformation && covered >= 0.50) technoDecisionList[1] = 1;
                if (coverage.Fraction(pothole) > 0) technoDecisionList[2] = 1.5;

                // Terület
                technoDecisionList[3] = CorrectedPavementArea(i);

                for (var j = 0; j < technoDecisionList.Length; j++)
                {
                    writer.Write(technoDecisionList[j].ToString("0.00"));
                    if (j < technoDecisionList.Length - 1) writer.Write('\t');
                    else writer.WriteLine();
                }
            }
        }

        private void DrawLine(Line line, Graphics graphics)
        {
            using var pen = new Pen(line.LineColor, (float)line.LineWidth);

            var x1 = (float)line.P0.X;
            var y1 = (float)line.P0.Y;
            var x2 = (float)line.P1.X;
            var y2 = (float)line.P1.Y;

            graphics.DrawLine(pen, x1, y1, x2, y2);
        }

        private void DrawLines(PavementPhoto photo, Graphics graphics)
        {
            var pc = photo.PerspectiveCorrection;
            var lines = pc.GetNet().ToList();
            lines.AddRange(pc.GetScreenPolyline(0.0, pc.Length, pc.PavementWidth, pc.Length, Color.LightGreen, 4.0));
            lines.AddRange(pc.GetScreenPolyline(0.0, 0.0, pc.PavementWidth, 0.0, Color.LightGreen, 4.0));
            lines.AddRange(pc.GetScreenPolyline(0.0, 0.0, 0.0, pc.Length, Color.Pink, 4.0));
            lines.AddRange(pc.GetScreenPolyline(pc.PavementWidth, 0.0, pc.PavementWidth, pc.Length, Color.Pink, 4.0));

            foreach (var line in lines)
            {
                DrawLine(line, graphics);
            }
        }

        public void RenderErrorsToBitmap()
        {
            foreach (var photo in Photos)
            {
                if (!photo.PerspectiveCorrection.Normalized || photo.Draft != null) continue;
                var visible = photo.Errors.Join(ErrorLayers.Where(layer => layer.IsVisible),
                    error => error.ErrorCode, layer => layer.ErrorCode, (error, layer) => (error, layer)).ToList();
                if (visible.Count == 0 && photo.Measurements.Count == 0) continue;

                using var bmp = new Bitmap(Path.Combine(ProjectPath, photo.PhotoFileName + ".jpg"));
                using (var graphics = Graphics.FromImage(bmp))
                {
                    graphics.SmoothingMode = SmoothingMode.HighQuality;
                    DrawLines(photo, graphics);
                    float scale = Math.Max(1f, Math.Max(bmp.Width, bmp.Height) / 1600f);
                    foreach (var (error, layer) in visible)
                    {
                        var outline = error.GetImageOutline(photo.PerspectiveCorrection, photo.Section);
                        var points = Array.ConvertAll(outline, p => new Point((int)p.X, (int)p.Y));
                        ErrorOverlay.Draw(graphics, points, error.ErrorCode, layer.LayerColor, scale);
                    }
                    foreach (var m in photo.Measurements)
                        RoadMeasurement.Draw(graphics, m.Pixels.Select(p => new Point((int)p.X, (int)p.Y)).ToArray(), m.Stroke, scale);
                }
                var directory = Directory.CreateDirectory(Path.Combine(ProjectPath, "Errors"));
                bmp.Save(Path.Combine(directory.FullName, photo.PhotoFileName + ".jpg"), ImageFormat.Jpeg);
            }
        }
    }
}
