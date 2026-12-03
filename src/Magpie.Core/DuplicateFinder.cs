namespace Magpie.Core;

/// <summary>Finds files whose bytes match a file registered earlier, comparing only files of the same size, so an import can flag files the library or the import already holds.</summary>
public sealed class DuplicateFinder
{
    // ====================
    // Constants
    // ====================
    const int ChunkBytes = 64 * 1024;

    // ====================
    // Fields
    // ====================
    readonly Dictionary<long, List<(string Path, string Note)>> bySize = new();
    // Shared by every comparison, so a finder is for one thread at a time
    readonly byte[] bufferA = new byte[ChunkBytes];
    readonly byte[] bufferB = new byte[ChunkBytes];

    // ====================
    // Public Methods
    // ====================
    /// <summary>Registers a file; Find returns its note for any later file with the same bytes.</summary>
    public void Add(string path, long size, string note)
    {
        if (!bySize.TryGetValue(size, out var files))
            bySize[size] = files = new();
        files.Add((path, note));
    }

    /// <summary>The first registered file with the same bytes and its note, or null when there is none.</summary>
    public (string Path, string Note)? Find(string path, long size) =>
        bySize.TryGetValue(size, out var files) && files.FindIndex(f => SameBytes(path, f.Path)) is >= 0 and var index ? files[index] : null;

    // ====================
    // Internal Helpers
    // ====================
    // Reads both files in step, so a difference stops early and large maps are never held whole; a file that can't be read counts as different
    bool SameBytes(string a, string b)
    {
        try
        {
            using var first = ImageCodec.OpenShared(a);
            using var second = ImageCodec.OpenShared(b);
            while (true)
            {
                int readA = first.ReadAtLeast(bufferA, ChunkBytes, false);
                int readB = second.ReadAtLeast(bufferB, ChunkBytes, false);
                if (readA != readB || !bufferA.AsSpan(0, readA).SequenceEqual(bufferB.AsSpan(0, readB)))
                    return false;
                if (readA == 0)
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
