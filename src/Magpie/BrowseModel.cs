using System.Globalization;
using Magpie.Core;

namespace Magpie;

/// <summary>What one side of the browser is narrowed by and which of its entries are selected; each side keeps its own.</summary>
sealed class SideFilter
{
    public string Query { get; set; } = "";
    public HashSet<MapKind> Has { get; } = new();
    public HashSet<string> Tags { get; } = new();
    public bool IsUntaggedOnly { get; set; }
    /// <summary>The shelf pill on the audio side; null shows every sound.</summary>
    public Shelf? Shelf { get; set; }
    public HashSet<string> Picks { get; } = new();
}

/// <summary>The browser's state: the library's entries, each side's filters, the sort order and card size, and the filtered entry list the grid draws. Choices worth keeping are saved as they change.</summary>
sealed class BrowseModel
{
    // ====================
    // Data Structures
    // ====================
    /// <summary>An entry with its search text and the kinds of its maps, read once when the entries are set.</summary>
    sealed record Item(Entry Entry, string Text, HashSet<MapKind> Kinds);

    /// <summary>How many entries on the current side carry each tag (Total), how many of those pass the filters (Shared), and the same two counts for entries with no tag.</summary>
    public sealed record TagCounts(Dictionary<string, int> Total, Dictionary<string, int> Shared, int Untagged, int SharedUntagged);

    // ====================
    // Constants
    // ====================
    public const int MinCardSize = 140;
    public const int MaxCardSize = 400;
    public const int CardSizeStep = 10;

    // ====================
    // Properties
    // ====================
    public BrowseSide Side { get; private set; }
    public SideFilter Filter => Side == BrowseSide.Audio ? audioFilter : texturesFilter;
    public SortOrder Sort { get; private set; }
    public int CardSize { get; private set; }
    /// <summary>True when the last change was only to the library's contents, so the view stays where it is.</summary>
    public bool KeepsScroll { get; private set; }
    /// <summary>How many entries the library has on both sides.</summary>
    public int EntryCount => items.Count;
    /// <summary>Every entry on the current side.</summary>
    public List<Entry> SideEntries { get; private set; } = new();
    /// <summary>The current side's entries that pass the filters, in sort order.</summary>
    public List<Entry> Shown { get; private set; } = new();

    // ====================
    // Events
    // ====================
    /// <summary>The filtered list, a filter or the side changed; KeepsScroll says which.</summary>
    public event Action? OnChanged;
    public event Action? OnCardSizeChanged;
    /// <summary>A card was picked or unpicked on the current side.</summary>
    public event Action? OnSelectionChanged;

    // ====================
    // Fields
    // ====================
    readonly Settings settings;
    readonly SideFilter texturesFilter = new();
    readonly SideFilter audioFilter = new();
    List<Item> items = new();
    List<Item> sideItems = new();
    // The id of the entry that Shift-click ranges start from, or null
    string? lastPickedId;

