using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Magpie.Core;

/// <summary>One file waiting to be imported: a texture map with the kind its name suggests, its size and its preview, or a sound with its length and no preview. Duplicate names where the same contents already are, or is null; Label is the file's part of a music track, such as "Retro Loop", or empty.</summary>
public sealed record ImportFile(string Path, MapKind Kind, int Width, int Height, double Seconds, MapPreview? Preview, string? Duplicate, string Label)
{
    /// <summary>The path of the file Duplicate names, in the library or in the import, or null when it is not a duplicate.</summary>
    public string? DuplicateOf { get; init; }

    /// <summary>The file as the library takes it, carrying the size and preview read while planning.</summary>
    public AddedFile ToAddedFile() => new(Path, Kind, Label) { Preview = Preview };
}

/// <summary>Files proposed as one entry: texture maps whose names differ only by their kind word, the takes of one sound, or the files of one music track. The License text comes from the nearest license file.</summary>
public sealed record ImportGroup(string Name, Shelf Shelf, List<ImportFile> Files, List<string> SuggestedTags, LicenseInfo License);

/// <summary>Turns dropped or picked files and folders into proposed entries: groups texture maps, sound takes and music tracks by name, guesses each map's kind and each sound's shelf, suggests tags and finds license text.</summary>
public static class ImportPlanner
{
    // ====================
    // Data Structures
    // ====================
    /// <summary>A group being collected: its files and tags, with its shelf and license text once known.</summary>
    sealed record GroupBuilder(List<string> NameWords, List<(ImportFile File, long Order)> Files, HashSet<string> Tags)
    {
        public Shelf Shelf { get; set; }
        public string License { get; set; } = "";
    }

    /// <summary>One file read before grouping: the words naming its group, its shelf, a color word for a color map, and its place among a sound group's files (a take's number or letter, or a track file's variant rank).</summary>
    sealed record PlannedFile(ImportFile File, List<string> NameWords, Shelf Shelf, string? ColorTag, long Order);

    /// <summary>A pack folder holding one music track: the track's name words, the variant words that end the folder name, and all the folder's words.</summary>
    sealed record TrackPack(List<string> NameWords, List<string> VariantWords, List<string> FolderWords);

    // ====================
    // Constants
    // ====================
    // Name or folder words that put a sound on the Music shelf, alone or with a plural s
    static readonly HashSet<string> musicWords = new(StringComparer.OrdinalIgnoreCase) { "music", "song", "track", "bgm", "ost", "soundtrack" };

