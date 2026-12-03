using System.Text.RegularExpressions;

namespace Magpie.Core;

/// <summary>Reads map kinds and texture names out of file names, such as Bricks076C_2K_NormalGL.png or brick_wall_02_diff_2k.jpg.</summary>
public static partial class FileNames
{
    // ====================
    // Constants
    // ====================
    static readonly Dictionary<string, MapKind> kindWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["color"] = MapKind.Color, ["colour"] = MapKind.Color, ["col"] = MapKind.Color, ["basecolor"] = MapKind.Color,
        ["diffuse"] = MapKind.Color, ["diff"] = MapKind.Color, ["albedo"] = MapKind.Color, ["alb"] = MapKind.Color,
        ["normal"] = MapKind.Normal, ["normalgl"] = MapKind.Normal, ["normaldx"] = MapKind.Normal, ["nrm"] = MapKind.Normal,
        ["nor"] = MapKind.Normal, ["norm"] = MapKind.Normal, ["nrml"] = MapKind.Normal,
        ["roughness"] = MapKind.Roughness, ["rough"] = MapKind.Roughness, ["rgh"] = MapKind.Roughness,
        ["metallic"] = MapKind.Metallic, ["metalness"] = MapKind.Metallic, ["metal"] = MapKind.Metallic, ["met"] = MapKind.Metallic,
        ["height"] = MapKind.Height, ["displacement"] = MapKind.Height, ["disp"] = MapKind.Height, ["displace"] = MapKind.Height, ["parallax"] = MapKind.Height,
        ["bump"] = MapKind.Bump,
        ["ao"] = MapKind.AmbientOcclusion, ["ambientocclusion"] = MapKind.AmbientOcclusion, ["occlusion"] = MapKind.AmbientOcclusion, ["occ"] = MapKind.AmbientOcclusion,
        ["specular"] = MapKind.Specular, ["spec"] = MapKind.Specular, ["spc"] = MapKind.Specular,
        ["gloss"] = MapKind.Gloss, ["glossiness"] = MapKind.Gloss,
        ["emissive"] = MapKind.Emissive, ["emission"] = MapKind.Emissive, ["emit"] = MapKind.Emissive, ["glow"] = MapKind.Emissive,
        ["opacity"] = MapKind.Opacity, ["alpha"] = MapKind.Opacity, ["mask"] = MapKind.Opacity, ["transparency"] = MapKind.Opacity, ["cutout"] = MapKind.Opacity,
    };

    // Words that say nothing about the texture itself, left out of names and tag suggestions
    static readonly HashSet<string> noiseWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "jpg", "jpeg", "png", "tga", "tif", "tiff", "psd", "exr", "bmp", "seamless", "tileable", "texture", "textures", "tex", "map", "maps",
        "px", "256", "512", "1024", "2048", "4096", "8192", "gl", "dx", "ambient", "base",
    };

    // Generic folder and file words that make poor tags
    static readonly HashSet<string> tagStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "new", "old", "copy", "final", "users", "desktop", "downloads", "documents", "saved", "assets", "folder", "images",
        "image", "pack", "free", "sample", "material", "materials", "pbr", "set", "version", "large", "small", "high", "low", "res",
    };

    // ====================
    // Public Methods
    // ====================
    /// <summary>Splits a file or folder name into words at separators, lower-to-upper case changes and letters followed by digits.</summary>
    public static List<string> Words(string name)
    {
        var spaced = WordBreak().Replace(name, " ");
        return Separators().Split(spaced).Where(w => w.Length > 0).ToList();
    }

    /// <summary>The kind the file name states (the last kind word wins, since kind words usually come last), or null when none is found.</summary>
    public static MapKind? KindOf(List<string> words, out int wordIndex)
    {
        for (wordIndex = words.Count - 1; wordIndex >= 0; wordIndex--)
            if (kindWords.TryGetValue(words[wordIndex], out var kind))
                return kind;
        return null;
    }

    /// <summary>The words that name the texture: the file name without its kind word, resolution and format words.</summary>
    public static List<string> NameWords(List<string> words, int kindWordIndex) =>
        words.Where((w, i) => i != kindWordIndex && !noiseWords.Contains(w) && !Resolution().IsMatch(w)).ToList();

    /// <summary>Title-cased display name, such as "Brick Wall 02".</summary>
    public static string DisplayName(List<string> nameWords) =>
        string.Join(' ', nameWords.Select(w => char.ToUpperInvariant(w[0]) + w[1..]));

    /// <summary>Lowercase tag suggestions from name words: the leading letters of each word, three letters or more.</summary>
    public static IEnumerable<string> TagWords(IEnumerable<string> words) =>
        words.Select(w => LeadingLetters().Match(w).Value.ToLowerInvariant())
            .Where(w => w.Length >= 3 && !noiseWords.Contains(w) && !tagStopWords.Contains(w) && !kindWords.ContainsKey(w));

    /// <summary>The name's words in lowercase joined by underscores and kept to 60 characters, such as "brick_wall_02" or "ambient_occlusion"; "texture" when it has none.</summary>
    public static string Snake(string name) => Cap(string.Join('_', Words(name)).ToLowerInvariant(), '_');

    /// <summary>A folder-safe id built from a display name, split into words as Snake does, such as "brick-wall-02".</summary>
    public static string Slug(string name) => Cap(string.Join('-', Words(name)).ToLowerInvariant(), '-');

    /// <summary>The name made usable as a Windows file or folder name: refused characters become underscores, trailing dots and spaces go, and device names such as CON get a leading underscore.</summary>
    public static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c)).Trim().TrimEnd('.', ' ');
        if (safe.Length == 0)
            return "Texture";
        return ReservedName().IsMatch(safe) ? "_" + safe : safe;
    }

    // ====================
    // Internal Helpers
    // ====================
    // The name kept to 60 characters without a separator left at the cut; "texture" when it is empty
    static string Cap(string name, char separator)
    {
        var capped = name.Length > 60 ? name[..60].TrimEnd(separator) : name;
        return capped.Length == 0 ? "texture" : capped;
    }

    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z])|(?<=[A-Za-z])(?=\d)")]
    private static partial Regex WordBreak();

    [GeneratedRegex(@"[^A-Za-z0-9]+")]
    private static partial Regex Separators();

    [GeneratedRegex(@"^\d+k$", RegexOptions.IgnoreCase)]
    private static partial Regex Resolution();

    [GeneratedRegex(@"^[A-Za-z]+")]
    private static partial Regex LeadingLetters();

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\..*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex ReservedName();
}
