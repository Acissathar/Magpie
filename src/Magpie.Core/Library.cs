using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

namespace Magpie.Core;

/// <summary>The library on disk: one folder per entry under entries\, holding its files, entry.json and small thumbnails.</summary>
public sealed class Library
{
    // ====================
    // Constants
    // ====================
    public const string ThumbFolder = ".thumbs";
    const string PreviewFolder = ".preview";
    const string EntryJsonName = "entry.json";
    const int SharingViolation = unchecked((int)0x80070020);
    const int LockViolation = unchecked((int)0x80070021);

    // ====================
    // Properties
    // ====================
    public string Root { get; }
    public string EntriesFolder => Path.Combine(Root, "entries");

    // ====================
    // Fields
    // ====================
    readonly Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
    readonly Lock gate = new();
    // Thumbnail paths that could not be made, so a save does not decode the same unreadable file again; a rename or kind change forgets the file
    readonly HashSet<string> failedThumbs = new(StringComparer.OrdinalIgnoreCase);

    // ====================
    // Constructor
    // ====================
    /// <summary>Opens the library at root, creating its folders when missing, and reads every entry.json in parallel. A line for each entry that can't be read is added to problems. progress gets the entries read so far and the total after each one, from whichever thread read it, so calls can overlap.</summary>
    public Library(string root, List<string> problems, Action<int, int> progress)
    {
        Root = root;
        Directory.CreateDirectory(EntriesFolder);
        var folders = Directory.GetDirectories(EntriesFolder);
        // Each read fills its own slot, so the entries and problem lines keep the folders' order whichever read finishes first
        var read = new (Entry? Entry, string? Problem)[folders.Length];
        int done = 0;
        Parallel.For(0, folders.Length, i =>
        {
            read[i] = ReadEntry(folders[i]);
            progress(Interlocked.Increment(ref done), folders.Length);
        });
        foreach (var (entry, problem) in read)
        {
            if (entry != null)
                entries[entry.Id] = entry;
            if (problem != null)
                problems.Add(problem);
        }
    }

    // ====================
    // Public Methods
    // ====================
    public List<Entry> All()
    {
        lock (gate)
            return entries.Values.ToList();
    }

    /// <summary>The entry's folder; the id is not checked.</summary>
    public string FolderOf(string id) => Path.Combine(EntriesFolder, id);

    /// <summary>The path of a file inside the entry's folder.</summary>
    public string FilePath(string id, string file) => Path.Combine(FolderOf(id), file);

    /// <summary>Where the small thumbnail of an entry's file is saved; the file may not exist.</summary>
    public string ThumbPath(string id, string file) => Path.Combine(FolderOf(id), ThumbFolder, file + ".jpg");

    /// <summary>Creates an entry from the given files, moved or copied into the library. Each source path that made it in is added to landed with the id of the entry it went into; after a failure the entry keeps the files that made it in. Throws before anything moves when a file is a sound on the textures shelf or an image on a sound shelf.</summary>
    public Entry Add(EntryDetails details, List<AddedFile> files, bool move, List<LandedFile> landed, Action<string> progress)
    {
        lock (gate)
        {
            RequireFilesFit(details.Shelf, files);
            var id = FileNames.Slug(details.Name);
            for (int n = 2; entries.ContainsKey(id) || Directory.Exists(FolderOf(id)); n++)
                id = FileNames.Slug(details.Name) + "-" + n;
            Directory.CreateDirectory(FolderOf(id));
            var entry = new Entry { Id = id, Added = DateTime.Now };
            Apply(entry, details);
            try
            {
                ImportFiles(entry, files, move, landed, progress);
            }
            finally
            {
                if (entry.Files.Count > 0)
                {
                    entries[id] = entry;
                    // Saves a file listed before a later step of its import failed
                    Write(entry);
                }
                else
                {
                    // Nothing landed, so the folder holds no files
                    Directory.Delete(FolderOf(id), true);
                }
            }
            return entry;
        }
    }

    /// <summary>Moves or copies more files into an existing entry; see Add.</summary>
    public Entry AddFiles(string id, List<AddedFile> files, bool move, List<LandedFile> landed, Action<string> progress)
    {
        lock (gate)
        {
            var entry = Get(id);
            RequireFilesFit(entry.Shelf, files);
            try
            {
                ImportFiles(entry, files, move, landed, progress);
            }
            finally
            {
                // Saves a file listed before a later step of its import failed
                Write(entry);
            }
            return entry;
        }
    }

