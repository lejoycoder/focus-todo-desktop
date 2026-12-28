using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;

namespace FocusTodo.Desktop.Platform;

public interface ISliceSoundBackend : IDisposable
{
    bool TryPlay(ReadOnlyMemory<byte> wavBuffer);
}

public sealed class NullSliceSoundBackend : ISliceSoundBackend
{
    public static readonly NullSliceSoundBackend Instance = new();
    public bool TryPlay(ReadOnlyMemory<byte> wavBuffer) => false;
    public void Dispose() { }
}

public static class SliceSoundSynthesizer
{
    public const int SampleRate = 44100;
    public const int Channels = 1;
    public const int BitsPerSample = 16;
    private const double DurationSeconds = 0.175;
    private const double TargetPeak = 0.42;

    private static readonly Lazy<byte[]> CachedDefaultWav = new(SynthesizeDefaultWav);

    public static byte[] CreateDefaultWav() => [.. CachedDefaultWav.Value];

    private static byte[] SynthesizeDefaultWav()
    {
        int sampleCount = (int)Math.Round(SampleRate * DurationSeconds);
        var mix = new double[sampleCount];

        // Deterministic xorshift32 PRNG for silky high-frequency blade air noise
        uint rng = 0x6D2B79F5u;
        double NextNoise()
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return (rng / (double)uint.MaxValue) * 2.0 - 1.0;
        }

        // Biquad bandpass filter state (swept air blade whoosh)
        double x1 = 0, x2 = 0, y1 = 0, y2 = 0;
        const double q = 2.6;
        double maxAbs = 1e-9;

        for (int i = 0; i < sampleCount; i++)
        {
            double t = i / (double)SampleRate;
            double noise = NextNoise();

            // Swept bandpass center frequency: 5400 Hz -> 1650 Hz
            double fc = 1650.0 + 3750.0 * Math.Exp(-t / 0.042);
            double w0 = 2.0 * Math.PI * fc / SampleRate;
            double sinW0 = Math.Sin(w0);
            double cosW0 = Math.Cos(w0);
            double alpha = sinW0 / (2.0 * q);
            double a0 = 1.0 + alpha;
            double b0 = alpha / a0;
            double b2 = -alpha / a0;
            double a1 = (-2.0 * cosW0) / a0;
            double a2 = (1.0 - alpha) / a0;

            double filtered = b0 * noise + b2 * x2 - a1 * y1 - a2 * y2;
            x2 = x1;
            x1 = noise;
            y2 = y1;
            y1 = filtered;

            double airAttack = t < 0.005 ? Math.Sin((t / 0.005) * (Math.PI * 0.5)) : 1.0;
            double airEnv = airAttack * Math.Exp(-t / 0.040);
            double air = filtered * airEnv;

            // Subtle crisp steel harmonic transient starting right as the blade bites (11ms)
            double steel = 0;
            double dtSteel = t - 0.011;
            if (dtSteel > 0)
            {
                double attack = Math.Min(1.0, dtSteel / 0.0025);
                steel = attack * (
                    0.55 * Math.Sin(2.0 * Math.PI * 2780.0 * dtSteel) * Math.Exp(-dtSteel / 0.042) +
                    0.30 * Math.Sin(2.0 * Math.PI * 4420.0 * dtSteel) * Math.Exp(-dtSteel / 0.026) +
                    0.15 * Math.Sin(2.0 * Math.PI * 6650.0 * dtSteel) * Math.Exp(-dtSteel / 0.016));
            }

            // Micro tactile snap right at the cut point (10ms)
            double bite = 0;
            double dtBite = t - 0.010;
            if (dtBite > 0)
            {
                bite = Math.Sin(2.0 * Math.PI * 3400.0 * dtBite) * Math.Exp(-dtBite / 0.0055);
            }

            double sample = air * 0.76 + steel * 0.20 + bite * 0.14;
            mix[i] = sample;
            double abs = Math.Abs(sample);
            if (abs > maxAbs) maxAbs = abs;
        }

