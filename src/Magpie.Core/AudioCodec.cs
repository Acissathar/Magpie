using NLayer;
using NVorbis;
using OggVorbisEncoder;

namespace Magpie.Core;

/// <summary>Interleaved sound samples between -1 and 1.</summary>
public sealed record Samples(float[] Data, int SampleRate, int Channels)
{
    public int Frames => Data.Length / Channels;
}

/// <summary>A sound file opened for reading in chunks, so a long sound never sits in memory whole. The file stays open with sharing that lets it be renamed or deleted meanwhile.</summary>
public sealed class SoundReader : IDisposable
{
    // ====================
    // Properties
    // ====================
    public int SampleRate { get; }
    public int Channels { get; }

    /// <summary>How many frames a WAV's header says it holds; 0 for OGG and MP3, whose counts can mean reading the whole file and can't be trusted.</summary>
    internal long TotalFrames { get; }

    // ====================
    // Fields
    // ====================
    readonly Func<float[], int, int, int> read;
    readonly Action rewind;
    readonly Action close;

    // ====================
    // Constructor
    // ====================
    /// <summary>Wraps one format's decoder: read fills a buffer range and returns the samples written, rewind returns to the start, and close releases the decoder and the file.</summary>
    internal SoundReader(int sampleRate, int channels, long totalFrames, Func<float[], int, int, int> read, Action rewind, Action close)
    {
        if (channels <= 0)
            throw new InvalidDataException("No audio channels");
        SampleRate = sampleRate;
        Channels = channels;
        TotalFrames = totalFrames;
        this.read = read;
        this.rewind = rewind;
        this.close = close;
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>Fills the buffer from the offset with the next interleaved samples, whole frames only; returns how many samples it wrote, or 0 at the end.</summary>
    public int Read(float[] buffer, int offset) => read(buffer, offset, (buffer.Length - offset) / Channels * Channels);

    /// <summary>Goes back to the first frame, for looping.</summary>
    public void Rewind() => rewind();

    public void Dispose() => close();
}

/// <summary>Tells sound files from other files, measures their length and converts them: WAV headers are read directly, OGG through NVorbis and MP3 through NLayer; OGG is written with OggVorbisEncoder.</summary>
public static class AudioCodec
{
    // ====================
    // Data Structures
    // ====================
    /// <summary>The fields of a WAV file's fmt chunk that decoding needs.</summary>
    sealed record WavFormat(int Tag, int Channels, int SampleRate, int ByteRate, int BitsPerSample);

    // ====================
    // Constants
    // ====================
    public static readonly string[] Extensions = [".wav", ".ogg", ".mp3"];

    // The highest sample rate an export keeps; higher rates are halved until they fit
    const int MaxExportRate = 48000;

    const int PcmTag = 1;
    const int FloatTag = 3;
    const int ExtensibleTag = 0xFFFE;
    const float OggQuality = 0.6f;
    const int ChunkFrames = 4096;
    const int HalfBandTapCount = 63;
    // Cutoff in cycles per input sample, just under the output's Nyquist of 0.25
    const double HalfBandCutoff = 0.24;
    static readonly float[] halfBandTaps = BuildHalfBandTaps();

