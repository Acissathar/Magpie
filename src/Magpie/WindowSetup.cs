namespace Magpie;

/// <summary>The icon and saving and restoring where the window was.</summary>
static class WindowSetup
{
    // ====================
    // Fields
    // ====================
    /// <summary>The app icon, shared by every window.</summary>
    public static readonly Icon Logo = LoadIcon();

    /// <summary>The font the main window and the dialog windows start from.</summary>
    public static readonly Font WindowFont = new("Segoe UI", 9.75f);

    // ====================
    // Public Methods
    // ====================
    // A saved spot whose title bar no longer shows on any screen, such as one on an unplugged monitor, falls back to the centered default
    public static void Restore(Form form, Settings settings)
    {
        if (settings.Window is not { } saved)
            return;
        var bounds = new Rectangle(saved.X, saved.Y, saved.Width, saved.Height);
        var titleBar = new Point(bounds.X + Math.Min(100, bounds.Width / 2), bounds.Y + 10);
        if (!Screen.AllScreens.Any(s => s.WorkingArea.Contains(titleBar)))
            return;
        form.StartPosition = FormStartPosition.Manual;
        form.Bounds = bounds;
        if (saved.Maximized)
            form.WindowState = FormWindowState.Maximized;
    }

    /// <summary>Records the window's normal-size bounds and maximized flag in the settings; the caller saves them.</summary>
    public static void Capture(Form form, Settings settings)
    {
        // RestoreBounds holds the normal size while the window is maximized or minimized
        var bounds = form.WindowState == FormWindowState.Normal ? form.Bounds : form.RestoreBounds;
        settings.Window = new WindowPlacement(bounds.X, bounds.Y, bounds.Width, bounds.Height, form.WindowState == FormWindowState.Maximized);
    }

    // ====================
    // Internal Helpers
    // ====================
    static Icon LoadIcon()
    {
        // Loaded whole so the title bar and taskbar each pick the size they need
        using var icon = typeof(WindowSetup).Assembly.GetManifestResourceStream("Magpie.Assets.Magpie.ico") ?? throw new InvalidOperationException("The app icon is missing from the build.");
        return new Icon(icon);
    }
}
