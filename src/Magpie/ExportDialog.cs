using Magpie.Core;

namespace Magpie;

/// <summary>The dialog that exports the picked entries or the open one: which maps, at what size, in what format and into which folder, with the result under the fields. It stays open after an export.</summary>
sealed class ExportDialog : DialogCard
{
    // ====================
    // Constants
    // ====================
    static readonly int[] SizeSteps = [8192, 4096, 2048, 1024, 512, 256, 128, 64, 32];
    static readonly (ExportFormat Format, string Text)[] TextureFormats = [(ExportFormat.Source, "Same as the original"), (ExportFormat.Png, "PNG"), (ExportFormat.Jpg, "JPG")];
    static readonly (ExportFormat Format, string Text)[] AudioFormats = [(ExportFormat.Source, "Same as the original"), (ExportFormat.Wav, "WAV"), (ExportFormat.Ogg, "OGG")];

    // ====================
    // Fields
    // ====================
    internal readonly Dictionary<MapKind, CheckBox> kindBoxes = new();
    internal readonly Label mapsTitle = FormParts.SectionTitle("Maps");
    internal readonly Label sizeTitle = FormParts.SectionTitle("Size (longest side)");
    internal readonly DropDown sizeBox = new();
    internal readonly DropDown formatBox = new();
    internal readonly Label audioHint;
    internal readonly TextField folderField = new(Face.Body, 1, false, "");
    internal readonly Label resultLabel;
    internal readonly FlatButton exportButton = new("Export") { IsPrimary = true };
    // The longest side each size in the list stands for; 0 is full size
    internal int[] sizeChoices = [];
    readonly Settings settings;
    readonly Func<Library> requireLibrary;
    readonly FlowLayoutPanel kindsFlow = new() { AutoSize = true, WrapContents = true };
    readonly Label sizeHint;
    readonly Label folderHint;
    readonly Label formatTitle = FormParts.SectionTitle("Format");
    readonly Label folderTitle = FormParts.SectionTitle("Folder");
    readonly FlatButton browseButton = new("Browse…");
    readonly FlatButton openButton = new("Open folder");
    readonly TableLayoutPanel folderRow;
    List<string> entryIds = [];
    (ExportFormat Format, string Text)[] formats = TextureFormats;
    bool isAudio;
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
        Wrap(kindsFlow);
        sizeHint = CreateHint(Face.SmallButton, "Textures already this small keep their size. Smaller sizes are averaged down, keeping the shape.");
        audioHint = CreateHint(Face.SmallButton, "WAV and OGG exports above 48 kHz are halved to fit, and WAV is 16-bit. Files already in the chosen format and within those limits, and every file under \"Same as the original\", are copied as they are.");
        folderHint = CreateHint(Face.SmallButton, "");
        resultLabel = CreateHint(Face.Body, "");
        folderRow = FormParts.Row(DockStyle.Fill, 0, folderField, browseButton);
        SetButtons([openButton], [dismissButton, exportButton]);
        SetSections(mapsTitle, kindsFlow, sizeTitle, sizeBox, sizeHint, formatTitle, formatBox, audioHint, folderTitle, folderRow, folderHint, resultLabel);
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
        var kinds = isAudio ? [] : kindBoxes.Where(pair => pair.Value.Checked).Select(pair => pair.Key).ToList();
        var folder = folderField.Box.Text.Trim();
        if (ValidationMessage(kinds, folder) is { } message)
        {
            toast(message, true);
            return;
        }
        int maxSide = isAudio ? 0 : sizeChoices[sizeBox.SelectedIndex];
        var format = formats[formatBox.SelectedIndex].Format;
        // The button is about to be disabled, so the keyboard moves off it to the dialog
        Parent?.Focus();
        isExporting = true;
        exportButton.Enabled = false;
        resultLabel.Text = "Exporting…";
        try
        {
            if (isAudio)
                settings.ExportAudioFormat = format;
            else
            {
                settings.ExportSize = maxSide;
                settings.ExportFormat = format;
            }
            settings.ExportFolder = folder;
            settings.Save();
            var library = requireLibrary();
            var request = new ExportRequest(entryIds, kinds, maxSide, format, folder);
            int count = await Task.Run(() => Exporter.Export(library, request, ReportProgress));
            resultLabel.Text = $"Wrote {Names.Plural(count, "file")} to {folder}";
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
        mapsTitle.Visible = kindsFlow.Visible = sizeTitle.Visible = sizeBox.Visible = sizeHint.Visible = !isAudio;
        audioHint.Visible = isAudio;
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
        FormParts.ScaleSectionTitles(this, mapsTitle, sizeTitle, formatTitle, folderTitle);
        sizeBox.Font = formatBox.Font = Faces.Get(Face.Body, this);
        kindsFlow.Margin = new Padding(pad, 0, pad, gap);
        foreach (var field in new Control[] { sizeBox, formatBox, folderRow })
            field.Margin = new Padding(pad, 0, pad, tight);
        folderField.Margin = new Padding(0, 0, step, 0);
        foreach (var box in kindBoxes.Values)
            StyleKindBox(box);
    }

    // ====================
    // Internal Helpers
    // ====================
    // The text of the message that says why the request can't be made, or null when it can
    string? ValidationMessage(List<MapKind> kinds, string folder)
    {
        if (!isAudio && kinds.Count == 0)
            return "Pick at least one map.";
        if (folder.Length == 0)
            return "Pick a folder to export to.";
        return Path.IsPathFullyQualified(folder) ? null : @"Pick a full folder path for the export, such as D:\Exports.";
    }

    // The maps the entries have, all ticked, and the sizes below their largest side, starting at the one saved last
    void FillTextureOptions(List<Entry> entries)
    {
        // A disposed control leaves its parent
        foreach (var box in kindBoxes.Values)
            box.Dispose();
        kindBoxes.Clear();
        foreach (var kind in Enum.GetValues<MapKind>().Where(k => entries.Any(e => e.Files.Any(f => f.Kind == k))))
        {
            var box = FormParts.CheckBox(Names.Kind(kind));
            box.Checked = true;
            StyleKindBox(box);
            kindBoxes[kind] = box;
            kindsFlow.Controls.Add(box);
        }
        int largest = entries.SelectMany(e => e.Files).Select(f => Math.Max(f.Width, f.Height)).DefaultIfEmpty(0).Max();
        sizeChoices = [0, .. SizeSteps.Where(s => s < largest)];
        sizeBox.Items.Clear();
        sizeBox.Items.Add(entries.Count == 1 ? $"Full size ({largest} px)" : "Full size");
        sizeBox.Items.AddRange(sizeChoices.Skip(1).Select(s => $"{s} px").ToArray());
        sizeBox.SelectedIndex = Math.Max(0, Array.IndexOf(sizeChoices, settings.ExportSize));
    }

    void StyleKindBox(CheckBox box)
    {
        box.Font = Faces.Get(Face.Body, this);
        box.Margin = new Padding(0, 0, Palette.Scale(FieldPadding, this), Palette.Scale(4, this));
    }
}
