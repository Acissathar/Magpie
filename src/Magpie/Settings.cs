using System.Text.Json;
using Magpie.Core;

namespace Magpie;

/// <summary>The window's normal-size bounds and whether it was maximized when last closed.</summary>
sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized);

/// <summary>Which half of the library the browser shows.</summary>
enum BrowseSide
{
    Textures,
    Audio,
}

/// <summary>How the browser orders entries.</summary>
enum SortOrder
{
    Newest,
    Name,
}

/// <summary>Per-machine settings saved in %APPDATA%\Magpie\settings.json: where the library lives, the last export folder, whether imports move files, where the window was, and the browser's remembered choices.</summary>
sealed class Settings
{
    // ====================
    // Properties
    // ====================
    public string LibraryFolder { get; set; } = InDocuments("Magpie Library");
    public string ExportFolder { get; set; } = InDocuments("Magpie Exports");
    public bool MoveOnImport { get; set; } = true;
    public WindowPlacement? Window { get; set; }
    public BrowseSide Side { get; set; } = BrowseSide.Textures;
    /// <summary>The shelf pill on the audio side; null shows every sound.</summary>
    public Shelf? AudioShelf { get; set; }
    public SortOrder Sort { get; set; } = SortOrder.Newest;
    /// <summary>Card width in pixels at 100% scale.</summary>
    public int CardSize { get; set; } = 220;
    public bool LoopSounds { get; set; }
    /// <summary>Playback volume from 0 to 100.</summary>
    public int Volume { get; set; } = 80;
    /// <summary>Longest side in pixels for texture exports; 0 keeps full size.</summary>
    public int ExportSize { get; set; }
    public ExportFormat ExportFormat { get; set; } = ExportFormat.Source;
    public ExportFormat ExportAudioFormat { get; set; } = ExportFormat.Source;
    /// <summary>The loudness in LUFS exported sound effects are leveled to; null keeps them as recorded.</summary>
    public int? ExportSfxLoudness { get; set; }
    /// <summary>The loudness in LUFS exported music is leveled to; null keeps it as recorded.</summary>
    public int? ExportMusicLoudness { get; set; }

    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Magpie", "settings.json");

    // ====================
    // Events
    // ====================
    /// <summary>A save failed; carries the system's message.</summary>
    public event Action<string>? OnSaveFailed;

    // ====================
    // Fields
    // ====================
    string filePath = DefaultPath;
    bool hasReportedFailure;

    // ====================
    // Public Methods
    // ====================
    /// <summary>The settings saved at path, or defaults that save there; throws an IOException or UnauthorizedAccessException when the file exists but still can't be read after a few tries.</summary>
    public static Settings Load(string path)
    {
        Settings settings;
        try
        {
            settings = File.Exists(path) ? JsonSerializer.Deserialize<Settings>(SafeFile.ReadAllText(path, SafeFile.LockedFileAttempts), Json.Options) ?? new() : new();
        }
        catch (JsonException)
        {
            settings = new();
        }
        settings.Side = OrDefault(settings.Side, BrowseSide.Textures);
        settings.Sort = OrDefault(settings.Sort, SortOrder.Newest);
        settings.ExportFormat = OrDefault(settings.ExportFormat, ExportFormat.Source);
        settings.ExportAudioFormat = OrDefault(settings.ExportAudioFormat, ExportFormat.Source);
        if (settings.AudioShelf is { } shelf && !(Enum.IsDefined(shelf) && shelf.IsSound()))
            settings.AudioShelf = null;
        settings.Volume = Math.Clamp(settings.Volume, 0, 100);
        settings.filePath = path;
        return settings;
    }

    /// <summary>Default settings that save to path.</summary>
    public static Settings Defaults(string path) => new() { filePath = path };

    /// <summary>Saves the settings; a save that fails raises OnSaveFailed instead of throwing, once until a save works again, and the next change tries again.</summary>
    public void Save() => Write(1);

    /// <summary>Saves as Magpie closes; no later change will try again, so a file another program holds for a moment is tried a few times first.</summary>
    public void SaveBeforeClose() => Write(SafeFile.LockedFileAttempts);

    // ====================
    // Internal Helpers
    // ====================
    static T OrDefault<T>(T value, T fallback) where T : struct, Enum => Enum.IsDefined(value) ? value : fallback;

    static string InDocuments(string folder) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), folder);

    void Write(int attempts)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath) ?? ".");
            SafeFile.WriteText(filePath, JsonSerializer.Serialize(this, Json.Options), attempts);
            hasReportedFailure = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (hasReportedFailure)
                return;
            hasReportedFailure = true;
            OnSaveFailed?.Invoke(ex.Message);
        }
    }
}