    /// <summary>Saves edited details and map kinds, sends the removed files to the Recycle Bin, and renames files to match. File names the entry no longer has are ignored, since a save can carry names from before a rename. Throws before saving anything when the shelf would change between textures and a sound shelf. The thumbnails a kind change or a failed rename leaves missing are made by MakeMissingThumbs.</summary>
    public Entry Update(string id, EntryDetails details, Dictionary<string, MapKind> mapKinds, List<string> removed)
    {
        lock (gate)
        {
            var entry = Get(id);
            if (details.Shelf.IsSound() != entry.Shelf.IsSound())
                throw new InvalidOperationException($"{entry.Name} can't move between sounds and textures.");
            Apply(entry, details);
            try
            {
                foreach (var file in entry.Files.Where(f => removed.Contains(f.File, StringComparer.OrdinalIgnoreCase)).ToList())
                    RemoveFile(entry, file);
                foreach (var file in entry.Files)
                {
                    if (!mapKinds.TryGetValue(file.File, out var kind))
                        continue;
                    // A color map shrinks in linear light and a normal map renormalizes, so a new kind can need new thumbnails
                    if (ImageCodec.SpaceOf(kind) != ImageCodec.SpaceOf(file.Kind))
                        DeleteIfPresent(ThumbPath(entry.Id, file.File));
                    if (kind != file.Kind)
                        failedThumbs.Remove(ThumbPath(entry.Id, file.File));
                    file.Kind = kind;
                }
                RenameFiles(entry);
                DeletePreviews(entry.Id);
            }
            finally
            {
                Write(entry);
            }
            return entry;
        }
    }

    /// <summary>Replaces tag from with tag to, already cleaned by the caller, on every entry that has it, on both sides, and returns how many entries changed. An entry that already has to keeps one copy. Only entry.json is written; after a failed write, the entries before the failure keep to, and the failing entry and the rest keep from.</summary>
    public int RenameTag(string from, string to)
    {
        lock (gate)
        {
            int changed = 0;
            foreach (var entry in entries.Values.Where(e => e.Tags.Contains(from)))
            {
                var before = entry.Tags;
                entry.Tags = before.Select(t => t == from ? to : t).Distinct().Order().ToList();
                try
                {
                    Write(entry);
                }
                catch
                {
                    entry.Tags = before;
                    throw;
                }
                changed++;
            }
            return changed;
        }
    }

    /// <summary>The tag as the library keeps it: trimmed and lowercase.</summary>
    public static string CleanTag(string tag) => tag.Trim().ToLowerInvariant();

    /// <summary>Sends the entry's whole folder to the Recycle Bin.</summary>
    public void Delete(string id)
    {
        lock (gate)
        {
            var entry = Get(id);
            FileSystem.DeleteDirectory(FolderOf(id), UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            entries.Remove(id);
            foreach (var file in entry.Files)
                failedThumbs.Remove(ThumbPath(id, file.File));
        }
    }

    /// <summary>Makes each texture map's missing thumbnail and returns whether it made any; the maps are read outside the lock, so the library stays free while a large map decodes. A map that can't be read is passed over until it is renamed, and one another program holds is tried again by the next call.</summary>
    public bool MakeMissingThumbs(string id)
    {
        List<(EntryFile File, string Name, MapKind Kind)> missing;
        lock (gate)
        {
            if (!entries.TryGetValue(id, out var entry) || entry.Shelf.IsSound())
                return false;
            missing = entry.Files.Where(f => !File.Exists(ThumbPath(id, f.File)) && !failedThumbs.Contains(ThumbPath(id, f.File))).Select(f => (f, f.File, f.Kind)).ToList();
        }
        bool isMade = false;
        foreach (var (file, name, kind) in missing)
        {
            Pixels? thumb = null;
            Exception? error = null;
            try
            {
                thumb = ImageCodec.LoadThumb(FilePath(id, name), kind);
            }
            catch (Exception ex) when (IsThumbError(ex))
            {
                error = ex;
            }
            lock (gate)
            {
                // A save meanwhile can remove the map, rename it or change its kind; the call after that save makes its thumbnail
                var thumbPath = ThumbPath(id, name);
                if (!entries.TryGetValue(id, out var entry) || !entry.Files.Contains(file) || file.File != name || file.Kind != kind || File.Exists(thumbPath))
                    continue;
                try
                {
                    if (thumb is { } made)
                    {
                        ImageCodec.Save(made, PrepareThumbPath(id, name));
                        isMade = true;
                    }
                }
                catch (Exception ex) when (IsThumbError(ex))
                {
                    error = ex;
                }
                if (error != null && !IsHeldOpen(error))
                    failedThumbs.Add(thumbPath);
            }
        }
        return isMade;
    }

    /// <summary>A duplicate finder that knows every file in the library as it is now, noting which entry holds each.</summary>
    public DuplicateFinder NewDuplicateFinder()
    {
        var finder = new DuplicateFinder();
        lock (gate)
            foreach (var entry in entries.Values)
                foreach (var file in entry.Files)
                    finder.Add(FilePath(entry.Id, file.File), file.Bytes, $"Already in {entry.Name}");
        return finder;
    }

    /// <summary>The entry with this id; throws KeyNotFoundException when there is none.</summary>
    public Entry Get(string id)
    {
        lock (gate)
            return entries.TryGetValue(id, out var entry) ? entry : throw new KeyNotFoundException($"No entry with id {id}.");
    }

    // ====================
    // Internal Helpers
    // ====================
    // The entry in the folder; neither an entry nor a problem for a folder with no files; a problem line when entry.json can't be read
    static (Entry? Entry, string? Problem) ReadEntry(string folder)
    {
        try
        {
            var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(Path.Combine(folder, EntryJsonName)), Json.Options);
            if (entry == null)
                throw new InvalidDataException("Empty entry file");
            entry.Id = Path.GetFileName(folder);
            return (entry, null);
        }
        // A folder with no files is left from an import stopped before its first file landed
        catch (FileNotFoundException) when (!Directory.EnumerateFiles(folder, "*", System.IO.SearchOption.AllDirectories).Any())
        {
            return (null, null);
        }
        catch (Exception ex)
        {
            return (null, $"Skipped {folder}: its {EntryJsonName} can't be read ({ex.Message})");
        }
    }

