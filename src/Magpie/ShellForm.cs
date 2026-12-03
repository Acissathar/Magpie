using Magpie.Core;

namespace Magpie;

/// <summary>The app window drawn in WinForms: opens the library and holds the top bar, the sidebar, the card grid with its selection bar, the viewer, the dialogs, toasts and the status pill.</summary>
sealed class ShellForm : Form
{
    // ====================
    // Data Structures
    // ====================
    /// <summary>A panel that can hold the keyboard focus, so the form has somewhere to put it that does nothing.</summary>
    sealed class FocusablePanel : Panel
    {
        public FocusablePanel()
        {
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
        }
    }

    // ====================
    // Fields
    // ====================
    internal readonly BrowseModel model;
    internal readonly CardGrid grid;
    internal readonly Viewer viewer;
    internal readonly SelectionBar selectionBar;
    internal readonly DialogHost dialogs = new();
    internal readonly ConfirmCard confirm;
    internal readonly ExportDialog exporter;
    internal readonly ImportDialog importer;
    internal Library? library;
    readonly Settings settings;
    readonly TopBar topBar;
    readonly Sidebar sidebar;
    readonly FocusablePanel gridHost = new() { Dock = DockStyle.Fill, BackColor = Palette.Bg };
    readonly OverlayLabel toast = OverlayLabel.CreateToast();
    readonly OverlayLabel status = OverlayLabel.CreateStatus();
    readonly DropOverlay dropOverlay = new();
    readonly SoundPlayer player;
    readonly Control[] floatingControls;
    string libraryFolder;
    // The file playing, by entry and position in its file list so a rename keeps it; the grid and the panel each keep a copy to paint from
    string? playingId;
    int playingIndex = -1;

    // ====================
    // Constructor
    // ====================
    /// <param name="libraryOverride">A library folder to open instead of the saved one, or null.</param>
    public ShellForm(Settings settings, string? libraryOverride)
    {
        this.settings = settings;
        libraryFolder = libraryOverride ?? settings.LibraryFolder;
        Text = "Magpie";
        Icon = WindowSetup.Logo;
        Font = WindowSetup.WindowFont;
        BackColor = Palette.Bg;
        ForeColor = Palette.Text;
        KeyPreview = true;
        // Files dropped anywhere on the window reach the form, since no control under it takes drops
        AllowDrop = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        Width = 1500;
        Height = 950;
        StartPosition = FormStartPosition.CenterScreen;
        WindowSetup.Restore(this, settings);

        model = new BrowseModel(settings);
        topBar = new TopBar(model);
        sidebar = new Sidebar(model);
        grid = new CardGrid(model) { Dock = DockStyle.Fill };
        confirm = new ConfirmCard(dialogs);
        viewer = new Viewer(toast.Show, settings, confirm);
        selectionBar = new SelectionBar(model);
        exporter = new ExportDialog(settings, RequireLibrary, toast.Show, status.SetText);
        importer = new ImportDialog(settings, () => library, toast.Show, status.SetText);
        player = new SoundPlayer(this, settings);
        gridHost.Controls.Add(grid);
        // Front to back: the controls that are not docked, then the docked ones, the fill control first so docking gives it what the others leave
        floatingControls = [toast, status, dropOverlay, dialogs, viewer, selectionBar];
        Controls.AddRange(floatingControls);
        Controls.Add(gridHost);
        Controls.Add(sidebar);
        Controls.Add(topBar);

        sidebar.OnOpenClicked += HandleOpenLibrary;
        sidebar.OnChangeClicked += HandleChangeLibrary;
        sidebar.OnTagRenameSubmitted += HandleTagRenamed;
        grid.OnEntryOpened += HandleEntryOpened;
        grid.OnAddClicked += HandleAddClicked;
        topBar.OnAddClicked += HandleAddClicked;
        importer.OnLibraryChanged += HandleLibraryImported;
        viewer.Panel.OnAddFilesClicked += HandleAddClicked;
        viewer.OnClosed += HandleViewerClosed;
        viewer.Panel.OnEntryChanged += HandleEntryChanged;
        viewer.Panel.OnDeleted += HandleEntryDeleted;
        viewer.Panel.OnRemoveConfirmed += HandleRemoveConfirmed;
        viewer.Panel.OnPlayClicked += HandleFilePlayRequested;
        viewer.Panel.OnExportClicked += HandleExportClicked;
        selectionBar.OnExportClicked += HandleExportClicked;
        viewer.OnPlayKeyPressed += HandleFilePlayRequested;
        grid.OnPlayClicked += HandleCardPlayClicked;
        player.OnEnded += HandlePlaybackEnded;
        player.OnFailed += HandlePlayFailed;
        settings.OnSaveFailed += HandleSettingsSaveFailed;
        Load += HandleLoad;
        Shown += HandleShown;
        KeyPress += HandleKeyPress;
        FormClosing += HandleFormClosing;
        Resize += HandleResize;
        DragEnter += HandleDragEnter;
        DragLeave += HandleDragLeave;
        DragDrop += HandleDragDrop;
    }

