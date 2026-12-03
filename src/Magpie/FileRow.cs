using System.ComponentModel;
using System.Drawing.Drawing2D;
using Magpie.Core;

namespace Magpie;

/// <summary>One file of the open entry in the panel's list: a texture's map with its thumbnail, kind list, name, size and 1-9 key, or a sound's take with its play button, label, name and length. Clicking it shows that file.</summary>
sealed class FileRow : DrawnControl
{
    // ====================
    // Constants
    // ====================
    internal const int RowPart = 0;
    internal const int RemovePart = 1;
    internal const int PlayPart = 2;

    // ====================
    // Properties
    // ====================
    public EntryFile File { get; private set; } = new();
    /// <summary>The kind last picked in the list, or the file's own until a pick; a choice only highlighted in an open list doesn't count.</summary>
    public MapKind Kind => isSound ? File.Kind : (MapKind)kindBox.PickedIndex;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsShown
    {
        get => isShown;
        set
        {
            isShown = value;
            Invalidate();
        }
    }

    /// <summary>Whether a sound row's file is the one playing, which lights its play button with a stop square.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsPlaying
    {
        get => isPlaying;
        set
        {
            isPlaying = value;
            Invalidate();
        }
    }

    // ====================
    // Events
    // ====================
    public event Action<FileRow>? OnSelected;
    public event Action<FileRow>? OnPlayClicked;
    public event Action<FileRow>? OnRemoveClicked;
    public event Action<FileRow>? OnKindChanged;

    // ====================
    // Fields
    // ====================
    internal readonly bool isSound;
    internal readonly DropDown kindBox = new() { IsPickOnly = true };
    internal string takeTitle = "";
    readonly ThumbCache thumbs;
    string thumbKey = "";
    string sizeText = "";
    // The text at the right: a texture's 1-9 key, or a sound's length
    string extra = "";
    bool isShown;
    bool isPlaying;

    // ====================
    // Constructor
    // ====================
    public FileRow(ThumbCache thumbs, bool isSound)
    {
        this.thumbs = thumbs;
        this.isSound = isSound;
        AutoSize = true;
        TabStop = false;
        if (isSound)
            return;
        kindBox.Items.AddRange(Names.KindNames);
        Tip.SetToolTip(kindBox, "What this map holds");
        Controls.Add(kindBox);
        kindBox.SelectionChangeCommitted += HandleKindCommitted;
    }

    // ====================
    // Control Overrides
    // ====================
    /// <summary>The row's height at the current screen scale.</summary>
    public override Size GetPreferredSize(Size proposedSize)
    {
        kindBox.Font = Faces.Get(Face.SmallButton, this);
        int pad = S(5) * 2, smallHeight = Faces.Get(Face.Small, this).Height;
        int height = isSound ? Math.Max(S(30), Faces.Get(Face.Semibold, this).Height + smallHeight) : Math.Max(S(52), kindBox.Height + smallHeight * 2 + S(2));
        return new Size(proposedSize.Width, pad + height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Palette.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (isShown || HoverPart >= 0)
            g.FillRectangle(Palette.Brush(Palette.Panel2), ClientRectangle);
        if (isShown)
            g.FillRectangle(Palette.Brush(Palette.Accent), 0, 0, S(3), Height);
        var small = Faces.Get(Face.Small, this);
        var info = InfoBounds(out var extraBounds);
        Palette.DrawText(g, extra, Faces.Get(Face.Body, this), extraBounds, Palette.Dim, Palette.Left);
        Palette.DrawText(g, "×", Faces.Get(Face.Large, this), RemoveBounds, HoverPart == RemovePart ? Palette.Danger : Palette.Dim, Palette.Centered);
        if (isSound)
        {
            Palette.DrawPlayButton(g, PlayBounds, HoverPart == PlayPart || isPlaying, isPlaying);
            var semibold = Faces.Get(Face.Semibold, this);
            int top = (Height - semibold.Height - small.Height) / 2;
            Palette.DrawText(g, takeTitle, semibold, new Rectangle(info.X, top, info.Width, semibold.Height), Palette.Text, Palette.Left);
            Palette.DrawText(g, File.File, small, new Rectangle(info.X, top + semibold.Height, info.Width, small.Height), Palette.Dim, Palette.Left);
            return;
        }
        var thumb = ThumbBounds;
        Palette.FillRounded(g, Palette.Well, thumb, S(3));
        if (thumbs.Get(thumbKey, thumb.Width) is { } image)
            Palette.DrawFitted(g, image, thumb);
        int nameTop = kindBox.Bottom + S(1);
        Palette.DrawText(g, File.File, small, new Rectangle(info.X, nameTop, info.Width, small.Height), Palette.Dim, Palette.Left);
        Palette.DrawText(g, sizeText, small, new Rectangle(info.X, nameTop + small.Height, info.Width, small.Height), Palette.Dim, Palette.Left);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        PlaceKindBox();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        PlaceKindBox();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left)
            ClickPart(HitTest(e.Location));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            kindBox.Dispose();
        base.Dispose(disposing);
    }