    // ====================
    // Constructor
    // ====================
    public BrowseModel(Settings settings)
    {
        this.settings = settings;
        Side = settings.Side;
        Sort = settings.Sort;
        CardSize = Math.Clamp((int)Math.Round((double)settings.CardSize / CardSizeStep) * CardSizeStep, MinCardSize, MaxCardSize);
        audioFilter.Shelf = settings.AudioShelf;
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>Takes the library's entries, keeps the selections that still exist and refreshes the lists.</summary>
    public void SetEntries(List<Entry> entries)
    {
        items = entries.Select(e => new Item(e, SearchText(e), e.Files.Select(f => f.Kind).ToHashSet())).ToList();
        var ids = entries.Select(e => e.Id).ToHashSet();
        texturesFilter.Picks.IntersectWith(ids);
        audioFilter.Picks.IntersectWith(ids);
        Refresh(true);
    }

    public void SetSide(BrowseSide side)
    {
        if (side == Side)
            return;
        Side = side;
        lastPickedId = null;
        settings.Side = side;
        settings.Save();
        Refresh(false);
    }

    public void SetQuery(string text)
    {
        var query = text.Trim().ToLowerInvariant();
        if (query == Filter.Query)
            return;
        Filter.Query = query;
        Refresh(false);
    }

    public void ToggleHas(MapKind kind)
    {
        if (!Filter.Has.Remove(kind))
            Filter.Has.Add(kind);
        Refresh(false);
    }

    public void SetShelf(Shelf? shelf)
    {
        Filter.Shelf = shelf;
        settings.AudioShelf = shelf;
        settings.Save();
        Refresh(false);
    }

    public void SetSort(SortOrder sort)
    {
        if (sort == Sort)
            return;
        Sort = sort;
        settings.Sort = sort;
        settings.Save();
        Refresh(false);
    }

    public void SetCardSize(int size)
    {
        if (size == CardSize)
            return;
        CardSize = size;
        settings.CardSize = size;
        settings.Save();
        OnCardSizeChanged?.Invoke();
    }

    /// <summary>Shows every entry on the side: clears the tag and Untagged choices.</summary>
    public void ClearTags()
    {
        Filter.Tags.Clear();
        Filter.IsUntaggedOnly = false;
        Refresh(false);
    }

    /// <summary>Makes a tag filter on the old name filter on the new one, on both sides; the caller refreshes the entries after.</summary>
    public void RenameFilterTag(string from, string to)
    {
        foreach (var filter in new[] { texturesFilter, audioFilter })
            if (filter.Tags.Remove(from))
                filter.Tags.Add(to);
    }

    public void ToggleUntagged()
    {
        Filter.Tags.Clear();
        Filter.IsUntaggedOnly = !Filter.IsUntaggedOnly;
        Refresh(false);
    }

    /// <summary>Selects the tag alone, or adds it to the chosen tags when combine is true; choosing a chosen tag drops it.</summary>
    public void ToggleTag(string tag, bool combine)
    {
        Filter.IsUntaggedOnly = false;
        if (!Filter.Tags.Remove(tag))
        {
            if (!combine)
                Filter.Tags.Clear();
            Filter.Tags.Add(tag);
        }
        Refresh(false);
    }

    /// <summary>Picks the shown entry at the position, or unpicks it, and makes it the start of the next range.</summary>
    public void TogglePick(int position)
    {
        var id = Shown[position].Id;
        if (!Filter.Picks.Remove(id))
            Filter.Picks.Add(id);
        lastPickedId = id;
        OnSelectionChanged?.Invoke();
    }

    /// <summary>Picks every shown entry from the last card picked to the position; false, picking nothing, when that card is not on the list.</summary>
    public bool TryPickRange(int position)
    {
        int anchor = lastPickedId == null ? -1 : Shown.FindIndex(e => e.Id == lastPickedId);
        if (anchor < 0)
            return false;
        for (int p = Math.Min(anchor, position); p <= Math.Max(anchor, position); p++)
            Filter.Picks.Add(Shown[p].Id);
        lastPickedId = Shown[position].Id;
        OnSelectionChanged?.Invoke();
        return true;
    }

    public void PickAllShown()
    {
        foreach (var entry in Shown)
            Filter.Picks.Add(entry.Id);
        OnSelectionChanged?.Invoke();
    }

    public void ClearPicks()
    {
        Filter.Picks.Clear();
        lastPickedId = null;
        OnSelectionChanged?.Invoke();
    }

    /// <summary>The map kinds that some entry on the current side has, in the order the Has pills show them.</summary>
    public List<MapKind> KindsOnSide() => Enum.GetValues<MapKind>().Where(k => sideItems.Any(i => i.Kinds.Contains(k))).ToList();

    public TagCounts CountTags() => new(Tally(SideEntries), Tally(Shown), SideEntries.Count(e => e.Tags.Count == 0), Shown.Count(e => e.Tags.Count == 0));

    // ====================
    // Internal Helpers
    // ====================
    static Dictionary<string, int> Tally(List<Entry> entries)
    {
        var counts = new Dictionary<string, int>();
        foreach (var entry in entries)
            foreach (var tag in entry.Tags)
                counts[tag] = counts.GetValueOrDefault(tag) + 1;
        return counts;
    }

    static string SearchText(Entry entry) =>
        string.Join(' ', [entry.Name, .. entry.Tags, entry.Notes, entry.License.Name, entry.License.Source, entry.License.Text, .. entry.Files.Select(f => f.File)]).ToLowerInvariant();

    void Refresh(bool keepScroll)
    {
        bool isAudio = Side == BrowseSide.Audio;
        sideItems = items.Where(i => i.Entry.Shelf.IsSound() == isAudio).ToList();
        SideEntries = sideItems.Select(i => i.Entry).ToList();
        var words = Filter.Query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var shown = sideItems.Where(i => Matches(i, words));
        Shown = (Sort == SortOrder.Name
            ? shown.OrderBy(i => i.Entry.Name, StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.NumericOrdering))
            : shown.OrderByDescending(i => i.Entry.Added)).Select(i => i.Entry).ToList();
        KeepsScroll = keepScroll;
        OnChanged?.Invoke();
    }

    bool Matches(Item item, string[] words)
    {
        var filter = Filter;
        if (filter.Shelf != null && item.Entry.Shelf != filter.Shelf)
            return false;
        if (filter.Has.Any(k => !item.Kinds.Contains(k)) || filter.Tags.Any(t => !item.Entry.Tags.Contains(t)))
            return false;
        if (filter.IsUntaggedOnly && item.Entry.Tags.Count > 0)
            return false;
        return words.All(w => item.Text.Contains(w));
    }
}
