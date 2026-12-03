using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Magpie.Core;

namespace Magpie;

/// <summary>Shows one map on a checkerboard with fit, 100% and tiled views, wheel zoom, drag pan and double-click zoom. It decodes at screen size on a background thread and again at full resolution only while the zoom shows more than that; UI thread only.</summary>
sealed class ImageStage : DrawnControl
{
    // ====================
    // Data Structures
    // ====================
    /// <summary>How the image is placed: Fit shows it whole, Actual at its own pixel size, Free wherever the user zoomed or dragged it.</summary>
    public enum ViewMode
    {
        Fit,
        Actual,
        Free,
    }

    /// <summary>A decoded map: the file's own size and the bitmap, which is smaller when decoded at screen size.</summary>
    sealed record Loaded(int NativeWidth, int NativeHeight, Bitmap Image);

    // ====================
    // Constants
    // ====================
    const double FitMargin = 0.98;
    const double MinScale = 0.02;
    const double MaxScale = 32;
    // 0.0015 of zoom per pixel of a 100 pixel wheel notch; a WinForms notch is 120
    const double WheelZoomPerDelta = 0.0015 * 100 / 120;
    // Decoding at full resolution is asked for with this side
    const int FullDetail = int.MaxValue;
    // A bitmap this much smaller than the screen size is decoded again; while zooming freely a full-size one is kept until the image shows at this share of the screen, so zooming back and forth does not decode each time
    const double GrowShare = 1.05;
    const double ReleaseShare = 0.8;
    static readonly Color CheckerDark = ColorTranslator.FromHtml("#0d131b");
    static readonly Color CheckerLight = ColorTranslator.FromHtml("#121a24");
    static readonly Color ZoomFill = Color.FromArgb(217, 20, 28, 40);
    static readonly Color MessageFill = Color.FromArgb(240, 20, 28, 40);

    // ====================
    // Properties
    // ====================
    public ViewMode Mode { get; private set; } = ViewMode.Fit;
    public bool IsTiled { get; private set; }

    // ====================
    // Events
    // ====================
    /// <summary>The view mode, tiling or zoom changed.</summary>
    public event Action? OnViewChanged;

    // ====================
    // Fields
    // ====================
    readonly SemaphoreSlim decodeGate = new(1);
    readonly ImageAttributes drawAttributes = new();
    TextureBrush? checkerBrush;
    // Fills the tiled view; built for the current bitmap and disposed with it
    TextureBrush? tileBrush;
    internal Bitmap? image;
    internal string? path;
    SampleSpace space;
    int nativeWidth;
    int nativeHeight;
    internal double scale;
    double offsetX;
    double offsetY;
    // Bumped to cancel every load in flight, so a late result is dropped
    volatile int token;
    bool isLoading;
    // The side the load in flight asked for
    int loadSide;
    bool isFreed;
    // Set when a load for the current map failed while an image was showing, so the same load is not tried on every zoom or pan
    bool hasDetailFailed;
    bool isDragging;
    Point dragStart;
    double dragOffsetX;
    double dragOffsetY;
    internal string message = "";
    Rectangle messageBounds;
    string zoomText = "";
    int zoomPercent = -1;
    bool zoomIsTiled;
    Rectangle zoomBounds;

