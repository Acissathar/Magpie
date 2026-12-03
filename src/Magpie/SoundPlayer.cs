using System.Runtime.InteropServices;
using Magpie.Core;

namespace Magpie;

/// <summary>Plays one sound file at a time through the Windows wave output, decoding a little ahead on a background thread so a long sound never sits in memory whole. The Loop and Volume settings apply to what is playing.</summary>
sealed class SoundPlayer : IDisposable
{
    // ====================
    // Data Structures
    // ====================
    /// <summary>One play from open to release; the thread owns the reader and the device.</summary>
    sealed class Session(string path)
    {
        public readonly string Path = path;
        public readonly ManualResetEvent Stop = new(false);
        public Thread? Thread;
    }

    /// <summary>The WAVEFORMATEXTENSIBLE the sound device is opened with.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct WaveFormat
    {
        public ushort Tag;
        public ushort Channels;
        public uint SampleRate;
        public uint BytesPerSecond;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort ExtraSize;
        // The extensible part, read only when Tag says so: needed for more than two channels
        public ushort ValidBits;
        public uint ChannelMask;
        public Guid SubFormat;
    }

    /// <summary>The WAVEHDR that hands one buffer of samples to the device.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct WaveHeader
    {
        public nint Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public nint User;
        public uint Flags;
        public uint Loops;
        public nint Next;
        public nint Reserved;
    }

    // ====================
    // Constants
    // ====================
    const int BufferCount = 3;
    const int BufferMilliseconds = 100;
    const uint WaveMapper = 0xFFFFFFFF;
    const uint CallbackEvent = 0x00050000;
    const uint HeaderDone = 1;
    const ushort PcmTag = 1;
    const ushort ExtensibleTag = 0xFFFE;
    const ushort ExtensibleSize = 22;
    const int BytesPerSample = 2;
    static readonly Guid PcmSubFormat = new("00000001-0000-0010-8000-00aa00389b71");
    static readonly int HeaderSize = Marshal.SizeOf<WaveHeader>();

    // ====================
    // Events
    // ====================
    /// <summary>The sound played to its end; raised on the window's thread.</summary>
    public event Action? OnEnded;
    /// <summary>The sound could not be opened or played; raised on the window's thread.</summary>
    public event Action? OnFailed;

    // ====================
    // Fields
    // ====================
    readonly Control owner;
    // Read by the playback thread for every buffer, so Loop and Volume changes are heard a few buffers later
    readonly Settings settings;
    Session? current;

    // ====================
    // Constructor
    // ====================
    /// <param name="owner">The window whose thread receives the events.</param>
    /// <param name="settings">Where Loop and Volume are read from.</param>
    public SoundPlayer(Control owner, Settings settings)
    {
        this.owner = owner;
        this.settings = settings;
    }