    // ====================
    // Hover Parts
    // ====================
    protected override int HitTest(Point point)
    {
        if (!ClientRectangle.Contains(point))
            return -1;
        if (RemoveBounds.Contains(point))
            return RemovePart;
        return isSound && PlayBounds.Contains(point) ? PlayPart : RowPart;
    }

    // The file name is the row's tooltip
    protected override string? TipText(int part) => part switch
    {
        RemovePart => isSound ? "Remove this file (it goes to the Recycle Bin)" : "Remove this map (its file goes to the Recycle Bin)",
        PlayPart => "Play or stop this file",
        _ => File.File,
    };

    // ====================
    // Event Handlers
    // ====================
    void HandleKindCommitted(object? sender, EventArgs e) => OnKindChanged?.Invoke(this);

    // ====================
    // Public Methods
    // ====================
    /// <summary>Shows the file: its position in the entry's list, and for a texture the cache key of its thumbnail.</summary>
    public void SetFile(EntryFile file, int position, string newThumbKey)
    {
        File = file;
        thumbKey = newThumbKey;
        if (isSound)
        {
            takeTitle = Names.TakeTitle(file.Label, position);
            extra = Names.FormatLength(file.Seconds);
        }
        else
        {
            kindBox.SetChoice((int)file.Kind);
            sizeText = $"{file.Width} × {file.Height} · {Names.FileSize(file.Bytes)}";
            extra = position < 9 ? (position + 1).ToString() : "";
        }
        PlaceKindBox();
        // A reused row drops the tip naming its last file
        ClearHover();
    }

    // ====================
    // Internal Helpers
    // ====================
    int Inset => S(17);

    Rectangle RemoveBounds => new(Width - S(32), (Height - S(22)) / 2, S(18), S(22));

    Rectangle PlayBounds => new(Inset, (Height - S(30)) / 2, S(30), S(30));

    Rectangle ThumbBounds => new(Inset, S(5), S(52), S(52));

    // The row's text column, between the picture and the right-hand text; extraBounds is that right-hand text
    Rectangle InfoBounds(out Rectangle extraBounds)
    {
        int gap = S(10), removeLeft = RemoveBounds.Left, extraWidth = extra.Length > 0 ? Palette.TextSize(extra, Faces.Get(Face.Body, this)).Width : 0;
        extraBounds = new Rectangle(removeLeft - gap - extraWidth, 0, extraWidth, Height);
        int left = (isSound ? PlayBounds : ThumbBounds).Right + gap, right = (extraWidth > 0 ? extraBounds.Left : removeLeft) - gap;
        return new Rectangle(left, 0, Math.Max(0, right - left), Height);
    }

    internal void ClickPart(int part)
    {
        if (part == RemovePart)
            OnRemoveClicked?.Invoke(this);
        else if (part == PlayPart)
            OnPlayClicked?.Invoke(this);
        else
            OnSelected?.Invoke(this);
    }

    void PlaceKindBox()
    {
        if (isSound)
            return;
        kindBox.Font = Faces.Get(Face.SmallButton, this);
        var info = InfoBounds(out _);
        kindBox.SetBounds(info.X, S(5), Math.Min(S(140), info.Width), kindBox.Height);
    }
}