        // Smooth edge fades (3ms fade-in, 16ms cosine fade-out) to guarantee pop-free boundaries
        int fadeInSamples = Math.Max(1, (int)(SampleRate * 0.003));
        int fadeOutSamples = Math.Max(1, (int)(SampleRate * 0.016));
        double gain = (TargetPeak * short.MaxValue) / maxAbs;

        int dataBytes = sampleCount * (BitsPerSample / 8) * Channels;
        var wav = new byte[44 + dataBytes];

        Encoding.ASCII.GetBytes("RIFF", wav.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), 36 + dataBytes);
        Encoding.ASCII.GetBytes("WAVE", wav.AsSpan(8, 4));
        Encoding.ASCII.GetBytes("fmt ", wav.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20, 2), 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22, 2), Channels);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), SampleRate * Channels * (BitsPerSample / 8));
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32, 2), (short)(Channels * (BitsPerSample / 8)));
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34, 2), BitsPerSample);
        Encoding.ASCII.GetBytes("data", wav.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), dataBytes);

        for (int i = 0; i < sampleCount; i++)
        {
            double env = 1.0;
            if (i < fadeInSamples)
                env *= 0.5 * (1.0 - Math.Cos(Math.PI * i / fadeInSamples));
            int fromEnd = sampleCount - 1 - i;
            if (fromEnd < fadeOutSamples)
                env *= 0.5 * (1.0 - Math.Cos(Math.PI * fromEnd / fadeOutSamples));

            double scaled = Math.Clamp(mix[i] * gain * env, short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(44 + i * 2, 2), (short)Math.Round(scaled));
        }

        return wav;
    }
}

public sealed class SliceSoundController : IDisposable
{
    public static readonly SliceSoundController Silent = new(NullSliceSoundBackend.Instance, ownsBackend: false);

    private readonly ISliceSoundBackend backend;
    private readonly bool ownsBackend;
    private readonly ReadOnlyMemory<byte> wavBuffer;
    private readonly Channel<bool>? queue;
    private readonly Task? worker;
    private int disposed;

    public SliceSoundController(ISliceSoundBackend backend, bool ownsBackend = true)
    {
        this.backend = backend;
        this.ownsBackend = ownsBackend;
        wavBuffer = ReferenceEquals(backend, NullSliceSoundBackend.Instance)
            ? ReadOnlyMemory<byte>.Empty
            : SliceSoundSynthesizer.CreateDefaultWav();

        if (!ReferenceEquals(backend, NullSliceSoundBackend.Instance))
        {
            queue = Channel.CreateBounded<bool>(new BoundedChannelOptions(8)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropOldest
            });
            worker = Task.Run(DrainAsync);
        }
    }

    public void PlayIfEnabled(bool soundEnabled)
    {
        if (!soundEnabled || Volatile.Read(ref disposed) != 0 || queue == null) return;
        queue.Writer.TryWrite(true);
    }

    private async Task DrainAsync()
    {
        try
        {
            await foreach (var _ in queue!.Reader.ReadAllAsync())
            {
                if (Volatile.Read(ref disposed) != 0) break;
                try { backend.TryPlay(wavBuffer); }
                catch { /* Silent safe degradation on audio driver errors. */ }
            }
        }
        catch { /* Never crash background audio consumer. */ }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        queue?.Writer.TryComplete();
        try { worker?.Wait(TimeSpan.FromMilliseconds(250)); }
        catch { /* Best-effort drain on shutdown. */ }
        if (ownsBackend)
        {
            try { backend.Dispose(); }
            catch { /* Ignore audio cleanup errors on exit. */ }
        }
    }
}

public sealed class WindowsWaveOutSoundBackend : ISliceSoundBackend
{
    private const uint WaveMapper = 0xFFFFFFFFu;
    private const uint WhdrDone = 0x00000001u;
    private const int SlotCount = 4;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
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

    [DllImport("winmm.dll")]
    private static extern uint waveOutGetNumDevs();

