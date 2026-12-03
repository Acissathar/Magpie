// Drives the WinForms window in-process on a scratch library: seeds a few textures and sounds from the samples folder (copies only), switches sides, searches, clicks tags, picks cards, resizes cards, minimizes and restores, opens the viewer, edits entries, exports, imports from fresh sources made under the scratch folder (never the samples), checks the model and the grid, and saves screenshots.
// Usage: dotnet run --file tools/check-ui.cs -- <samples folder: a .jpg, a .tif, a .psd and an audio subfolder with the sample sounds> <output folder for screenshots>
#:project ../src/Magpie/Magpie.csproj
#:property TargetFramework=net11.0-windows
#:property UseWindowsForms=true
#:property PublishAot=false
#:property NoWarn=$(NoWarn);CA2266
#:include harness.cs
using System.Runtime.InteropServices;
using Magpie;
using Magpie.Core;
using static Harness;

var samples = args[0];
var shots = args[1];
Directory.CreateDirectory(shots);
var root = Path.Combine(Path.GetTempPath(), "magpie-check-ui-" + Guid.NewGuid().ToString("N")[..8]);
var thread = new Thread(() =>
{
    try
    {
        Run(root);
    }
    catch (Exception ex)
    {
        Check(false, $"the run threw {ex}");
    }
    finally
    {
        if (Directory.Exists(root))
            Directory.Delete(root, true);
    }
});
thread.SetApartmentState(ApartmentState.STA);
thread.Start();
thread.Join();
return Report();

