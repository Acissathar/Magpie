using System.Diagnostics;

namespace Magpie;

/// <summary>Opens Windows Explorer and web addresses in the default browser.</summary>
static class FileExplorer
{
    // ====================
    // Public Methods
    // ====================
    /// <summary>Opens the folder, creating it first when missing.</summary>
    public static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Run($"\"{path}\"");
    }

    /// <summary>Opens the file's folder with the file selected.</summary>
    public static void Select(string file) => Run($"/select,\"{file}\"");

    /// <summary>Opens the address in the default browser; anything but an http or https address is ignored.</summary>
    public static void OpenUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
    }

    static void Run(string arguments) => Process.Start(new ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = false })?.Dispose();
}
