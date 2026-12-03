using System.Security.Cryptography;
using System.Text;

namespace Magpie;

/// <summary>Starts the Magpie window unless one is already open with the same settings; "--library <folder>" opens that library for this run without changing the saved setting, and "--settings <file>" reads and saves settings there instead of %APPDATA% (test runs).</summary>
static class Program
{
    // WinForms needs a single-threaded apartment (pickers, drag and drop, clipboard), which top-level statements don't give
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.Dark);
        string? libraryOverride = Argument(args, "--library");
        var settingsPath = Path.GetFullPath(Argument(args, "--settings") ?? Settings.DefaultPath);
        // One window per settings file, so two windows never save the same library; test runs pass their own settings file
        var settingsKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settingsPath.ToLowerInvariant())))[..16];
        using var running = new Mutex(true, @"Local\Magpie-" + settingsKey, out bool isOnlyWindow);
        if (!isOnlyWindow)
        {
            // Let go first, so a box left open behind other windows can't block the next launch
            running.Dispose();
            MessageBox.Show("Magpie is already open.", "Magpie");
            return;
        }
        Settings settings;
        try
        {
            settings = Settings.Load(settingsPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (MessageBox.Show($"Magpie can't read its settings file:\n{ex.Message}\n\nStart with default settings and save them over that file?", "Magpie", MessageBoxButtons.YesNo) != DialogResult.Yes)
                return;
            settings = Settings.Defaults(settingsPath);
            settings.OnSaveFailed += HandleDefaultsSaveFailed;
            settings.Save();
            settings.OnSaveFailed -= HandleDefaultsSaveFailed;
        }
        Application.Run(new ShellForm(settings, libraryOverride));
    }

    // ====================
    // Event Handlers
    // ====================
    // The window reports later failed saves; this one comes before it exists
    static void HandleDefaultsSaveFailed(string message) => MessageBox.Show($"The default settings weren't saved:\n{message}", "Magpie");

    // ====================
    // Internal Helpers
    // ====================
    static string? Argument(string[] args, string name)
    {
        int flag = Array.IndexOf(args, name);
        return flag >= 0 && flag + 1 < args.Length ? args[flag + 1] : null;
    }
}
