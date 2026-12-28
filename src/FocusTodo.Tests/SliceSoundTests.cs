using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using FocusTodo.Desktop.Platform;

namespace FocusTodo.Tests;

public class SliceSoundTests
{
    private sealed class FakeWaveOutApi : IWaveOutApi
    {
        private nint nextHandle = 100;
        public Func<uint> OnGetNumDevs { get; set; } = () => 1;
        public Func<nint, uint> OnPrepare { get; set; } = _ => WindowsWaveOutSoundBackend.MmSysErrNoError;
        public Func<nint, uint> OnUnprepare { get; set; } = _ => WindowsWaveOutSoundBackend.MmSysErrNoError;
        public Func<nint, uint> OnWrite { get; set; } = _ => WindowsWaveOutSoundBackend.MmSysErrNoError;
        public Func<nint, uint> OnReset { get; set; } = _ => WindowsWaveOutSoundBackend.MmSysErrNoError;
        public Func<nint, uint> OnClose { get; set; } = _ => WindowsWaveOutSoundBackend.MmSysErrNoError;

        public List<nint> OpenedHandles { get; } = [];
        public List<nint> PreparedHandles { get; } = [];
        public List<nint> UnpreparedHandles { get; } = [];
        public List<nint> WrittenHandles { get; } = [];
        public List<nint> ResetHandles { get; } = [];
        public List<nint> ClosedHandles { get; } = [];
        public Dictionary<nint, nint> LastHeaderByHandle { get; } = [];

        public void MarkDone(nint handle)
        {
            var ptr = LastHeaderByHandle[handle];
            var hdr = Marshal.PtrToStructure<WaveHdr>(ptr);
            hdr.Flags |= WindowsWaveOutSoundBackend.WhdrDone;
            Marshal.StructureToPtr(hdr, ptr, fDeleteOld: false);
        }

        public uint GetNumDevs() => OnGetNumDevs();

        public uint Open(out nint handle, uint deviceId, ref WaveFormatEx format, nint callback, nint instance, uint flags)
        {
            handle = ++nextHandle;
            OpenedHandles.Add(handle);
            return WindowsWaveOutSoundBackend.MmSysErrNoError;
        }

        public uint PrepareHeader(nint handle, nint headerPtr, uint headerSize)
        {
            PreparedHandles.Add(handle);
            LastHeaderByHandle[handle] = headerPtr;
            return OnPrepare(handle);
        }

        public uint UnprepareHeader(nint handle, nint headerPtr, uint headerSize)
        {
            UnpreparedHandles.Add(handle);
            return OnUnprepare(handle);
        }

        public uint Write(nint handle, nint headerPtr, uint headerSize)
        {
            WrittenHandles.Add(handle);
            LastHeaderByHandle[handle] = headerPtr;
            return OnWrite(handle);
        }

        public uint Reset(nint handle)
        {
            ResetHandles.Add(handle);
            return OnReset(handle);
        }

        public uint Close(nint handle)
        {
            ClosedHandles.Add(handle);
            return OnClose(handle);
        }
    }
    private sealed class RecordingBackend(Func<ReadOnlyMemory<byte>, bool>? onPlay = null) : ISliceSoundBackend
    {
        private int playCount;
        private int disposeCount;
        public int PlayCount => Volatile.Read(ref playCount);
        public int DisposeCount => Volatile.Read(ref disposeCount);

        public bool TryPlay(ReadOnlyMemory<byte> wavBuffer)
        {
            Interlocked.Increment(ref playCount);
            return onPlay?.Invoke(wavBuffer) ?? true;
        }

        public void Dispose() => Interlocked.Increment(ref disposeCount);
    }

