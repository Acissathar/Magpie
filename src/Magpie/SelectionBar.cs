using System.Drawing.Drawing2D;

namespace Magpie;

/// <summary>The bar floating at the bottom center of its parent while cards are picked: how many, and buttons to export them, pick everything shown, or clear the picks.</summary>
sealed class SelectionBar : FlowLayoutPanel
{
    // ====================
    // Events
    // ====================
    public event Action? OnExportClicked;

    // ====================
    // Fields
    // ====================
    internal readonly Label countLabel = new() { AutoSize = true, UseMnemonic = false, Anchor = AnchorStyles.Left };
    readonly BrowseModel model;
    readonly FlatButton exportButton = new("Export…") { IsPrimary = true };
    readonly FlatButton allButton = new("Select all shown");
    readonly FlatButton clearButton = new("Clear");

    // ====================
    // Constructor
    // ====================
    public SelectionBar(BrowseModel model)
    {
        this.model = model;
        BackColor = Palette.Panel2;
        ForeColor = Palette.Text;
        Visible = false;
        DoubleBuffered = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        WrapContents = false;
        // Anchored to the bottom only, the bar stays centered as the parent resizes
        Anchor = AnchorStyles.Bottom;
        Controls.AddRange([countLabel, exportButton, allButton, clearButton]);
        exportButton.Click += HandleExportClicked;
        allButton.Click += HandleAllClicked;
        clearButton.Click += HandleClearClicked;
        model.OnChanged += HandleModelChanged;
        model.OnSelectionChanged += HandleModelChanged;
    }

    // ====================
    // Control Overrides
    // ====================
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Palette.OutlineRounded(e.Graphics, Palette.Accent, ClientRectangle, Palette.Scale(8, this));
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        ShowCount();
    }

    // ====================
    // Event Handlers
    // ====================
    void HandleExportClicked(object? sender, EventArgs e) => OnExportClicked?.Invoke();

    void HandleAllClicked(object? sender, EventArgs e) => model.PickAllShown();

    void HandleClearClicked(object? sender, EventArgs e) => model.ClearPicks();

    void HandleModelChanged() => ShowCount();

    // ====================
    // Internal Helpers
    // ====================
    // Updates the count and the layout; the bar shows only while something is picked
    void ShowCount()
    {
        int count = model.Filter.Picks.Count;
        Visible = count > 0;
        if (count == 0 || Parent == null)
            return;
        countLabel.Text = $"{Names.Plural(count, Names.EntryWord(model.Side))} selected";
        countLabel.Font = Faces.Get(Face.Semibold, this);
        Padding = new Padding(Palette.Scale(12, this), Palette.Scale(8, this), Palette.Scale(12, this), Palette.Scale(8, this));
        countLabel.Margin = new Padding(0, 0, Palette.Scale(6, this), 0);
        foreach (var button in new[] { exportButton, allButton, clearButton })
            button.Margin = new Padding(Palette.Scale(8, this), 0, 0, 0);
        PerformLayout();
        Location = new Point((Parent.ClientSize.Width - Width) / 2, Parent.ClientSize.Height - Palette.Scale(16, this) - Height);
        Invalidate();
    }
}
