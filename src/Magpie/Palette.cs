using System.Drawing.Drawing2D;

namespace Magpie;

/// <summary>The app's blue-gray colors and the shared drawing helpers every custom-drawn control uses; UI thread only.</summary>
static class Palette
{
    // ====================
    // Constants
    // ====================
    public static readonly Color Bg = ColorTranslator.FromHtml("#1b2330");
    public static readonly Color Panel = ColorTranslator.FromHtml("#232d3d");
    public static readonly Color Panel2 = ColorTranslator.FromHtml("#2c384b");
    public static readonly Color Header = ColorTranslator.FromHtml("#2e3c50");
    public static readonly Color Line = ColorTranslator.FromHtml("#38465c");
    public static readonly Color Text = ColorTranslator.FromHtml("#dde6f3");
    public static readonly Color Dim = ColorTranslator.FromHtml("#93a4bd");
    public static readonly Color Accent = ColorTranslator.FromHtml("#6a93cf");
    public static readonly Color Accent2 = ColorTranslator.FromHtml("#a9c8f5");
    public static readonly Color Ink = ColorTranslator.FromHtml("#0d1522");
    public static readonly Color Danger = ColorTranslator.FromHtml("#d46a6a");
    public static readonly Color Warn = ColorTranslator.FromHtml("#d9b25c");
    public static readonly Color Well = ColorTranslator.FromHtml("#111821");
    static readonly Color ThumbCheckerLight = ColorTranslator.FromHtml("#151d28");
    // How much of its colors a disabled or dimmed thing keeps over what is behind it, for Mix
    public const double FadedShare = 0.4;

    // How text is drawn: one line from the left, one line centered, or wrapped from the left
    public const TextFormatFlags Left = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.Left;
    public const TextFormatFlags Centered = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter;
    public const TextFormatFlags Wrapped = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.WordBreak | TextFormatFlags.Left;
    const TextFormatFlags MeasureLine = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
    const TextFormatFlags MeasureWrapped = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;

    // ====================
    // Fields
    // ====================
    static readonly Dictionary<Color, SolidBrush> brushes = new();
    static readonly Dictionary<Color, Pen> pens = new();
    static readonly Dictionary<int, TextureBrush> thumbCheckers = new();
    static readonly GraphicsPath roundPath = new();
    static readonly Point[] triangle = new Point[3];

    // ====================
    // Public Methods
    // ====================
    /// <summary>Pixels for a size given at 100% scale.</summary>
    public static int Scale(int pixels, Control control) => pixels * control.DeviceDpi / 96;

    /// <summary>The color a given share of the way from back to front, for fading a color toward what is behind it.</summary>
    public static Color Mix(Color back, Color front, double share) => Color.FromArgb(
        (int)(back.R + (front.R - back.R) * share),
        (int)(back.G + (front.G - back.G) * share),
        (int)(back.B + (front.B - back.B) * share));

    public static Brush Brush(Color color) => Cached(brushes, color, c => new SolidBrush(c));

    public static Pen Pen(Color color) => Cached(pens, color, c => new Pen(c));

    /// <summary>A one-pixel line in the border color, docked to a side of its container.</summary>
    public static Panel Rule(DockStyle dock) => new() { Dock = dock, BackColor = Line, Size = new Size(1, 1), Margin = Padding.Empty };

    /// <summary>A brush tiling a checkerboard of squares, dark at the top left and light at the top right; the caller disposes it.</summary>
    public static TextureBrush BuildChecker(int square, Color dark, Color light)
    {
        using var tile = new Bitmap(square * 2, square * 2);
        using (var g = Graphics.FromImage(tile))
        {
            g.Clear(dark);
            g.FillRectangle(Brush(light), square, 0, square, square);
            g.FillRectangle(Brush(light), 0, square, square, square);
        }
        return new TextureBrush(tile);
    }

    /// <summary>Fills the box with the checkerboard behind a thumbnail, with squares of 8 pixels at 100% scale; one brush per screen scale lives as long as the app.</summary>
    public static void FillThumbChecker(Graphics g, Rectangle box, Control owner)
    {
        if (!thumbCheckers.TryGetValue(owner.DeviceDpi, out var brush))
            thumbCheckers[owner.DeviceDpi] = brush = BuildChecker(Scale(8, owner), Well, ThumbCheckerLight);
        brush.ResetTransform();
        brush.TranslateTransform(box.X, box.Y);
        g.FillRectangle(brush, box);
    }

