/// <summary>Check reporting, exception probes and a test WAV writer shared by check-core.cs and check-ui.cs through #:include.</summary>
static class Harness
{
    // ====================
    // Fields
    // ====================
    static int failures;

    // ====================
    // Reporting
    // ====================
    public static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "pass  " : "FAIL  ") + what);
        if (!ok)
            failures++;
    }

    // Prints the closing line and returns the process exit code
    public static int Report()
    {
        Console.WriteLine(failures == 0 ? "All checks passed." : $"{failures} check(s) failed.");
        return failures == 0 ? 0 : 1;
    }

    // ====================
    // Exception Probes
    // ====================
    public static Exception? Thrown(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    public static bool Throws(Action action) => Thrown(action) != null;

    // ====================
    // Test Sounds
    // ====================
    public static double[] Sine(int rate, double hertz, double seconds, double amplitude) => Enumerable.Range(0, (int)(rate * seconds)).Select(i => amplitude * Math.Sin(2 * Math.PI * hertz * i / rate)).ToArray();

    // Writes one channel of values in -1 to 1 as 16 or 24 bit PCM, or as 32 bit float; extensible uses the WAVE_FORMAT_EXTENSIBLE header
    public static void WriteWav(string path, int rate, double[] values, int bits, bool isFloat, bool extensible)
    {
        int width = bits / 8, dataBytes = values.Length * width, formatSize = extensible ? 40 : 16;
        short pcmOrFloat = (short)(isFloat ? 3 : 1);
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("RIFF"u8);
        writer.Write(20 + formatSize + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(formatSize);
        writer.Write(extensible ? unchecked((short)0xFFFE) : pcmOrFloat);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * width);
        writer.Write((short)width);
        writer.Write((short)bits);
        if (extensible)
        {
            writer.Write((short)22);
            writer.Write((short)bits);
            writer.Write(4);
            writer.Write(pcmOrFloat);
            writer.Write(new byte[14]);
        }
        writer.Write("data"u8);
        writer.Write(dataBytes);
        foreach (var value in values)
        {
            if (isFloat)
                writer.Write((float)value);
            else if (bits == 16)
                writer.Write((short)Math.Round(value * 32767));
            else
            {
                int s = (int)Math.Round(value * 8388607);
                writer.Write([(byte)s, (byte)(s >> 8), (byte)(s >> 16)]);
            }
        }
    }
}
