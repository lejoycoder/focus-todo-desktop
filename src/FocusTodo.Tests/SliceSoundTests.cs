using System.Buffers.Binary;
using System.Text;
using FocusTodo.Desktop.Platform;

namespace FocusTodo.Tests;

public class SliceSoundTests
{
    private sealed class RecordingBackend(Func<ReadOnlyMemory<byte>, bool>? onPlay = null) : ISliceSoundBackend
    {
        private int playCount;
        public int PlayCount => Volatile.Read(ref playCount);
        public int DisposeCount { get; private set; }
        public TaskCompletionSource FirstPlayed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool TryPlay(ReadOnlyMemory<byte> wavBuffer)
        {
            Interlocked.Increment(ref playCount);
            FirstPlayed.TrySetResult();
            return onPlay?.Invoke(wavBuffer) ?? true;
        }

        public void Dispose() => DisposeCount++;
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
    public async Task ControllerGatesSoundBySettingSupportsRapidComboAndDegradesSilently()
    {
        var recording = new RecordingBackend();
        using (var controller = new SliceSoundController(recording))
        {
            controller.PlayIfEnabled(soundEnabled: false);
            await Task.Delay(25);
            Assert.Equal(0, recording.PlayCount);

            controller.PlayIfEnabled(soundEnabled: true);
            await recording.FirstPlayed.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(1, recording.PlayCount);

            // Rapid combo bursts must not throw or stall.
            for (int i = 0; i < 8; i++)
                controller.PlayIfEnabled(soundEnabled: true);
        }
        Assert.Equal(1, recording.DisposeCount);

        // Faulting backend degrades silently without throwing or blocking.
        var faulting = new RecordingBackend(_ => throw new InvalidOperationException("audio driver gone"));
        using (var controller = new SliceSoundController(faulting))
        {
            var ex = Record.Exception(() =>
            {
                for (int i = 0; i < 5; i++)
                    controller.PlayIfEnabled(soundEnabled: true);
            });
            Assert.Null(ex);
            await faulting.FirstPlayed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }

    [Fact]
    public void ControllerPlayDoesNotBlockCallerEvenWhenBackendStalls()
    {
        using var gate = new ManualResetEventSlim(false);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocking = new RecordingBackend(_ =>
        {
            entered.TrySetResult();
            gate.Wait(TimeSpan.FromSeconds(3));
            return true;
        });

        using var controller = new SliceSoundController(blocking);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        controller.PlayIfEnabled(soundEnabled: true);
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 200, $"PlayIfEnabled blocked caller for {sw.ElapsedMilliseconds}ms");
        gate.Set();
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
}
