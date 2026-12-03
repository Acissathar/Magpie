using System.Drawing.Drawing2D;
using Magpie.Core;

namespace Magpie;

/// <summary>A small dark popup that opens the library on a background thread and shows how many entries are read; it appears only when the read is slow, and holds the window under it until the read ends.</summary>
sealed class OpeningPopup : Form
{
    // ====================
    // Constants
    // ====================
    const int ShowDelayMilliseconds = 250;
    const int RefreshMilliseconds = 50;

    // ====================
    // Fields
    // ====================
    readonly Task<Library?> read;
    readonly System.Windows.Forms.Timer refreshTimer = new() { Interval = RefreshMilliseconds };
    int entriesRead;
    int entryTotal;

    // ====================
    // Constructor
    // ====================
    OpeningPopup(Form owner, string folder, List<string> problems)
    {
        Text = "Magpie";
        Icon = WindowSetup.Logo;
        BackColor = Palette.Panel;
        FormBorderStyle = FormBorderStyle.None;
        // Centers on the window's restored bounds even before it shows
        StartPosition = FormStartPosition.CenterParent;
        // The only window on screen at startup, so it takes the taskbar button; CanFocus is false there while Visible is already true
        ShowInTaskbar = !owner.CanFocus;
        DoubleBuffered = true;
        refreshTimer.Tick += HandleRefreshTimerTick;
        read = Task.Run(() => ReadLibrary(folder, problems));
    }

    // ====================
    // Form Overrides
    // ====================
    protected override void OnLoad(EventArgs e)
    {
        // Sized before the base centers it
        ClientSize = new Size(Palette.Scale(360, this), Palette.Scale(120, this));
        base.OnLoad(e);
        refreshTimer.Start();
    }

    // Alt+F4 or the taskbar's Close would end the popup while the read runs on, leaving the window frozen until it ends
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        e.Cancel |= e.CloseReason == CloseReason.UserClosing && !read.IsCompleted;
        base.OnFormClosing(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int pad = Palette.Scale(24, this), iconSide = Palette.Scale(40, this), lineHeight = Palette.Scale(20, this), barHeight = Palette.Scale(4, this);
        g.DrawRectangle(Palette.Pen(Palette.Line), 0, 0, Width - 1, Height - 1);
        g.DrawIcon(WindowSetup.Logo, new Rectangle(pad, pad, iconSide, iconSide));
        int textX = pad + iconSide + Palette.Scale(14, this);
        int total = Volatile.Read(ref entryTotal), done = Volatile.Read(ref entriesRead);
        Palette.DrawText(g, "Opening library", Faces.Get(Face.Bold, this), new Rectangle(textX, pad, Width - textX - pad, lineHeight), Palette.Text, Palette.Left);
        if (total > 0)
            Palette.DrawText(g, $"{done:N0} of {Names.Entries(total)}", Faces.Get(Face.Body, this), new Rectangle(textX, pad + lineHeight, Width - textX - pad, lineHeight), Palette.Dim, Palette.Left);
        var track = new Rectangle(pad, ClientSize.Height - pad - barHeight, ClientSize.Width - pad * 2, barHeight);
        Palette.FillRounded(g, Palette.Panel2, track, barHeight / 2);
        if (total > 0 && done > 0)
            Palette.FillRounded(g, Palette.Accent, track with { Width = (int)((long)track.Width * done / total) }, barHeight / 2);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            refreshTimer.Dispose();
        base.Dispose(disposing);
    }

    // ====================
    // Event Handlers
    // ====================
    // The count is read here on the UI thread, so the read thread never raises an event per entry
    void HandleRefreshTimerTick(object? sender, EventArgs e)
    {
        if (read.IsCompleted)
            Close();
        else
            Invalidate();
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>Opens the library at folder on a background thread, showing the popup over the owner only when that takes longer than a moment; returns null and adds a line to problems when the folder can't be used.</summary>
    public static Library? Open(Form owner, string folder, List<string> problems)
    {
        using var popup = new OpeningPopup(owner, folder, problems);
        if (!popup.read.Wait(ShowDelayMilliseconds))
            popup.ShowDialog(owner);
        return popup.read.GetAwaiter().GetResult();
    }

    // ====================
    // Internal Helpers
    // ====================
    // Runs on a background thread
    Library? ReadLibrary(string folder, List<string> problems)
    {
        try
        {
            return new Library(folder, problems, ReportProgress);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problems.Add($"Can't open the library at {folder}: {ex.Message}");
            return null;
        }
    }

    // Runs on the read threads
    void ReportProgress(int done, int total)
    {
        Volatile.Write(ref entriesRead, done);
        Volatile.Write(ref entryTotal, total);
    }
}
