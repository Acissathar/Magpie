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

/// <summary>What to export: which entries and map kinds (empty means all; sounds ignore it), the longest side in pixels (0 keeps full size; sounds ignore it), the format and the folder.</summary>
public sealed record ExportRequest(List<string> EntryIds, List<MapKind> Kinds, int MaxSide, ExportFormat Format, string OutputFolder);

/// <summary>Writes copies of library files into an output folder, one subfolder per entry: maps shrunk to a chosen size, sounds converted to WAV or OGG.</summary>
public static class Exporter
{
    // ====================
    // Public Methods
    // ====================
    /// <summary>Exports the request and returns how many files were written. Files with the same names in the output folder are replaced.</summary>
    public static int Export(Library library, ExportRequest request, Action<string> progress)
    {
        var jobs = request.EntryIds.Select(library.Get)
            .SelectMany(entry => entry.Files
                .Select((file, index) => (Entry: entry, File: file, Take: index + 1))
                .Where(job => job.Entry.Shelf.IsSound() || request.Kinds.Count == 0 || request.Kinds.Contains(job.File.Kind)))
            .ToList();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int done = 0;
        foreach (var (entry, file, take) in jobs)
        {
            progress($"Exporting {++done} of {jobs.Count}: {entry.Name}" + (entry.Shelf.IsSound() ? "" : $" {file.Kind}"));
            var source = library.FilePath(entry.Id, file.File);
            var entryName = FileNames.SafeFileName(entry.Name);
            var folder = Path.Combine(request.OutputFolder, entryName);
            Directory.CreateDirectory(folder);
            if (entry.Shelf.IsSound())
                ExportSound(source, file, take, request.Format, folder, entryName, usedNames);
            else
                ExportMap(source, file, request, folder, entryName, usedNames);
        }
        return jobs.Count;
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

    // A take is named by its place in the entry; a labeled music file by its label's words
    static void ExportSound(string source, EntryFile sound, int take, ExportFormat format, string folder, string entryName, HashSet<string> usedNames)
    {
        var sourceExt = Path.GetExtension(sound.File).ToLowerInvariant();
        var ext = format switch
        {
            ExportFormat.Source => sourceExt,
            ExportFormat.Wav => ".wav",
            ExportFormat.Ogg => ".ogg",
            _ => throw new ArgumentException($"{format} isn't a sound format"),
        };
        var stem = sound.Label.Length > 0 ? $"{entryName}_{string.Join('_', FileNames.Words(sound.Label))}" : $"{entryName}_{take}";
        var target = ClaimTarget(usedNames, folder, stem, ext);

        if (ext == sourceExt && (format == ExportFormat.Source || !AudioCodec.NeedsConversion(source)))
        {
            File.Copy(source, target, true);
            return;
        }
        var samples = AudioCodec.LimitRate(AudioCodec.Decode(source));
        if (ext == ".wav")
            AudioCodec.WriteWav(samples, target);
        else
            AudioCodec.WriteOgg(samples, target);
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
