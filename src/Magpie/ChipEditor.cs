using System.Drawing.Drawing2D;
using Magpie.Core;

namespace Magpie;

/// <summary>A box of tag chips with a typing field after them that suggests existing tags. Enter or a comma adds what is typed, Backspace in the empty field removes the last chip, and a suggestion that is picked or a field that loses the keyboard adds its text. It sets its own height from its width and its chips.</summary>
sealed class ChipEditor : DrawnControl
{
    // ====================
    // Data Structures
    // ====================
    /// <summary>Where each chip and the typing field go in a box of some width, and the height the box needs; Input is a row of chip height.</summary>
    internal readonly record struct Arrangement(Rectangle[] Chips, Rectangle Input, int Height);

    // ====================
    // Constants
    // ====================
    internal const string Placeholder = "Add a tag…";

    // ====================
    // Properties
    // ====================
    public IReadOnlyList<string> Tags => tags;

    // ====================
    // Events
    // ====================
    /// <summary>The user added or removed a tag.</summary>
    public event Action? OnChanged;

    // ====================
    // Fields
    // ====================
    internal readonly TextBox input = FormParts.PlainTextBox(Palette.Bg, Placeholder);
    // A chip's width by tag and screen scale, so laying out many boxes measures each tag once
    static readonly Dictionary<(string Tag, int Dpi), int> chipWidths = new();
    readonly List<string> tags = new();
    Rectangle[] chipBounds = [];
    // A key is down, so a change to the text is typing rather than a suggestion picked with the mouse
    bool isKeyDown;

    // ====================
    // Constructor
    // ====================
    public ChipEditor()
    {
        Controls.Add(input);
        input.KeyDown += HandleInputKeyDown;
        input.KeyPress += HandleInputKeyPress;
        input.KeyUp += HandleInputKeyUp;
        input.TextChanged += HandleInputTextChanged;
        input.GotFocus += HandleInputGotFocus;
        input.LostFocus += HandleInputLostFocus;
    }

