namespace Magpie.Core;

/// <summary>File format for exported files: Source, Png and Jpg apply to texture maps, Source, Wav and Ogg to sounds.</summary>
public enum ExportFormat
{
    /// <summary>The file's own format; TGA and PSD become PNG when a map is shrunk.</summary>
    Source,
    Png,
    Jpg,
    Wav,
    Ogg,
}

/// <summary>What to export: which entries, map kinds (empty means all; sounds ignore it) and take positions counted from 0 (empty means all; textures ignore it), the longest side in pixels (0 keeps full size; sounds ignore it), the format, the loudness in LUFS each sound shelf's takes are leveled to (a shelf left out keeps its sounds as recorded) and the folder.</summary>
public sealed record ExportRequest(List<string> EntryIds, List<MapKind> Kinds, List<int> Takes, int MaxSide, ExportFormat Format, Dictionary<Shelf, double> TargetLufs, string OutputFolder);

/// <summary>A leveled sound that ended below its shelf's target loudness to keep its peaks under the ceiling: the exported file's name without its extension, and the loudness it reached.</summary>
public sealed record CappedSound(string Name, double Lufs);

/// <summary>How many files an export wrote, and which leveled sounds ended below their target.</summary>
public sealed record ExportResult(int Count, List<CappedSound> Capped);

/// <summary>Writes copies of library files into an output folder, one subfolder per entry: maps shrunk to a chosen size, sounds converted to WAV or OGG and leveled to a loudness.</summary>
public static class Exporter
{
    // ====================
    // Public Methods
    // ====================
    /// <summary>Exports the request. Files with the same names in the output folder are replaced.</summary>
    public static ExportResult Export(Library library, ExportRequest request, Action<string> progress)
    {
        // Every take of a sound is listed, picked or not, so a picked take's name is the one a full export gives it
        var jobs = request.EntryIds.Select(library.Get)
            .SelectMany(entry => entry.Files
                .Select((file, index) => (Entry: entry, File: file, Take: index + 1,
                    Picked: !entry.Shelf.IsSound() || request.Takes.Count == 0 || request.Takes.Contains(index)))
                .Where(job => job.Entry.Shelf.IsSound() || request.Kinds.Count == 0 || request.Kinds.Contains(job.File.Kind)))
            .ToList();
        int total = jobs.Count(job => job.Picked);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var capped = new List<CappedSound>();
        int done = 0;
        foreach (var (entry, file, take, picked) in jobs)
        {
            var entryName = FileNames.SafeFileName(entry.Name);
            var folder = Path.Combine(request.OutputFolder, entryName);
            double? targetLufs = request.TargetLufs.TryGetValue(entry.Shelf, out var lufs) ? lufs : null;
            if (!picked)
            {
                ClaimTarget(usedNames, folder, SoundStem(file, take, entryName), SoundExtension(file, request.Format, targetLufs));
                continue;
            }
            progress($"Exporting {++done} of {total}: {entry.Name}" + (entry.Shelf.IsSound() ? "" : $" {file.Kind}"));
            var source = library.FilePath(entry.Id, file.File);
            Directory.CreateDirectory(folder);
            if (!entry.Shelf.IsSound())
                ExportMap(source, file, request, folder, entryName, usedNames);
            else if (ExportSound(source, file, take, request.Format, targetLufs, folder, entryName, usedNames) is { } missed)
                capped.Add(missed);
        }
        return new ExportResult(total, capped);
    }

    // ====================
    // Internal Helpers
    // ====================
    static void ExportMap(string source, EntryFile map, ExportRequest request, string folder, string entryName, HashSet<string> usedNames)
    {
        var (width, height) = request.MaxSide > 0 ? ImageCodec.FitWithin(map.Width, map.Height, request.MaxSide) : (map.Width, map.Height);
        bool fullSize = width == map.Width && height == map.Height;
        var sourceExt = Path.GetExtension(map.File).ToLowerInvariant();
        var ext = request.Format switch
        {
            ExportFormat.Png => ".png",
            ExportFormat.Jpg => sourceExt is ".jpg" or ".jpeg" ? sourceExt : ".jpg",
            ExportFormat.Source => fullSize || ImageCodec.WritableExtensions.Contains(sourceExt) ? sourceExt : ".png",
            _ => throw new ArgumentException($"{request.Format} isn't an image format"),
        };
        var stem = $"{entryName}_{map.Kind}" + (request.MaxSide > 0 ? $"_{Math.Max(width, height)}" : "");
        var target = ClaimTarget(usedNames, folder, stem, ext);

        if (fullSize && ext == sourceExt)
        {
            File.Copy(source, target, true);
            return;
        }
        var pixels = ImageCodec.Load(source);
        if (!fullSize)
            pixels = ImageCodec.Resize(pixels, width, height, ImageCodec.SpaceOf(map.Kind));
        ImageCodec.Save(pixels, target);
    }

    // Returns the sound when the peak ceiling left it below the target, otherwise null
    static CappedSound? ExportSound(string source, EntryFile sound, int take, ExportFormat format, double? targetLufs, string folder, string entryName, HashSet<string> usedNames)
    {
        var sourceExt = Path.GetExtension(sound.File).ToLowerInvariant();
        var ext = SoundExtension(sound, format, targetLufs);
        var target = ClaimTarget(usedNames, folder, SoundStem(sound, take, entryName), ext);

        if (targetLufs is null && ext == sourceExt && (format == ExportFormat.Source || !AudioCodec.NeedsConversion(source)))
        {
            File.Copy(source, target, true);
            return null;
        }
        var samples = AudioCodec.LimitRate(AudioCodec.Decode(source));
        CappedSound? capped = null;
        if (targetLufs is { } lufs)
        {
            (samples, double reached, bool isCapped) = Loudness.Level(samples, lufs);
            if (isCapped)
                capped = new CappedSound(Path.GetFileNameWithoutExtension(target), reached);
        }
        if (ext == ".wav")
            AudioCodec.WriteWav(samples, target);
        else
            AudioCodec.WriteOgg(samples, target);
        return capped;
    }

    // A take is named by its place in the entry; a labeled music file by its label's words
    static string SoundStem(EntryFile sound, int take, string entryName) =>
        sound.Label.Length > 0 ? $"{entryName}_{string.Join('_', FileNames.Words(sound.Label))}" : $"{entryName}_{take}";

    // A leveled MP3 kept in its own format becomes WAV, since MP3 can't be written
    static string SoundExtension(EntryFile sound, ExportFormat format, double? targetLufs)
    {
        var sourceExt = Path.GetExtension(sound.File).ToLowerInvariant();
        return format switch
        {
            ExportFormat.Source => sourceExt == ".mp3" && targetLufs is not null ? ".wav" : sourceExt,
            ExportFormat.Wav => ".wav",
            ExportFormat.Ogg => ".ogg",
            _ => throw new ArgumentException($"{format} isn't a sound format"),
        };
    }

    // The path for the file, numbered from 2 when an earlier export in this run took the name
    static string ClaimTarget(HashSet<string> usedNames, string folder, string stem, string ext)
    {
        var target = Path.Combine(folder, stem + ext);
        for (int n = 2; !usedNames.Add(target); n++)
            target = Path.Combine(folder, $"{stem}_{n}{ext}");
        return target;
    }
}