    // ====================
    // Public Methods
    // ====================
    public static bool IsSound(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>The sound's length in seconds; throws an InvalidDataException naming the file when it can't be read or isn't a supported sound.</summary>
    public static double Seconds(string path) => ByFormat(path, ProbeWav, ProbeOgg, ProbeMp3).Seconds;

    /// <summary>The whole sound as float samples; throws an InvalidDataException naming the file when it can't be read or isn't a supported sound or WAV encoding.</summary>
    public static Samples Decode(string path)
    {
        using var reader = Open(path);
        return ImageCodec.Guard(path, () => ReadAll(reader));
    }

    /// <summary>Opens the sound for reading in chunks; the caller disposes it. Throws like Decode.</summary>
    public static SoundReader Open(string path) => ByFormat(path, OpenWav, OpenOgg, OpenMp3);

    /// <summary>True when writing the file back in its own format would change it: its rate is above the export limit, or it is a WAV that isn't 16-bit PCM.</summary>
    public static bool NeedsConversion(string path) => ByFormat(path, ProbeWav, ProbeOgg, ProbeMp3).NeedsConversion;

    /// <summary>The samples with the rate halved, low-passed first, until it is no higher than the export limit; the same samples when it already is.</summary>
    public static Samples LimitRate(Samples samples)
    {
        while (samples.SampleRate > MaxExportRate)
            samples = Halve(samples);
        return samples;
    }

    /// <summary>Writes 16-bit PCM with triangular dither of one step either way, clipped to the 16-bit range.</summary>
    public static void WriteWav(Samples samples, string path) => SafeFile.Write(path, temp => EncodeWav(samples, temp), 1);

    /// <summary>Writes OGG Vorbis at a fixed quality, with the sound's exact length.</summary>
    public static void WriteOgg(Samples samples, string path) => SafeFile.Write(path, temp =>
    {
        // The encoder now and then throws on a sound it encodes fine on the next try
        try
        {
            EncodeOgg(samples, temp);
        }
        catch (DivideByZeroException)
        {
            EncodeOgg(samples, temp);
        }
    }, 1);

    // ====================
    // Internal Helpers
    // ====================
    static void EncodeWav(Samples samples, string path)
    {
        int dataBytes = samples.Data.Length * 2;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)PcmTag);
        writer.Write((short)samples.Channels);
        writer.Write(samples.SampleRate);
        writer.Write(samples.SampleRate * samples.Channels * 2);
        writer.Write((short)(samples.Channels * 2));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataBytes);
        foreach (var sample in samples.Data)
        {
            double dithered = sample * 32768.0 + Random.Shared.NextDouble() - Random.Shared.NextDouble();
            writer.Write((short)Math.Clamp(Math.Round(dithered), short.MinValue, short.MaxValue));
        }
    }

    static void EncodeOgg(Samples samples, string path)
    {
        var info = VorbisInfo.InitVariableBitRate(samples.Channels, samples.SampleRate, OggQuality);
        var stream = new OggStream(Random.Shared.Next());
        stream.PacketIn(HeaderPacketBuilder.BuildInfoPacket(info));
        stream.PacketIn(HeaderPacketBuilder.BuildCommentsPacket(new Comments()));
        stream.PacketIn(HeaderPacketBuilder.BuildBooksPacket(info));

        using var output = File.Create(path);
        // The headers get their own pages before any sound data
        FlushPages(stream, output, true);
        var state = ProcessingState.Create(info);
        var chunk = Enumerable.Range(0, samples.Channels).Select(_ => new float[ChunkFrames]).ToArray();
        // The encoder drops the first half of a long block, so the sound is preceded by silence of that length
        int lead = info.CodecSetup.BlockSizes[1] / 2;
        int totalFrames = lead + samples.Frames;
        for (int start = 0; start < totalFrames; start += ChunkFrames)
        {
            int count = Math.Min(ChunkFrames, totalFrames - start);
            for (int c = 0; c < samples.Channels; c++)
                for (int i = 0; i < count; i++)
                {
                    int frame = start + i - lead;
                    chunk[c][i] = frame >= 0 ? samples.Data[frame * samples.Channels + c] : 0;
                }
            state.WriteData(chunk, count, 0);
            DrainPackets(state, stream, output);
        }
        state.WriteEndOfStream();
        DrainPackets(state, stream, output);
        FlushPages(stream, output, true);
    }

    static T ByFormat<T>(string path, Func<string, T> wav, Func<string, T> ogg, Func<string, T> mp3) => ImageCodec.Guard(path, () => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".wav" => wav(path),
        ".ogg" => ogg(path),
        ".mp3" => mp3(path),
        var ext => throw new NotSupportedException($"{ext} isn't a sound format"),
    });

    // Each probe gives the length and whether writing the file back in its own format would change it (see NeedsConversion)
    static (double Seconds, bool NeedsConversion) ProbeWav(string path)
    {
        using var reader = new BinaryReader(ImageCodec.OpenShared(path));
        var (format, _, dataBytes) = ReadWavHeader(reader);
        return ((double)dataBytes / format.ByteRate, format.SampleRate > MaxExportRate || format.Tag != PcmTag || format.BitsPerSample != 16);
    }

    static (double Seconds, bool NeedsConversion) ProbeOgg(string path)
    {
        using var stream = ImageCodec.OpenShared(path);
        using var reader = new VorbisReader(stream, false);
        return (reader.TotalTime.TotalSeconds, reader.SampleRate > MaxExportRate);
    }

    static (double Seconds, bool NeedsConversion) ProbeMp3(string path)
    {
        using var stream = ImageCodec.OpenShared(path);
        using var file = new MpegFile(stream);
        return (file.Duration.TotalSeconds, file.SampleRate > MaxExportRate);
    }

    // Hands the shared stream to open; the stream is closed again when open throws
    static SoundReader WithStream(string path, Func<FileStream, SoundReader> open)
    {
        var stream = ImageCodec.OpenShared(path);
        try
        {
            return open(stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    static SoundReader OpenOgg(string path) => WithStream(path, stream =>
    {
        var reader = new VorbisReader(stream, false);
        // Seeking to the start drops the first block's fade-in, so a rewind opens a new reader
        void Rewind()
        {
            stream.Position = 0;
            var next = new VorbisReader(stream, false);
            reader.Dispose();
            reader = next;
        }
        void Close()
        {
            reader.Dispose();
            stream.Dispose();
        }
        return new SoundReader(reader.SampleRate, reader.Channels, 0, (buffer, offset, count) => reader.ReadSamples(buffer, offset, count), Rewind, Close);
    });

    static SoundReader OpenMp3(string path) => WithStream(path, stream =>
    {
        var file = new MpegFile(stream);
        void Close()
        {
            file.Dispose();
            stream.Dispose();
        }
        return new SoundReader(file.SampleRate, file.Channels, 0, file.ReadSamples, () => file.Position = 0, Close);
    });

    // Reads PCM 8/16/24/32-bit and IEEE float 32/64-bit sample data, plain or in an extensible header
    static SoundReader OpenWav(string path) => WithStream(path, stream =>
    {
        using var header = new BinaryReader(stream, System.Text.Encoding.UTF8, true);
        var (format, dataStart, dataBytes) = ReadWavHeader(header);
        int bits = format.BitsPerSample;
        bool supported = format.Tag == FloatTag ? bits is 32 or 64 : format.Tag == PcmTag && bits is 8 or 16 or 24 or 32;
        if (!supported || format.Channels == 0)
            throw new InvalidDataException($"Unsupported WAV encoding ({bits}-bit, format {format.Tag})");

        int width = bits / 8;
        long remainingBytes = dataBytes;
        var raw = Array.Empty<byte>();
        stream.Position = dataStart;
        int Read(float[] buffer, int offset, int count)
        {
            int samples = (int)Math.Min(count, remainingBytes / width / format.Channels * format.Channels);
            if (raw.Length < samples * width)
                raw = new byte[samples * width];
            stream.ReadExactly(raw, 0, samples * width);
            remainingBytes -= samples * width;
            for (int i = 0; i < samples; i++)
            {
                int at = i * width;
                buffer[offset + i] = (format.Tag, bits) switch
                {
                    (FloatTag, 32) => BitConverter.ToSingle(raw, at),
                    (FloatTag, _) => (float)BitConverter.ToDouble(raw, at),
                    (_, 8) => (raw[at] - 128) / 128f,
                    (_, 16) => BitConverter.ToInt16(raw, at) / 32768f,
                    (_, 24) => ((raw[at] << 8 | raw[at + 1] << 16 | raw[at + 2] << 24) >> 8) / 8388608f,
                    _ => (float)(BitConverter.ToInt32(raw, at) / 2147483648.0),
                };
            }
            return samples;
        }
        void Rewind()
        {
            stream.Position = dataStart;
            remainingBytes = dataBytes;
        }
        return new SoundReader(format.SampleRate, format.Channels, dataBytes / width / format.Channels, Read, Rewind, stream.Dispose);
    });

    static Samples ReadAll(SoundReader reader)
    {
        var data = new float[Math.Clamp(reader.TotalFrames * reader.Channels, 0, Array.MaxLength)];
        var chunk = new float[ChunkFrames * reader.Channels];
        int length = 0, count;
        while ((count = reader.Read(chunk, 0)) > 0)
        {
            // OGG and MP3 give no frame count, so their array grows as they decode
            if (length + count > data.Length)
                Array.Resize(ref data, Math.Max(length + count, (int)Math.Min(data.Length * 2L, Array.MaxLength)));
            chunk.AsSpan(0, count).CopyTo(data.AsSpan(length));
            length += count;
        }
        length -= length % reader.Channels;
        if (length < data.Length)
            Array.Resize(ref data, length);
        return new Samples(data, reader.SampleRate, reader.Channels);
    }

    // Walks the RIFF chunks for the format and the sound data
    static (WavFormat Format, long DataStart, long DataBytes) ReadWavHeader(BinaryReader reader)
    {
        var stream = reader.BaseStream;
        if (stream.Length < 12 || new string(reader.ReadChars(4)) != "RIFF")
            throw new InvalidDataException("Not a RIFF file");
        reader.ReadUInt32();
        if (new string(reader.ReadChars(4)) != "WAVE")
            throw new InvalidDataException("Not a WAVE file");

        WavFormat? format = null;
        long dataStart = 0;
        long dataBytes = -1;
        while (stream.Position + 8 <= stream.Length && (format is null || dataBytes < 0))
        {
            var id = new string(reader.ReadChars(4));
            long size = reader.ReadUInt32();
            long next = stream.Position + size + (size & 1);
            if (id == "fmt ")
            {
                format = ReadFormat(reader, size);
            }
            else if (id == "data")
            {
                dataStart = stream.Position;
                dataBytes = Math.Min(size, stream.Length - stream.Position);
            }
            stream.Position = next;
        }
        if (format is null || dataBytes < 0)
            throw new InvalidDataException("Missing format or data");
        return (format, dataStart, dataBytes);
    }

    // Any encoding reads, since a length needs only the byte rate; an extensible header names the real encoding in its sub-format
    static WavFormat ReadFormat(BinaryReader reader, long size)
    {
        if (size < 16)
            throw new InvalidDataException("Format chunk too short");
        int tag = reader.ReadUInt16();
        int channels = reader.ReadUInt16();
        int sampleRate = reader.ReadInt32();
        int byteRate = reader.ReadInt32();
        reader.ReadUInt16();
        int bits = reader.ReadUInt16();
        if (byteRate <= 0)
            throw new InvalidDataException("Format chunk has no byte rate");
        if (tag == ExtensibleTag && size >= 40)
        {
            reader.ReadBytes(8);
            tag = reader.ReadUInt16();
        }
        return new WavFormat(tag, channels, sampleRate, byteRate, bits);
    }

    static float[] BuildHalfBandTaps()
    {
        var taps = new double[HalfBandTapCount];
        int middle = HalfBandTapCount / 2;
        for (int k = 0; k < taps.Length; k++)
        {
            double x = 2 * HalfBandCutoff * (k - middle);
            double sinc = x == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);
            double phase = 2 * Math.PI * k / (HalfBandTapCount - 1);
            double blackman = 0.42 - 0.5 * Math.Cos(phase) + 0.08 * Math.Cos(2 * phase);
            taps[k] = sinc * blackman;
        }
        double sum = taps.Sum();
        return taps.Select(t => (float)(t / sum)).ToArray();
    }

    // Low-passes below the new Nyquist, then keeps every second frame; frames past either end count as silence
    static Samples Halve(Samples samples)
    {
        int channels = samples.Channels;
        int frames = samples.Frames;
        int middle = halfBandTaps.Length / 2;
        var data = new float[(frames + 1) / 2 * channels];
        for (int o = 0; o < data.Length / channels; o++)
        {
            for (int c = 0; c < channels; c++)
            {
                double sum = 0;
                for (int k = 0; k < halfBandTaps.Length; k++)
                {
                    int frame = o * 2 + k - middle;
                    if ((uint)frame < (uint)frames)
                        sum += halfBandTaps[k] * samples.Data[frame * channels + c];
                }
                data[o * channels + c] = (float)sum;
            }
        }
        return samples with { Data = data, SampleRate = samples.SampleRate / 2 };
    }

    static void DrainPackets(ProcessingState state, OggStream stream, Stream output)
    {
        while (!stream.Finished && state.PacketOut(out var packet))
        {
            stream.PacketIn(packet);
            FlushPages(stream, output, false);
        }
    }

    static void FlushPages(OggStream stream, Stream output, bool force)
    {
        while (stream.PageOut(out var page, force))
        {
            output.Write(page.Header, 0, page.Header.Length);
            output.Write(page.Body, 0, page.Body.Length);
        }
    }
}
