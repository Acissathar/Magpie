using Magpie.Core;

namespace Magpie;

/// <summary>The overlay that shows one library entry large: the image stage with the strip of textures under it and the side panel beside them. Left and Right, or a click in the strip, move through the entries it was opened with; a sound has no stage, so its panel sits over the dimmed window.</summary>
sealed class Viewer : Overlay
{
    // ====================
    // Constants
    // ====================
    const int PanelWidth = 380;
    static readonly Color Veil = Color.FromArgb(199, 8, 12, 18);
    const string TextureKeys = "← → texture · ↑ ↓ map · F fit · Z 100% · T tiled · Esc close";
    const string SoundKeys = "← → sound · ↑ ↓ file · Space play · Esc close";

    // ====================
    // Properties
    // ====================
    public bool IsOpen => Current != null;
    /// <summary>The entry shown, or null while closed.</summary>
    public Entry? Current { get; private set; }
    /// <summary>The position in the entry's file list of the file the stage shows.</summary>
    public int FileIndex { get; private set; }
    public ViewerPanel Panel => panel;

    // ====================
    // Events
    // ====================
    /// <summary>The viewer closed; the entry is the one it was showing.</summary>
    public event Action<Entry>? OnClosed;
    /// <summary>Space was pressed on a sound; the index is the file shown.</summary>
    public event Action<int>? OnPlayKeyPressed;

    // ====================
    // Fields
    // ====================
    readonly ImageStage stage = new() { Dock = DockStyle.Fill };
    readonly TextureStrip strip = new() { Dock = DockStyle.Bottom };
    readonly ViewerPanel panel;
    Library? library;
    // The file the view shows, or null for none; a save keeps a file's object through a rename or kind change, so a different one at the same position means it was removed
    EntryFile? shownFile;
    List<Entry> entries = [];
    int position;
    bool isSound;

    // ====================
    // Constructor
    // ====================
    /// <param name="toast">Shows a message over the window; true makes it an error.</param>
    /// <param name="confirm">The card that asks before a file or an entry is removed.</param>
    public Viewer(Action<string, bool> toast, Settings settings, ConfirmCard confirm) : base(Veil)
    {
        panel = new ViewerPanel(stage, toast, settings, confirm) { Dock = DockStyle.Right };
        // The panel is last so it docks first and keeps the full height
        Controls.Add(stage);
        Controls.Add(strip);
        Controls.Add(panel);
        stage.MouseDown += HandleSurfaceMouseDown;
        strip.MouseDown += HandleSurfaceMouseDown;
        strip.OnEntryClicked += HandleStripEntryClicked;
        panel.OnCloseClicked += HandlePanelCloseClicked;
        panel.OnFileClicked += HandlePanelFileClicked;
        panel.OnEntryChanged += HandleEntryChanged;
    }

