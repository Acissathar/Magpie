// Headless checks for Magpie.Core: file name parsing, shrinking, an import/export/edit/delete round trip, and sound, music track and export checks in a temporary library.
// Usage: dotnet run --file tools/check-core.cs -- <folder with sample images (needs a .jpg, a .tif and a .psd) and an audio subfolder of sample sounds>
#:project ../src/Magpie.Core/Magpie.Core.csproj
#:property TargetFramework=net11.0-windows
#:property PublishAot=false
#:property NoWarn=$(NoWarn);CA2266
#:include harness.cs
using Magpie.Core;
using NVorbis;
using static Harness;

// ====================
// File names
// ====================
(string Name, MapKind? Kind) Parse(string file)
{
    var words = FileNames.Words(Path.GetFileNameWithoutExtension(file));
    var kind = FileNames.KindOf(words, out int index);
    return (FileNames.DisplayName(FileNames.NameWords(words, index)), kind);
}
Check(Parse("Bricks076C_2K-JPG_NormalGL.jpg") == ("Bricks 076C", MapKind.Normal), "ambientCG name and kind");
Check(Parse("GraffitiWall01_Opacity.jpg") == ("Graffiti Wall 01", MapKind.Opacity), "letters split from digits");
Check(Parse("brick_wall_02_diff_2k.jpg") == ("Brick Wall 02", MapKind.Color), "Poly Haven name and kind");
Check(Parse("rusty_metal_02_rough_4k.png") == ("Rusty Metal 02", MapKind.Roughness), "last kind word wins over 'metal'");
Check(Parse("WoodFloorAmbientOcclusion.png").Kind == MapKind.AmbientOcclusion, "camelCase split");
Check(Parse("painted_autumn01.jpg") == ("Painted Autumn 01", null), "no kind word");
Check(FileNames.Slug("BrickWall 02") == "brick-wall-02", "a camelCase name splits into hyphen-separated words in its id");
Check(FileNames.TagWords(["Rusty", "Metal", "02", "Bricks076C"]).SequenceEqual(["rusty", "bricks"]), "tag words drop kind words and digits");
Check(ImportPlanner.ColorName((0.45, 0.3, 0.2)) == "brown" && ImportPlanner.ColorName((0.5, 0.5, 0.52)) == "gray", "color names");

// ====================
// Shrinking
// ====================
var normals = new Pixels(2, 1, [255, 128, 255, 255, 128, 255, 128, 255]);
var n = ImageCodec.Resize(normals, 1, 1, SampleSpace.Normal);
double len = Math.Sqrt(Math.Pow(n.Bgra[0] / 127.5 - 1, 2) + Math.Pow(n.Bgra[1] / 127.5 - 1, 2) + Math.Pow(n.Bgra[2] / 127.5 - 1, 2));
Check(Math.Abs(len - 1) < 0.02, $"averaged normal is unit length ({len:F3})");
var grays = new Pixels(2, 1, [0, 0, 0, 255, 255, 255, 255, 255]);
Check(ImageCodec.Resize(grays, 1, 1, SampleSpace.Srgb).Bgra[0] == 188, "black and white average to sRGB 188");
Check(ImageCodec.Resize(grays, 1, 1, SampleSpace.Data).Bgra[0] == 128, "data averages as stored");
Check(ImageCodec.FitWithin(1000, 750, 512) == (512, 384) && ImageCodec.FitWithin(256, 256, 512) == (256, 256), "fit keeps aspect, never grows");

// ====================
// Round trip
// ====================
var samples = args[0];
string Find(string ext) => Directory.EnumerateFiles(samples, "*" + ext, SearchOption.AllDirectories).First();
var root = Path.Combine(Path.GetTempPath(), "magpie-check-" + Guid.NewGuid().ToString("N")[..8]);
var skipped = new List<string>();
var files = new[] { Find(".jpg"), Find(".tif"), Find(".psd") };
var plan = ImportPlanner.Plan(files, Path.Combine(root, "plan"), new DuplicateFinder(), _ => { }, skipped);
Check(skipped.Count == 0 && plan.Sum(g => g.Files.Count) == 3, $"planner reads jpg, tif, psd ({plan.Count} groups, {skipped.Count} skipped)");

foreach (var file in files)
{
    var full = ImageCodec.Load(file);
    var name = Path.GetFileName(file);
    Check(ImageCodec.ReadSize(file) == (full.Width, full.Height), $"size probe matches the full decode of {name} ({full.Width} x {full.Height})");
    var scaled = ImageCodec.LoadScaled(file, 64, SampleSpace.Srgb);
    Check((scaled.Width, scaled.Height) == ImageCodec.FitWithin(full.Width, full.Height, 64) && scaled.Bgra.Length == scaled.Width * scaled.Height * 4, $"scaled load of {name} is {scaled.Width} x {scaled.Height}");
    var untouched = ImageCodec.LoadScaled(file, 100000, SampleSpace.Srgb);
    Check((untouched.Width, untouched.Height) == (full.Width, full.Height), $"scaled load never enlarges {name}");
}
Check(Throws(() => ImageCodec.ReadSize(Path.Combine(root, "missing.png"))), "size probe of a missing file throws");

// The stream every image read opens lets a rename and a delete through, as autosave does while a decode holds the file
var heldImage = Path.Combine(root, "held.jpg");
File.Copy(files[0], heldImage);
using (var heldStream = ImageCodec.OpenShared(heldImage))
{
    var movedImage = heldImage + ".moved";
    File.Move(heldImage, movedImage);
    File.Delete(movedImage);
    Check(!File.Exists(movedImage) && heldStream.ReadByte() >= 0, "an image can be renamed and deleted while a read holds it");
}

var library = new Library(Path.Combine(root, "lib"), new List<string>(), (_, _) => { });
var entry = library.Add(new EntryDetails("Check Set", ["b", "A", "a"], "notes here", new LicenseInfo { Name = "CC0" }, Shelf.Textures),
    plan.SelectMany(g => g.Files).Select(f => f.ToAddedFile()).ToList(), false, [], _ => { });
Check(files.All(File.Exists), "copying leaves the originals in place");
Check(entry.Files.Count == 3 && entry.Tags.SequenceEqual(["a", "b"]), "entry has three maps and clean tags");
var folder = library.FolderOf(entry.Id);
Check(entry.Files.All(m => File.Exists(Path.Combine(folder, Library.ThumbFolder, m.File + ".jpg"))), "every map has a thumbnail");
Check(!Directory.Exists(Path.Combine(folder, ".preview")), "an import writes no preview JPGs, even for tif and psd");
var again = library.Add(new EntryDetails("Check Set", [], "", new LicenseInfo(), Shelf.Textures), [new AddedFile(files[0], MapKind.Color, "")], false, [], _ => { });
Check(again.Id != entry.Id, $"second entry with the same name gets its own folder ({again.Id})");

// ====================
// Moving
// ====================
// Moves scratch copies only: the sample folder is never touched
var loose = Path.Combine(root, "loose");
Directory.CreateDirectory(loose);
var moving = files.Select(f => Path.Combine(loose, Path.GetFileName(f))).ToList();
for (int i = 0; i < files.Length; i++)
    File.Copy(files[i], moving[i]);
