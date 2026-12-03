using Magpie.Core;

namespace Magpie;

/// <summary>The tags, notes and license fields the viewer panel and the import dialog share, each with its section title: the tag editor, the notes, and the license's name, which suggests the names already in the library, the page it came from, and its text. The owner places them and sets the source page's margin.</summary>
sealed class MetadataFields
{
    // ====================
    // Constants
    // ====================
    static readonly string[] SeedLicenses = ["CC0", "CC BY 4.0"];

    // ====================
    // Properties
    // ====================
    public Label TagsTitle { get; } = FormParts.SectionTitle("Tags");
    public ChipEditor TagEditor { get; } = new();
    public TextField NotesField { get; }
    public TextField NameField { get; } = new(Face.Body, 1, false, "License, such as CC0");
    public TextField SourceField { get; } = new(Face.Body, 1, false, "Source page (https://…)");
    public TextField TermsField { get; }

    // ====================
    // Fields
    // ====================
    readonly Label notesTitle = FormParts.SectionTitle("Notes");
    readonly Label licenseTitle = FormParts.SectionTitle("License");

    // ====================
    // Constructor
    // ====================
    /// <param name="notesLines">How many lines tall the notes field is.</param>
    /// <param name="notesPlaceholder">The text the empty notes field shows.</param>
    /// <param name="termsLines">How many lines tall the license text field is.</param>
    public MetadataFields(int notesLines, string notesPlaceholder, int termsLines)
    {
        NotesField = new TextField(Face.Body, notesLines, false, notesPlaceholder);
        TermsField = new TextField(Face.Body, termsLines, false, "License or attribution text");
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>The controls in order from the tags title to the license text; the source page goes in the caller's row, and the controls after the license title go before the name.</summary>
    public Control[] Sections(Control sourceRow, params Control[] afterLicenseTitle) =>
        [TagsTitle, TagEditor, notesTitle, NotesField, licenseTitle, .. afterLicenseTitle, NameField, sourceRow, TermsField];

    /// <summary>Offers the tags and the license names the entries have as the user types; the license names also include CC0 and CC BY 4.0.</summary>
    public void SetSuggestions(IEnumerable<Entry> entries)
    {
        TagEditor.SetSuggestions(ChipEditor.TagsOf(entries));
        FormParts.SetSuggestions(NameField.Box, SeedLicenses.Concat(entries.Select(e => e.License.Name).Where(n => n.Length > 0)).Distinct().Order());
    }

    /// <summary>Fills the fields.</summary>
    public void Show(IEnumerable<string> tags, string notes, LicenseInfo license)
    {
        TagEditor.SetTags(tags);
        NotesField.Box.Text = notes;
        NameField.Box.Text = license.Name;
        SourceField.Box.Text = license.Source;
        TermsField.Box.Text = license.Text;
    }

    /// <summary>What the fields hold, leaving text still in the tag box alone: the chips, the notes, and the license with its name and source trimmed and its text as typed.</summary>
    public (List<string> Tags, string Notes, LicenseInfo License) Read() =>
        (TagEditor.Tags.ToList(), NotesField.Box.Text, new() { Name = NameField.Box.Text.Trim(), Source = SourceField.Box.Text.Trim(), Text = TermsField.Box.Text });

    /// <summary>Sets the fonts and margins for the owner's screen scale; the tags and notes keep the given space below them.</summary>
    public void ApplyScale(Control owner, int pad, int spaceBelow)
    {
        FormParts.ScaleSectionTitles(owner, TagsTitle, notesTitle, licenseTitle);
        TagEditor.Margin = NotesField.Margin = new Padding(pad, 0, pad, spaceBelow);
        NameField.Margin = new Padding(pad, 0, pad, Palette.Scale(5, owner));
        TermsField.Margin = new Padding(pad, 0, pad, Palette.Scale(8, owner));
    }
}