    /// <summary>Draws the two-pixel accent ring around the bounds that marks a picked or playing item.</summary>
    public static void DrawHighlightRing(Graphics g, Rectangle bounds, int radius)
    {
        for (int grow = 1; grow <= 2; grow++)
            OutlineRounded(g, Accent, Rectangle.Inflate(bounds, grow, grow), radius + grow);
    }

    /// <summary>Draws the round accent play button in the bounds, brighter when lit, with a stop square instead of the triangle when isStop.</summary>
    public static void DrawPlayButton(Graphics g, Rectangle bounds, bool isLit, bool isStop)
    {
        g.FillEllipse(Brush(isLit ? Accent2 : Accent), bounds);
        var ink = Brush(Ink);
        int centerX = bounds.X + bounds.Width / 2, centerY = bounds.Y + bounds.Height / 2;
        if (isStop)
        {
            int half = bounds.Width * 3 / 20;
            g.FillRectangle(ink, centerX - half, centerY - half, half * 2, half * 2);
            return;
        }
        int halfHeight = bounds.Width * 17 / 100, halfWidth = bounds.Width * 15 / 100, shift = bounds.Width / 28;
        triangle[0] = new Point(centerX - halfWidth + shift, centerY - halfHeight);
        triangle[1] = new Point(centerX - halfWidth + shift, centerY + halfHeight);
        triangle[2] = new Point(centerX + halfWidth + shift, centerY);
        g.FillPolygon(ink, triangle);
    }

    public static void FillRounded(Graphics g, Color color, Rectangle bounds, int radius)
    {
        RoundRectangle(bounds, radius);
        g.FillPath(Brush(color), roundPath);
    }

    /// <summary>Strokes a one-pixel outline inside the bounds.</summary>
    public static void OutlineRounded(Graphics g, Color color, Rectangle bounds, int radius)
    {
        RoundRectangle(new Rectangle(bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1), radius);
        g.DrawPath(Pen(color), roundPath);
    }

    /// <summary>Draws the image as large as fits the box, centered, keeping its proportions.</summary>
    public static void DrawFitted(Graphics g, Image image, Rectangle box)
    {
        float scale = Math.Min((float)box.Width / image.Width, (float)box.Height / image.Height);
        int width = (int)(image.Width * scale), height = (int)(image.Height * scale);
        g.DrawImage(image, box.X + (box.Width - width) / 2, box.Y + (box.Height - height) / 2, width, height);
    }

    /// <summary>Draws a field's rounded frame in the bounds, at the scale of the owner: filled, outlined when asked, and a double accent outline while focused.</summary>
    public static void DrawFieldFrame(Graphics g, Rectangle bounds, Control owner, Color fill, bool isFocused, bool isOutlined)
    {
        int radius = Scale(6, owner);
        FillRounded(g, fill, bounds, radius);
        if (isFocused)
        {
            OutlineRounded(g, Accent, bounds, radius);
            OutlineRounded(g, Accent, Rectangle.Inflate(bounds, -1, -1), radius);
        }
        else if (isOutlined)
            OutlineRounded(g, Line, bounds, radius);
    }

    /// <summary>Draws text in the bounds; flags is Left, Centered or Wrapped.</summary>
    public static void DrawText(Graphics g, string text, Font font, Rectangle bounds, Color color, TextFormatFlags flags) =>
        TextRenderer.DrawText(g, text, font, bounds, color, flags);

    /// <summary>The size of one line of text.</summary>
    public static Size TextSize(string text, Font font) => TextRenderer.MeasureText(text, font, Size.Empty, MeasureLine);

    /// <summary>The size of text wrapped to a width, as the Wrapped flags draw it.</summary>
    public static Size TextSize(string text, Font font, int maxWidth) => TextRenderer.MeasureText(text, font, new Size(maxWidth, 0), MeasureWrapped);

    // ====================
    // Internal Helpers
    // ====================
    static T Cached<T>(Dictionary<Color, T> cache, Color color, Func<Color, T> create)
    {
        if (!cache.TryGetValue(color, out var value))
            cache[color] = value = create(color);
        return value;
    }

    static void RoundRectangle(Rectangle bounds, int radius)
    {
        int diameter = Math.Max(1, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
        roundPath.Reset();
        roundPath.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        roundPath.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        roundPath.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        roundPath.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        roundPath.CloseFigure();
    }
}
