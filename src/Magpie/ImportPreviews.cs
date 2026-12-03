namespace Magpie;

/// <summary>The temp folder where the import planner writes a small preview of each image it reads, which the import dialog draws its tiles from.</summary>
static class ImportPreviews
{
    // ====================
    // Properties
    // ====================
    public static string Folder { get; } = Path.Combine(Path.GetTempPath(), "Magpie", "import");

    // ====================
    // Public Methods
    // ====================
    /// <summary>Empties the folder, as when the app starts, and makes sure it exists.</summary>
    public static void Reset()
    {
        try
        {
            Directory.Delete(Folder, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A missing folder, or previews another open window still uses; stale files are harmless
        }
        Directory.CreateDirectory(Folder);
    }
}
