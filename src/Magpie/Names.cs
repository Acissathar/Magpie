using System.Globalization;
using Magpie.Core;

namespace Magpie;

/// <summary>The words the window shows for kinds, shelves and counts.</summary>
static class Names
{
    // ====================
    // Constants
    // ====================
    /// <summary>The shelves that hold sounds, in the order their lists show them.</summary>
    public static readonly Shelf[] SoundShelves = Enum.GetValues<Shelf>().Where(s => s.IsSound()).ToArray();

    /// <summary>The names of every map kind, in the order of the enum, as the kind lists show them.</summary>
    public static readonly string[] KindNames = Enum.GetValues<MapKind>().Select(Kind).ToArray();

    // ====================
    // Public Methods
    // ====================
    public static string Kind(MapKind kind) => kind == MapKind.AmbientOcclusion ? "Ambient occlusion" : kind.ToString();

    public static string KindShort(MapKind kind) => kind switch
    {
        MapKind.AmbientOcclusion => "AO",
        MapKind.Roughness => "Rough",
        MapKind.Specular => "Spec",
        MapKind.Metallic => "Metal",
        _ => kind.ToString(),
    };

    public static string ShelfName(Shelf shelf) => shelf == Shelf.Sfx ? "SFX" : shelf.ToString();

    /// <summary>The kind of entry a side holds, singular: "texture" or "sound".</summary>
    public static string EntryWord(BrowseSide side) => EntryWord(side == BrowseSide.Audio);

    /// <summary>The same word for an entry that is or is not a sound.</summary>
    public static string EntryWord(bool isSound) => isSound ? "sound" : "texture";

    /// <summary>What an entry on the shelf is made of, singular: "map" for a texture, "file" for a sound.</summary>
    public static string PartWord(Shelf shelf) => shelf.IsSound() ? "file" : "map";

    /// <summary>A sound take's name: its label with a dot for the first space, such as "Orchestral · Loop", or "Take 3" for the file at position 2 when it has none.</summary>
    public static string TakeTitle(string label, int position)
    {
        int space = label.IndexOf(' ');
        return label.Length == 0 ? $"Take {position + 1}" : space < 0 ? label : $"{label[..space]} · {label[(space + 1)..]}";
    }

    /// <summary>A file's size as the window shows it: megabytes with a decimal from 1 MB up, else whole kilobytes, at least 1 KB.</summary>
    public static string FileSize(long bytes) =>
        bytes >= 1048576 ? $"{bytes / 1048576.0:F1} MB" : $"{Math.Max(1, (long)Math.Round(bytes / 1024.0))} KB";

    /// <summary>A take's length: "1.4 s" under ten seconds, else minutes and seconds such as "2:05".</summary>
    public static string FormatLength(double seconds)
    {
        if (seconds < 10)
            return seconds.ToString("F1", CultureInfo.InvariantCulture) + " s";
        int total = (int)Math.Floor(seconds + 0.5);
        return $"{total / 60}:{total % 60:D2}";
    }

    /// <summary>A count with its word, such as "1 sound" or "1,560 textures".</summary>
    public static string Plural(int count, string word) => $"{count:N0} {word}{(count == 1 ? "" : "s")}";

    /// <summary>A count of entries, such as "1 entry" or "12 entries".</summary>
    public static string Entries(int count) => count == 1 ? "1 entry" : $"{count:N0} entries";
}
