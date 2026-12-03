using Magpie.Core;

namespace Magpie;

/// <summary>The viewer's side panel: the entry's name, Close, the view pills and save state across the top, a scrolling body with the file list, the actions and the tag, note and license fields, and the key hints with the position in the list across the bottom. Edits save themselves shortly after typing stops.</summary>
sealed class ViewerPanel : Panel
{
    // ====================
    // Constants
    // ====================
    const int SaveDelayMilliseconds = 600;
    const string NoMapsText = "No maps left. Add maps or delete the texture.";
    const string NoFilesText = "No files left. Add files or delete the sound.";

    // ====================
    // Events
    // ====================
    public event Action? OnCloseClicked;
    /// <summary>A row was clicked; the index is its position in the entry's file list.</summary>
    public event Action<int>? OnFileClicked;
    /// <summary>A sound row's play button was clicked, after its row was shown.</summary>
    public event Action<int>? OnPlayClicked;
    /// <summary>The library changed the entry in place: a save landed, possibly with files removed, or failed after the entry was already changed.</summary>
    public event Action<Entry>? OnEntryChanged;
    /// <summary>The entry's folder went to the Recycle Bin.</summary>
    public event Action<Entry>? OnDeleted;
    /// <summary>A file's removal or the entry's deletion was confirmed and is about to happen, so anything holding the entry's files open can let go.</summary>
    public event Action<Entry>? OnRemoveConfirmed;
    public event Action? OnAddFilesClicked;
    public event Action? OnExportClicked;