    // ====================
    // Form Overrides
    // ====================
    // While a dialog is open it takes Esc and Tab and the viewer gets no key; otherwise an open viewer takes every key first, so none reaches the controls under it
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        (dialogs.IsOpen ? dialogs.HandleCommonKey(keyData, ActiveControl) : viewer.IsOpen && viewer.HandleKey(keyData, ActiveControl, IsTyping)) || base.ProcessCmdKey(ref msg, keyData);

    // ====================
    // Event Handlers
    // ====================
    // A control that is not shown yet gets its window when it first shows, among the others, and that moves it in Controls; creating the windows in that order keeps the order they were added in
    void HandleLoad(object? sender, EventArgs e)
    {
        foreach (var floating in floatingControls)
            _ = floating.Handle;
        ImportPreviews.Reset();
        OpenLibrary();
    }

    // Nothing is left focused, so Space or Enter can't press a button nobody chose; Activate takes focus back from the app a slow start's popup handed it to
    void HandleShown(object? sender, EventArgs e)
    {
        Activate();
        ActiveControl = gridHost;
    }

    // A minimized window frees its thumbnails and the viewer's image and strip; the visible thumbnails and the image load again when it is restored
    void HandleResize(object? sender, EventArgs e)
    {
        if (WindowState != FormWindowState.Minimized)
        {
            viewer.RestoreImages();
            return;
        }
        grid.FreeThumbnails();
        viewer.FreeImages();
        importer.list.FreeThumbnails();
    }

    // Files that can land show the overlay; the effect is always set, since a new drag starts with the last one's
    void HandleDragEnter(object? sender, DragEventArgs e)
    {
        e.Effect = AcceptsDrop(e) ? DragDropEffects.Copy : DragDropEffects.None;
        if (e.Effect == DragDropEffects.Copy)
            dropOverlay.Open(DropTarget is { } target ? $"Drop to add {Names.PartWord(target.Shelf)}s to {target.Name}" : "Drop images, sounds or folders to add them");
    }

    void HandleDragLeave(object? sender, EventArgs e) => dropOverlay.Close();

    // The dropped files go into the open importer, or into one opened for them
    async void HandleDragDrop(object? sender, DragEventArgs e)
    {
        dropOverlay.Close();
        if (!AcceptsDrop(e) || e.Data?.GetData(DataFormats.FileDrop) is not string[] paths)
            return;
        if (!dialogs.IsShowing(importer))
        {
            viewer.Panel.SaveNow();
            OpenImporter(viewer.Current);
        }
        await importer.AddPaths([.. paths]);
    }

    // Files go into the entry the open viewer shows, or into a new one
    void HandleAddClicked() => OpenImporter(viewer.Current);

    // The library took files in: the grid and the sidebar read it again, and an open viewer lists the files its entry gained
    void HandleLibraryImported()
    {
        ReloadEntries();
        viewer.Reload();
    }

    void HandleEntryOpened(Entry entry) => viewer.Open(RequireLibrary(), model.Shown, entry);

    void HandleViewerClosed(Entry entry) => grid.FocusEntry(entry);

    // The open viewer exports its entry; otherwise the picked cards go
    void HandleExportClicked() => OpenExporter(viewer.Current is { } entry ? [entry.Id] : model.Filter.Picks.ToList());

    // The library changed the entry in place; the grid, the filters and the sidebar counts take it again
    void HandleEntryChanged(Entry entry) => ReloadEntries();

    void HandleEntryDeleted(Entry entry)
    {
        ReloadEntries();
        viewer.Close();
        toast.Show($"Deleted {entry.Name}", false);
    }

    // A music card that is playing stops; any other press plays the entry's next take
    void HandleCardPlayClicked(Entry entry)
    {
        if (entry.Shelf == Shelf.Music && playingId == entry.Id)
            StopPlayback();
        else if (grid.NextTakeOf(entry) is >= 0 and var next)
            PlayFile(entry, next);
    }

    // Plays the file at the position in the open entry, or stops it when it is the one playing
    void HandleFilePlayRequested(int index)
    {
        if (viewer.Current is not { } entry || index >= entry.Files.Count)
            return;
        if (playingId == entry.Id && playingIndex == index)
            StopPlayback();
        else
            PlayFile(entry, index);
    }

    // Removing a file renumbers the takes and deleting the entry moves its folder, so the entry's sound stops first
    void HandleRemoveConfirmed(Entry entry)
    {
        if (entry.Id == playingId)
            StopPlayback();
    }