    static void RequireFilesFit(Shelf shelf, List<AddedFile> files)
    {
        foreach (var (path, _, _) in files)
            if (AudioCodec.IsSound(path) != shelf.IsSound())
                throw new InvalidDataException($"{Path.GetFileName(path)} can't go into a {(shelf.IsSound() ? "sound" : "texture")}.");
    }

    static void Apply(Entry entry, EntryDetails details)
    {
        entry.Shelf = details.Shelf;
        entry.Name = details.Name.Trim().Length > 0 ? details.Name.Trim() : details.Shelf.IsSound() ? "Sound" : "Texture";
        entry.Tags = details.Tags.Select(CleanTag).Where(t => t.Length > 0).Distinct().Order().ToList();
        entry.Notes = details.Notes;
        entry.License = details.License;
    }

    // A file is decoded and measured (by the planner, when it was planned) before it leaves its source and nothing that can throw runs between landing and listing, so a failure never strands a moved file; the app closing partway strands at most the file it was moving
    void ImportFiles(Entry entry, List<AddedFile> files, bool move, List<LandedFile> landed, Action<string> progress)
    {
        var folder = FolderOf(entry.Id);
        bool isSound = entry.Shelf.IsSound();
        int done = 0;
        foreach (var file in files)
        {
            var (source, requestedKind, label) = file;
            // Moving a file out of another entry would break that entry
            bool moving = move && !IsInside(source);
            progress($"{(moving ? "Moving" : "Copying")} {++done} of {files.Count}: {Path.GetFileName(source)}");
            var kind = isSound ? MapKind.Other : requestedKind;
            // A planned map unchanged since keeps its size, and its preview stands in for the thumbnail when the kind still averages the same way and the preview is still there
            var sourceInfo = new FileInfo(source);
            var preview = isSound || file.Preview?.Matches(sourceInfo) != true ? null : file.Preview;
            var (width, height) = isSound ? (0, 0) : preview != null ? (preview.Width, preview.Height) : ImageCodec.ReadSize(source);
            var previewThumbPath = preview != null && preview.Space == ImageCodec.SpaceOf(kind) && File.Exists(preview.Path) ? preview.Path : null;
            var thumb = isSound || previewThumbPath != null ? null : ImageCodec.LoadThumb(source, kind);
            var fileName = NextFree(LibraryFileName(entry, entry.Files.Count + 1, kind, label, source), c => File.Exists(Path.Combine(folder, c)));
            var added = new EntryFile { File = fileName, Kind = kind, Width = width, Height = height, Seconds = isSound ? AudioCodec.Seconds(source) : 0, Label = label, Bytes = sourceInfo.Length };
            var target = Path.Combine(folder, fileName);
            if (moving)
                File.Move(source, target);
            else
                File.Copy(source, target);
            // A new list each time, so a reader on another thread sees a whole one
            entry.Files = [.. entry.Files, added];
            landed.Add(new LandedFile(source, entry.Id));
            // Files copied off a disc keep the read-only flag, which blocks later deletes
            File.SetAttributes(target, File.GetAttributes(target) & ~FileAttributes.ReadOnly);
            if (thumb != null)
                ImageCodec.Save(thumb, PrepareThumbPath(entry.Id, fileName));
            else if (previewThumbPath != null)
                SafeFile.Write(PrepareThumbPath(entry.Id, fileName), temp => File.Copy(previewThumbPath, temp, true), 1);
            Write(entry);
        }
    }