    // ====================
    // Event Handlers
    // ====================
    // A report from a session that was stopped or replaced meanwhile is ignored
    void HandleFinished(Session session, bool isFailed)
    {
        if (session != current)
            return;
        Stop();
        (isFailed ? OnFailed : OnEnded)?.Invoke();
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>Starts the file, after stopping the one playing; opening it and decoding the first buffers happen in the background.</summary>
    public void Play(string path)
    {
        Stop();
        var session = new Session(path);
        session.Thread = new Thread(() => Run(session)) { IsBackground = true, Name = "Sound player" };
        current = session;
        session.Thread.Start();
    }

    /// <summary>Stops the sound and returns once the file is released; does nothing when nothing is playing.</summary>
    public void Stop()
    {
        if (current is not { } session)
            return;
        current = null;
        session.Stop.Set();
        session.Thread?.Join();
        session.Stop.Dispose();
    }

    public void Dispose() => Stop();

    // ====================
    // Playback Thread
    // ====================
    void Run(Session session)
    {
        bool isFailed = false;
        try
        {
            Stream(session);
        }
        // Whatever a codec or the driver throws means the sound can't be played
        catch (Exception)
        {
            isFailed = true;
        }
        if (!session.Stop.WaitOne(0))
            owner.BeginInvoke(() => HandleFinished(session, isFailed));
    }

    // Keeps the buffers filled until the sound ends or the stop signal is set, then lets go of the device, the file and the memory
    void Stream(Session session)
    {
        nint wave = 0;
        // Pinned, so the driver can keep their addresses until it lets go of them
        var headers = GC.AllocateArray<WaveHeader>(BufferCount, pinned: true);
        var blocks = new short[BufferCount][];
        bool[] isQueued = new bool[BufferCount];
        using var deviceEvent = new AutoResetEvent(false);
        SoundReader? reader = null;
        try
        {
            reader = AudioCodec.Open(session.Path);
            var format = FormatOf(reader);
            Check(waveOutOpen(out wave, WaveMapper, ref format, deviceEvent.SafeWaitHandle.DangerousGetHandle(), 0, CallbackEvent));
            var samples = new float[reader.SampleRate * BufferMilliseconds / 1000 * reader.Channels];
            for (int i = 0; i < BufferCount; i++)
                blocks[i] = GC.AllocateArray<short>(samples.Length, pinned: true);
            WaitHandle[] waits = [deviceEvent, session.Stop];
            bool isEnd = false;
            while (!session.Stop.WaitOne(0))
            {
                int active = 0;
                for (int i = 0; i < BufferCount; i++)
                {
                    if (isQueued[i] && (headers[i].Flags & HeaderDone) != 0)
                    {
                        Check(waveOutUnprepareHeader(wave, HeaderAt(headers, i), HeaderSize));
                        isQueued[i] = false;
                    }
                    // Loop turned on after the last samples were read still starts the sound again
                    if (!isQueued[i] && (!isEnd || settings.LoopSounds))
                    {
                        int count = ReadNext(reader, samples, session.Stop);
                        isEnd = count == 0;
                        if (!isEnd)
                        {
                            // Marked first, so a header the driver refused is still unprepared
                            isQueued[i] = true;
                            Queue(wave, headers, i, blocks[i], samples, count);
                        }
                    }
                    if (isQueued[i])
                        active++;
                }
                if (isEnd && active == 0)
                    return;
                WaitHandle.WaitAny(waits);
            }
        }
        finally
        {
            if (wave != 0)
            {
                waveOutReset(wave);
                for (int i = 0; i < BufferCount; i++)
                    if (isQueued[i])
                        waveOutUnprepareHeader(wave, HeaderAt(headers, i), HeaderSize);
                waveOutClose(wave);
            }
            reader?.Dispose();
            GC.KeepAlive(blocks);
        }
    }

    // 16-bit samples at the sound's rate; more than two channels need the extensible format, which names the speakers in the usual file order
    static WaveFormat FormatOf(SoundReader reader)
    {
        bool isExtensible = reader.Channels > 2;
        return new WaveFormat
        {
            Tag = isExtensible ? ExtensibleTag : PcmTag,
            Channels = (ushort)reader.Channels,
            SampleRate = (uint)reader.SampleRate,
            BlockAlign = (ushort)(reader.Channels * BytesPerSample),
            BytesPerSecond = (uint)(reader.SampleRate * reader.Channels * BytesPerSample),
            BitsPerSample = BytesPerSample * 8,
            ExtraSize = isExtensible ? ExtensibleSize : (ushort)0,
            ValidBits = BytesPerSample * 8,
            ChannelMask = reader.Channels >= 32 ? uint.MaxValue : (1u << reader.Channels) - 1,
            SubFormat = PcmSubFormat,
        };
    }

    // Fills the buffer, starting the sound again at its end while Loop is on, so even a very short loop keeps the device fed; 0 at the end. A stop ends the filling, since rewinding some formats is slow
    int ReadNext(SoundReader reader, float[] samples, WaitHandle stop)
    {
        int count = 0;
        bool isRewound = false;
        while (count < samples.Length && !stop.WaitOne(0))
        {
            int read = reader.Read(samples, count);
            if (read > 0)
            {
                count += read;
                isRewound = false;
            }
            // A sound with nothing in it reads nothing even from its start
            else if (settings.LoopSounds && !isRewound)
            {
                reader.Rewind();
                isRewound = true;
            }
            else
                break;
        }
        return count;
    }

    // Scales the samples by the volume into the buffer's 16-bit block and hands it to the driver
    void Queue(nint wave, WaveHeader[] headers, int index, short[] block, float[] samples, int count)
    {
        float scale = settings.Volume / 100f * short.MaxValue;
        for (int i = 0; i < count; i++)
            block[i] = (short)Math.Clamp(samples[i] * scale, short.MinValue, short.MaxValue);
        headers[index] = new WaveHeader { Data = Marshal.UnsafeAddrOfPinnedArrayElement(block, 0), BufferLength = (uint)(count * BytesPerSample) };
        var header = HeaderAt(headers, index);
        Check(waveOutPrepareHeader(wave, header, HeaderSize));
        Check(waveOutWrite(wave, header, HeaderSize));
    }

    static nint HeaderAt(WaveHeader[] headers, int index) => Marshal.UnsafeAddrOfPinnedArrayElement(headers, index);

    // ====================
    // Internal Helpers
    // ====================
    static void Check(uint result)
    {
        if (result != 0)
            throw new InvalidOperationException($"The sound device failed ({result})");
    }

    [DllImport("winmm.dll")]
    static extern uint waveOutOpen(out nint wave, uint deviceId, ref WaveFormat format, nint callback, nint instance, uint flags);

    [DllImport("winmm.dll")]
    static extern uint waveOutPrepareHeader(nint wave, nint header, int size);

    [DllImport("winmm.dll")]
    static extern uint waveOutWrite(nint wave, nint header, int size);

    [DllImport("winmm.dll")]
    static extern uint waveOutUnprepareHeader(nint wave, nint header, int size);

    [DllImport("winmm.dll")]
    static extern uint waveOutReset(nint wave);

    [DllImport("winmm.dll")]
    static extern uint waveOutClose(nint wave);
}