    void HandleSettingsSaveFailed(string message) => toast.Show($"Your settings could not be saved: {message}", true);

    void HandlePlaybackEnded() => StopPlayback();

    void HandlePlayFailed()
    {
        toast.Show("This sound could not be played.", true);
        StopPlayback();
    }

    // An import stops only between files, so the window stays open until it ends unless Windows is shutting down
    void HandleFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!importer.CanClose && e.CloseReason != CloseReason.WindowsShutDown)
        {
            e.Cancel = true;
            toast.Show("Wait for the import to finish before closing Magpie.", true);
            return;
        }
        player.Dispose();
        viewer.Panel.SaveNow();
        WindowSetup.Capture(this, settings);
        settings.SaveBeforeClose();
    }

    // "/" jumps to the search box unless a text box or list already has the keyboard
    void HandleKeyPress(object? sender, KeyPressEventArgs e)
    {
        if (e.KeyChar != '/' || dialogs.IsOpen || viewer.IsOpen || IsTyping)
            return;
        e.Handled = true;
        topBar.FocusSearch();
    }

    void HandleOpenLibrary() => FormParts.TryOrToast(toast.Show, () => FileExplorer.OpenFolder(libraryFolder));

    void HandleChangeLibrary()
    {
        if (Pickers.PickFolder(this, "Library folder (an empty folder starts a new library)", libraryFolder) is not { } picked)
            return;
        settings.LibraryFolder = libraryFolder = picked;
        settings.Save();
        OpenLibrary();
    }

    // The viewer covers the sidebar, so no viewer is open with edits waiting; a tag the library already has on either side asks first, since its entries merge
    void HandleTagRenamed(string from, string to)
    {
        var owner = RequireLibrary();
        bool isMerge = owner.All().Any(e => e.Tags.Contains(to));
        if (isMerge)
            confirm.Ask($"A tag named \"{to}\" already exists. Merge \"{from}\" into it?", "Merge", Rename);
        else
            Rename();

        void Rename()
        {
            try
            {
                int changed = owner.RenameTag(from, to);
                model.RenameFilterTag(from, to);
                toast.Show($"{(isMerge ? "Merged" : "Renamed")} \"{from}\" {(isMerge ? "into" : "to")} \"{to}\" on {Names.Entries(changed)}", false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The entries written before the failure keep the new name, so the count is of those still on the old one
                toast.Show($"Not renamed on {Names.Entries(owner.All().Count(e => e.Tags.Contains(from)))}: {ex.Message}", true);
            }
            ReloadEntries();
        }
    }

    // ====================
    // Internal Helpers
    // ====================
    bool IsTyping => ActiveControl is TextBoxBase or ComboBox;

    // Files land with no dialog open or in an importer that is not busy, and never while a modal window holds this one
    bool AcceptsDrop(DragEventArgs e) => e.Data?.GetDataPresent(DataFormats.FileDrop) == true && CanFocus && (!dialogs.IsOpen || dialogs.IsShowing(importer) && importer.CanClose);

    // The entry a drop would add to: the open importer's, else the viewer's, else none
    Entry? DropTarget => dialogs.IsShowing(importer) ? importer.Target : viewer.Current;

    void ReloadEntries() => model.SetEntries(RequireLibrary().All());

    void OpenLibrary()
    {
        viewer.Close();
        var libraryProblems = new List<string>();
        library = OpeningPopup.Open(this, libraryFolder, libraryProblems);
        sidebar.SetLibraryPath(libraryFolder);
        grid.SetLibrary(library);
        grid.SetProblems(libraryProblems);
        model.SetEntries(library?.All() ?? []);
        // Another library can have an entry of the same name, so its sound would light up the wrong card
        StopPlayback();
    }

    void OpenExporter(List<string> ids)
    {
        exporter.Open(ids);
        dialogs.Show(exporter);
    }

    // Opens the import dialog empty, adding to the entry when there is one
    void OpenImporter(Entry? target)
    {
        importer.Open(model.Side, target);
        dialogs.Show(importer);
    }

    void PlayFile(Entry entry, int index)
    {
        playingId = entry.Id;
        playingIndex = index;
        grid.NextTakes[entry.Id] = (index + 1) % entry.Files.Count;
        player.Play(RequireLibrary().FilePath(entry.Id, entry.Files[index].File));
        ShowPlaying();
    }

    // Also the end of a sound that played through
    void StopPlayback()
    {
        player.Stop();
        playingId = null;
        playingIndex = -1;
        ShowPlaying();
    }

    void ShowPlaying()
    {
        grid.SetPlaying(playingId);
        viewer.Panel.SetPlaying(playingId, playingIndex);
    }

    Library RequireLibrary() => library ?? throw new InvalidOperationException("No library is open. Pick a library folder first.");
}