    // Words ending a pack folder name that say which version of a music track it holds, each with its place in the track's file order
    static readonly Dictionary<string, int> variantRanks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["orchestral"] = 0, ["orchestra"] = 0, ["retro"] = 1,
        ["layers"] = 2, ["instrument"] = 2, ["instruments"] = 2, ["instrumental"] = 2, ["tracks"] = 2,
    };

    // Pack words that name the seller, not the track
    static readonly HashSet<string> vendorWords = new(StringComparer.OrdinalIgnoreCase) { "testvendor", "patreon" };

    // Previews read at once, each holding its own decode in memory
    const int PreviewsAtOnce = 2;

    // ====================
    // Public Methods
    // ====================
    /// <summary>Proposes entries for the given files and folders (searched recursively), writing a small JPG preview of each image into previewFolder. Unreadable files are listed in skipped. Files the duplicate finder already knows, or that match an earlier file here, are flagged. The files of one music track, which can come from several pack folders, form one Music group. License files are read for the groups' license text and are not listed in skipped.</summary>
    public static List<ImportGroup> Plan(IEnumerable<string> paths, string previewFolder, DuplicateFinder duplicates, Action<string> progress, List<string> skipped)
    {
        Directory.CreateDirectory(previewFolder);
        var files = paths.SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories) : [p])
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(f => !IsLicenseFile(f)).ToList();
        var takes = files.Where(AudioCodec.IsSound)
            .ToDictionary(f => f, f => SplitTake(FileNames.Words(Path.GetFileNameWithoutExtension(f))), StringComparer.OrdinalIgnoreCase);
        // A trailing letter only marks a take when another sound in the drop has the same stem
        var letterStems = takes.Values.Where(t => IsLetter(t.Marker)).GroupBy(t => StemKey(t.Stem)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var licenses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var groups = new Dictionary<(bool IsSound, bool IsTrack, string Name), GroupBuilder>();
        int done = 0;
        var progressGate = new object();
        void Report(string file)
        {
            // One lock around the count and the callback, so the lines arrive in count order
            lock (progressGate)
                progress($"Reading {++done} of {files.Count}: {Path.GetFileName(file)}");
        }
        var textures = PlanTextures(files.Where(f => !takes.ContainsKey(f)).ToList(), previewFolder, Report);
        foreach (var file in files)
        {
            var folderWords = FileNames.Words(Path.GetFileName(Path.GetDirectoryName(file)) ?? "");
            bool isSound = takes.TryGetValue(file, out var take);
            var track = isSound ? TrackOf(file) : null;
            if (isSound)
                Report(file);
            var planned = isSound ? PlanSound(file, track, take, letterStems) : textures[file];
            if (planned == null)
            {
                skipped.Add(file);
                continue;
            }
            long size = new FileInfo(file).Length;
            var duplicate = duplicates.Find(file, size);
            duplicates.Add(file, size, SameAs(file));

            var key = (isSound, track != null, StemKey(planned.NameWords));
            if (!groups.TryGetValue(key, out var group))
                groups[key] = group = new(planned.NameWords, new(), new()) { Shelf = planned.Shelf };
            group.Files.Add((planned.File with { Duplicate = duplicate?.Note, DuplicateOf = duplicate?.Path }, planned.Order));
            group.Tags.UnionWith(FileNames.TagWords(planned.NameWords));
            group.Tags.UnionWith(FileNames.TagWords(folderWords));
            if (track != null)
                group.Tags.UnionWith(FileNames.TagWords(track.FolderWords));
            if (planned.ColorTag != null)
                group.Tags.Add(planned.ColorTag);
            if (planned.Shelf == Shelf.Music)
                group.Shelf = Shelf.Music;
            if (group.License.Length == 0)
                group.License = LicenseText(Path.GetDirectoryName(file), licenses);
        }
        return groups.Values
            .Select(g => new ImportGroup(
                FileNames.DisplayName(g.NameWords.Count > 0 ? g.NameWords : [g.Shelf.IsSound() ? "Sound" : "Texture"]),
                g.Shelf,
                OrderedFiles(g),
                g.Tags.Order().ToList(),
                new LicenseInfo { Text = g.License }))
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Registers files already waiting to be imported, so a later plan flags files with the same bytes as theirs; a file that is gone is passed over.</summary>
    public static void AddWaiting(DuplicateFinder duplicates, IEnumerable<string> files)
    {
        foreach (var file in files)
            if (new FileInfo(file) is { Exists: true } info)
                duplicates.Add(file, info.Length, SameAs(file));
    }

    /// <summary>The duplicate note a plan gives a file with the same bytes as this one.</summary>
    public static string SameAs(string file) => $"Same as {Path.GetFileName(file)}";

    /// <summary>A plain color word for an average sRGB color, such as "brown" or "gray".</summary>
    public static string ColorName((double R, double G, double B) color)
    {
        var (r, g, b) = color;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double saturation = max == 0 ? 0 : (max - min) / max;
        if (max < 0.16)
            return "black";
        if (saturation < 0.15)
            return max > 0.8 ? "white" : "gray";
        double hue = max == r ? 60 * ((g - b) / (max - min) % 6)
            : max == g ? 60 * ((b - r) / (max - min) + 2)
            : 60 * ((r - g) / (max - min) + 4);
        if (hue < 0)
            hue += 360;
        if (hue is >= 15 and < 50 && max < 0.65)
            return "brown";
        return hue switch
        {
            < 15 => "red",
            < 40 => "orange",
            < 70 => "yellow",
            < 170 => "green",
            < 260 => "blue",
            < 290 => "purple",
            < 335 => "pink",
            _ => "red",
        };
    }

    // ====================
    // Internal Helpers
    // ====================
    static bool IsLicenseFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
            && (name.StartsWith("Licensing", StringComparison.OrdinalIgnoreCase) || name.StartsWith("License", StringComparison.OrdinalIgnoreCase));
    }

    // The text of the license file in the folder or the closest parent that has one, or "" when none does; looked up once per folder
    static string LicenseText(string? folder, Dictionary<string, string> cache)
    {
        if (folder == null)
            return "";
        if (cache.TryGetValue(folder, out var text))
            return text;
        var licenseFile = Directory.EnumerateFiles(folder, "*.txt").Where(IsLicenseFile).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        text = licenseFile != null ? File.ReadAllText(licenseFile) : LicenseText(Path.GetDirectoryName(folder), cache);
        cache[folder] = text;
        return text;
    }

    // The pack folder of the music track a sound belongs to: its outermost track folder, or null when it has none or any folder on its path says SFX
    static TrackPack? TrackOf(string file)
    {
        TrackPack? pack = null;
        for (var folder = Path.GetDirectoryName(file); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            var words = FileNames.Words(Path.GetFileName(folder));
            if (words.Contains("sfx", StringComparer.OrdinalIgnoreCase))
                return null;
            pack = ParseTrackFolder(words) ?? pack;
        }
        return pack;
    }

    // A track folder ends in variant words and has at least one other word, not counting the vendor's, before them; "Credits_Orchestral" is the track "Credits", while "Retro" alone is no track
    static TrackPack? ParseTrackFolder(List<string> folderWords)
    {
        int variantStart = folderWords.Count;
        while (variantStart > 0 && variantRanks.ContainsKey(folderWords[variantStart - 1]))
            variantStart--;
        var nameWords = folderWords[..variantStart].Where(w => !vendorWords.Contains(w)).ToList();
        return variantStart == folderWords.Count || nameWords.Count == 0 ? null : new TrackPack(nameWords, folderWords[variantStart..], folderWords);
    }

    // A sound read as a music track file, named by its pack folder and labeled by variant, or else as a take named by its stem; null when it can't be read
    static PlannedFile? PlanSound(string file, TrackPack? track, (List<string> Stem, string? Marker) take, HashSet<string> letterStems)
    {
        var words = FileNames.Words(Path.GetFileNameWithoutExtension(file));
        double seconds;
        try
        {
            seconds = AudioCodec.Seconds(file);
        }
        catch (InvalidDataException)
        {
            return null;
        }
        if (track != null)
        {
            var label = FileNames.DisplayName([.. track.VariantWords, .. words.Where(w => !track.NameWords.Contains(w, StringComparer.OrdinalIgnoreCase) && !variantRanks.ContainsKey(w))]);
            return new PlannedFile(new ImportFile(file, MapKind.Other, 0, 0, seconds, null, null, label), track.NameWords, Shelf.Music, null, variantRanks[track.VariantWords[0]]);
        }
        var (stem, marker) = take;
        if (IsLetter(marker) && !letterStems.Contains(StemKey(stem)))
            (stem, marker) = (words, null);
        var shelf = FileNames.Words(Path.GetDirectoryName(file) ?? "").Concat(words).Any(IsMusicWord) ? Shelf.Music : Shelf.Sfx;
        return new PlannedFile(new ImportFile(file, MapKind.Other, 0, 0, seconds, null, null, ""), stem, shelf, null, TakeOrder(marker));
    }

    // The planned texture of each file, read and previewed PreviewsAtOnce at a time; the maps share nothing but the folder their uniquely named previews go in
    static ConcurrentDictionary<string, PlannedFile?> PlanTextures(List<string> files, string previewFolder, Action<string> report)
    {
        var planned = new ConcurrentDictionary<string, PlannedFile?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = PreviewsAtOnce }, file =>
            {
                report(file);
                planned[file] = PlanTexture(file, previewFolder);
            });
        }
        catch (AggregateException ex)
        {
            // The caller sees the exception a sequential read would throw
            ExceptionDispatchInfo.Capture(ex.InnerExceptions[0]).Throw();
        }
        return planned;
    }

    // A texture map named by its file name without the kind word, or by its folder when that leaves nothing; null when it can't be read as an image
    static PlannedFile? PlanTexture(string file, string previewFolder)
    {
        var folderWords = FileNames.Words(Path.GetFileName(Path.GetDirectoryName(file)) ?? "");
        var words = FileNames.Words(Path.GetFileNameWithoutExtension(file));
        var kind = FileNames.KindOf(words, out int kindIndex) ?? MapKind.Color;
        var nameWords = FileNames.NameWords(words, kindIndex);
        if (nameWords.Count == 0)
            nameWords = FileNames.NameWords(folderWords, -1);
        if (!ImageCodec.IsReadable(file))
            return null;
        Pixels preview;
        int width, height;
        long bytes;
        DateTime written;
        try
        {
            // Taken before the read, so a change during it also shows at import
            var source = new FileInfo(file);
            (bytes, written) = (source.Length, source.LastWriteTimeUtc);
            (width, height) = ImageCodec.ReadSize(file);
            preview = ImageCodec.LoadThumb(file, kind);
        }
        catch (Exception)
        {
            return null;
        }
        var previewPath = Path.Combine(previewFolder, Guid.NewGuid().ToString("N") + ".jpg");
        ImageCodec.Save(preview, previewPath);
        var colorTag = kind == MapKind.Color ? ColorName(ImageCodec.AverageColor(preview)) : null;
        var planned = new MapPreview(width, height, previewPath, ImageCodec.SpaceOf(kind), bytes, written);
        return new PlannedFile(new ImportFile(file, kind, width, height, 0, planned, null, ""), nameWords, Shelf.Textures, colorTag, 0);
    }

    // Textures by kind; a sound group's files by their order, then label, which puts a track's files by variant, then label
    static List<ImportFile> OrderedFiles(GroupBuilder group) =>
        group.Shelf.IsSound()
            ? group.Files.OrderBy(f => f.Order).ThenBy(f => f.File.Label, StringComparer.OrdinalIgnoreCase).Select(f => f.File).ToList()
            : group.Files.Select(f => f.File).OrderBy(f => f.Kind).ToList();

    // A trailing number is the take marker; so is a trailing single letter, which the caller keeps only when other sounds share the stem
    static (List<string> Stem, string? Marker) SplitTake(List<string> words)
    {
        if (words.Count > 1 && (words[^1].All(char.IsAsciiDigit) || words[^1].Length == 1))
            return (words[..^1], words[^1]);
        return (words, null);
    }

    static bool IsLetter(string? marker) => marker is { Length: 1 } && char.IsLetter(marker[0]);

    static string StemKey(List<string> stem) => string.Join(' ', stem).ToLowerInvariant();

    // Numbers sort by value and letters by alphabet; a take with no marker comes first
    static long TakeOrder(string? marker)
    {
        if (marker == null)
            return 0;
        return IsLetter(marker) ? char.ToLowerInvariant(marker[0]) - 'a' + 1 : long.TryParse(marker, out var number) ? number : long.MaxValue;
    }

    static bool IsMusicWord(string word) =>
        musicWords.Contains(word) || word.EndsWith('s') && musicWords.Contains(word[..^1]);
}
