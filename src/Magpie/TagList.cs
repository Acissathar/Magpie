using Magpie.Core;

namespace Magpie;

/// <summary>The sidebar's scrolling list: All, Untagged and every tag on the current side with its count. Clicking a row filters the model; Ctrl or Shift combines tags. Right-clicking a tag offers Rename, which edits the name in place with a native text box over the row.</summary>
sealed class TagList : ScrollingControl
{
    // ====================
    // Data Structures
    // ====================
    /// <summary>What a row stands for: a filter, a heading or a tag.</summary>
    enum RowKind
    {
        All,
        Untagged,
        Heading,
        Tag,
    }

    /// <summary>One drawn row; a dimmed row shares no entries with the filtered list.</summary>
    sealed record Row(RowKind Kind, string Label, string Count, bool IsOn, bool IsDimmed);

    // ====================
    // Events
    // ====================
    /// <summary>A rename was entered: the tag's name and the cleaned new name, which is not empty and differs from it.</summary>
    public event Action<string, string>? OnRenameSubmitted;

    // ====================
    // Fields
    // ====================
    internal readonly ContextMenuStrip menu = new() { BackColor = Palette.Panel, ForeColor = Palette.Text };
    internal readonly TextBox renameBox = FormParts.PlainTextBox(Palette.Bg, "");
    readonly BrowseModel model;
    readonly List<Row> rows = new();
    int[] tops = [];
    int[] heights = [];
    int[] countWidths = [];
    bool isMeasured;
    // The tag the menu was opened on, and the tag whose name the box is editing, or null
    string? menuTag;
    string? renamingTag;
    // The control that had the keyboard before the box took it, which gets it back; otherwise it lands on a sidebar button that the next Enter presses
    Control? keyboardOwner;

    // ====================
    // Constructor
    // ====================
    public TagList(BrowseModel model) : base(false)
    {
        this.model = model;
        BackColor = Palette.Panel;
        menu.Items.Add("Rename");
        renameBox.Visible = false;
        Controls.Add(renameBox);
        model.OnChanged += HandleModelChanged;
        menu.ItemClicked += HandleMenuItemClicked;
        renameBox.KeyDown += HandleRenameKeyDown;
        renameBox.KeyPress += HandleRenameKeyPress;
        renameBox.LostFocus += HandleRenameLostFocus;
    }

    // ====================
    // Control Overrides
    // ====================
    protected override void OnPaint(PaintEventArgs e)
    {
        Measure();
        var g = e.Graphics;
        var body = Faces.Get(Face.Body, this);
        var small = Faces.Get(Face.Small, this);
        int pad = S(12), barWidth = S(3);
        for (int i = RowAt(ScrollOffset); i < rows.Count; i++)
        {
            var row = rows[i];
            var bounds = RowBounds(i);
            if (bounds.Top > Height)
                break;
            if (row.Kind == RowKind.Heading)
            {
                var headingBounds = new Rectangle(pad, bounds.Y + S(10), Width - pad * 2, bounds.Height - S(14));
                Palette.DrawText(g, row.Label, small, headingBounds, Palette.Dim, Palette.Left);
                continue;
            }
            if (row.IsOn || i == HoverPart)
                g.FillRectangle(Palette.Brush(Palette.Panel2), bounds);
            if (row.IsOn)
                g.FillRectangle(Palette.Brush(Palette.Accent), bounds.X, bounds.Y, barWidth, bounds.Height);
            var labelColor = row.IsOn ? Color.White : Palette.Text;
            var countColor = Palette.Dim;
            if (row.IsDimmed)
            {
                labelColor = Palette.Mix(Palette.Panel, labelColor, Palette.FadedShare);
                countColor = Palette.Mix(Palette.Panel, countColor, Palette.FadedShare);
            }
            var countBounds = new Rectangle(Width - pad - countWidths[i], bounds.Y, countWidths[i], bounds.Height);
            var labelBounds = LabelBounds(i);
            var labelFont = row.IsOn ? Faces.Get(Face.Bold, this) : row.Kind == RowKind.All ? Faces.Get(Face.Semibold, this) : body;
            Palette.DrawText(g, row.Label, labelFont, labelBounds, labelColor, Palette.Left);
            Palette.DrawText(g, row.Count, small, countBounds, countColor, Palette.Left);
        }
        PaintScrollStrip(g);
    }