    // ====================
    // Control Overrides
    // ====================
    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        panel.Width = Palette.Scale(PanelWidth, this);
    }

    // ====================
    // Event Handlers
    // ====================
    // The stage and the strip can't hold the keyboard, so a click on one takes it here, away from a text box that had it
    void HandleSurfaceMouseDown(object? sender, MouseEventArgs e) => Focus();

    void HandleStripEntryClicked(int target) => GoTo(target);

    void HandlePanelCloseClicked() => Close();

    void HandlePanelFileClicked(int index) => SelectFile(index);

    // A save can remove the file shown, so the view moves to the file now at its position; otherwise it can rename files, change their kind or add some, and the stage follows the one it shows
    void HandleEntryChanged(Entry changed)
    {
        // A kind change, removal or addition can change the entry's cover, and the cover's thumbnail can be made after the save, when the viewer may show another entry
        strip.ForgetFailedThumbnails();
        strip.Invalidate();
        if (changed != Current || library == null)
            return;
        var file = FileIndex < changed.Files.Count ? changed.Files[FileIndex] : null;
        if (file != shownFile)
            ShowFile(Math.Min(FileIndex, changed.Files.Count - 1));
        else if (!isSound && file != null)
            stage.Retarget(library.FilePath(changed.Id, file.File), ImageCodec.SpaceOf(file.Kind));
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>Opens the entry from the list at its cover file; Left and Right then step through the list.</summary>
    public void Open(Library openLibrary, List<Entry> list, Entry entry)
    {
        position = list.IndexOf(entry);
        if (position < 0)
            return;
        library = openLibrary;
        entries = list;
        strip.SetEntries(openLibrary, list);
        if (Parent != null)
            Bounds = Parent.ClientRectangle;
        if (entry.Shelf.IsSound())
            TakeBackdrop();
        else
            DropBackdrop();
        Visible = true;
        ShowEntry(openLibrary, entry, entry.CoverIndex());
        Focus();
    }

    /// <summary>Frees the stage's image and the thumbnails of the strip and the panel, for a minimized window.</summary>
    public void FreeImages()
    {
        stage.FreeImage();
        strip.FreeThumbnails();
        panel.FreeThumbnails();
    }

    /// <summary>Loads the stage's image again after <see cref="FreeImages"/>.</summary>
    public void RestoreImages() => stage.RestoreImage();

    /// <summary>Shows the open entry's files again after the library added files to it.</summary>
    public void Reload()
    {
        if (Current is not { } entry)
            return;
        panel.SyncRows();
        HandleEntryChanged(entry);
    }

    public override void Close()
    {
        if (Current is not { } closed)
            return;
        panel.Release();
        Current = null;
        Visible = false;
        DropBackdrop();
        stage.Clear("");
        strip.FreeThumbnails();
        OnClosed?.Invoke(closed);
    }

    /// <summary>Acts on a key the form got while the viewer is open; false when the key is not the viewer's. Esc closes it and Tab stays inside it; the other keys are left alone while a text box or list has the keyboard.</summary>
    public bool HandleKey(Keys keyData, Control? focused, bool isTyping)
    {
        if (HandleCommonKey(keyData, focused))
            return true;
        var key = keyData & Keys.KeyCode;
        if (isTyping || (keyData & (Keys.Control | Keys.Alt)) != 0)
            return false;
        else if (key == Keys.Right)
            Step(1);
        else if (key == Keys.Left)
            Step(-1);
        else if (key == Keys.Down)
            SelectFile(FileIndex + 1);
        else if (key == Keys.Up)
            SelectFile(FileIndex - 1);
        else if (isSound && key == Keys.Space)
            OnPlayKeyPressed?.Invoke(FileIndex);
        else if (isSound)
            return false;
        else if (key == Keys.F)
            stage.Fit();
        else if (key == Keys.Z)
            stage.Actual();
        else if (key == Keys.T)
            stage.ToggleTiled();
        else if ((keyData & Keys.Shift) == 0 && MapNumber(key) is var number and >= 0)
            SelectFile(number);
        else
            return false;
        return true;
    }

    // ====================
    // Testing Access
    // ====================
    internal ImageStage Stage => stage;

    internal TextureStrip Strip => strip;

    // ====================
    // Internal Helpers
    // ====================
    internal string PositionText => $"{position + 1} of {entries.Count}";

    // The number a map key stands for, from 0, or -1 for any other key; the number pad counts like the digit row
    static int MapNumber(Keys key) => key switch
    {
        >= Keys.D1 and <= Keys.D9 => key - Keys.D1,
        >= Keys.NumPad1 and <= Keys.NumPad9 => key - Keys.NumPad1,
        _ => -1,
    };

    void Step(int direction) => GoTo((position + direction + entries.Count) % entries.Count);

    // Opens the same kind of map on the entry at the position in the list, so one kind can be compared across textures
    void GoTo(int target)
    {
        if (Current == null || library == null || target == position)
            return;
        panel.SaveNow();
        MapKind? kind = FileIndex < Current.Files.Count ? Current.Files[FileIndex].Kind : null;
        position = target;
        var entry = entries[position];
        int same = kind is { } wanted ? entry.IndexOfKind(wanted) : -1;
        ShowEntry(library, entry, same >= 0 ? same : entry.CoverIndex());
    }

    void ShowEntry(Library openLibrary, Entry entry, int fileIndex)
    {
        Current = entry;
        isSound = entry.Shelf.IsSound();
        panel.Width = Palette.Scale(PanelWidth, this);
        stage.Visible = !isSound;
        strip.Visible = !isSound;
        strip.ApplyScale();
        strip.SetCurrent(position);
        panel.SetEntry(openLibrary, entry, isSound ? SoundKeys : TextureKeys, PositionText);
        ShowFile(fileIndex);
    }

    // Moves to another file of the entry, staying on the first or last at the ends; the file the stage already shows is not loaded again
    void SelectFile(int index)
    {
        if (Current is not { } entry)
            return;
        int clamped = Math.Clamp(index, 0, Math.Max(0, entry.Files.Count - 1));
        if (clamped != FileIndex)
            ShowFile(clamped);
    }

    void ShowFile(int index)
    {
        if (Current is not { } entry || library == null)
            return;
        FileIndex = Math.Max(0, index);
        shownFile = FileIndex < entry.Files.Count ? entry.Files[FileIndex] : null;
        panel.SetFileIndex(FileIndex);
        if (isSound)
            return;
        if (entry.Files.Count == 0)
        {
            stage.Clear("This texture has no maps.");
            return;
        }
        var file = entry.Files[FileIndex];
        stage.ShowMap(library.FilePath(entry.Id, file.File), ImageCodec.SpaceOf(file.Kind));
    }
}
