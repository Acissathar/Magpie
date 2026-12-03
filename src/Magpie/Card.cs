using Magpie.Core;

namespace Magpie;

/// <summary>What the grid shows for one entry, formatted once when the list changes so painting only draws it.</summary>
sealed class Card
{
    // ====================
    // Data Structures
    // ====================
    /// <summary>What a chip stands for: plain information, a map kind or a tag.</summary>
    public enum ChipRole
    {
        Info,
        Kind,
        Tag,
    }

    /// <summary>A small label under the name. Kind is the map the chip stands for and FileIndex that map's file; Width and Pos (inside the chip area) are set by the grid's layout.</summary>
    public struct Chip
    {
        public string Text;
        public ChipRole Role;
        public MapKind Kind;
        public int FileIndex;
        public int Width;
        public Point Pos;
    }

    // ====================
    // Constants
    // ====================
    const int MaxTagChips = 5;

    // ====================
    // Properties
    // ====================
    public Entry Entry { get; }
    public bool IsSound { get; }
    public bool IsMusic { get; }
    /// <summary>The file a texture card shows: the Color map, else the first file; -1 without files.</summary>
    public int CoverIndex { get; }
    /// <summary>For a sound, the length of each take as the card shows it.</summary>
    public string[] Lengths { get; }
    public string PlayTip { get; }
    public Chip[] Chips { get; }
    /// <summary>The thumbnail cache keys of the files, filled in as they are first drawn.</summary>
    public string?[] ThumbKeys { get; }

    // ====================
    // Constructor
    // ====================
    public Card(Entry entry)
    {
        Entry = entry;
        var files = entry.Files;
        IsSound = entry.Shelf.IsSound();
        IsMusic = entry.Shelf == Shelf.Music;
        ThumbKeys = new string?[files.Count];
        CoverIndex = entry.CoverIndex();
        Lengths = IsSound ? files.Select(f => Names.FormatLength(f.Seconds)).ToArray() : [];
        string countText = files.Count > 1 ? $"{files.Count} {(files.Any(f => f.Label.Length > 0) ? "files" : "takes")}" : "";
        PlayTip = $"Play{(files.Count > 1 ? " the next one" : "")}{(IsMusic ? ", or stop while playing" : "")}";
        var chips = new List<Chip>();
        if (IsSound)
        {
            // The first chip's text is the widest length so the layout holds for every take
            if (files.Count > 0)
                chips.Add(new Chip { Text = Lengths.MaxBy(l => l.Length) ?? "", Role = ChipRole.Info });
            if (countText.Length > 0)
                chips.Add(new Chip { Text = countText, Role = ChipRole.Info });
        }
        else
        {
            foreach (var kind in Enum.GetValues<MapKind>())
            {
                int index = entry.IndexOfKind(kind);
                if (index >= 0)
                    chips.Add(new Chip { Text = Names.KindShort(kind), Role = ChipRole.Kind, Kind = kind, FileIndex = index });
            }
        }
        foreach (var tag in entry.Tags.Take(MaxTagChips))
            chips.Add(new Chip { Text = tag, Role = ChipRole.Tag });
        Chips = chips.ToArray();
    }
}