    [DllImport("winmm.dll")]
    private static extern uint waveOutOpen(
        out nint phwo,
        uint uDeviceID,
        ref WaveFormatEx pwfx,
        nint dwCallback,
        nint dwInstance,
        uint fdwOpen);

    [DllImport("winmm.dll")]
    private static extern uint waveOutPrepareHeader(nint hwo, nint pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern uint waveOutUnprepareHeader(nint hwo, nint pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern uint waveOutWrite(nint hwo, nint pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern uint waveOutReset(nint hwo);

    [DllImport("winmm.dll")]
    private static extern uint waveOutClose(nint hwo);

    private sealed class WaveSlot
    {
        public nint Handle;
        public nint HeaderPtr;
        public GCHandle BufferHandle;
        public bool HasBuffer;
        public bool Prepared;
        public long LastUsedSeq;
        public WaveFormatEx Format;
    }

    private readonly object gate = new();
    private readonly Func<uint> deviceCountProvider;
    private readonly WaveSlot[] slots = Enumerable.Range(0, SlotCount).Select(_ => new WaveSlot()).ToArray();
    private long useSeq;
    private bool disposed;

    public WindowsWaveOutSoundBackend(Func<uint>? deviceCountProvider = null)
    {
        this.deviceCountProvider = deviceCountProvider ?? SafeGetDeviceCount;
    }

    private static uint SafeGetDeviceCount()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        try { return waveOutGetNumDevs(); }
        catch { return 0; }
    }

    public bool TryPlay(ReadOnlyMemory<byte> wavBuffer)
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (!TryParsePcmWav(wavBuffer.Span, out var format, out var pcmOffset, out var pcmLength))
            return false;

        lock (gate)
        {
            if (disposed) return false;
            try
            {
                if (deviceCountProvider() == 0) return false;
                var slot = AcquireSlotLocked();
                return PlayOnSlotLocked(slot, format, wavBuffer.Span.Slice(pcmOffset, pcmLength));
            }
            catch
            {
                return false;
            }
        }
    }

    private WaveSlot AcquireSlotLocked()
    {
        // Prefer an unused slot or one whose previous buffer finished playing (enables combo overlap).
        foreach (var slot in slots)
        {
            if (slot.Handle == 0) return slot;
            if (IsSlotDone(slot)) return slot;
        }
        // All slots busy: recycle the oldest slot cleanly.
        WaveSlot oldest = slots[0];
        for (int i = 1; i < slots.Length; i++)
        {
            if (slots[i].LastUsedSeq < oldest.LastUsedSeq)
                oldest = slots[i];
        }
        return oldest;
    }

    private static bool IsSlotDone(WaveSlot slot)
    {
        if (slot.HeaderPtr == 0 || !slot.Prepared) return true;
        var hdr = Marshal.PtrToStructure<WaveHdr>(slot.HeaderPtr);
        return (hdr.Flags & WhdrDone) != 0;
    }

    private bool PlayOnSlotLocked(WaveSlot slot, WaveFormatEx format, ReadOnlySpan<byte> pcm)
    {
        uint headerSize = (uint)Marshal.SizeOf<WaveHdr>();

        // Stop any active playback on this slot before replacing/re-preparing its buffer.
        if (slot.Handle != 0)
        {
            if (!IsSlotDone(slot))
                waveOutReset(slot.Handle);
            if (slot.Prepared && slot.HeaderPtr != 0)
            {
                waveOutUnprepareHeader(slot.Handle, slot.HeaderPtr, headerSize);
                slot.Prepared = false;
            }
            if (slot.Format.SamplesPerSec != format.SamplesPerSec ||
                slot.Format.Channels != format.Channels ||
                slot.Format.BitsPerSample != format.BitsPerSample)
            {
                waveOutClose(slot.Handle);
                slot.Handle = 0;
            }
        }

        if (slot.Handle == 0)
        {
            var fmt = format;
            if (waveOutOpen(out var handle, WaveMapper, ref fmt, 0, 0, 0) != 0 || handle == 0)
                return false;
            slot.Handle = handle;
            slot.Format = format;
        }

        if (slot.HasBuffer)
        {
            slot.BufferHandle.Free();
            slot.HasBuffer = false;
        }

        var pinnedBytes = pcm.ToArray();
        slot.BufferHandle = GCHandle.Alloc(pinnedBytes, GCHandleType.Pinned);
        slot.HasBuffer = true;

        if (slot.HeaderPtr == 0)
            slot.HeaderPtr = Marshal.AllocHGlobal((int)headerSize);

        var hdr = new WaveHdr
        {
            Data = slot.BufferHandle.AddrOfPinnedObject(),
            BufferLength = (uint)pinnedBytes.Length,
            Flags = 0
        };
        Marshal.StructureToPtr(hdr, slot.HeaderPtr, fDeleteOld: false);

        if (waveOutPrepareHeader(slot.Handle, slot.HeaderPtr, headerSize) != 0)
        {
            slot.BufferHandle.Free();
            slot.HasBuffer = false;
            return false;
        }
        slot.Prepared = true;

        if (waveOutWrite(slot.Handle, slot.HeaderPtr, headerSize) != 0)
        {
            waveOutUnprepareHeader(slot.Handle, slot.HeaderPtr, headerSize);
            slot.Prepared = false;
            slot.BufferHandle.Free();
            slot.HasBuffer = false;
            return false;
        }

        slot.LastUsedSeq = ++useSeq;
        return true;
    }

    private static bool TryParsePcmWav(
        ReadOnlySpan<byte> wav,
        out WaveFormatEx format,
        out int pcmOffset,
        out int pcmLength)
    {
        format = default;
        pcmOffset = 0;
        pcmLength = 0;
        if (wav.Length < 44) return false;
        if (!wav[..4].SequenceEqual("RIFF"u8) || !wav.Slice(8, 4).SequenceEqual("WAVE"u8))
            return false;
        if (!wav.Slice(12, 4).SequenceEqual("fmt "u8) || !wav.Slice(36, 4).SequenceEqual("data"u8))
            return false;

        ushort audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(20, 2));
        ushort channels = BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(22, 2));
        uint sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(wav.Slice(24, 4));
        uint avgBytes = BinaryPrimitives.ReadUInt32LittleEndian(wav.Slice(28, 4));
        ushort blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(32, 2));
        ushort bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(34, 2));
        int dataSize = BinaryPrimitives.ReadInt32LittleEndian(wav.Slice(40, 4));

        if (audioFormat != 1 || channels == 0 || sampleRate == 0 || bitsPerSample is not (8 or 16))
            return false;
        if (dataSize <= 0 || 44 + dataSize > wav.Length)
            return false;

        format = new WaveFormatEx
        {
            FormatTag = audioFormat,
            Channels = channels,
            SamplesPerSec = sampleRate,
            AvgBytesPerSec = avgBytes,
            BlockAlign = blockAlign,
            BitsPerSample = bitsPerSample,
            ExtraSize = 0
        };
        pcmOffset = 44;
        pcmLength = dataSize;
        return true;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            uint headerSize = (uint)Marshal.SizeOf<WaveHdr>();
            foreach (var slot in slots)
            {
                try
                {
                    if (slot.Handle != 0)
                    {
                        waveOutReset(slot.Handle);
                        if (slot.Prepared && slot.HeaderPtr != 0)
                        {
                            waveOutUnprepareHeader(slot.Handle, slot.HeaderPtr, headerSize);
                            slot.Prepared = false;
                        }
                        waveOutClose(slot.Handle);
                        slot.Handle = 0;
                    }
                }
                catch { /* Ignore driver cleanup errors. */ }

                if (slot.HeaderPtr != 0)
                {
                    Marshal.FreeHGlobal(slot.HeaderPtr);
                    slot.HeaderPtr = 0;
                }
                if (slot.HasBuffer)
                {
                    slot.BufferHandle.Free();
                    slot.HasBuffer = false;
                }
            }
        }
    }
}
