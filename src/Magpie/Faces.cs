namespace Magpie;

/// <summary>The fonts the custom-drawn controls use; sizes are in pixels at 100% scale.</summary>
enum Face
{
    Body,
    Bold,
    Semibold,
    Small,
    CountText,
    Brand,
    SmallButton,
    Mono,
    Title,
    Large,
    Banner,
}

/// <summary>Creates each face once per screen scale, so drawing and Palette.Scale agree on every monitor; the fonts live as long as the app.</summary>
static class Faces
{
    // ====================
    // Fields
    // ====================
    static readonly Dictionary<(Face Face, int Dpi), Font> cache = new();

    // ====================
    // Public Methods
    // ====================
    public static Font Get(Face face, Control control)
    {
        var key = (face, control.DeviceDpi);
        if (!cache.TryGetValue(key, out var font))
            cache[key] = font = Create(face, key.DeviceDpi);
        return font;
    }

    // ====================
    // Internal Helpers
    // ====================
    static Font Create(Face face, int dpi)
    {
        var (family, pixels, style) = face switch
        {
            Face.Bold => ("Segoe UI", 13f, FontStyle.Bold),
            Face.Semibold => ("Segoe UI Semibold", 13f, FontStyle.Regular),
            Face.Small => ("Segoe UI", 11f, FontStyle.Regular),
            Face.CountText => ("Segoe UI", 12f, FontStyle.Regular),
            Face.Brand => ("Segoe UI", 15f, FontStyle.Bold),
            Face.SmallButton => ("Segoe UI", 11.5f, FontStyle.Regular),
            Face.Mono => ("Consolas", 11f, FontStyle.Regular),
            Face.Title => ("Segoe UI", 18f, FontStyle.Bold),
            Face.Large => ("Segoe UI", 14f, FontStyle.Regular),
            Face.Banner => ("Segoe UI", 22f, FontStyle.Bold),
            _ => ("Segoe UI", 13f, FontStyle.Regular),
        };
        return new Font(family, pixels * dpi / 96f, style, GraphicsUnit.Pixel);
    }
}
