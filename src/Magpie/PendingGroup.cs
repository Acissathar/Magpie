using Magpie.Core;

namespace Magpie;

/// <summary>Files in the import dialog that will become one entry, as the planner proposed them and the user has edited them: the name, the shelf of a sound, the tags and the files with their kinds. License is the text found beside the files.</summary>
sealed class PendingGroup(string name, Shelf shelf, LicenseInfo license, List<string> tags, List<ImportFile> files)
{
    public string Name { get; set; } = name;
    public Shelf Shelf { get; set; } = shelf;
    public LicenseInfo License { get; } = license;
    public List<string> Tags { get; set; } = tags;
    public List<ImportFile> Files { get; } = files;
    /// <summary>The entry an import that failed partway made from some of the group's files, which the next try adds the rest to; null when there is none.</summary>
    public string? EntryId { get; set; }
    public bool IsSound => Shelf.IsSound();

    /// <summary>Adds files to the group and the tags the group does not have yet.</summary>
    public void Append(IEnumerable<ImportFile> more, IEnumerable<string> moreTags)
    {
        Files.AddRange(more);
        Tags = [.. Tags.Union(moreTags)];
    }
}
