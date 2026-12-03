namespace Magpie;

/// <summary>The left panel: the tag list over the library folder's path with Open and Change buttons.</summary>
sealed class Sidebar : Panel
{
    // ====================
    // Data Structures
    // ====================
    /// <summary>A label for the library path that wraps at any character and sets its own height from its width; the edit-control flag lets a word longer than the width break.</summary>
    sealed class PathLabel : Label
    {
        const TextFormatFlags PathFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl;

        public PathLabel() => AutoSize = false;

        protected override void OnPaint(PaintEventArgs e) => TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, PathFlags);

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            FitHeight();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            FitHeight();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            FitHeight();
        }

        void FitHeight() => Height = TextRenderer.MeasureText(Text, Font, new Size(Width, 0), PathFlags).Height;
    }

    // ====================
    // Events
    // ====================
    public event Action? OnOpenClicked;
    public event Action? OnChangeClicked;
    /// <summary>A tag was renamed in the list: its name and the cleaned new name.</summary>
    public event Action<string, string>? OnTagRenameSubmitted;

    // ====================
    // Fields
    // ====================
    readonly TableLayoutPanel footer = new() { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 1, BackColor = Palette.Panel };
    readonly Label caption = new() { Text = "Library folder", ForeColor = Palette.Dim, AutoSize = true, UseMnemonic = false };
    readonly PathLabel path = new() { ForeColor = Palette.Dim, Dock = DockStyle.Fill };
    readonly FlowLayoutPanel buttons = new() { AutoSize = true };
    readonly FlatButton openButton = new("Open") { IsSmall = true };
    readonly FlatButton changeButton = new("Change…") { IsSmall = true };

    // ====================
    // Constructor
    // ====================
    public Sidebar(BrowseModel model)
    {
        BackColor = Palette.Panel;
        Dock = DockStyle.Left;
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttons.Controls.AddRange([openButton, changeButton]);
        footer.Controls.AddRange([caption, path, buttons]);
        openButton.Click += HandleOpenClicked;
        changeButton.Click += HandleChangeClicked;
        var tagList = new TagList(model) { Dock = DockStyle.Fill };
        tagList.OnRenameSubmitted += HandleRenameSubmitted;
        Controls.Add(tagList);
        Controls.Add(Palette.Rule(DockStyle.Bottom));
        Controls.Add(footer);
        Controls.Add(Palette.Rule(DockStyle.Right));
        ApplyScale();
    }

    // ====================
    // Panel Overrides
    // ====================
    // The scale set at construction may be for another monitor than the one the window opens on
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyScale();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        ApplyScale();
    }

    // ====================
    // Event Handlers
    // ====================
    void HandleOpenClicked(object? sender, EventArgs e) => OnOpenClicked?.Invoke();

    void HandleChangeClicked(object? sender, EventArgs e) => OnChangeClicked?.Invoke();

    void HandleRenameSubmitted(string from, string to) => OnTagRenameSubmitted?.Invoke(from, to);

    // ====================
    // Public Methods
    // ====================
    public void SetLibraryPath(string folder) => path.Text = folder;

    // ====================
    // Internal Helpers
    // ====================
    // The sizes, spacing and fonts that follow the screen scale
    void ApplyScale()
    {
        Width = Palette.Scale(230, this);
        caption.Font = Faces.Get(Face.Small, this);
        path.Font = Faces.Get(Face.Mono, this);
        int pad = Palette.Scale(12, this), gap = Palette.Scale(4, this);
        footer.Padding = new Padding(pad, Palette.Scale(8, this), pad, Palette.Scale(8, this));
        caption.Margin = path.Margin = new Padding(0, 0, 0, gap);
        buttons.Margin = Padding.Empty;
        openButton.Margin = new Padding(0, 0, Palette.Scale(6, this), 0);
        changeButton.Margin = Padding.Empty;
    }
}
