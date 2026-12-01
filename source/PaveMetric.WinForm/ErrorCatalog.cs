using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PaveMetric
{
    /// <summary>One entry of the error catalog: numeric code, display name and color.</summary>
    public class ErrorType
    {
        public int Code { get; set; }
        public string Name { get; set; }
        public int ColorArgb { get; set; }

        public int PaletteVersion { get; set; }

        public ErrorType() { }

        public ErrorType(int code, string name, Color color)
        {
            Code = code;
            Name = name;
            ColorArgb = color.ToArgb();
            PaletteVersion = 1;
        }

        [JsonIgnore]
        public Color Color => Color.FromArgb(ColorArgb);
    }

    /// <summary>
    /// User-editable list of error types, persisted as JSON in the user's application data folder
    /// so it is shared by every project.
    /// </summary>
    public static class ErrorCatalog
    {
        public static string FilePath => File.Exists(Path.Combine(AppContext.BaseDirectory, "ErrorCatalog.json"))
            ? Path.Combine(AppContext.BaseDirectory, "ErrorCatalog.json") : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PaveMetric", "ErrorCatalog.json");

        private static readonly (ErrorCodes Code, string Name, Color Previous, int Rgb)[] BuiltIns =
        {
            (ErrorCodes.SurfacePeelOff, "Felületi hámlás", Color.Yellow, 0xFFF340),
            (ErrorCodes.LongitudinalCrack, "Hosszirányú repedés", Color.FromArgb(234, 111,  21), 0xF44420),
            (ErrorCodes.Raveling, "Pergés", Color.FromArgb(180, 105,  25), 0xFFAC00),
            (ErrorCodes.Wear, "Kopás", Color.FromArgb(150, 150, 150), 0x90BAFF),
            (ErrorCodes.MapCrack, "Hálós repedés", Color.Pink, 0xAE50FF),
            (ErrorCodes.AlligatorCrack, "Hálós repedés deformációval", Color.Red, 0xA70D38),
            (ErrorCodes.CrossCrack, "Keresztirányú repedés", Color.FromArgb(124,  58, 237), 0x1CB347),
            (ErrorCodes.EdgeDamage, "Burkolatszél hiba", Color.FromArgb( 13, 148, 136), 0x00DAC1),
            (ErrorCodes.ShoulderDeposit, "Padkafelhordás", Color.FromArgb(120,  85,  60), 0x8D580A),
            (ErrorCodes.SurfaceContamination, "Burkolatszennyeződés", Color.FromArgb(90, 90, 90), 0xFF47BE),
            (ErrorCodes.FilledPothole, "Kitöltött kátyú", Color.LightBlue, 0x71F5FF),
            (ErrorCodes.Pothole, "Kátyú", Color.Blue, 0x215AFF),
            (ErrorCodes.PavementChange, "Burkolatváltás (javítás)", Color.FromArgb(219,  39, 119), 0xF8ACC2),
            (ErrorCodes.TotalDeterioration, "Teljes burkolatleromlás", Color.FromArgb(120,   0,   0), 0x4D227E),
            (ErrorCodes.SurfacePerspiration, "Izzadás", Color.Green, 0xAFF629),
        };

        private static Color Opaque(int rgb) => Color.FromArgb(unchecked((int)0xFF000000) | rgb);

        public static List<ErrorType> Defaults() => BuiltIns
            .Select(t => new ErrorType((int)t.Code, t.Name, Opaque(t.Rgb))).ToList();

        public static Color SuggestColor(IEnumerable<Color> existing)
        {
            var used = existing.ToArray();
            if (used.Length == 0) return Opaque(BuiltIns[0].Rgb);

            // Maximise separation from the nearest existing layer, including custom colours.
            double bestDistance = -1;
            Color best = Color.Empty;
            for (int r = 0; r <= 255; r += 17)
            for (int g = 0; g <= 255; g += 17)
            for (int b = 0; b <= 255; b += 17)
            {
                int brightest = Math.Max(r, Math.Max(g, b));
                if (brightest < 150 || brightest - Math.Min(r, Math.Min(g, b)) < 80)
                    continue;
                int distance = used.Min(c =>
                {
                    int dr = r - c.R, dg = g - c.G, db = b - c.B;
                    return 2 * dr * dr + 4 * dg * dg + 3 * db * db;
                });
                if (distance > bestDistance)
                {
                    bestDistance = distance;
                    best = Color.FromArgb(r, g, b);
                }
            }
            return best;
        }

        /// <summary>
        /// Loads the saved catalog, falling back to the defaults if it is missing or unreadable.
        /// An unreadable file is kept as <c>.bak</c> so the next save does not destroy it.
        /// </summary>
        public static List<ErrorType> Load()
        {
            if (!File.Exists(FilePath))
                return Defaults();

            try
            {
                var list = JsonSerializer.Deserialize<List<ErrorType>>(File.ReadAllText(FilePath));
                var valid = list?
                    .Where(t => t != null && t.Code > 0)
                    .GroupBy(t => t.Code).Select(g => g.First())
                    .ToList();
                if (valid != null && valid.Count > 0)
                {
                    foreach (var type in valid.Where(t => string.IsNullOrWhiteSpace(t.Name)))
                        type.Name = $"Hibatípus ({type.Code})";
                    foreach (var type in valid.Where(t => t.PaletteVersion == 0))
                    {
                        var known = Array.Find(BuiltIns, t => (int)t.Code == type.Code);
                        if (known.Name != null && type.ColorArgb == known.Previous.ToArgb())
                            type.ColorArgb = Opaque(known.Rgb).ToArgb();
                        type.PaletteVersion = 1;
                    }
                    return valid;
                }
            }
            catch (Exception)
            {
                // fall through to the backup below
            }

            try
            {
                File.Copy(FilePath, FilePath + ".bak", true);
            }
            catch (Exception)
            {
                // best effort only
            }
            return Defaults();
        }

        public static void Save(IEnumerable<ErrorType> types)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                var options = new JsonSerializerOptions { WriteIndented = true };
                File.WriteAllText(FilePath, JsonSerializer.Serialize(types.ToList(), options));
            }
            catch (Exception)
            {
                // the catalog is a convenience; a failed save must not break editing
            }
        }
    }
}
