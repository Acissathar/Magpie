using System.Drawing.Drawing2D;
using Magpie.Core;

namespace Magpie;

/// <summary>The import dialog's scrolling list of groups, drawn in one control so any number of groups costs no windows: each group's name, its shelf for a sound, its files as tiles or rows, and its tags. Only the groups in view are laid out for painting and their previews loaded. One native text box, drop-down or tag editor is placed over the part being edited and hidden afterward, and scrolling hides it.</summary>
sealed class ImportList : ScrollingControl
{
    // ====================
    // Data Structures
    // ====================
    /// <summary>Where one group sits in the content, and how its files wrap into rows; offsets inside the group count from its top.</summary>
    sealed class GroupLayout
    {
        public int Top;
        public int Height;
        public int Columns;
        public int FilesTop;
        public int TagsTop;
        public int TagsHeight;
        public int[] RowTops = [];
        public int[] RowHeights = [];
    }

    /// <summary>The part of a group a native editor is placed over, or None.</summary>
    enum EditedPart
    {
        None,
        Name,
        Kind,
        Shelf,
        Tags,
    }

    // ====================
    // Constants
    // ====================
    // A file's hover part is its place among all the files, shifted left to make room for its role; a group's part counts up from GroupPartBase
    const int RoleBits = 3;
    const int RoleMask = (1 << RoleBits) - 1;
    const int RemoveRole = 1;
    const int KindRole = 2;
    const int NameRole = 3;
    const int NoteRole = 4;
    const int GroupPartBase = 1 << 30;
    const int GroupPartStride = 4;
    const int GroupNamePart = 0;
    const int GroupShelfPart = 1;
    const int GroupTagsPart = 2;
    // Pixels at 100% scale
    const int OuterPadX = 14;
    const int OuterPadY = 10;
    const int GroupGap = 10;
    const int GroupPadX = 10;
    const int GroupPadY = 8;
    const int PartGap = 6;
    const int HeadGap = 8;
    const int TileWidth = 132;
    const int TilePad = 4;
    const int TileGap = 8;
    const int TileInnerGap = 3;
    const int RowPadX = 8;
    const int RowInnerGap = 4;
    const int ShelfWidth = 100;
    const int RemoveWidth = 20;
    const int RemoveHeight = 18;
    const int EmptyPadY = 60;
    static readonly Color RemoveFill = Color.FromArgb(217, 10, 16, 26);

    // ====================
    // Properties
    // ====================
    /// <summary>The height of everything the list holds.</summary>
    public int ContentHeight { get; private set; }

    // ====================
    // Events
    // ====================
    /// <summary>A file was left out by its ×, along with its group when it was the last file.</summary>
    public event Action<ImportFile>? OnFileRemoved;
    /// <summary>The content was laid out again, so its height may have changed.</summary>
    public event Action? OnContentResized;

    // ====================
    // Fields
    // ====================
    internal readonly TextField nameField = new(Face.Semibold, 1, false, "") { Visible = false };
    internal readonly DropDown choiceBox = new() { Visible = false };
    internal readonly ChipEditor tagBox = new() { Visible = false };
    readonly ThumbCache thumbs;
    List<PendingGroup> groups = [];
    GroupLayout[] layouts = [];
    // The number of files before each group, which numbers a file among all of them
    int[] fileStarts = [];
    bool isTarget;
    int innerWidth;
    int nameHeight;
    int kindHeight;
    int smallHeight;
    int previewSide;
    int tileHeight;
    int soundHeight;
    int soundLineHeight;
    int lengthWidth;
    EditedPart editing;
    int editGroup;
    int editFile;
    // Set while an editor is being filled, so filling it is not an edit
    bool isPlacing;
    bool isLayingOut;