    // The thumbnail's path, with the folder it goes in made
    string PrepareThumbPath(string id, string file)
    {
        Directory.CreateDirectory(Path.Combine(FolderOf(id), ThumbFolder));
        return ThumbPath(id, file);
    }

    bool IsInside(string path) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    void RemoveFile(Entry entry, EntryFile file)
    {
        Recycle(FilePath(entry.Id, file.File));
        entry.Files.Remove(file);
        failedThumbs.Remove(ThumbPath(entry.Id, file.File));
        DeleteIfPresent(ThumbPath(entry.Id, file.File));
    }

    // A map that can't be read or a thumbnail that can't be written; neither fails the save that asked for it
    static bool IsThumbError(Exception ex) => ex is InvalidDataException or IOException or UnauthorizedAccessException;

    // A file another program holds open fails with a sharing or lock violation, which the decoder wraps; a missing, denied or broken file fails the same way every time
    static bool IsHeldOpen(Exception ex) => (ex.InnerException ?? ex).HResult is SharingViolation or LockViolation;

    // A .preview folder holds unused JPG copies of TIF and PSD maps, so a save deletes it; a file another program holds leaves it for the next save
    void DeletePreviews(string id)
    {
        var folder = Path.Combine(FolderOf(id), PreviewFolder);
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // Library files read the same in Explorer as in the app, in snake_case: a texture's maps by kind, such as brick_wall_02_normal.png; a sound's takes by position, such as snake_crawling_1.wav; a music track's files by label, such as credits_orchestral_loop.wav
    static string LibraryFileName(Entry entry, int position, MapKind kind, string label, string sourceFile)
    {
        var part = entry.Shelf.IsSound() ? (label.Length > 0 ? FileNames.Snake(label) : position.ToString()) : FileNames.Snake(kind.ToString());
        return $"{FileNames.Snake(entry.Name)}_{part}{Path.GetExtension(sourceFile).ToLowerInvariant()}";
    }

    // A second map of the same kind gets a number, such as brick_wall_02_color_2.jpg
    static string NextFree(string name, Func<string, bool> isTaken)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        var candidate = name;
        for (int n = 2; isTaken(candidate); n++)
            candidate = $"{stem}_{n}{ext}";
        return candidate;
    }

    // A file whose new name another file still holds, as when two maps swap kinds, steps through a temporary name; the rest move straight there
    void RenameFiles(Entry entry)
    {
        var folder = FolderOf(entry.Id);
        bool IsListed(string name, EntryFile? except) => entry.Files.Any(f => f != except && f.File.Equals(name, StringComparison.OrdinalIgnoreCase));
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wanted = new List<(EntryFile File, string Name)>();
        for (int i = 0; i < entry.Files.Count; i++)
        {
            var file = entry.Files[i];
            // Steps around a stray file the entry doesn't list
            var name = NextFree(LibraryFileName(entry, i + 1, file.Kind, file.Label, file.File), c => taken.Contains(c) || File.Exists(Path.Combine(folder, c)) && !IsListed(c, null));
            taken.Add(name);
            if (name != file.File)
                wanted.Add((file, name));
        }
        var blocked = wanted.Where(w => IsListed(w.Name, w.File)).ToList();
        foreach (var (file, _) in blocked)
            RenameFile(entry.Id, file, $"~renaming-{Guid.NewGuid():N}{Path.GetExtension(file.File)}");
        // Direct moves first, so a blocked file's name is free by the time it moves
        foreach (var (file, name) in wanted.Except(blocked).Concat(blocked))
            RenameFile(entry.Id, file, name);
    }

    // The file moves first and is listed straight after, so entry.json never points at a missing file and a held file keeps its thumbnail
    void RenameFile(string id, EntryFile file, string name)
    {
        var oldName = file.File;
        File.Move(FilePath(id, oldName), FilePath(id, name));
        file.File = name;
        failedThumbs.Remove(ThumbPath(id, oldName));
        MoveAlong(ThumbPath(id, oldName), ThumbPath(id, name));
    }

    // A thumbnail follows its file; a file without one doesn't take over one an earlier failure left at its new name
    static void MoveAlong(string from, string to)
    {
        if (File.Exists(from))
            File.Move(from, to, true);
        else
            DeleteIfPresent(to);
    }

    void Write(Entry entry) => SafeFile.WriteText(FilePath(entry.Id, EntryJsonName), JsonSerializer.Serialize(entry, Json.Options), SafeFile.LockedFileAttempts);

    static void Recycle(string path)
    {
        if (File.Exists(path))
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
    }

    static void DeleteIfPresent(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }
}
