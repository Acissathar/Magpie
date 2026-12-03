using Magpie.Core;

namespace Magpie;

/// <summary>The dialog that exports the picked entries or the open one: which maps (or which takes of a single sound), at what size, in what format, at what loudness for sounds and into which folder, with the result under the fields. It stays open after an export.</summary>
sealed class ExportDialog : DialogCard
{
    // ====================
    // Constants
    // ====================
    const int CappedNamesShown = 5;
    static readonly int[] SizeSteps = [8192, 4096, 2048, 1024, 512, 256, 128, 64, 32];
    static readonly (ExportFormat Format, string Text)[] TextureFormats = [(ExportFormat.Source, "Same as the original"), (ExportFormat.Png, "PNG"), (ExportFormat.Jpg, "JPG")];
    static readonly (ExportFormat Format, string Text)[] AudioFormats = [(ExportFormat.Source, "Same as the original"), (ExportFormat.Wav, "WAV"), (ExportFormat.Ogg, "OGG")];
    static readonly (int? Lufs, string Text)[] LoudnessChoices = [(null, "As recorded"), (-14, "-14 LUFS"), (-16, "-16 LUFS"), (-18, "-18 LUFS"), (-20, "-20 LUFS"), (-23, "-23 LUFS")];

    // ====================
    // Fields
    // ====================
    internal readonly Dictionary<MapKind, CheckBox> kindBoxes = new();
    // One box per take, in take order, when the export is a single sound with more than one
    internal readonly List<CheckBox> takeBoxes = [];
    // MAPS or TAKES, over the boxes
    internal readonly Label picksTitle = FormParts.SectionTitle("Maps");
    internal readonly Label sizeTitle = FormParts.SectionTitle("Size (longest side)");
    internal readonly DropDown sizeBox = new();
    internal readonly DropDown formatBox = new();
    internal readonly Label audioHint;
    internal readonly DropDown sfxLoudnessBox = new();
    internal readonly DropDown musicLoudnessBox = new();
    internal readonly TextField folderField = new(Face.Body, 1, false, "");
    internal readonly Label resultLabel;
    internal readonly FlatButton exportButton = new("Export") { IsPrimary = true };
    // The longest side each size in the list stands for; 0 is full size
    internal int[] sizeChoices = [];
    readonly Settings settings;
    readonly Func<Library> requireLibrary;
    readonly FlowLayoutPanel picksFlow = new() { AutoSize = true, WrapContents = true };
    readonly Label sizeHint;
    readonly Label folderHint;
    readonly Label formatTitle = FormParts.SectionTitle("Format");
    readonly Label sfxLoudnessTitle = FormParts.SectionTitle("SFX loudness");
    readonly Label musicLoudnessTitle = FormParts.SectionTitle("Music loudness");
    readonly Label loudnessHint;
    readonly Label folderTitle = FormParts.SectionTitle("Folder");
    readonly FlatButton browseButton = new("Browse…");
    readonly FlatButton openButton = new("Open folder");
    readonly TableLayoutPanel folderRow;
    List<string> entryIds = [];
    (ExportFormat Format, string Text)[] formats = TextureFormats;
    bool isAudio;
    // Whether the export holds sound effects, music or both, each with its own loudness
    bool hasSfx;
    bool hasMusic;
    bool isExporting;

    // ====================
    // Constructor
    // ====================
    /// <param name="requireLibrary">The open library; throws when none is open.</param>
    /// <param name="toast">Shows a message over the window; true makes it an error.</param>
    /// <param name="setStatus">Shows progress text in the status pill; empty text hides it.</param>
    public ExportDialog(Settings settings, Func<Library> requireLibrary, Action<string, bool> toast, Action<string> setStatus) : base(false, "Close", toast, setStatus)
    {
        this.settings = settings;
        this.requireLibrary = requireLibrary;
        Wrap(picksFlow);
        sizeHint = CreateHint(Face.SmallButton, "Textures already this small keep their size. Smaller sizes are averaged down, keeping the shape.");
        audioHint = CreateHint(Face.SmallButton, "WAV and OGG exports above 48 kHz are halved to fit, and WAV is 16-bit. Files already in the chosen format and within those limits, and every file under \"Same as the original\", are copied as they are unless the loudness is changed.");
        loudnessHint = CreateHint(Face.SmallButton, "Each take is turned up or down to the loudness for its kind on its own. A take that would clip stops 1 dB below full scale and is listed after the export. MP3s kept as the original become WAV.");
        foreach (var box in new[] { sfxLoudnessBox, musicLoudnessBox })
            box.Items.AddRange(LoudnessChoices.Select(c => c.Text).ToArray());
        folderHint = CreateHint(Face.SmallButton, "");
        resultLabel = CreateHint(Face.Body, "");
        folderRow = FormParts.Row(DockStyle.Fill, 0, folderField, browseButton);
        SetButtons([openButton], [dismissButton, exportButton]);
        SetSections(picksTitle, picksFlow, sizeTitle, sizeBox, sizeHint, formatTitle, formatBox, audioHint, sfxLoudnessTitle, sfxLoudnessBox, musicLoudnessTitle, musicLoudnessBox, loudnessHint, folderTitle, folderRow, folderHint, resultLabel);
        openButton.Click += HandleOpenClicked;
        browseButton.Click += HandleBrowseClicked;
        exportButton.Click += HandleExportClicked;
    }

