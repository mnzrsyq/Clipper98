using System.Globalization;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using WpfFontFamily = System.Windows.Media.FontFamily;

namespace Clipper98;

public sealed class SubtitleFontOption
{
    public string DisplayName { get; init; } = string.Empty;
    public string FamilyName { get; init; } = string.Empty;
    public string FaceName { get; init; } = string.Empty;
    public string FilePath { get; init; } = string.Empty;
    public bool IsImported { get; init; }
    public bool IsBoldFace { get; init; }
    public bool IsItalicFace { get; init; }
}

public sealed class FontFaceOption
{
    public string DisplayName { get; init; } = string.Empty;
    public string Tag { get; init; } = string.Empty;
    public bool IsBold { get; init; }
    public bool IsItalic { get; init; }
}

public static class SubtitleFonts
{
    private static readonly Dictionary<string, IReadOnlyList<WpfFontFamily>> LocalFamilyCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string UserFontsFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clipper98", "Fonts");

    public static IReadOnlyList<SubtitleFontOption> LoadOptions()
    {
        var options = new List<SubtitleFontOption>();
        foreach (var family in Fonts.SystemFontFamilies.OrderBy(GetFamilyName, StringComparer.CurrentCultureIgnoreCase))
        {
            var name = GetFamilyName(family);
            if (string.IsNullOrWhiteSpace(name)) continue;
            options.Add(new SubtitleFontOption { DisplayName = name, FamilyName = name });
        }

        AddLocalFonts(options, UserFontsFolder, imported: true);
        return options
            .GroupBy(option => option.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Select(group => group.Last())
            .OrderBy(option => option.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static string Import(string sourcePath)
    {
        var extension = Path.GetExtension(sourcePath);
        if (!extension.Equals(".ttf", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".otf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Pilih file font .ttf atau .otf.");

        _ = ReadMetadata(sourcePath); // Pastikan file dikenali sebagai font sebelum menyalinnya.
        Directory.CreateDirectory(UserFontsFolder);
        using var stream = File.OpenRead(sourcePath);
        var hash = Convert.ToHexString(SHA256.HashData(stream))[..12].ToLowerInvariant();
        var safeName = string.Concat(Path.GetFileNameWithoutExtension(sourcePath)
            .Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        var destination = Path.Combine(UserFontsFolder, $"{safeName}-{hash}{extension.ToLowerInvariant()}");
        if (!File.Exists(destination)) File.Copy(sourcePath, destination);
        LocalFamilyCache.Clear();
        return destination;
    }

    public static WpfFontFamily ResolvePreviewFamily(SubtitleFontOption? option)
    {
        if (option is null) return new WpfFontFamily("Segoe UI");
        if (!string.IsNullOrWhiteSpace(option.FilePath) && File.Exists(option.FilePath))
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(option.FilePath));
            if (!string.IsNullOrWhiteSpace(directory))
            {
                var family = GetLocalFamilies(directory).FirstOrDefault(candidate =>
                    string.Equals(GetFamilyName(candidate), option.FamilyName, StringComparison.OrdinalIgnoreCase));
                if (family is not null) return family;
            }
        }
        return new WpfFontFamily(option.FamilyName);
    }

    private static void AddLocalFonts(List<SubtitleFontOption> options, string directory, bool imported)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var path in Directory.EnumerateFiles(directory)
                     .Where(path => Path.GetExtension(path).Equals(".ttf", StringComparison.OrdinalIgnoreCase)
                                 || Path.GetExtension(path).Equals(".otf", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var metadata = ReadMetadata(path);
                var label = imported
                    ? $"{metadata.Family} — {metadata.Face} (impor)"
                    : metadata.Family;
                options.Add(new SubtitleFontOption
                {
                    DisplayName = label,
                    FamilyName = metadata.Family,
                    FaceName = metadata.Face,
                    FilePath = path,
                    IsImported = imported,
                    IsBoldFace = metadata.Bold,
                    IsItalicFace = metadata.Italic
                });
            }
            catch
            {
                // Skip files that WPF cannot inspect as a usable font.
            }
        }
    }

    private static (string Family, string Face, bool Bold, bool Italic) ReadMetadata(string path)
    {
        var glyph = new GlyphTypeface(new Uri(Path.GetFullPath(path)));
        var culture = CultureInfo.CurrentUICulture;
        var family = GetLocalized(glyph.FamilyNames, culture);
        var face = GetLocalized(glyph.FaceNames, culture);
        var bold = glyph.Weight.ToOpenTypeWeight() >= FontWeights.SemiBold.ToOpenTypeWeight();
        var italic = glyph.Style == FontStyles.Italic || glyph.Style == FontStyles.Oblique;
        return (family, face, bold, italic);
    }

    private static string GetLocalized(IEnumerable<KeyValuePair<CultureInfo, string>> values, CultureInfo culture)
    {
        var entries = values.ToList();
        return entries.FirstOrDefault(item => Equals(item.Key, culture)).Value
            ?? entries.FirstOrDefault().Value
            ?? string.Empty;
    }

    private static string GetFamilyName(WpfFontFamily family)
    {
        var names = family.FamilyNames;
        return names[XmlLanguage.GetLanguage(CultureInfo.CurrentUICulture.Name)]
            ?? names.Values.Cast<string>().FirstOrDefault()
            ?? family.Source;
    }

    private static IReadOnlyList<WpfFontFamily> GetLocalFamilies(string directory)
        {
            var key = Path.GetFullPath(directory);
            if (LocalFamilyCache.TryGetValue(key, out var cached)) return cached;

            var uri = new Uri(key.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
            var families = Fonts.GetFontFamilies(uri).ToList();
            LocalFamilyCache[key] = families;
            return families;
        }

        /// <summary>
            /// Get available font faces/styles for a given font family name.
            /// Returns a list of available typefaces with their actual weight names.
            /// </summary>
            public static IReadOnlyList<FontFaceOption> GetAvailableFaces(string familyName)
            {
                if (string.IsNullOrWhiteSpace(familyName))
                    return GetDefaultFaces();

                var faces = new List<FontFaceOption>();
    
                // Find the font family from system fonts
                var family = Fonts.SystemFontFamilies.FirstOrDefault(f => 
                    string.Equals(GetFamilyName(f), familyName, StringComparison.OrdinalIgnoreCase));
    
                if (family is null)
                    return GetDefaultFaces();

                // Collect all typefaces from the family with their actual names
                var typefaces = family.GetTypefaces();
                var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var typeface in typefaces)
                {
                    // Get the face name (e.g., "Light", "SemiBold Italic", "Black")
                    var faceName = GetFaceName(typeface);
                    if (string.IsNullOrWhiteSpace(faceName) || seenNames.Contains(faceName))
                        continue;
            
                    seenNames.Add(faceName);
            
                    var isItalic = typeface.Style == FontStyles.Italic || typeface.Style == FontStyles.Oblique;
                    var weight = typeface.Weight.ToOpenTypeWeight();
            
                    // Create a tag that encodes weight and style for later use
                    var tag = $"{weight}|{(isItalic ? "italic" : "normal")}";
            
                    faces.Add(new FontFaceOption 
                    { 
                        DisplayName = faceName, 
                        Tag = tag,
                        IsBold = weight >= FontWeights.SemiBold.ToOpenTypeWeight(),
                        IsItalic = isItalic
                    });
                }

                // Sort by weight (ascending), then by italic (non-italic first)
                faces = faces
                    .OrderBy(f => int.Parse(f.Tag.Split('|')[0]))
                    .ThenBy(f => f.IsItalic ? 1 : 0)
                    .ToList();

                // If no faces found, return defaults
                return faces.Count > 0 ? faces : GetDefaultFaces();
            }

            private static string GetFaceName(Typeface typeface)
            {
                // Try to get a readable face name from the typeface
                var culture = CultureInfo.CurrentUICulture;
        
                // Try to get face name from the family's typeface collection
                // The face name usually comes from the font's naming table
                var weight = typeface.Weight;
                var style = typeface.Style;
        
                // Build a readable name from weight and style
                var weightName = weight.ToOpenTypeWeight() switch
                {
                    <= 100 => "Thin",
                    <= 200 => "ExtraLight",
                    <= 300 => "Light",
                    <= 350 => "SemiLight",
                    <= 400 => "Regular",
                    <= 450 => "Medium",
                    <= 500 => "SemiBold",
                    <= 600 => "SemiBold",
                    <= 700 => "Bold",
                    <= 800 => "ExtraBold",
                    <= 900 => "Black",
                    _ => "ExtraBlack"
                };
        
                var styleName = style == FontStyles.Italic ? " Italic" 
                              : style == FontStyles.Oblique ? " Oblique" 
                              : "";
        
                var name = weightName + styleName;
        
                // For Regular non-italic, just return "Regular"
                if (name == "Regular") return "Regular";
        
                return name.Trim();
            }

        private static IReadOnlyList<FontFaceOption> GetDefaultFaces() => new List<FontFaceOption>
        {
            new() { DisplayName = "Regular", Tag = "regular", IsBold = false, IsItalic = false },
            new() { DisplayName = "Bold", Tag = "bold", IsBold = true, IsItalic = false },
            new() { DisplayName = "Italic", Tag = "italic", IsBold = false, IsItalic = true },
            new() { DisplayName = "Bold Italic", Tag = "bold-italic", IsBold = true, IsItalic = true }
        }.AsReadOnly();
    }
