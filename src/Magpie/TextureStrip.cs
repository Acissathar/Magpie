using System.Drawing.Drawing2D;
using Magpie.Core;

namespace Magpie;

/// <summary>A sideways row of thumbnails of the textures the viewer was opened with, the current one outlined and kept centered; a click asks the viewer to go to that texture and the wheel scrolls the row. Only the thumbnails in view are drawn and loaded.</summary>
sealed class TextureStrip : DrawnControl
{
    // ====================
    // Constants
    // ====================
    const int BandHeight = 88;
    const int ThumbSize = 64;
    const int Gap = 8;
    const int EdgePadding = 12;

    // ====================
    // Events
    // ====================
    /// <summary>A thumbnail was clicked; the position is its place in the list.</summary>
    public event Action<int>? OnEntryClicked;

    // ====================
    // Fields
    // ====================
    readonly ThumbCache thumbs;
    Library? library;
    List<Entry> entries = [];
    int current;
    int scrollX;

    // ====================
    // Constructor
    // ====================
    public TextureStrip()
    {
        thumbs = new ThumbCache(this);
        thumbs.OnLoaded += HandleThumbsLoaded;
    }

    // ====================
    // Control Overrides
    // ====================
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Palette.Bg);
        g.FillRectangle(Palette.Brush(Palette.Line), 0, 0, Width, 1);
        if (library == null)
            return;
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        thumbs.BeginFrame();
        int first = Math.Max(0, (scrollX - S(EdgePadding)) / Stride);
        for (int i = first; i < entries.Count; i++)
        {
            var box = ThumbBounds(i);
            if (box.X >= Width)
                break;
            PaintThumb(g, library, entries[i], box, i);
        }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        CenterCurrent();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        thumbs.Clear();
        ApplyScale();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left && HitTest(e.Location) is >= 0 and var position)
            OnEntryClicked?.Invoke(position);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ScrollTo(scrollX - e.Delta * S(NotchPixels) / 120);
        MoveHover(e.Location);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            thumbs.Dispose();
        base.Dispose(disposing);
    }

    // ====================
    // Event Handlers
    // ====================
    void HandleThumbsLoaded() => Invalidate();

    // ====================
    // Hover Parts
    // ====================
    // The part is the position in the list
    protected override int HitTest(Point point)
    {
        if (!ClientRectangle.Contains(point))
            return -1;
        int position = (point.X + scrollX - S(EdgePadding)) / Stride;
        return position < entries.Count && ThumbBounds(position).Contains(point) ? position : -1;
    }

    protected override string? TipText(int part) => entries[part].Name;

    // ====================
    // Public Methods
    // ====================
    /// <summary>Sets the list the strip shows and the library its thumbnails are read from.</summary>
    public void SetEntries(Library openLibrary, List<Entry> list)
    {
        library = openLibrary;
        entries = list;
    }

    /// <summary>Outlines the entry at the position and scrolls it to the middle, as far as the ends of the row allow.</summary>
    public void SetCurrent(int position)
    {
        current = position;
        CenterCurrent();
    }

    /// <summary>Sets the band's height for the screen scale.</summary>
    public void ApplyScale() => Height = S(BandHeight);

    /// <summary>Disposes every loaded thumbnail; the visible ones load again on the next paint.</summary>
    public void FreeThumbnails() => thumbs.Clear();

    /// <summary>Drops the thumbnails that could not be read, so one made since loads on the next paint.</summary>
    public void ForgetFailedThumbnails() => thumbs.ForgetFailed();

    // ====================
    // Testing Access
    // ====================
    internal int Count => entries.Count;

    internal int CurrentPosition => current;

    internal int LoadedThumbnails => thumbs.Count;

    internal int PendingThumbnails => thumbs.PendingCount;

    // ====================
    // Layout
    // ====================
    int Stride => S(ThumbSize + Gap);

    // Where the thumbnail at the position is in the control; it may be scrolled out of view
    internal Rectangle ThumbBounds(int position) => new(S(EdgePadding) + position * Stride - scrollX, (Height - S(ThumbSize)) / 2, S(ThumbSize), S(ThumbSize));

    // The thumbnails move under a still mouse, so the hover is dropped until the mouse moves again
    void CenterCurrent()
    {
        ScrollTo(S(EdgePadding) + current * Stride + S(ThumbSize) / 2 - Width / 2);
        ClearHover();
    }

    // Moves the row, keeping its first and last thumbnails from passing the edges
    void ScrollTo(int value)
    {
        int rowWidth = S(EdgePadding) * 2 + entries.Count * Stride - S(Gap);
        scrollX = Math.Clamp(value, 0, Math.Max(0, rowWidth - Width));
        Invalidate();
    }

    // ====================
    // Painting
    // ====================
    // The cover map on the checkerboard, outlined as the grid outlines a picked card when it is the current one
    void PaintThumb(Graphics g, Library openLibrary, Entry entry, Rectangle box, int position)
    {
        Palette.FillThumbChecker(g, box, this);
        if (entry.CoverIndex() is >= 0 and var cover
            && thumbs.Get(ThumbCache.KeyOf(openLibrary, entry.Id, entry.Files[cover]), box.Width) is { } image)
            Palette.DrawFitted(g, image, box);
        if (position == current)
            Palette.DrawHighlightRing(g, box, 0);
        Palette.OutlineRounded(g, position == current ? Palette.Accent2 : position == HoverPart ? Palette.Accent : Palette.Line, box, 0);
    }
}
