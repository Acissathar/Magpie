using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StbImageSharp;

namespace Magpie.Core;

/// <summary>An image as 8-bit BGRA pixels, rows top to bottom.</summary>
public sealed record Pixels(int Width, int Height, byte[] Bgra);

/// <summary>How a map's values are averaged when it shrinks.</summary>
public enum SampleSpace
{
    /// <summary>sRGB color, averaged as linear light so shrunk maps keep their brightness.</summary>
    Srgb,
    /// <summary>Plain data such as roughness or height, averaged as stored.</summary>
    Data,
    /// <summary>Tangent-space normals, averaged as vectors and made unit length again.</summary>
    Normal,
}

/// <summary>Reads, shrinks and writes texture images: Windows Imaging Component for the common formats, StbImageSharp for TGA and PSD.</summary>
public static class ImageCodec
{
    // ====================
    // Constants
    // ====================
    public static readonly string[] ReadableExtensions = [".jpg", ".jpeg", ".png", ".tif", ".tiff", ".bmp", ".gif", ".tga", ".psd"];

    /// <summary>Formats an export can keep; TGA and PSD maps are written as PNG.</summary>
    public static readonly string[] WritableExtensions = [".jpg", ".jpeg", ".png", ".tif", ".tiff", ".bmp"];

    /// <summary>Longest side of thumbnails in the grid, the map list and the import dialog.</summary>
    public const int ThumbSide = 256;

    const int JpegQuality = 92;

    static readonly float[] srgbToLinear = Enumerable.Range(0, 256).Select(i => (float)SrgbToLinear(i / 255.0)).ToArray();

    static readonly object wholeDecodeGate = new();

    // ====================
    // Public Methods
    // ====================
    public static bool IsReadable(string path) => ReadableExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Whether the format is read by StbImageSharp, in full, rather than by WIC.</summary>
    public static bool IsStbFormat(string path) => Path.GetExtension(path).ToLowerInvariant() is ".tga" or ".psd";

    /// <summary>Opens a file for reading that a rename or delete can still go through, as autosave does while a decode holds it.</summary>
    public static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    /// <summary>Reads any readable format as BGRA; throws an InvalidDataException naming the file when it can't be read or decoded.</summary>
    public static Pixels Load(string path) => Guard(path, () => IsStbFormat(path) ? LoadStb(path) : LoadWic(path));