    // Any press ends a rename, since a drawn list takes no keyboard focus from the box
    protected override void OnMouseDown(MouseEventArgs e)
    {
        CancelRename();
        base.OnMouseDown(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        int index = HitTest(e.Location);
        if (IsStripPress || index < 0)
            return;
        var row = rows[index];
        if (e.Button == MouseButtons.Right && row.Kind == RowKind.Tag)
        {
            menuTag = row.Label;
            menu.Show(this, e.Location);
        }
        if (e.Button != MouseButtons.Left)
            return;
        switch (row.Kind)
        {
            case RowKind.All:
                model.ClearTags();
                break;
            case RowKind.Untagged:
                model.ToggleUntagged();
                break;
            case RowKind.Tag:
                model.ToggleTag(row.Label, (ModifierKeys & (Keys.Control | Keys.Shift)) != 0);
                break;
        }
    }

    protected override void PrepareScroll() => Measure();

    protected override void OnContentScrolled() => CancelRename();

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        CancelRename();
        isMeasured = false;
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        isMeasured = false;
        base.OnDpiChangedAfterParent(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            menu.Dispose();
        base.Dispose(disposing);
    }

    // ====================
    // Hover Parts
    // ====================
    protected override int HitTest(Point point)
    {
        Measure();
        int y = point.Y + ScrollOffset;
        int row = RowAt(y);
        return row < rows.Count && y >= tops[row] && rows[row].Kind != RowKind.Heading ? row : -1;
    }

    protected override string? TipText(int part) => rows[part].Kind == RowKind.Tag ? "Ctrl+click to combine tags" : null;

    // ====================
    // Event Handlers
    // ====================
    // While a filter is on, a tag sharing some of its entries with the list reads "shared / total" and one sharing none dims but keeps its total
    void HandleModelChanged()
    {
        CancelRename();
        var counts = model.CountTags();
        var filter = model.Filter;
        bool isFiltered = model.Shown.Count < model.SideEntries.Count;
        rows.Clear();
        rows.Add(MakeRow(RowKind.All, $"All {Names.EntryWord(model.Side)}s", model.SideEntries.Count, model.Shown.Count, !filter.Tags.Any() && !filter.IsUntaggedOnly, isFiltered));
        if (counts.Untagged > 0)
            rows.Add(MakeRow(RowKind.Untagged, "Untagged", counts.Untagged, counts.SharedUntagged, filter.IsUntaggedOnly, isFiltered));
        if (counts.Total.Count > 0)
            rows.Add(new Row(RowKind.Heading, "TAGS", "", false, false));
        foreach (var tag in counts.Total.Keys.OrderBy(t => t, StringComparer.Ordinal))
            rows.Add(MakeRow(RowKind.Tag, tag, counts.Total[tag], counts.Shared.GetValueOrDefault(tag), filter.Tags.Contains(tag), isFiltered));
        ClearHover();
        isMeasured = false;
    }

    void HandleMenuItemClicked(object? sender, ToolStripItemClickedEventArgs e)
    {
        // The box takes the keyboard after the menu has closed and handed it back
        if (menuTag is { } tag)
            BeginInvoke(() => BeginRename(tag));
    }

    void HandleRenameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            e.SuppressKeyPress = true;
            CommitRename();
        }
        else if (e.KeyCode == Keys.Escape)
        {
            e.SuppressKeyPress = true;
            CancelRename();
        }
    }

    // A comma would split the name into two tags in the tag editor, so the box takes none
    void HandleRenameKeyPress(object? sender, KeyPressEventArgs e)
    {
        if (e.KeyChar == ',')
            e.Handled = true;
    }

    void HandleRenameLostFocus(object? sender, EventArgs e) => CancelRename();

    // ====================
    // Testing Access
    // ====================
    /// <summary>Where the row of the tag is drawn.</summary>
    internal Rectangle RowBounds(string tag)
    {
        Measure();
        return RowBounds(IndexOfTag(tag));
    }

    // ====================
    // Internal Helpers
    // ====================
    static Row MakeRow(RowKind kind, string label, int total, int sharedCount, bool isOn, bool isFiltered)
    {
        string count = isFiltered && sharedCount != 0 && sharedCount != total ? $"{sharedCount:N0} / {total:N0}" : $"{total:N0}";
        return new Row(kind, label, count, isOn, isFiltered && sharedCount == 0);
    }

    void Measure()
    {
        if (isMeasured)
            return;
        isMeasured = true;
        var small = Faces.Get(Face.Small, this);
        tops = new int[rows.Count];
        heights = new int[rows.Count];
        countWidths = new int[rows.Count];
        int rowHeight = Palette.TextSize("Ag", Faces.Get(Face.Body, this)).Height + S(6);
        int headingHeight = Palette.TextSize("Ag", small).Height + S(14);
        int y = S(6);
        for (int i = 0; i < rows.Count; i++)
        {
            tops[i] = y;
            heights[i] = rows[i].Kind == RowKind.Heading ? headingHeight : rowHeight;
            countWidths[i] = Palette.TextSize(rows[i].Count, small).Width;
            y += heights[i];
        }
        SetContentHeight(y + S(12));
    }

    int RowAt(int contentY) => FirstEndingBelow(rows.Count, contentY, row => tops[row] + heights[row]);

    Rectangle RowBounds(int index) => new(0, tops[index] - ScrollOffset, Width, heights[index]);

    int IndexOfTag(string tag) => rows.FindIndex(r => r.Kind == RowKind.Tag && r.Label == tag);

    // The part of a row the label is drawn in, which ends before the count
    Rectangle LabelBounds(int index)
    {
        var row = RowBounds(index);
        int pad = S(12), textLeft = pad + S(3);
        int countLeft = Width - pad - countWidths[index];
        return new Rectangle(textLeft, row.Y, Math.Max(0, countLeft - S(6) - textLeft), row.Height);
    }

    // Puts the box over the tag's name, filled and selected
    void BeginRename(string tag)
    {
        CancelRename();
        Measure();
        int index = IndexOfTag(tag);
        if (index < 0)
            return;
        renamingTag = tag;
        keyboardOwner = FindForm()?.ActiveControl;
        renameBox.Font = Faces.Get(Face.Body, this);
        renameBox.Text = tag;
        var label = LabelBounds(index);
        renameBox.SetBounds(label.X, label.Y + (label.Height - renameBox.Height) / 2, label.Width, renameBox.Height);
        renameBox.Visible = true;
        renameBox.Focus();
        renameBox.SelectAll();
    }

    // Hides the box and reports the new name unless it is empty or the same
    void CommitRename()
    {
        if (renamingTag is not { } from)
            return;
        var to = Library.CleanTag(renameBox.Text.Replace(",", ""));
        CancelRename();
        if (to.Length > 0 && to != from)
            OnRenameSubmitted?.Invoke(from, to);
    }

    void CancelRename()
    {
        if (renamingTag == null)
            return;
        renamingTag = null;
        if (renameBox.Focused)
            keyboardOwner?.Focus();
        renameBox.Visible = false;
    }
}
