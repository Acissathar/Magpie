using System.Drawing.Drawing2D;

namespace Magpie;

/// <summary>A native text box inside a rounded frame in the app's colors; the frame turns accent while the box has the keyboard. A title field shows its frame only on hover or focus.</summary>
sealed class TextField : DrawnControl
{
    // ====================
    // Constants
    // ====================
    // Wider than any screen, so a proposal at or past it is the unbounded one
    const int MaxProposedWidth = 16384;

    // ====================
    // Properties
    // ====================
    public TextBox Box { get; }

    // ====================
    // Fields
    // ====================
    readonly Face face;
    readonly int lineCount;
    readonly bool isTitle;

    // ====================
    // Constructor
    // ====================
    /// <param name="lines">How many lines tall the field is; more than one makes it a wrapping, scrolling text area.</param>
    public TextField(Face face, int lines, bool isTitle, string placeholder)
    {
        this.face = face;
        lineCount = lines;
        this.isTitle = isTitle;
        AutoSize = true;
        Box = FormParts.PlainTextBox(FillColor, placeholder);
        Box.Multiline = Box.AcceptsReturn = lines > 1;
        Controls.Add(Box);
        Box.KeyPress += HandleBoxKeyPress;
        Box.GotFocus += HandleStateChanged;
        Box.LostFocus += HandleStateChanged;
        Box.MouseEnter += HandleStateChanged;
        Box.MouseLeave += HandleStateChanged;
        MouseEnter += HandleStateChanged;
        MouseLeave += HandleStateChanged;
    }

    // ====================
    // Control Overrides
    // ====================
    /// <summary>The frame's height is the box's lines plus the padding, at the current screen scale; its width is the proposed one, or the width it has when none is proposed.</summary>
    public override Size GetPreferredSize(Size proposedSize)
    {
        // A parent's default layout offers an AutoSize child an unbounded width, which would stretch the field over its neighbors
        int width = proposedSize.Width is > 0 and < MaxProposedWidth ? proposedSize.Width : Width;
        return new Size(width, lineCount * Faces.Get(face, this).Height + (S(5) + 1) * 2);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Palette.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Palette.DrawFieldFrame(g, ClientRectangle, this, FillColor, Box.Focused, !isTitle || IsMouseOver);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        LayoutBox();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        LayoutBox();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Box.Focus();
    }

    // ====================
    // Event Handlers
    // ====================
    void HandleStateChanged(object? sender, EventArgs e) => Invalidate();

    // A one-line box has no use for Enter and beeps at it
    void HandleBoxKeyPress(object? sender, KeyPressEventArgs e)
    {
        if (e.KeyChar == '\r' && lineCount == 1)
            e.Handled = true;
    }

    // ====================
    // Internal Helpers
    // ====================
    Color FillColor => isTitle ? Palette.Panel : Palette.Bg;

    // The mouse is over the frame or the box inside it
    bool IsMouseOver => ClientRectangle.Contains(PointToClient(Cursor.Position));

    void LayoutBox()
    {
        Box.Font = Faces.Get(face, this);
        int padX = S(8), padY = S(5) + 1;
        int height = lineCount > 1 ? Height - padY * 2 : Box.Height;
        Box.SetBounds(padX, lineCount > 1 ? padY : (Height - height) / 2, Math.Max(0, Width - padX * 2), Math.Max(0, height));
    }
}