void Run(string scratch)
{
    // ====================
    // Seed a scratch library
    // ====================
    string Find(string ext) => Directory.EnumerateFiles(samples, "*" + ext, SearchOption.AllDirectories).First();
    var jpg = Find(".jpg");
    var tif = Find(".tif");
    var psd = Find(".psd");
    string Audio(string name) => Path.Combine(samples, "audio", name);
    var problems = new List<string>();
    var libraryFolder = Path.Combine(scratch, "lib");
    var seed = new Library(libraryFolder, problems, (_, _) => { });
    for (int k = 1; k <= 30; k++)
    {
        var files = (k % 3 == 0
            ? [new AddedFile(jpg, MapKind.Color, ""), new AddedFile(tif, MapKind.Normal, ""), new AddedFile(psd, MapKind.Roughness, "")]
            : k % 3 == 1 ? [new AddedFile(jpg, MapKind.Color, "")] : new List<AddedFile> { new(tif, MapKind.Color, "") }).ToList();
        var tags = new List<string> { "bench" };
        if (k % 3 == 0)
            tags.Add("stone");
        if (k % 5 == 0)
            tags.Add("moss");
        seed.Add(new EntryDetails($"Check {k:00}", tags, "", new LicenseInfo(), Shelf.Textures), files, false, [], _ => { });
    }
    seed.Add(new EntryDetails("Door Open", [], "", new LicenseInfo(), Shelf.Sfx), [new(Audio("05_door_open_1.mp3"), MapKind.Color, ""), new(Audio("05_door_open_2.mp3"), MapKind.Color, "")], false, [], _ => { });
    seed.Add(new EntryDetails("Footsteps", ["feet"], "", new LicenseInfo(), Shelf.Sfx), [new(Audio("Footstep_Simple_Generic_a.ogg"), MapKind.Color, ""), new(Audio("Footstep_Simple_Generic_c.ogg"), MapKind.Color, "")], false, [], _ => { });
    seed.Add(new EntryDetails("Typing Theme", [], "", new LicenseInfo(), Shelf.Music), [new(Audio("Typing_1.wav"), MapKind.Color, "Orchestral Loop"), new(Audio("Typing_2.wav"), MapKind.Color, "Retro Loop")], false, [], _ => { });
    // An unreadable entry becomes a problem line in the box above the cards
    Directory.CreateDirectory(Path.Combine(libraryFolder, "entries", "broken"));
    File.WriteAllText(Path.Combine(libraryFolder, "entries", "broken", "entry.json"), "not json");

    Application.EnableVisualStyles();
    Application.SetCompatibleTextRenderingDefault(false);
    Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
    Application.SetColorMode(SystemColorMode.Dark);
    // Each DoEvents swaps the window context for a plain one when it returns, which would finish the app's awaits on pool threads; the app runs inside Application.Run, which keeps it
    WindowsFormsSynchronizationContext.AutoInstall = false;
    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

    void Pump(int milliseconds)
    {
        var end = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < end)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
    }
    bool WaitFor(Func<bool> done)
    {
        var end = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < end)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        return done();
    }
    // PrintWindow's full-content mode captures the window even under other windows, including the floating bar and the text box hint
    void Shot(Form window, string name)
    {
        Pump(300);
        using var bitmap = new Bitmap(window.Width, window.Height);
        using (var g = Graphics.FromImage(bitmap))
        {
            var dc = g.GetHdc();
            Native.PrintWindow(window.Handle, dc, 2);
            g.ReleaseHdc(dc);
        }
        bitmap.Save(Path.Combine(shots, name));
    }
    // Posted to the message loop so the key goes through PreProcessMessage and IsInputKey as typing does
    void Press(Control target, Keys key)
    {
        Native.Key(target.Handle, key);
        Pump(100);
    }
    IEnumerable<Control> Descendants(Control root) => root.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));
    // The widest the field gets while its host lays out, as a width that only flickers wide would not show after
    int WidestThroughLayout(Control field, Control host)
    {
        int widest = field.Width;
        EventHandler track = (_, _) => widest = Math.Max(widest, field.Width);
        field.SizeChanged += track;
        host.PerformLayout();
        field.SizeChanged -= track;
        return widest;
    }
    void CloseWhenIdle(ShellForm window)
    {
        WaitFor(() => window.grid.PendingThumbnails == 0);
        window.Close();
    }

    var settingsPath = Path.Combine(scratch, "settings.json");
    // Silent, so the checks that start a sound make no noise
    var settings = Settings.Load(settingsPath);
    settings.Volume = 0;
    // Exports land in the scratch folder, never the default
    var exportRoot = Path.Combine(scratch, "exports");
    settings.ExportFolder = exportRoot;
    var form = new ShellForm(settings, libraryFolder);
    form.Show();
    form.ClientSize = new Size(1280, 800);
    var model = form.model;
    var grid = form.grid;
    // The window's own library takes every change, so the checks never read a second copy of the folder
    var live = form.library ?? throw new InvalidOperationException("The window has no library.");
    model.SetSort(Magpie.SortOrder.Name);
    Pump(300);

    void Resize(Form target, int width, int height)
    {
        target.ClientSize = new Size(width, height);
        Pump(300);
    }
    void SetState(FormWindowState state)
    {
        form.WindowState = state;
        Pump(300);
    }
    Point BodyPoint(int position)
    {
        var bounds = grid.CardBounds(position);
        return new Point(bounds.X + 10, bounds.Bottom - 3);
    }
    Point Center(Rectangle bounds) => new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
    int VisibleCards() => Enumerable.Range(0, grid.CardCount).Count(i => grid.CardBounds(i).Bottom > 0 && grid.CardBounds(i).Top < grid.Height);
    bool ThumbsReady() => grid.PendingThumbnails == 0 && grid.LoadedThumbnails >= VisibleCards();

    // ====================
    // Textures
    // ====================
    Check(model.Shown.Count == 30 && grid.CardCount == 30, $"the grid has a card per shown texture ({grid.CardCount})");
    Check(File.Exists(settingsPath), "choices are saved to the scratch settings file");
    var oddPath = Path.Combine(scratch, "odd-settings.json");
    File.WriteAllText(oddPath, "{\"sort\": 9, \"volume\": 250, \"side\": 9, \"exportFormat\": 9, \"exportAudioFormat\": 9, \"audioShelf\": 99}");
    var odd = Settings.Load(oddPath);
    Check(odd.Sort == Magpie.SortOrder.Newest && odd.Volume == 100, $"a settings file with a bad sort or a volume over 100 loads with a valid sort and the volume clamped ({odd.Sort}, {odd.Volume})");
    Check(odd.Side == BrowseSide.Textures && odd.ExportFormat == ExportFormat.Source && odd.ExportAudioFormat == ExportFormat.Source && odd.AudioShelf == null,
        $"a settings file with an unknown side, export format or sound shelf loads with the defaults ({odd.Side}, {odd.ExportFormat}, {odd.ExportAudioFormat}, {odd.AudioShelf})");
    // The volume shows the file was read rather than replaced by defaults
    File.WriteAllText(oddPath, "{\"audioShelf\": \"Textures\", \"volume\": 40}");
    var textureShelf = Settings.Load(oddPath);
    Check(textureShelf.AudioShelf == null && textureShelf.Volume == 40, $"a settings file whose sound shelf is the texture shelf loads with no shelf picked ({textureShelf.AudioShelf}, volume {textureShelf.Volume})");
    var lockedPath = Path.Combine(scratch, "locked-settings.json");
    var lockedSettings = Settings.Load(lockedPath);
    lockedSettings.Save();
    string? saveError = null;
    lockedSettings.OnSaveFailed += message => saveError = message;
    bool saveThrew;
    using (new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
        saveThrew = Throws(lockedSettings.Save);
    Check(!saveThrew && !string.IsNullOrEmpty(saveError), $"a settings save the system refuses raises OnSaveFailed instead of throwing (\"{saveError}\")");
    // Saves go on while the file stays locked, as a slider drag does: one report, and none of them waits to retry
    int saveFailures = 0;
    lockedSettings.OnSaveFailed += _ => saveFailures++;
    var saveClock = System.Diagnostics.Stopwatch.StartNew();
    using (new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        lockedSettings.Save();
        lockedSettings.Save();
    }
    saveClock.Stop();
    Check(saveFailures == 0 && saveClock.ElapsedMilliseconds < 100, $"a settings save that keeps failing neither reports again nor waits to retry ({saveFailures} more reports, {saveClock.ElapsedMilliseconds} ms for two saves)");
    var heldSettings = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None);
    var release = Task.Delay(150).ContinueWith(_ => heldSettings.Dispose());
    lockedSettings.Volume = 37;
    lockedSettings.SaveBeforeClose();
    release.Wait();
    Check(Settings.Load(lockedPath).Volume == 37, "the save as Magpie closes waits out a settings file held for a moment");
    Check(WaitFor(ThumbsReady) && grid.LoadedThumbnails == VisibleCards(), $"visible thumbnails load in the background ({grid.LoadedThumbnails} of {VisibleCards()} cards in view)");
    Shot(form, "1-textures.png");

    // ====================
    // Picking and opening
    // ====================
    Entry? opened = null;
    grid.OnEntryOpened += entry => opened = entry;
    grid.ClickAt(BodyPoint(0), Keys.None);
    Check(opened == model.Shown[0] && model.Filter.Picks.Count == 0, "a plain click opens the entry");
    Check(form.viewer.IsOpen && form.viewer.Current == opened && form.viewer.Bounds == form.ClientRectangle, "the click opens the viewer over the whole window");
    form.viewer.Close();
    Check(!form.viewer.IsOpen, "Close hides the viewer");
    grid.ClickAt(BodyPoint(1), Keys.Control);
    grid.ClickAt(BodyPoint(3), Keys.Control);
    Check(model.Filter.Picks.SetEquals([model.Shown[1].Id, model.Shown[3].Id]), "Ctrl+click toggles cards");
    grid.ClickAt(BodyPoint(5), Keys.Shift);
    Check(model.Filter.Picks.SetEquals(new[] { 1, 3, 4, 5 }.Select(i => model.Shown[i].Id)), "Shift+click picks the range from the last card picked");
    Pump(100);
    Check(form.selectionBar.Visible && form.selectionBar.countLabel.Text == "4 textures selected", $"the selection bar counts the picks (\"{form.selectionBar.countLabel.Text}\")");
    Shot(form, "2-selected.png");
    // Overlays anchored to the bottom stay placed as the window resizes, shown or hidden meanwhile
    var toast = Descendants(form).OfType<OverlayLabel>().First(l => l.Anchor == AnchorStyles.Bottom);
    toast.Show("Resize check", false);
    bool Placed(Control overlay, int bottomMargin) => Math.Abs(overlay.Left + overlay.Width / 2 - form.ClientSize.Width / 2) <= 1 && form.ClientSize.Height - overlay.Bottom == Palette.Scale(bottomMargin, form);
    Check(Placed(toast, 70) && Placed(form.selectionBar, 16), "the toast and the selection bar start centered above the bottom edge");
    Resize(form, 1000, 700);
    Check(Placed(toast, 70) && Placed(form.selectionBar, 16), "they stay centered at their distance from the bottom when the window shrinks");
    toast.SetText("");
    Resize(form, 1280, 800);
    toast.Show("Resize check", false);
    Check(Placed(toast, 70) && Placed(form.selectionBar, 16), "they are placed again when the window grew while the toast was hidden");
    toast.SetText("");
    form.selectionBar.Controls.OfType<FlatButton>().First(b => b.Text == "Select all shown").PerformClick();
    Check(model.Filter.Picks.Count == 30 && form.selectionBar.countLabel.Text == "30 textures selected", "Select all shown picks every shown card");
    form.selectionBar.Controls.OfType<FlatButton>().First(b => b.Text == "Clear").PerformClick();
    Check(model.Filter.Picks.Count == 0 && !form.selectionBar.Visible, "Clear drops the picks and hides the bar");
    var pick = grid.CardBounds(0);
    grid.ClickAt(new Point(pick.X + Palette.Scale(17, form), pick.Y + Palette.Scale(17, form)), Keys.None);
    Check(model.Filter.Picks.Count == 1, "the pick box toggles a card");
    model.ClearPicks();
    // The range starts at the entry last picked, wherever a filter has moved it
    model.TogglePick(2);
    var rangeStart = model.Shown[2];
    model.ToggleTag("stone", false);
    Check(model.TryPickRange(2) && model.Filter.Picks.SetEquals(model.Shown.Take(3).Select(e => e.Id).Append(rangeStart.Id)), "Shift+click after a filter change starts the range at the entry last picked");
    model.ClearPicks();
    model.TogglePick(0);
    model.ToggleTag("moss", false);
    Check(!model.TryPickRange(1) && model.Filter.Picks.Count == 1, "Shift+click when the entry last picked is no longer shown picks nothing");
    model.ClearTags();
    model.ClearPicks();

    // ====================
    // Scrolling
    // ====================
    // A problems box that appears while the view is at the top leaves the title in view
    grid.ScrollNow(0);
    var openProblems = new List<string>();
    new Library(libraryFolder, openProblems, (_, _) => { });
    grid.SetProblems(Enumerable.Range(1, 8).Select(i => $"Skipped line {i}: a problem long enough to take a good part of the row").ToList());
    Check(grid.ScrollOffset == 0, $"a problems box that grows at the top of the grid leaves the scroll at the top ({grid.ScrollOffset})");
    grid.SetProblems(openProblems);
    // A press on the thumb ends when the mouse is taken away, and a list that empties mid-drag does not divide by zero
    var tall = new TallList { Size = new Size(200, 100) };
    tall.SetHeight(1000);
    Native.Raise(tall, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 195, 5, 0));
    Native.Raise(tall, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, 195, 30, 0));
    int grabbed = tall.ScrollOffset;
    Native.Raise(tall, "OnMouseCaptureChanged", EventArgs.Empty);
    Native.Raise(tall, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, 195, 50, 0));
    Check(grabbed > 0 && tall.ScrollOffset == grabbed, $"losing the mouse capture ends a thumb drag ({grabbed} px)");
    Native.Raise(tall, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 195, 5, 0));
    tall.SetHeight(0);
    Check(!Throws(() => Native.Raise(tall, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, 195, 50, 0))), "dragging the thumb after the content empties does not divide by zero");
    tall.Dispose();
    grid.ScrollNow(1000000);
    int bottom = grid.ScrollOffset;
    Check(bottom > 0 && WaitFor(ThumbsReady), $"the grid scrolls to the bottom ({bottom} px) and loads what is in view");
    model.SetEntries(live.All());
    Check(grid.ScrollOffset == bottom, "a change to the library's contents keeps the scroll");
    model.ToggleTag("stone", false);
    Check(grid.ScrollOffset == 0 && model.Shown.Count == 10, "a filter change from the sidebar scrolls to the top");
    model.ClearTags();
    // A tag wider than the card's chip area ends inside the card and still takes clicks
    var cardWithLongTag = live.All().First(e => e.Name == "Check 01");
    var shortTags = cardWithLongTag.Tags;
    var longTag = new string('w', 60);
    cardWithLongTag.Tags = [.. shortTags, longTag];
    model.SetEntries(live.All());
    var longChip = grid.ChipBounds(0, longTag);
    Check(longChip.Right <= grid.CardBounds(0).Right, $"a long tag's chip stays inside its card (chip right {longChip.Right}, card right {grid.CardBounds(0).Right})");
    grid.ClickAt(new Point(longChip.Right - 2, Center(longChip).Y), Keys.None);
    Check(model.Filter.Tags.SetEquals([longTag]), "the end of a long tag's chip takes the click");
    model.ClearTags();
    cardWithLongTag.Tags = shortTags;
    model.SetEntries(live.All());

    // ====================
    // Tags and crumbs
    // ====================
    grid.ClickAt(Center(grid.ChipBounds(2, "stone")), Keys.None);
    Check(model.Filter.Tags.SetEquals(["stone"]) && model.Shown.Count == 10, "a tag chip filters to that tag");
    grid.ClickAt(Center(grid.ChipBounds(4, "moss")), Keys.Control);
    Check(model.Filter.Tags.SetEquals(["stone", "moss"]) && model.Shown.Count == 2 && grid.PillCount == 2, "Ctrl+click on a tag chip adds it and shows a pill for each tag");
    Shot(form, "3-two-tags.png");
    grid.ClickAt(Center(grid.PillBounds(0)), Keys.None);
    Check(model.Filter.Tags.SetEquals(["moss"]) && grid.PillCount == 0, "a pill removes its tag");
    model.ClearTags();

    // ====================
    // Hovering a kind chip
    // ====================
    WaitFor(ThumbsReady);
    int loadedBefore = grid.LoadedThumbnails;
    grid.MovePointer(Center(grid.ChipBounds(2, "Normal")));
    Check(WaitFor(() => grid.LoadedThumbnails == loadedBefore + 1 && grid.PendingThumbnails == 0), $"hovering a kind chip loads that map's thumbnail ({loadedBefore} then {grid.LoadedThumbnails})");
    Shot(form, "4-kind-hover.png");
    grid.MovePointer(new Point(-5, -5));

    // ====================
    // Search and empty states
    // ====================
    model.SetQuery("zzzz");
    Check(grid.CardCount == 0, "a search with no match leaves no cards");
    Shot(form, "5-no-match.png");
    model.SetQuery("moss");
    Check(model.Shown.Count == 6 && grid.CardCount == 6, "search narrows the cards");
    model.SetQuery("");
    // Switching sides before the search timer fires still applies the search to the side it was typed on
    var topBar = Descendants(form).OfType<TopBar>().First();
    var barSearch = Descendants(topBar).OfType<TextBox>().First();
    var barSidePills = Descendants(topBar).OfType<PillStrip>().First();
    barSearch.Text = "moss";
    barSidePills.ClickPill(1);
    Check(model.Side == BrowseSide.Audio && model.Filter.Query == "" && barSearch.Text == "", "switching sides shows the other side's own search");
    barSidePills.ClickPill(0);
    Check(model.Side == BrowseSide.Textures && model.Filter.Query == "moss" && model.Shown.Count == 6 && barSearch.Text == "moss", "a search typed just before switching sides stays on the side it was typed on");
    barSearch.Text = "";
    model.SetQuery("");
    // The search box keeps its slot's width through a layout, never growing to the widest a layout allows
    var searchField = Descendants(topBar).OfType<TextField>().First();
    int searchWidth = searchField.Width, widestSearch = WidestThroughLayout(searchField, topBar);
    Check(searchWidth > 0 && searchField.Width == searchWidth && widestSearch == searchWidth, $"the top bar's search box keeps its width through a layout ({searchWidth} px, widest {widestSearch} px)");

    // ====================
    // Sounds
    // ====================
    model.SetSide(BrowseSide.Audio);
    Check(grid.CardCount == 3, $"the audio side shows its sounds ({grid.CardCount})");
    Check(Names.FormatLength(1.44) == "1.4 s" && Names.FormatLength(65.4) == "1:05" && Names.FormatLength(10) == "0:10" && Names.FormatLength(125.5) == "2:06", "lengths read 1.4 s under ten seconds, else m:ss");
    Entry? played = null;
    grid.OnPlayClicked += entry => played = entry;
    var soundCard = grid.CardBounds(0);
    grid.ClickAt(new Point(soundCard.X + soundCard.Width / 2, soundCard.Y + 1 + (soundCard.Width - 2) / 4), Keys.None);
    Check(played == model.Shown[0], "the play button raises its event");
    grid.NextTakes[model.Shown[1].Id] = 1;
    grid.SetPlaying(model.Shown[2].Id);
    Shot(form, "6-audio.png");
    grid.SetPlaying(null);
    model.SetSide(BrowseSide.Textures);

    // ====================
    // Card size
    // ====================
    grid.ScrollNow(700);
    int anchor = Enumerable.Range(0, grid.CardCount).First(i => grid.CardBounds(i).Bottom > 0);
    int anchorTop = grid.CardBounds(anchor).Top;
    model.SetCardSize(300);
    Check(grid.ScrollOffset > 0 && grid.CardBounds(anchor).Top == anchorTop, $"a card size change keeps the first visible card in place ({anchorTop} px, then {grid.CardBounds(anchor).Top} px)");
    model.SetCardSize(220);
    grid.ScrollNow(0);
    int columns = grid.Columns;
    model.SetCardSize(400);
    int largeColumns = grid.Columns;
    model.SetCardSize(140);
    int smallColumns = grid.Columns;
    Check(largeColumns < columns && smallColumns > columns, $"the card size changes the columns ({largeColumns} at 400, {columns} at 220, {smallColumns} at 140)");
    Check(WaitFor(ThumbsReady), "thumbnails fill in after a size change");
    Shot(form, "7-small-cards.png");
    model.SetCardSize(220);
    WaitFor(ThumbsReady);

    // ====================
    // Keyboard
    // ====================
    grid.Focus();
    Press(grid, Keys.Right);
    Press(grid, Keys.Space);
    Check(model.Filter.Picks.Count == 1 && model.Filter.Picks.Contains(model.Shown[0].Id), "Space picks the focused card");
    opened = null;
    Press(grid, Keys.Enter);
    Check(opened == model.Shown[0] && form.viewer.IsOpen, "Enter opens the focused card in the viewer");
    Press(form.viewer, Keys.Escape);
    Check(!form.viewer.IsOpen && form.ActiveControl == grid, "Esc closes the viewer and returns the keyboard to the grid");
    model.ClearPicks();

    // ====================
    // Viewer
    // ====================
    // A map larger than the stage, so the screen-size and full-size decodes differ, and one that can't be decoded
    var bigPath = Path.Combine(scratch, "big.png");
    using (var big = new Bitmap(3200, 2400))
    {
        using (var g = Graphics.FromImage(big))
        {
            using var wash = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 3200, 2400), Color.SteelBlue, Color.Goldenrod, 45f);
            g.FillRectangle(wash, 0, 0, 3200, 2400);
            using var pen = new Pen(Color.White, 6);
            for (int line = 0; line < 3200; line += 200)
                g.DrawLine(pen, line, 0, line, 2400);
            using var font = new Font("Segoe UI", 160f, FontStyle.Bold, GraphicsUnit.Pixel);
            g.DrawString("3200 x 2400", font, Brushes.White, 200, 1000);
        }
        big.Save(bigPath);
    }
    live.Add(new EntryDetails("Big", [], "", new LicenseInfo(), Shelf.Textures), [new(bigPath, MapKind.Color, "")], false, [], _ => { });
    var broken = live.Add(new EntryDetails("Broken map", [], "", new LicenseInfo(), Shelf.Textures), [new(jpg, MapKind.Color, "")], false, [], _ => { });
    File.WriteAllText(Path.Combine(live.FolderOf(broken.Id), broken.Files[0].File), "not an image");
    live.Add(new EntryDetails("Check 03a", ["bench"], "", new LicenseInfo(), Shelf.Textures), [new(jpg, MapKind.Color, ""), new(tif, MapKind.Normal, "")], false, [], _ => { });
    model.SetEntries(live.All());
    var viewer = form.viewer;
    var stage = viewer.Stage;
    int PositionOf(string name) => model.Shown.FindIndex(e => e.Name == name);
    bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;
    bool Loaded() => stage.image != null && stage.message.Length == 0;
    double FitScale(int tiles) => Math.Min(stage.Width / (3200.0 * tiles), stage.Height / (2400.0 * tiles)) * (tiles == 1 ? 0.98 : 1);

    grid.ClickAt(BodyPoint(PositionOf("Big")), Keys.None);
    Check(viewer.IsOpen && viewer.Current?.Name == "Big" && viewer.PositionText == $"{PositionOf("Big") + 1} of {model.Shown.Count}", $"opening a texture shows it with its place in the list (\"{viewer.PositionText}\")");
    Check(WaitFor(Loaded), "the stage loads the map in the background");
    Check(stage.NativeSide == 3200 && stage.ImageSide <= Math.Max(stage.Width, stage.Height), $"it decodes at screen size ({stage.ImageSide} px for a {stage.NativeSide} px map on a {stage.Width} x {stage.Height} stage)");
    Check(stage.Mode == ImageStage.ViewMode.Fit && Near(stage.scale, FitScale(1)), $"it starts fitted with a 2% margin ({stage.scale:P1})");
    Shot(form, "10-viewer.png");
    Press(viewer, Keys.Z);
    Check(stage.Mode == ImageStage.ViewMode.Actual && Near(stage.scale, 1), "Z shows the map at 100%");
    Check(WaitFor(() => stage.ImageSide == 3200), "zoomed to 100% the map decodes at full resolution");
    Shot(form, "11-viewer-100.png");
    Press(viewer, Keys.F);
    Check(stage.Mode == ImageStage.ViewMode.Fit && Near(stage.scale, FitScale(1)) && WaitFor(() => stage.ImageSide <= Math.Max(stage.Width, stage.Height)), "F fits the map again and the full-size bitmap is dropped");
    Press(viewer, Keys.T);
    Check(stage.IsTiled && Near(stage.scale, FitScale(3)), "T tiles the map three by three");
    Shot(form, "12-viewer-tiled.png");
    Press(viewer, Keys.T);
    Check(!stage.IsTiled && Near(stage.scale, FitScale(1)), "T again goes back to one image");
    stage.ZoomAt(new Point(100, 100), 2);
    Check(stage.Mode == ImageStage.ViewMode.Free && Near(stage.scale, FitScale(1) * 2), "wheel zoom changes the scale and frees the view");
    stage.ZoomAt(new Point(100, 100), 1000);
    Check(Near(stage.scale, 32), "zoom stops at 32 times");
    stage.ZoomAt(new Point(100, 100), 1e-9);
    Check(Near(stage.scale, 0.02), "zoom stops at 2%");
    Press(viewer, Keys.F);
    var before = stage.Offset;
    Native.Mouse(stage.Handle, Native.MouseDown, new Point(100, 100));
    Native.Mouse(stage.Handle, Native.MouseMove, new Point(150, 130));
    Native.Mouse(stage.Handle, Native.MouseUp, new Point(150, 130));
    Pump(100);
    Check(stage.Mode == ImageStage.ViewMode.Free && stage.Offset.X == before.X + 50 && stage.Offset.Y == before.Y + 30, "dragging pans the map and frees the view");
    Press(viewer, Keys.F);
    stage.ToggleFitAt(new Point(200, 200));
    Pump(100);
    Check(stage.Mode == ImageStage.ViewMode.Free && Near(stage.scale, 1), "double-click on a fitted map goes to 100% at the cursor");
    stage.ToggleFitAt(new Point(200, 200));
    Pump(100);
    Check(stage.Mode == ImageStage.ViewMode.Fit, "double-click on any other view fits it");

    Press(viewer, Keys.Right);
    Check(viewer.Current == model.Shown[PositionOf("Big") + 1] && viewer.Current?.Name == "Broken map", "Right steps to the next texture");
    Check(WaitFor(() => stage.message == "This file could not be opened.") && stage.image == null, "a map that can't be decoded says so");
    Press(viewer, Keys.Left);
    Press(viewer, Keys.Left);
    Check(viewer.Current == model.Shown[^1] && viewer.PositionText == $"{model.Shown.Count} of {model.Shown.Count}", "Left from the first texture wraps to the last");
    Press(viewer, Keys.Right);
    Check(viewer.Current?.Name == "Big" && WaitFor(Loaded), "Right from the last texture wraps to the first, and its map loads");

    // The strip of textures under the stage
    var strip = viewer.Strip;
    int CurrentPosition() => model.Shown.FindIndex(e => e == viewer.Current);
    // Scrolls the thumbnail into view with the wheel, then clicks it
    void ClickThumb(int position)
    {
        while (strip.ThumbBounds(position).Right > strip.Width || strip.ThumbBounds(position).X < 0)
        {
            Native.Wheel(strip.Handle, strip.ThumbBounds(position).X < 0 ? 120 : -120, strip.PointToScreen(new Point(5, 5)));
            Pump(30);
        }
        Native.Click(strip, Center(strip.ThumbBounds(position)));
        Pump(100);
    }
    Check(strip.Visible && strip.Count == model.Shown.Count && strip.CurrentPosition == CurrentPosition(), $"a texture shows the strip with the viewer's {strip.Count} entries and the current one marked");
    Check(strip.Height > 0 && strip.Width == stage.Width && stage.Height + strip.Height == viewer.ClientSize.Height && viewer.Panel.Height == viewer.ClientSize.Height, "the strip takes its height from the stage, and the panel keeps the full height");
    Check(WaitFor(() => strip.PendingThumbnails == 0 && strip.LoadedThumbnails > 0) && strip.LoadedThumbnails < strip.Count, $"only the thumbnails in view load ({strip.LoadedThumbnails} of {strip.Count})");
    Press(viewer, Keys.Right);
    Check(strip.CurrentPosition == CurrentPosition() && CurrentPosition() == 1, "stepping moves the outline to the next thumbnail");
    int middle = strip.Count / 2;
    ClickThumb(middle);
    Check(viewer.Current == model.Shown[middle] && viewer.FileIndex == 0 && strip.CurrentPosition == middle && viewer.PositionText == $"{middle + 1} of {model.Shown.Count}", "clicking a thumbnail goes to that entry");
    Check(Math.Abs(Center(strip.ThumbBounds(middle)).X - strip.Width / 2) <= 1, "the strip centers the current thumbnail");
    int scrolledTo = strip.ThumbBounds(0).X;
    Native.Wheel(strip.Handle, -120, strip.PointToScreen(new Point(5, 5)));
    Pump(100);
    Check(strip.ThumbBounds(0).X < scrolledTo && viewer.Current == model.Shown[middle], "the wheel over the strip scrolls it and keeps the current entry");
    Native.Wheel(strip.Handle, 120 * 100, strip.PointToScreen(new Point(5, 5)));
    Pump(100);
    Check(strip.ThumbBounds(0).X == Palette.Scale(12, strip) && viewer.Current == model.Shown[middle], "the wheel stops with the first thumbnail at the left edge");
    Native.Wheel(strip.Handle, -120 * 100, strip.PointToScreen(new Point(5, 5)));
    Pump(100);
    Check(strip.ThumbBounds(strip.Count - 1).Right == strip.Width - Palette.Scale(12, strip), "the wheel stops with the last thumbnail at the right edge");
    int bigPosition = PositionOf("Big"), check03 = PositionOf("Check 03"), check03a = PositionOf("Check 03a");
    ClickThumb(check03);
    Check(viewer.Current?.Name == "Check 03" && viewer.FileIndex == 0 && WaitFor(Loaded), "a click opens the entry at its cover file");
    Press(viewer, Keys.D2);
    ClickThumb(check03a);
    Check(viewer.Current?.Name == "Check 03a" && viewer.FileIndex == 1 && form.ActiveControl == viewer, "a click keeps the kind of map shown, and the viewer keeps the keyboard");
    ClickThumb(bigPosition);
    Check(viewer.Current?.Name == "Big" && viewer.FileIndex == 0, "a click on an entry without that kind opens its cover file");
    ClickThumb(CurrentPosition());
    Check(viewer.Current?.Name == "Big", "a click on the current thumbnail stays on it");
    ClickThumb(check03);
    Press(viewer, Keys.D2);
    Check(WaitFor(() => strip.PendingThumbnails == 0), "the strip's thumbnails finish loading");
    Shot(form, "21-texture-strip.png");
    ClickThumb(bigPosition);

    // A rename while the map is still loading restarts the load on the new name
    var bigFile = stage.path ?? "";
    var renamedBig = bigFile + ".renamed.png";
    stage.ShowMap(bigFile, SampleSpace.Srgb);
    File.Move(bigFile, renamedBig);
    stage.Retarget(renamedBig, SampleSpace.Srgb);
    Check(WaitFor(Loaded) && stage.path == renamedBig, $"a rename while a map loads restarts the load on the new name ({stage.message}, {stage.image != null}, {stage.path})");
    File.Move(renamedBig, bigFile);
    stage.Retarget(bigFile, SampleSpace.Srgb);

    // A kind change into another sample space shrinks the shown map again in that space, keeping the old image on screen meanwhile
    var shownImage = stage.image;
    stage.Retarget(bigFile, SampleSpace.Normal);
    Check(stage.image == shownImage && WaitFor(() => stage.image != shownImage && Loaded()), "a kind change into another sample space loads the shown map again, without clearing it first");
    stage.Actual();
    WaitFor(() => stage.ImageSide == 3200);
    var fullImage = stage.image;
    stage.Retarget(bigFile, SampleSpace.Srgb);
    Pump(300);
    Check(stage.ImageSide == 3200 && stage.image == fullImage, "a map shown at full resolution isn't decoded again for a new sample space, since it isn't shrunk");
    stage.Fit();

    // A full-size load that failed is tried again once the map has a new name
    WaitFor(() => stage.ImageSide < 3200);
    File.Move(bigFile, renamedBig);
    stage.Actual();
    Check(WaitFor(() => stage.HasDetailFailed) && stage.image != null, "a full-size load of a missing file fails and leaves the image showing");
    stage.Retarget(renamedBig, SampleSpace.Srgb);
    Check(!stage.HasDetailFailed, "a new name clears the failed full-size load");
    stage.Fit();
    stage.Actual();
    Check(WaitFor(() => stage.ImageSide == 3200), "the full-size load runs again on the new name");
    File.Move(renamedBig, bigFile);
    stage.Retarget(bigFile, SampleSpace.Srgb);
    stage.Fit();

    bool hadRowThumbs = WaitFor(() => viewer.Panel.LoadedThumbnails > 0);
    Press(viewer, Keys.Escape);
    Check(!viewer.IsOpen && stage.image == null && form.ActiveControl == grid, "Esc closes the viewer, frees the image and returns focus to the grid");
    Check(hadRowThumbs && viewer.Panel.LoadedThumbnails == 0, "closing the viewer frees its rows' thumbnails");
    grid.ClickAt(BodyPoint(PositionOf("Check 03")), Keys.None);
    Check(WaitFor(Loaded) && viewer.FileIndex == 0, "a texture opens at its Color map");
    Press(viewer, Keys.D2);
    Check(viewer.FileIndex == 1 && WaitFor(Loaded) && viewer.Current?.Files[1].Kind == MapKind.Normal, "a number key picks that map");
    Shot(form, "13-viewer-normal.png");
    Press(viewer, Keys.Right);
    Check(viewer.Current?.Name == "Check 03a" && viewer.FileIndex == 1, "stepping keeps the kind of map");
    Press(viewer, Keys.D9);
    Check(viewer.FileIndex == 1, "a number past the last map stays on the last");
    Press(viewer, Keys.Up);
    Press(viewer, Keys.Up);
    Check(viewer.FileIndex == 0, "Up and Down move between maps without wrapping");
    var search = Descendants(form).OfType<TextBox>().First();
    form.ActiveControl = search;
    Press(search, Keys.Right);
    Check(viewer.Current?.Name == "Check 03a", "arrow keys are left to a text box that has the keyboard");
    form.ActiveControl = viewer;
    Press(viewer, Keys.NumPad1);
    Check(viewer.FileIndex == 0, "the number pad picks maps like the digit row");
    Press(viewer, Keys.Tab);
    Check(viewer.ContainsFocus && form.ActiveControl != grid, "Tab stays inside the viewer");
    Press(viewer, Keys.Tab);
    Press(viewer, Keys.Right);
    Check(viewer.Current?.Name == "Check 04", "arrows step even when a viewer button has the keyboard");
    Press(viewer, Keys.Left);
    form.ActiveControl = viewer;
    stage.ZoomAt(new Point(100, 100), 1.5);
    var zoomBefore = (stage.scale, stage.Offset);

    SetState(FormWindowState.Minimized);
    Check(stage.image == null && strip.LoadedThumbnails == 0, "minimizing frees the viewer's image and the strip's thumbnails");
    SetState(FormWindowState.Normal);
    Check(WaitFor(() => strip.LoadedThumbnails > 0), "restoring loads the strip's visible thumbnails again");
    Check(WaitFor(Loaded) && (stage.scale, stage.Offset) == zoomBefore && stage.Mode == ImageStage.ViewMode.Free, $"restoring loads it again with the zoom and position kept ({zoomBefore} then {(stage.scale, stage.Offset)}, {stage.Mode}, loaded {Loaded()})");
    Press(viewer, Keys.Escape);

    model.SetSide(BrowseSide.Audio);
    Pump(100);
    grid.ClickAt(BodyPoint(0), Keys.None);
    Check(viewer.IsOpen && !stage.Visible && !strip.Visible && viewer.Bounds == form.ClientRectangle, "a sound shows only the panel, over the dimmed window, with no strip");
    Shot(form, "14-viewer-sound.png");
    Press(viewer, Keys.Right);
    Check(viewer.Current == model.Shown[1], "arrows step through sounds");
    Press(viewer, Keys.Escape);
    Check(!viewer.IsOpen, "closing a sound's panel hides the veil");
    model.SetSide(BrowseSide.Textures);
    WaitFor(ThumbsReady);

    // ====================
    // Editing
    // ====================
    var panel = viewer.Panel;
    string? question = null;
    string? confirmText = null;
    // Responds to the confirm card the action opens on the dialog host
    void OnConfirm(Action<ConfirmCard> respond, Action action)
    {
        question = null;
        action();
        if (!form.dialogs.IsShowing(form.confirm))
            return;
        question = form.confirm.message.Text;
        respond(form.confirm);
        Pump(100);
    }
    void Answer(bool accept, string? shot, Action action) => OnConfirm(card =>
    {
        confirmText = card.confirmButton.Text;
        if (shot != null)
            Shot(form, shot);
        (accept ? card.confirmButton : card.CancelButton).PerformClick();
    }, action);
    bool Waited(Func<bool> done, out long milliseconds)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        bool ok = WaitFor(done);
        milliseconds = watch.ElapsedMilliseconds;
        return ok;
    }
    var editMe = live.Add(new EntryDetails("Edit Me", ["bench"], "", new LicenseInfo(), Shelf.Textures), [new(jpg, MapKind.Color, ""), new(tif, MapKind.Normal, ""), new(psd, MapKind.Roughness, "")], false, [], _ => { });
    string editId = editMe.Id;
    model.SetEntries(live.All());
    viewer.Open(live, model.Shown, editMe);
    Check(panel.nameField.Box.Text == "Edit Me" && panel.metadata.TagEditor.Tags.SequenceEqual(["bench"]) && panel.rows.Count == 3 && panel.saveLabel.Text == "", "the panel shows the entry's name, tags and three map rows");
    Check(panel.rows.Select(r => r.kindBox.SelectedIndex).SequenceEqual([(int)MapKind.Color, (int)MapKind.Normal, (int)MapKind.Roughness]) && panel.rows[0].IsShown && !panel.rows[1].IsShown, "each row shows its map's kind, and the cover's row is the one shown");
    WaitFor(Loaded);
    // The view pills in order: Fit, 100%, Tiled
    bool Lit(int pill) => panel.viewPills.pills[pill].IsOn;
    Check(Lit(0) && !Lit(1) && !Lit(2), "the Fit pill is lit while the map is fitted");
    panel.viewPills.ClickPill(1);
    Check(stage.Mode == ImageStage.ViewMode.Actual && Lit(1) && !Lit(0), "100% shows the map at 100% and lights its pill");
    panel.viewPills.ClickPill(2);
    Check(stage.IsTiled && Lit(2), "Tiled tiles the map and lights its pill");
    panel.viewPills.ClickPill(2);
    panel.viewPills.ClickPill(0);
    Check(stage.Mode == ImageStage.ViewMode.Fit && !stage.IsTiled && Lit(0) && !Lit(2), "Fit and Tiled again put both back");
    Press(viewer, Keys.T);
    Check(stage.IsTiled && Lit(2), "a view key lights the matching pill too");
    Press(viewer, Keys.T);
    panel.rows[1].ClickPart(FileRow.RowPart);
    Check(viewer.FileIndex == 1 && panel.rows[1].IsShown && !panel.rows[0].IsShown, "clicking a row shows that map");
    panel.rows[0].ClickPart(FileRow.RowPart);
    Shot(form, "15-panel-texture.png");

    // A short window makes the body scroll with the native bar, never sideways
    var body = panel.body;
    var kindBox = panel.rows[0].kindBox;
    Resize(form, 1280, 520);
    Check(body.VerticalScroll.Visible && !body.HorizontalScroll.Visible, "a short window gives the body a vertical bar and no horizontal one");
    Shot(form, "20-panel-short.png");
    form.ActiveControl = panel.deleteButton;
    Check(WaitFor(() => body.AutoScrollPosition.Y < 0) && panel.deleteButton.Bottom + body.AutoScrollPosition.Y <= body.Height, "focusing the last control scrolls it into view");
    body.AutoScrollPosition = Point.Empty;
    int kindChoice = kindBox.SelectedIndex;
    Native.Wheel(kindBox.Handle, -120, kindBox.PointToScreen(Point.Empty));
    Pump(100);
    Check(body.AutoScrollPosition.Y < 0 && kindBox.SelectedIndex == kindChoice, "the wheel over a closed kind list scrolls the panel and keeps the choice");
    body.AutoScrollPosition = Point.Empty;
    Native.Wheel(panel.rows[1].Handle, -120, panel.rows[1].PointToScreen(new Point(5, 5)));
    Pump(100);
    Check(body.AutoScrollPosition.Y < 0, "the wheel over a row scrolls the panel");
    body.AutoScrollPosition = Point.Empty;
    // A click on the panel's own surface takes the keyboard from the text box and saves its edit
    form.ActiveControl = panel.metadata.NotesField.Box;
    panel.metadata.NotesField.Box.Text = "surface";
    Native.Mouse(body.Controls[0].Handle, Native.MouseDown, new Point(2, 2));
    Pump(100);
    Check(form.ActiveControl != panel.metadata.NotesField.Box && live.Get(editId).Notes == "surface", "a click on the panel's surface saves the edit and takes the keyboard from the text box");
    // Tab goes through the name, the file rows, the fields in order, and Delete last
    var tabOrder = new List<Control>();
    for (var next = panel.GetNextControl(null, true); next != null; next = panel.GetNextControl(next, true))
        if (next.TabStop && next.CanSelect)
            tabOrder.Add(next);
    Control[] expectedOrder = [panel.nameField.Box, panel.rows[0].kindBox, panel.rows[1].kindBox, panel.rows[2].kindBox, panel.metadata.TagEditor.input, panel.metadata.NotesField.Box, panel.metadata.NameField.Box, panel.metadata.SourceField.Box, panel.metadata.TermsField.Box, panel.deleteButton];
    Check(tabOrder.Intersect(expectedOrder).SequenceEqual(expectedOrder) && tabOrder[0] == panel.nameField.Box, "Tab goes through the name, the maps, the fields in order, and Delete last");
    kindBox.DroppedDown = true;
    Check(kindBox.DroppedDown && !viewer.HandleKey(Keys.Escape, kindBox, true) && viewer.IsOpen, "Esc is left to a list while it is open");
    kindBox.DroppedDown = false;
    Resize(form, 1280, 800);

    // Keys typed into a text box stay with it; Esc still closes the viewer
    form.ActiveControl = panel.metadata.NotesField.Box;
    Press(panel.metadata.NotesField.Box, Keys.Right);
    Press(panel.metadata.NotesField.Box, Keys.T);
    Check(viewer.Current == editMe && !stage.IsTiled, "arrow and view keys typed into the notes box do not reach the viewer");
    Press(panel.metadata.NotesField.Box, Keys.Escape);
    Check(!viewer.IsOpen, "Esc closes the viewer from a text box");
    viewer.Open(live, model.Shown, editMe);
    WaitFor(Loaded);

    // Rename: the save waits for the delay, then lands in the library and the grid
    panel.nameField.Box.Text = "Edited Name";
    Check(panel.saveLabel.Text == "Editing…" && live.Get(editId).Name == "Edit Me", "typing shows Editing… and saves nothing yet");
    Check(Waited(() => live.Get(editId).Name == "Edited Name", out var delay) && delay >= 400, $"the name is saved after the delay ({delay} ms)");
    Check(panel.saveLabel.Text == "Saved" && viewer.Current == editMe, "the indicator reads Saved and the viewer stays on the entry");
    var edited = live.Get(editId);
    Check(edited.Files.All(f => f.File.StartsWith("edited_name_") && File.Exists(Path.Combine(live.FolderOf(editId), f.File))) && panel.rows[0].File.File == edited.Files[0].File, "the files are renamed with the entry and the rows follow");
    Check(stage.path == Path.Combine(live.FolderOf(editId), edited.Files[viewer.FileIndex].File), "the stage follows the renamed file");
    model.SetQuery("edited name");
    Check(model.Shown.Any(e => e.Id == editId), "the grid's search sees the new name");
    model.SetQuery("");

    // A second click soon after the first counts as a click in a drawn control
    int rowClicks = 0;
    Action<FileRow> countClick = _ => rowClicks++;
    panel.rows[0].OnSelected += countClick;
    Native.QuickClicks(panel.rows[0].Handle, new Point(Palette.Scale(60, panel.rows[0]), Palette.Scale(10, panel.rows[0])));
    panel.rows[0].OnSelected -= countClick;
    Check(rowClicks == 2, $"two quick clicks on a drawn control are two clicks ({rowClicks})");

    // Tags
    panel.metadata.TagEditor.input.Text = "moss";
    Press(panel.metadata.TagEditor.input, Keys.Enter);
    Check(panel.metadata.TagEditor.Tags.SequenceEqual(["bench", "moss"]) && panel.metadata.TagEditor.input.Text.Length == 0, "Enter adds the typed tag as a chip");
    Check(WaitFor(() => live.Get(editId).Tags.SequenceEqual(["bench", "moss"])), "the added tag is saved");
    var removeAt = panel.metadata.TagEditor.RemoveBounds(1);
    panel.metadata.TagEditor.ClickAt(Center(removeAt));
    Check(panel.metadata.TagEditor.Tags.SequenceEqual(["bench"]) && WaitFor(() => live.Get(editId).Tags.SequenceEqual(["bench"])), "a chip's × removes the tag and saves");
    panel.metadata.TagEditor.input.Text = "temp";
    Press(panel.metadata.TagEditor.input, Keys.Enter);
    Press(panel.metadata.TagEditor.input, Keys.Back);
    Check(panel.metadata.TagEditor.Tags.SequenceEqual(["bench"]), "Backspace in the empty field removes the last chip");
    panel.metadata.TagEditor.input.Text = "Pending, Other";
    panel.SaveNow();
    Check(live.Get(editId).Tags.SequenceEqual(["bench", "other", "pending"]) && panel.metadata.TagEditor.Tags.Count == 3, "text still in the tag field is added and saved when the viewer saves");
    panel.metadata.TagEditor.input.Text = "";
    Press(panel.metadata.TagEditor.input, Keys.Back);
    Press(panel.metadata.TagEditor.input, Keys.Back);
    panel.SaveNow();
    Check(live.Get(editId).Tags.SequenceEqual(["bench"]), "Backspace twice drops the last two chips");
    // Text that only starts like a suggestion is not added by a change of the text
    panel.metadata.TagEditor.input.Text = "sto";
    Check(panel.metadata.TagEditor.Tags.SequenceEqual(["bench"]), "text that only starts like a suggestion is not added");
    panel.metadata.TagEditor.input.Text = "";

    // The autosave leaves text still being typed in the tag box alone; a save from outside takes it
    panel.metadata.TagEditor.input.Text = "bri";
    panel.metadata.NotesField.Box.Text = "Typed meanwhile";
    Check(Waited(() => live.Get(editId).Notes == "Typed meanwhile", out delay) && panel.metadata.TagEditor.input.Text == "bri" && panel.metadata.TagEditor.Tags.SequenceEqual(["bench"]) && live.Get(editId).Tags.SequenceEqual(["bench"]), $"the autosave does not turn half-typed text into a tag ({delay} ms, \"{panel.metadata.TagEditor.input.Text}\")");
    panel.SaveNow();
    Check(live.Get(editId).Tags.SequenceEqual(["bench", "bri"]) && panel.metadata.TagEditor.input.Text.Length == 0, "an explicit save takes the typed text as a tag");
    panel.metadata.TagEditor.ClickAt(Center(panel.metadata.TagEditor.RemoveBounds(1)));
    panel.SaveNow();
    Check(live.Get(editId).Tags.SequenceEqual(["bench"]), "the extra tag is removed again");

    // Enter in a one-line box is swallowed, so it doesn't beep; a text area keeps it
    Check(Native.Press(panel.nameField.Box, '\r').Handled && Native.Press(panel.metadata.NameField.Box, '\r').Handled && !Native.Press(panel.metadata.NotesField.Box, '\r').Handled, "Enter is swallowed in a one-line text box and not in a text area");

    // Notes and license
    var coverKey = ThumbCache.KeyOf(live, editId, edited.Files[0]);
    panel.metadata.NotesField.Box.Text = "Mossy wall";
    panel.metadata.NameField.Box.Text = "CC BY 4.0";
    panel.metadata.SourceField.Box.Text = "https://example.com/wall";
    panel.metadata.TermsField.Box.Text = "Credit: Someone";
    Check(Waited(() => live.Get(editId).License.Text == "Credit: Someone", out delay), $"notes and license fields autosave together ({delay} ms)");
    Check(edited.Notes == "Mossy wall" && edited.License.Name == "CC BY 4.0" && edited.License.Source == "https://example.com/wall", "the license name and source are saved with the notes");
    model.SetQuery("someone");
    Check(model.Shown.Any(e => e.Id == editId), "the grid's search sees the license text");
    model.SetQuery("");

    // A kind change saves at once and renames the file
    var normalName = panel.rows[1].File.File;
    var notesBefore = panel.metadata.NotesField.Box.Text;
    panel.rows[1].kindBox.SelectedIndex = (int)MapKind.Height;
    panel.metadata.NotesField.Box.Text = notesBefore + " meanwhile";
    panel.SaveNow();
    Check(edited.Notes == notesBefore + " meanwhile" && edited.Files[1].Kind == MapKind.Normal && edited.Files[1].File == normalName, "a kind list that only moves to another choice saves nothing until a choice is picked, even when another edit saves");
    panel.rows[1].kindBox.SelectedIndex = (int)MapKind.Height;
    Native.Raise(panel.rows[1].kindBox, "OnDropDownClosed", EventArgs.Empty);
    Check(WaitFor(() => panel.rows[1].kindBox.SelectedIndex == (int)MapKind.Normal), "a kind list closed without a pick shows the saved kind again");
    panel.metadata.NotesField.Box.Text = notesBefore;
    panel.SaveNow();
    Native.Pick(panel.rows[1].kindBox, (int)MapKind.Height);
    Check(edited.Files[1].Kind == MapKind.Height && edited.Files[1].File.Contains("height") && File.Exists(Path.Combine(live.FolderOf(editId), edited.Files[1].File)) && !File.Exists(Path.Combine(live.FolderOf(editId), normalName)), "changing a map's kind saves at once and renames its file");
    Check(panel.rows[1].File.File == edited.Files[1].File && panel.saveLabel.Text == "Saved", "the row shows the new file name");
    Check(WaitFor(() => File.Exists(live.ThumbPath(editId, edited.Files[1].File))), "a kind change into another sample space gets its thumbnail after the save, made off the UI thread");
    Check(ThumbCache.KeyOf(live, editId, edited.Files[0]) == coverKey, "saves that rename nothing keep the cover's thumbnail key, so it isn't loaded again");
    Shot(form, "16-panel-edited.png");

    // Two maps of one size that swap kinds swap names too, so the map now at a name gets a new thumbnail key
    var colorMap = new EntryFile { File = "swap_color.tga", Kind = MapKind.Color, Bytes = 1000 };
    var normalMap = new EntryFile { File = "swap_normal.tga", Kind = MapKind.Normal, Bytes = 1000 };
    var keyBefore = ThumbCache.KeyOf(live, editId, colorMap);
    normalMap.File = "swap_color.tga";
    normalMap.Kind = MapKind.Color;
    Check(ThumbCache.KeyOf(live, editId, normalMap) != keyBefore, "a map renamed to another map's old name and kind doesn't take its thumbnail key");

    // A button with the keyboard draws a focus ring once keys have been used, and the confirm starts on Cancel
    Color EdgeOf(FlatButton button, int x)
    {
        using var picture = new Bitmap(button.Width, button.Height);
        button.DrawToBitmap(picture, new Rectangle(Point.Empty, button.Size));
        return picture.GetPixel(x, button.Height / 2);
    }
    OnConfirm(card =>
    {
        var cancelButton = card.CancelButton;
        Native.ShowFocusCues(form.Handle);
        Pump(100);
        var ringed = EdgeOf(cancelButton, 1);
        bool startedOnCancel = form.ActiveControl == cancelButton && cancelButton.Focused;
        form.ActiveControl = card.confirmButton;
        Pump(100);
        Check(startedOnCancel && EdgeOf(cancelButton, 1) != ringed, $"a confirm starts on Cancel and the button with the keyboard draws a focus ring ({ringed}, then {EdgeOf(cancelButton, 1)})");
        cancelButton.PerformClick();
    }, () => panel.rows[2].ClickPart(FileRow.RemovePart));

    // Removing a map asks first
    var roughName = panel.rows[2].File.File;
    Answer(false, null, () => panel.rows[2].ClickPart(FileRow.RemovePart));
    Check(question == $"Remove the roughness map {roughName}? The file goes to the Recycle Bin." && edited.Files.Count == 3 && panel.rows.Count == 3, $"Cancel keeps the map (\"{question}\")");
    Answer(true, "17-confirm-remove.png", () => panel.rows[2].ClickPart(FileRow.RemovePart));
    Check(edited.Files.Count == 2 && panel.rows.Count == 2 && !File.Exists(Path.Combine(live.FolderOf(editId), roughName)) && !File.Exists(live.ThumbPath(editId, roughName)), "OK removes the map's file and its row");
    Check(viewer.FileIndex == 0 && panel.rows[0].IsShown, "the viewer stays on a map that is left");

    // A pending edit saves before the viewer steps on
    panel.nameField.Box.Text = "Edited Again";
    form.ActiveControl = viewer;
    Press(viewer, Keys.Right);
    Check(edited.Name == "Edited Again" && viewer.Current != editMe, "stepping to the next texture saves a pending edit first");
    Press(viewer, Keys.Left);
    Check(viewer.Current == editMe && panel.nameField.Box.Text == "Edited Again", "stepping back shows the saved name");

    // Delete asks first and removes the entry from the library, the grid and the viewer
    var focusBeforeConfirm = form.ActiveControl;
    Answer(false, null, panel.deleteButton.PerformClick);
    Check(question == "Delete \"Edited Again\"? Its folder goes to the Recycle Bin." && live.All().Any(e => e.Id == editId) && viewer.IsOpen, $"Cancel keeps the entry (\"{question}\")");
    Check(form.ActiveControl == focusBeforeConfirm, $"after Cancel the keyboard goes back to where it was ({form.ActiveControl?.GetType().Name})");
    Answer(true, "18-confirm-delete.png", panel.deleteButton.PerformClick);
    Pump(100);
    Check(live.All().All(e => e.Id != editId) && !Directory.Exists(live.FolderOf(editId)) && !viewer.IsOpen && model.Shown.All(e => e.Id != editId), "OK deletes the entry's folder and closes the viewer");
    Check(Descendants(form).OfType<OverlayLabel>().Any(l => l.Visible && l.Text == "Deleted Edited Again"), "a toast says what was deleted");

    // Files added to the open texture leave the map shown and its zoom alone
    var grow = live.Add(new EntryDetails("Grow Me", [], "", new LicenseInfo(), Shelf.Textures), [new(jpg, MapKind.Color, "")], false, [], _ => { });
    model.SetEntries(live.All());
    viewer.Open(live, model.Shown, grow);
    WaitFor(Loaded);
    stage.ZoomAt(new Point(100, 100), 1.5);
    var zoomedImage = stage.image;
    var zoomedScale = stage.scale;
    live.AddFiles(grow.Id, [new(tif, MapKind.Normal, "")], false, [], _ => { });
    viewer.Reload();
    Pump(300);
    Check(panel.rows.Count == 2 && stage.image == zoomedImage && stage.scale == zoomedScale && Loaded(), "adding files to the open texture keeps the map shown and its zoom");
    viewer.Close();

    // A save that fails after the details are written still reports the entry changed, and the next save tries again
    var lockMe = live.Add(new EntryDetails("Lock Me", [], "", new LicenseInfo(), Shelf.Textures), [new(jpg, MapKind.Color, "")], false, [], _ => { });
    model.SetEntries(live.All());
    viewer.Open(live, model.Shown, lockMe);
    int changedCount = 0;
    panel.OnEntryChanged += _ => changedCount++;
    var lockedFile = Path.Combine(live.FolderOf(lockMe.Id), lockMe.Files[0].File);
    var lockStream = new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.Read);
    panel.nameField.Box.Text = "Locked Name";
    panel.SaveNow();
    Check(panel.saveLabel.Text == "Not saved" && changedCount == 1, $"a save that fails after writing the details says Not saved and reports the entry changed ({panel.saveLabel.Text}, {changedCount})");
    lockStream.Dispose();
    panel.SaveNow();
    Check(panel.saveLabel.Text == "Saved" && changedCount == 2 && live.Get(lockMe.Id).Files.All(f => File.Exists(Path.Combine(live.FolderOf(lockMe.Id), f.File))), "the next save tries again and lands");
    viewer.Close();

    // A sound: takes with labels and lengths, play, shelf, remove
    model.SetSide(BrowseSide.Audio);
    var door = model.Shown.First(e => e.Name == "Door Open");
    viewer.Open(live, model.Shown, door);
    Check(panel.rows.Count == 2 && panel.rows[0].takeTitle == "Take 1" && panel.rows[1].takeTitle == "Take 2", "a sound's rows are labeled by take");
    int playedIndex = -1;
    panel.OnPlayClicked += index => playedIndex = index;
    panel.rows[1].ClickPart(FileRow.PlayPart);
    Check(playedIndex == 1 && viewer.FileIndex == 1 && panel.rows[1].IsShown, "a play button shows its row and raises its event");
    // The settings are silent (volume 0); the press only needs to light and clear the row
    Check(panel.rows[1].IsPlaying && !panel.rows[0].IsPlaying, "the row of the file playing shows its stop square");
    panel.rows[1].ClickPart(FileRow.PlayPart);
    Check(!panel.rows[1].IsPlaying, "pressing it again stops the sound");
    Check(panel.playbackRow.Visible && panel.loopBox.Text == "Loop" && !panel.loopBox.Checked && panel.volumeSlider.Value == 0, "a sound's panel shows the Loop and Volume row with the saved values");
    panel.loopBox.Checked = true;
    panel.volumeSlider.Value = 40;
    Native.Mouse(panel.volumeSlider.Handle, Native.MouseUp, Point.Empty);
    Pump(100);
    var savedSettings = Settings.Load(settingsPath);
    Check(savedSettings.LoopSounds && savedSettings.Volume == 40, $"Loop and Volume are saved ({savedSettings.LoopSounds}, {savedSettings.Volume})");
    Shot(form, "20-panel-loop-volume.png");
    panel.loopBox.Checked = false;
    panel.volumeSlider.Value = 0;
    var soundShelves = Enum.GetValues<Shelf>().Where(s => s.IsSound()).ToList();
    int otherShelf = soundShelves.IndexOf(door.Shelf == Shelf.Music ? Shelf.Sfx : Shelf.Music);
    var shelfBefore = live.Get(door.Id).Shelf;
    panel.shelfBox.SelectedIndex = otherShelf;
    Pump(900);
    Check(live.Get(door.Id).Shelf == shelfBefore, "a shelf list that only moves to another choice saves nothing until a choice is picked");
    var doorNotes = panel.metadata.NotesField.Box.Text;
    panel.metadata.NotesField.Box.Text = doorNotes + " meanwhile";
    panel.SaveNow();
    Check(live.Get(door.Id).Notes == doorNotes + " meanwhile" && live.Get(door.Id).Shelf == shelfBefore, "a shelf list that only moves to another choice keeps the saved shelf, even when another edit saves");
    panel.metadata.NotesField.Box.Text = doorNotes;
    Native.Raise(panel.shelfBox, "OnDropDownClosed", EventArgs.Empty);
    Check(WaitFor(() => panel.shelfBox.SelectedIndex == soundShelves.IndexOf(shelfBefore)), "a shelf list closed without a pick shows the saved shelf again");
    Native.Pick(panel.shelfBox, otherShelf);
    Check(WaitFor(() => live.Get(door.Id).Shelf != Shelf.Sfx), "the shelf list saves its change");
    var takeName = panel.rows[1].File.File;
    Answer(true, null, () => panel.rows[1].ClickPart(FileRow.RemovePart));
    Check(question == $"Remove Take 2, {takeName}? The file goes to the Recycle Bin." && door.Files.Count == 1 && panel.rows.Count == 1, $"removing a take asks with its label (\"{question}\")");
    Shot(form, "19-panel-sound.png");
    // Only the first space of a take's label becomes a dot
    viewer.Open(live, model.Shown, model.Shown.First(e => e.Name == "Typing Theme"));
    Check(panel.rows.Select(r => r.takeTitle).SequenceEqual(["Orchestral · Loop", "Retro · Loop"]), "a take's label shows a dot for its first space");
    viewer.Close();
    model.SetSide(BrowseSide.Textures);
    viewer.Open(live, model.Shown, model.Shown[0]);
    Check(!panel.playbackRow.Visible, "a texture's panel has no Loop and Volume row");
    viewer.Close();

    // ====================
    // Export
    // ====================
    var dialogs = form.dialogs;
    var exporter = form.exporter;
    var status = Descendants(form).OfType<OverlayLabel>().First(l => l.Anchor != AnchorStyles.Bottom);
    // "/" jumps to the search box, so the same key must not while a dialog is open
    grid.Focus();
    Native.Char(grid.Handle, '/');
    Pump(100);
    Check(form.ActiveControl is TextBox, "\"/\" goes to the search box when no dialog is open");
    grid.Focus();
    string[] exportNames = ["Check 01", "Check 03"];
    foreach (var name in exportNames)
        model.TogglePick(PositionOf(name));
    var exportEntries = exportNames.Select(n => model.Shown[PositionOf(n)]).ToList();
    // An earlier check's toast would sit in the picture and above the dialog
    toast.SetText("");
    form.selectionBar.Controls.OfType<FlatButton>().First(b => b.Text == "Export…").PerformClick();
    Pump(100);
    var exportKinds = exportEntries.SelectMany(e => e.Files).Select(f => f.Kind).Distinct().Order().ToList();
    int largestSide = exportEntries.SelectMany(e => e.Files).Max(f => Math.Max(f.Width, f.Height));
    Check(dialogs.IsOpen && dialogs.Bounds == form.ClientRectangle && exporter.Visible && form.ActiveControl == dialogs, "Export in the selection bar opens the dialog over the whole window and takes the keyboard");
    Check(form.Controls.GetChildIndex(dialogs) < form.Controls.GetChildIndex(form.selectionBar) && form.Controls.GetChildIndex(dialogs) < form.Controls.GetChildIndex(viewer), "the dialog is above the selection bar and the viewer");
    Check(exporter.titleLabel.Text == "Export 2 textures", $"the title counts the textures (\"{exporter.titleLabel.Text}\")");
    Check(exporter.kindBoxes.Keys.SequenceEqual(exportKinds) && exporter.kindBoxes.All(p => p.Value.Checked && p.Value.Text == Names.Kind(p.Key)), $"the maps listed are the kinds the textures have, all ticked ({string.Join(", ", exporter.kindBoxes.Values.Select(b => b.Text))})");
    int[] expectedSizes = [0, .. new[] { 8192, 4096, 2048, 1024, 512, 256, 128, 64, 32 }.Where(s => s < largestSide)];
    Check(exporter.sizeBox.Items[0]?.ToString() == "Full size" && exporter.sizeChoices.SequenceEqual(expectedSizes) && exporter.sizeBox.Items.Count == expectedSizes.Length && exporter.sizeBox.SelectedIndex == 0, $"the sizes start at Full size and are all below the largest side of {largestSide} px ({string.Join(", ", exporter.sizeBox.Items.Cast<object>())})");
    Check(exporter.formatBox.Items.Cast<object>().Select(i => i.ToString()).SequenceEqual(["Same as the original", "PNG", "JPG"]) && exporter.folderField.Box.Text == exportRoot && exporter.resultLabel.Text == "", "the format list, the folder and an empty result are shown");
    Check(exporter.picksTitle.Visible && exporter.picksTitle.Text == "MAPS" && exporter.sizeTitle.Visible && !exporter.audioHint.Visible && !exporter.sfxLoudnessBox.Visible && !exporter.musicLoudnessBox.Visible, "a texture export shows the maps and the size and not the audio hint or loudness");
    Shot(form, "22-export.png");
    // "/" does not jump to the search box, Tab stays in the dialog, and an arrow key does not move the keyboard behind it
    Native.Char(dialogs.Handle, '/');
    Pump(100);
    Check(form.ActiveControl == dialogs, "\"/\" does not move the keyboard out of the dialog");
    bool stayed = true, onlyFields = true;
    var tabbedTo = new HashSet<Control>();
    for (int tabs = 0; tabs < 30; tabs++)
    {
        Press(form.ActiveControl ?? dialogs, Keys.Tab);
        stayed &= form.ActiveControl is { } active && (active == dialogs || dialogs.Contains(active));
        // The dialog itself is where Tab wraps around
        onlyFields &= form.ActiveControl is TextBoxBase or ComboBox or ButtonBase || form.ActiveControl == dialogs;
        if (form.ActiveControl is { } reached)
            tabbedTo.Add(reached);
    }
    Check(stayed && onlyFields && tabbedTo.Count > 3, $"Tab cycles through the dialog's own fields and buttons and never leaves it ({tabbedTo.Count} reached)");
    form.ActiveControl = dialogs;
    Press(dialogs, Keys.Right);
    Check(form.ActiveControl == dialogs, "an arrow key does not move the keyboard to a control behind the dialog");

    // Validation, saved choices and the export itself
    foreach (var box in exporter.kindBoxes.Values)
        box.Checked = false;
    exporter.exportButton.PerformClick();
    Check(toast.Visible && toast.Text == "Pick at least one map." && !Directory.Exists(exportRoot), "Export with no map ticked says so and writes nothing");
    Check(form.Controls.GetChildIndex(toast) < form.Controls.GetChildIndex(dialogs), "the toast is above the dialog");
    foreach (var box in exporter.kindBoxes.Values)
        box.Checked = true;
    exporter.folderField.Box.Text = "";
    exporter.exportButton.PerformClick();
    Check(toast.Text == "Pick a folder to export to." && !Directory.Exists(exportRoot), "Export with an empty folder says so");
    exporter.folderField.Box.Text = @"exports\here";
    exporter.exportButton.PerformClick();
    Check(toast.Text == @"Pick a full folder path for the export, such as D:\Exports." && exporter.resultLabel.Text == "" && exporter.exportButton.Enabled && settings.ExportFolder == exportRoot, "a folder that is not a full path is refused and the saved folder is kept");
    exporter.folderField.Box.Text = exportRoot;
    int pickedSize = exporter.sizeChoices.Length > 1 ? 1 : 0;
    exporter.sizeBox.SelectedIndex = pickedSize;
    exporter.formatBox.SelectedIndex = 1;
    exporter.exportButton.PerformClick();
    Check(!exporter.exportButton.Enabled && exporter.resultLabel.Text == "Exporting…", "Export disables its button and shows Exporting…");
    int expectedFiles = exportEntries.Sum(e => e.Files.Count);
    Check(WaitFor(() => exporter.resultLabel.Text.StartsWith("Wrote")), $"the export finishes (\"{exporter.resultLabel.Text}\")");
    Pump(200);
    int written = Directory.Exists(exportRoot) ? Directory.EnumerateFiles(exportRoot, "*", SearchOption.AllDirectories).Count() : 0;
    Check(exporter.resultLabel.Text == $"Wrote {expectedFiles} files to {exportRoot}" && written == expectedFiles && exporter.exportButton.Enabled && dialogs.IsOpen, $"the result counts the files written to the scratch folder ({written} on disk) and the dialog stays open");
    Check(!status.Visible && status.Text.Length == 0, "the status pill is empty once the export is done");
    var savedExport = Settings.Load(settingsPath);
    Check(savedExport.ExportSize == exporter.sizeChoices[pickedSize] && savedExport.ExportFormat == ExportFormat.Png && savedExport.ExportFolder == exportRoot, $"the size, format and folder are saved ({savedExport.ExportSize}, {savedExport.ExportFormat})");
    // A resize keeps the dialog centered, and the keyboard where it was
    form.ActiveControl = exporter.folderField.Box;
    Resize(form, 1000, 700);
    Check(dialogs.IsOpen && dialogs.Bounds == form.ClientRectangle && Math.Abs(exporter.Left + exporter.Width / 2 - dialogs.Width / 2) <= 1 && Math.Abs(exporter.Top + exporter.Height / 2 - dialogs.Height / 2) <= 1 && form.ActiveControl == exporter.folderField.Box, "a smaller window keeps the dialog open and centered, with the keyboard in the folder box");
    Shot(form, "24-export-resized.png");
    Resize(form, 1280, 800);
    // Open again: the saved choices come back
    Press(dialogs, Keys.Escape);
    Check(!dialogs.IsOpen && !exporter.Visible, "Esc closes the dialog");
    form.selectionBar.Controls.OfType<FlatButton>().First(b => b.Text == "Export…").PerformClick();
    Check(exporter.sizeBox.SelectedIndex == pickedSize && exporter.formatBox.SelectedIndex == 1 && exporter.resultLabel.Text == "", "reopening shows the saved size and format and no result");
    Check(Descendants(exporter).OfType<CheckBox>().Count() == exporter.kindBoxes.Count, "reopening leaves one check box per map in the dialog");
    Press(dialogs, Keys.Escape);
    // A window narrower than the card, or than the sidebar, still opens it
    Resize(form, 200, 700);
    form.selectionBar.Controls.OfType<FlatButton>().First(b => b.Text == "Export…").PerformClick();
    Pump(300);
    Check(dialogs.IsOpen && exporter.Width <= dialogs.Width && exporter.Visible, "a dialog opened over a 200 px wide window opens within it");
    Press(dialogs, Keys.Escape);
    Resize(form, 1280, 800);
    model.ClearPicks();

    // Sounds: no maps or size, and the 48 kHz hint
    model.SetSide(BrowseSide.Audio);
    foreach (var name in new[] { "Door Open", "Footsteps" })
        model.TogglePick(PositionOf(name));
    form.selectionBar.Controls.OfType<FlatButton>().First(b => b.Text == "Export…").PerformClick();
    Pump(100);
    Check(exporter.titleLabel.Text == "Export 2 sounds" && !exporter.picksTitle.Visible && exporter.kindBoxes.Count == 0 && exporter.takeBoxes.Count == 0 && !exporter.sizeTitle.Visible && !exporter.sizeBox.Visible && exporter.audioHint.Visible, "a sound export hides the maps, takes and size and shows the 48 kHz hint");
    Check(exporter.formatBox.Items.Cast<object>().Select(i => i.ToString()).SequenceEqual(["Same as the original", "WAV", "OGG"]), "the sound formats are the original, WAV and OGG");
    // Door Open moved to the Music shelf in the sound panel checks, so this export holds music and SFX
    Check(exporter.sfxLoudnessBox.Visible && exporter.musicLoudnessBox.Visible && exporter.sfxLoudnessBox.Items.Cast<object>().Select(i => i.ToString()).SequenceEqual(["As recorded", "-14 LUFS", "-16 LUFS", "-18 LUFS", "-20 LUFS", "-23 LUFS"])
        && exporter.sfxLoudnessBox.SelectedIndex == 0 && exporter.musicLoudnessBox.SelectedIndex == 0, "an export of music and SFX offers a loudness for each, starting as recorded");
    Shot(form, "23-export-sounds.png");
    exporter.formatBox.Focus();
    exporter.formatBox.DroppedDown = true;
    Check(exporter.formatBox.DroppedDown && !dialogs.HandleCommonKey(Keys.Escape, exporter.formatBox) && dialogs.IsOpen, "Esc is left to a list while it is open");
    exporter.formatBox.DroppedDown = false;
    var leveledRoot = exportRoot + " leveled";
    exporter.folderField.Box.Text = leveledRoot;
    exporter.sfxLoudnessBox.SelectedIndex = 3;
    exporter.exportButton.PerformClick();
    Check(WaitFor(() => exporter.resultLabel.Text.StartsWith("Wrote")) && Directory.EnumerateFiles(leveledRoot, "*", SearchOption.AllDirectories).Any(), $"a leveled sound export finishes (\"{exporter.resultLabel.Text}\")");
    Shot(form, "23a-export-leveled.png");
    Press(dialogs, Keys.Escape);
    form.selectionBar.Controls.OfType<FlatButton>().First(b => b.Text == "Export…").PerformClick();
    Pump(100);
    var savedLoudness = Settings.Load(settingsPath);
    Check(exporter.sfxLoudnessBox.SelectedIndex == 3 && savedLoudness.ExportSfxLoudness == -18 && savedLoudness.ExportMusicLoudness == null, "reopening shows the saved SFX loudness, and music keeps its own");
    Press(dialogs, Keys.Escape);
    model.ClearPicks();
    model.TogglePick(PositionOf("Footsteps"));
    form.selectionBar.Controls.OfType<FlatButton>().First(b => b.Text == "Export…").PerformClick();
    Pump(100);
    Check(exporter.sfxLoudnessBox.Visible && !exporter.musicLoudnessBox.Visible && exporter.sfxLoudnessBox.SelectedIndex == 3, "an SFX-only export shows only the SFX loudness, at its saved level");
    Shot(form, "23c-export-sfx-only.png");
    Press(dialogs, Keys.Escape);
    model.ClearPicks();

    // One sound with several takes: a box per take, all ticked, and none ticked is refused
    var takesSound = model.Shown.First(e => e.Files.Count > 1);
    model.TogglePick(model.Shown.IndexOf(takesSound));
    form.selectionBar.Controls.OfType<FlatButton>().First(b => b.Text == "Export…").PerformClick();
    Pump(100);
    Check(exporter.picksTitle.Visible && exporter.picksTitle.Text == "TAKES" && exporter.takeBoxes.Select(b => b.Text).SequenceEqual(takesSound.Files.Select((f, i) => Names.TakeTitle(f.Label, i))) && exporter.takeBoxes.All(b => b.Checked && b.Visible),
        $"one sound's export lists its takes, all ticked ({string.Join(", ", exporter.takeBoxes.Select(b => b.Text))})");
    Shot(form, "23b-export-takes.png");
    foreach (var box in exporter.takeBoxes)
        box.Checked = false;
    var takesRoot = exportRoot + " takes";
    exporter.folderField.Box.Text = takesRoot;
    exporter.exportButton.PerformClick();
    Check(toast.Text == "Pick at least one take." && !Directory.Exists(takesRoot), "Export with no take ticked says so and writes nothing");
    Press(dialogs, Keys.Escape);
    model.ClearPicks();
    model.SetSide(BrowseSide.Textures);

    // From the viewer: Esc closes only the dialog, the viewer gets no keys meanwhile, and it is as it was afterward
    var overEntry = model.Shown[PositionOf("Check 03")];
    viewer.Open(live, model.Shown, overEntry);
    WaitFor(Loaded);
    var viewerExport = Descendants(viewer.Panel).OfType<FlatButton>().First(b => b.Text == "Export…");
    form.ActiveControl = viewerExport;
    viewerExport.PerformClick();
    Pump(100);
    Check(dialogs.IsOpen && viewer.IsOpen && exporter.titleLabel.Text == $"Export {overEntry.Name}" && exporter.sizeBox.Items[0]?.ToString() == $"Full size ({overEntry.Files.Max(f => Math.Max(f.Width, f.Height))} px)", $"Export in the viewer panel opens the dialog over the viewer for that texture (\"{exporter.titleLabel.Text}\")");
    Shot(form, "24b-export-after-sounds.png");
    Press(dialogs, Keys.Right);
    Press(dialogs, Keys.D2);
    Press(dialogs, Keys.T);
    Check(viewer.Current == overEntry && viewer.FileIndex == 0 && !stage.IsTiled && form.ActiveControl == dialogs, "the viewer gets no arrow, number or view keys while the dialog is open");
    Press(dialogs, Keys.Escape);
    Check(!dialogs.IsOpen && viewer.IsOpen && form.ActiveControl == viewerExport, "Esc closes the dialog and leaves the viewer open, with the keyboard back where it was");
    Press(viewer, Keys.Right);
    Check(viewer.Current != overEntry, "the viewer takes its keys again");
    Press(viewer, Keys.Escape);
    Check(!viewer.IsOpen, "a second Esc closes the viewer");

    // ====================
    // Import
    // ====================
    var importer = form.importer;
    var importList = importer.list;
    // Sources sit beside the library under the scratch root: a file already inside the library is copied even with Move on
    var importRoot = Path.Combine(scratch, "import-src");
    int sourceNumber = 0;
    // A folder of fresh sources; each call makes a new one, so a move in one case never takes another's files
    string NewSourceFolder()
    {
        var folder = Path.Combine(importRoot, $"set-{++sourceNumber}");
        Directory.CreateDirectory(folder);
        return folder;
    }
    void DrawImage(string path, int width, int height, Color color)
    {
        using var image = new Bitmap(width, height);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(color);
            using var pen = new Pen(Color.White, 3);
            g.DrawLine(pen, 0, 0, width, height);
        }
        image.Save(path);
    }
    void WriteSound(string path, double seconds, int hertz) => WriteWav(path, 8000, Sine(8000, hertz, seconds, 0.5), 16, false, false);
    // Three textures (one with three maps) and two sounds, all unlike anything in the library
    string MakeMixedSet()
    {
        var folder = NewSourceFolder();
        DrawImage(Path.Combine(folder, "mossy_wall_color.png"), 64, 48, Color.OliveDrab);
        DrawImage(Path.Combine(folder, "mossy_wall_normal.png"), 64, 49, Color.SlateBlue);
        DrawImage(Path.Combine(folder, "mossy_wall_rough.png"), 64, 50, Color.Gray);
        DrawImage(Path.Combine(folder, "plank_floor_color.png"), 80, 40, Color.SaddleBrown);
        DrawImage(Path.Combine(folder, "plank_floor_height.png"), 80, 41, Color.DimGray);
        DrawImage(Path.Combine(folder, "lone_tile_color.png"), 32, 32, Color.Teal);
        WriteSound(Path.Combine(folder, "splash_1.wav"), 0.2, 440);
        WriteSound(Path.Combine(folder, "splash_2.wav"), 0.3, 520);
        WriteSound(Path.Combine(folder, "chime.wav"), 0.4, 880);
        return folder;
    }
    void OpenFromTopBar(Form target, string text)
    {
        Descendants(target).OfType<FlatButton>().First(b => b.Text == text && b.Parent is TopBar).PerformClick();
        Pump(100);
    }
    // Plans the paths into the open dialog and waits for the groups to show
    void PlanInto(params string[] paths)
    {
        var plan = importer.AddPaths(paths.ToList());
        WaitFor(() => plan.IsCompleted);
        Pump(100);
    }
    int GroupIndex(string name) => importer.Groups.ToList().FindIndex(g => g.Name == name);
    PendingGroup GroupNamed(string name) => importer.Groups.First(g => g.Name == name);
    // Brings the group to the top of the list and clicks its tile's kind list, name, tags or ×
    void ScrollTo(string name) => importList.ScrollToGroup(GroupIndex(name));
    void ClickInList(Rectangle part) => Native.Click(importList, Center(part));
    // The card's own body must never scroll: the list scrolls itself
    void CheckFits(string when)
    {
        var body = importer.Controls.OfType<Panel>().First(p => p.Dock == DockStyle.Fill);
        var bodyHost = importer.bodyHost;
        var listBounds = importer.RectangleToClient(importList.RectangleToScreen(importList.ClientRectangle));
        Check(dialogs.IsOpen && importer.Width <= dialogs.Width && importer.Height <= dialogs.Height && !body.VerticalScroll.Visible && listBounds.Bottom <= importer.Height && listBounds.Height > 0 && importList.Height == bodyHost.Height,
            $"{when}: the card fits the window with no scroll bar of its own, and the list is inside it (card {importer.Size.Width} x {importer.Size.Height}, list {listBounds.Height} px high)");
    }

    // Opening
    OpenFromTopBar(form, "Add textures");
    Check(dialogs.IsOpen && importer.Visible && importer.titleLabel.Text == "Add textures" && importer.Groups.Count == 0 && !importer.okButton.Enabled && importer.okButton.Text == "Move 0 textures" && importer.moveBox.Checked, $"the top bar's Add opens an empty importer (\"{importer.titleLabel.Text}\", \"{importer.okButton.Text}\")");
    Check(form.Controls.GetChildIndex(dialogs) < form.Controls.GetChildIndex(form.selectionBar), "the importer opens in the dialog host");
    CheckFits("empty at 1280 x 800");
    Resize(form, 1000, 700);
    CheckFits("empty at 1000 x 700");
    Resize(form, 200, 700);
    var narrowBody = importer.Controls.OfType<Panel>().First(p => p.Dock == DockStyle.Fill);
    Check(dialogs.IsOpen && importer.Width <= dialogs.Width && importer.Height <= dialogs.Height && importer.Visible, $"empty at 200 x 700: the card stays inside the window, scrolling its own body ({importer.Width} x {importer.Height}, body bar {narrowBody.VerticalScroll.Visible})");
    Resize(form, 1280, 800);

    // Planning a folder
    int controlsBefore = Descendants(form).Count();
    var mixed = MakeMixedSet();
    PlanInto(mixed);
    Check(importer.Groups.Select(g => g.Name).SequenceEqual(["Chime", "Lone Tile", "Mossy Wall", "Plank Floor", "Splash"]), $"planning a folder groups its files as the planner does ({string.Join(", ", importer.Groups.Select(g => g.Name))})");
    Check(GroupNamed("Mossy Wall").Files.Select(f => f.Kind).SequenceEqual([MapKind.Color, MapKind.Normal, MapKind.Roughness]) && GroupNamed("Splash").Files.Count == 2 && GroupNamed("Chime").IsSound && !GroupNamed("Lone Tile").IsSound, "the maps get the kinds their names say, and the sounds go on a sound shelf");
    Check(importer.titleLabel.Text == "Add items" && importer.okButton.Text == "Move 5 items" && importer.okButton.Enabled && !importer.mergeButton.Visible && !importer.dupsButton.Visible, $"a mix of textures and sounds is called items; Merge stays hidden with sounds in the list (\"{importer.titleLabel.Text}\", \"{importer.okButton.Text}\")");
    importer.moveBox.Checked = false;
    var texturesInView = importer.Groups.SelectMany((g, i) => g.IsSound ? [] : Enumerable.Range(0, g.Files.Count).Select(f => importList.TileRect(i, f))).Count(b => b.Bottom > 0 && b.Top < importList.Height);
    Check(WaitFor(() => importList.PendingThumbnails == 0 && importList.LoadedThumbnails == texturesInView) && texturesInView is > 0 and < 6, $"only the tiles in view load their previews ({importList.LoadedThumbnails} loaded, {texturesInView} of 6 in view)");
    Check(Descendants(form).Count() == controlsBefore, $"the control count stays the same with groups in the list ({controlsBefore})");
    CheckFits("with a plan at 1280 x 800");
    int fullCard = importer.Height;
    Resize(form, 1000, 700);
    CheckFits("with a plan at 1000 x 700");
    Resize(form, 1280, 800);

    // Editing through the placed controls
    ScrollTo("Mossy Wall");
    int mossy = GroupIndex("Mossy Wall");
    ClickInList(importList.NameRect(mossy));
    Check(importList.IsEditing && importList.nameField.Box.Visible && importList.nameField.Box.Text == "Mossy Wall" && form.ActiveControl == importList.nameField.Box, "a click on a group's name places a text box over it");
    int editorWidth = importList.NameRect(mossy).Width, widestEditor = WidestThroughLayout(importList.nameField, importList);
    Check(importList.nameField.Width == editorWidth && widestEditor == editorWidth, $"the name box stays the width of the name through a layout ({importList.nameField.Width} px of {editorWidth}, widest {widestEditor} px)");
    importList.nameField.Box.Text = "Mossy Wall Edited";
    Check(GroupNamed("Mossy Wall Edited").Files.Count == 3, "the name applies as it is typed");
    Press(importList.nameField.Box, Keys.Enter);
    Check(!importList.IsEditing && !importList.nameField.Box.Visible && form.ActiveControl == importList, "Enter commits and hides the text box");
    ClickInList(importList.KindBounds(mossy, 2));
    Check(importList.choiceBox.Visible && importList.choiceBox.DroppedDown && importList.choiceBox.SelectedIndex == (int)MapKind.Roughness && importList.choiceBox.Items.Count == Enum.GetValues<MapKind>().Length, "a click on a tile's kind drops down a list over it, showing its kind");
    importList.choiceBox.SelectedIndex = (int)MapKind.Bump;
    Check(GroupNamed("Mossy Wall Edited").Files[2].Kind == MapKind.Bump, "the pick applies on selection");
    importList.choiceBox.DroppedDown = false;
    Pump(100);
    Check(!importList.IsEditing && !importList.choiceBox.Visible, "closing the list hides it");
    int plank = GroupIndex("Plank Floor");
    ScrollTo("Plank Floor");
    ClickInList(importList.TagRect(plank) with { X = importList.TagRect(plank).Right - 10, Width = 4 });
    Check(importList.tagBox.Visible && importList.tagBox.Bounds == importList.TagRect(plank) && form.ActiveControl == importList.tagBox.input, "a click in a group's tags places the tag editor over them");
    var plankTags = GroupNamed("Plank Floor").Tags.ToList();
    importList.tagBox.input.Text = "zebra";
    Press(importList.tagBox.input, Keys.Enter);
    Check(GroupNamed("Plank Floor").Tags.SequenceEqual([.. plankTags, "zebra"]) && importList.tagBox.Bounds == importList.TagRect(plank), "a tag typed in the editor applies, and the editor stays over its group");
    Check(importList.ContentHeight > importList.Height, $"five groups are taller than the list ({importList.ContentHeight} px in {importList.Height})");
    importList.ScrollNow(importList.ScrollOffset == 0 ? 1 : 0);
    Check(!importList.IsEditing && !importList.tagBox.Visible, "scrolling commits and hides the editor");
    ScrollTo("Splash");
    int splash = GroupIndex("Splash");
    ClickInList(importList.ShelfRect(splash));
    Check(importList.choiceBox.Visible && importList.choiceBox.DroppedDown && importList.choiceBox.Items.Count == 2 && importList.choiceBox.SelectedIndex == Array.IndexOf(Names.SoundShelves, Shelf.Sfx), "a click on a sound's shelf drops down the shelf list");
    importList.choiceBox.DroppedDown = false;
    Pump(100);

    // Leaving files out with the ×
    ScrollTo("Chime");
    ClickInList(importList.RemoveBounds(GroupIndex("Chime"), 0));
    Check(GroupIndex("Chime") < 0 && importer.Groups.Count == 4 && importer.okButton.Text == "Add 4 items", "the × on a sound's only file takes its group out too");
    ScrollTo("Splash");
    ClickInList(importList.RemoveBounds(GroupIndex("Splash"), 0));
    Check(GroupNamed("Splash").Files.Count == 1 && importer.Groups.Count == 4, "the × on one of two files keeps the group");
    ClickInList(importList.RemoveBounds(GroupIndex("Splash"), 0));
    Check(importer.Groups.Count == 3 && importer.titleLabel.Text == "Add textures" && importer.okButton.Text == "Add 3 textures" && importer.mergeButton.Visible, $"with the sounds gone the dialog says textures and offers Merge (\"{importer.okButton.Text}\")");
    importList.ScrollNow(0);
    WaitFor(() => importList.PendingThumbnails == 0);
    toast.SetText("");
    Shot(form, "25-import-textures.png");

    // Importing with Move off: the sources stay, and the edits are what lands
    importer.metadata.NotesField.Box.Text = "Shared note";
    importer.metadata.TagEditor.input.Text = "everywhere";
    importer.moveBox.Checked = false;
    int entriesBefore = live.All().Count;
    importer.okButton.PerformClick();
    Check(!importer.CanClose && !importer.okButton.Enabled && importer.okButton.Text == "Adding…" && form.ActiveControl == dialogs, "OK shows Adding… and disables itself, with the keyboard moved into the dialog");
    Check(dialogs.HandleCommonKey(Keys.Escape, null) && dialogs.IsOpen, "Esc while the import runs does nothing");
    form.Close();
    Check(!form.IsDisposed && form.Visible && toast.Text == "Wait for the import to finish before closing Magpie.", $"closing the window while the import runs is refused with a toast (\"{toast.Text}\")");
    Check(WaitFor(() => !dialogs.IsOpen), "the dialog closes when the import is done");
    Pump(100);
    var imported = live.All().Where(e => e.Name is "Mossy Wall Edited" or "Plank Floor" or "Lone Tile").ToList();
    var editedWall = imported.First(e => e.Name == "Mossy Wall Edited");
    Check(live.All().Count == entriesBefore + 3 && imported.Count == 3 && editedWall.Files.Select(f => f.Kind).Order().SequenceEqual(new[] { MapKind.Color, MapKind.Normal, MapKind.Bump }.Order()), $"each group became an entry, named and kinded as edited ({string.Join(", ", editedWall.Files.Select(f => f.Kind))})");
    Check(imported.First(e => e.Name == "Plank Floor").Tags.Contains("zebra") && imported.All(e => e.Tags.Contains("everywhere") && e.Notes == "Shared note"), "a group's own tags and the shared tags and notes go with every entry");
    Check(Directory.EnumerateFiles(mixed, "*.png").Count() == 6 && !settings.MoveOnImport && !Settings.Load(settingsPath).MoveOnImport, "with Move off the sources stay, and the choice is saved");
    Check(model.Shown.Any(e => e.Name == "Plank Floor") && toast.Visible && toast.Text == "Added 3 textures", $"the grid takes the library again and a toast says what was added (\"{toast.Text}\")");
    Check(importList.GroupCount == 0 && importList.LoadedThumbnails == 0 && importer.Groups.Count == 0, "closing the dialog clears its list and previews");
    form.ActiveControl = grid;

    // Sounds: the shelf, Move on, and the sources gone
    var soundSet = NewSourceFolder();
    WriteSound(Path.Combine(soundSet, "ripple_1.wav"), 0.25, 330);
    WriteSound(Path.Combine(soundSet, "ripple_2.wav"), 0.35, 350);
    model.SetSide(BrowseSide.Audio);
    OpenFromTopBar(form, "Add sounds");
    Check(importer.titleLabel.Text == "Add sounds" && importer.moveBox.Checked == false, "on the sound side the empty importer says sounds");
    PlanInto(soundSet);
    Check(importer.Groups.Count == 1 && importer.Groups[0].Name == "Ripple" && importer.Groups[0].Files.Count == 2 && importer.Groups[0].Files.All(f => f.Seconds > 0) && importer.titleLabel.Text == "Add sounds" && importer.okButton.Text == "Add 1 sound", $"planning sound files makes one group with its takes (\"{importer.okButton.Text}\")");
    Check(importer.Height < fullCard, $"the card shrinks back for a short list ({importer.Height} px after {fullCard} px)");
    toast.SetText("");
    Shot(form, "26-import-sounds.png");
    ClickInList(importList.ShelfRect(0));
    importList.choiceBox.SelectedIndex = Array.IndexOf(Names.SoundShelves, Shelf.Music);
    importList.choiceBox.DroppedDown = false;
    Pump(100);
    Check(importer.Groups[0].Shelf == Shelf.Music, "the shelf list changes the group's shelf");
    importer.moveBox.Checked = true;
    Check(importer.okButton.Text == "Move 1 sound", "Move changes the button's words");
    importer.okButton.PerformClick();
    Check(importer.okButton.Text == "Moving…" && WaitFor(() => !dialogs.IsOpen), "a move shows Moving… and closes when done");
    Pump(100);
    var ripple = live.All().First(e => e.Name == "Ripple");
    Check(ripple.Shelf == Shelf.Music && ripple.Files.Count == 2 && !Directory.EnumerateFiles(soundSet).Any() && Settings.Load(settingsPath).MoveOnImport, "with Move on the sources are gone and the group landed on its shelf");
    model.SetSide(BrowseSide.Textures);

    // Duplicates and Merge
    var dupSet = NewSourceFolder();
    File.Copy(jpg, Path.Combine(dupSet, "symbol_copy_color.jpg"));
    DrawImage(Path.Combine(dupSet, "alpha_color.png"), 30, 20, Color.Crimson);
    DrawImage(Path.Combine(dupSet, "beta_color.png"), 31, 21, Color.Orange);
    OpenFromTopBar(form, "Add textures");
    PlanInto(dupSet);
    importer.moveBox.Checked = false;
    var dupFile = importer.Groups.SelectMany(g => g.Files).First(f => f.Duplicate != null);
    Check(importer.Groups.Count == 3 && importer.dupsButton.Visible && importer.dupsButton.Text == "Leave out 1 duplicate" && (dupFile.Duplicate ?? "").StartsWith("Already in "), $"a copy of a file in the library is flagged and offered for leaving out (\"{dupFile.Duplicate}\")");
    ScrollTo("Symbol Copy");
    toast.SetText("");
    Shot(form, "29-import-duplicates.png");
    importer.dupsButton.PerformClick();
    Check(importer.Groups.Count == 2 && !importer.dupsButton.Visible && importer.mergeButton.Visible, "Leave out duplicates drops the flagged file and its group");
    importer.mergeButton.PerformClick();
    Check(importer.Groups.Count == 1 && importer.Groups[0].Files.Count == 2 && !importer.mergeButton.Visible && importer.okButton.Text == "Add 1 texture", "Merge makes every group one");
    importer.moveBox.Checked = false;
    importer.okButton.PerformClick();
    Check(WaitFor(() => !dialogs.IsOpen) && live.All().Any(e => e.Name == "Alpha" && e.Files.Count == 2), "the merged group imports as one entry");
    Pump(100);

    // From the viewer: the files join its entry and the viewer shows them
    var targetEntry = model.Shown.First(e => e.Name == "Check 05");
    int filesBefore = targetEntry.Files.Count;
    viewer.Open(live, model.Shown, targetEntry);
    WaitFor(Loaded);
    var targetFolder = NewSourceFolder();
    DrawImage(Path.Combine(targetFolder, "extra_normal.png"), 40, 40, Color.MediumPurple);
    DrawImage(Path.Combine(targetFolder, "extra_height.png"), 40, 41, Color.LightGray);
    panel.nameField.Box.Text = "Check 05 typed";
    Descendants(viewer.Panel).OfType<FlatButton>().First(b => b.Text == "Add maps…").PerformClick();
    Pump(100);
    Check(dialogs.IsOpen && importer.titleLabel.Text == "Add maps to Check 05 typed" && live.Get(targetEntry.Id).Name == "Check 05 typed", $"Add maps in the viewer opens the importer for that entry, after saving the panel's edit (\"{importer.titleLabel.Text}\")");
    Check(!importer.metadata.TagEditor.Visible && !importer.mergeButton.Visible && importList.Width > 0, "with a target the shared panel and Merge are hidden");
    PlanInto(targetFolder);
    Check(importer.Groups.Count == 1 && importer.okButton.Text == "Add 2 maps", $"the target's button counts maps (\"{importer.okButton.Text}\")");
    toast.SetText("");
    Shot(form, "27-import-target.png");
    importer.moveBox.Checked = false;
    importer.okButton.PerformClick();
    Check(WaitFor(() => !dialogs.IsOpen) && toast.Text == "Added 2 maps", $"the import into an entry counts the maps added (\"{toast.Text}\")");
    Pump(100);
    Check(viewer.IsOpen && live.Get(targetEntry.Id).Files.Count == filesBefore + 2 && panel.rows.Count == filesBefore + 2 && panel.nameField.Box.Text == "Check 05 typed" && viewer.Current == targetEntry, $"the viewer lists the new maps and keeps what was typed ({panel.rows.Count} rows)");
    // Esc closes the importer before the viewer
    Descendants(viewer.Panel).OfType<FlatButton>().First(b => b.Text == "Add maps…").PerformClick();
    Pump(100);
    Press(dialogs, Keys.Escape);
    Check(!dialogs.IsOpen && viewer.IsOpen, "Esc closes the importer and leaves the viewer open");
    Press(viewer, Keys.Escape);
    Check(!viewer.IsOpen, "a second Esc closes the viewer");

    // An error keeps the files that did not land, and the next try adds them to the entry the first one made
    var errorSet = NewSourceFolder();
    DrawImage(Path.Combine(errorSet, "aaa_err_color.png"), 20, 20, Color.Maroon);
    DrawImage(Path.Combine(errorSet, "bbb_err_color.png"), 21, 21, Color.Navy);
    DrawImage(Path.Combine(errorSet, "bbb_err_normal.png"), 22, 22, Color.Teal);
    OpenFromTopBar(form, "Add textures");
    PlanInto(errorSet);
    importer.moveBox.Checked = false;
    var bbbNormal = Path.Combine(errorSet, "bbb_err_normal.png");
    File.Move(bbbNormal, bbbNormal + ".away");
    importer.okButton.PerformClick();
    Check(WaitFor(() => importer.okButton.Text != "Adding…"), "a failing import ends");
    Pump(100);
    var bbbEntry = live.All().FirstOrDefault(e => e.Name == "Bbb Err");
    Check(dialogs.IsOpen && importer.Groups.Count == 1 && importer.Groups[0].Files.Count == 1 && importer.Groups[0].Files[0].Path == bbbNormal && toast.Visible && live.All().Any(e => e.Name == "Aaa Err") && bbbEntry?.Files.Count == 1 && importer.okButton.Enabled,
        $"the files that landed leave the dialog, the one that did not stays, and an error toast shows (\"{toast.Text}\")");
    Check(model.Shown.Any(e => e.Name == "Aaa Err"), "the grid has the entry that did land");
    File.Move(bbbNormal + ".away", bbbNormal);
    importer.Groups[0].Name = "Bbb Renamed";
    importer.Groups[0].Tags = [.. importer.Groups[0].Tags, "retried"];
    int entriesBeforeRetry = live.All().Count;
    importer.okButton.PerformClick();
    Check(WaitFor(() => !dialogs.IsOpen) && live.All().Count == entriesBeforeRetry && bbbEntry?.Id is { } bbbId && live.Get(bbbId).Files.Count == 2, "the retry adds the rest to the entry the first try made");
    var retried = bbbEntry is { } ? live.Get(bbbEntry.Id) : null;
    Check(retried?.Name == "Bbb Renamed" && retried.Tags.Contains("retried") && retried.Files.All(f => f.File.StartsWith("bbb_renamed_")), $"the retry gives the entry the group's edits and renames its files ({retried?.Name}: {string.Join(", ", retried?.Files.Select(f => f.File) ?? [])})");
    Pump(100);

    // A plan that finishes after the dialog was closed is dropped
    var lateSet = NewSourceFolder();
    for (int i = 0; i < 30; i++)
        DrawImage(Path.Combine(lateSet, $"late_{i}_color.png"), 22 + i, 22, Color.Coral);
    OpenFromTopBar(form, "Add textures");
    var late = importer.AddPaths([lateSet]);
    Check(WaitFor(() => status.Visible), "a plan shows its progress in the status pill");
    Press(dialogs, Keys.Escape);
    WaitFor(() => late.IsCompleted);
    Pump(100);
    Check(!dialogs.IsOpen && importer.Groups.Count == 0 && !status.Visible, "a plan that finishes after the dialog closed adds nothing and leaves the status pill empty");

    // Add waits for a plan still reading, so none of its files are left behind
    var firstReady = NewSourceFolder();
    DrawImage(Path.Combine(firstReady, "ready_tile_color.png"), 36, 37, Color.Peru);
    OpenFromTopBar(form, "Add textures");
    PlanInto(firstReady);
    var reading = importer.AddPaths([lateSet]);
    Check(!reading.IsCompleted && !importer.okButton.Enabled, "Add is off while a plan is still reading");
    WaitFor(() => reading.IsCompleted);
    Pump(100);
    Check(importer.okButton.Enabled && importer.Groups.Count == 31, $"Add comes back with the plan's files listed ({importer.Groups.Count} groups)");
    Press(dialogs, Keys.Escape);

    // The list is no Tab stop; a click on it settles a scroll still easing, so the editor it opens stays; its wheel is not passed on to the card
    OpenFromTopBar(form, "Add textures");
    PlanInto(lateSet);
    Check(!importList.TabStop, "the import list is not a Tab stop");
    importList.ScrollNow(0);
    HandledMouseEventArgs? wheelArgs = null;
    void ObserveWheel(object? sender, MouseEventArgs e) => wheelArgs = (HandledMouseEventArgs)e;
    importList.MouseWheel += ObserveWheel;
    Native.Wheel(importList.Handle, -120, importList.PointToScreen(new Point(importList.Width / 2, 5)));
    Pump(45);
    importList.MouseWheel -= ObserveWheel;
    int easing = importList.ScrollOffset;
    Check(wheelArgs is { Handled: true }, "the wheel over the import list is handled, so the card's own body does not scroll too");
    Check(easing > 0 && easing < Palette.Scale(DrawnControl.NotchPixels, importList), $"a wheel step is still easing after a moment ({easing} px)");
    Native.Mouse(importList.Handle, Native.MouseDown, new Point(importList.Width / 2, 5));
    Native.Mouse(importList.Handle, Native.MouseUp, new Point(importList.Width / 2, 5));
    Pump(300);
    Check(importList.ScrollOffset == easing, $"a press on the list settles the scroll where it is ({easing} px, then {importList.ScrollOffset})");
    Press(dialogs, Keys.Escape);

    // While an import runs the dialog is frozen: no editor opens, no plan is added, and a failure leaves the groups as they were
    var stoneSet = NewSourceFolder();
    DrawImage(Path.Combine(stoneSet, "alpha_stone_color.png"), 20, 21, Color.Gray);
    DrawImage(Path.Combine(stoneSet, "bravo_stone_color.png"), 22, 23, Color.DarkGray);
    DrawImage(Path.Combine(stoneSet, "charlie_stone_color.png"), 24, 25, Color.LightGray);
    OpenFromTopBar(form, "Add textures");
    PlanInto(stoneSet);
    importer.moveBox.Checked = false;
    using (var held = new FileStream(Path.Combine(stoneSet, "bravo_stone_color.png"), FileMode.Open, FileAccess.Read, FileShare.None))
    {
        importer.okButton.PerformClick();
        Check(!importList.Enabled && !importer.mergeButton.Enabled && !importer.moveBox.Enabled && !importer.bodyHost.Enabled, "while an import runs the list, the tools row, the shared panel and Move are disabled");
        Check(!Descendants(importer).OfType<FlatButton>().First(b => b.Text == "Cancel").Enabled, "Cancel is disabled while an import runs");
        int charlie = GroupIndex("Charlie Stone");
        ScrollTo("Charlie Stone");
        ClickInList(importList.TagRect(charlie));
        Check(!importList.IsEditing, "a click on a group's tags opens no editor while the import runs");
        ClickInList(importList.KindBounds(charlie, 0));
        Check(!importList.IsEditing && importer.Groups[charlie].Files[0].Kind == MapKind.Color, "a click on a tile's kind opens no list while the import runs");
        var addedMidway = importer.AddPaths([lateSet]);
        Check(addedMidway.IsCompleted && importer.Groups.Count == 3, "a plan added while the import runs is ignored");
        var busyDrag = Native.Drag(form, "OnDragEnter", new DataObject(DataFormats.FileDrop, new[] { lateSet }));
        Check(busyDrag.Effect == DragDropEffects.None && !Descendants(form).OfType<DropOverlay>().First().Visible, "files dragged over the window while the import runs are refused");
        WaitFor(() => importer.CanClose);
        Pump(300);
    }
    Check(importer.Groups.Select(g => g.Name).SequenceEqual(["Bravo Stone", "Charlie Stone"]) && importer.Groups.All(g => g.Files[0].Kind == MapKind.Color) && !importList.IsEditing, "after the failure the files that did not land are untouched in the dialog");
    Check(importList.Enabled && importer.moveBox.Enabled && importer.okButton.Enabled && importer.mergeButton.Enabled, "the dialog is usable again after the failure");
    Press(dialogs, Keys.Escape);
    Check(!dialogs.IsOpen, "Esc closes the importer after an error");

    // Duplicates and left-out files count across adds, until the dialog opens again
    var firstAdd = NewSourceFolder();
    var echo = Path.Combine(firstAdd, "echo_tile_color.png");
    DrawImage(echo, 32, 33, Color.Teal);
    File.WriteAllText(Path.Combine(firstAdd, "notes_a.dat"), "not an image");
    var secondAdd = NewSourceFolder();
    File.Copy(echo, Path.Combine(secondAdd, "echo_twin_color.png"));
    var brokenTile = Path.Combine(secondAdd, "broken_tile_color.png");
    File.WriteAllText(brokenTile, "not an image");
    OpenFromTopBar(form, "Add textures");
    PlanInto(firstAdd);
    PlanInto(secondAdd);
    var echoTwin = importer.Groups.SelectMany(g => g.Files).FirstOrDefault(f => Path.GetFileName(f.Path) == "echo_twin_color.png");
    Check(echoTwin?.Duplicate == "Same as echo_tile_color.png" && importer.dupsButton.Visible && importer.dupsButton.Text == "Leave out 1 duplicate", $"a copy of a file an earlier add put in the list is flagged (\"{echoTwin?.Duplicate}\")");
    Check(importer.skippedLabel.Text.StartsWith("Left out 2 files"), $"the left-out files of both adds are counted (\"{importer.skippedLabel.Text}\")");
    DrawImage(brokenTile, 34, 35, Color.Olive);
    PlanInto(brokenTile);
    Check(importer.skippedLabel.Text.StartsWith("Left out 1 file ") && importer.Groups.Any(g => g.Files.Any(f => f.Path == brokenTile)), $"a left-out file fixed and added again is listed and no longer counted (\"{importer.skippedLabel.Text}\")");
    ScrollTo("Echo Tile");
    ClickInList(importList.RemoveBounds(GroupIndex("Echo Tile"), 0));
    var twinLeft = importer.Groups.SelectMany(g => g.Files).FirstOrDefault(f => Path.GetFileName(f.Path) == "echo_twin_color.png");
    Check(GroupIndex("Echo Tile") < 0 && twinLeft != null && twinLeft.Duplicate == null && !importer.dupsButton.Visible, $"leaving out the original clears its copy's flag (\"{twinLeft?.Duplicate}\")");
    Press(dialogs, Keys.Escape);
    OpenFromTopBar(form, "Add textures");
    Check(importer.skippedLabel.Text == "", "a new import starts with no left-out files");
    // Copies of a file left out stay a duplicate pair: the first is kept and the rest are copies of it
    var tripleSet = NewSourceFolder();
    var alphaTile = Path.Combine(tripleSet, "alpha_tile_color.png");
    DrawImage(alphaTile, 38, 39, Color.Sienna);
    File.Copy(alphaTile, Path.Combine(tripleSet, "beta_tile_color.png"));
    File.Copy(alphaTile, Path.Combine(tripleSet, "gamma_tile_color.png"));
    PlanInto(tripleSet);
    ScrollTo("Alpha Tile");
    ClickInList(importList.RemoveBounds(GroupIndex("Alpha Tile"), 0));
    var copies = importer.Groups.SelectMany(g => g.Files).ToList();
    Check(copies.Count == 2 && copies.Count(f => f.Duplicate == null) == 1 && copies.Count(f => f.Duplicate == "Same as beta_tile_color.png") == 1 && importer.dupsButton.Text == "Leave out 1 duplicate",
        $"leaving out the original keeps one copy and flags the other as its duplicate ({string.Join("; ", copies.Select(f => f.Duplicate ?? "none"))})");
    Press(dialogs, Keys.Escape);

    // A disabled button is drawn faded toward what is behind it
    using (var buttonHost = new Panel { BackColor = Palette.Bg, Size = new Size(200, 60) })
    {
        var probe = new FlatButton("Probe") { IsPrimary = true };
        buttonHost.Controls.Add(probe);
        var enabledColor = EdgeOf(probe, 4);
        probe.Enabled = false;
        var disabledColor = EdgeOf(probe, 4);
        var expected = Palette.Mix(Palette.Bg, enabledColor, Palette.FadedShare);
        Check(Math.Abs(disabledColor.R - expected.R) + Math.Abs(disabledColor.G - expected.G) + Math.Abs(disabledColor.B - expected.B) <= 6 && enabledColor.ToArgb() != disabledColor.ToArgb(), $"a disabled button is faded ({enabledColor} to {disabledColor})");
    }

    // A tag still being typed is committed before a plan joins its group
    var quarry = NewSourceFolder();
    DrawImage(Path.Combine(quarry, "mossy_rock_color.png"), 26, 27, Color.DarkOliveGreen);
    var graniteFolder = Path.Combine(NewSourceFolder(), "granite");
    Directory.CreateDirectory(graniteFolder);
    DrawImage(Path.Combine(graniteFolder, "mossy_rock_normal.png"), 28, 29, Color.SlateBlue);
    OpenFromTopBar(form, "Add textures");
    PlanInto(quarry);
    ClickInList(importList.TagRect(0));
    importList.tagBox.input.Text = "typed";
    PlanInto(graniteFolder);
    Check(importer.Groups.Count == 1 && importer.Groups[0].Files.Count == 2 && importer.Groups[0].Tags.Contains("typed") && importer.Groups[0].Tags.Contains("granite") && !importList.IsEditing, $"the typed tag is committed first and the plan's tags are added to it ({string.Join(", ", importer.Groups[0].Tags)})");
    Press(dialogs, Keys.Escape);

    // A relayout that only clamps the scroll offset leaves the tag editor open; the × of a chip at rest leaves no editor without the keyboard
    OpenFromTopBar(form, "Add textures");
    PlanInto(MakeMixedSet());
    int lastGroup = importer.Groups.Count - 1;
    importer.Groups[lastGroup].Tags = Enumerable.Range(0, 14).Select(n => $"longtagname{n:00}x").ToList();
    importer.AddPlan([], []);
    importList.ScrollNow(1000000);
    ClickInList(importList.TagRect(lastGroup) with { X = importList.TagRect(lastGroup).Right - 10, Width = 4, Height = 4 });
    int offsetBefore = importList.ScrollOffset;
    while (importList.tagBox.Tags.Count > 2)
        importList.tagBox.ClickAt(Center(importList.tagBox.RemoveBounds(0)));
    Check(importList.IsEditing && importList.tagBox.Visible && importList.ScrollOffset < offsetBefore, $"removing chips while scrolled to the end clamps the scroll without hiding the editor ({offsetBefore} to {importList.ScrollOffset})");
    importList.ScrollNow(0);
    var restChips = ChipEditor.Arrange(importer.Groups[0].Tags, importList.TagRect(0).Width, importList);
    var chipX = ChipEditor.RemoveBounds(restChips.Chips[0], importList);
    chipX.Offset(importList.TagRect(0).Location);
    int tagsBefore = importer.Groups[0].Tags.Count;
    ClickInList(chipX);
    Check(importer.Groups[0].Tags.Count == tagsBefore - 1 && (!importList.tagBox.Visible || form.ActiveControl == importList.tagBox.input), "the × of a chip at rest removes the tag and leaves no editor without the keyboard");
    Press(dialogs, Keys.Escape);

    // A large plan: opening stays quick and the windows stay few
    var tiny = Path.Combine(importRoot, "tiny.png");
    DrawImage(tiny, 16, 16, Color.Green);
    var bigSet = Path.Combine(importRoot, "big-set");
    Directory.CreateDirectory(bigSet);
    for (int n = 1; n <= 1500; n++)
        File.Copy(tiny, Path.Combine(bigSet, $"tile_{n:0000}_color.png"));
    var bigSkipped = new List<string>();
    var planWatch = System.Diagnostics.Stopwatch.StartNew();
    var bigPlan = ImportPlanner.Plan([bigSet], ImportPreviews.Folder, new DuplicateFinder(), _ => { }, bigSkipped);
    long planMilliseconds = planWatch.ElapsedMilliseconds;
    Check(bigPlan.Count == 1500 && bigPlan.Select(g => g.Name).Distinct().Count() == 1500, $"the large plan has 1,500 groups (planned in {planMilliseconds} ms)");
    int windowsBefore = (int)Native.UserObjects();
    int controlsSmall = Descendants(form).Count();
    var openWatch = System.Diagnostics.Stopwatch.StartNew();
    importer.Open(BrowseSide.Textures, null);
    dialogs.Show(importer);
    importer.AddPlan(bigPlan, bigSkipped);
    importList.Update();
    long openMilliseconds = openWatch.ElapsedMilliseconds;
    Pump(300);
    int windowsAfter = (int)Native.UserObjects();
    Check(importer.Groups.Count == 1500 && openMilliseconds < 1000, $"opening the importer on 1,500 groups takes {openMilliseconds} ms");
    Check(Descendants(form).Count() == controlsSmall && windowsAfter - windowsBefore <= 8, $"the control count stays fixed ({controlsSmall}) and the window handles grow by {(int)windowsAfter - (int)windowsBefore} ({windowsBefore} to {windowsAfter} user objects)");
    Check(WaitFor(() => importList.PendingThumbnails == 0) && importList.LoadedThumbnails > 0 && importList.LoadedThumbnails <= importList.VisibleGroups().Count(), $"only the tiles in view load ({importList.LoadedThumbnails} loaded, {importList.VisibleGroups().Count()} groups in view)");
    importList.ScrollNow(1000000);
    Check(WaitFor(() => importList.PendingThumbnails == 0 && importList.LoadedThumbnails > 0 && importList.LoadedThumbnails <= importList.VisibleGroups().Count() + 4), $"scrolling to the bottom loads what is in view there ({importList.LoadedThumbnails} loaded)");
    CheckFits("with 1,500 groups");
    toast.SetText("");
    Shot(form, "28-import-large.png");
    SetState(FormWindowState.Minimized);
    Check(importList.LoadedThumbnails == 0, "minimizing frees the importer's previews");
    SetState(FormWindowState.Normal);
    CheckFits("after a minimize and restore");
    Check(WaitFor(() => importList.LoadedThumbnails > 0), "restoring loads the visible previews again");
    Press(dialogs, Keys.Escape);
    Check(!dialogs.IsOpen && importer.Groups.Count == 0 && importList.GroupCount == 0, "closing the importer drops the large plan");
    // A dialog laid out while the window was minimized is laid out again on restore
    model.TogglePick(0);
    form.selectionBar.Controls.OfType<FlatButton>().First(b => b.Text == "Export…").PerformClick();
    Pump(200);
    SetState(FormWindowState.Minimized);
    SetState(FormWindowState.Normal);
    Check(exporter.Controls.OfType<Panel>().First(p => p.Dock == DockStyle.Fill).Height > 0, "a dialog open when the window is minimized shows its sections again after the restore");
    Press(dialogs, Keys.Escape);
    model.ClearPicks();
    Pump(100);

    // ====================
    // Drop
    // ====================
    // Real drag and drop needs OLE, so the window's drag handlers are called with the data Explorer would hand over
    var dropOverlay = Descendants(form).OfType<DropOverlay>().First();
    var dropTiles = NewSourceFolder();
    DrawImage(Path.Combine(dropTiles, "drop_tile_color.png"), 36, 30, Color.Peru);
    DrawImage(Path.Combine(dropTiles, "drop_tile_normal.png"), 36, 31, Color.SteelBlue);
    var dropTone = NewSourceFolder();
    WriteSound(Path.Combine(dropTone, "drop_tone.wav"), 0.2, 660);
    var dropMaps = NewSourceFolder();
    DrawImage(Path.Combine(dropMaps, "extra_normal.png"), 38, 38, Color.Orchid);
    DrawImage(Path.Combine(dropMaps, "extra_height.png"), 38, 39, Color.Gold);
    IDataObject Dragged(params string[] paths) => new DataObject(DataFormats.FileDrop, paths);
    DragEventArgs Drag(string handler, IDataObject data) => Native.Drag(form, handler, data);
    void DropOnWindow(IDataObject data)
    {
        Drag("OnDragEnter", data);
        Drag("OnDragDrop", data);
    }
    toast.SetText("");
    WaitFor(ThumbsReady);
    grid.Focus();
    var keyboardOwner = form.ActiveControl;

    // Entering
    var entered = Drag("OnDragEnter", Dragged(dropTiles));
    Pump(100);
    Check(entered.Effect == DragDropEffects.Copy && dropOverlay.Visible && dropOverlay.Bounds == form.ClientRectangle && dropOverlay.Message == "Drop images, sounds or folders to add them", $"dragging files over the window shows the overlay with the words for no target (\"{dropOverlay.Message}\")");
    Check(form.Controls.GetChildIndex(status) < form.Controls.GetChildIndex(dropOverlay) && form.Controls.GetChildIndex(dropOverlay) < form.Controls.GetChildIndex(dialogs) && form.Controls.GetChildIndex(toast) < form.Controls.GetChildIndex(dropOverlay), "the overlay is under the toast and the status pill and over the dialogs");
    Check(form.ActiveControl == keyboardOwner && !dropOverlay.Focused, "the overlay leaves the keyboard where it was");
    Check(!dropOverlay.TabStop && !dropOverlay.CanSelect, "the overlay is not a tab stop and cannot be selected");
    Shot(form, "30-drop.png");
    Drag("OnDragLeave", Dragged(dropTiles));
    Check(!dropOverlay.Visible && form.ActiveControl == keyboardOwner, "leaving hides the overlay and the keyboard is where it was");
    var textEntered = Drag("OnDragEnter", new DataObject(DataFormats.Text, "just words"));
    Check(textEntered.Effect == DragDropEffects.None && !dropOverlay.Visible, "dragging text shows nothing");
    Drag("OnDragLeave", new DataObject(DataFormats.Text, "just words"));

    // Over the viewer, and over a dialog
    var dropEntry = model.Shown[2];
    viewer.Open(live, model.Shown, dropEntry);
    WaitFor(Loaded);
    Drag("OnDragEnter", Dragged(dropTiles));
    Pump(100);
    Check(dropOverlay.Visible && dropOverlay.Message == $"Drop to add maps to {dropEntry.Name}", $"over a texture in the viewer the overlay names it and says maps (\"{dropOverlay.Message}\")");
    Shot(form, "31-drop-target.png");
    Drag("OnDragLeave", Dragged(dropTiles));
    var typedName = dropEntry.Name + " dropped";
    panel.nameField.Box.Text = typedName;
    Descendants(viewer.Panel).OfType<FlatButton>().First(b => b.Text == "Add maps…").PerformClick();
    Pump(100);
    Drag("OnDragEnter", Dragged(dropTiles));
    Check(dropOverlay.Visible && dropOverlay.Message == $"Drop to add maps to {typedName}", $"over the importer opened from the viewer the overlay names its target (\"{dropOverlay.Message}\")");
    Drag("OnDragLeave", Dragged(dropTiles));
    Press(dialogs, Keys.Escape);
    importer.Open(BrowseSide.Textures, null);
    dialogs.Show(importer);
    Drag("OnDragEnter", Dragged(dropTiles));
    Check(dropOverlay.Visible && dropOverlay.Message == "Drop images, sounds or folders to add them", "an importer without a target wins over the viewer behind it");
    Drag("OnDragLeave", Dragged(dropTiles));
    Press(dialogs, Keys.Escape);
    viewer.Close();
    model.SetSide(BrowseSide.Audio);
    var dropSound = model.Shown[0];
    viewer.Open(live, model.Shown, dropSound);
    Drag("OnDragEnter", Dragged(dropTiles));
    Check(dropOverlay.Visible && dropOverlay.Message == $"Drop to add files to {dropSound.Name}", $"over a sound in the viewer the overlay says files (\"{dropOverlay.Message}\")");
    Drag("OnDragLeave", Dragged(dropTiles));
    viewer.Close();
    model.SetSide(BrowseSide.Textures);

    // Dropping
    Check(!dialogs.IsOpen && !viewer.IsOpen, "no dialog and no viewer are open before the drop");
    DropOnWindow(Dragged(dropTiles));
    Check(!dropOverlay.Visible && dialogs.IsOpen && dialogs.IsShowing(importer) && importer.Target == null, "a drop with no dialog open opens the importer for new entries and hides the overlay");
    Check(WaitFor(() => importer.Groups.Count == 1) && importer.Groups[0].Name == "Drop Tile" && importer.Groups[0].Files.Count == 2 && importer.okButton.Text.EndsWith(" 1 texture"), $"the dropped folder is planned into a group (\"{importer.okButton.Text}\")");
    DropOnWindow(Dragged(dropTone));
    Check(WaitFor(() => importer.Groups.Count == 2) && importer.Groups.Select(g => g.Name).SequenceEqual(["Drop Tile", "Drop Tone"]) && dialogs.IsShowing(importer), $"a drop while the importer is open adds to it ({string.Join(", ", importer.Groups.Select(g => g.Name))})");
    Press(dialogs, Keys.Escape);
    viewer.Open(live, model.Shown, model.Shown.First(e => e.Id == dropEntry.Id));
    WaitFor(Loaded);
    typedName += " again";
    panel.nameField.Box.Text = typedName;
    DropOnWindow(Dragged(Path.Combine(dropMaps, "extra_normal.png"), Path.Combine(dropMaps, "extra_height.png")));
    Check(dialogs.IsShowing(importer) && importer.Target?.Id == dropEntry.Id && importer.titleLabel.Text == $"Add maps to {typedName}" && live.Get(dropEntry.Id).Name == typedName, $"a drop over the open texture opens the importer for it, after saving the panel's edit (\"{importer.titleLabel.Text}\")");
    Check(WaitFor(() => importer.Groups.Count == 1) && importer.okButton.Text == "Add 2 maps" && !importer.metadata.TagEditor.Visible, $"the dropped maps are planned for the texture (\"{importer.okButton.Text}\")");
    Press(dialogs, Keys.Escape);
    viewer.Close();
    model.TogglePick(0);
    form.selectionBar.Controls.OfType<FlatButton>().First(b => b.Text == "Export…").PerformClick();
    Pump(100);
    var refused = Drag("OnDragEnter", Dragged(dropTiles));
    Check(refused.Effect == DragDropEffects.None && !dropOverlay.Visible && dialogs.IsShowing(exporter), "files dragged over the open exporter are refused and show no overlay");
    Drag("OnDragDrop", Dragged(dropTiles));
    Pump(300);
    Check(dialogs.IsShowing(exporter) && !importer.Visible, "a drop over the open exporter changes nothing");
    Press(dialogs, Keys.Escape);
    model.ClearPicks();
    Check(!dialogs.IsOpen, "the dialogs are closed again");

    // ====================
    // Renaming a tag
    // ====================
    var tagList = Descendants(form).OfType<TagList>().First();
    var tagged = live.Add(new EntryDetails("Rename A", ["pebble", "mist", "bench"], "", new LicenseInfo(), Shelf.Textures), [new(jpg, MapKind.Color, "")], false, [], _ => { });
    live.Add(new EntryDetails("Rename B", ["pebble"], "", new LicenseInfo(), Shelf.Textures), [new(jpg, MapKind.Color, "")], false, [], _ => { });
    live.Add(new EntryDetails("Rename Sound", ["pebble"], "", new LicenseInfo(), Shelf.Sfx), [new(Audio("Typing_1.wav"), MapKind.Color, "")], false, [], _ => { });
    model.SetEntries(live.All());
    model.ClearTags();
    toast.SetText("");
    int TagCount(string tag) => model.CountTags().Total.GetValueOrDefault(tag);
    // Right-clicks the tag's row, picks Rename, puts the text in the box and presses the key
    void RenameInList(string tag, string text, Keys key)
    {
        Native.RightClick(tagList, Center(tagList.RowBounds(tag)));
        tagList.menu.Items[0].PerformClick();
        Pump(200);
        tagList.renameBox.Text = text;
        Press(tagList.renameBox, key);
    }
    Native.RightClick(tagList, new Point(Palette.Scale(20, form), Palette.Scale(10, form)));
    Check(!tagList.menu.Visible, "right-clicking the All row opens no menu");
    Native.RightClick(tagList, Center(tagList.RowBounds("pebble")));
    Check(tagList.menu.Visible && tagList.menu.Items.Count == 1 && tagList.menu.Items[0].Text == "Rename", "right-clicking a tag opens a menu with Rename");
    tagList.menu.Items[0].PerformClick();
    Pump(200);
    Check(tagList.renameBox.Visible && tagList.renameBox.Text == "pebble" && tagList.renameBox.SelectedText == "pebble" && tagList.renameBox.Focused && tagList.RowBounds("pebble").Contains(tagList.renameBox.Bounds), "Rename puts a box with the name selected over the row");
    Shot(form, "32-tag-rename.png");
    tagList.renameBox.Text = "";
    Native.Char(tagList.renameBox.Handle, ',');
    Pump(100);
    Check(tagList.renameBox.Text == "", "the box takes no comma");
    tagList.renameBox.Text = "zzz";
    Press(tagList.renameBox, Keys.Escape);
    Check(!tagList.renameBox.Visible && TagCount("pebble") == 2 && TagCount("zzz") == 0 && !toast.Visible, "Esc cancels the rename");
    RenameInList("pebble", "   ", Keys.Enter);
    Check(!tagList.renameBox.Visible && TagCount("pebble") == 2 && !toast.Visible, "an empty name cancels");
    RenameInList("pebble", " Pebble ", Keys.Enter);
    Check(!tagList.renameBox.Visible && TagCount("pebble") == 2 && !toast.Visible, "a name that cleans to the same tag cancels");
    Native.RightClick(tagList, Center(tagList.RowBounds("pebble")));
    tagList.menu.Items[0].PerformClick();
    Pump(200);
    grid.Focus();
    Pump(100);
    Check(!tagList.renameBox.Visible && TagCount("pebble") == 2, "losing the keyboard cancels the rename");

    model.ToggleTag("pebble", false);
    RenameInList("pebble", "  Cobble ", Keys.Enter);
    Pump(200);
    var onDisk = new Library(live.Root, [], (_, _) => { });
    var renamedOnDisk = onDisk.All().Where(e => e.Name.StartsWith("Rename ")).ToList();
    Check(toast.Text == "Renamed \"pebble\" to \"cobble\" on 3 entries" && !tagList.renameBox.Visible, $"Enter renames the tag on every entry, textures and sounds, and the toast counts them (\"{toast.Text}\")");
    Check(renamedOnDisk.Count == 3 && renamedOnDisk.All(e => e.Tags.Contains("cobble") && !e.Tags.Contains("pebble")), "the new name is saved on every entry");
    Check(TagCount("cobble") == 2 && TagCount("pebble") == 0 && model.Filter.Tags.SetEquals(["cobble"]) && model.Shown.Count == 2, "the sidebar counts and the tag filter follow the new name");
    Check(form.ActiveControl == grid, $"the keyboard goes back to where it was ({form.ActiveControl?.GetType().Name})");

    model.ClearTags();
    toast.SetText("");
    Answer(false, null, () => RenameInList("cobble", "bench", Keys.Enter));
    Check(question != null && question.Contains("already exists") && confirmText == "Merge" && TagCount("cobble") == 2 && !toast.Visible, $"renaming to an existing tag asks first, and Cancel changes nothing (\"{question}\", button \"{confirmText}\")");
    // An Enter that outlasts the one that opened the question, like a held key, lands in the dialog
    OnConfirm(card => Native.Key((form.ActiveControl ?? card).Handle, Keys.Enter), () => RenameInList("cobble", "bench", Keys.Enter));
    Check(question != null && TagCount("cobble") == 2 && !toast.Visible, "Enter in the merge question cancels");
    model.ToggleTag("cobble", false);
    Answer(true, "33-merge.png", () => RenameInList("cobble", "bench", Keys.Enter));
    Pump(200);
    Check(toast.Text == "Merged \"cobble\" into \"bench\" on 3 entries" && TagCount("cobble") == 0 && model.Filter.Tags.SetEquals(["bench"]), $"Merge renames and the filter follows (\"{toast.Text}\")");
    Check(new Library(live.Root, [], (_, _) => { }).Get(tagged.Id).Tags.SequenceEqual(["bench", "mist"]), "an entry with both tags keeps one copy");

    // A write that fails reports through the toast and leaves the model as the disk is
    model.ClearTags();
    toast.SetText("");
    using (new FileStream(Path.Combine(live.FolderOf(tagged.Id), "entry.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        RenameInList("mist", "fog", Keys.Enter);
        Pump(200);
    }
    Check(toast.Visible && toast.Text.StartsWith("Not renamed on 1 entry: ") && TagCount("mist") == 1 && TagCount("fog") == 0 && live.Get(tagged.Id).Tags.SequenceEqual(["bench", "mist"]), $"a failed write shows an error, counts the entries left on the old name and keeps them (\"{toast.Text}\")");
    toast.SetText("");

    // ====================
    // Minimize and restore
    // ====================
    WaitFor(ThumbsReady);
    int visible = VisibleCards();
    SetState(FormWindowState.Minimized);
    Check(grid.LoadedThumbnails == 0, $"minimizing frees the thumbnails ({grid.LoadedThumbnails} left of {visible} in view)");
    SetState(FormWindowState.Normal);
    Check(WaitFor(() => grid.PendingThumbnails == 0 && grid.LoadedThumbnails == visible), $"restoring reloads only the visible ones ({grid.LoadedThumbnails} of {visible})");
    Shot(form, "8-restored.png");
    // Closing the window saves an edit still waiting in the viewer
    var closing = model.Shown[0];
    viewer.Open(live, model.Shown, closing);
    panel.nameField.Box.Text = "Saved On Close";
    CloseWhenIdle(form);
    Check(live.Get(closing.Id).Name == "Saved On Close", "closing the window saves a pending viewer edit");

    // ====================
    // Empty library
    // ====================
    var emptyForm = new ShellForm(Settings.Load(Path.Combine(scratch, "empty-settings.json")), Path.Combine(scratch, "empty"));
    emptyForm.Show();
    Resize(emptyForm, 1280, 800);
    Check(emptyForm.grid.CardCount == 0, "an empty library has no cards");
    Shot(emptyForm, "9-empty-library.png");
    CloseWhenIdle(emptyForm);

    // ====================
    // No library
    // ====================
    // A file where the library folder should be: the window has no library, the importer still plans, and an import says why it can't run
    var blockedPath = Path.Combine(scratch, "blocked");
    File.WriteAllText(blockedPath, "a file where the library folder should be");
    var blockedForm = new ShellForm(Settings.Load(Path.Combine(scratch, "blocked-settings.json")), blockedPath);
    blockedForm.Show();
    Resize(blockedForm, 1280, 800);
    Check(blockedForm.library == null, "a library folder that can't be opened leaves the window with no library");
    var blockedImporter = blockedForm.importer;
    var blockedSet = Path.Combine(importRoot, "blocked-set");
    Directory.CreateDirectory(blockedSet);
    DrawImage(Path.Combine(blockedSet, "orphan_color.png"), 24, 24, Color.Indigo);
    OpenFromTopBar(blockedForm, "Add textures");
    var blockedPlan = blockedImporter.AddPaths([blockedSet]);
    WaitFor(() => blockedPlan.IsCompleted);
    Pump(100);
    Check(blockedImporter.Groups.Count == 1 && blockedImporter.Groups[0].Name == "Orphan", "with no library the importer still plans, with a fresh duplicate finder");
    blockedImporter.moveBox.Checked = false;
    blockedImporter.okButton.PerformClick();
    var blockedToast = Descendants(blockedForm).OfType<OverlayLabel>().First(l => l.Anchor == AnchorStyles.Bottom);
    Check(WaitFor(() => blockedImporter.okButton.Text != "Adding…"), "an import with no library ends");
    Pump(100);
    Check(blockedForm.dialogs.IsOpen && blockedImporter.Groups.Count == 1 && blockedImporter.okButton.Enabled && blockedToast.Visible && blockedToast.Text.StartsWith("No library is open"), $"it says no library is open and keeps the dialog and its group (\"{blockedToast.Text}\")");
    Press(blockedForm.dialogs, Keys.Escape);
    CloseWhenIdle(blockedForm);
}

// A bare scrolling control whose content height the checks set
sealed class TallList() : ScrollingControl(false)
{
    public void SetHeight(int height) => SetContentHeight(height);
}

static class Native
{
    const int KeyDown = 0x100;
    const int CharMessage = 0x102;
    public const int MouseMove = 0x200;
    public const int MouseDown = 0x201;
    public const int MouseUp = 0x202;

    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

    // One wheel notch up or down over the screen point
    public static void Wheel(IntPtr window, int delta, Point screenAt) => PostMessage(window, 0x20A, (IntPtr)(delta << 16), Pack(screenAt));

    [DllImport("user32.dll")]
    static extern uint GetGuiResources(IntPtr process, uint flags);

    // How many user objects (windows among them) this process holds
    public static uint UserObjects() => GetGuiResources(System.Diagnostics.Process.GetCurrentProcess().Handle, 1);

    // Raises a drag event on the control as the drop target would, with the keys up and the point at the corner, and returns the arguments the handlers answered
    public static DragEventArgs Drag(Control control, string handler, IDataObject data)
    {
        // A new drag starts with the effect the last one ended with, so a handler that leaves it alone accepts
        var args = new DragEventArgs(data, 0, 0, 0, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link, DragDropEffects.Copy);
        Raise(control, handler, args);
        return args;
    }

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    // Shows keyboard cues (focus rings) in the window, as the first key press in it would
    public static void ShowFocusCues(IntPtr window) => SendMessage(window, 0x128, (IntPtr)((1 << 16) | 2), IntPtr.Zero);

    // Two left clicks in quick succession, as Windows delivers them: the second press arrives as a double-click message
    public static void QuickClicks(IntPtr window, Point at)
    {
        var position = Pack(at);
        SendMessage(window, MouseDown, (IntPtr)1, position);
        SendMessage(window, MouseUp, IntPtr.Zero, position);
        SendMessage(window, 0x203, (IntPtr)1, position);
        SendMessage(window, MouseUp, IntPtr.Zero, position);
    }

    // A choice picked by the user: the list moves to it and raises the event only a pick raises, which setting SelectedIndex alone does not
    public static void Pick(ComboBox box, int index)
    {
        box.SelectedIndex = index;
        Raise(box, "OnSelectionChangeCommitted", EventArgs.Empty);
    }

    // Raises a key press on the control as typing would, and returns the arguments the handlers answered
    public static KeyPressEventArgs Press(Control control, char character)
    {
        var args = new KeyPressEventArgs(character);
        Raise(control, "OnKeyPress", args);
        return args;
    }

    public static void Key(IntPtr window, Keys key) => PostMessage(window, KeyDown, (IntPtr)(int)key, IntPtr.Zero);

    public static void Char(IntPtr window, char character) => PostMessage(window, CharMessage, (IntPtr)character, IntPtr.Zero);

    // The left button counts as held for everything but its release
    public static void Mouse(IntPtr window, int message, Point at) => PostMessage(window, message, message == MouseUp ? IntPtr.Zero : (IntPtr)1, Pack(at));

    // A left click raised on the control itself: WinForms only turns a posted press and release into a click when its window is the one on screen under the point, which another window covering the check's window breaks
    public static void Click(Control control, Point at) => Click(control, at, MouseButtons.Left);

    // A right click raised the same way
    public static void RightClick(Control control, Point at) => Click(control, at, MouseButtons.Right);

    static void Click(Control control, Point at, MouseButtons button)
    {
        var args = new MouseEventArgs(button, 1, at.X, at.Y, 0);
        foreach (var name in new[] { "OnMouseDown", "OnMouseUp", "OnMouseClick" })
            Raise(control, name, args);
    }

    // Calls the control's protected On method, as the window's messages would
    public static void Raise(Control control, string method, EventArgs args) =>
        control.GetType().GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.Invoke(control, [args]);

    // The position as a mouse message's lParam
    public static IntPtr Pack(Point at) => (IntPtr)((at.Y << 16) | (at.X & 0xFFFF));
}