    [Fact]
    public void SynthesizedWavHasValidPcmHeaderRestrainedAmplitudeAndSmoothEdges()
    {
        var wav = SliceSoundSynthesizer.CreateDefaultWav();
        var second = SliceSoundSynthesizer.CreateDefaultWav();
        Assert.Equal(wav, second);
        Assert.True(wav.Length > 44);

        // RIFF / WAVE / fmt / data header verification
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(wav.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(4, 4)));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal("fmt ", Encoding.ASCII.GetString(wav, 12, 4));
        Assert.Equal(16, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(16, 4)));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20, 2))); // PCM
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22, 2))); // Mono
        Assert.Equal(44100, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24, 4))); // 44.1 kHz
        Assert.Equal(88200, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(28, 4))); // Byte rate
        Assert.Equal(2, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(32, 2))); // Block align
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34, 2))); // 16-bit
        Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));

        int dataBytes = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40, 4));
        Assert.Equal(wav.Length - 44, dataBytes);
        Assert.Equal(0, dataBytes % 2);

        int sampleCount = dataBytes / 2;
        double durationMs = sampleCount * 1000.0 / 44100.0;
        Assert.InRange(durationMs, 140.0, 220.0);

        short peak = 0;
        short first = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(44, 2));
        short last = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(wav.Length - 2, 2));
        for (int i = 0; i < sampleCount; i++)
        {
            short sample = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(44 + i * 2, 2));
            short abs = sample == short.MinValue ? short.MaxValue : Math.Abs(sample);
            if (abs > peak) peak = abs;
        }

        // Non-silent, restrained (never harsh or clipped), and pop-free edges.
        double normalizedPeak = peak / (double)short.MaxValue;
        Assert.InRange(normalizedPeak, 0.18, 0.65);
        Assert.True(Math.Abs(first) < 300, $"Expected smooth fade-in edge, got {first}");
        Assert.True(Math.Abs(last) < 300, $"Expected smooth fade-out edge, got {last}");
    }

    [Fact]
    public void ControllerGatesSoundBySettingSupportsRapidComboAndDegradesSilently()
    {
        using var firstPlayEntered = new ManualResetEventSlim(false);
        using var releaseFirstPlay = new ManualResetEventSlim(false);
        int burstCalls = 0;
        var recording = new RecordingBackend(_ =>
        {
            int call = Interlocked.Increment(ref burstCalls);
            if (call == 2)
            {
                firstPlayEntered.Set();
                releaseFirstPlay.Wait(TimeSpan.FromSeconds(2));
            }
            return true;
        });

        using (var controller = new SliceSoundController(recording))
        {
            // Disabled sound must not enqueue anything (verified deterministically with zero sleep).
            controller.PlayIfEnabled(soundEnabled: false);
            Assert.True(controller.WaitUntilIdle(TimeSpan.FromSeconds(2)));
            Assert.Equal(0, recording.PlayCount);

            // Single enabled play reaches backend cleanly.
            controller.PlayIfEnabled(soundEnabled: true);
            Assert.True(controller.WaitUntilIdle(TimeSpan.FromSeconds(2)));
            Assert.Equal(1, recording.PlayCount);

            // Rapid combo burst: hold the worker on the first burst item while queuing 5 more rapid slashes.
            controller.PlayIfEnabled(soundEnabled: true);
            Assert.True(firstPlayEntered.Wait(TimeSpan.FromSeconds(2)));
            for (int i = 0; i < 5; i++)
                controller.PlayIfEnabled(soundEnabled: true);
            releaseFirstPlay.Set();

            Assert.True(controller.WaitUntilIdle(TimeSpan.FromSeconds(2)));
            Assert.Equal(7, recording.PlayCount);
        }
        Assert.Equal(1, recording.DisposeCount);

        // Faulting backend degrades silently without throwing or stalling subsequent plays.
        var faulting = new RecordingBackend(_ => throw new InvalidOperationException("audio driver gone"));
        using (var controller = new SliceSoundController(faulting))
        {
            var ex = Record.Exception(() =>
            {
                for (int i = 0; i < 4; i++)
                    controller.PlayIfEnabled(soundEnabled: true);
            });
            Assert.Null(ex);
            Assert.True(controller.WaitUntilIdle(TimeSpan.FromSeconds(2)));
            Assert.Equal(4, faulting.PlayCount);
        }
        Assert.Equal(1, faulting.DisposeCount);
    }

    [Fact]
    public void ControllerPlayDoesNotBlockCallerEvenWhenBackendStalls()
    {
        using var entered = new ManualResetEventSlim(false);
        using var gate = new ManualResetEventSlim(false);
        var blocking = new RecordingBackend(_ =>
        {
            entered.Set();
            gate.Wait(TimeSpan.FromSeconds(3));
            return true;
        });

        using var controller = new SliceSoundController(blocking);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        controller.PlayIfEnabled(soundEnabled: true);
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 200, $"PlayIfEnabled blocked caller for {sw.ElapsedMilliseconds}ms");
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
        gate.Set();
        Assert.True(controller.WaitUntilIdle(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, blocking.PlayCount);
    }

    [Fact]
    public void WindowsWaveOutBackendDegradesSafelyWithNoDevicesOrInvalidWav()
    {
        using var noDeviceBackend = new WindowsWaveOutSoundBackend(deviceCountProvider: () => 0);
        Assert.False(noDeviceBackend.TryPlay(SliceSoundSynthesizer.CreateDefaultWav()));
        Assert.False(noDeviceBackend.TryPlay(ReadOnlyMemory<byte>.Empty));
        Assert.False(noDeviceBackend.TryPlay(new byte[] { 1, 2, 3, 4 }));

        // Idempotent disposal must never throw.
        noDeviceBackend.Dispose();
        noDeviceBackend.Dispose();
    }

    [Fact]
    public async Task ControllerDisposeReturnsInBoundedTimeWhenAudioDriverStallsAndOwnsCleanupOnBackgroundWorker()
    {
        int callerThreadId = Environment.CurrentManagedThreadId;
        int playThreadId = 0;
        bool? playThreadIsBackground = null;
        int disposeThreadId = 0;

        using var enteredDriver = new ManualResetEventSlim(false);
        using var releaseDriver = new ManualResetEventSlim(false);
        using var backendDisposed = new ManualResetEventSlim(false);

        var api = new FakeWaveOutApi
        {
            OnGetNumDevs = () =>
            {
                playThreadId = Environment.CurrentManagedThreadId;
                playThreadIsBackground = Thread.CurrentThread.IsBackground;
                enteredDriver.Set();
                releaseDriver.Wait(TimeSpan.FromSeconds(5));
                return 1u;
            }
        };

        var waveBackend = new WindowsWaveOutSoundBackend(api);
        var trackingBackend = new LockContendingWrapperBackend(waveBackend, () =>
        {
            disposeThreadId = Environment.CurrentManagedThreadId;
            backendDisposed.Set();
        });

        var controller = new SliceSoundController(trackingBackend, ownsBackend: true);
        controller.PlayIfEnabled(soundEnabled: true);
        Assert.True(enteredDriver.Wait(TimeSpan.FromSeconds(2)));

        // Calling Dispose while the worker is stuck inside WindowsWaveOutSoundBackend's lock must return in bounded time.
        var disposeTask = Task.Run(() => controller.Dispose());
        var completed = await Task.WhenAny(disposeTask, Task.Delay(TimeSpan.FromMilliseconds(900)));
        try
        {
            Assert.Same(disposeTask, completed);
            await disposeTask;
            Assert.False(releaseDriver.IsSet);
            Assert.Equal(0, trackingBackend.DisposeCount);

            // Once the driver unblocks, cleanup completes exclusively on the background audio worker thread.
            releaseDriver.Set();
            Assert.True(backendDisposed.Wait(TimeSpan.FromSeconds(2)));
            Assert.Equal(true, playThreadIsBackground);
            Assert.NotEqual(0, playThreadId);
            Assert.NotEqual(callerThreadId, playThreadId);
            Assert.Equal(playThreadId, disposeThreadId);
            Assert.Equal(1, trackingBackend.DisposeCount);

            // Repeated Dispose calls are idempotent and never double-dispose the backend.
            controller.Dispose();
            Assert.Equal(1, trackingBackend.DisposeCount);
        }
        finally
        {
            releaseDriver.Set();
            await disposeTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private sealed class LockContendingWrapperBackend(ISliceSoundBackend inner, Action onDisposed) : ISliceSoundBackend
    {
        private int disposeCount;
        public int DisposeCount => Volatile.Read(ref disposeCount);
        public bool TryPlay(ReadOnlyMemory<byte> wavBuffer) => inner.TryPlay(wavBuffer);

        public void Dispose()
        {
            inner.Dispose();
            Interlocked.Increment(ref disposeCount);
            onDisposed();
        }
    }

    [Theory]
    [InlineData(1u, WindowsWaveOutSoundBackend.MmSysErrNoError)] // waveOutReset fails
    [InlineData(WindowsWaveOutSoundBackend.MmSysErrNoError, WindowsWaveOutSoundBackend.WaveErrStillPlaying)] // waveOutUnprepareHeader returns WAVERR_STILLPLAYING
    public void WaveOutReclaimFailureDropsFifthPlayWithoutRePreparingOrFreeingBuffers(
        uint resetResult,
        uint unprepareResult)
    {
        var wav = SliceSoundSynthesizer.CreateDefaultWav();
        var api = new FakeWaveOutApi
        {
            OnReset = _ => resetResult,
            OnUnprepare = _ => unprepareResult,
            OnClose = _ => WindowsWaveOutSoundBackend.WaveErrStillPlaying
        };

        var backend = new WindowsWaveOutSoundBackend(api);
        try
        {
            for (int i = 0; i < 4; i++)
                Assert.True(backend.TryPlay(wav));

            Assert.Equal(4, api.PreparedHandles.Count);
            Assert.Equal(4, api.WrittenHandles.Count);
            Assert.Equal(4, backend.OpenHandleCount);
            Assert.Equal(4, backend.PreparedHeaderCount);
            Assert.Equal(4, backend.AllocatedHeaderCount);
            Assert.Equal(4, backend.PinnedBufferCount);

            // All 4 slots are still active and refuse reclaim: 5th play must drop silently without re-preparing or unpinning.
            Assert.False(backend.TryPlay(wav));
            Assert.Equal(4, api.PreparedHandles.Count);
            Assert.Equal(4, api.WrittenHandles.Count);
            Assert.Equal(4, backend.OpenHandleCount);
            Assert.Equal(4, backend.PreparedHeaderCount);
            Assert.Equal(4, backend.AllocatedHeaderCount);
            Assert.Equal(4, backend.PinnedBufferCount);

            // Dispose must also refuse to free headers or unpin buffers still owned by the driver.
            backend.Dispose();
            Assert.Equal(4, backend.OpenHandleCount);
            Assert.Equal(4, backend.PreparedHeaderCount);
            Assert.Equal(4, backend.AllocatedHeaderCount);
            Assert.Equal(4, backend.PinnedBufferCount);
            Assert.Empty(api.ClosedHandles);
        }
        finally
        {
            // Clean up fake test resources once driver releases ownership (not via backend since already disposed).
        }
    }

    [Fact]
    public void WaveOutReclaimSkipsStuckSlotAndReusesAvailableSlot()
    {
        var wav = SliceSoundSynthesizer.CreateDefaultWav();
        nint stuckHandle = 0;
        var api = new FakeWaveOutApi();
        api.OnReset = h => h == stuckHandle ? 1u : WindowsWaveOutSoundBackend.MmSysErrNoError;
        api.OnUnprepare = h => h == stuckHandle
            ? WindowsWaveOutSoundBackend.WaveErrStillPlaying
            : WindowsWaveOutSoundBackend.MmSysErrNoError;

        var backend = new WindowsWaveOutSoundBackend(api);
        for (int i = 0; i < 4; i++)
            Assert.True(backend.TryPlay(wav));

        stuckHandle = api.OpenedHandles[0];
        var secondHandle = api.OpenedHandles[1];

        // 5th play tries oldest (stuckHandle), skips it when reclaim fails, and cleanly reuses secondHandle.
        Assert.True(backend.TryPlay(wav));
        Assert.Equal(5, api.PreparedHandles.Count);
        Assert.Equal(secondHandle, api.PreparedHandles[^1]);
        Assert.Equal(1, api.PreparedHandles.Count(h => h == stuckHandle));
        Assert.Equal(4, backend.AllocatedHeaderCount);
        Assert.Equal(4, backend.PinnedBufferCount);

        // On dispose, the 3 non-stuck handles close and free cleanly while stuckHandle remains retained.
        backend.Dispose();
        Assert.Equal(1, backend.OpenHandleCount);
        Assert.Equal(1, backend.AllocatedHeaderCount);
        Assert.Equal(1, backend.PinnedBufferCount);
    }

    [Fact]
    public void WaveOutWriteFailureWithStillPlayingUnprepareRetainsSlotAndSkipsItOnNextPlay()
    {
        var wav = SliceSoundSynthesizer.CreateDefaultWav();
        bool failFirstWrite = true;
        var api = new FakeWaveOutApi();
        nint stuckHandle = 0;
        api.OnWrite = h =>
        {
            if (failFirstWrite)
            {
                failFirstWrite = false;
                stuckHandle = h;
                return 1u;
            }
            return WindowsWaveOutSoundBackend.MmSysErrNoError;
        };
        api.OnUnprepare = h => h == stuckHandle
            ? WindowsWaveOutSoundBackend.WaveErrStillPlaying
            : WindowsWaveOutSoundBackend.MmSysErrNoError;

        var backend = new WindowsWaveOutSoundBackend(api);
        Assert.False(backend.TryPlay(wav));
        Assert.Equal(1, backend.OpenHandleCount);
        Assert.Equal(1, backend.PreparedHeaderCount);
        Assert.Equal(1, backend.AllocatedHeaderCount);
        Assert.Equal(1, backend.PinnedBufferCount);

        // Next play must open a fresh slot rather than re-preparing the stuck slot.
        Assert.True(backend.TryPlay(wav));
        Assert.Equal(2, api.OpenedHandles.Count);
        Assert.NotEqual(stuckHandle, api.PreparedHandles[^1]);
        Assert.Equal(2, backend.OpenHandleCount);
        Assert.Equal(2, backend.PreparedHeaderCount);
        Assert.Equal(2, backend.AllocatedHeaderCount);
        Assert.Equal(2, backend.PinnedBufferCount);

        // Allow clean release of non-stuck slot on Dispose; stuck slot stays retained.
        api.OnReset = h => h == stuckHandle ? 1u : WindowsWaveOutSoundBackend.MmSysErrNoError;
        backend.Dispose();
        Assert.Equal(1, backend.OpenHandleCount);
        Assert.Equal(1, backend.AllocatedHeaderCount);
        Assert.Equal(1, backend.PinnedBufferCount);
    }

    [Fact]
    public void WaveOutCloseFailureOnDisposeRetainsHeaderAndPinnedBufferWhileNormalLifecycleReleasesAll()
    {
        var wav = SliceSoundSynthesizer.CreateDefaultWav();

        // Part 1: close fails with WAVERR_STILLPLAYING -> header and pinned buffer must stay retained.
        var failCloseApi = new FakeWaveOutApi
        {
            OnClose = _ => WindowsWaveOutSoundBackend.WaveErrStillPlaying
        };
        var failCloseBackend = new WindowsWaveOutSoundBackend(failCloseApi);
        for (int i = 0; i < 4; i++)
            Assert.True(failCloseBackend.TryPlay(wav));

        failCloseBackend.Dispose();
        Assert.Equal(4, failCloseApi.ClosedHandles.Count);
        Assert.Equal(4, failCloseBackend.OpenHandleCount);
        Assert.Equal(4, failCloseBackend.AllocatedHeaderCount);
        Assert.Equal(4, failCloseBackend.PinnedBufferCount);

        // Part 2: normal lifecycle including WHDR_DONE reuse and clean Dispose releases everything.
        var okApi = new FakeWaveOutApi();
        using var okBackend = new WindowsWaveOutSoundBackend(okApi);
        for (int i = 0; i < 4; i++)
            Assert.True(okBackend.TryPlay(wav));

        var finishedHandle = okApi.OpenedHandles[2];
        okApi.MarkDone(finishedHandle);
        Assert.True(okBackend.TryPlay(wav));
        Assert.Equal(finishedHandle, okApi.PreparedHandles[^1]);
        Assert.Empty(okApi.ResetHandles); // Done slot should unprepare directly without resetting.

        okBackend.Dispose();
        Assert.Equal(0, okBackend.OpenHandleCount);
        Assert.Equal(0, okBackend.PreparedHeaderCount);
        Assert.Equal(0, okBackend.AllocatedHeaderCount);
        Assert.Equal(0, okBackend.PinnedBufferCount);
    }
}