    /// <summary>Decodes a WIC-format image straight into native memory as premultiplied BGRA, so a large map never sits in memory twice; width and height are the size ReadSize reports and stride the destination's bytes per row. Same errors as Load.</summary>
    public static void LoadPremultipliedInto(string path, IntPtr destination, int stride, int width, int height) => Guard(path, () =>
    {
        using var stream = OpenShared(path);
        var frame = FirstFrame(stream);
        if (frame.PixelWidth != width || frame.PixelHeight != height)
            throw new InvalidDataException("The image size changed while it was read");
        new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0).CopyPixels(Int32Rect.Empty, destination, stride * height, stride);
    });

    /// <summary>Reads a map at thumbnail size, averaged as its kind is; same errors as Load.</summary>
    public static Pixels LoadThumb(string path, MapKind kind) => LoadScaled(path, ThumbSide, SpaceOf(kind));

    /// <summary>Reads the image with its longer side at most maxSide, keeping its aspect ratio and never enlarging it, averaged in the given space; same errors as Load. WIC formats shrink while decoding, so a large map never sits in memory at full size. TGA and PSD decode in full and shrink after.</summary>
    public static Pixels LoadScaled(string path, int maxSide, SampleSpace space) => Guard(path, () =>
    {
        if (IsStbFormat(path))
        {
            // One at a time, so parallel callers never hold two full maps
            lock (wholeDecodeGate)
                return Shrink(LoadStb(path), maxSide, space);
        }
        var (fullWidth, fullHeight) = ReadWicSize(path);
        var (width, height) = FitWithin(fullWidth, fullHeight, maxSide);
        // WIC averages in stored values, so it stops at twice the size and the last halving averages in the map's own space
        var (decodeWidth, decodeHeight) = FitWithin(fullWidth, fullHeight, maxSide * 2);
        var decoded = LoadWicScaled(path, decodeWidth, decodeHeight);
        return decoded.Width == width && decoded.Height == height ? decoded : Resize(decoded, width, height, space);
    });

    /// <summary>The image's width and height, read from its header without decoding pixels; same errors as Load.</summary>
    public static (int Width, int Height) ReadSize(string path) => Guard(path, () => IsStbFormat(path) ? ReadStbSize(path) : ReadWicSize(path));

    /// <summary>Writes the image in the format its extension names; JPG drops alpha, PNG drops it when every pixel is opaque.</summary>
    public static void Save(Pixels pixels, string path)
    {
        BitmapSource source = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, PixelFormats.Bgra32, null, pixels.Bgra, pixels.Width * 4);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        BitmapEncoder encoder = ext switch
        {
            ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = JpegQuality },
            ".png" => new PngBitmapEncoder(),
            ".tif" or ".tiff" => new TiffBitmapEncoder { Compression = TiffCompressOption.Lzw },
            ".bmp" => new BmpBitmapEncoder(),
            _ => throw new NotSupportedException($"Can't write {ext} files."),
        };
        if (ext is ".jpg" or ".jpeg" || IsOpaque(pixels))
            source = new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);
        encoder.Frames.Add(BitmapFrame.Create(source));
        SafeFile.Write(path, temp =>
        {
            using var stream = File.Create(temp);
            encoder.Save(stream);
        }, 1);
    }

    /// <summary>Shrinks the image by averaging every source pixel each output pixel covers.</summary>
    public static Pixels Resize(Pixels src, int width, int height, SampleSpace space)
    {
        // Each output row sums the source rows it covers, narrowed to the output width one row at a time; consecutive output rows share at most their edge source row, which stays narrowed
        var columns = BoxWeights(src.Width, width);
        var rows = BoxWeights(src.Height, height);
        var bgra = new byte[width * height * 4];
        var narrowed = new float[width * 4];
        var column = new float[width * 4];
        int narrowedRow = -1;
        for (int y = 0; y < height; y++)
        {
            var (start, weights) = rows[y];
            column.AsSpan().Clear();
            for (int k = 0; k < weights.Length; k++)
            {
                if (narrowedRow != start + k)
                {
                    NarrowRow(src, start + k, columns, space, narrowed);
                    narrowedRow = start + k;
                }
                for (int i = 0; i < column.Length; i++)
                    column[i] += narrowed[i] * weights[k];
            }
            for (int x = 0; x < width; x++)
                FromWorking(column.AsSpan(x * 4, 4), space, bgra.AsSpan((y * width + x) * 4, 4));
        }
        return new Pixels(width, height, bgra);
    }

    /// <summary>The image shrunk to fit maxSide, or the same image when it already fits.</summary>
    static Pixels Shrink(Pixels pixels, int maxSide, SampleSpace space)
    {
        var (width, height) = FitWithin(pixels.Width, pixels.Height, maxSide);
        return width == pixels.Width && height == pixels.Height ? pixels : Resize(pixels, width, height, space);
    }

    /// <summary>How a map of this kind is averaged when shrunk.</summary>
    public static SampleSpace SpaceOf(MapKind kind) => kind switch
    {
        MapKind.Color or MapKind.Emissive or MapKind.Specular => SampleSpace.Srgb,
        MapKind.Normal => SampleSpace.Normal,
        _ => SampleSpace.Data,
    };

    /// <summary>The size that fits the image's longest side to maxSide, keeping its aspect ratio; the image's own size when it is already that small.</summary>
    public static (int Width, int Height) FitWithin(int width, int height, int maxSide)
    {
        int longest = Math.Max(width, height);
        if (longest <= maxSide)
            return (width, height);
        double scale = (double)maxSide / longest;
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>Average visible color as 0..1 sRGB values, each point weighted by its opacity, sampling at most 64 x 64 points; an image with nothing visible counts every point the same.</summary>
    public static (double R, double G, double B) AverageColor(Pixels pixels)
    {
        int stepX = Math.Max(1, pixels.Width / 64), stepY = Math.Max(1, pixels.Height / 64);
        double r = 0, g = 0, b = 0, weight = 0, plainR = 0, plainG = 0, plainB = 0;
        int count = 0;
        for (int y = 0; y < pixels.Height; y += stepY)
        {
            for (int x = 0; x < pixels.Width; x += stepX)
            {
                int i = (y * pixels.Width + x) * 4;
                double blue = pixels.Bgra[i], green = pixels.Bgra[i + 1], red = pixels.Bgra[i + 2], opacity = pixels.Bgra[i + 3];
                b += blue * opacity;
                g += green * opacity;
                r += red * opacity;
                weight += opacity;
                plainB += blue;
                plainG += green;
                plainR += red;
                count++;
            }
        }
        if (weight > 0)
            return (r / weight / 255, g / weight / 255, b / weight / 255);
        return count > 0 ? (plainR / count / 255, plainG / count / 255, plainB / count / 255) : (0, 0, 0);
    }

    // ====================
    // Internal Helpers
    // ====================

    // Any failure becomes an InvalidDataException naming the file
    internal static T Guard<T>(string path, Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            // Decoder messages such as "No imaging component suitable..." never say which file failed
            throw new InvalidDataException($"Can't read {Path.GetFileName(path)}: {ex.Message}", ex);
        }
    }

    static void Guard(string path, Action read) => Guard(path, () =>
    {
        read();
        return true;
    });

    static void NarrowRow(Pixels src, int y, (int Start, float[] Weights)[] columns, SampleSpace space, float[] output)
    {
        output.AsSpan().Clear();
        for (int x = 0; x < columns.Length; x++)
        {
            var (start, weights) = columns[x];
            for (int k = 0; k < weights.Length; k++)
            {
                int i = (y * src.Width + start + k) * 4;
                for (int c = 0; c < 4; c++)
                    output[x * 4 + c] += ToWorking(src.Bgra[i + c], c, space) * weights[k];
            }
        }
    }

    static BitmapFrame FirstFrame(Stream stream) =>
        BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];

    static Pixels LoadWic(string path)
    {
        using var stream = OpenShared(path);
        return ToPixels(FirstFrame(stream));
    }

    static Pixels LoadWicScaled(string path, int width, int height)
    {
        using var stream = OpenShared(path);
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = stream;
        image.DecodePixelWidth = width;
        image.DecodePixelHeight = height;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        image.EndInit();
        return ToPixels(image);
    }

    static (int Width, int Height) ReadWicSize(string path)
    {
        using var stream = OpenShared(path);
        var frame = FirstFrame(stream);
        return (frame.PixelWidth, frame.PixelHeight);
    }

    static Pixels ToPixels(BitmapSource source)
    {
        var frame = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var bgra = new byte[frame.PixelWidth * frame.PixelHeight * 4];
        frame.CopyPixels(bgra, frame.PixelWidth * 4, 0);
        return new Pixels(frame.PixelWidth, frame.PixelHeight, bgra);
    }

    static (int Width, int Height) ReadStbSize(string path)
    {
        using var stream = OpenShared(path);
        var info = ImageInfo.FromStream(stream) ?? throw new InvalidDataException("Not a readable image");
        return (info.Width, info.Height);
    }

    static Pixels LoadStb(string path)
    {
        using var stream = OpenShared(path);
        var image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
        var data = image.Data;
        for (int i = 0; i < data.Length; i += 4)
            (data[i], data[i + 2]) = (data[i + 2], data[i]);
        return new Pixels(image.Width, image.Height, data);
    }

    static bool IsOpaque(Pixels pixels)
    {
        for (int i = 3; i < pixels.Bgra.Length; i += 4)
            if (pixels.Bgra[i] != 255)
                return false;
        return true;
    }

    static (int Start, float[] Weights)[] BoxWeights(int srcSize, int dstSize)
    {
        var result = new (int, float[])[dstSize];
        double scale = (double)srcSize / dstSize;
        for (int d = 0; d < dstSize; d++)
        {
            double a = d * scale, b = (d + 1) * scale;
            int start = (int)Math.Floor(a), end = Math.Min(srcSize, (int)Math.Ceiling(b));
            var weights = new float[end - start];
            for (int s = start; s < end; s++)
                weights[s - start] = (float)((Math.Min(b, s + 1) - Math.Max(a, s)) / scale);
            result[d] = (start, weights);
        }
        return result;
    }

    // Channel order is B, G, R, A; alpha is always plain data
    static float ToWorking(byte value, int channel, SampleSpace space) => channel == 3 ? value / 255f : space switch
    {
        SampleSpace.Srgb => srgbToLinear[value],
        SampleSpace.Normal => value / 127.5f - 1f,
        _ => value / 255f,
    };

    static void FromWorking(Span<float> v, SampleSpace space, Span<byte> output)
    {
        if (space == SampleSpace.Normal)
        {
            float length = MathF.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            for (int c = 0; c < 3; c++)
                output[c] = ToByte(length > 1e-6f ? (v[c] / length + 1f) * 0.5f : 0.5f);
        }
        else
        {
            for (int c = 0; c < 3; c++)
                output[c] = ToByte(space == SampleSpace.Srgb ? (float)LinearToSrgb(v[c]) : v[c]);
        }
        output[3] = ToByte(v[3]);
    }

    static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

    static double SrgbToLinear(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    static double LinearToSrgb(double c) => c <= 0.0031308 ? c * 12.92 : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
}
