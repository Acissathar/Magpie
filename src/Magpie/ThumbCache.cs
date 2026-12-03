using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Magpie.Core;

namespace Magpie;

/// <summary>Thumbnails of the library's files, loaded from disk on one background thread, scaled to the size they are drawn at and kept within a memory budget; the least recently drawn are disposed first. Everything but the loading itself runs on the UI thread.</summary>
sealed class ThumbCache : IDisposable
{
    // ====================
    // Data Structures
    // ====================
    /// <summary>A loaded thumbnail, or none when the file can't be read; Box is the drawn size it was scaled for.</summary>
    sealed class Slot(Bitmap? image, int box, int stamp)
    {
        public Bitmap? Image { get; } = image;
        public int Box { get; } = box;
        public int Stamp { get; set; } = stamp;
    }

    /// <summary>A queued load; Stamp is the last frame that asked for it, so loads for cards scrolled away are skipped.</summary>
    sealed class Request(string key, int box, int stamp, int generation)
    {
        public string Key { get; } = key;
        public int Generation { get; } = generation;
        public volatile int Box = box;
        public volatile int Stamp = stamp;
    }

    // ====================
    // Constants
    // ====================
    const long BudgetBytes = 64L << 20;

    // ====================
    // Properties
    // ====================
    /// <summary>How many thumbnails are loaded.</summary>
    public int Count => slots.Count(s => s.Value.Image != null);
    /// <summary>How many loads are queued or running.</summary>
    public int PendingCount
    {
        get
        {
            lock (gate)
                return pending.Count;
        }
    }

    // ====================
    // Events
    // ====================
    /// <summary>A thumbnail finished loading and the owner should redraw.</summary>
    public event Action? OnLoaded;

    // ====================
    // Fields
    // ====================
    readonly Control owner;
    readonly Dictionary<string, Slot> slots = new();
    readonly Dictionary<string, Request> pending = new();
    readonly List<Request> queue = new();
    readonly object gate = new();
    readonly Thread worker;
    long bytes;
    volatile int frame;
    // Counts ForgetFailed calls, so a load that failed before one is tried again
    int generation;
    bool isDisposed;

