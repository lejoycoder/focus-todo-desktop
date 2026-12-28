using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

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
    private const int MaxPendingPlays = 8;
    private static readonly TimeSpan DefaultDisposeTimeout = TimeSpan.FromMilliseconds(200);

    private readonly ISliceSoundBackend backend;
    private readonly bool ownsBackend;
    private readonly TimeSpan disposeTimeout;
    private readonly ReadOnlyMemory<byte> wavBuffer;
    private readonly object signalLock = new();
    private readonly Thread? workerThread;
    private int pendingPlays;
    private bool isPlaying;
    private bool stopping;
    private bool exited;
    private int disposed;

    public SliceSoundController(ISliceSoundBackend backend, bool ownsBackend = true, TimeSpan? disposeTimeout = null)
    {
        this.backend = backend ?? throw new ArgumentNullException(nameof(backend));
        this.ownsBackend = ownsBackend;
        this.disposeTimeout = disposeTimeout is { } t && t >= TimeSpan.Zero ? t : DefaultDisposeTimeout;
        wavBuffer = ReferenceEquals(backend, NullSliceSoundBackend.Instance)
            ? ReadOnlyMemory<byte>.Empty
            : SliceSoundSynthesizer.CreateDefaultWav();

        if (!ReferenceEquals(backend, NullSliceSoundBackend.Instance))
        {
            workerThread = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "FocusTodo.SliceSound"
            };
            workerThread.Start();
        }
        else
        {
            exited = true;
        }
    }

    public void PlayIfEnabled(bool soundEnabled)
    {
        if (!soundEnabled || Volatile.Read(ref disposed) != 0 || workerThread == null) return;
        lock (signalLock)
        {
            if (stopping) return;
            if (pendingPlays < MaxPendingPlays)
                pendingPlays++;
            Monitor.Pulse(signalLock);
        }
    }

    public bool WaitUntilIdle(TimeSpan timeout)
    {
        if (workerThread == null) return true;
        long deadline = Environment.TickCount64 + (long)Math.Max(0, timeout.TotalMilliseconds);
        lock (signalLock)
        {
            while (!exited && (pendingPlays > 0 || isPlaying))
            {
                long remaining = deadline - Environment.TickCount64;
                if (remaining <= 0) return false;
                Monitor.Wait(signalLock, (int)Math.Min(remaining, int.MaxValue));
            }
            return true;
        }
    }

    private void WorkerLoop()
    {
        try
        {
            while (true)
            {
                lock (signalLock)
                {
                    if (isPlaying)
                    {
                        isPlaying = false;
                        Monitor.PulseAll(signalLock);
                    }

                    while (pendingPlays == 0 && !stopping)
                        Monitor.Wait(signalLock);

                    if (stopping)
                        break;

                    pendingPlays--;
                    isPlaying = true;
                }

                try { backend.TryPlay(wavBuffer); }
                catch { /* Silent safe degradation on audio driver errors. */ }
            }
        }
        catch { /* Never crash background audio consumer. */ }
        finally
        {
            if (ownsBackend)
            {
                try { backend.Dispose(); }
                catch { /* Ignore audio cleanup errors on exit. */ }
            }

            lock (signalLock)
            {
                isPlaying = false;
                exited = true;
                Monitor.PulseAll(signalLock);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        if (workerThread == null) return;

        lock (signalLock)
        {
            stopping = true;
            pendingPlays = 0;
            Monitor.PulseAll(signalLock);
        }

        if (!ReferenceEquals(Thread.CurrentThread, workerThread))
        {
            try { workerThread.Join(disposeTimeout); }
            catch { /* Best-effort bounded wait on shutdown; worker owns native cleanup. */ }
        }
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct WaveFormatEx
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
public struct WaveHdr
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

public interface IWaveOutApi
{
    uint GetNumDevs();
    uint Open(out nint handle, uint deviceId, ref WaveFormatEx format, nint callback, nint instance, uint flags);
    uint PrepareHeader(nint handle, nint headerPtr, uint headerSize);
    uint UnprepareHeader(nint handle, nint headerPtr, uint headerSize);
    uint Write(nint handle, nint headerPtr, uint headerSize);
    uint Reset(nint handle);
    uint Close(nint handle);
}

public sealed class WindowsWaveOutSoundBackend : ISliceSoundBackend
{
    public const uint MmSysErrNoError = 0u;
    public const uint WaveErrStillPlaying = 33u;
    public const uint WhdrDone = 0x00000001u;
    private const uint WaveMapper = 0xFFFFFFFFu;
    private const int SlotCount = 4;

    private sealed class NativeWinMmWaveOutApi(Func<uint>? deviceCountOverride = null) : IWaveOutApi
    {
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

        public uint GetNumDevs()
        {
            if (deviceCountOverride != null) return deviceCountOverride();
            if (!OperatingSystem.IsWindows()) return 0;
            try { return waveOutGetNumDevs(); }
            catch { return 0; }
        }

        public uint Open(out nint handle, uint deviceId, ref WaveFormatEx format, nint callback, nint instance, uint flags) =>
            waveOutOpen(out handle, deviceId, ref format, callback, instance, flags);

        public uint PrepareHeader(nint handle, nint headerPtr, uint headerSize) =>
            waveOutPrepareHeader(handle, headerPtr, headerSize);

        public uint UnprepareHeader(nint handle, nint headerPtr, uint headerSize) =>
            waveOutUnprepareHeader(handle, headerPtr, headerSize);

        public uint Write(nint handle, nint headerPtr, uint headerSize) =>
            waveOutWrite(handle, headerPtr, headerSize);

        public uint Reset(nint handle) => waveOutReset(handle);

        public uint Close(nint handle) => waveOutClose(handle);
    }

    private sealed class WaveSlot
    {
        public nint Handle;
        public nint HeaderPtr;
        public GCHandle BufferHandle;
        public bool HasBuffer;
        public bool Prepared;
        public bool PendingClose;
        public long LastUsedSeq;
        public WaveFormatEx Format;
    }

    private readonly object gate = new();
    private readonly IWaveOutApi api;
    private readonly WaveSlot[] slots = Enumerable.Range(0, SlotCount).Select(_ => new WaveSlot()).ToArray();
    private long useSeq;
    private bool disposed;

    public WindowsWaveOutSoundBackend(Func<uint>? deviceCountProvider = null)
        : this(new NativeWinMmWaveOutApi(deviceCountProvider))
    {
    }

    public WindowsWaveOutSoundBackend(IWaveOutApi api)
    {
        this.api = api ?? throw new ArgumentNullException(nameof(api));
    }

    public int OpenHandleCount
    {
        get { lock (gate) return slots.Count(s => s.Handle != 0); }
    }

    public int PreparedHeaderCount
    {
        get { lock (gate) return slots.Count(s => s.Prepared); }
    }

    public int AllocatedHeaderCount
    {
        get { lock (gate) return slots.Count(s => s.HeaderPtr != 0); }
    }

    public int PinnedBufferCount
    {
        get { lock (gate) return slots.Count(s => s.HasBuffer); }
    }

    public bool TryPlay(ReadOnlyMemory<byte> wavBuffer)
    {
        if (!TryParsePcmWav(wavBuffer.Span, out var format, out var pcmOffset, out var pcmLength))
            return false;

        lock (gate)
        {
            if (disposed) return false;
            try
            {
                if (api.GetNumDevs() == 0) return false;
                if (!TryAcquireReclaimedSlotLocked(format, out var slot))
                    return false;
                return PlayOnSlotLocked(slot!, format, wavBuffer.Span.Slice(pcmOffset, pcmLength));
            }
            catch
            {
                return false;
            }
        }
    }

    private static bool FormatDiffers(WaveFormatEx a, WaveFormatEx b) =>
        a.SamplesPerSec != b.SamplesPerSec ||
        a.Channels != b.Channels ||
        a.BitsPerSample != b.BitsPerSample;

    private static bool IsSlotDone(WaveSlot slot)
    {
        if (slot.HeaderPtr == 0 || !slot.Prepared) return true;
        var hdr = Marshal.PtrToStructure<WaveHdr>(slot.HeaderPtr);
        return (hdr.Flags & WhdrDone) != 0;
    }

    private bool TryAcquireReclaimedSlotLocked(WaveFormatEx format, out WaveSlot? acquired)
    {
        // 1. Prefer a completely unused slot.
        foreach (var slot in slots)
        {
            if (slot.Handle == 0 && !slot.Prepared && !slot.HasBuffer && !slot.PendingClose)
            {
                acquired = slot;
                return true;
            }
        }

        // 2. Next prefer open slots whose previous playback already completed (oldest first).
        foreach (var slot in slots
                     .Where(s => s.Handle != 0 && !s.PendingClose && IsSlotDone(s))
                     .OrderBy(s => s.LastUsedSeq))
        {
            if (TryReclaimSlotLocked(slot, closeHandle: FormatDiffers(slot.Format, format), allowReset: true))
            {
                acquired = slot;
                return true;
            }
        }

        // 3. All slots busy or pending close: try reclaiming oldest-first, skipping any slot the driver refuses to return.
        foreach (var slot in slots
                     .Where(s => s.Handle != 0 && (s.PendingClose || !IsSlotDone(s)))
                     .OrderBy(s => s.LastUsedSeq))
        {
            if (TryReclaimSlotLocked(slot, closeHandle: FormatDiffers(slot.Format, format), allowReset: true))
            {
                acquired = slot;
                return true;
            }
        }

        acquired = null;
        return false;
    }

    // Single ownership-reclaim boundary: only unpin/free memory and reset slot state after WinMM returns MMSYSERR_NOERROR.
    private bool TryReclaimSlotLocked(WaveSlot slot, bool closeHandle, bool allowReset)
    {
        uint headerSize = (uint)Marshal.SizeOf<WaveHdr>();
        bool shouldClose = closeHandle || slot.PendingClose;

        if (slot.Handle != 0)
        {
            if (slot.Prepared)
            {
                if (slot.HeaderPtr == 0)
                    return false;

                if (allowReset && !IsSlotDone(slot))
                {
                    if (api.Reset(slot.Handle) != MmSysErrNoError)
                        return false;
                }

                if (api.UnprepareHeader(slot.Handle, slot.HeaderPtr, headerSize) != MmSysErrNoError)
                    return false;

                slot.Prepared = false;
            }
            else if (slot.PendingClose && allowReset)
            {
                if (api.Reset(slot.Handle) != MmSysErrNoError)
                    return false;
            }

            if (shouldClose)
            {
                if (api.Close(slot.Handle) != MmSysErrNoError)
                {
                    slot.PendingClose = true;
                    return false;
                }

                slot.Handle = 0;
                slot.PendingClose = false;
                slot.Format = default;
            }
        }

        if (slot.HasBuffer)
        {
            slot.BufferHandle.Free();
            slot.HasBuffer = false;
        }

        if (shouldClose && slot.HeaderPtr != 0)
        {
            Marshal.FreeHGlobal(slot.HeaderPtr);
            slot.HeaderPtr = 0;
        }

        return true;
    }

    private bool PlayOnSlotLocked(WaveSlot slot, WaveFormatEx format, ReadOnlySpan<byte> pcm)
    {
        uint headerSize = (uint)Marshal.SizeOf<WaveHdr>();

        if (slot.Handle == 0)
        {
            var fmt = format;
            if (api.Open(out var handle, WaveMapper, ref fmt, 0, 0, 0) != MmSysErrNoError || handle == 0)
                return false;
            slot.Handle = handle;
            slot.Format = format;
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

        if (api.PrepareHeader(slot.Handle, slot.HeaderPtr, headerSize) != MmSysErrNoError)
        {
            slot.BufferHandle.Free();
            slot.HasBuffer = false;
            return false;
        }
        slot.Prepared = true;

        if (api.Write(slot.Handle, slot.HeaderPtr, headerSize) != MmSysErrNoError)
        {
            if (!TryReclaimSlotLocked(slot, closeHandle: false, allowReset: false))
                slot.LastUsedSeq = ++useSeq;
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
            foreach (var slot in slots)
            {
                try
                {
                    TryReclaimSlotLocked(slot, closeHandle: true, allowReset: true);
                }
                catch
                {
                    // Retain driver-owned resources if native cleanup throws.
                }
            }
        }
    }
}