    // ====================
    // Event Handlers
    // ====================
    void HandleOpenClicked(object? sender, EventArgs e)
    {
        var folder = folderField.Box.Text.Trim();
        if (folder.Length > 0)
            FormParts.TryOrToast(toast, () => FileExplorer.OpenFolder(folder));
    }

    void HandleBrowseClicked(object? sender, EventArgs e)
    {
        if (FindForm() is not { } form || Pickers.PickFolder(form, "Export to", settings.ExportFolder) is not { } folder)
            return;
        settings.ExportFolder = folderField.Box.Text = folder;
        settings.Save();
    }

    async void HandleExportClicked(object? sender, EventArgs e)
    {
        var kinds = kindBoxes.Where(pair => pair.Value.Checked).Select(pair => pair.Key).ToList();
        var takes = Enumerable.Range(0, takeBoxes.Count).Where(i => takeBoxes[i].Checked).ToList();
        var folder = folderField.Box.Text.Trim();
        if (ValidationMessage(kinds, takes, folder) is { } message)
        {
            toast(message, true);
            return;
        }
        int maxSide = isAudio ? 0 : sizeChoices[sizeBox.SelectedIndex];
        var format = formats[formatBox.SelectedIndex].Format;
        int? sfxLufs = hasSfx ? LoudnessChoices[sfxLoudnessBox.SelectedIndex].Lufs : null;
        int? musicLufs = hasMusic ? LoudnessChoices[musicLoudnessBox.SelectedIndex].Lufs : null;
        var targets = new Dictionary<Shelf, double>();
        if (sfxLufs is { } sfx)
            targets[Shelf.Sfx] = sfx;
        if (musicLufs is { } music)
            targets[Shelf.Music] = music;
        // The button is about to be disabled, so the keyboard moves off it to the dialog
        Parent?.Focus();
        isExporting = true;
        exportButton.Enabled = false;
        resultLabel.Text = "Exporting…";
        try
        {
            if (isAudio)
            {
                settings.ExportAudioFormat = format;
                if (hasSfx)
                    settings.ExportSfxLoudness = sfxLufs;
                if (hasMusic)
                    settings.ExportMusicLoudness = musicLufs;
            }
            else
            {
                settings.ExportSize = maxSide;
                settings.ExportFormat = format;
            }
            settings.ExportFolder = folder;
            settings.Save();
            var library = requireLibrary();
            var request = new ExportRequest(entryIds, kinds, takes, maxSide, format, targets, folder);
            var result = await Task.Run(() => Exporter.Export(library, request, ReportProgress));
            resultLabel.Text = $"Wrote {Names.Plural(result.Count, "file")} to {folder}" + CappedText(result.Capped);
        }
        catch (Exception ex)
        {
            resultLabel.Text = "";
            toast(ex.Message, true);
        }
        isExporting = false;
        exportButton.Enabled = true;
        setStatus("");
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>Fills the dialog for exporting the entries; it is audio when every one is a sound. An export still running keeps its button disabled and its result line.</summary>
    public void Open(List<string> ids)
    {
        entryIds = ids;
        var library = requireLibrary();
        var entries = ids.Select(library.Get).ToList();
        isAudio = entries.Count > 0 && entries.All(e => e.Shelf.IsSound());
        var word = Names.EntryWord(isAudio);
        titleLabel.Text = entries.Count == 1 ? $"Export {entries[0].Name}" : $"Export {Names.Plural(entries.Count, word)}";
        // A disposed control leaves its parent
        foreach (var box in kindBoxes.Values.Concat(takeBoxes))
            box.Dispose();
        kindBoxes.Clear();
        takeBoxes.Clear();
        if (isAudio && entries.Count == 1 && entries[0].Files.Count > 1)
            FillTakes(entries[0]);
        picksTitle.Text = isAudio ? "TAKES" : "MAPS";
        picksTitle.Visible = picksFlow.Visible = !isAudio || takeBoxes.Count > 0;
        sizeTitle.Visible = sizeBox.Visible = sizeHint.Visible = !isAudio;
        hasSfx = isAudio && entries.Any(e => e.Shelf == Shelf.Sfx);
        hasMusic = isAudio && entries.Any(e => e.Shelf == Shelf.Music);
        audioHint.Visible = loudnessHint.Visible = isAudio;
        sfxLoudnessTitle.Visible = sfxLoudnessBox.Visible = hasSfx;
        musicLoudnessTitle.Visible = musicLoudnessBox.Visible = hasMusic;
        sfxLoudnessBox.SelectedIndex = LoudnessIndex(settings.ExportSfxLoudness);
        musicLoudnessBox.SelectedIndex = LoudnessIndex(settings.ExportMusicLoudness);
        folderHint.Text = $"Each {word} gets its own subfolder. Files with the same names are replaced.";
        formats = isAudio ? AudioFormats : TextureFormats;
        formatBox.Items.Clear();
        formatBox.Items.AddRange(formats.Select(f => f.Text).ToArray());
        var savedFormat = isAudio ? settings.ExportAudioFormat : settings.ExportFormat;
        formatBox.SelectedIndex = Math.Max(0, Array.FindIndex(formats, f => f.Format == savedFormat));
        if (!isAudio)
            FillTextureOptions(entries);
        folderField.Box.Text = settings.ExportFolder;
        if (isExporting)
            return;
        resultLabel.Text = "";
        exportButton.Enabled = true;
    }

    /// <summary>Sets the padding, spacing and fonts for the current screen scale.</summary>
    public override void ApplyScale()
    {
        base.ApplyScale();
        int pad = Palette.Scale(FieldPadding, this), gap = Palette.Scale(8, this), tight = Palette.Scale(5, this), step = Palette.Scale(6, this);
        FormParts.ScaleSectionTitles(this, picksTitle, sizeTitle, formatTitle, sfxLoudnessTitle, musicLoudnessTitle, folderTitle);
        sizeBox.Font = formatBox.Font = sfxLoudnessBox.Font = musicLoudnessBox.Font = Faces.Get(Face.Body, this);
        picksFlow.Margin = new Padding(pad, 0, pad, gap);
        foreach (var field in new Control[] { sizeBox, formatBox, sfxLoudnessBox, musicLoudnessBox, folderRow })
            field.Margin = new Padding(pad, 0, pad, tight);
        folderField.Margin = new Padding(0, 0, step, 0);
        foreach (var box in kindBoxes.Values.Concat(takeBoxes))
            StylePickBox(box);
    }

    // ====================
    // Internal Helpers
    // ====================
    // The text of the message that says why the request can't be made, or null when it can
    string? ValidationMessage(List<MapKind> kinds, List<int> takes, string folder)
    {
        if (!isAudio && kinds.Count == 0)
            return "Pick at least one map.";
        if (takeBoxes.Count > 0 && takes.Count == 0)
            return "Pick at least one take.";
        if (folder.Length == 0)
            return "Pick a folder to export to.";
        return Path.IsPathFullyQualified(folder) ? null : @"Pick a full folder path for the export, such as D:\Exports.";
    }

    // The sentence after the result naming the takes that ended below their target, up to a few, or empty when none did
    static string CappedText(List<CappedSound> capped)
    {
        if (capped.Count == 0)
            return "";
        var named = capped.Take(CappedNamesShown).Select(c => $"{c.Name} ({c.Lufs:F1} LUFS)");
        var more = capped.Count > CappedNamesShown ? $" and {capped.Count - CappedNamesShown} more" : "";
        return $". {Names.Plural(capped.Count, "take")} ended below their target to avoid clipping: {string.Join(", ", named)}{more}.";
    }

    // The place of the saved loudness in the list, or As recorded when it isn't one of the levels
    static int LoudnessIndex(int? lufs) => Math.Max(0, Array.FindIndex(LoudnessChoices, c => c.Lufs == lufs));

    // The maps the entries have, all ticked, and the sizes below their largest side, starting at the one saved last
    void FillTextureOptions(List<Entry> entries)
    {
        foreach (var kind in Enum.GetValues<MapKind>().Where(k => entries.Any(e => e.Files.Any(f => f.Kind == k))))
            kindBoxes[kind] = AddPickBox(Names.Kind(kind));
        int largest = entries.SelectMany(e => e.Files).Select(f => Math.Max(f.Width, f.Height)).DefaultIfEmpty(0).Max();
        sizeChoices = [0, .. SizeSteps.Where(s => s < largest)];
        sizeBox.Items.Clear();
        sizeBox.Items.Add(entries.Count == 1 ? $"Full size ({largest} px)" : "Full size");
        sizeBox.Items.AddRange(sizeChoices.Skip(1).Select(s => $"{s} px").ToArray());
        sizeBox.SelectedIndex = Math.Max(0, Array.IndexOf(sizeChoices, settings.ExportSize));
    }

    // The sound's takes by the names the sound panel gives them, all ticked
    void FillTakes(Entry sound)
    {
        for (int i = 0; i < sound.Files.Count; i++)
            takeBoxes.Add(AddPickBox(Names.TakeTitle(sound.Files[i].Label, i)));
    }

    // A ticked box at the end of the maps or takes
    CheckBox AddPickBox(string text)
    {
        var box = FormParts.CheckBox(text);
        box.Checked = true;
        StylePickBox(box);
        picksFlow.Controls.Add(box);
        return box;
    }

    void StylePickBox(CheckBox box)
    {
        box.Font = Faces.Get(Face.Body, this);
        box.Margin = new Padding(0, 0, Palette.Scale(FieldPadding, this), Palette.Scale(4, this));
    }
}