    // ====================
    // Constructor
    // ====================
    public ThumbCache(Control owner)
    {
        this.owner = owner;
        worker = new Thread(RunWorker) { IsBackground = true, Name = "Thumbnail loader" };
        worker.Start();
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>The cache key of a file's thumbnail: its path plus its size, kind and name stamp, which change when the file is replaced, its kind is changed or it is renamed, as when two maps swap names.</summary>
    public static string KeyOf(Library library, string entryId, EntryFile file) => $"{library.ThumbPath(entryId, file.File)}?{file.Bytes}-{file.Kind}-{file.NameStamp}";

    /// <summary>The cache key of an image file that never changes, such as an import's preview.</summary>
    public static string KeyOf(string path) => path + "?";

    /// <summary>Marks the start of a paint; thumbnails asked for since the previous paint count as in use.</summary>
    public void BeginFrame() => frame++;

    /// <summary>The thumbnail for the key (the file path, then "?" and a version that changes with the file) scaled for a card drawn box pixels wide, or null while it loads or when it can't be read. A thumbnail scaled for another size is returned until the right one arrives.</summary>
    public Bitmap? Get(string key, int box)
    {
        if (slots.TryGetValue(key, out var slot))
        {
            slot.Stamp = frame;
            if (slot.Image == null || Wanted(slot.Box) == Wanted(box))
                return slot.Image;
        }
        Enqueue(key, box);
        return slot?.Image;
    }

    /// <summary>Disposes every thumbnail and drops the queued loads, as when the window is minimized.</summary>
    public void Clear()
    {
        lock (gate)
        {
            queue.Clear();
            pending.Clear();
        }
        foreach (var slot in slots.Values)
            slot.Image?.Dispose();
        slots.Clear();
        bytes = 0;
    }

    /// <summary>Drops the thumbnails that could not be read, so a file written since loads on its next draw.</summary>
    public void ForgetFailed()
    {
        generation++;
        foreach (var key in slots.Where(s => s.Value.Image == null).Select(s => s.Key).ToList())
            slots.Remove(key);
    }

    public void Dispose()
    {
        lock (gate)
        {
            isDisposed = true;
            Monitor.PulseAll(gate);
        }
        Clear();
    }

    // ====================
    // Internal Helpers
    // ====================
    // The longest side a thumbnail is loaded at: the card's, but never beyond the saved file's
    static int Wanted(int box) => Math.Min(box, ImageCodec.ThumbSide);

    void Enqueue(string key, int box)
    {
        lock (gate)
        {
            if (pending.TryGetValue(key, out var existing))
            {
                existing.Box = box;
                existing.Stamp = frame;
                return;
            }
            var request = new Request(key, box, frame, generation);
            pending[key] = request;
            queue.Add(request);
            Monitor.Pulse(gate);
        }
    }

    // Takes the newest request first, since it is the nearest to what is on screen; nothing escapes the loop, so one bad file can't end the loading
    void RunWorker()
    {
        while (true)
        {
            Request request;
            bool isStale;
            lock (gate)
            {
                while (queue.Count == 0)
                {
                    if (isDisposed)
                        return;
                    Monitor.Wait(gate);
                }
                request = queue[^1];
                queue.RemoveAt(queue.Count - 1);
                // Checked under the lock, so a draw that asks for the key again either refreshes the stamp first or queues a new load
                isStale = request.Stamp < frame - 1 && TryTakePending(request);
            }
            if (isStale)
                continue;
            // The box is copied so Complete records the size this load was scaled for
            int box = request.Box;
            var image = Load(request.Key, box);
            try
            {
                owner.BeginInvoke(() => Complete(request, image, box));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                image?.Dispose();
                TryTakePending(request);
            }
        }
    }

    // Takes the request off the pending loads; false when Clear dropped it already, so its image is stale
    bool TryTakePending(Request request)
    {
        lock (gate)
            return pending.GetValueOrDefault(request.Key) == request && pending.Remove(request.Key);
    }

    // A 32-bit premultiplied copy no larger than the wanted size, so drawing it is a plain blit; null when the file can't be read
    static Bitmap? Load(string key, int box)
    {
        Bitmap? image = null;
        try
        {
            using var stream = ImageCodec.OpenShared(key[..key.IndexOf('?')]);
            using var source = Image.FromStream(stream);
            var (width, height) = ImageCodec.FitWithin(source.Width, source.Height, Wanted(box));
            image = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(image);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(source, 0, 0, image.Width, image.Height);
            return image;
        }
        catch (Exception)
        {
            image?.Dispose();
            return null;
        }
    }

    // Runs on the UI thread
    void Complete(Request request, Bitmap? image, int box)
    {
        if (!TryTakePending(request))
        {
            image?.Dispose();
            return;
        }
        // The file may have been written between the failed read and ForgetFailed
        if (image == null && request.Generation != generation)
        {
            Enqueue(request.Key, box);
            return;
        }
        Drop(request.Key);
        slots[request.Key] = new Slot(image, box, frame);
        if (image != null)
            bytes += BytesOf(image);
        Evict();
        OnLoaded?.Invoke();
    }

    static long BytesOf(Bitmap image) => (long)image.Width * image.Height * 4;

    void Drop(string key)
    {
        if (!slots.Remove(key, out var slot) || slot.Image == null)
            return;
        bytes -= BytesOf(slot.Image);
        slot.Image.Dispose();
    }

    // Disposes the least recently drawn thumbnails until the budget holds, never one drawn in the current frame
    void Evict()
    {
        while (bytes > BudgetBytes)
        {
            string? oldestPath = null;
            int oldestStamp = frame;
            foreach (var (path, slot) in slots)
            {
                if (slot.Image == null || slot.Stamp >= oldestStamp)
                    continue;
                oldestPath = path;
                oldestStamp = slot.Stamp;
            }
            if (oldestPath == null)
                return;
            Drop(oldestPath);
        }
    }
}