File.SetAttributes(moving[0], FileAttributes.ReadOnly);
var landed = new List<LandedFile>();
var moved = library.Add(new EntryDetails("Moved", [], "", new LicenseInfo(), Shelf.Textures), moving.Select(p => new AddedFile(p, MapKind.Color, "")).ToList(), true, landed, _ => { });
Check(moving.All(p => !File.Exists(p)) && landed.Count == 3 && moved.Files.Count == 3, "moving takes the originals out of their folder");
Check(moved.Files.All(m => !File.GetAttributes(library.FilePath(moved.Id, m.File)).HasFlag(FileAttributes.ReadOnly)), "library files are never read-only");

var inLibrary = library.FilePath(moved.Id, moved.Files[0].File);
library.AddFiles(again.Id, [new AddedFile(inLibrary, MapKind.Color, "")], true, [], _ => { });
Check(File.Exists(inLibrary), "a file already in the library is copied, not moved");
// A reader holding entry.json for a moment only delays the save
int againCount = library.Get(again.Id).Files.Count;
var jsonReader = new FileStream(library.FilePath(again.Id, "entry.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
var releaseReader = Task.Delay(250).ContinueWith(_ => jsonReader.Dispose());
bool lockedThrew = Throws(() => library.AddFiles(again.Id, [new AddedFile(files[1], MapKind.Normal, "")], false, [], _ => { }));
releaseReader.Wait();
Check(!lockedThrew && new Library(library.Root, [], (_, _) => { }).Get(again.Id).Files.Count == againCount + 1, "a save blocked for a moment by a reader goes through");

var good = Path.Combine(loose, "good.jpg");
var broken = Path.Combine(loose, "broken.png");
File.Copy(files[0], good);
File.WriteAllText(broken, "not an image");
landed.Clear();
bool threw = Throws(() => library.Add(new EntryDetails("Half", [], "", new LicenseInfo(), Shelf.Textures), [new AddedFile(good, MapKind.Color, ""), new AddedFile(broken, MapKind.Normal, "")], true, landed, _ => { }));
var half = new Library(library.Root, new List<string>(), (_, _) => { }).All().FirstOrDefault(s => s.Name == "Half");
Check(threw && half?.Files.Count == 1 && landed.SequenceEqual([new LandedFile(good, half.Id)]) && File.Exists(broken), "a failed move keeps what landed, names the entry it went into, and leaves the rest where it was");
int entryCount = library.All().Count;
Check(Throws(() => library.Add(new EntryDetails("Nothing", [], "", new LicenseInfo(), Shelf.Textures), [new AddedFile(broken, MapKind.Color, "")], true, [], _ => { }))
    && library.All().Count == entryCount && !Directory.Exists(library.FolderOf("nothing")), "an entry where nothing landed is not kept");
var stoppedFolder = Path.Combine(library.EntriesFolder, "stopped-early");
Directory.CreateDirectory(Path.Combine(stoppedFolder, Library.ThumbFolder));
var stoppedProblems = new List<string>();
new Library(library.Root, stoppedProblems, (_, _) => { });
Check(stoppedProblems.Count == 0, $"a folder left with no files by an import stopped early is passed over quietly ({string.Join("; ", stoppedProblems)})");
File.WriteAllText(Path.Combine(stoppedFolder, "stray.png"), "");
stoppedProblems.Clear();
new Library(library.Root, stoppedProblems, (_, _) => { });
Check(stoppedProblems.Count == 1, "a folder holding a file but no entry.json is still reported");
Directory.Delete(stoppedFolder, true);
// The entry files are read in parallel: the same entries and problems come out, and progress counts every folder once
var brokenFolder = Path.Combine(library.EntriesFolder, "broken-entry");
Directory.CreateDirectory(brokenFolder);
File.WriteAllText(Path.Combine(brokenFolder, "entry.json"), "not json");
var readReports = new List<(int Done, int Total)>();
var readProblems = new List<string>();
var readLibrary = new Library(library.Root, readProblems, (done, total) =>
{
    lock (readReports)
        readReports.Add((done, total));
});
int folderCount = Directory.GetDirectories(library.EntriesFolder).Length;
Check(readLibrary.All().Select(e => e.Id).Order().SequenceEqual(library.All().Select(e => e.Id).Order()), $"a parallel read finds the same {library.All().Count} entries");
Check(readProblems.Count == 1 && readProblems[0].StartsWith($"Skipped {brokenFolder}:"), "a parallel read reports the broken entry.json once");
Check(readReports.Count == folderCount && readReports.All(r => r.Total == folderCount) && readReports.Select(r => r.Done).Order().SequenceEqual(Enumerable.Range(1, folderCount)), $"progress counts every folder once, up to {folderCount}");
Directory.Delete(brokenFolder, true);
// Each progress line comes before its file, so the entry on disk then holds the files before it
var savedCounts = new List<int>();
library.Add(new EntryDetails("Step Saved", [], "", new LicenseInfo(), Shelf.Textures), files.Select(f => new AddedFile(f, MapKind.Color, "")).ToList(), false, [],
    _ => savedCounts.Add(new Library(library.Root, [], (_, _) => { }).All().FirstOrDefault(e => e.Name == "Step Saved")?.Files.Count ?? 0));
Check(savedCounts.SequenceEqual([0, 1, 2]), $"the entry is saved after each file, so the app closing partway keeps the files so far ({string.Join(", ", savedCounts)})");
string loadError = Thrown(() => ImageCodec.Load(broken))?.Message ?? "";
Check(loadError.StartsWith("Can't read broken.png:"), $"read errors name the file ({loadError})");

// ====================
// Duplicates
// ====================
var fresh = Path.Combine(loose, "fresh.png");
var twin = Path.Combine(loose, "twin.png");
ImageCodec.Save(new Pixels(2, 2, new byte[16]), fresh);
File.Copy(fresh, twin);
var dupPlan = ImportPlanner.Plan([files[0], fresh, twin], Path.Combine(root, "plan2"), library.NewDuplicateFinder(), _ => { }, []).SelectMany(g => g.Files).ToDictionary(f => f.Path);
Check(dupPlan[files[0]].Duplicate == "Already in Check Set" && dupPlan[fresh].Duplicate == null && dupPlan[twin].Duplicate == "Same as fresh.png",
    $"duplicates name the texture or earlier file ({dupPlan[files[0]].Duplicate}; {dupPlan[fresh].Duplicate}; {dupPlan[twin].Duplicate})");
// A file held open with delete access, as a decode or a sync client can, is still compared
var heldTwin = Path.Combine(loose, "held-twin.png");
File.Copy(fresh, heldTwin);
var heldFinder = new DuplicateFinder();
heldFinder.Add(heldTwin, new FileInfo(heldTwin).Length, "held");
using (new FileStream(heldTwin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.DeleteOnClose))
    Check(heldFinder.Find(fresh, new FileInfo(fresh).Length)?.Note == "held", "the duplicate check reads a file another program holds with delete sharing");

var reopened = new Library(library.Root, new List<string>(), (_, _) => { });
Check(reopened.Get(entry.Id).License.Name == "CC0" && reopened.Get(entry.Id).Notes == "notes here", "entry.json round trips");

var outFolder = Path.Combine(root, "out");
int written = Exporter.Export(library, new ExportRequest([entry.Id], [], [], 64, ExportFormat.Source, [], outFolder), _ => { }).Count;
var outputs = Directory.GetFiles(outFolder, "*", SearchOption.AllDirectories);
Check(written == 3 && outputs.Length == 3, $"export wrote three files ({string.Join(", ", outputs.Select(Path.GetFileName))})");
Check(outputs.Select(ImageCodec.Load).All(p => Math.Max(p.Width, p.Height) <= 64), "exports are 64 px or less");
Check(outputs.Any(o => o.EndsWith(".png")) && outputs.Any(o => o.EndsWith(".tif")), "psd shrinks to png, tif stays tif");
Exporter.Export(library, new ExportRequest([entry.Id], [], [], 0, ExportFormat.Source, [], Path.Combine(root, "full")), _ => { });
var fullSizes = Directory.GetFiles(Path.Combine(root, "full"), "*", SearchOption.AllDirectories).Select(f => new FileInfo(f).Length).Order();
Check(fullSizes.SequenceEqual(entry.Files.Select(m => m.Bytes).Order()), "full size export copies every map byte for byte");
Check(FileNames.SafeFileName("con") == "_con" && FileNames.SafeFileName("a:b .") == "a_b", "export folder names avoid device names, bad characters and trailing dots");

var keep = entry.Files.First(m => ImageCodec.SpaceOf(m.Kind) != ImageCodec.SpaceOf(MapKind.Height));
var thumbBefore = File.ReadAllBytes(Path.Combine(folder, Library.ThumbFolder, keep.File + ".jpg"));
library.Update(entry.Id, new EntryDetails("Renamed", ["x"], "", new LicenseInfo(), Shelf.Textures), new() { [keep.File] = MapKind.Height }, entry.Files.Where(m => m != keep).Select(m => m.File).ToList());
library.MakeMissingThumbs(entry.Id);
var edited = new Library(library.Root, new List<string>(), (_, _) => { }).Get(entry.Id);
Check(edited.Name == "Renamed" && edited.Files.Count == 1 && edited.Files[0].Kind == MapKind.Height, "update renames, changes kind, removes maps");
Check(!File.ReadAllBytes(Path.Combine(folder, Library.ThumbFolder, edited.Files[0].File + ".jpg")).SequenceEqual(thumbBefore), "a kind that shrinks differently remakes the thumbnail");
Check(Directory.GetFiles(folder).Count(f => !f.EndsWith("entry.json")) == 1, "removed map files left the folder");

// A kind change across sample spaces: the save holds the UI thread, the thumbnail is made after it off that thread; timings are printed only
var timingLibrary = new Library(Path.Combine(root, "timing-lib"), new List<string>(), (_, _) => { });
var timingEntry = timingLibrary.Add(new EntryDetails("Timing Set", [], "", new LicenseInfo(), Shelf.Textures), [new AddedFile(files[1], MapKind.Color, "")], false, [], _ => { });
var timingClock = System.Diagnostics.Stopwatch.StartNew();
timingLibrary.Update(timingEntry.Id, new EntryDetails("Timing Set", [], "", new LicenseInfo(), Shelf.Textures), new() { [timingEntry.Files[0].File] = MapKind.Roughness }, []);
Console.WriteLine($"time  Library.Update kind change Color to Roughness on {Path.GetFileName(files[1])}: {timingClock.ElapsedMilliseconds} ms");
var timingThumb = timingLibrary.ThumbPath(timingEntry.Id, timingEntry.Files[0].File);
bool thumbWasMissing = !File.Exists(timingThumb);
timingClock.Restart();
bool thumbMade = timingLibrary.MakeMissingThumbs(timingEntry.Id);
Console.WriteLine($"time  Library.MakeMissingThumbs after it: {timingClock.ElapsedMilliseconds} ms");
Check(thumbWasMissing && thumbMade && File.Exists(timingThumb) && !timingLibrary.MakeMissingThumbs(timingEntry.Id), "a kind change into another sample space leaves the thumbnail to MakeMissingThumbs, which makes it once");

// ====================
// File names
// ====================
Check(edited.Files[0].File == "renamed_height" + Path.GetExtension(keep.File) && File.Exists(Path.Combine(folder, edited.Files[0].File)), $"renaming a texture renames its files ({edited.Files[0].File})");
var dark = Path.Combine(loose, "Dark.PNG");
var light = Path.Combine(loose, "light.png");
ImageCodec.Save(new Pixels(2, 2, new byte[16]), dark);
ImageCodec.Save(new Pixels(2, 2, Enumerable.Repeat((byte)255, 16).ToArray()), light);
var swap = library.Add(new EntryDetails("Brick Wall 02", [], "", new LicenseInfo(), Shelf.Textures), [new AddedFile(dark, MapKind.Color, ""), new AddedFile(light, MapKind.AmbientOcclusion, ""), new AddedFile(dark, MapKind.Color, "")], false, [], _ => { });
var swapFolder = library.FolderOf(swap.Id);
Check(swap.Files.Select(m => m.File).SequenceEqual(["brick_wall_02_color.png", "brick_wall_02_ambient_occlusion.png", "brick_wall_02_color_2.png"]), $"imports are named texture_kind in snake_case ({string.Join(", ", swap.Files.Select(m => m.File))})");
library.Update(swap.Id, new EntryDetails("Brick Wall 02", [], "", new LicenseInfo(), Shelf.Textures), new() { ["brick_wall_02_color.png"] = MapKind.AmbientOcclusion, ["brick_wall_02_ambient_occlusion.png"] = MapKind.Color }, []);
library.MakeMissingThumbs(swap.Id);
Check(ImageCodec.Load(Path.Combine(swapFolder, "brick_wall_02_ambient_occlusion.png")).Bgra[0] == 0
    && ImageCodec.Load(Path.Combine(swapFolder, "brick_wall_02_color.png")).Bgra[0] == 255, "maps that swap kinds swap names");
Check(swap.Files.All(m => File.Exists(Path.Combine(swapFolder, Library.ThumbFolder, m.File + ".jpg"))) && Directory.GetFiles(Path.Combine(swapFolder, Library.ThumbFolder)).Length == 3, "thumbnails follow renamed files");
library.Update(swap.Id, new EntryDetails("Brick Wall 02", [], "", new LicenseInfo(), Shelf.Textures), new() { ["old_name.png"] = MapKind.Normal }, ["old_name.png"]);
Check(library.Get(swap.Id).Files.Count == 3, "a save naming files the entry no longer has removes nothing");
var oldPreviews = Path.Combine(swapFolder, ".preview");
Directory.CreateDirectory(oldPreviews);
File.WriteAllText(Path.Combine(oldPreviews, swap.Files[0].File + ".jpg"), "an old preview");
library.Update(swap.Id, new EntryDetails("Brick Wall 02", [], "", new LicenseInfo(), Shelf.Textures), new(), []);
Check(!Directory.Exists(oldPreviews), "a save deletes the entry's old .preview folder");
var stray = Path.Combine(swapFolder, "brick_wall_02_normal.png");
File.WriteAllText(stray, "not listed in entry.json");
library.Update(swap.Id, new EntryDetails("Brick Wall 02", [], "", new LicenseInfo(), Shelf.Textures), new() { ["brick_wall_02_color_2.png"] = MapKind.Normal }, []);
Check(swap.Files.Any(m => m.File == "brick_wall_02_normal_2.png") && File.ReadAllText(stray) == "not listed in entry.json", "a rename steps around a file the entry doesn't list");
var heldName = swap.Files[0].File;
bool heldThrew;
using (new FileStream(Path.Combine(swapFolder, heldName), FileMode.Open, FileAccess.Read, FileShare.Read))
    heldThrew = Throws(() => library.Update(swap.Id, new EntryDetails("Held Wall", [], "", new LicenseInfo(), Shelf.Textures), new(), []));
Check(heldThrew && swap.Files[0].File == heldName && File.Exists(library.ThumbPath(swap.Id, heldName)), "a map another program holds keeps its name and its thumbnail when a rename can't move it");
bool thumbThrew;
using (new FileStream(library.ThumbPath(swap.Id, heldName), FileMode.Open, FileAccess.Read, FileShare.Read))
    thumbThrew = Throws(() => library.Update(swap.Id, new EntryDetails("Held Wall", [], "", new LicenseInfo(), Shelf.Textures), new(), []));
library.Update(swap.Id, new EntryDetails("Held Wall", [], "", new LicenseInfo(), Shelf.Textures), new(), []);
library.MakeMissingThumbs(swap.Id);
Check(thumbThrew && swap.Files.All(m => m.File.StartsWith("held_wall_") && File.Exists(library.ThumbPath(swap.Id, m.File))), "a thumbnail held during a rename is made again by the next save");
Directory.Delete(Path.Combine(swapFolder, Library.ThumbFolder), true);
var corruptMap = Path.Combine(swapFolder, swap.Files[1].File);
var corruptBytes = File.ReadAllBytes(corruptMap);
File.WriteAllText(corruptMap, "not an image");
bool corruptThrew = Throws(() => library.Update(swap.Id, new EntryDetails("Held Wall", [], "", new LicenseInfo(), Shelf.Textures), new(), []));
library.MakeMissingThumbs(swap.Id);
Check(!corruptThrew && File.Exists(library.ThumbPath(swap.Id, swap.Files[0].File)) && !File.Exists(library.ThumbPath(swap.Id, swap.Files[1].File)), "a save remakes a missing thumbnail folder and passes over a map that can't be read");
File.WriteAllBytes(corruptMap, corruptBytes);
// A map whose thumbnail failed is not decoded again by every save, until it is renamed
library.Update(swap.Id, new EntryDetails("Held Wall", [], "", new LicenseInfo(), Shelf.Textures), new(), []);
library.MakeMissingThumbs(swap.Id);
Check(!File.Exists(library.ThumbPath(swap.Id, swap.Files[1].File)), "a map whose thumbnail failed is not tried again by the next save");
library.Update(swap.Id, new EntryDetails("Brick Wall 02", [], "", new LicenseInfo(), Shelf.Textures), new(), []);
library.MakeMissingThumbs(swap.Id);
Check(swap.Files.All(m => File.Exists(library.ThumbPath(swap.Id, m.File))), "a renamed map gets its thumbnail again");
// A map another program held while its thumbnail was made is tried again by the next save, unlike an unreadable one
var lockedMap = swap.Files[0].File;
File.Delete(library.ThumbPath(swap.Id, lockedMap));
using (new FileStream(library.FilePath(swap.Id, lockedMap), FileMode.Open, FileAccess.Read, FileShare.None))
    library.MakeMissingThumbs(swap.Id);
Check(!File.Exists(library.ThumbPath(swap.Id, lockedMap)), "a thumbnail can't be made while another program holds the map");
library.MakeMissingThumbs(swap.Id);
Check(File.Exists(library.ThumbPath(swap.Id, lockedMap)), "a map held for a moment gets its thumbnail on the next save");
var atomicPath = Path.Combine(root, "atomic.json");
SafeFile.WriteText(atomicPath, "first", 1);
SafeFile.WriteText(atomicPath, "second", 1);
Check(File.ReadAllText(atomicPath) == "second" && !File.Exists(atomicPath + ".part"), "a file written atomically is replaced whole and leaves no .part file");
var heldRead = new FileStream(atomicPath, FileMode.Open, FileAccess.Read, FileShare.None);
_ = Task.Delay(150).ContinueWith(_ => heldRead.Dispose());
string? heldText = null;
Check(Thrown(() => heldText = SafeFile.ReadAllText(atomicPath, SafeFile.LockedFileAttempts)) == null && heldText == "second", "a file another program holds for a moment is read on a later try");

library.Delete(again.Id);
Check(!Directory.Exists(library.FolderOf(again.Id)), "delete removes the folder");

// ====================
// Audio
// ====================
// Works on scratch copies only: the sample folder is never touched
var audioSamples = Path.Combine(samples, "audio");
string Scratch(string source, string folderUnderRoot, string name)
{
    var folderPath = Path.Combine(root, folderUnderRoot);
    Directory.CreateDirectory(folderPath);
    var target = Path.Combine(folderPath, name);
    File.Copy(source, target);
    return target;
}
foreach (var sample in Directory.GetFiles(audioSamples))
{
    double seconds = AudioCodec.Seconds(sample);
    Check(seconds > 0 && seconds < 10, $"{Path.GetFileName(sample)} is {seconds:F2} s long");
}
Check(AudioCodec.IsSound("a.WAV") && AudioCodec.IsSound("b.ogg") && AudioCodec.IsSound("c.mp3") && !AudioCodec.IsSound("d.jpg"), "sound extensions");
var notSound = Scratch(Path.Combine(audioSamples, "Typing_1.wav"), "bad", "broken.wav");
File.WriteAllText(notSound, "not a sound");
Check(Throws(() => AudioCodec.Seconds(notSound)), "an unreadable sound throws");

foreach (var sample in Directory.GetFiles(audioSamples))
{
    var whole = AudioCodec.Decode(sample);
    var chunk = new float[1000 * whole.Channels];
    var firstChunk = new float[chunk.Length];
    var streamed = new List<float>();
    int got;
    using (var reader = AudioCodec.Open(sample))
    {
        while ((got = reader.Read(chunk, 0)) > 0)
        {
            if (streamed.Count == 0)
                Array.Copy(chunk, firstChunk, got);
            streamed.AddRange(chunk.AsSpan(0, got));
        }
        Check(reader.SampleRate == whole.SampleRate && reader.Channels == whole.Channels, $"{Path.GetFileName(sample)} reader reports {reader.SampleRate} Hz, {reader.Channels} ch");
        reader.Rewind();
        got = reader.Read(chunk, 0);
        Check(got > 0 && chunk.AsSpan(0, got).SequenceEqual(firstChunk.AsSpan(0, got)), $"{Path.GetFileName(sample)} rewinds to the same first chunk");
    }
    Check(streamed.Count == whole.Data.Length && streamed.SequenceEqual(whole.Data), $"{Path.GetFileName(sample)} reads the same {streamed.Count} samples chunk by chunk as the whole decode");

    // A held-open sound can be renamed and deleted, as autosave does to a playing take
    var held = Scratch(sample, "held", Path.GetFileName(sample));
    using var holder = AudioCodec.Open(held);
    var renamedTo = held + ".renamed";
    File.Move(held, renamedTo);
    File.Delete(renamedTo);
    Check(!File.Exists(renamedTo) && holder.Read(chunk, 0) > 0, $"{Path.GetFileName(sample)} can be renamed and deleted while a reader holds it");
    Scratch(sample, "drop", Path.GetFileName(sample));
}
Scratch(Path.Combine(audioSamples, "05_door_open_1.mp3"), "drop", "Golem_Attack_I.mp3");
var soundSkipped = new List<string>();
var soundPlan = ImportPlanner.Plan([Path.Combine(root, "drop"), notSound], Path.Combine(root, "plan3"), new DuplicateFinder(), _ => { }, soundSkipped);
ImportGroup? GroupNamed(List<ImportGroup> groups, string name) => groups.FirstOrDefault(g => g.Name == name);
string TakeNames(ImportGroup? group) => string.Join(", ", group?.Files.Select(f => Path.GetFileName(f.Path)) ?? []);
Check(soundSkipped.SequenceEqual([notSound]), "an unreadable sound is skipped");
Check(GroupNamed(soundPlan, "Typing")?.Files.Count == 2, "numbered takes group");
Check(TakeNames(GroupNamed(soundPlan, "Footstep Simple Generic")) == "Footstep_Simple_Generic_a.ogg, Footstep_Simple_Generic_c.ogg", $"lettered pair groups in letter order ({TakeNames(GroupNamed(soundPlan, "Footstep Simple Generic"))})");
Check(GroupNamed(soundPlan, "05 Door Open")?.Files.Count == 2, "a leading number stays in the name");
Check(GroupNamed(soundPlan, "Golem Attack I")?.Files.Count == 1, "a lone lettered copy stays alone");
Check(soundPlan.Count == 4 && soundPlan.All(g => g.Shelf == Shelf.Sfx && g.Files.All(f => f.Seconds > 0 && f.Preview == null && f.Width == 0)), "sounds default to Sfx, with a length and no preview");
Check(soundPlan.All(g => g.SuggestedTags.All(t => t.Length >= 3)) && GroupNamed(soundPlan, "Typing")!.SuggestedTags.SequenceEqual(["drop", "typing"]), "sound tags come from name and folder words");

var musicPlan = ImportPlanner.Plan([Scratch(Path.Combine(audioSamples, "Footstep_Simple_Generic_a.ogg"), @"packs\Music", "Footstep_Simple_Generic_a.ogg")], Path.Combine(root, "plan4"), new DuplicateFinder(), _ => { }, []);
Check(musicPlan.Count == 1 && musicPlan[0].Shelf == Shelf.Music, "a sound under a Music folder guesses Music");

var licenseText = "Free to use with credit.";
Scratch(Path.Combine(audioSamples, "Typing_1.wav"), @"pack-a\sub\deeper", "Typing_1.wav");
Scratch(Path.Combine(audioSamples, "Typing_2.wav"), @"pack-a\sub\deeper", "Typing_2.wav");
Scratch(files[0], @"pack-a\sub", Path.GetFileName(files[0]));
File.WriteAllText(Path.Combine(root, "pack-a", "LICENSING.txt"), licenseText);
var licenseSkipped = new List<string>();
var licensePlan = ImportPlanner.Plan([Path.Combine(root, "pack-a")], Path.Combine(root, "plan5"), new DuplicateFinder(), _ => { }, licenseSkipped);
Check(licensePlan.Count == 2 && licensePlan.All(g => g.License.Text == licenseText), "a license file in a parent folder fills the license of sounds and textures");
Check(licenseSkipped.Count == 0, "license files are not reported as skipped");

var soundDetails = new EntryDetails("Typing", [], "", new LicenseInfo(), Shelf.Sfx);
var typing = GroupNamed(soundPlan, "Typing")!;
var typingEntry = library.Add(soundDetails, typing.Files.Select(f => new AddedFile(f.Path, f.Kind, f.Label)).ToList(), false, [], _ => { });
var typingFolder = library.FolderOf(typingEntry.Id);
Check(typingEntry.Files.Select(f => f.File).SequenceEqual(["typing_1.wav", "typing_2.wav"]) && typingEntry.Files.All(f => f.Seconds > 0 && File.Exists(Path.Combine(typingFolder, f.File))), $"library takes are named typing_1.wav, typing_2.wav ({string.Join(", ", typingEntry.Files.Select(f => f.File))})");
Check(!Directory.Exists(Path.Combine(typingFolder, Library.ThumbFolder)), "sounds get no thumbnails");
library.Update(typingEntry.Id, soundDetails with { Name = "Keys" }, [], []);
Check(library.Get(typingEntry.Id).Files.Select(f => f.File).SequenceEqual(["keys_1.wav", "keys_2.wav"]) && File.Exists(Path.Combine(typingFolder, "keys_2.wav")), "renaming a sound renames its takes");
library.Update(typingEntry.Id, soundDetails with { Name = "Keys", Shelf = Shelf.Music }, [], []);
Check(new Library(library.Root, new List<string>(), (_, _) => { }).Get(typingEntry.Id).Shelf == Shelf.Music, "a sound changes between Music and Sfx");
Check(Throws(() => library.Update(typingEntry.Id, soundDetails with { Name = "Keys", Shelf = Shelf.Textures }, [], [])) && library.Get(typingEntry.Id).Shelf == Shelf.Music, "a sound can't move to Textures");
Check(Throws(() => library.Update(swap.Id, new EntryDetails("Brick Wall 02", [], "", new LicenseInfo(), Shelf.Music), [], [])) && library.Get(swap.Id).Shelf == Shelf.Textures, "a texture can't move to Music");
int beforeBad = library.All().Count;
Check(Throws(() => library.Add(new EntryDetails("Image Sound", [], "", new LicenseInfo(), Shelf.Sfx), [new AddedFile(files[0], MapKind.Color, "")], false, [], _ => { })) && library.All().Count == beforeBad, "an image can't go into a sound entry");
Check(Throws(() => library.Add(new EntryDetails("Sound Texture", [], "", new LicenseInfo(), Shelf.Textures), [new AddedFile(typing.Files[0].Path, MapKind.Color, "")], false, [], _ => { })) && library.All().Count == beforeBad, "a sound can't go into a texture entry");
Check(Throws(() => library.AddFiles(typingEntry.Id, [new AddedFile(files[0], MapKind.Color, "")], false, [], _ => { })) && library.Get(typingEntry.Id).Files.Count == 2, "adding an image to a sound entry throws");
var soundDuplicates = ImportPlanner.Plan([typing.Files[0].Path], Path.Combine(root, "plan6"), library.NewDuplicateFinder(), _ => { }, []).SelectMany(g => g.Files).ToList();
Check(soundDuplicates.Count == 1 && soundDuplicates[0].Duplicate == "Already in Keys", "sounds are flagged as duplicates too");

// ====================
// Music tracks
// ====================
var trackSample = Path.Combine(audioSamples, "Typing_1.wav");
Scratch(trackSample, @"bundles\TESTVENDOR_Credits_Orchestral\Credits_Orchestral", "Credits_Orchestral_Loop.wav");
Scratch(trackSample, @"bundles\TESTVENDOR_Credits_Orchestral\Credits_Orchestral", "Credits_Orchestral_One_Shot.wav");
Scratch(trackSample, @"bundles\TESTVENDOR_Credits_Retro\Credits_Retro", "Credits_Retro_Loop.wav");
Scratch(trackSample, @"bundles\Testvendor_Credits_Layers\Credits_Layers", "Credits_Loop_Melody.wav");
Scratch(trackSample, @"bundles\Plain_Pack\Retro", "Blip.wav");
Scratch(trackSample, @"bundles\Some_SFX_Orchestral", "Hit.wav");
var trackPlan = ImportPlanner.Plan([Path.Combine(root, "bundles")], Path.Combine(root, "plan7"), new DuplicateFinder(), _ => { }, []);
var credits = GroupNamed(trackPlan, "Credits");
Check(trackPlan.Count == 3 && credits?.Files.Count == 4 && credits.Shelf == Shelf.Music, "pack folders of one track merge into one Music entry");
Check(credits!.SuggestedTags.Contains("testvendor") && credits.SuggestedTags.Contains("credits"), "the vendor word stays as a tag");
var trackLabels = credits.Files.Select(f => f.Label).ToList();
Check(trackLabels.SequenceEqual(["Orchestral Loop", "Orchestral One Shot", "Retro Loop", "Layers Loop Melody"]), $"track files are labeled and ordered by variant ({string.Join(", ", trackLabels)})");
Check(GroupNamed(trackPlan, "Blip")?.Shelf == Shelf.Sfx && GroupNamed(trackPlan, "Blip")!.Files[0].Label == "", "a plain Retro folder is not a track");
Check(GroupNamed(trackPlan, "Hit")?.Shelf == Shelf.Sfx && GroupNamed(trackPlan, "Hit")!.Files[0].Label == "", "a folder saying SFX is never a track");

var trackDetails = new EntryDetails("Credits", [], "", new LicenseInfo(), Shelf.Music);
var trackEntry = library.Add(trackDetails, credits.Files.Select(f => new AddedFile(f.Path, f.Kind, f.Label)).ToList(), false, [], _ => { });
Check(trackEntry.Files.Select(f => f.File).SequenceEqual(["credits_orchestral_loop.wav", "credits_orchestral_one_shot.wav", "credits_retro_loop.wav", "credits_layers_loop_melody.wav"]), $"track files are named from their labels ({string.Join(", ", trackEntry.Files.Select(f => f.File))})");
library.Update(trackEntry.Id, trackDetails with { Name = "Final Theme" }, [], []);
var renamedTrack = new Library(library.Root, new List<string>(), (_, _) => { }).Get(trackEntry.Id);
Check(renamedTrack.Files.Select(f => f.File).SequenceEqual(["final_theme_orchestral_loop.wav", "final_theme_orchestral_one_shot.wav", "final_theme_retro_loop.wav", "final_theme_layers_loop_melody.wav"])
    && renamedTrack.Files.Select(f => f.Label).SequenceEqual(trackLabels), "renaming a track keeps its labels and names the files from them");

// ====================
// Renaming a tag
// ====================
Entry AddTagged(string name, Shelf shelf, params string[] tags) => library.Add(new EntryDetails(name, tags.ToList(), "", new LicenseInfo(), shelf),
    [new AddedFile(shelf.IsSound() ? trackSample : files[0], MapKind.Color, "")], false, [], _ => { });
var pebbleA = AddTagged("Pebble A", Shelf.Textures, "pebble", "zinc");
var pebbleB = AddTagged("Pebble B", Shelf.Textures, "pebble", "gravel");
var gravelC = AddTagged("Gravel C", Shelf.Textures, "gravel");
var plainD = AddTagged("Plain D", Shelf.Textures, "plain");
var pebbleSound = AddTagged("Pebble Sound", Shelf.Sfx, "pebble");
var plainJson = File.ReadAllText(library.FilePath(plainD.Id, "entry.json"));
var pebbleThumb = File.ReadAllBytes(library.ThumbPath(pebbleA.Id, pebbleA.Files[0].File));
int renamed = library.RenameTag("zinc", "tin");
Check(renamed == 1 && library.Get(pebbleA.Id).Tags.SequenceEqual(["pebble", "tin"]), "a plain rename changes the tag and returns how many entries changed");
renamed = library.RenameTag("pebble", "stone");
Check(renamed == 3 && new[] { pebbleA, pebbleB, pebbleSound }.All(e => library.Get(e.Id).Tags.Contains("stone") && !library.Get(e.Id).Tags.Contains("pebble")), "a rename reaches entries on both sides");
Check(library.Get(pebbleA.Id).Tags.SequenceEqual(["stone", "tin"]) && library.Get(pebbleB.Id).Tags.SequenceEqual(["gravel", "stone"]), "tags stay sorted after a rename");
Check(File.ReadAllText(library.FilePath(plainD.Id, "entry.json")) == plainJson && library.Get(plainD.Id).Tags.SequenceEqual(["plain"]), "an entry without the tag is left alone");
Check(library.Get(pebbleA.Id).Files[0].File == pebbleA.Files[0].File && File.ReadAllBytes(library.ThumbPath(pebbleA.Id, pebbleA.Files[0].File)).SequenceEqual(pebbleThumb), "a rename keeps the entry's files and thumbnails");
renamed = library.RenameTag("stone", "gravel");
Check(renamed == 3 && library.Get(pebbleB.Id).Tags.SequenceEqual(["gravel"]) && library.Get(pebbleA.Id).Tags.SequenceEqual(["gravel", "tin"]) && library.Get(gravelC.Id).Tags.SequenceEqual(["gravel"]), "renaming to a tag an entry already has keeps one copy");
Check(library.RenameTag("missing", "anything") == 0, "a tag no entry has changes nothing");
var tagsOnDisk = new Library(library.Root, [], (_, _) => { });
Check(new[] { pebbleA, pebbleB, gravelC, pebbleSound }.All(e => tagsOnDisk.Get(e.Id).Tags.SequenceEqual(library.Get(e.Id).Tags)) && tagsOnDisk.Get(pebbleSound.Id).Tags.SequenceEqual(["gravel"]) && tagsOnDisk.Get(pebbleA.Id).Tags.SequenceEqual(["gravel", "tin"]), "reading the library again shows the new tags");
bool renameThrew;
using (new FileStream(library.FilePath(gravelC.Id, "entry.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
    renameThrew = Throws(() => library.RenameTag("gravel", "rubble"));
var afterFailure = new Library(library.Root, [], (_, _) => { });
Check(renameThrew && library.Get(gravelC.Id).Tags.SequenceEqual(["gravel"]) && library.All().All(e => e.Tags.SequenceEqual(afterFailure.Get(e.Id).Tags)), "a rename that can't write one entry leaves every entry as it is on disk");
Check(Library.CleanTag("  Stone Wall ") == "stone wall", "a tag is cleaned to trimmed lowercase");

// ====================
// Audio export
// ====================
double Rms(float[] data)
{
    int from = data.Length / 10, to = data.Length - from;
    return Math.Sqrt(Enumerable.Range(from, to - from).Sum(i => (double)data[i] * data[i]) / (to - from));
}
double Length(Samples samples) => samples.Frames / (double)samples.SampleRate;

var mixed = library.Add(new EntryDetails("Mixed", [], "", new LicenseInfo(), Shelf.Sfx),
    [new AddedFile(Path.Combine(audioSamples, "Footstep_Simple_Generic_a.ogg"), MapKind.Other, ""), new AddedFile(Path.Combine(audioSamples, "05_door_open_1.mp3"), MapKind.Other, "")], false, [], _ => { });
var synthFolder = Path.Combine(root, "synth");
Directory.CreateDirectory(synthFolder);
var tone = Path.Combine(synthFolder, "tone.wav");
var ultrasonic = Path.Combine(synthFolder, "ultrasonic.wav");
var floatTone = Path.Combine(synthFolder, "float.wav");
WriteWav(tone, 96000, Sine(96000, 1000, 0.5, 0.5), 24, false, false);
WriteWav(ultrasonic, 96000, Sine(96000, 30000, 0.5, 0.5), 24, false, false);
WriteWav(floatTone, 44100, Sine(44100, 1000, 0.5, 0.5), 32, true, true);
var floatSamples = AudioCodec.Decode(floatTone);
var toneSamples = AudioCodec.Decode(tone);
Check(floatSamples.SampleRate == 44100 && Math.Abs(floatSamples.Data.Max() - 0.5) < 0.001 && toneSamples.SampleRate == 96000 && Math.Abs(toneSamples.Data.Max() - 0.5) < 0.001, "the decoder reads extensible float and 24-bit WAVs");
var tones = library.Add(new EntryDetails("Tones", [], "", new LicenseInfo(), Shelf.Sfx), [new AddedFile(tone, MapKind.Other, ""), new AddedFile(ultrasonic, MapKind.Other, "")], false, [], _ => { });

var keysEntry = library.Get(typingEntry.Id);
string LibraryFile(Entry e, int i) => library.FilePath(e.Id, e.Files[i].File);
string ExportedFile(string folderUnder, Entry e, int i, string ext) => Path.Combine(root, folderUnder, e.Name, $"{e.Name}_{i + 1}{ext}");
var soundEntries = new[] { keysEntry, mixed };
var sourceOut = Path.Combine(root, "audio-source");
Exporter.Export(library, new ExportRequest(soundEntries.Select(e => e.Id).ToList(), [], [], 0, ExportFormat.Source, [], sourceOut), _ => { });
Check(soundEntries.All(e => e.Files.Select((f, i) => File.ReadAllBytes(LibraryFile(e, i)).SequenceEqual(File.ReadAllBytes(ExportedFile("audio-source", e, i, Path.GetExtension(f.File))))).All(same => same)), "source export copies sounds byte for byte");

Exporter.Export(library, new ExportRequest(soundEntries.Select(e => e.Id).ToList(), [], [], 0, ExportFormat.Wav, [], Path.Combine(root, "audio-wav")), _ => { });
foreach (var e in soundEntries)
{
    for (int i = 0; i < e.Files.Count; i++)
    {
        var before = AudioCodec.Decode(LibraryFile(e, i));
        var exported = ExportedFile("audio-wav", e, i, ".wav");
        var after = AudioCodec.Decode(exported);
        bool is16Bit = BitConverter.ToUInt16(File.ReadAllBytes(exported), 34) == 16;
        Check(is16Bit && after.Channels == before.Channels && after.SampleRate == before.SampleRate && Math.Abs(Length(after) - Length(before)) < 0.05,
            $"WAV export of {e.Files[i].File} is 16-bit, {after.Channels} ch, {Length(after):F3} s (source {Length(before):F3} s)");
    }
}

Exporter.Export(library, new ExportRequest(soundEntries.Select(e => e.Id).ToList(), [], [], 0, ExportFormat.Ogg, [], Path.Combine(root, "audio-ogg")), _ => { });
foreach (var e in soundEntries)
{
    for (int i = 0; i < e.Files.Count; i++)
    {
        var before = AudioCodec.Decode(LibraryFile(e, i));
        var exported = ExportedFile("audio-ogg", e, i, ".ogg");
        using var reader = new VorbisReader(exported);
        Check(reader.Channels == before.Channels && reader.SampleRate == before.SampleRate && Math.Abs(reader.TotalTime.TotalSeconds - Length(before)) < 0.05,
            $"OGG export of {e.Files[i].File} reads back, {reader.Channels} ch, {reader.TotalTime.TotalSeconds:F3} s (source {Length(before):F3} s)");
    }
}
Check(File.ReadAllBytes(LibraryFile(mixed, 0)).SequenceEqual(File.ReadAllBytes(ExportedFile("audio-ogg", mixed, 0, ".ogg"))), "an OGG already within the limits is copied as OGG");

Exporter.Export(library, new ExportRequest([tones.Id], [], [], 0, ExportFormat.Wav, [], Path.Combine(root, "audio-tones")), _ => { });
var keptTone = AudioCodec.Decode(ExportedFile("audio-tones", tones, 0, ".wav"));
var lostTone = AudioCodec.Decode(ExportedFile("audio-tones", tones, 1, ".wav"));
double sineRms = 0.5 / Math.Sqrt(2);
double keptDb = 20 * Math.Log10(Rms(keptTone.Data) / sineRms);
double lostDb = 20 * Math.Log10(sineRms / Rms(lostTone.Data));
Check(keptTone.SampleRate == 48000 && lostTone.SampleRate == 48000, "96 kHz sounds export at 48 kHz");
Check(Math.Abs(keptDb) <= 1 && Math.Abs(Length(keptTone) - 0.5) < 0.01, $"a 1 kHz sine keeps its level through the 96 kHz to 48 kHz step ({keptDb:F2} dB)");
Check(lostDb >= 40, $"a 30 kHz tone is attenuated {lostDb:F1} dB at 48 kHz");

// A click at a known frame must come back at that frame, so an encoder that drops the start can't hide behind a matching length
var click = new float[12000 * 2];
for (int i = 0; i < 200; i++)
    click[(3000 + i) * 2] = click[(3000 + i) * 2 + 1] = 0.5f * (float)Math.Sin(2 * Math.PI * 1000 * i / 44100);
var clickPath = Path.Combine(root, "click.ogg");
AudioCodec.WriteOgg(new Samples(click, 44100, 2), clickPath);
var clickBack = AudioCodec.Decode(clickPath);
int clickAt = Enumerable.Range(0, clickBack.Frames).First(i => Math.Abs(clickBack.Data[i * 2]) > 0.1);
Check(clickBack.Frames == 12000 && Math.Abs(clickAt - 3000) <= 8, $"OGG export keeps timing: a click at frame 3000 comes back at {clickAt}, {clickBack.Frames} of 12000 frames");
// A folder in the way makes the final move fail after the whole file was written
var blockedPath = Path.Combine(root, "blocked.ogg");
Directory.CreateDirectory(blockedPath);
Check(Throws(() => AudioCodec.WriteOgg(new Samples(click, 44100, 2), blockedPath)) && !File.Exists(blockedPath + ".part"), "a sound export that fails leaves no .part file");
var blockedImage = Path.Combine(root, "blocked.png");
Directory.CreateDirectory(blockedImage);
Check(Throws(() => ImageCodec.Save(new Pixels(2, 2, new byte[16]), blockedImage)) && !File.Exists(blockedImage + ".part"), "a texture export that fails leaves no .part file");

var labeledOut = Path.Combine(root, "audio-labeled");
Exporter.Export(library, new ExportRequest([trackEntry.Id, keysEntry.Id], [], [], 0, ExportFormat.Source, [], labeledOut), _ => { });
var labeledNames = Directory.GetFiles(labeledOut, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(labeledOut, f).Replace('\\', '/')).Order().ToList();
Check(labeledNames.SequenceEqual(["Final Theme/Final Theme_Layers_Loop_Melody.wav", "Final Theme/Final Theme_Orchestral_Loop.wav", "Final Theme/Final Theme_Orchestral_One_Shot.wav", "Final Theme/Final Theme_Retro_Loop.wav", "Keys/Keys_1.wav", "Keys/Keys_2.wav"]),
    $"labeled music files and takes get their stems ({string.Join(", ", labeledNames)})");

var pickedOut = Path.Combine(root, "audio-picked");
Exporter.Export(library, new ExportRequest([keysEntry.Id], [], [1], 0, ExportFormat.Source, [], pickedOut), _ => { });
var pickedNames = Directory.GetFiles(pickedOut, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(pickedOut, f).Replace('\\', '/')).ToList();
Check(pickedNames.SequenceEqual(["Keys/Keys_2.wav"]), $"exporting only take 2 writes just that take under its own number ({string.Join(", ", pickedNames)})");
var twins = library.Add(new EntryDetails("Twins", [], "", new LicenseInfo(), Shelf.Music), [new AddedFile(tone, MapKind.Other, "Loop"), new AddedFile(ultrasonic, MapKind.Other, "Loop")], false, [], _ => { });
var twinsOut = Path.Combine(root, "audio-twins");
int twinsWritten = Exporter.Export(library, new ExportRequest([twins.Id], [], [1], 0, ExportFormat.Source, [], twinsOut), _ => { }).Count;
var twinNames = Directory.GetFiles(twinsOut, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(twinsOut, f).Replace('\\', '/')).ToList();
Check(twinsWritten == 1 && twinNames.SequenceEqual(["Twins/Twins_Loop_2.wav"]), $"the second of two takes with the same label keeps the name a full export gives it ({string.Join(", ", twinNames)})");

// ====================
// Loudness
// ====================
// Stereo 1 kHz sine segments, each a level in dBFS and a length in seconds, one after another
Samples SineSegments(int rate, params (double Dbfs, double Seconds)[] segments) =>
    new([.. segments.SelectMany(s => Sine(rate, 1000, s.Seconds, Math.Pow(10, s.Dbfs / 20))).SelectMany(v => new[] { (float)v, (float)v })], rate, 2);
// EBU Tech 3341 test cases 1 to 4; each expects its integrated loudness within 0.1 LU
foreach (int rate in new[] { 44100, 48000 })
{
    var cases = new (string Name, double Expected, Samples Signal)[]
    {
        ("case 1", -23, SineSegments(rate, (-23, 20))),
        ("case 2", -33, SineSegments(rate, (-33, 20))),
        ("case 3 (relative gate)", -23, SineSegments(rate, (-36, 10), (-23, 60), (-36, 10))),
        ("case 4 (both gates)", -23, SineSegments(rate, (-72, 10), (-36, 10), (-23, 60), (-36, 10), (-72, 10))),
    };
    foreach (var (name, expected, signal) in cases)
    {
        double measured = Loudness.Measure(signal);
        Check(Math.Abs(measured - expected) <= 0.1, $"EBU Tech 3341 {name} at {rate} Hz reads {measured:F2} LUFS (expected {expected})");
    }
}
double shortRead = Loudness.Measure(SineSegments(48000, (-23, 0.2)));
Check(Math.Abs(shortRead + 23) <= 0.2, $"a 0.2 s sine at -23 dBFS is measured whole at {shortRead:F2} LUFS");
var silence = new Samples(new float[48000 * 2], 48000, 2);
Check(double.IsNegativeInfinity(Loudness.Measure(silence)) && Loudness.Level(silence, -18).Samples == silence, "silence has no loudness and is left as it is");

// A 5 ms burst in a second of silence is 19 dB quieter than its peak, so -18 LUFS would clip it
var burst = SineSegments(48000, (double.NegativeInfinity, 0.5), (-20, 0.005), (double.NegativeInfinity, 0.495));
var quietPath = Path.Combine(synthFolder, "quiet.wav");
var burstPath = Path.Combine(synthFolder, "burst.wav");
var silentPath = Path.Combine(synthFolder, "silent.wav");
AudioCodec.WriteWav(SineSegments(48000, (-40, 2)), quietPath);
AudioCodec.WriteWav(burst, burstPath);
AudioCodec.WriteWav(silence, silentPath);
var levels = library.Add(new EntryDetails("Levels", [], "", new LicenseInfo(), Shelf.Sfx),
    [new AddedFile(quietPath, MapKind.Other, ""), new AddedFile(burstPath, MapKind.Other, ""), new AddedFile(silentPath, MapKind.Other, ""), new AddedFile(Path.Combine(audioSamples, "05_door_open_1.mp3"), MapKind.Other, "")], false, [], _ => { });
var score = library.Add(new EntryDetails("Score", [], "", new LicenseInfo(), Shelf.Music), [new AddedFile(quietPath, MapKind.Other, "")], false, [], _ => { });
var levelResult = Exporter.Export(library, new ExportRequest([levels.Id, score.Id], [], [], 0, ExportFormat.Source, new() { [Shelf.Sfx] = -18 }, Path.Combine(root, "audio-levels")), _ => { });
Check(File.ReadAllBytes(LibraryFile(score, 0)).SequenceEqual(File.ReadAllBytes(ExportedFile("audio-levels", score, 0, ".wav"))), "music with no target of its own is copied as recorded while SFX are leveled");
Exporter.Export(library, new ExportRequest([score.Id], [], [], 0, ExportFormat.Source, new() { [Shelf.Music] = -23 }, Path.Combine(root, "audio-score")), _ => { });
double scoreAfter = Loudness.Measure(AudioCodec.Decode(ExportedFile("audio-score", score, 0, ".wav")));
Check(Math.Abs(scoreAfter + 23) <= 0.1, $"music levels to its own target ({scoreAfter:F2} LUFS for -23)");
var leveled = Enumerable.Range(0, 4).Select(i => AudioCodec.Decode(ExportedFile("audio-levels", levels, i, ".wav"))).ToList();
double quietAfter = Loudness.Measure(leveled[0]);
Check(Math.Abs(quietAfter + 18) <= 0.1, $"a -40 LUFS tone exports at {quietAfter:F2} LUFS for a -18 target");
float burstPeak = leveled[1].Data.Max(Math.Abs);
var burstCap = levelResult.Capped.FirstOrDefault(c => c.Name == "Levels_2");
Check(burstCap is not null && burstPeak <= Math.Pow(10, Loudness.PeakCeiling / 20) + 2 / 32768.0 && Math.Abs(burstCap.Lufs - Loudness.Measure(leveled[1])) <= 0.1,
    $"a burst that would clip stops at a {20 * Math.Log10(burstPeak):F2} dBFS peak and is listed at {burstCap?.Lufs:F2} LUFS");
Check(leveled[2].Data.Max(Math.Abs) <= 2 / 32768.0, "a silent take exports silent");
Check(levelResult.Count == 5 && leveled[3].SampleRate > 0, "a leveled MP3 under \"Same as the original\" exports as WAV");

Directory.Delete(root, true);
return Report();
