using System.Drawing.Drawing2D;
using Magpie.Core;

namespace Magpie;

/// <summary>The bar across the top: the brand and count, the Textures and Audio pills, search, the Has or shelf pills, sort, card size and Add. Its items wrap onto more rows when the window is narrow.</summary>
sealed class TopBar : Panel
{
    // ====================
    // Data Structures
    // ====================
    /// <summary>One item of the wrapped layout; a null control is the brand, which the bar draws itself.</summary>
    sealed class Slot(Control? control, Size size, bool alignsRight)
    {
        public Control? Control { get; } = control;
        public Size Size { get; set; } = size;
        public bool AlignsRight { get; } = alignsRight;
        public int X { get; set; }
    }

    // ====================
    // Constants
    // ====================
    const int SearchDelayMilliseconds = 150;
    static readonly string[] SortNames = ["Newest first", "By name"];

    // ====================
    // Events
    // ====================
    /// <summary>The Add button was clicked.</summary>
    public event Action? OnAddClicked;

    // ====================
    // Fields
    // ====================
    readonly BrowseModel model;
    readonly PillStrip sidePills = new();
    readonly TextField search = new(Face.Body, 1, false, "Search names, tags, notes and licenses  ( / )");
    readonly PillStrip hasPills = new();
    readonly FlatButton sortButton = new("");
    readonly ContextMenuStrip sortMenu = new() { BackColor = Palette.Panel, ForeColor = Palette.Text };
    readonly Label sizeLabel = new() { Text = "Size", AutoSize = true, ForeColor = Palette.Dim, UseMnemonic = false };
    readonly TrackBar sizeSlider = new() { TickStyle = TickStyle.None, AutoSize = false, Minimum = BrowseModel.MinCardSize / BrowseModel.CardSizeStep, Maximum = BrowseModel.MaxCardSize / BrowseModel.CardSizeStep, SmallChange = 1, LargeChange = 2 };
    readonly FlatButton addButton = new("Add") { IsPrimary = true };
    readonly ToolTip tip = new();
    readonly System.Windows.Forms.Timer searchTimer = new() { Interval = SearchDelayMilliseconds };
    // What the Has pills stand for, in pill order: map kinds on the texture side, shelves (null for All) on the audio side
    List<MapKind> hasKinds = new();
    readonly Shelf?[] shelfChoices = [null, .. Names.SoundShelves.Select(s => (Shelf?)s)];
    string countText = "";
    Rectangle brandBounds;
    int brandNameWidth;
    BrowseSide? shownSide;
    bool isSettingSearch;

    // ====================
    // Constructor
    // ====================
    public TopBar(BrowseModel model)
    {
        this.model = model;
        BackColor = Palette.Header;
        Dock = DockStyle.Top;
        DoubleBuffered = true;
        ResizeRedraw = true;
        foreach (var name in SortNames)
            sortMenu.Items.Add(name);
        tip.SetToolTip(sortButton, "Order");
        sizeSlider.Value = model.CardSize / BrowseModel.CardSizeStep;
        Controls.AddRange([sidePills, search, hasPills, sortButton, sizeLabel, sizeSlider, addButton]);

        sidePills.OnPillClicked += HandleSidePillClicked;
        hasPills.OnPillClicked += HandleHasPillClicked;
        search.Box.TextChanged += HandleSearchTextChanged;
        search.Box.KeyDown += HandleSearchKeyDown;
        searchTimer.Tick += HandleSearchTimerTick;
        sortButton.Click += HandleSortButtonClicked;
        sortMenu.ItemClicked += HandleSortItemClicked;
        sizeSlider.ValueChanged += HandleSizeChanged;
        addButton.Click += HandleAddClicked;
        model.OnChanged += HandleModelChanged;
    }

