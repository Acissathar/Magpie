using System.Text.Json;
using System.Text.Json.Serialization;

namespace Magpie.Core;

/// <summary>One item in the library: its files plus the name, tags, notes and license typed for it, saved as entry.json in its own folder.</summary>
public sealed class Entry
{
    // ====================
    // Properties
    // ====================
    /// <summary>The entry's folder name under the library's entries folder; never changes after import. On load the folder name wins over the saved value.</summary>
    public string Id { get; set; } = "";
    public Shelf Shelf { get; set; } = Shelf.Textures;
    public string Name { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    public string Notes { get; set; } = "";
    public LicenseInfo License { get; set; } = new();
    public DateTime Added { get; set; }
    public List<EntryFile> Files { get; set; } = new();

    // ====================
    // Public Methods
    // ====================
    /// <summary>The position of the first file of the kind, or -1.</summary>
    public int IndexOfKind(MapKind kind) => Files.FindIndex(f => f.Kind == kind);

    /// <summary>The file the entry leads with: the Color map, else the first file; -1 without files.</summary>
    public int CoverIndex()
    {
        int color = IndexOfKind(MapKind.Color);
        return color >= 0 ? color : Files.Count > 0 ? 0 : -1;
    }
}

/// <summary>Which part of the library an entry lives in.</summary>
public enum Shelf
{
    Textures,
    Music,
    Sfx,
}

/// <summary>Questions about a shelf.</summary>
public static class ShelfExtensions
{
    /// <summary>True for the Music and Sfx shelves, whose entries hold sounds.</summary>
    public static bool IsSound(this Shelf shelf) => shelf != Shelf.Textures;
}

/// <summary>One file of an entry, such as a texture's color or normal map, or one take of a sound.</summary>
public sealed class EntryFile
{
    static int lastNameStamp;
    string file = "";

    /// <summary>File name inside the entry's folder.</summary>
    public string File
    {
        get => file;
        set
        {
            file = value;
            NameStamp = Interlocked.Increment(ref lastNameStamp);
        }
    }
    /// <summary>Changes whenever File is set, on load or rename, so a thumbnail cache can tell a map that now holds another map's old name and kind. Unique in this run; not saved.</summary>
    [JsonIgnore]
    public int NameStamp { get; private set; }
    public MapKind Kind { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>Length of a sound take; 0 for textures.</summary>
    public double Seconds { get; set; }
    /// <summary>What the file is within its music track, such as "Orchestral Loop"; empty for every other file. It names the file in the library.</summary>
    public string Label { get; set; } = "";
    public long Bytes { get; set; }
}

/// <summary>What a texture map holds.</summary>
public enum MapKind
{
    Color,
    Normal,
    Roughness,
    Metallic,
    Height,
    Bump,
    AmbientOcclusion,
    Specular,
    Gloss,
    Emissive,
    Opacity,
    Other,
}

/// <summary>Where an entry's files came from and the terms they can be used under.</summary>
public sealed class LicenseInfo
{
    /// <summary>Short license name, such as CC0.</summary>
    public string Name { get; set; } = "";
    /// <summary>The page the files were downloaded from.</summary>
    public string Source { get; set; } = "";
    /// <summary>Full license or attribution text.</summary>
    public string Text { get; set; } = "";

    /// <summary>True when any field has text.</summary>
    public bool IsFilled() => Name.Length + Source.Length + Text.Length > 0;
}

/// <summary>The fields of an entry the user edits: everything but its files.</summary>
public sealed record EntryDetails(string Name, List<string> Tags, string Notes, LicenseInfo License, Shelf Shelf);

/// <summary>A file to bring into an entry: its path, its map kind (ignored for sounds) and its label within a music track (empty otherwise).</summary>
public sealed record AddedFile(string Path, MapKind Kind, string Label)
{
    /// <summary>What the import planner already read from a texture map, so the import need not read it again; null for a sound or a map nobody planned.</summary>
    public MapPreview? Preview { get; init; }
}

/// <summary>A texture map's size and its thumbnail saved as a JPG at Path, averaged in Space; Bytes and WrittenUtc are the map file's length and last write time when it was read, so a file changed since is read again.</summary>
public sealed record MapPreview(int Width, int Height, string Path, SampleSpace Space, long Bytes, DateTime WrittenUtc)
{
    /// <summary>Whether the file still has the length and write time this preview was read at.</summary>
    public bool Matches(FileInfo file) => Bytes == file.Length && WrittenUtc == file.LastWriteTimeUtc;
}

/// <summary>A file an import brought in: the path it came from and the id of the entry it went into.</summary>
public readonly record struct LandedFile(string Source, string EntryId);

/// <summary>JSON options for entry.json and settings.json: camelCase names and enums as text.</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
}