    // ====================
    // Fields
    // ====================
    internal readonly TextField nameField = new(Face.Brand, 1, true, "");
    internal readonly PillStrip viewPills = new();
    internal readonly Label saveLabel = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleRight, UseMnemonic = false, ForeColor = Palette.Dim };
    internal readonly List<FileRow> rows = new();
    internal readonly DropDown shelfBox = new() { IsPickOnly = true };
    internal readonly MetadataFields metadata = new(4, "What it is, where it fits, anything worth finding it by", 3);
    internal readonly FlatButton deleteButton = new("") { IsDanger = true };
    internal readonly Panel body = new() { Dock = DockStyle.Fill, AutoScroll = true };
    readonly ImageStage stage;
    readonly Action<string, bool> toast;
    readonly Settings settings;
    readonly ConfirmCard confirm;
    readonly ToolTip tip = new();
    readonly ThumbCache thumbs;
    readonly System.Windows.Forms.Timer saveTimer = new() { Interval = SaveDelayMilliseconds };
    readonly FlatButton closeButton = new("Close");
    readonly Label keysLabel = new() { AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, ForeColor = Palette.Dim };
    readonly Label positionLabel = new() { AutoSize = true, UseMnemonic = false, ForeColor = Palette.Dim };
    readonly Label emptyLabel = new() { AutoSize = true, UseMnemonic = false, ForeColor = Palette.Dim };
    readonly Label shelfTitle = FormParts.SectionTitle("Shelf");
    readonly List<string> removed = new();
    readonly FlowLayoutPanel actions = new() { AutoSize = true };
    readonly FlatButton addButton = new("");
    readonly FlatButton revealButton = new("Show in folder");
    readonly FlatButton copyButton = new("Copy path");
    readonly FlatButton exportButton = new("Export…") { IsPrimary = true };
    readonly FlatButton openLicenseButton = new("Open");
    readonly TableLayoutPanel header;
    readonly TableLayoutPanel viewRow;
    readonly TableLayoutPanel footer;
    readonly TableLayoutPanel rowList = new() { AutoSize = true, ColumnCount = 1 };
    readonly TableLayoutPanel licenseRow;
    internal readonly TableLayoutPanel playbackRow;
    internal readonly CheckBox loopBox = FormParts.CheckBox("Loop");
    readonly Label volumeLabel = new() { Text = "Volume", AutoSize = true, UseMnemonic = false, ForeColor = Palette.Text };
    internal readonly TrackBar volumeSlider = new() { TickStyle = TickStyle.None, AutoSize = false, Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, BackColor = Palette.Panel };
    readonly Label volumeRead = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleRight, UseMnemonic = false, ForeColor = Palette.Dim };
    Library? library;
    Entry? entry;
    // The sound being played, if any, which the rows of the entry shown light up for
    string? playingId;
    int playingIndex = -1;
    bool isSound;
    // Set while the fields are filled from an entry, so filling them is not an edit
    bool isFilling;
    bool isDirty;
    int selectedIndex;

    // ====================
    // Constructor
    // ====================
    /// <param name="confirm">The card that asks before a file or an entry is removed.</param>
    public ViewerPanel(ImageStage stage, Action<string, bool> toast, Settings settings, ConfirmCard confirm)
    {
        this.stage = stage;
        this.toast = toast;
        this.settings = settings;
        this.confirm = confirm;
        BackColor = Palette.Panel;
        thumbs = new ThumbCache(this);
        header = FormParts.Row(DockStyle.Top, 0, nameField, closeButton);
        viewRow = FormParts.Row(DockStyle.Top, 1, viewPills, saveLabel);
        footer = FormParts.Row(DockStyle.Bottom, 0, keysLabel, positionLabel);
        licenseRow = FormParts.Row(DockStyle.Fill, 0, metadata.SourceField, openLicenseButton);
        playbackRow = FormParts.Row(DockStyle.Fill, 2, loopBox, volumeLabel, volumeSlider, volumeRead);
        loopBox.Checked = settings.LoopSounds;
        volumeSlider.Value = Math.Clamp(settings.Volume, volumeSlider.Minimum, volumeSlider.Maximum);
        volumeRead.Text = $"{volumeSlider.Value}%";
        header.TabIndex = 0;
        body.TabIndex = 1;
        rowList.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actions.Controls.AddRange([addButton, revealButton, copyButton, exportButton]);
        var content = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.Controls.AddRange([rowList, playbackRow, Palette.Rule(DockStyle.Fill), shelfTitle, shelfBox, actions, .. metadata.Sections(licenseRow), deleteButton]);
        foreach (Control section in content.Controls)
            section.Dock = DockStyle.Fill;
        deleteButton.Anchor = AnchorStyles.Right;
        body.Controls.Add(content);
        // The body takes the space left, so it goes first; the rest dock from the last added inward
        Controls.AddRange([body, Palette.Rule(DockStyle.Bottom), footer, Palette.Rule(DockStyle.Top), viewRow, Palette.Rule(DockStyle.Top), header, Palette.Rule(DockStyle.Left)]);
        shelfBox.Items.AddRange(Names.SoundShelves.Select(Names.ShelfName).ToArray());
        tip.SetToolTip(closeButton, "Close (Esc)");
        tip.SetToolTip(shelfBox, "Whether this is music or a sound effect");
        tip.SetToolTip(openLicenseButton, "Open the source page in your browser");
        tip.SetToolTip(loopBox, "Start the sound again each time it ends");
        tip.SetToolTip(volumeLabel, "Volume for every sound played here");
        tip.SetToolTip(volumeSlider, "Volume for every sound played here");
        ApplyScale();

        closeButton.Click += HandleCloseClicked;
        viewPills.OnPillClicked += HandleViewPillClicked;
        addButton.Click += HandleAddClicked;
        revealButton.Click += HandleRevealClicked;
        copyButton.Click += HandleCopyClicked;
        exportButton.Click += HandleExportClicked;
        openLicenseButton.Click += HandleOpenLicenseClicked;
        deleteButton.Click += HandleDeleteClicked;
        shelfBox.SelectionChangeCommitted += HandleShelfCommitted;
        loopBox.CheckedChanged += HandleLoopChanged;
        volumeSlider.ValueChanged += HandleVolumeChanged;
        volumeSlider.MouseUp += HandleVolumeReleased;
        volumeSlider.MouseWheel += HandleVolumeWheel;
        metadata.TagEditor.OnChanged += HandleTagsChanged;
        foreach (var box in new[] { nameField.Box, metadata.NotesField.Box, metadata.NameField.Box, metadata.SourceField.Box, metadata.TermsField.Box })
        {
            box.TextChanged += HandleFieldChanged;
            box.LostFocus += HandleFieldLostFocus;
        }
        // A click on the panel's own surface takes the keyboard from a text box, which saves its edit and gives the arrow keys back to the viewer
        foreach (var surface in new Control[] { this, body, content, header, viewRow, footer, playbackRow })
            surface.MouseDown += HandleSurfaceMouseDown;
        FormParts.UseDarkScrollbar(body);
        saveTimer.Tick += HandleSaveTimerTick;
        thumbs.OnLoaded += HandleThumbLoaded;
        stage.OnViewChanged += HandleViewChanged;
        HandleViewChanged();
    }

    // ====================
    // Control Overrides
    // ====================
    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        ApplyScale();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            stage.OnViewChanged -= HandleViewChanged;
            tip.Dispose();
            thumbs.Dispose();
            saveTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    // ====================
    // Event Handlers
    // ====================
    void HandleCloseClicked(object? sender, EventArgs e) => OnCloseClicked?.Invoke();

    void HandleViewPillClicked(int index)
    {
        if (index == 0)
            stage.Fit();
        else if (index == 1)
            stage.Actual();
        else
            stage.ToggleTiled();
    }

    // The pills of the active views are lit; Fit and Tiled can be lit together
    void HandleViewChanged()
    {
        Pill[] modes = [new("Fit", "", stage.Mode == ImageStage.ViewMode.Fit), new("100%", "", stage.Mode == ImageStage.ViewMode.Actual), new("Tiled", "", stage.IsTiled)];
        if (!modes.SequenceEqual(viewPills.pills))
            viewPills.SetPills("View", modes);
    }

    void HandleAddClicked(object? sender, EventArgs e)
    {
        Save(false);
        OnAddFilesClicked?.Invoke();
    }

    void HandleRevealClicked(object? sender, EventArgs e)
    {
        if (entry is not { } shown || library == null)
            return;
        var folder = library.FolderOf(shown.Id);
        FormParts.TryOrToast(toast, () =>
        {
            if (selectedIndex >= 0 && selectedIndex < shown.Files.Count)
                FileExplorer.Select(library.FilePath(shown.Id, shown.Files[selectedIndex].File));
            else
                FileExplorer.OpenFolder(folder);
        });
    }

    void HandleCopyClicked(object? sender, EventArgs e)
    {
        if (entry == null || library == null || selectedIndex < 0 || selectedIndex >= entry.Files.Count)
            return;
        var path = library.FilePath(entry.Id, entry.Files[selectedIndex].File);
        if (FormParts.TryOrToast(toast, () => Clipboard.SetText(path)))
            toast("Copied " + path, false);
    }

    void HandleExportClicked(object? sender, EventArgs e)
    {
        Save(false);
        OnExportClicked?.Invoke();
    }

    void HandleOpenLicenseClicked(object? sender, EventArgs e)
    {
        var source = metadata.SourceField.Box.Text.Trim();
        if (source.Length > 0)
            FormParts.TryOrToast(toast, () => FileExplorer.OpenUrl(source));
    }

    void HandleDeleteClicked(object? sender, EventArgs e)
    {
        if (entry is not { } doomed || library is not { } owner)
            return;
        confirm.Ask($"Delete \"{doomed.Name}\"? Its folder goes to the Recycle Bin.", "OK", () =>
        {
            OnRemoveConfirmed?.Invoke(doomed);
            if (!FormParts.TryOrToast(toast, () => owner.Delete(doomed.Id)))
                return;
            isDirty = false;
            saveTimer.Stop();
            OnDeleted?.Invoke(doomed);
        });
    }

    void HandleShelfCommitted(object? sender, EventArgs e)
    {
        QueueSave();
        // The list lets go of the keyboard, so Space and the arrow keys keep driving the panel
        Parent?.Focus();
    }

    void HandleLoopChanged(object? sender, EventArgs e)
    {
        settings.LoopSounds = loopBox.Checked;
        settings.Save();
        Parent?.Focus();
    }

    // A drag is saved once the slider is let go, not on every tick; a key changes it in one step
    void HandleVolumeChanged(object? sender, EventArgs e)
    {
        settings.Volume = volumeSlider.Value;
        volumeRead.Text = $"{volumeSlider.Value}%";
        if (MouseButtons == MouseButtons.None)
            settings.Save();
    }

    void HandleVolumeReleased(object? sender, MouseEventArgs e)
    {
        settings.Save();
        Parent?.Focus();
    }

    // The slider hands the wheel to the scrolling body, so scrolling the panel past it never changes the volume
    void HandleVolumeWheel(object? sender, MouseEventArgs e)
    {
        ((HandledMouseEventArgs)e).Handled = true;
        FormParts.ForwardWheel(body, e.Delta << 16, 0);
    }

    void HandleTagsChanged() => QueueSave();

    void HandleFieldChanged(object? sender, EventArgs e) => QueueSave();

    void HandleFieldLostFocus(object? sender, EventArgs e)
    {
        if (isDirty)
            Save(false);
    }

    void HandleSurfaceMouseDown(object? sender, MouseEventArgs e) => Parent?.Focus();

    void HandleSaveTimerTick(object? sender, EventArgs e) => Write(false);

    void HandleThumbLoaded()
    {
        foreach (var row in rows)
            row.Invalidate();
    }

    void HandleRowSelected(FileRow row) => OnFileClicked?.Invoke(rows.IndexOf(row));

    void HandleRowPlayClicked(FileRow row)
    {
        OnFileClicked?.Invoke(rows.IndexOf(row));
        OnPlayClicked?.Invoke(rows.IndexOf(row));
    }

    void HandleRowKindChanged(FileRow row)
    {
        Save(true);
        // The list lets go of the keyboard, so the arrow keys step maps instead of changing the kind again
        Parent?.Focus();
    }

    void HandleRowRemoveClicked(FileRow row)
    {
        if (entry is not { } shown)
            return;
        var what = isSound ? $"{row.takeTitle}, {row.File.File}" : $"the {Names.Kind(row.Kind).ToLowerInvariant()} map {row.File.File}";
        var fileName = row.File.File;
        confirm.Ask($"Remove {what}? The file goes to the Recycle Bin.", "OK", () =>
        {
            OnRemoveConfirmed?.Invoke(shown);
            removed.Add(fileName);
            Save(true);
        });
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>Shows the entry's fields and files, which belong to the library; the caller has saved the entry shown before.</summary>
    public void SetEntry(Library openLibrary, Entry shown, string keys, string position)
    {
        library = openLibrary;
        entry = shown;
        // A thumbnail can be missing when Magpie closed while it was being made
        _ = MakeMissingThumbs(openLibrary, shown);
        isSound = shown.Shelf.IsSound();
        keysLabel.Text = keys;
        positionLabel.Text = position;
        isFilling = true;
        nameField.Box.Text = shown.Name;
        metadata.Show(shown.Tags, shown.Notes, shown.License);
        if (isSound)
            shelfBox.SetChoice(Array.IndexOf(Names.SoundShelves, shown.Shelf));
        isFilling = false;
        isDirty = false;
        saveTimer.Stop();
        removed.Clear();
        saveLabel.Text = "";
        string entryWord = Names.EntryWord(isSound), partWord = Names.PartWord(shown.Shelf);
        tip.SetToolTip(nameField.Box, isSound ? "Sound name" : "Texture name");
        addButton.Text = $"Add {partWord}s…";
        tip.SetToolTip(addButton, $"Add more {partWord}s to this {entryWord} (or drop them on the window)");
        deleteButton.Text = $"Delete {entryWord}";
        tip.SetToolTip(deleteButton, $"Send this {entryWord}'s folder to the Recycle Bin");
        viewPills.Visible = !isSound;
        shelfTitle.Visible = shelfBox.Visible = playbackRow.Visible = isSound;
        RefreshSuggestions();
        SyncRows();
    }

    /// <summary>Marks the row at the position as the file shown, and scrolls it into view.</summary>
    public void SetFileIndex(int index)
    {
        selectedIndex = index;
        for (int i = 0; i < rows.Count; i++)
            rows[i].IsShown = i == index;
        if (index >= 0 && index < rows.Count)
            body.ScrollControlIntoView(rows[index]);
    }

    /// <summary>Marks the file playing, or none with a null id, so its row shows a stop square on its play button.</summary>
    public void SetPlaying(string? entryId, int fileIndex)
    {
        playingId = entryId;
        playingIndex = fileIndex;
        for (int i = 0; i < rows.Count; i++)
            rows[i].IsPlaying = IsPlayingRow(i);
    }

    /// <summary>Saves any edit still waiting, as before the viewer moves to another entry or closes.</summary>
    public void SaveNow() => Save(false);

    /// <summary>Saves any edit still waiting, lets go of the entry and frees the rows' thumbnails.</summary>
    public void Release()
    {
        Save(false);
        entry = null;
        FreeThumbnails();
    }

    /// <summary>Disposes the rows' loaded thumbnails; the shown rows load them again on the next paint.</summary>
    public void FreeThumbnails() => thumbs.Clear();

    internal int LoadedThumbnails => thumbs.Count;

    // ====================
    // Saving
    // ====================
    void QueueSave()
    {
        if (isFilling || entry == null)
            return;
        isDirty = true;
        saveLabel.Text = "Editing…";
        saveTimer.Stop();
        saveTimer.Start();
    }

    // Saves when an edit is waiting or isForced, taking the text typed in the tag box as tags first
    void Save(bool isForced)
    {
        metadata.TagEditor.CommitText();
        Write(isForced);
    }

    // Saves the chips and fields as they are, leaving text still being typed in the tag box alone; the fields are read at once, so a failed save leaves them as typed
    void Write(bool isForced)
    {
        if (entry is not { } saved || library is not { } owner)
            return;
        saveTimer.Stop();
        if (!isDirty && !isForced)
            return;
        isDirty = false;
        var (tags, notes, license) = metadata.Read();
        var details = new EntryDetails(nameField.Box.Text, tags, notes, license, isSound ? Names.SoundShelves[shelfBox.PickedIndex] : saved.Shelf);
        var maps = rows.ToDictionary(r => r.File.File, r => r.Kind);
        var gone = removed.ToList();
        removed.Clear();
        bool isSaved = FormParts.TryOrToast((message, isError) => toast("Not saved: " + message, isError), () => owner.Update(saved.Id, details, maps, gone));
        saveLabel.Text = isSaved ? "Saved" : "Not saved";
        // A failed update has already written the entry's details, so the entry changed in place either way; the next blur, step or close tries again
        isDirty = !isSaved;
        SyncRows();
        OnEntryChanged?.Invoke(saved);
        if (isSaved)
            _ = MakeMissingThumbs(owner, saved);
    }

    // A kind change can leave a map without a thumbnail, and a large map takes a moment to decode, so it is made off the UI thread and shown when done
    async Task MakeMissingThumbs(Library owner, Entry saved)
    {
        if (!await Task.Run(() => owner.MakeMissingThumbs(saved.Id)) || IsDisposed)
            return;
        thumbs.ForgetFailed();
        HandleThumbLoaded();
        OnEntryChanged?.Invoke(saved);
    }

    // ====================
    // File List
    // ====================
    // The rows follow the entry's files: rows are added or dropped at the end and each one shows its file again, since a save can rename files and drop some
    public void SyncRows()
    {
        if (entry is not { } shown || library == null)
            return;
        rowList.SuspendLayout();
        thumbs.BeginFrame();
        // Rows of the other kind of entry can't show these files
        int keep = rows.Count > 0 && rows[0].isSound != isSound ? 0 : Math.Min(rows.Count, shown.Files.Count);
        for (int i = rows.Count - 1; i >= keep; i--)
        {
            rowList.Controls.Remove(rows[i]);
            rows[i].Dispose();
            rows.RemoveAt(i);
        }
        for (int i = 0; i < shown.Files.Count; i++)
        {
            if (i >= rows.Count)
                AddRow();
            rows[i].SetFile(shown.Files[i], i, isSound ? "" : ThumbCache.KeyOf(library, shown.Id, shown.Files[i]));
            rows[i].IsShown = i == selectedIndex;
            rows[i].IsPlaying = IsPlayingRow(i);
        }
        emptyLabel.Text = isSound ? NoFilesText : NoMapsText;
        if (rows.Count == 0)
            rowList.Controls.Add(emptyLabel);
        else
            rowList.Controls.Remove(emptyLabel);
        rowList.ResumeLayout(true);
    }

    bool IsPlayingRow(int index) => entry?.Id == playingId && index == playingIndex;

    void AddRow()
    {
        var row = new FileRow(thumbs, isSound) { Dock = DockStyle.Fill, Margin = Padding.Empty };
        row.OnSelected += HandleRowSelected;
        row.OnPlayClicked += HandleRowPlayClicked;
        row.OnRemoveClicked += HandleRowRemoveClicked;
        row.OnKindChanged += HandleRowKindChanged;
        rowList.Controls.Add(row);
        rows.Add(row);
    }

    // The tags and license names already in the library, offered as the user types
    void RefreshSuggestions()
    {
        if (library == null)
            return;
        metadata.SetSuggestions(library.All());
    }

    // ====================
    // Layout
    // ====================
    // The padding, spacing and fonts that follow the screen scale
    void ApplyScale()
    {
        int pad = Palette.Scale(14, this), gap = Palette.Scale(8, this), tight = Palette.Scale(5, this), step = Palette.Scale(6, this);
        header.Padding = new Padding(pad, Palette.Scale(10, this), pad, Palette.Scale(10, this));
        viewRow.Padding = footer.Padding = new Padding(pad, gap, pad, gap);
        nameField.Margin = new Padding(0, 0, gap, 0);
        var titleFont = Faces.Get(Face.SmallButton, this);
        var bodyFont = Faces.Get(Face.Body, this);
        saveLabel.Font = shelfBox.Font = titleFont;
        keysLabel.Font = positionLabel.Font = Faces.Get(Face.Small, this);
        saveLabel.Height = bodyFont.Height;
        keysLabel.Height = keysLabel.Font.Height;
        FormParts.ScaleSectionTitles(this, shelfTitle);
        metadata.ApplyScale(this, pad, gap);
        shelfBox.Margin = new Padding(pad, 0, pad, gap);
        licenseRow.Margin = new Padding(pad, 0, pad, tight);
        metadata.SourceField.Margin = new Padding(0, 0, step, 0);
        loopBox.Font = volumeLabel.Font = volumeRead.Font = bodyFont;
        playbackRow.Margin = new Padding(pad, step, pad, gap);
        loopBox.Margin = new Padding(0, 0, pad, 0);
        volumeLabel.Margin = new Padding(0, 0, tight, 0);
        volumeSlider.Height = Palette.Scale(28, this);
        volumeRead.Margin = new Padding(tight, 0, 0, 0);
        volumeRead.Size = new Size(Palette.TextSize("100%", bodyFont).Width + tight, bodyFont.Height);
        actions.Margin = new Padding(pad, gap, pad, gap - step);
        foreach (Control button in actions.Controls)
            button.Margin = new Padding(0, 0, step, step);
        deleteButton.Margin = new Padding(pad, gap, pad, pad);
        rowList.Margin = new Padding(0, step, 0, step);
        emptyLabel.Font = bodyFont;
        emptyLabel.Margin = new Padding(pad, 0, pad, 0);
        emptyLabel.Padding = new Padding(0, gap, 0, gap);
        body.AutoScrollMargin = new Size(0, gap);
    }
}
