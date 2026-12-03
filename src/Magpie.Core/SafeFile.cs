namespace Magpie.Core;

/// <summary>Reads and writes files that must never be left half written, trying again when another program holds one for a moment.</summary>
public static class SafeFile
{
    // ====================
    // Constants
    // ====================
    /// <summary>Tries in all for a read or write that must not be lost to a file another program holds for a moment.</summary>
    public const int LockedFileAttempts = 5;
    const int RetryMilliseconds = 100;

    // ====================
    // Public Methods
    // ====================
    /// <summary>Reads the whole file; a file another program holds for a moment is tried again, up to attempts tries in all, before the read throws.</summary>
    public static string ReadAllText(string path, int attempts) => Retry(() => File.ReadAllText(path), attempts);

    /// <summary>Has write make the file at path + ".part" and moves that over the file, so a failed or torn write never leaves half a file, and a failed try deletes its .part. A sync client or virus scanner reading the file blocks replacing it for a moment, so a failed try is repeated, up to attempts tries in all, before it throws.</summary>
    public static void Write(string path, Action<string> write, int attempts) => Retry(() =>
    {
        var temp = path + ".part";
        try
        {
            write(temp);
            File.Move(temp, path, true);
        }
        catch
        {
            // A .part another program holds stays behind rather than hiding why the write failed
            try
            {
                File.Delete(temp);
            }
            catch (IOException)
            {
            }
            throw;
        }
        return true;
    }, attempts);

    /// <summary>Writes the text as <see cref="Write"/> does.</summary>
    public static void WriteText(string path, string text, int attempts) => Write(path, temp => File.WriteAllText(temp, text), attempts);

    // ====================
    // Internal Helpers
    // ====================
    static T Retry<T>(Func<T> work, int attempts)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return work();
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < attempts)
            {
                Thread.Sleep(RetryMilliseconds);
            }
        }
    }
}