    // ====================
    // Control Overrides
    // ====================
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Palette.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Palette.DrawFieldFrame(g, ClientRectangle, this, Palette.Bg, input.Focused, true);
        PaintChips(g, this, tags, chipBounds, HoverPart);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left)
            ClickAt(e.Location);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        LayoutChips();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        LayoutChips();
    }

    // ====================
    // Hover Parts
    // ====================
    // The part is the chip whose × is under the point
    protected override int HitTest(Point point)
    {
        for (int i = 0; i < chipBounds.Length; i++)
            if (RemoveBounds(i).Contains(point))
                return i;
        return -1;
    }

    protected override string? TipText(int part) => "Remove this tag";

    // ====================
    // Event Handlers
    // ====================
    void HandleInputKeyDown(object? sender, KeyEventArgs e)
    {
        isKeyDown = true;
        if (e.KeyCode == Keys.Enter)
        {
            e.SuppressKeyPress = true;
            CommitText();
        }
        else if (e.KeyCode == Keys.Back && input.Text.Length == 0 && tags.Count > 0)
        {
            e.SuppressKeyPress = true;
            RemoveTagAt(tags.Count - 1);
        }
    }

    void HandleInputKeyPress(object? sender, KeyPressEventArgs e)
    {
        if (e.KeyChar != ',')
            return;
        e.Handled = true;
        CommitText();
    }

    void HandleInputKeyUp(object? sender, KeyEventArgs e) => isKeyDown = false;

    // Text that changes with no key down to exactly a suggestion is that suggestion picked from the list
    void HandleInputTextChanged(object? sender, EventArgs e)
    {
        if (!isKeyDown && input.Focused && input.AutoCompleteCustomSource is { } suggestions && suggestions.Contains(input.Text))
            CommitText();
    }

    void HandleInputGotFocus(object? sender, EventArgs e) => Invalidate();

    void HandleInputLostFocus(object? sender, EventArgs e)
    {
        isKeyDown = false;
        CommitText();
        Invalidate();
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>Replaces the chips without raising OnChanged.</summary>
    public void SetTags(IEnumerable<string> newTags)
    {
        tags.Clear();
        tags.AddRange(newTags);
        input.Clear();
        LayoutChips();
    }

    public void SetSuggestions(IEnumerable<string> suggestions) => FormParts.SetSuggestions(input, suggestions);

    /// <summary>Adds whatever is typed in the field as tags.</summary>
    public void CommitText()
    {
        bool isChanged = false;
        foreach (var tag in input.Text.Split(',').Select(Library.CleanTag).Where(t => t.Length > 0))
        {
            if (tags.Contains(tag))
                continue;
            tags.Add(tag);
            isChanged = true;
        }
        input.Clear();
        if (!isChanged)
            return;
        LayoutChips();
        OnChanged?.Invoke();
    }

    /// <summary>The tags the entries have, each once, in order: what the typing field suggests.</summary>
    public static IEnumerable<string> TagsOf(IEnumerable<Entry> entries) => entries.SelectMany(e => e.Tags).Distinct().Order();

    /// <summary>Where the chips and the typing field go when the tags are laid out in a box of the width, at the owner's screen scale.</summary>
    internal static Arrangement Arrange(IReadOnlyList<string> tags, int width, Control owner)
    {
        var font = Faces.Get(Face.Body, owner);
        int pad = Palette.Scale(4, owner), chipHeight = Palette.Scale(22, owner);
        int x = pad, y = pad;
        var chips = new Rectangle[tags.Count];
        for (int i = 0; i < chips.Length; i++)
        {
            if (!chipWidths.TryGetValue((tags[i], owner.DeviceDpi), out int chipWidth))
                chipWidths[(tags[i], owner.DeviceDpi)] = chipWidth = Palette.TextSize(tags[i], font).Width + Palette.Scale(29, owner);
            if (x > pad && x + chipWidth > width - pad)
            {
                x = pad;
                y += chipHeight + pad;
            }
            chips[i] = new Rectangle(x, y, chipWidth, chipHeight);
            x += chipWidth + pad;
        }
        if (x > pad && x + Palette.Scale(90, owner) > width - pad)
        {
            x = pad;
            y += chipHeight + pad;
        }
        int inputX = x + Palette.Scale(4, owner);
        return new Arrangement(chips, new Rectangle(inputX, y, Math.Max(Palette.Scale(40, owner), width - pad - inputX), chipHeight), Math.Max(Palette.Scale(32, owner), y + chipHeight + pad));
    }

    /// <summary>Draws the chips of a box laid out by Arrange; hoveredRemove is the chip whose × is lit, or -1.</summary>
    internal static void PaintChips(Graphics g, Control owner, IReadOnlyList<string> tags, Rectangle[] chips, int hoveredRemove)
    {
        var font = Faces.Get(Face.Body, owner);
        for (int i = 0; i < chips.Length; i++)
        {
            var bounds = chips[i];
            Palette.FillRounded(g, Palette.Panel2, bounds, bounds.Height / 2);
            Palette.OutlineRounded(g, Palette.Line, bounds, bounds.Height / 2);
            var textBounds = new Rectangle(bounds.X + Palette.Scale(9, owner), bounds.Y, bounds.Width - Palette.Scale(29, owner), bounds.Height);
            Palette.DrawText(g, tags[i], font, textBounds, Palette.Text, Palette.Left);
            Palette.DrawText(g, "×", font, RemoveBounds(bounds, owner), i == hoveredRemove ? Palette.Danger : Palette.Dim, Palette.Centered);
        }
    }

    /// <summary>Where a chip's × is.</summary>
    internal static Rectangle RemoveBounds(Rectangle chip, Control owner) => new(chip.Right - Palette.Scale(20, owner), chip.Y, Palette.Scale(20, owner), chip.Height);

    // ====================
    // Internal Helpers
    // ====================
    internal Rectangle RemoveBounds(int index) => RemoveBounds(chipBounds[index], this);

    // A chip's × removes it; anywhere else in the box starts typing
    internal void ClickAt(Point point)
    {
        int index = HitTest(point);
        if (index >= 0)
            RemoveTagAt(index);
        else
            input.Focus();
    }

    // Wraps the chips and the typing field to the width and sets the height they need
    void LayoutChips()
    {
        input.Font = Faces.Get(Face.Body, this);
        var arrangement = Arrange(tags, Width, this);
        chipBounds = arrangement.Chips;
        var slot = arrangement.Input;
        input.SetBounds(slot.X, slot.Y + (slot.Height - input.Height) / 2, slot.Width, input.Height);
        ClearHover();
        Height = arrangement.Height;
    }

    void RemoveTagAt(int index)
    {
        tags.RemoveAt(index);
        LayoutChips();
        input.Focus();
        OnChanged?.Invoke();
    }
}
