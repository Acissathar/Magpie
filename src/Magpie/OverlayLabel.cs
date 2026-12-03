using System.Drawing.Drawing2D;

namespace Magpie;

/// <summary>A small rounded label floating at the bottom of its parent, hidden while it has no text, and never taking the mouse. The toast shows a message for a few seconds; the status pill shows progress text until it is cleared.</summary>
sealed class OverlayLabel : DrawnControl
{
    // ====================
    // Constants
    // ====================
    const int InfoMilliseconds = 2000;
    const int ErrorMilliseconds = 5000;

    // ====================
    // Fields
    // ====================
    readonly System.Windows.Forms.Timer hideTimer = new();
    readonly bool isToast;
    Color fill;

    // ====================
    // Constructor
    // ====================
    OverlayLabel(bool isToast)
    {
        this.isToast = isToast;
        fill = isToast ? Palette.Accent : Palette.Panel2;
        Visible = false;
        // Anchored to the bottom only, the toast stays centered as the parent resizes; the status pill keeps its place at the left
        Anchor = isToast ? AnchorStyles.Bottom : AnchorStyles.Bottom | AnchorStyles.Left;
        hideTimer.Tick += HandleHideTimerTick;
    }

    // ====================
    // Control Overrides
    // ====================
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int radius = S(6);
        Palette.FillRounded(g, fill, ClientRectangle, radius);
        if (!isToast)
            Palette.OutlineRounded(g, Palette.Line, ClientRectangle, radius);
        var textBounds = Rectangle.Inflate(ClientRectangle, -PadX, -PadY);
        Palette.DrawText(g, Text, TextFace, textBounds, isToast ? Palette.Ink : Palette.Dim, isToast ? Palette.Wrapped : Palette.Left);
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Reposition();
    }

    protected override void WndProc(ref Message m)
    {
        if (!FormParts.PassHitTest(ref m))
            base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            hideTimer.Dispose();
        base.Dispose(disposing);
    }

    // ====================
    // Event Handlers
    // ====================
    void HandleHideTimerTick(object? sender, EventArgs e)
    {
        hideTimer.Stop();
        SetText("");
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>A bold message in the middle, wrapped to about half the window, that replaces any message showing.</summary>
    public static OverlayLabel CreateToast() => new(true);

    /// <summary>A dim one-line pill at the bottom left.</summary>
    public static OverlayLabel CreateStatus() => new(false);

    /// <summary>Shows the message in the accent color, or in red when it is an error, then hides it.</summary>
    public void Show(string text, bool isError)
    {
        fill = isError ? Palette.Danger : Palette.Accent;
        SetText(text);
        hideTimer.Stop();
        hideTimer.Interval = isError ? ErrorMilliseconds : InfoMilliseconds;
        hideTimer.Start();
    }

    /// <summary>Shows the text until it is replaced; empty text hides the label.</summary>
    public void SetText(string text)
    {
        Text = text;
        Visible = text.Length > 0;
        Reposition();
        if (text.Length > 0)
            BringToFront();
        Invalidate();
    }

    // ====================
    // Internal Helpers
    // ====================
    Font TextFace => Faces.Get(isToast ? Face.Semibold : Face.Body, this);

    int PadX => S(isToast ? 14 : 12);

    int PadY => S(isToast ? 6 : 5);

    void Reposition()
    {
        if (Parent == null || Text.Length == 0)
            return;
        int parentWidth = Parent.ClientSize.Width;
        int maxWidth = (int)(parentWidth * (isToast ? 0.5 : 0.6));
        var textSize = isToast ? Palette.TextSize(Text, TextFace, Math.Max(1, maxWidth - PadX * 2)) : Palette.TextSize(Text, TextFace);
        int width = Math.Min(textSize.Width + PadX * 2, maxWidth);
        int height = textSize.Height + PadY * 2;
        int x = isToast ? (parentWidth - width) / 2 : S(12);
        int bottomMargin = S(isToast ? 70 : 12);
        SetBounds(x, Parent.ClientSize.Height - bottomMargin - height, width, height);
    }
}
