namespace Magpie;

/// <summary>A drawn control that scrolls its content: the scroll position (wheel steps, optionally eased), its thin scroll strip and the drag of its thumb, and the repaint and hover search that follow a scroll. Subclasses set the content height and draw at the scroll offset.</summary>
abstract class ScrollingControl : DrawnControl
{
    // ====================
    // Constants
    // ====================
    const int AnimationMilliseconds = 15;
    // Each animation tick covers this share of the way left to the target
    const double EaseShare = 0.3;

    // ====================
    // Properties
    // ====================
    /// <summary>Pixels scrolled from the top of the content.</summary>
    internal int ScrollOffset { get; private set; }

    /// <summary>The last press landed on the scroll strip, so the click it ends is not for the content.</summary>
    protected bool IsStripPress { get; private set; }

    // ====================
    // Fields
    // ====================
    readonly System.Windows.Forms.Timer? animation;
    int target;
    int contentHeight;
    bool isDragging;
    int grabOffset;

    // ====================
    // Constructor
    // ====================
    /// <param name="isSmooth">True to ease the wheel's steps over a few frames instead of jumping.</param>
    protected ScrollingControl(bool isSmooth)
    {
        if (!isSmooth)
            return;
        animation = new System.Windows.Forms.Timer { Interval = AnimationMilliseconds };
        animation.Tick += HandleAnimationTick;
    }

    // ====================
    // Control Overrides
    // ====================
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!TryDragThumb(e.Y))
            base.OnMouseMove(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        PrepareScroll();
        IsStripPress = TryGrabThumb(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        isDragging = false;
    }

    // A drag ends when the mouse is taken away mid-press, as by Alt+Tab
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        isDragging = false;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        PrepareScroll();
        ScrollTo(target - e.Delta * S(NotchPixels) / 120);
        if (e is HandledMouseEventArgs handled)
            handled.Handled = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            animation?.Dispose();
        base.Dispose(disposing);
    }

    // ====================
    // Event Handlers
    // ====================
    void HandleAnimationTick(object? sender, EventArgs e)
    {
        int remaining = target - ScrollOffset;
        if (remaining == 0)
        {
            animation?.Stop();
            return;
        }
        int step = (int)(remaining * EaseShare);
        SetOffset(ScrollOffset + (step == 0 ? Math.Sign(remaining) : step));
    }

    // ====================
    // Scrolling Hooks
    // ====================
    /// <summary>Called before a press or wheel step reaches the scroll position, so a control that measures its content late can do it first.</summary>
    protected virtual void PrepareScroll()
    {
    }

    /// <summary>Called when the offset has changed, before the repaint.</summary>
    protected virtual void OnContentScrolled()
    {
    }

    // ====================
    // Scrolling
    // ====================
    /// <summary>Sets the height of everything the control scrolls; the position stays within it.</summary>
    protected void SetContentHeight(int height)
    {
        contentHeight = height;
        ScrollNow(target);
    }

    /// <summary>Moves to the position at once, within the content.</summary>
    internal void ScrollNow(int offset)
    {
        animation?.Stop();
        target = Math.Clamp(offset, 0, MaxOffset);
        SetOffset(target);
    }

    /// <summary>Moves toward the position, easing when smooth.</summary>
    protected void ScrollTo(int offset)
    {
        if (animation == null)
        {
            ScrollNow(offset);
            return;
        }
        target = Math.Clamp(offset, 0, MaxOffset);
        animation.Start();
    }

    /// <summary>Draws the scroll thumb when the content is taller than the control.</summary>
    protected void PaintScrollStrip(Graphics g)
    {
        if (contentHeight > Height)
            g.FillRectangle(Palette.Brush(Palette.Line), ThumbBounds());
    }

    // ====================
    // Content Search
    // ====================
    /// <summary>The first of count stacked rows that ends below the content position, or count when none does; bottomOf gives the content position where a row ends.</summary>
    protected static int FirstEndingBelow(int count, int contentY, Func<int, int> bottomOf)
    {
        int low = 0, high = count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (bottomOf(middle) > contentY)
                high = middle;
            else
                low = middle + 1;
        }
        return low;
    }

    // ====================
    // Internal Helpers
    // ====================
    int MaxOffset => Math.Max(0, contentHeight - Height);

    void SetOffset(int value)
    {
        if (value == ScrollOffset)
            return;
        ScrollOffset = value;
        OnContentScrolled();
        Invalidate();
        var cursor = PointToClient(Cursor.Position);
        if (ClientRectangle.Contains(cursor))
            MoveHover(cursor);
        else
            ClearHover();
    }

    // Grabs the thumb when the press is on the strip, centering it under the mouse when the press missed it; true when the press was on the strip
    bool TryGrabThumb(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || contentHeight <= Height || e.X < Width - S(10))
            return false;
        var thumb = ThumbBounds();
        isDragging = true;
        grabOffset = thumb.Contains(e.Location) ? e.Y - thumb.Y : thumb.Height / 2;
        TryDragThumb(e.Y);
        return true;
    }

    // Moves the grabbed thumb to the mouse; false when no thumb is grabbed
    bool TryDragThumb(int mouseY)
    {
        if (!isDragging)
            return false;
        ScrollNow((int)((long)(mouseY - grabOffset) * (contentHeight - Height) / Math.Max(1, Height - ThumbBounds().Height)));
        return true;
    }

    Rectangle ThumbBounds()
    {
        int width = S(6);
        int height = Math.Max(S(24), (int)((long)Height * Height / Math.Max(1, contentHeight)));
        int y = (int)((long)ScrollOffset * (Height - height) / Math.Max(1, contentHeight - Height));
        return new Rectangle(Width - width - S(2), y, width, height);
    }
}
