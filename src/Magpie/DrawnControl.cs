namespace Magpie;

/// <summary>The base of the app's custom-painted controls: buffered full-control painting that keeps the keyboard away, and hover tracking over drawn parts that subclasses describe with HitTest and TipText, giving the part under the mouse, the hand cursor, a tooltip and a repaint when it changes.</summary>
abstract class DrawnControl : Control
{
    // ====================
    // Constants
    // ====================
    // How far one wheel notch scrolls, at 100% scale
    internal const int NotchPixels = 72;

    // ====================
    // Properties
    // ====================
    /// <summary>The part under the mouse, or -1.</summary>
    protected int HoverPart { get; private set; } = -1;

    // ====================
    // Fields
    // ====================
    ToolTip? tip;
    string? shownTip;

    // ====================
    // Constructor
    // ====================
    protected DrawnControl()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        // A second click inside the double-click time would otherwise arrive as a double-click and miss OnMouseClick
        SetStyle(ControlStyles.StandardDoubleClick, false);
    }

    // ====================
    // Control Overrides
    // ====================
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        MoveHover(e.Location);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (HoverPart >= 0)
            ClearHover();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            tip?.Dispose();
        base.Dispose(disposing);
    }

    // ====================
    // Hover Parts
    // ====================
    /// <summary>The part at a point, or -1.</summary>
    protected virtual int HitTest(Point point) => -1;

    /// <summary>The tooltip for a part, or null for none.</summary>
    protected virtual string? TipText(int part) => null;

    protected void MoveHover(Point point)
    {
        int part = HitTest(point);
        if (part == HoverPart)
            return;
        HoverPart = part;
        Cursor = part >= 0 ? Cursors.Hand : Cursors.Default;
        ShowTip(part >= 0 ? TipText(part) : null);
        Invalidate();
    }

    /// <summary>Forgets the part under the mouse, as when the mouse leaves, and repaints; the next move finds it again.</summary>
    protected void ClearHover()
    {
        if (HoverPart >= 0)
            Cursor = Cursors.Default;
        HoverPart = -1;
        ShowTip(null);
        Invalidate();
    }

    // ====================
    // Internal Helpers
    // ====================
    /// <summary>The control's tooltip, which also serves its child controls.</summary>
    protected ToolTip Tip => tip ??= new ToolTip();

    /// <summary>A length in pixels at 100% scale, in this screen's scale.</summary>
    protected int S(int pixels) => Palette.Scale(pixels, this);

    void ShowTip(string? text)
    {
        if (text == shownTip)
            return;
        shownTip = text;
        Tip.Hide(this);
        Tip.SetToolTip(this, text);
    }
}
