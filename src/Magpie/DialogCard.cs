namespace Magpie;

/// <summary>The base of a dialog's card: a title across the top, a scrolling body of sections and, under a line, a row of buttons with some at the left and the rest at the right. The dialog host sizes it and centers it over the window.</summary>
abstract class DialogCard : Panel
{
    // ====================
    // Constants
    // ====================
    // Pixels at 100% scale; the space at each side of a section
    protected const int FieldPadding = 14;

    // ====================
    // Properties
    // ====================
    /// <summary>Whether the card takes the wider width a long list needs.</summary>
    public bool IsWide { get; }

    /// <summary>Whether the card lets the host close it; a card that is busy says no.</summary>
    public virtual bool CanClose => true;

    // ====================
    // Events
    // ====================
    /// <summary>The card asked to be closed.</summary>
    public event Action? OnCloseRequested;
    /// <summary>The sections' height changed, so the card may need another height.</summary>
    public event Action? OnContentResized;

    // ====================
    // Fields
    // ====================
    internal readonly Label titleLabel = new() { Dock = DockStyle.Top, AutoSize = false, AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Palette.Text };
    readonly TableLayoutPanel content = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1 };
    readonly Panel body = new() { Dock = DockStyle.Fill, AutoScroll = true };
    readonly Panel footer = new() { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
    readonly Panel footerRule = Palette.Rule(DockStyle.Bottom);
    protected readonly Action<string> setStatus;
    protected readonly Action<string, bool> toast;
    protected readonly FlatButton dismissButton;
    // Controls that wrap their contents at the card's width, and the hints among them with the font each takes
    readonly List<Control> wrapping = new();
    readonly List<(Label Label, Face Face)> hints = new();

    // ====================
    // Constructor
    // ====================
    /// <param name="isWide">Whether the card takes the wider width.</param>
    /// <param name="dismissText">The words on the button that closes the card.</param>
    /// <param name="toast">Shows a message over the window; true makes it an error.</param>
    /// <param name="setStatus">Shows progress text in the status pill; empty text hides it.</param>
    protected DialogCard(bool isWide, string dismissText, Action<string, bool> toast, Action<string> setStatus)
    {
        IsWide = isWide;
        this.toast = toast;
        this.setStatus = setStatus;
        dismissButton = new FlatButton(dismissText);
        dismissButton.Click += HandleDismissClicked;
        Visible = false;
        BackColor = Palette.Panel;
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.SizeChanged += HandleContentSizeChanged;
        body.Controls.Add(content);
        FormParts.UseDarkScrollbar(body);
        // The body takes the space left, so it goes first; the rest dock from the last added inward
        Controls.AddRange([body, footerRule, footer, titleLabel]);
    }

    // ====================
    // Control Overrides
    // ====================
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        FitWrapping();
    }

    // ====================
    // Event Handlers
    // ====================
    void HandleContentSizeChanged(object? sender, EventArgs e) => OnContentResized?.Invoke();

    void HandleDismissClicked(object? sender, EventArgs e) => RequestClose();

    // ====================
    // Public Methods
    // ====================
    /// <summary>The height that shows the whole card at its current width and scale.</summary>
    public int PreferredHeight() => titleLabel.Height + footer.GetPreferredSize(Size.Empty).Height + footerRule.Height + body.Padding.Vertical + content.GetPreferredSize(new Size(Width, 0)).Height;

    /// <summary>Sets the padding, spacing and fonts for the current screen scale; subclasses add their own.</summary>
    public virtual void ApplyScale()
    {
        int pad = Palette.Scale(16, this);
        titleLabel.Font = Faces.Get(Face.Title, this);
        titleLabel.Padding = new Padding(pad, Palette.Scale(12, this), pad, Palette.Scale(6, this));
        titleLabel.Height = titleLabel.Font.Height + titleLabel.Padding.Vertical;
        footer.Padding = new Padding(pad, Palette.Scale(10, this), pad, Palette.Scale(10, this));
        body.Padding = new Padding(0, Palette.Scale(8, this), 0, Palette.Scale(8, this));
        dismissButton.Margin = new Padding(0, 0, Palette.Scale(8, this), 0);
        foreach (var (hint, face) in hints)
        {
            hint.Font = Faces.Get(face, this);
            hint.Margin = new Padding(Palette.Scale(FieldPadding, this), 0, Palette.Scale(FieldPadding, this), Palette.Scale(8, this));
        }
        FitWrapping();
    }

    /// <summary>Called after the host has hidden the card.</summary>
    public virtual void HandleClosed()
    {
    }

    // ====================
    // Internal Helpers
    // ====================
    /// <summary>Puts the sections in the body, top to bottom; each takes the column's width and the height it needs.</summary>
    protected void SetSections(params Control[] sections)
    {
        // Each section keeps its own row, since a table gives a hidden control's cell to whichever control is shown first
        for (int row = 0; row < sections.Length; row++)
        {
            sections[row].Dock = DockStyle.Fill;
            content.Controls.Add(sections[row], 0, row);
        }
    }

    /// <summary>Puts the buttons in the footer: the left ones, then the space, then the right ones.</summary>
    protected void SetButtons(Control[] leftButtons, Control[] rightButtons) =>
        footer.Controls.Add(FormParts.Row(DockStyle.Top, leftButtons.Length, [.. leftButtons, new Panel { Size = Size.Empty }, .. rightButtons]));

    protected void RequestClose() => OnCloseRequested?.Invoke();

    // A task on another thread reports its progress through this, so the status pill is set from the window's own thread
    protected void ReportProgress(string text) => BeginInvoke(() => setStatus(text));

    /// <summary>A line of text under a field in the face; it wraps to the card's width.</summary>
    protected Label CreateHint(Face face, string text)
    {
        var hint = new Label { Text = text, AutoSize = true, UseMnemonic = false, ForeColor = Palette.Dim };
        hints.Add((hint, face));
        Wrap(hint);
        return hint;
    }

    /// <summary>Makes a control that sizes itself to its contents wrap them at the card's width.</summary>
    protected void Wrap(Control control) => wrapping.Add(control);

    // Wrapping needs a width to wrap at: the card's, less the margins and room for the scroll bar
    void FitWrapping()
    {
        int width = Math.Max(0, Width - Palette.Scale(FieldPadding, this) * 2 - SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi));
        foreach (var control in wrapping)
            control.MaximumSize = new Size(width, 0);
    }
}
