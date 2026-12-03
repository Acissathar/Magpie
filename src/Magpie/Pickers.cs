using Magpie.Core;

namespace Magpie;

/// <summary>The file and folder dialogs that choose what to import, where to export and which library to open.</summary>
static class Pickers
{
    // ====================
    // Public Methods
    // ====================
    /// <summary>Asks for image and sound files; returns their paths, or null when the dialog is canceled.</summary>
    public static List<string>? PickFiles(IWin32Window owner)
    {
        var images = string.Join(';', ImageCodec.ReadableExtensions.Select(e => "*" + e));
        var sounds = string.Join(';', AudioCodec.Extensions.Select(e => "*" + e));
        using var dialog = new OpenFileDialog
        {
            Title = "Add files",
            Multiselect = true,
            Filter = $"Images and sounds|{images};{sounds}|Images|{images}|Sounds|{sounds}|All files|*.*",
        };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileNames.ToList() : null;
    }

    /// <summary>Asks for a folder, starting at initialFolder (empty for the dialog's own start); returns its path, or null when the dialog is canceled.</summary>
    public static string? PickFolder(IWin32Window owner, string description, string initialFolder)
    {
        using var dialog = new FolderBrowserDialog { Description = description, InitialDirectory = initialFolder };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.SelectedPath : null;
    }
}
