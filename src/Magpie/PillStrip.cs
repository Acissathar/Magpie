using System.Drawing.Drawing2D;

namespace Magpie;

/// <summary>One pill: its label, the tooltip that explains it, and whether it is switched on.</summary>
readonly record struct Pill(string Text, string Tooltip, bool IsOn);

/// <summary>A row of rounded pills, optionally led by a dim word, drawn in one control; clicking a pill raises its index.</summary>
sealed class PillStrip : DrawnControl
{
    // ====================
    // Events
    // ====================
    public event Action<int>? OnPillClicked;

    // ====================
    // Fields
    // ====================
    internal Pill[] pills = [];
    string lead = "";
    Rectangle[] pillBounds = [];
    Rectangle leadBounds;
    Size contentSize;
    bool isMeasured;

    // ====================
    // Control Overrides
    // ====================
    public override Size GetPreferredSize(Size proposedSize)
    {
        Measure();
        return contentSize;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Measure();
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var font = Faces.Get(Face.Body, this);
        if (lead.Length > 0)
            Palette.DrawText(g, lead, font, leadBounds, Palette.Dim, Palette.Left);
        for (int i = 0; i < pills.Length; i++)
        {
            var bounds = pillBounds[i];
            var pill = pills[i];
            Palette.FillRounded(g, pill.IsOn ? Palette.Accent : Palette.Panel, bounds, bounds.Height / 2);
            Palette.OutlineRounded(g, pill.IsOn || i == HoverPart ? Palette.Accent : Palette.Line, bounds, bounds.Height / 2);
            Palette.DrawText(g, pill.Text, font, bounds, pill.IsOn ? Palette.Ink : Palette.Text, Palette.Centered);
        }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        int index = HitTest(e.Location);
        if (e.Button == MouseButtons.Left && index >= 0)
            ClickPill(index);
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        isMeasured = false;
        base.OnDpiChangedAfterParent(e);
    }

    protected override int HitTest(Point point)
    {
        for (int i = 0; i < pillBounds.Length; i++)
            if (pillBounds[i].Contains(point))
                return i;
        return -1;
    }

    protected override string? TipText(int part) => pills[part].Tooltip;

    // ====================
    // Public Methods
    // ====================
    /// <summary>Replaces the pills; lead is a dim word before them, or empty.</summary>
    public void SetPills(string lead, Pill[] pills)
    {
        this.lead = lead;
        this.pills = pills;
        ClearHover();
        isMeasured = false;
        Size = GetPreferredSize(Size.Empty);
        Invalidate();
    }

    // ====================
    // Internal Helpers
    // ====================
    internal void ClickPill(int index) => OnPillClicked?.Invoke(index);

    void Measure()
    {
        if (isMeasured)
            return;
        isMeasured = true;
        var font = Faces.Get(Face.Body, this);
        int gap = S(4), height = S(24), padX = S(10) + 1;
        int x = 0;
        leadBounds = Rectangle.Empty;
        if (lead.Length > 0)
        {
            int leadWidth = Palette.TextSize(lead, font).Width;
            leadBounds = new Rectangle(0, 0, leadWidth, height);
            x = leadWidth + gap;
        }
        pillBounds = new Rectangle[pills.Length];
        for (int i = 0; i < pills.Length; i++)
        {
            int width = Palette.TextSize(pills[i].Text, font).Width + padX * 2;
            pillBounds[i] = new Rectangle(x, 0, width, height);
            x += width + gap;
        }
        contentSize = new Size(Math.Max(0, x - gap), height);
    }
}