    // ====================
    // Panel Overrides
    // ====================
    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        LayoutItems();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var nameBounds = new Rectangle(brandBounds.X, brandBounds.Y, brandNameWidth, brandBounds.Height);
        Palette.DrawText(g, "Magpie", Faces.Get(Face.Brand, this), nameBounds, Palette.Text, Palette.Left);
        int countLeft = nameBounds.Right + Palette.Scale(6, this);
        Palette.DrawText(g, countText, Faces.Get(Face.CountText, this), new Rectangle(countLeft, brandBounds.Y, Math.Max(0, brandBounds.Right - countLeft), brandBounds.Height), Palette.Dim, Palette.Left);
        g.DrawLine(Palette.Pen(Palette.Line), 0, Height - 1, Width, Height - 1);
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        PerformLayout();
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            tip.Dispose();
            searchTimer.Dispose();
            sortMenu.Dispose();
        }
        base.Dispose(disposing);
    }

    // ====================
    // Event Handlers
    // ====================
    void HandleModelChanged()
    {
        var side = model.Side;
        string word = Names.EntryWord(side);
        countText = Names.Plural(model.SideEntries.Count, word);
        sidePills.SetPills("", [
            new Pill("Textures", "Browse textures", side == BrowseSide.Textures),
            new Pill("Audio", "Browse sounds and music", side == BrowseSide.Audio)]);
        RefreshHasPills();
        addButton.Text = $"Add {word}s";
        tip.SetToolTip(addButton, $"Add {word}s from files or a folder, or drop them anywhere on the window");
        sortButton.Text = $"{SortNames[(int)model.Sort]} ▾";
        for (int i = 0; i < SortNames.Length; i++)
            ((ToolStripMenuItem)sortMenu.Items[i]).Checked = i == (int)model.Sort;
        // The box shows the new side's own search; typing on one side leaves the other's alone
        if (shownSide != side)
        {
            shownSide = side;
            searchTimer.Stop();
            isSettingSearch = true;
            search.Box.Text = model.Filter.Query;
            isSettingSearch = false;
        }
        PerformLayout();
        Invalidate();
    }

    // A search still waiting on its timer is applied first, so the text lands on the side it was typed on
    void HandleSidePillClicked(int index)
    {
        if (searchTimer.Enabled)
            ApplySearch();
        model.SetSide(index == 0 ? BrowseSide.Textures : BrowseSide.Audio);
    }

    void HandleHasPillClicked(int index)
    {
        if (model.Side == BrowseSide.Audio)
            model.SetShelf(shelfChoices[index]);
        else
            model.ToggleHas(hasKinds[index]);
    }

    void HandleSearchTextChanged(object? sender, EventArgs e)
    {
        if (isSettingSearch)
            return;
        searchTimer.Stop();
        searchTimer.Start();
    }

    void HandleSearchTimerTick(object? sender, EventArgs e) => ApplySearch();

    void HandleSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Escape)
            return;
        e.SuppressKeyPress = true;
        search.Box.Clear();
    }

    void HandleSortButtonClicked(object? sender, EventArgs e) => sortMenu.Show(sortButton, new Point(0, sortButton.Height));

    void HandleSortItemClicked(object? sender, ToolStripItemClickedEventArgs e)
    {
        if (e.ClickedItem is { } item)
            model.SetSort((SortOrder)sortMenu.Items.IndexOf(item));
    }

    void HandleSizeChanged(object? sender, EventArgs e) => model.SetCardSize(sizeSlider.Value * BrowseModel.CardSizeStep);

    void HandleAddClicked(object? sender, EventArgs e) => OnAddClicked?.Invoke();

    // ====================
    // Public Methods
    // ====================
    public void FocusSearch()
    {
        search.Box.Focus();
        search.Box.SelectAll();
    }

    // ====================
    // Internal Helpers
    // ====================
    void ApplySearch()
    {
        searchTimer.Stop();
        model.SetQuery(search.Box.Text);
    }

    // Textures filter by the maps they have; sounds filter by shelf
    void RefreshHasPills()
    {
        if (model.Side == BrowseSide.Audio)
        {
            hasPills.SetPills("", shelfChoices.Select(s => s is { } shelf
                ? new Pill(Names.ShelfName(shelf), $"Only {Names.ShelfName(shelf)}", model.Filter.Shelf == shelf)
                : new Pill("All", "Music and sound effects", model.Filter.Shelf == null)).ToArray());
            return;
        }
        hasKinds = model.KindsOnSide();
        hasPills.SetPills(hasKinds.Count > 0 ? "Has" : "", hasKinds.Select(k =>
            new Pill(Names.KindShort(k), $"Only textures with a {Names.Kind(k).ToLowerInvariant()} map", model.Filter.Has.Contains(k))).ToArray());
    }

    // Items fill rows left to right and wrap when a row is full; the card size slider and Add stay at the right end of the last row, or sit alone on a new one
    void LayoutItems()
    {
        int padX = Palette.Scale(14, this), padY = Palette.Scale(8, this), gapX = Palette.Scale(14, this), gapY = Palette.Scale(10, this), tight = Palette.Scale(6, this);
        int available = Width - padX * 2;
        int searchBasis = Palette.Scale(240, this), searchMax = Palette.Scale(420, this);

        var brandFont = Faces.Get(Face.Brand, this);
        var brandSize = Palette.TextSize("Magpie", brandFont);
        brandNameWidth = brandSize.Width;
        int countWidth = Palette.TextSize(countText, Faces.Get(Face.CountText, this)).Width;
        var brand = new Slot(null, new Size(brandNameWidth + tight + countWidth, brandSize.Height), false);
        var searchSlot = new Slot(search, new Size(searchBasis, Palette.Scale(28, this)), false);
        var flow = new List<Slot> { brand, SlotOf(sidePills, false), searchSlot };
        if (hasPills.Width > 0)
            flow.Add(SlotOf(hasPills, false));
        flow.Add(SlotOf(sortButton, false));
        var sliderSize = new Size(Palette.Scale(120, this), Palette.Scale(24, this));
        var group = new List<Slot> { SlotOf(sizeLabel, true), new(sizeSlider, sliderSize, true), SlotOf(addButton, true) };
        int groupWidth = group.Sum(s => s.Size.Width) + tight + gapX;

        var rows = new List<List<Slot>> { new() };
        int used = 0;
        foreach (var slot in flow)
        {
            var row = rows[^1];
            int need = (row.Count > 0 ? gapX : 0) + slot.Size.Width;
            if (row.Count > 0 && used + need > available)
            {
                rows.Add([]);
                row = rows[^1];
                used = 0;
                need = slot.Size.Width;
            }
            row.Add(slot);
            used += need;
        }
        if (used + gapX + groupWidth > available)
            rows.Add([]);
        rows[^1].AddRange(group);

        int y = padY;
        foreach (var row in rows)
        {
            int rowHeight = row.Max(s => s.Size.Height);
            // Free space goes to the search box first, up to its widest
            int usedWidth = row.Where(s => !s.AlignsRight).Sum(s => s.Size.Width) + gapX * (row.Count(s => !s.AlignsRight) - 1);
            int rightWidth = row.Any(s => s.AlignsRight) ? groupWidth : 0;
            if (row.Contains(searchSlot))
                searchSlot.Size = searchSlot.Size with { Width = searchBasis + Math.Clamp(available - usedWidth - rightWidth - (rightWidth > 0 ? gapX : 0), 0, searchMax - searchBasis) };
            int x = padX;
            foreach (var slot in row.Where(s => !s.AlignsRight))
            {
                slot.X = x;
                x += slot.Size.Width + gapX;
            }
            int right = Width - padX;
            foreach (var slot in Enumerable.Reverse(row.Where(s => s.AlignsRight)))
            {
                slot.X = right - slot.Size.Width;
                right = slot.X - (slot == group[1] ? tight : gapX);
            }
            foreach (var slot in row)
            {
                var bounds = new Rectangle(new Point(slot.X, y + (rowHeight - slot.Size.Height) / 2), slot.Size);
                if (slot.Control == null)
                    brandBounds = bounds;
                else
                    slot.Control.Bounds = bounds;
            }
            y += rowHeight + gapY;
        }
        int height = y - gapY + padY + 1;
        if (Height != height)
            Height = height;
    }

    static Slot SlotOf(Control control, bool alignsRight) => new(control, control.GetPreferredSize(Size.Empty), alignsRight);
}
