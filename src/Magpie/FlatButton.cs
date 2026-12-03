using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace Magpie;

/// <summary>A button drawn in the app's flat rounded style: plain, filled with the accent color when IsPrimary, or outlined in red when IsDanger. It sizes itself to its text.</summary>
sealed class FlatButton : Button
{
    // ====================
    // Properties
    // ====================
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsPrimary { get; init; }
    /// <summary>Smaller text and padding, for buttons inside panels.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsSmall { get; init; }
    /// <summary>Red outline and text, filling red on hover, for buttons that delete.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsDanger { get; init; }

    // ====================
    // Fields
    // ====================
    bool isHovered;

    // ====================
    // Constructor
    // ====================
    public FlatButton(string text)
    {
        Text = text;
        FlatStyle = FlatStyle.Flat;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
    }

    // ====================
    // Button Overrides
    // ====================
    public override Size GetPreferredSize(Size proposedSize)
    {
        var text = Palette.TextSize(Text, TextFace);
        int padX = Palette.Scale(IsSmall ? 8 : 10, this) + 1, padY = Palette.Scale(IsSmall ? 1 : 4, this) + 1;
        return new Size(text.Width + padX * 2, text.Height + padY * 2);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var back = Parent?.BackColor ?? Palette.Bg;
        g.Clear(back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = ClientRectangle;
        int radius = Palette.Scale(6, this);
        Color Faded(Color color) => Enabled ? color : Palette.Mix(back, color, Palette.FadedShare);
        var fill = IsPrimary ? (isHovered ? Palette.Accent2 : Palette.Accent) : IsDanger ? (isHovered ? Palette.Danger : back) : Palette.Panel2;
        Palette.FillRounded(g, Faded(fill), bounds, radius);
        Palette.OutlineRounded(g, Faded(IsPrimary ? fill : IsDanger ? Palette.Danger : isHovered ? Palette.Accent : Palette.Line), bounds, radius);
        Palette.DrawText(g, Text, TextFace, bounds, Faded(IsPrimary || (IsDanger && isHovered) ? Palette.Ink : IsDanger ? Palette.Danger : Palette.Text), Palette.Centered);
        if (!Focused || !ShowFocusCues)
            return;
        // A primary button is already accent-filled, so its ring is the text color
        var ring = IsPrimary ? Palette.Text : Palette.Accent;
        Palette.OutlineRounded(g, ring, bounds, radius);
        Palette.OutlineRounded(g, ring, Rectangle.Inflate(bounds, -1, -1), radius);
    }

    // A button disabled under the pointer gets no MouseLeave, so it drops its hover here
    protected override void OnEnabledChanged(EventArgs e)
    {
        isHovered = false;
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        isHovered = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        isHovered = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    // ====================
    // Internal Helpers
    // ====================
    Font TextFace => Faces.Get(IsSmall ? Face.SmallButton : IsPrimary ? Face.Bold : Face.Body, this);
}