    // ====================
    // Constructor
    // ====================
    public ImportList() : base(true)
    {
        SetStyle(ControlStyles.Selectable, true);
        TabStop = false;
        BackColor = Palette.Panel;
        thumbs = new ThumbCache(this);
        Controls.AddRange([nameField, choiceBox, tagBox]);
        thumbs.OnLoaded += HandleThumbsLoaded;
        nameField.Box.TextChanged += HandleNameChanged;
        nameField.Box.KeyDown += HandleNameKeyDown;
        nameField.Box.LostFocus += HandleEditorLostFocus;
        choiceBox.SelectedIndexChanged += HandleChoiceChanged;
        choiceBox.DropDownClosed += HandleChoiceClosed;
        choiceBox.LostFocus += HandleEditorLostFocus;
        tagBox.OnChanged += HandleTagsChanged;
        tagBox.input.LostFocus += HandleEditorLostFocus;
    }

    // ====================
    // Control Overrides
    // ====================
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Palette.Panel);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        thumbs.BeginFrame();
        if (groups.Count == 0)
            PaintEmpty(g);
        else
            PaintGroups(g);
        PaintScrollStrip(g);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        Relayout();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        thumbs.Clear();
        Relayout();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        // A scroll still easing would move the list under the click and close the editor it opens
        ScrollNow(ScrollOffset);
        base.OnMouseDown(e);
        Focus();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left && !IsStripPress)
            ClickAt(e.Location);
    }

    // Scrolling commits and hides the editor, so a native window never trails the part it was placed over; a relayout that only clamps the offset leaves it, since it is placed again afterward
    protected override void OnContentScrolled()
    {
        if (!isLayingOut)
            HideEditor();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            thumbs.Dispose();
        base.Dispose(disposing);
    }

    // ====================
    // Hover Parts
    // ====================
    protected override int HitTest(Point point)
    {
        if (groups.Count == 0 || point.X < S(OuterPadX) || point.X >= Width - S(OuterPadX))
            return -1;
        int group = GroupAt(point.Y + ScrollOffset);
        if (group >= groups.Count || point.Y + ScrollOffset < layouts[group].Top)
            return -1;
        if (!isTarget && GroupPartAt(group, point) is >= 0 and var groupPart)
            return groupPart;
        return FileAt(group, point) is >= 0 and var file ? FilePartAt(group, file, point) : -1;
    }

    // The part of the group's header the point is on (its name, shelf or tags), or -1
    int GroupPartAt(int group, Point point)
    {
        if (NameRect(group).Contains(point))
            return PackPart(group, -1, GroupNamePart);
        if (groups[group].IsSound && ShelfRect(group).Contains(point))
            return PackPart(group, -1, GroupShelfPart);
        return TagRect(group).Contains(point) ? PackPart(group, -1, GroupTagsPart) : -1;
    }

    // The position in the group of the file whose tile row and column the point is in, or -1
    int FileAt(int group, Point point)
    {
        var layout = layouts[group];
        int down = point.Y + ScrollOffset - layout.Top - layout.FilesTop, row = Array.BinarySearch(layout.RowTops, down);
        if (down < 0 || layout.RowTops.Length == 0)
            return -1;
        if (row < 0)
            row = ~row - 1;
        int stride = S(TileWidth) + S(TileGap), across = point.X - InnerX;
        int column = layout.Columns == 1 ? 0 : across / stride, file = row * layout.Columns + column;
        return across < 0 || column >= layout.Columns || file >= groups[group].Files.Count || down >= layout.RowTops[row] + layout.RowHeights[row] ? -1 : file;
    }

    // The part of the file's tile the point is on (remove, kind, name or duplicate note), or -1
    int FilePartAt(int group, int file, Point point)
    {
        var tile = TileRect(group, file);
        if (!tile.Contains(point))
            return -1;
        bool isSound = groups[group].IsSound, hasNote = groups[group].Files[file].Duplicate != null;
        if (RemoveRect(tile, isSound).Contains(point))
            return PackPart(group, file, RemoveRole);
        if (isSound)
        {
            if (hasNote && SoundNoteRect(tile).Contains(point))
                return PackPart(group, file, NoteRole);
            return SoundParts(tile, Names.TakeTitle(groups[group].Files[file].Label, file)).Name.Contains(point) ? PackPart(group, file, NameRole) : -1;
        }
        if (KindRect(tile).Contains(point))
            return PackPart(group, file, KindRole);
        if (TileLineRect(tile, 0).Contains(point))
            return PackPart(group, file, NameRole);
        return hasNote && TileLineRect(tile, 2).Contains(point) ? PackPart(group, file, NoteRole) : -1;
    }

    protected override string? TipText(int part)
    {
        var (owner, file, role) = UnpackPart(part);
        if (file < 0)
        {
            var group = groups[owner];
            return role switch
            {
                GroupNamePart => group.IsSound ? "Sound name" : "Texture name",
                GroupShelfPart => "Whether this is music or a sound effect",
                _ => $"Tags for this {Names.EntryWord(group.IsSound)}, suggested from its file and folder names{(group.IsSound ? "" : " and color")}",
            };
        }
        return role switch
        {
            RemoveRole => "Leave this file out",
            KindRole => "What this map holds",
            NameRole => groups[owner].Files[file].Path,
            _ => groups[owner].Files[file].Duplicate,
        };
    }

    // ====================
    // Event Handlers
    // ====================
    void HandleNameChanged(object? sender, EventArgs e)
    {
        if (isPlacing || editing != EditedPart.Name)
            return;
        groups[editGroup].Name = nameField.Box.Text;
        Invalidate();
    }

    void HandleNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter)
            return;
        e.SuppressKeyPress = true;
        HideEditor();
    }

    // The keyboard has already gone elsewhere, so it is not taken back
    void HandleEditorLostFocus(object? sender, EventArgs e) => HideEditor();

    void HandleThumbsLoaded() => Invalidate();

    void HandleChoiceChanged(object? sender, EventArgs e) => ApplyChoice();

    // The pick may still be on its way when the list closes, so the editor hides after the messages already waiting
    void HandleChoiceClosed(object? sender, EventArgs e) => BeginInvoke(HideEditor);

    void HandleTagsChanged()
    {
        if (editing != EditedPart.Tags)
            return;
        groups[editGroup].Tags = tagBox.Tags.ToList();
        Relayout();
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>Shows the groups, which the list keeps and changes when a file is left out; with a target the groups show only their files.</summary>
    public void SetGroups(List<PendingGroup> pending, bool hasTarget)
    {
        HideEditor();
        groups = pending;
        isTarget = hasTarget;
        Relayout();
    }

    /// <summary>Sets the tags the tag editor suggests.</summary>
    public void SetTagSuggestions(IEnumerable<string> suggestions) => tagBox.SetSuggestions(suggestions);

    /// <summary>Hides the editor and scrolls to the top, as when a new import starts.</summary>
    public void Reset()
    {
        HideEditor();
        ScrollNow(0);
    }

    /// <summary>Disposes every loaded preview; the visible ones load again on the next paint.</summary>
    public void FreeThumbnails() => thumbs.Clear();

    // ====================
    // Input
    // ====================
    internal void ClickAt(Point point)
    {
        int part = HitTest(point);
        if (part < 0 || !Enabled)
            return;
        var (group, file, role) = UnpackPart(part);
        if (file < 0)
        {
            switch (role)
            {
                case GroupNamePart:
                    ShowName(group);
                    break;
                case GroupShelfPart:
                    ShowChoice(EditedPart.Shelf, group, 0);
                    break;
                default:
                    ShowTags(group, point);
                    break;
            }
            return;
        }
        if (role == RemoveRole)
            RemoveFile(group, file);
        else if (role == KindRole)
            ShowChoice(EditedPart.Kind, group, file);
    }

    // ====================
    // Editing
    // ====================
    void ShowName(int group)
    {
        HideEditor();
        editing = EditedPart.Name;
        editGroup = group;
        isPlacing = true;
        nameField.Box.Text = groups[group].Name;
        PlaceEditor();
        isPlacing = false;
        nameField.Visible = true;
        nameField.Box.Focus();
        nameField.Box.Select(nameField.Box.TextLength, 0);
        Invalidate();
    }

    // The list drops down at once, and the pick applies when it is made
    void ShowChoice(EditedPart part, int group, int file)
    {
        HideEditor();
        editing = part;
        editGroup = group;
        editFile = file;
        isPlacing = true;
        choiceBox.Items.Clear();
        if (part == EditedPart.Kind)
            choiceBox.Items.AddRange(Names.KindNames);
        else
            choiceBox.Items.AddRange(Names.SoundShelves.Select(Names.ShelfName).ToArray());
        choiceBox.SelectedIndex = part == EditedPart.Kind ? (int)groups[group].Files[file].Kind : Array.IndexOf(Names.SoundShelves, groups[group].Shelf);
        PlaceEditor();
        isPlacing = false;
        choiceBox.Visible = true;
        choiceBox.Focus();
        choiceBox.DroppedDown = true;
        Invalidate();
    }

    // A click on a chip's × removes that tag, and any other click starts typing
    void ShowTags(int group, Point point)
    {
        HideEditor();
        editing = EditedPart.Tags;
        editGroup = group;
        tagBox.SetTags(groups[group].Tags);
        PlaceEditor();
        tagBox.Visible = true;
        tagBox.ClickAt(new Point(point.X - tagBox.Left, point.Y - tagBox.Top));
        // A click on a chip's × can leave the typing field without the keyboard, and an editor without it would never hide
        if (editing == EditedPart.Tags && FindForm()?.ActiveControl != tagBox.input)
            HideEditor();
        Invalidate();
    }

    // Puts the shown editor over the part it edits at the current scroll and layout
    void PlaceEditor()
    {
        switch (editing)
        {
            case EditedPart.Name:
                nameField.Bounds = NameRect(editGroup);
                break;
            case EditedPart.Kind:
                PlaceChoice(KindRect(TileRect(editGroup, editFile)));
                break;
            case EditedPart.Shelf:
                PlaceChoice(ShelfRect(editGroup));
                break;
            case EditedPart.Tags:
                var tags = TagRect(editGroup);
                tagBox.SetBounds(tags.X, tags.Y, tags.Width, tags.Height);
                break;
        }
    }

    void PlaceChoice(Rectangle part) => choiceBox.SetBounds(part.X, part.Y + (part.Height - choiceBox.Height) / 2, part.Width, choiceBox.Height);

    // A pick can arrive before or after the list closes, so hiding applies it too
    void ApplyChoice()
    {
        if (isPlacing || choiceBox.SelectedIndex < 0 || editing is not (EditedPart.Kind or EditedPart.Shelf))
            return;
        var group = groups[editGroup];
        if (editing == EditedPart.Shelf)
            group.Shelf = Names.SoundShelves[choiceBox.SelectedIndex];
        else
            group.Files[editFile] = group.Files[editFile] with { Kind = (MapKind)choiceBox.SelectedIndex };
        Invalidate();
    }

    /// <summary>Commits what is being edited and hides the editor, which the caller does before it changes the groups. An editor that holds the keyboard hands it to the list first, so it stays in the card.</summary>
    public void HideEditor()
    {
        if (editing == EditedPart.None)
            return;
        ApplyChoice();
        if (editing == EditedPart.Tags)
            tagBox.CommitText();
        editing = EditedPart.None;
        if (nameField.ContainsFocus || choiceBox.ContainsFocus || tagBox.ContainsFocus)
            Focus();
        nameField.Visible = choiceBox.Visible = tagBox.Visible = false;
        Invalidate();
    }

    // Raised before Relayout, so a duplicate flag the dialog clears is laid out once
    void RemoveFile(int group, int file)
    {
        HideEditor();
        var removed = groups[group].Files[file];
        groups[group].Files.RemoveAt(file);
        if (groups[group].Files.Count == 0)
            groups.RemoveAt(group);
        OnFileRemoved?.Invoke(removed);
        Relayout();
    }

    // ====================
    // Layout
    // ====================
    // Lays the groups out, keeps an editor over its part and repaints
    void Relayout()
    {
        Measure();
        layouts = new GroupLayout[groups.Count];
        fileStarts = new int[groups.Count];
        innerWidth = Math.Max(S(40), Width - S(OuterPadX) * 2 - 2 - S(GroupPadX) * 2);
        int y = S(OuterPadY), files = 0;
        for (int i = 0; i < groups.Count; i++)
        {
            fileStarts[i] = files;
            files += groups[i].Files.Count;
            layouts[i] = LayoutGroup(groups[i]);
            layouts[i].Top = y;
            y += layouts[i].Height + S(GroupGap);
        }
        ContentHeight = groups.Count == 0 ? S(EmptyPadY) * 2 + Faces.Get(Face.Large, this).Height * 2 : y - S(GroupGap) + S(OuterPadY);
        isLayingOut = true;
        SetContentHeight(ContentHeight);
        isLayingOut = false;
        PlaceEditor();
        ClearHover();
        OnContentResized?.Invoke();
    }

    // The sizes the fonts and the scale give the parts
    void Measure()
    {
        choiceBox.Font = Faces.Get(Face.SmallButton, this);
        nameHeight = Faces.Get(Face.Semibold, this).Height + (S(5) + 1) * 2;
        kindHeight = choiceBox.PreferredHeight;
        smallHeight = Faces.Get(Face.Small, this).Height;
        previewSide = S(TileWidth) - 2 - S(TilePad) * 2;
        tileHeight = 2 + S(TilePad) * 2 + previewSide + S(TileInnerGap) + kindHeight + (S(TileInnerGap) + smallHeight) * 2;
        soundLineHeight = Math.Max(Faces.Get(Face.Semibold, this).Height, S(RemoveHeight));
        soundHeight = 2 + S(RowInnerGap) * 2 + soundLineHeight;
        lengthWidth = Palette.TextSize("00:00", Faces.Get(Face.Body, this)).Width;
    }

    GroupLayout LayoutGroup(PendingGroup group)
    {
        var layout = new GroupLayout();
        int y = 1 + S(GroupPadY);
        if (!isTarget)
            y += nameHeight + S(PartGap);
        layout.FilesTop = y;
        int count = group.Files.Count, columns = group.IsSound ? 1 : Math.Max(1, (innerWidth + S(TileGap)) / (S(TileWidth) + S(TileGap)));
        int rows = (count + columns - 1) / columns, rowY = 0;
        // A file with a duplicate note makes its row taller by the note's line
        int baseHeight = group.IsSound ? soundHeight : tileHeight, noteHeight = (group.IsSound ? S(RowInnerGap) : S(TileInnerGap)) + smallHeight;
        layout.Columns = columns;
        layout.RowTops = new int[rows];
        layout.RowHeights = new int[rows];
        for (int row = 0; row < rows; row++)
        {
            bool hasNote = group.Files.Skip(row * columns).Take(columns).Any(f => f.Duplicate != null);
            layout.RowTops[row] = rowY;
            layout.RowHeights[row] = baseHeight + (hasNote ? noteHeight : 0);
            rowY += layout.RowHeights[row] + S(TileGap);
        }
        y += rows == 0 ? 0 : rowY - S(TileGap);
        if (!isTarget)
        {
            layout.TagsTop = y + S(PartGap);
            layout.TagsHeight = ChipEditor.Arrange(group.Tags, innerWidth, this).Height;
            y = layout.TagsTop + layout.TagsHeight;
        }
        layout.Height = y + S(GroupPadY) + 1;
        return layout;
    }

    // ====================
    // Geometry
    // ====================
    int InnerX => S(OuterPadX) + 1 + S(GroupPadX);

    int GroupAt(int contentY) => FirstEndingBelow(layouts.Length, contentY, group => layouts[group].Top + layouts[group].Height);

    int GroupTop(int group) => layouts[group].Top - ScrollOffset;

    Rectangle BoxRect(int group) => new(S(OuterPadX), GroupTop(group), Width - S(OuterPadX) * 2, layouts[group].Height);

    internal Rectangle NameRect(int group) => new(InnerX, GroupTop(group) + 1 + S(GroupPadY), groups[group].IsSound ? innerWidth - S(ShelfWidth) - S(HeadGap) : innerWidth, nameHeight);

    internal Rectangle ShelfRect(int group) => new(InnerX + innerWidth - S(ShelfWidth), GroupTop(group) + 1 + S(GroupPadY), S(ShelfWidth), nameHeight);

    internal Rectangle TagRect(int group) => new(InnerX, GroupTop(group) + layouts[group].TagsTop, innerWidth, layouts[group].TagsHeight);

    // A texture's tile, or a sound's row across the group
    internal Rectangle TileRect(int group, int file)
    {
        var layout = layouts[group];
        int row = file / layout.Columns, column = file % layout.Columns;
        int width = groups[group].IsSound ? innerWidth : S(TileWidth);
        return new Rectangle(InnerX + column * (S(TileWidth) + S(TileGap)), GroupTop(group) + layout.FilesTop + layout.RowTops[row], width, layout.RowHeights[row]);
    }

    Rectangle PreviewRect(Rectangle tile) => new(tile.X + 1 + S(TilePad), tile.Y + 1 + S(TilePad), previewSide, previewSide);

    Rectangle KindRect(Rectangle tile)
    {
        var preview = PreviewRect(tile);
        return new Rectangle(preview.X, preview.Bottom + S(TileInnerGap), previewSide, kindHeight);
    }

    // A tile's lines under the kind: the file name, the size, then the duplicate note
    Rectangle TileLineRect(Rectangle tile, int line)
    {
        var kind = KindRect(tile);
        return new Rectangle(kind.X, kind.Bottom + S(TileInnerGap) + line * (smallHeight + S(TileInnerGap)), previewSide, smallHeight);
    }

    Rectangle RemoveRect(Rectangle tile, bool isSound) => isSound
        ? new Rectangle(tile.Right - 1 - S(RowPadX) - S(RemoveWidth), tile.Y + 1 + S(RowInnerGap) + (soundLineHeight - S(RemoveHeight)) / 2, S(RemoveWidth), S(RemoveHeight))
        : new Rectangle(tile.Right - 1 - S(6) - S(RemoveWidth), tile.Y + 1 + S(6), S(RemoveWidth), S(RemoveHeight));

    // A sound row's text: its label, then its file name, then its length at the right of the row
    (Rectangle Label, Rectangle Name, Rectangle Length) SoundParts(Rectangle row, string label)
    {
        int top = row.Y + 1 + S(RowInnerGap), gap = S(10);
        int innerLeft = row.X + 1 + S(RowPadX), removeLeft = RemoveRect(row, true).Left;
        var length = new Rectangle(removeLeft - gap - lengthWidth, top, lengthWidth, soundLineHeight);
        int labelWidth = Math.Min(Palette.TextSize(label, Faces.Get(Face.Semibold, this)).Width, (length.Left - innerLeft) / 2);
        var labelRect = new Rectangle(innerLeft, top, labelWidth, soundLineHeight);
        int nameLeft = labelRect.Right + gap;
        return (labelRect, new Rectangle(nameLeft, top, Math.Max(0, length.Left - gap - nameLeft), soundLineHeight), length);
    }

    Rectangle SoundNoteRect(Rectangle row) => new(row.X + 1 + S(RowPadX), row.Y + 1 + S(RowInnerGap) + soundLineHeight + S(RowInnerGap), row.Width - 2 - S(RowPadX) * 2, smallHeight);

    // A group's own part (its name, shelf or tags) is file -1, with the part as the role
    int PackPart(int group, int file, int role) => file < 0 ? GroupPartBase + group * GroupPartStride + role : ((fileStarts[group] + file) << RoleBits) | role;

    (int Group, int File, int Role) UnpackPart(int part)
    {
        if (part >= GroupPartBase)
            return ((part - GroupPartBase) / GroupPartStride, -1, (part - GroupPartBase) % GroupPartStride);
        int ordinal = part >> RoleBits, group = Array.BinarySearch(fileStarts, ordinal);
        if (group < 0)
            group = ~group - 1;
        return (group, ordinal - fileStarts[group], part & RoleMask);
    }

    // ====================
    // Painting
    // ====================
    void PaintEmpty(Graphics g)
    {
        var large = Faces.Get(Face.Large, this);
        int lineHeight = large.Height, top = S(EmptyPadY) - ScrollOffset;
        Palette.DrawText(g, "Nothing added yet.", large, new Rectangle(0, top, Width, lineHeight), Palette.Dim, Palette.Centered);
        Palette.DrawText(g, "Use Add files or Add folder, or drop images or sounds here.", large, new Rectangle(0, top + lineHeight, Width, lineHeight), Palette.Dim, Palette.Centered);
    }

    void PaintGroups(Graphics g)
    {
        for (int i = GroupAt(ScrollOffset); i < groups.Count && GroupTop(i) < Height; i++)
            PaintGroup(g, i);
    }

    void PaintGroup(Graphics g, int index)
    {
        var group = groups[index];
        var layout = layouts[index];
        var box = BoxRect(index);
        Palette.FillRounded(g, Palette.Bg, box, S(8));
        Palette.OutlineRounded(g, Palette.Line, box, S(8));
        if (!isTarget)
        {
            PaintName(g, index);
            if (group.IsSound)
                PaintChoice(g, ShelfRect(index), Names.ShelfName(group.Shelf), HoverPart == PackPart(index, -1, GroupShelfPart), editing == EditedPart.Shelf && editGroup == index);
        }
        for (int file = 0; file < group.Files.Count; file++)
        {
            var tile = TileRect(index, file);
            if (tile.Bottom < 0 || tile.Top > Height)
                continue;
            if (group.IsSound)
                PaintRow(g, index, file, tile);
            else
                PaintTile(g, index, file, tile);
        }
        if (!isTarget)
            PaintTags(g, index);
    }

    void PaintName(Graphics g, int index)
    {
        if (editing == EditedPart.Name && editGroup == index)
            return;
        var field = NameRect(index);
        Palette.DrawFieldFrame(g, field, this, Palette.Bg, false, true);
        Palette.DrawText(g, groups[index].Name, Faces.Get(Face.Semibold, this), Rectangle.Inflate(field, -S(8), 0), Palette.Text, Palette.Left);
    }

    // A drop-down at rest: its text and an arrow in a box, which the real drop-down replaces when it is clicked
    void PaintChoice(Graphics g, Rectangle bounds, string text, bool isHot, bool isEditing)
    {
        if (isEditing)
            return;
        var font = Faces.Get(Face.SmallButton, this);
        var arrow = new Rectangle(bounds.Right - S(19), bounds.Y + 1, S(18), bounds.Height - 2);
        Palette.FillRounded(g, Palette.Panel2, bounds, S(2));
        g.FillRectangle(Palette.Brush(Palette.Well), arrow);
        Palette.OutlineRounded(g, isHot ? Palette.Accent : Palette.Line, bounds, S(2));
        Palette.DrawText(g, text, font, new Rectangle(bounds.X + S(6), bounds.Y, bounds.Width - S(26), bounds.Height), Palette.Text, Palette.Left);
        Palette.DrawText(g, "▾", font, arrow, Palette.Text, Palette.Centered);
    }

    void PaintTags(Graphics g, int index)
    {
        if (editing == EditedPart.Tags && editGroup == index)
            return;
        var bounds = TagRect(index);
        var tags = groups[index].Tags;
        var arrangement = ChipEditor.Arrange(tags, innerWidth, this);
        Palette.DrawFieldFrame(g, bounds, this, Palette.Bg, false, true);
        for (int i = 0; i < arrangement.Chips.Length; i++)
            arrangement.Chips[i].Offset(bounds.Location);
        ChipEditor.PaintChips(g, this, tags, arrangement.Chips, -1);
        var input = arrangement.Input;
        Palette.DrawText(g, ChipEditor.Placeholder, Faces.Get(Face.Body, this), new Rectangle(bounds.X + input.X, bounds.Y + input.Y, input.Width, input.Height), Palette.Dim, Palette.Left);
    }

    // A texture's file: its preview, kind, name and size under it, and the × over its corner
    void PaintTile(Graphics g, int group, int file, Rectangle tile)
    {
        var item = groups[group].Files[file];
        int hover = HoverPart;
        Palette.FillRounded(g, Palette.Panel, tile, S(6));
        Palette.OutlineRounded(g, item.Duplicate != null ? Palette.Warn : Palette.Line, tile, S(6));
        var preview = PreviewRect(tile);
        Palette.FillRounded(g, Palette.Well, preview, S(3));
        if (thumbs.Get(ThumbCache.KeyOf(item.Preview?.Path ?? ""), preview.Width) is { } image)
            Palette.DrawFitted(g, image, preview);
        var small = Faces.Get(Face.Small, this);
        PaintChoice(g, KindRect(tile), Names.Kind(item.Kind), hover == PackPart(group, file, KindRole), editing == EditedPart.Kind && editGroup == group && editFile == file);
        Palette.DrawText(g, Path.GetFileName(item.Path), small, TileLineRect(tile, 0), Palette.Dim, Palette.Left);
        Palette.DrawText(g, $"{item.Width} × {item.Height}", small, TileLineRect(tile, 1), Palette.Dim, Palette.Left);
        if (item.Duplicate != null)
            Palette.DrawText(g, item.Duplicate, small, TileLineRect(tile, 2), Palette.Warn, Palette.Left);
        PaintRemove(g, RemoveRect(tile, false), hover == PackPart(group, file, RemoveRole));
    }

    // A sound's file: its take or label, its file name and its length, and the ×
    void PaintRow(Graphics g, int group, int file, Rectangle row)
    {
        var item = groups[group].Files[file];
        Palette.FillRounded(g, Palette.Panel, row, S(6));
        Palette.OutlineRounded(g, item.Duplicate != null ? Palette.Warn : Palette.Line, row, S(6));
        var label = Names.TakeTitle(item.Label, file);
        var (labelRect, nameRect, lengthRect) = SoundParts(row, label);
        Palette.DrawText(g, label, Faces.Get(Face.Semibold, this), labelRect, Palette.Text, Palette.Left);
        Palette.DrawText(g, Path.GetFileName(item.Path), Faces.Get(Face.Small, this), nameRect, Palette.Dim, Palette.Left);
        Palette.DrawText(g, Names.FormatLength(item.Seconds), Faces.Get(Face.Body, this), lengthRect, Palette.Dim, Palette.Left);
        if (item.Duplicate != null)
            Palette.DrawText(g, item.Duplicate, Faces.Get(Face.Small, this), SoundNoteRect(row), Palette.Warn, Palette.Left);
        PaintRemove(g, RemoveRect(row, true), HoverPart == PackPart(group, file, RemoveRole));
    }

    void PaintRemove(Graphics g, Rectangle bounds, bool isHot)
    {
        Palette.FillRounded(g, RemoveFill, bounds, S(4));
        Palette.OutlineRounded(g, isHot ? Palette.Danger : Palette.Line, bounds, S(4));
        Palette.DrawText(g, "×", Faces.Get(Face.Body, this), bounds, isHot ? Palette.Danger : Palette.Dim, Palette.Centered);
    }

    // ====================
    // Testing Access
    // ====================
    internal int GroupCount => groups.Count;

    internal int LoadedThumbnails => thumbs.Count;

    internal int PendingThumbnails => thumbs.PendingCount;

    internal bool IsEditing => editing != EditedPart.None;

    /// <summary>Scrolls so the group is the first in view.</summary>
    internal void ScrollToGroup(int group) => ScrollNow(layouts[group].Top - S(OuterPadY));

    /// <summary>The groups at least partly in view.</summary>
    internal IEnumerable<int> VisibleGroups() => Enumerable.Range(GroupAt(ScrollOffset), groups.Count).TakeWhile(i => i < groups.Count && GroupTop(i) < Height);

    internal Rectangle KindBounds(int group, int file) => KindRect(TileRect(group, file));

    internal Rectangle RemoveBounds(int group, int file) => RemoveRect(TileRect(group, file), groups[group].IsSound);
}
