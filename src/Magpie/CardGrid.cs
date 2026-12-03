using System.Drawing.Drawing2D;
using Magpie.Core;

namespace Magpie;

/// <summary>The scrolling card grid: the crumbs, then one card per shown entry, with only the visible cards drawn. Clicks pick, open or filter; thumbnails load in the background.</summary>
sealed class CardGrid : ScrollingControl
{
    // ====================
    // Data Structures
    // ====================
    /// <summary>A tag pill in the crumbs: the filter tag it removes and where it sits in the content.</summary>
    readonly record struct FilterPill(string Tag, Rectangle Bounds);

    // ====================
    // Constants
    // ====================
    // Each card owns this many hover parts: the card itself, its name, pick box and play button, then its chips
    const int PartsPerCard = 32;
    const int BodyPart = 0;
    const int NamePart = 1;
    const int PickPart = 2;
    const int PlayPart = 3;
    const int FirstChipPart = 4;
    // The filter pills above the cards count up from here, clear of every card part
    const int PillPartBase = 1 << 30;
    static readonly Color ProblemsFill = ColorTranslator.FromHtml("#4a2e2e");
    static readonly Color PickFill = Color.FromArgb(204, 10, 16, 26);

    // ====================
    // Properties
    // ====================
    /// <summary>The take each sound plays next, by entry id; entries not listed start at the first take.</summary>
    public Dictionary<string, int> NextTakes { get; } = new();

    // ====================
    // Events
    // ====================
    public event Action<Entry>? OnPlayClicked;
    public event Action<Entry>? OnEntryOpened;
    public event Action? OnAddClicked;

    // ====================
    // Fields
    // ====================
    readonly BrowseModel model;
    readonly ThumbCache thumbs;
    readonly FlatButton emptyButton = new("") { IsPrimary = true, Visible = false };
    readonly List<Card> cards = new();
    readonly List<FilterPill> pills = new();
    readonly Dictionary<string, int> chipWidths = new();
    readonly Pen checkPen = new(Color.White) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
    readonly Point[] check = new Point[3];
    Library? library;
    string problemText = "";
    string titleText = "";
    string infoText = "";
    string[] filterTags = [];
    string[] emptyLines = [];
    string? playingId;
    Rectangle problemsBounds;
    Rectangle titleBounds;
    Rectangle infoBounds;
    Rectangle emptyBounds;
    int[] rowTops = [];
    int[] rowHeights = [];
    int columns = 1;
    int cardWidth;
    int nameHeight;
    int chipHeight;
    int focusPos = -1;
    bool isKeyboardFocus;
    int crumbsBottom;
    GraphicsPath? cornerMask;

    // ====================
    // Constructor
    // ====================
    public CardGrid(BrowseModel model) : base(true)
    {
        this.model = model;
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
        BackColor = Palette.Bg;
        thumbs = new ThumbCache(this);
        Controls.Add(emptyButton);
        thumbs.OnLoaded += HandleThumbsLoaded;
        emptyButton.Click += HandleEmptyClicked;
        GotFocus += HandleFocusChanged;
        LostFocus += HandleFocusChanged;
        model.OnChanged += HandleModelChanged;
        model.OnCardSizeChanged += HandleCardSizeChanged;
        model.OnSelectionChanged += HandleSelectionChanged;
    }

