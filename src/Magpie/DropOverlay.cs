using System.Drawing.Drawing2D;

namespace Magpie;

/// <summary>The overlay shown while files are dragged over the window: the window as it was under a blue veil with a dashed border and one line of words. It never takes the keyboard, and it sits under the toast and the status pill and over the dialogs.</summary>
sealed class DropOverlay : Overlay
{
    // ====================
    // Constants
    // ====================
    // Pixels at 100% scale
    const int BorderWidth = 3;
    const int TextInset = 24;
    static readonly Color Veil = Color.FromArgb(209, 30, 50, 80);

    // ====================
    // Fields
    // ====================
    string message = "";

    // ====================
    // Constructor
    // ====================
    public DropOverlay() : base(Veil)
    {
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
    }

    // ====================
    // Control Overrides
    // ====================
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int border = Palette.Scale(BorderWidth, this);
        using var pen = new Pen(Palette.Accent2, border) { DashStyle = DashStyle.Dash };
        e.Graphics.DrawRectangle(pen, border / 2, border / 2, Width - border, Height - border);
        Palette.DrawText(e.Graphics, message, Faces.Get(Face.Banner, this), Rectangle.Inflate(ClientRectangle, -Palette.Scale(TextInset, this), 0), Palette.Text, Palette.Centered);
    }

    // Clicks pass through to the window under it, so an overlay left up by a drag that never ended blocks nothing
    protected override void WndProc(ref Message m)
    {
        if (!FormParts.PassHitTest(ref m))
            base.WndProc(ref m);
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>Covers the window with the words over a picture of it as it is now.</summary>
    public void Open(string text)
    {
        if (Parent != null)
            Bounds = Parent.ClientRectangle;
        message = text;
        TakeBackdrop();
        Visible = true;
        Invalidate();
    }

    /// <summary>Hides the overlay and its picture of the window.</summary>
    public override void Close()
    {
        Visible = false;
        DropBackdrop();
    }

    // ====================
    // Testing Access
    // ====================
    internal string Message => message;
}
