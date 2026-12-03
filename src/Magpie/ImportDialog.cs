using Magpie.Core;

namespace Magpie;

/// <summary>The dialog that brings files into the library: the picked or dropped files planned into groups that can be renamed, retagged and left out, the tags, notes and license shared by every group, and the Move choice. With a target entry it adds maps or files to that entry instead. It stays open while an import runs and keeps the files that did not land.</summary>
sealed class ImportDialog : DialogCard
{
    // ====================
    // Data Structures
    // ====================
    /// <summary>A panel that asks its row for exactly its minimum height, so changing that height grows or shrinks the row; it lays its section out again whenever its size changes, which an auto-sized panel does not always do for its docked section.</summary>
    sealed class SizedPanel : Panel
    {
        public override Size GetPreferredSize(Size proposedSize) => new(proposedSize.Width, MinimumSize.Height);

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            PerformLayout();
        }
    }

    // ====================
    // Constants
    // ====================
    // Pixels at 100% scale
    const int SharedWidth = 300;
    const int MinBodyHeight = 260;

    // ====================
    // Properties
    // ====================
    /// <summary>False while an import runs.</summary>
    public override bool CanClose => !isImporting;

    /// <summary>The entry the dialog adds to, or null when it adds new entries.</summary>
    internal Entry? Target { get; private set; }

    // ====================
    // Events
    // ====================
    /// <summary>An import added files to the library, all of them or those that landed before a failure.</summary>
    public event Action? OnLibraryChanged;

    // ====================
    // Fields
    // ====================
    internal readonly ImportList list = new();
    internal readonly MetadataFields metadata = new(2, "", 2);
    internal readonly Label skippedLabel = new() { AutoSize = true, UseMnemonic = false, ForeColor = Palette.Dim };
    internal readonly FlatButton mergeButton = new("Merge into one texture");
    internal readonly FlatButton dupsButton = new("");
    internal readonly CheckBox moveBox = FormParts.CheckBox("Move files into the library");
    internal readonly FlatButton okButton = new("") { IsPrimary = true };
    readonly Settings settings;
    readonly Func<Library?> getLibrary;
    readonly ToolTip tip = new();
    readonly Label licenseHint = new() { Text = "Files that came with a license file use it unless you fill these in.", AutoSize = true, UseMnemonic = false, ForeColor = Palette.Dim, Visible = false };
    readonly Label dropHint;
    readonly FlatButton pickFilesButton = new("Add files…");
    readonly FlatButton pickFolderButton = new("Add folder…");
    readonly FlowLayoutPanel toolsFlow = new() { AutoSize = true, WrapContents = true };
    // The height of this panel, which is its minimum height, is the one the list and the shared panel fill
    internal readonly Panel bodyHost = new SizedPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
    readonly TableLayoutPanel bodyRow = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
    readonly Panel sharedHost = new() { Dock = DockStyle.Fill, AutoScroll = true };
    readonly TableLayoutPanel sharedContent = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
    List<PendingGroup> groups = [];
    // Every file left out since the dialog opened
    List<string> skippedFiles = [];
    BrowseSide side;
    // Counts the times the dialog was opened or closed, so a plan that finishes for an earlier one is dropped
    int session;
    // Plans of this session still reading files; Add waits for them, so no file they hold is left behind
    int plansRunning;
    bool isImporting;

    // ====================
    // Constructor
    // ====================
    /// <param name="getLibrary">The open library, or null when none is open.</param>
    /// <param name="toast">Shows a message over the window; true makes it an error.</param>
    /// <param name="setStatus">Shows progress text in the status pill; empty text hides it.</param>
    public ImportDialog(Settings settings, Func<Library?> getLibrary, Action<string, bool> toast, Action<string> setStatus) : base(true, "Cancel", toast, setStatus)
    {
        this.settings = settings;
        this.getLibrary = getLibrary;
        dropHint = CreateHint(Face.Body, "Drop images, sounds or folders on the window to add them here.");
        Wrap(toolsFlow);
        toolsFlow.Controls.AddRange([pickFilesButton, pickFolderButton, mergeButton, dupsButton, skippedLabel]);
        sharedContent.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sharedContent.Controls.AddRange(metadata.Sections(metadata.SourceField, licenseHint));
        foreach (Control section in sharedContent.Controls)
            section.Dock = DockStyle.Fill;
        // The rule goes last so it docks first and keeps the full height
        sharedHost.Controls.AddRange([sharedContent, Palette.Rule(DockStyle.Left)]);
        FormParts.UseDarkScrollbar(sharedHost);
        bodyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bodyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));
        bodyRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        list.Dock = DockStyle.Fill;
        list.Margin = sharedHost.Margin = Padding.Empty;
        bodyRow.Controls.Add(list, 0, 0);
        bodyRow.Controls.Add(sharedHost, 1, 0);
        bodyHost.Controls.Add(bodyRow);
        tip.SetToolTip(mergeButton, "Make every file below one texture");
        tip.SetToolTip(dupsButton, "Leave out every file whose exact contents are already in the library or earlier in this list");
        tip.SetToolTip(moveBox, "Takes the files out of their current folders so the library holds the only copy. Files already in the library are always copied.");
        SetButtons([moveBox], [dismissButton, okButton]);
        SetSections(dropHint, toolsFlow, Palette.Rule(DockStyle.Fill), bodyHost);
        pickFilesButton.Click += HandlePickFilesClicked;
        pickFolderButton.Click += HandlePickFolderClicked;
        mergeButton.Click += HandleMergeClicked;
        dupsButton.Click += HandleDuplicatesClicked;
        moveBox.CheckedChanged += HandleMoveChanged;
        okButton.Click += HandleOkClicked;
        list.OnFileRemoved += HandleFileRemoved;
        list.OnContentResized += HandleListContentResized;
    }

    // ====================
    // Control Overrides
    // ====================
    // The window's height decides how tall the list may be, so a new size of the card fits it again
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        FitBody();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            tip.Dispose();
        base.Dispose(disposing);
    }

    // ====================
    // Event Handlers
    // ====================
    async void HandlePickFilesClicked(object? sender, EventArgs e)
    {
        if (FindForm() is { } form && Pickers.PickFiles(form) is { } paths)
            await AddPaths(paths);
    }

    async void HandlePickFolderClicked(object? sender, EventArgs e)
    {
        if (FindForm() is { } form && Pickers.PickFolder(form, "Add every image and sound in a folder and its subfolders", "") is { } folder)
            await AddPaths([folder]);
    }

    // Every group's files go into the first group
    void HandleMergeClicked(object? sender, EventArgs e) => ChangeGroups(() =>
    {
        foreach (var group in groups.Skip(1))
            groups[0].Append(group.Files, group.Tags);
        groups.RemoveRange(1, groups.Count - 1);
    });

    void HandleDuplicatesClicked(object? sender, EventArgs e) => ChangeGroups(() => RemoveFiles(f => f.Duplicate != null));

    void HandleListContentResized() => FitBody();

    // Copies of the file left out are kept as one: the first is no longer a duplicate and the rest become copies of it
    void HandleFileRemoved(ImportFile removed)
    {
        string? kept = null;
        foreach (var group in groups)
            for (int i = 0; i < group.Files.Count; i++)
            {
                var file = group.Files[i];
                if (file.DuplicateOf != removed.Path)
                    continue;
                group.Files[i] = file with { Duplicate = kept == null ? null : ImportPlanner.SameAs(kept), DuplicateOf = kept };
                kept ??= file.Path;
            }
        UpdateLabels();
    }

    void HandleMoveChanged(object? sender, EventArgs e) => UpdateLabels();

    async void HandleOkClicked(object? sender, EventArgs e)
    {
        var jobs = ReadJobs();
        bool move = moveBox.Checked;
        var targetId = Target?.Id;
        var landed = new List<LandedFile>();
        string? error = null;
        // The button is about to be disabled, so the keyboard moves off it to the dialog
        Parent?.Focus();
        SetImporting(true);
        try
        {
            settings.MoveOnImport = move;
            settings.Save();
            var library = getLibrary() ?? throw new InvalidOperationException("No library is open. Pick a library folder first.");
            await Task.Run(() => RunJobs(library));
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        SetImporting(false);
        setStatus("");
        // A retry renames its entry before adding to it, so the library can change with nothing landed
        if (landed.Count > 0 || jobs.Any(j => j.EntryId != null))
            OnLibraryChanged?.Invoke();
        if (error == null)
        {
            // Closing clears the groups, so the count is taken first
            var added = Target != null ? Names.Plural(landed.Count, FileNoun) : Names.Plural(groups.Count, Noun());
            RequestClose();
            toast($"Added {added}", false);
            return;
        }
        KeepUnlanded(landed);
        toast(error, true);
        if (groups.Count == 0)
            RequestClose();

        // Runs on a background thread
        void RunJobs(Library library)
        {
            if (targetId != null)
                library.AddFiles(targetId, jobs.SelectMany(j => j.Files).ToList(), move, landed, ReportProgress);
            else
                foreach (var (details, files, entryId) in jobs)
                {
                    if (entryId == null)
                    {
                        library.Add(details, files, move, landed, ReportProgress);
                        continue;
                    }
                    // A retry first gives the entry the first try made the group's edited details; Update renames its files to match
                    library.Update(entryId, details, new(), []);
                    library.MakeMissingThumbs(entryId);
                    library.AddFiles(entryId, files, move, landed, ReportProgress);
                }
        }
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>Starts an empty import, adding to the target entry when there is one; the side names what an empty dialog adds.</summary>
    public void Open(BrowseSide openSide, Entry? targetEntry)
    {
        session++;
        side = openSide;
        Target = targetEntry;
        groups = [];
        metadata.Show([], "", new LicenseInfo());
        skippedFiles = [];
        plansRunning = 0;
        moveBox.Checked = settings.MoveOnImport;
        var entries = getLibrary()?.All() ?? [];
        list.SetTagSuggestions(ChipEditor.TagsOf(entries));
        metadata.SetSuggestions(entries);
        list.Reset();
        sharedHost.Visible = Target == null;
        ShowGroups();
    }

    /// <summary>Plans the files and folders and adds what they hold to the open dialog; a plan that finishes after the dialog was closed or opened again is dropped.</summary>
    public async Task AddPaths(List<string> paths)
    {
        if (isImporting)
            return;
        int started = session;
        var skipped = new List<string>();
        var duplicates = getLibrary()?.NewDuplicateFinder() ?? new DuplicateFinder();
        var waiting = groups.SelectMany(g => g.Files).Select(f => f.Path).ToList();
        plansRunning++;
        UpdateLabels();
        List<ImportGroup>? plan = null;
        try
        {
            plan = await Task.Run(() =>
            {
                ImportPlanner.AddWaiting(duplicates, waiting);
                return ImportPlanner.Plan(paths, ImportPreviews.Folder, duplicates, text => BeginInvoke(() => ShowPlanProgress(started, text)), skipped);
            });
        }
        catch (Exception ex)
        {
            if (started == session)
                toast(ex.Message, true);
        }
        ShowPlanProgress(started, "");
        if (started != session)
            return;
        plansRunning--;
        if (plan != null)
            AddPlan(plan, skipped);
        else
            UpdateLabels();
    }

    /// <summary>Sets the padding, spacing and fonts for the current screen scale.</summary>
    public override void ApplyScale()
    {
        base.ApplyScale();
        int pad = Palette.Scale(FieldPadding, this), gap = Palette.Scale(8, this), tight = Palette.Scale(5, this), step = Palette.Scale(6, this);
        toolsFlow.Margin = new Padding(pad, 0, pad, gap);
        foreach (Control control in toolsFlow.Controls)
            control.Margin = new Padding(0, 0, step, step);
        skippedLabel.Font = Faces.Get(Face.SmallButton, this);
        skippedLabel.Margin = new Padding(step, Math.Max(0, (pickFilesButton.GetPreferredSize(Size.Empty).Height - skippedLabel.Font.Height) / 2), 0, step);
        metadata.ApplyScale(this, pad, tight);
        metadata.SourceField.Margin = new Padding(pad, 0, pad, tight);
        licenseHint.Font = Faces.Get(Face.SmallButton, this);
        licenseHint.Margin = new Padding(pad, 0, pad, tight);
        licenseHint.MaximumSize = new Size(Math.Max(0, Palette.Scale(SharedWidth, this) - pad * 2 - SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi)), 0);
        moveBox.Font = Faces.Get(Face.Body, this);
        bodyRow.ColumnStyles[1].Width = Target == null ? Palette.Scale(SharedWidth, this) : 0;
        FitBody();
    }

    /// <summary>Clears the dialog once the host has closed it, and drops a plan still being made along with its progress.</summary>
    public override void HandleClosed()
    {
        session++;
        setStatus("");
        groups = [];
        list.SetGroups(groups, false);
        list.FreeThumbnails();
    }

    // ====================
    // Testing Access
    // ====================
    internal IReadOnlyList<PendingGroup> Groups => groups;

    // ====================
    // Internal Helpers
    // ====================
    /// <summary>Adds the planned groups to the ones in the dialog: files already there are left out, and a group of the same name and kind joins the one that has it, with its tags merged.</summary>
    internal void AddPlan(List<ImportGroup> plan, List<string> skipped) => ChangeGroups(() =>
    {
        var known = groups.SelectMany(g => g.Files).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, PendingGroup>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
            byName.TryAdd(GroupKey(group.Name, group.IsSound), group);
        foreach (var planned in plan)
        {
            var files = planned.Files.Where(f => !known.Contains(f.Path)).ToList();
            if (files.Count == 0)
                continue;
            var key = GroupKey(planned.Name, planned.Shelf.IsSound());
            if (byName.TryGetValue(key, out var same))
            {
                same.Append(files, planned.SuggestedTags);
                continue;
            }
            var created = new PendingGroup(planned.Name, planned.Shelf, planned.License, [.. planned.SuggestedTags], files);
            groups.Add(created);
            byName[key] = created;
        }
        // A file fixed and added again is listed now, so it no longer counts as left out
        var listed = groups.SelectMany(g => g.Files).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        skippedFiles = [.. skippedFiles.Union(skipped, StringComparer.OrdinalIgnoreCase).Where(f => !listed.Contains(f))];
    });

    static string GroupKey(string name, bool isSound) => (isSound ? "sound:" : "texture:") + name;

    // What the import reads, copied from the groups and the shared fields while they are still being edited, before it moves off this thread
    List<(EntryDetails Details, List<AddedFile> Files, string? EntryId)> ReadJobs()
    {
        list.HideEditor();
        metadata.TagEditor.CommitText();
        var (sharedTagList, notes, sharedLicense) = metadata.Read();
        return groups.Select(g => (new EntryDetails(g.Name, [.. g.Tags, .. sharedTagList], notes, sharedLicense.IsFilled() ? sharedLicense : g.License, g.Shelf),
            g.Files.Select(f => f.ToAddedFile()).ToList(), g.EntryId)).ToList();
    }

    // Landed files leave the list; a group that landed only some keeps the id of the entry it made, so the retry adds the rest to it
    void KeepUnlanded(List<LandedFile> landed)
    {
        var landedIn = landed.ToDictionary(l => l.Source, l => l.EntryId, StringComparer.OrdinalIgnoreCase);
        ChangeGroups(() =>
        {
            foreach (var group in groups)
                group.EntryId ??= group.Files.Select(f => landedIn.GetValueOrDefault(f.Path)).FirstOrDefault(id => id != null);
            RemoveFiles(f => landedIn.ContainsKey(f.Path));
        });
    }

    // Commits what the list is editing before the groups change, so the edit lands on them as they were, then shows the result
    void ChangeGroups(Action change)
    {
        list.HideEditor();
        change();
        ShowGroups();
    }

    // Takes out the files that match and the groups left with none
    void RemoveFiles(Predicate<ImportFile> matches)
    {
        foreach (var group in groups)
            group.Files.RemoveAll(matches);
        groups.RemoveAll(g => g.Files.Count == 0);
    }

    // The list lays itself out again, and the words and buttons follow what it holds
    void ShowGroups()
    {
        list.SetGroups(groups, Target != null);
        UpdateLabels();
    }

    // The tools row, the list, the shared panel and Move are out of reach while an import runs, so nothing changes under it
    void SetImporting(bool importing)
    {
        isImporting = importing;
        toolsFlow.Enabled = bodyHost.Enabled = moveBox.Enabled = dismissButton.Enabled = !importing;
        UpdateLabels();
    }

    string FileNoun => Names.PartWord(Target?.Shelf ?? Shelf.Textures);

    // What the dialog adds: textures, sounds or both, or what the side holds when nothing is in the list
    string Noun()
    {
        bool hasSounds = groups.Any(g => g.IsSound), hasTextures = groups.Any(g => !g.IsSound);
        return hasSounds && hasTextures ? "item" : groups.Count > 0 ? Names.EntryWord(hasSounds) : Names.EntryWord(side);
    }

    void UpdateLabels()
    {
        string noun = Noun();
        titleLabel.Text = Target != null ? $"Add {FileNoun}s to {Target.Name}" : $"Add {noun}s";
        metadata.TagsTitle.Text = $"Tags for every {noun}".ToUpperInvariant();
        licenseHint.Visible = groups.Any(g => g.License.IsFilled());
        mergeButton.Visible = Target == null && groups.Count >= 2 && !groups.Any(g => g.IsSound);
        int fileCount = groups.Sum(g => g.Files.Count), duplicateCount = groups.Sum(g => g.Files.Count(f => f.Duplicate != null));
        dupsButton.Visible = duplicateCount > 0;
        dupsButton.Text = $"Leave out {Names.Plural(duplicateCount, "duplicate")}";
        var (verb, busy) = moveBox.Checked ? ("Move", "Moving") : ("Add", "Adding");
        okButton.Text = isImporting ? $"{busy}…" : Target != null ? $"{verb} {Names.Plural(fileCount, FileNoun)}" : $"{verb} {Names.Plural(groups.Count, noun)}";
        okButton.Enabled = fileCount > 0 && !isImporting && plansRunning == 0;
        skippedLabel.Text = skippedFiles.Count > 0 ? $"Left out {Names.Plural(skippedFiles.Count, "file")} that can't be read as images or sounds (hover for the list)" : "";
        tip.SetToolTip(skippedLabel, string.Join('\n', skippedFiles));
    }

    // The list and the shared panel are as tall as the groups need, or as the window allows with the rest of the card around them
    void FitBody()
    {
        if (Parent is not DialogHost host || FindForm() is not { WindowState: not FormWindowState.Minimized })
            return;
        int shared = Target == null ? sharedContent.GetPreferredSize(new Size(Palette.Scale(SharedWidth, this), 0)).Height : 0;
        int minimum = Palette.Scale(MinBodyHeight, this);
        int chrome = PreferredHeight() - bodyHost.MinimumSize.Height;
        int allowed = Math.Max(minimum, host.MaxCardHeight - Palette.Scale(10, this) - chrome);
        bodyHost.MinimumSize = new Size(0, Math.Min(Math.Max(minimum, Math.Max(list.ContentHeight, shared)), allowed));
    }

    // Progress or the end of a plan reaches the status pill only while the dialog is still in the session the plan started in
    void ShowPlanProgress(int plannedSession, string text)
    {
        if (plannedSession == session)
            setStatus(text);
    }
}
