using System.Drawing.Drawing2D;

namespace Magpie;

/// <summary>The overlay that shows one dialog card centered over the dimmed window, above the viewer and under the toast and the status pill. While a card is shown it takes Esc and Tab, and the keys the form would give the viewer or the grid go nowhere.</summary>
sealed class DialogHost : Overlay
{
    // ====================
    // Constants
    // ====================
    // Pixels at 100% scale
    const int NarrowWidth = 520;
    const int WideWidth = 1100;
    const int CardRadius = 10;
    // The card sits inside its rounded outline by this much, so its square corners stay within the curve
    const int CardInset = 3;
    static readonly Color Veil = Color.FromArgb(178, 5, 8, 12);

    // ====================
    // Properties
    // ====================
    public bool IsOpen => current != null;

    /// <summary>The tallest a card may be, leaving a margin of the window around it.</summary>
    public int MaxCardHeight => (int)(Height * 0.92);

    // ====================
    // Fields
    // ====================
    DialogCard? current;
    // The control that had the keyboard when the dialog opened
    Control? previousFocus;
    // The card's rounded outline, which the card sits inside
    Rectangle outline;

    // ====================
    // Constructor
    // ====================
    public DialogHost() : base(Veil)
    {
    }

    // ====================
    // Control Overrides
    // ====================
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (current == null)
            return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        int radius = Palette.Scale(CardRadius, this);
        Palette.FillRounded(e.Graphics, Palette.Panel, outline, radius);
        Palette.OutlineRounded(e.Graphics, Palette.Line, outline, radius);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        LayoutCard();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        current?.ApplyScale();
        LayoutCard();
    }

    // ====================
    // Event Handlers
    // ====================
    void HandleCardCloseRequested() => Close();

    void HandleCardContentResized() => LayoutCard();

    // ====================
    // Public Methods
    // ====================
    /// <summary>Whether the card is the one shown.</summary>
    public bool IsShowing(DialogCard card) => current == card;

    /// <summary>Shows the card over the window and takes the keyboard; no other card is shown.</summary>
    public void Show(DialogCard card)
    {
        if (Parent is not { } parent)
            return;
        if (card.Parent != this)
            Controls.Add(card);
        Bounds = parent.ClientRectangle;
        current = card;
        card.OnCloseRequested += HandleCardCloseRequested;
        card.OnContentResized += HandleCardContentResized;
        card.ApplyScale();
        LayoutCard();
        previousFocus = FindForm()?.ActiveControl;
        TakeBackdrop();
        Visible = true;
        card.Visible = true;
        Focus();
    }

    /// <summary>Hides the card and the dimmed window, and gives the keyboard back to the control that had it; nothing happens while the card is busy.</summary>
    public override void Close()
    {
        if (current is not { CanClose: true } closing)
            return;
        closing.OnCloseRequested -= HandleCardCloseRequested;
        closing.OnContentResized -= HandleCardContentResized;
        closing.Visible = false;
        current = null;
        Visible = false;
        DropBackdrop();
        previousFocus?.Focus();
        previousFocus = null;
        closing.HandleClosed();
    }

    // ====================
    // Internal Helpers
    // ====================
    void LayoutCard()
    {
        if (current == null)
            return;
        int inset = Palette.Scale(CardInset, this);
        int width = Math.Min(Palette.Scale(current.IsWide ? WideWidth : NarrowWidth, this), (int)(Width * (current.IsWide ? 0.96 : 0.94)));
        current.Width = width - inset * 2;
        int height = Math.Min(current.PreferredHeight() + inset * 2, MaxCardHeight);
        outline = new Rectangle((Width - width) / 2, (Height - height) / 2, width, height);
        current.Bounds = Rectangle.Inflate(outline, -inset, -inset);
        // A card that was shrunk to nothing, as when the window is minimized, does not lay its sections out again by itself
        current.PerformLayout();
        Invalidate();
    }
}
