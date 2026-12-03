using System.Runtime.InteropServices;

namespace Magpie;

/// <summary>The base of the panels that cover the whole window: it can draw the window as it was, dimmed, behind its own content, and it keeps Tab inside itself.</summary>
abstract class Overlay : Panel
{
    // ====================
    // Fields
    // ====================
    readonly Color veil;
    Bitmap? backdrop;
    bool isBackdropOn;
    bool isRetakePending;

    // ====================
    // Constructor
    // ====================
    /// <param name="veil">The color laid over the picture of the window, which sets how dark it shows.</param>
    protected Overlay(Color veil)
    {
        this.veil = veil;
        Visible = false;
        BackColor = Palette.Bg;
        DoubleBuffered = true;
        ResizeRedraw = true;
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
        // Covers the whole window
        Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
    }

    // ====================
    // Control Overrides
    // ====================
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (backdrop == null)
            return;
        e.Graphics.DrawImage(backdrop, ClientRectangle);
        e.Graphics.FillRectangle(Palette.Brush(veil), ClientRectangle);
    }

    // An arrow key pressed while the overlay itself has the keyboard stays with it, so it never moves the keyboard to a control behind it
    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        RequestRetake();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        RequestRetake();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            backdrop?.Dispose();
        base.Dispose(disposing);
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>Closes the overlay.</summary>
    public abstract void Close();

    // ====================
    // Backdrop
    // ====================
    /// <summary>Takes a picture of the window as it is now, without this overlay or what is in front of it, to draw dimmed behind the content; a change of window size or scale takes a new one.</summary>
    protected void TakeBackdrop()
    {
        isBackdropOn = true;
        TakePicture();
    }

    protected void DropBackdrop()
    {
        isBackdropOn = false;
        backdrop?.Dispose();
        backdrop = null;
    }

    // The picture is taken once the window has laid itself out
    void RequestRetake()
    {
        if (!isBackdropOn || isRetakePending)
            return;
        isRetakePending = true;
        BeginInvoke(HandleRetake);
    }

    // A picture the size of the window is kept, so a restore from minimized does not photograph the window after its caches were freed
    void HandleRetake()
    {
        isRetakePending = false;
        if (isBackdropOn && backdrop?.Size != Parent?.ClientSize)
            TakePicture();
    }

    // A window that is minimized or has no width or height keeps the picture it has
    void TakePicture()
    {
        if (Parent is not { } parent || FindForm() is not { WindowState: not FormWindowState.Minimized } || parent.ClientSize.Width <= 0 || parent.ClientSize.Height <= 0)
            return;
        var picture = new Bitmap(parent.ClientSize.Width, parent.ClientSize.Height);
        using (var g = Graphics.FromImage(picture))
        {
            g.Clear(parent.BackColor);
            // The siblings behind this overlay are drawn one by one, back to front: drawing the whole form would paint controls that float over docked ones underneath them
            for (int i = parent.Controls.Count - 1; i > parent.Controls.GetChildIndex(this); i--)
            {
                if (parent.Controls[i] is not { Visible: true, Width: > 0, Height: > 0 } sibling)
                    continue;
                using var siblingPicture = new Bitmap(sibling.Width, sibling.Height);
                sibling.DrawToBitmap(siblingPicture, new Rectangle(Point.Empty, sibling.Size));
                g.DrawImage(siblingPicture, sibling.Location);
            }
        }
        backdrop?.Dispose();
        backdrop = picture;
    }

    // ====================
    // Keys
    // ====================
    /// <summary>Acts on Esc and Tab, which every overlay treats alike; false when the key is not one of them, or is Esc with a list open, which the list closes first.</summary>
    public bool HandleCommonKey(Keys keyData, Control? focused)
    {
        if (keyData == Keys.Escape)
        {
            if (IsListOpen(focused))
                return false;
            Close();
            return true;
        }
        if ((keyData & Keys.KeyCode) != Keys.Tab || (keyData & (Keys.Control | Keys.Alt)) != 0)
            return false;
        MoveFocus(focused, (keyData & Keys.Shift) == 0);
        return true;
    }

    // ====================
    // Internal Helpers
    // ====================
    /// <summary>Moves the keyboard to the next or previous control inside this overlay, ending on the overlay itself.</summary>
    void MoveFocus(Control? focused, bool isForward)
    {
        if (focused == null || focused == this || !Contains(focused))
            SelectNextControl(null, isForward, true, true, false);
        else if (!SelectNextControl(focused, isForward, true, true, false))
            Focus();
    }

    /// <summary>Whether the focused control has a list open that Esc closes first.</summary>
    static bool IsListOpen(Control? focused) =>
        focused is ComboBox { DroppedDown: true } || (focused is TextBox { AutoCompleteMode: not AutoCompleteMode.None } && IsSuggestionListShown());

    // Windows shows a text box's suggestions in a top-level window on the thread that owns the box; other apps keep hidden ones of their own
    static bool IsSuggestionListShown()
    {
        const string ListClass = "Auto-Suggest Dropdown";
        for (nint window = FindWindowEx(0, 0, ListClass, null); window != 0; window = FindWindowEx(0, window, ListClass, null))
            if (IsWindowVisible(window) && GetWindowThreadProcessId(window, 0) == GetCurrentThreadId())
                return true;
        return false;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint FindWindowEx(nint parent, nint after, string className, string? windowName);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(nint window, nint processId);

    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();
}