    // ====================
    // Control Overrides
    // ====================
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        thumbs.BeginFrame();
        int offset = ScrollOffset;
        PaintCrumbs(g, offset);
        if (cards.Count == 0)
            PaintEmpty(g);
        else
            PaintCards(g, offset);
        PaintScrollStrip(g);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        Relayout(true);
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        chipWidths.Clear();
        thumbs.Clear();
        Relayout(true);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        isKeyboardFocus = false;
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left && !IsStripPress)
            ClickAt(e.Location, ModifierKeys);
    }

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    // Arrows move the focused card; Enter opens it and Space picks it
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (cards.Count == 0)
            return;
        int step = e.KeyCode switch
        {
            Keys.Left => -1,
            Keys.Right => 1,
            Keys.Up => -columns,
            Keys.Down => columns,
            _ => 0,
        };
        if (step != 0)
        {
            focusPos = focusPos < 0 ? 0 : Math.Clamp(focusPos + step, 0, cards.Count - 1);
            isKeyboardFocus = true;
            EnsureVisible(focusPos);
            Invalidate();
        }
        else if (e.KeyCode == Keys.Space && focusPos >= 0)
            model.TogglePick(focusPos);
        else if (e.KeyCode == Keys.Enter && focusPos >= 0)
            OnEntryOpened?.Invoke(cards[focusPos].Entry);
        else
            return;
        e.Handled = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            thumbs.Dispose();
            checkPen.Dispose();
            cornerMask?.Dispose();
        }
        base.Dispose(disposing);
    }

    // ====================
    // Hover Parts
    // ====================
    protected override int HitTest(Point point)
    {
        int offset = ScrollOffset;
        for (int i = 0; i < pills.Count; i++)
            if (pills[i].Bounds.Contains(point.X, point.Y + offset))
                return PackPart(-1, i);
        if (cards.Count == 0 || point.X < Pad)
            return -1;
        int row = RowAt(point.Y + offset);
        int stride = cardWidth + Gap, column = (point.X - Pad) / stride;
        int position = row * columns + column;
        if (row >= rowTops.Length || column >= columns || position >= cards.Count || (point.X - Pad) % stride >= cardWidth || point.Y + offset < rowTops[row])
            return -1;
        var card = cards[position];
        var rect = CardRect(row, column);
        var box = BoxRect(card, rect);
        if (PickRect(box).Contains(point))
            return PackPart(position, PickPart);
        if (card.IsSound && PlayRect(box).Contains(point))
            return PackPart(position, PlayPart);
        var name = NameRect(rect, box);
        for (int c = 0; c < card.Chips.Length; c++)
            if (ChipRect(name, card.Chips[c]).Contains(point))
                return PackPart(position, FirstChipPart + c);
        return PackPart(position, name.Contains(point) ? NamePart : BodyPart);
    }

    protected override string? TipText(int part)
    {
        var (position, slot) = UnpackPart(part);
        if (position < 0)
            return "Remove this tag from the filter";
        var card = cards[position];
        if (slot < FirstChipPart)
            return slot switch
            {
                NamePart => card.Entry.Name,
                PickPart => "Select (or Ctrl+click the card; Shift+click selects a range)",
                PlayPart => card.PlayTip,
                _ => null,
            };
        var chip = card.Chips[slot - FirstChipPart];
        return chip.Role switch
        {
            Card.ChipRole.Kind => Names.Kind(chip.Kind),
            Card.ChipRole.Tag => $"Show {EntryWord}s tagged {chip.Text}",
            _ => null,
        };
    }

    // ====================
    // Event Handlers
    // ====================
    void HandleModelChanged()
    {
        bool keepScroll = model.KeepsScroll;
        cards.Clear();
        foreach (var entry in model.Shown)
            cards.Add(new Card(entry));
        filterTags = model.Filter.Tags.Count > 1 ? model.Filter.Tags.ToArray() : [];
        BuildCrumbText();
        ClearHover();
        if (keepScroll)
            thumbs.ForgetFailed();
        else
        {
            focusPos = -1;
            ScrollNow(0);
        }
        focusPos = focusPos < cards.Count ? focusPos : -1;
        Relayout(keepScroll);
    }

    void HandleCardSizeChanged() => Relayout(true);

    void HandleFocusChanged(object? sender, EventArgs e) => Invalidate();

    void HandleThumbsLoaded() => Invalidate();

    void HandleSelectionChanged() => Invalidate();

    void HandleEmptyClicked(object? sender, EventArgs e) => OnAddClicked?.Invoke();

    // ====================
    // Public Methods
    // ====================
    /// <summary>Sets the library the thumbnails are read from.</summary>
    public void SetLibrary(Library? library)
    {
        this.library = library;
        thumbs.Clear();
        Invalidate();
    }

    /// <summary>Sets the library's problem lines shown in a box above the cards.</summary>
    public void SetProblems(List<string> problems)
    {
        problemText = string.Join('\n', problems);
        Relayout(true);
    }

    /// <summary>Marks the sound that is playing, or none with null, so its card is highlighted.</summary>
    public void SetPlaying(string? entryId)
    {
        playingId = entryId;
        Invalidate();
    }

    /// <summary>The position of the take the entry's play button plays next, or -1 when it has no files.</summary>
    public int NextTakeOf(Entry entry) => entry.Files.Count == 0 ? -1 : NextTakes.GetValueOrDefault(entry.Id) % entry.Files.Count;

    /// <summary>Disposes every loaded thumbnail; the visible ones load again on the next paint.</summary>
    public void FreeThumbnails() => thumbs.Clear();

    /// <summary>Gives the keyboard to the entry's card, scrolled into view; when the entry is not shown, to the grid alone.</summary>
    public void FocusEntry(Entry entry)
    {
        Focus();
        int position = cards.FindIndex(c => c.Entry == entry);
        if (position < 0)
            return;
        focusPos = position;
        isKeyboardFocus = true;
        EnsureVisible(position);
        Invalidate();
    }

    // ====================
    // Input
    // ====================
    // Ctrl+click on a tag chip adds the tag to the filter instead of replacing it
    internal void ClickAt(Point point, Keys modifiers)
    {
        int part = HitTest(point);
        if (part < 0)
            return;
        var (position, slot) = UnpackPart(part);
        if (position < 0)
        {
            model.ToggleTag(pills[slot].Tag, true);
            return;
        }
        var card = cards[position];
        focusPos = position;
        var chip = slot >= FirstChipPart ? card.Chips[slot - FirstChipPart] : default;
        if (slot >= FirstChipPart && chip.Role == Card.ChipRole.Tag)
            model.ToggleTag(chip.Text, (modifiers & Keys.Control) != 0);
        else if (slot == PlayPart)
            OnPlayClicked?.Invoke(card.Entry);
        else if ((modifiers & Keys.Shift) != 0 && model.TryPickRange(position))
            return;
        else if ((modifiers & Keys.Control) != 0 || slot == PickPart)
            model.TogglePick(position);
        else
            OnEntryOpened?.Invoke(card.Entry);
    }

    // ====================
    // Testing Access
    // ====================
    /// <summary>Moves the pointer over the grid as the mouse would.</summary>
    internal void MovePointer(Point point) => MoveHover(point);

    internal int CardCount => cards.Count;

    internal int LoadedThumbnails => thumbs.Count;

    internal int PendingThumbnails => thumbs.PendingCount;

    internal int Columns => columns;

    /// <summary>Where the card at the position is in the control; it may be scrolled out of view.</summary>
    internal Rectangle CardBounds(int position) => CardRect(position / columns, position % columns);

    /// <summary>Where the card's chip with that text is in the control.</summary>
    internal Rectangle ChipBounds(int position, string text)
    {
        var rect = CardBounds(position);
        return ChipRect(NameRect(rect, BoxRect(cards[position], rect)), cards[position].Chips.First(c => c.Text == text));
    }

    /// <summary>Where the filter pill is in the control.</summary>
    internal Rectangle PillBounds(int index) => pills[index].Bounds with { Y = pills[index].Bounds.Y - ScrollOffset };

    internal int PillCount => pills.Count;

    // ====================
    // Layout
    // ====================
    // Lays the content out again and repaints; keepAnchor keeps the first visible card where it is on screen when its row moves, but only once the view is past the top of the first card row, so a header that grows doesn't push the title out of view
    void Relayout(bool keepAnchor)
    {
        int anchorPosition = -1, anchorDelta = 0;
        if (keepAnchor && cards.Count > 0 && rowTops.Length > 0 && ScrollOffset > rowTops[0])
        {
            int row = Math.Min(RowAt(ScrollOffset), rowTops.Length - 1);
            anchorPosition = Math.Min(row * columns, cards.Count - 1);
            anchorDelta = ScrollOffset - rowTops[row];
        }
        LayoutContent();
        if (anchorPosition >= 0 && rowTops.Length > 0)
            ScrollNow(rowTops[Math.Min(anchorPosition / columns, rowTops.Length - 1)] + anchorDelta);
        Invalidate();
    }

    // Places the crumbs and the cards in content coordinates (the top of the content is 0) and sets how tall it all is
    void LayoutContent()
    {
        if (Width <= 0 || Height <= 0)
            return;
        var body = Faces.Get(Face.Body, this);
        int contentWidth = Math.Max(1, Width - Pad * 2), y = S(12);
        if (problemText.Length > 0)
        {
            int textHeight = Palette.TextSize(problemText, body, contentWidth - S(24) - 2).Height;
            problemsBounds = new Rectangle(Pad, y, contentWidth, textHeight + S(16) + 2);
            y = problemsBounds.Bottom + S(12);
        }
        else
            problemsBounds = Rectangle.Empty;
        titleBounds = new Rectangle(Pad, y, contentWidth, Palette.TextSize(titleText, Faces.Get(Face.Title, this)).Height);
        y = titleBounds.Bottom + S(2);
        infoBounds = new Rectangle(Pad, y, contentWidth, Palette.TextSize(infoText, body).Height);
        y = infoBounds.Bottom + S(10);
        y = LayoutPills(body, contentWidth, y);
        crumbsBottom = y;
        if (cards.Count == 0)
        {
            LayoutEmpty();
            SetContentHeight(0);
        }
        else
            SetContentHeight(LayoutCards(contentWidth, y) + S(70));
    }

    // Gives the next item of a wrapping row its place and moves x past it; the row breaks when the item would pass maxWidth
    static Point Flow(ref int x, ref int y, int width, int rowHeight, int gap, int maxWidth)
    {
        if (x > 0 && x + width > maxWidth)
        {
            x = 0;
            y += rowHeight + gap;
        }
        var place = new Point(x, y);
        x += width + gap;
        return place;
    }

    int LayoutPills(Font body, int contentWidth, int y)
    {
        pills.Clear();
        if (filterTags.Length == 0)
            return y;
        int height = Palette.TextSize("Ag", body).Height + S(4) + 2, x = 0, rowY = 0;
        foreach (var tag in filterTags)
        {
            int width = Palette.TextSize(PillText(tag), body).Width + S(20) + 2;
            var place = Flow(ref x, ref rowY, width, height, S(6), contentWidth);
            pills.Add(new FilterPill(tag, new Rectangle(Pad + place.X, y + place.Y, width, height)));
        }
        return y + rowY + height + S(12);
    }

    // The message and its button sit in the middle of the space under the crumbs; the empty grid doesn't scroll
    void LayoutEmpty()
    {
        string word = EntryWord;
        emptyLines = model.Shown.Count == 0 && model.SideEntries.Count > 0
            ? [$"No {word}s match."]
            : [model.EntryCount > 0 ? $"No {word}s yet." : "The library is empty.", $"Drop {(model.Side == BrowseSide.Audio ? "sounds" : "images")} or folders anywhere on the window, or"];
        bool hasButton = emptyLines.Length > 1;
        emptyButton.Text = $"Add {word}s";
        emptyButton.Visible = hasButton;
        int lineHeight = Palette.TextSize("Ag", Faces.Get(Face.Large, this)).Height;
        var buttonSize = hasButton ? emptyButton.GetPreferredSize(Size.Empty) : Size.Empty;
        int linesHeight = lineHeight * emptyLines.Length;
        int blockHeight = linesHeight + (hasButton ? S(12) + buttonSize.Height : 0);
        int top = crumbsBottom + Math.Max(S(24), (Height - crumbsBottom - blockHeight) / 2);
        emptyBounds = new Rectangle(0, top, Width, linesHeight);
        if (hasButton)
            emptyButton.SetBounds((Width - buttonSize.Width) / 2, emptyBounds.Bottom + S(12), buttonSize.Width, buttonSize.Height);
    }

    int LayoutCards(int contentWidth, int y)
    {
        emptyButton.Visible = false;
        columns = Math.Max(1, (contentWidth + Gap) / (S(model.CardSize) + Gap));
        cardWidth = Math.Max(S(40), (contentWidth - (columns - 1) * Gap) / columns);
        var small = Faces.Get(Face.Small, this);
        nameHeight = Palette.TextSize("Ag", Faces.Get(Face.Semibold, this)).Height;
        chipHeight = Palette.TextSize("Ag", small).Height + S(2);
        int chipAreaWidth = cardWidth - 2 - S(16);
        int rowCount = (cards.Count + columns - 1) / columns;
        rowTops = new int[rowCount];
        rowHeights = new int[rowCount];
        for (int i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            int x = 0, chipY = 0;
            for (int c = 0; c < card.Chips.Length; c++)
            {
                card.Chips[c].Width = Math.Min(ChipWidth(card.Chips[c].Text, small), chipAreaWidth);
                card.Chips[c].Pos = Flow(ref x, ref chipY, card.Chips[c].Width, chipHeight, S(3), chipAreaWidth);
            }
            int chipsHeight = card.Chips.Length == 0 ? 0 : chipY + chipHeight;
            int height = 1 + BoxHeight(card, cardWidth) + S(6) + nameHeight + S(5) + chipsHeight + S(8) + 1, row = i / columns;
            rowHeights[row] = Math.Max(rowHeights[row], height);
        }
        for (int r = 0; r < rowCount; r++)
        {
            rowTops[r] = y;
            y += rowHeights[r] + Gap;
        }
        BuildCornerMask();
        return y - Gap;
    }

    // The two corners the card's rounded outline cuts off, drawn over the square thumbnail
    void BuildCornerMask()
    {
        cornerMask?.Dispose();
        int radius = S(8), diameter = radius * 2;
        cornerMask = new GraphicsPath();
        cornerMask.StartFigure();
        cornerMask.AddArc(0, 0, diameter, diameter, 180, 90);
        cornerMask.AddLine(radius, 0, 0, 0);
        cornerMask.CloseFigure();
        cornerMask.StartFigure();
        cornerMask.AddArc(cardWidth - diameter, 0, diameter, diameter, 270, 90);
        cornerMask.AddLine(cardWidth, radius, cardWidth, 0);
        cornerMask.CloseFigure();
    }

    // ====================
    // Geometry
    // ====================
    // The space left and right of the cards, and between them
    int Pad => S(16);

    int Gap => S(12);

    int ChipWidth(string text, Font small)
    {
        if (!chipWidths.TryGetValue(text, out int width))
            chipWidths[text] = width = Palette.TextSize(text, small).Width + S(10) + 2;
        return width;
    }

    static string PillText(string tag) => tag + " ×";

    int RowAt(int contentY) => FirstEndingBelow(rowTops.Length, contentY, row => rowTops[row] + rowHeights[row]);

    Rectangle CardRect(int row, int column) =>
        new(Pad + column * (cardWidth + Gap), rowTops[row] - ScrollOffset, cardWidth, rowHeights[row]);

    static int BoxHeight(Card card, int width) => card.IsSound ? (width - 2) / 2 : width - 2;

    Rectangle BoxRect(Card card, Rectangle rect) => new(rect.X + 1, rect.Y + 1, rect.Width - 2, BoxHeight(card, rect.Width));

    Rectangle PickRect(Rectangle box) => new(box.X + S(6), box.Y + S(6), S(22), S(22));

    Rectangle PlayRect(Rectangle box)
    {
        int diameter = S(56);
        return new Rectangle(box.X + (box.Width - diameter) / 2, box.Y + (box.Height - diameter) / 2, diameter, diameter);
    }

    Rectangle NameRect(Rectangle rect, Rectangle box) => new(rect.X + 1 + S(8), box.Bottom + S(6), rect.Width - 2 - S(16), nameHeight);

    Rectangle ChipRect(Rectangle name, Card.Chip chip) => new(name.X + chip.Pos.X, name.Bottom + S(5) + chip.Pos.Y, chip.Width, chipHeight);

    void EnsureVisible(int position)
    {
        int row = position / columns, top = rowTops[row] - S(12), bottom = rowTops[row] + rowHeights[row] + S(12);
        if (top < ScrollOffset)
            ScrollTo(top);
        else if (bottom > ScrollOffset + Height)
            ScrollTo(bottom - Height);
    }

    // ====================
    // Painting
    // ====================
    void BuildCrumbText()
    {
        string word = EntryWord;
        var filter = model.Filter;
        titleText = filter.IsUntaggedOnly ? "Untagged" : filter.Tags.Count > 0 ? string.Join(" + ", filter.Tags) : $"All {word}s";
        bool isFiltered = filter.Query.Length > 0 || filter.Has.Count > 0 || (model.Side == BrowseSide.Audio && filter.Shelf != null);
        infoText = Names.Plural(model.Shown.Count, word) + (isFiltered ? " matching the search" : "");
    }

    void PaintCrumbs(Graphics g, int offset)
    {
        if (offset >= crumbsBottom)
            return;
        var body = Faces.Get(Face.Body, this);
        if (problemText.Length > 0)
        {
            var box = problemsBounds with { Y = problemsBounds.Y - offset };
            Palette.FillRounded(g, ProblemsFill, box, S(6));
            Palette.OutlineRounded(g, Palette.Danger, box, S(6));
            Palette.DrawText(g, problemText, body, Rectangle.Inflate(box, -S(12) - 1, -S(8) - 1), Palette.Text, Palette.Wrapped);
        }
        Palette.DrawText(g, titleText, Faces.Get(Face.Title, this), titleBounds with { Y = titleBounds.Y - offset }, Palette.Text, Palette.Left);
        Palette.DrawText(g, infoText, body, infoBounds with { Y = infoBounds.Y - offset }, Palette.Dim, Palette.Left);
        int hoveredPill = HoverPart >= 0 && UnpackPart(HoverPart) is (-1, var pill) ? pill : -1;
        for (int i = 0; i < pills.Count; i++)
        {
            var bounds = pills[i].Bounds with { Y = pills[i].Bounds.Y - offset };
            Palette.FillRounded(g, Palette.Accent, bounds, bounds.Height / 2);
            if (i == hoveredPill)
                Palette.OutlineRounded(g, Palette.Accent2, bounds, bounds.Height / 2);
            Palette.DrawText(g, PillText(pills[i].Tag), body, bounds, Palette.Ink, Palette.Centered);
        }
    }

    void PaintEmpty(Graphics g)
    {
        var large = Faces.Get(Face.Large, this);
        int lineHeight = emptyBounds.Height / emptyLines.Length;
        for (int i = 0; i < emptyLines.Length; i++)
            Palette.DrawText(g, emptyLines[i], large, new Rectangle(0, emptyBounds.Y + i * lineHeight, Width, lineHeight), Palette.Dim, Palette.Centered);
    }

    void PaintCards(Graphics g, int offset)
    {
        var (hoveredCard, hoveredSlot) = HoverPart >= 0 ? UnpackPart(HoverPart) : (-1, -1);
        for (int row = RowAt(offset); row < rowTops.Length && rowTops[row] < offset + Height; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                int position = row * columns + column;
                if (position >= cards.Count)
                    break;
                PaintCard(g, cards[position], CardRect(row, column), position == hoveredCard ? hoveredSlot : -1, position == focusPos && Focused && isKeyboardFocus);
            }
        }
    }

    // hoveredSlot is the part of the card under the mouse, or -1 when the mouse is elsewhere
    void PaintCard(Graphics g, Card card, Rectangle rect, int hoveredSlot, bool isFocused)
    {
        bool isHovered = hoveredSlot >= 0;
        bool isAnyPicked = model.Filter.Picks.Count > 0;
        var nameFont = Faces.Get(Face.Semibold, this);
        var chipFont = Faces.Get(Face.Small, this);
        bool isPicked = model.Filter.Picks.Contains(card.Entry.Id);
        bool isPlaying = card.IsSound && card.Entry.Id == playingId;
        bool isHighlighted = isPicked || isPlaying;
        int radius = S(8);
        Palette.FillRounded(g, Palette.Panel, rect, radius);
        var box = BoxRect(card, rect);
        if (card.IsSound)
            PaintSoundBox(g, card, box, hoveredSlot == PlayPart, isPlaying);
        else
            PaintThumb(g, card, box, hoveredSlot);
        if (cornerMask != null)
        {
            g.TranslateTransform(rect.X, rect.Y);
            g.FillPath(Palette.Brush(Palette.Bg), cornerMask);
            g.ResetTransform();
        }
        if (isHighlighted)
            Palette.DrawHighlightRing(g, rect, radius);
        Palette.OutlineRounded(g, isHighlighted ? Palette.Accent2 : isHovered || isFocused ? Palette.Accent : Palette.Line, rect, radius);
        if (isHovered || isPicked || isAnyPicked)
            PaintPick(g, PickRect(box), isPicked);
        var name = NameRect(rect, box);
        Palette.DrawText(g, card.Entry.Name, nameFont, name, Palette.Text, Palette.Left);
        int next = card.IsSound ? NextTakeOf(card.Entry) : -1;
        for (int c = 0; c < card.Chips.Length; c++)
        {
            var chip = card.Chips[c];
            var bounds = ChipRect(name, chip);
            bool isChipHovered = hoveredSlot == FirstChipPart + c;
            if (chip.Role == Card.ChipRole.Tag)
                Palette.OutlineRounded(g, isChipHovered ? Palette.Accent2 : Palette.Line, bounds, S(3));
            else
            {
                Palette.FillRounded(g, Palette.Panel2, bounds, S(3));
                if (isChipHovered)
                    Palette.OutlineRounded(g, Palette.Accent2, bounds, S(3));
            }
            string text = card.IsSound && c == 0 && chip.Role == Card.ChipRole.Info && next >= 0 ? card.Lengths[next] : chip.Text;
            Palette.DrawText(g, text, chipFont, bounds, isChipHovered ? Color.White : Palette.Dim, Palette.Centered);
        }
    }

    // The checkerboard with the map's thumbnail fitted inside; hovering a kind chip shows that map
    void PaintThumb(Graphics g, Card card, Rectangle box, int hoveredSlot)
    {
        Palette.FillThumbChecker(g, box, this);
        if (card.CoverIndex < 0)
        {
            Palette.DrawText(g, "NO MAPS", Faces.Get(Face.Bold, this), box, Palette.Dim, Palette.Centered);
            return;
        }
        if (library == null)
            return;
        // The hovered map shows once its thumbnail has loaded; until then the cover stays
        Bitmap? image = null;
        if (hoveredSlot >= FirstChipPart && card.Chips[hoveredSlot - FirstChipPart].Role == Card.ChipRole.Kind)
            image = thumbs.Get(ThumbKey(library, card, card.Chips[hoveredSlot - FirstChipPart].FileIndex), box.Width);
        image ??= thumbs.Get(ThumbKey(library, card, card.CoverIndex), box.Width);
        if (image != null)
            Palette.DrawFitted(g, image, box);
    }

    void PaintSoundBox(Graphics g, Card card, Rectangle box, bool isPlayHovered, bool isPlaying)
    {
        g.FillRectangle(Palette.Brush(Palette.Well), box);
        Palette.DrawPlayButton(g, PlayRect(box), isPlayHovered || isPlaying, card.IsMusic && isPlaying);
    }

    void PaintPick(Graphics g, Rectangle bounds, bool isPicked)
    {
        Palette.FillRounded(g, isPicked ? Palette.Accent : PickFill, bounds, S(5));
        Palette.OutlineRounded(g, isPicked ? Palette.Accent : Palette.Line, bounds, S(5));
        check[0] = new Point(bounds.X + S(5), bounds.Y + S(11));
        check[1] = new Point(bounds.X + S(9), bounds.Y + S(15));
        check[2] = new Point(bounds.X + S(17), bounds.Y + S(7));
        checkPen.Color = isPicked ? Palette.Ink : Palette.Text;
        checkPen.Width = S(2);
        g.DrawLines(checkPen, check);
    }

    // ====================
    // Internal Helpers
    // ====================
    string EntryWord => Names.EntryWord(model.Side);

    // A filter pill is card -1, with its place among the pills as the slot
    static int PackPart(int card, int slot) => card < 0 ? PillPartBase + slot : card * PartsPerCard + slot;

    static (int Card, int Slot) UnpackPart(int part) => part >= PillPartBase ? (-1, part - PillPartBase) : (part / PartsPerCard, part % PartsPerCard);

    static string ThumbKey(Library library, Card card, int file) => card.ThumbKeys[file] ??= ThumbCache.KeyOf(library, card.Entry.Id, card.Entry.Files[file]);
}