    // ====================
    // Constructor
    // ====================
    public ImageStage()
    {
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.StandardDoubleClick, true);
        // Mirrored edges keep a scaled bitmap from fading at its border
        drawAttributes.SetWrapMode(WrapMode.TileFlipXY);
    }

    // ====================
    // Control Overrides
    // ====================
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        checkerBrush ??= Palette.BuildChecker(S(12), CheckerDark, CheckerLight);
        g.FillRectangle(checkerBrush, e.ClipRectangle);
        if (image != null)
            PaintImage(g, image, e.ClipRectangle);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (zoomText.Length > 0)
        {
            Palette.FillRounded(g, ZoomFill, zoomBounds, S(4));
            Palette.DrawText(g, zoomText, Faces.Get(Face.Body, this), Rectangle.Inflate(zoomBounds, -S(8), -S(2)), Palette.Dim, Palette.Left);
        }
        if (message.Length > 0)
        {
            int radius = S(6);
            Palette.FillRounded(g, MessageFill, messageBounds, radius);
            Palette.OutlineRounded(g, Palette.Line, messageBounds, radius);
            Palette.DrawText(g, message, Faces.Get(Face.Body, this), Rectangle.Inflate(messageBounds, -S(12), -S(6)), Palette.Text, Palette.Centered);
        }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        LayoutMessage();
        if (Mode == ViewMode.Fit)
            Fit();
        else
            EnsureDetail();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        checkerBrush?.Dispose();
        checkerBrush = null;
        // No real percentage is -2, so the next refresh rebuilds the text at the new scale
        zoomPercent = -2;
        RefreshZoomText();
        LayoutMessage();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
            return;
        isDragging = true;
        dragStart = e.Location;
        dragOffsetX = offsetX;
        dragOffsetY = offsetY;
        Cursor = Cursors.SizeAll;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        // A double-click can report a move of no distance, which is not a pan
        if (!isDragging || nativeWidth == 0 || e.Location == dragStart)
            return;
        offsetX = dragOffsetX + e.X - dragStart.X;
        offsetY = dragOffsetY + e.Y - dragStart.Y;
        Mode = ViewMode.Free;
        Apply();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        EndDrag();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        EndDrag();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ZoomAt(e.Location, Math.Exp(e.Delta * WheelZoomPerDelta));
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        ToggleFitAt(e.Location);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            token++;
            DisposeImage();
            checkerBrush?.Dispose();
            drawAttributes.Dispose();
        }
        base.Dispose(disposing);
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>Loads the map in the background, showing "Loading…" meanwhile; a load still running for an earlier map is dropped.</summary>
    public void ShowMap(string file, SampleSpace mapSpace)
    {
        Clear("Loading…");
        path = file;
        space = mapSpace;
        // A map shown at its own size starts at full resolution
        StartLoad(file, mapSpace, Mode == ViewMode.Actual ? FullDetail : ScreenSide);
    }

    /// <summary>Drops the image and any load in flight and shows the message, or nothing when it is empty.</summary>
    public void Clear(string text)
    {
        token++;
        path = null;
        isLoading = false;
        isFreed = false;
        hasDetailFailed = false;
        DisposeImage();
        nativeWidth = nativeHeight = 0;
        RefreshZoomText();
        SetMessage(text);
    }

    /// <summary>Disposes the bitmap and cancels loads, as when the window is minimized; RestoreImage brings it back.</summary>
    public void FreeImage()
    {
        if (path == null)
            return;
        token++;
        isLoading = false;
        isFreed = true;
        DisposeImage();
        Invalidate();
    }

    /// <summary>Loads again the map FreeImage released, keeping the zoom and position.</summary>
    public void RestoreImage()
    {
        if (!isFreed || path == null)
            return;
        isFreed = false;
        StartLoad(path, space, ScreenSide);
    }

    /// <summary>Points the shown map at its file's new name and kind's sample space after a save. A failed load restarts, and a pending or running one only on a new name or space; a showing map loads again only when its space changed.</summary>
    public void Retarget(string file, SampleSpace mapSpace)
    {
        if (path == null)
            return;
        bool isSameFile = file == path, isSameSpace = mapSpace == space;
        if (!isSameFile)
            hasDetailFailed = false;
        path = file;
        space = mapSpace;
        // A map at its own size decodes the same in every space, and a load already running for this file and space is left to finish
        if (isFreed || (isLoading && isSameFile && isSameSpace) || (!isLoading && image != null && (isSameSpace || ImageSide == NativeSide)))
            return;
        token++;
        // A shrink in the old space loads again at screen size; the zoom asks for more detail afterwards if it needs it
        StartLoad(file, space, isSameSpace ? loadSide : ScreenSide);
    }

    public void Fit()
    {
        Mode = ViewMode.Fit;
        if (nativeWidth == 0 || Width == 0 || Height == 0)
        {
            OnViewChanged?.Invoke();
            return;
        }
        int tiles = IsTiled ? 3 : 1;
        scale = Math.Min(Width / (double)(nativeWidth * tiles), Height / (double)(nativeHeight * tiles)) * (IsTiled ? 1 : FitMargin);
        offsetX = (Width - nativeWidth * tiles * scale) / 2;
        offsetY = (Height - nativeHeight * tiles * scale) / 2;
        Apply();
    }

    public void Actual()
    {
        Mode = ViewMode.Actual;
        scale = 1;
        offsetX = (Width - nativeWidth) / 2.0;
        offsetY = (Height - nativeHeight) / 2.0;
        Apply();
    }

    /// <summary>Switches between one image and a repeating pattern, and fits the view.</summary>
    public void ToggleTiled()
    {
        IsTiled = !IsTiled;
        Fit();
    }

    // ====================
    // Mouse Views
    // ====================
    void EndDrag()
    {
        isDragging = false;
        Cursor = Cursors.Hand;
    }

    // What the wheel and the double-click do, apart from the mouse messages that start them
    internal void ZoomAt(Point center, double factor)
    {
        if (nativeWidth == 0)
            return;
        double zoomed = Math.Clamp(scale * factor, MinScale, MaxScale);
        offsetX = center.X - (center.X - offsetX) * (zoomed / scale);
        offsetY = center.Y - (center.Y - offsetY) * (zoomed / scale);
        scale = zoomed;
        Mode = ViewMode.Free;
        Apply();
    }

    // A fitted image goes to its own size under the point; any other view goes back to fit
    internal void ToggleFitAt(Point point)
    {
        if (nativeWidth == 0)
            return;
        if (Mode == ViewMode.Fit)
            ZoomAt(point, 1 / scale);
        else
            Fit();
    }

    // ====================
    // Testing Access
    // ====================
    internal PointF Offset => new((float)offsetX, (float)offsetY);

    internal bool HasDetailFailed => hasDetailFailed;

    // ====================
    // Loading
    // ====================
    // The longest side a bitmap needs to fill the stage
    int ScreenSide => Math.Max(Math.Max(Width, Height), 1);

    /// <summary>The longer side of the loaded bitmap in pixels, or 0 without one.</summary>
    internal int ImageSide => image == null ? 0 : Math.Max(image.Width, image.Height);

    /// <summary>The longer side of the file's own size, or 0 before it is known.</summary>
    internal int NativeSide => Math.Max(nativeWidth, nativeHeight);

    // The loaded bitmap is the map at full resolution and larger than the screen
    bool IsLargeFullSize => ImageSide == NativeSide && NativeSide > ScreenSide;

    void StartLoad(string file, SampleSpace mapSpace, int side)
    {
        isLoading = true;
        loadSide = side;
        _ = LoadAsync(token, file, mapSpace, side);
    }

    // Runs on the UI thread between the awaits; a result for a map or size that is no longer wanted is disposed
    async Task LoadAsync(int loadToken, string file, SampleSpace mapSpace, int side)
    {
        Loaded? loaded = null;
        try
        {
            loaded = await DecodeAsync(loadToken, file, mapSpace, side);
        }
        catch (Exception)
        {
            // Any failure to read or decode leaves loaded null
        }
        if (loadToken != token || IsDisposed)
        {
            loaded?.Image.Dispose();
            return;
        }
        isLoading = false;
        if (loaded == null)
        {
            // A failed load of another size leaves the image showing
            if (image == null)
                SetMessage("This file could not be opened.");
            else
                hasDetailFailed = true;
            return;
        }
        bool isFirst = nativeWidth == 0;
        DisposeImage();
        image = loaded.Image;
        if (!isFirst)
        {
            Invalidate();
            EnsureDetail();
            return;
        }
        nativeWidth = loaded.NativeWidth;
        nativeHeight = loaded.NativeHeight;
        SetMessage("");
        if (Mode == ViewMode.Actual)
            Actual();
        else
            Fit();
    }

    // One decode at a time, so stepping quickly through large maps queues cheap checks instead of piling up decodes
    async Task<Loaded?> DecodeAsync(int loadToken, string file, SampleSpace mapSpace, int side)
    {
        await decodeGate.WaitAsync();
        try
        {
            return await Task.Run(() => loadToken == token ? Decode(loadToken, file, mapSpace, side) : null);
        }
        finally
        {
            decodeGate.Release();
        }
    }

    // Runs on a pool thread; null when the map was left while its size was read
    Loaded? Decode(int loadToken, string file, SampleSpace mapSpace, int side)
    {
        var (width, height) = ImageCodec.ReadSize(file);
        if (loadToken != token)
            return null;
        return new Loaded(width, height, side == FullDetail ? DecodeFull(file, width, height) : ToBitmap(ImageCodec.LoadScaled(file, side, mapSpace)));
    }

    // WIC formats decode straight into the bitmap's memory, so the full-size map exists only once; TGA and PSD decode whole first
    static Bitmap DecodeFull(string file, int width, int height) => ImageCodec.IsStbFormat(file)
        ? ToBitmap(ImageCodec.Load(file))
        : NewPremultipliedBitmap(width, height, data => ImageCodec.LoadPremultipliedInto(file, data.Scan0, data.Stride, width, height));

    // A premultiplied copy, so drawing it is a plain blit; the pixels are premultiplied in place and not used again
    static Bitmap ToBitmap(Pixels pixels)
    {
        var bgra = pixels.Bgra;
        for (int i = 3; i < bgra.Length; i += 4)
        {
            int alpha = bgra[i];
            if (alpha == 255)
                continue;
            bgra[i - 3] = (byte)(bgra[i - 3] * alpha / 255);
            bgra[i - 2] = (byte)(bgra[i - 2] * alpha / 255);
            bgra[i - 1] = (byte)(bgra[i - 1] * alpha / 255);
        }
        return NewPremultipliedBitmap(pixels.Width, pixels.Height, data => Marshal.Copy(bgra, 0, data.Scan0, bgra.Length));
    }

    // The bitmap is unlocked once fill returns, and disposed when it throws
    static Bitmap NewPremultipliedBitmap(int width, int height, Action<BitmapData> fill)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            fill(data);
        }
        catch
        {
            bitmap.UnlockBits(data);
            bitmap.Dispose();
            throw;
        }
        bitmap.UnlockBits(data);
        return bitmap;
    }

    // Loads the map again at full resolution when the zoom shows more than the screen holds, and at screen size when a full-size image is no longer needed or the stage has grown; the old bitmap stays until the new one is in
    void EnsureDetail()
    {
        if (image == null || path == null || isLoading || isFreed || hasDetailFailed || Width == 0 || Height == 0)
            return;
        int current = ImageSide, nativeSide = NativeSide, screen = ScreenSide;
        double shown = scale * nativeSide;
        int wanted;
        if (shown > screen)
            wanted = current < nativeSide ? FullDetail : 0;
        else if (IsLargeFullSize)
            wanted = shown <= (Mode == ViewMode.Free ? screen * ReleaseShare : screen) ? screen : 0;
        else
            wanted = current * GrowShare < Math.Min(screen, nativeSide) ? screen : 0;
        if (wanted != 0)
            StartLoad(path, space, wanted);
    }

    void DisposeImage()
    {
        tileBrush?.Dispose();
        tileBrush = null;
        image?.Dispose();
        image = null;
    }

    // ====================
    // Painting
    // ====================
    void Apply()
    {
        RefreshZoomText();
        Invalidate();
        EnsureDetail();
        OnViewChanged?.Invoke();
    }

    // Rebuilt only when the shown percentage changes, so zooming and panning allocate nothing
    void RefreshZoomText()
    {
        int percent = nativeWidth == 0 ? -1 : (int)Math.Round(scale * 100);
        if (percent == zoomPercent && IsTiled == zoomIsTiled)
            return;
        zoomPercent = percent;
        zoomIsTiled = IsTiled;
        zoomText = percent < 0 ? "" : $"{percent}%{(IsTiled ? " · tiled" : "")}";
        if (zoomText.Length == 0)
            return;
        var text = Palette.TextSize(zoomText, Faces.Get(Face.Body, this));
        zoomBounds = new Rectangle(S(12), S(10), text.Width + S(16), text.Height + S(4));
    }

    void SetMessage(string text)
    {
        message = text;
        LayoutMessage();
        Invalidate();
    }

    void LayoutMessage()
    {
        if (message.Length == 0)
            return;
        var text = Palette.TextSize(message, Faces.Get(Face.Body, this));
        int width = Math.Min(text.Width + S(24), (int)(Width * 0.8));
        int height = text.Height + S(12);
        messageBounds = new Rectangle((Width - width) / 2, Height - S(18) - height, width, height);
    }

    // One image, or each repeat of it when tiled, drawn only where the clip needs it. The screen-size bitmap tiles with one brush fill; a full-size one is shown at most a few cells at a time, and a brush would copy its pixels
    void PaintImage(Graphics g, Bitmap bitmap, Rectangle clip)
    {
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        double cellWidth = nativeWidth * scale, cellHeight = nativeHeight * scale;
        if (!IsTiled)
        {
            PaintCell(g, bitmap, clip, offsetX, offsetY, cellWidth, cellHeight);
            return;
        }
        if (!IsLargeFullSize)
        {
            tileBrush ??= new TextureBrush(bitmap, WrapMode.Tile);
            tileBrush.ResetTransform();
            tileBrush.TranslateTransform((float)offsetX, (float)offsetY);
            tileBrush.ScaleTransform((float)(cellWidth / bitmap.Width), (float)(cellHeight / bitmap.Height));
            g.FillRectangle(tileBrush, clip);
            return;
        }
        int firstColumn = (int)Math.Floor((clip.Left - offsetX) / cellWidth), lastColumn = (int)Math.Floor((clip.Right - 1 - offsetX) / cellWidth);
        int firstRow = (int)Math.Floor((clip.Top - offsetY) / cellHeight), lastRow = (int)Math.Floor((clip.Bottom - 1 - offsetY) / cellHeight);
        for (int row = firstRow; row <= lastRow; row++)
            for (int column = firstColumn; column <= lastColumn; column++)
                PaintCell(g, bitmap, clip, offsetX + column * cellWidth, offsetY + row * cellHeight, cellWidth, cellHeight);
    }

    // Cell edges are rounded the same way from both sides, so repeats meet without a gap; the source rectangle is the part of the bitmap inside the clip
    void PaintCell(Graphics g, Bitmap bitmap, Rectangle clip, double x, double y, double width, double height)
    {
        int left = Math.Max((int)Math.Round(x), clip.Left), right = Math.Min((int)Math.Round(x + width), clip.Right);
        int top = Math.Max((int)Math.Round(y), clip.Top), bottom = Math.Min((int)Math.Round(y + height), clip.Bottom);
        if (right <= left || bottom <= top)
            return;
        double pixelsPerStageX = bitmap.Width / width, pixelsPerStageY = bitmap.Height / height;
        g.DrawImage(bitmap, Rectangle.FromLTRB(left, top, right, bottom), (float)((left - x) * pixelsPerStageX), (float)((top - y) * pixelsPerStageY), (float)((right - left) * pixelsPerStageX), (float)((bottom - top) * pixelsPerStageY), GraphicsUnit.Pixel, drawAttributes);
    }
}
