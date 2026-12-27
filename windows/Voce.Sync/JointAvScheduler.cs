namespace Voce.Sync;

public enum VoceSessionMode { SoloMicrofono, SoloWebcam, StudioAv }

public sealed record SyncScheduleSnapshot(
    long CommonDelayNs,
    long BudgetAudioNs,
    long BudgetVideoNs,
    long OpusLookaheadNs,
    long ManualTrimAudioMs,
    long ManualTrimVideoMs,
    long EstimatedErrorMs,
    double DriftPpm,
    bool VideoSignalLost,
    long VideoRepeatsCount);

/// <summary>
/// Pianificatore A/V congiunto (Sezione G3/G4) con integrazione unica di OPUS_GET_LOOKAHEAD.
/// D = max(budgetA, budgetV) + margineJitter.
/// Nessuna compensazione duplicata del ritardo algoritmico Opus!
/// </summary>
public sealed class JointAvScheduler
{
    public const long SignalLostThresholdNs = 250_000_000L; // 250 ms
    private readonly AffineClockAligner _aligner;
    private readonly List<long> _audioReadySamples = new(256);
    private readonly List<long> _videoReadySamples = new(256);
    private readonly object _lock = new();

    private VoceSessionMode _mode = VoceSessionMode.StudioAv;
    private long _qaNs = 10_000_000L; // ritardo coda WASAPI
    private long _qvNs = 8_000_000L;  // ritardo consegna VirtualCamera
    private long _jitterMarginNs = 10_000_000L;
    private long _opusLookaheadNs;
    private long _manualTrimAudioMs;
    private long _manualTrimVideoMs;
    private long _lastVideoFramePcNs;
    private long _videoRepeats;

    public JointAvScheduler(AffineClockAligner aligner)
    {
        _aligner = aligner;
    }

    public void Configure(VoceSessionMode mode, int opusLookaheadSamples, int sampleRateHz = 48_000)
    {
        lock (_lock)
        {
            _mode = mode;
            _opusLookaheadNs = opusLookaheadSamples > 0
                ? (long)Math.Round(opusLookaheadSamples * 1_000_000_000.0 / sampleRateHz)
                : 0L;
        }
    }

    public void SetEndpointDelays(long qaNs, long qvNs, long jitterMarginNs = 10_000_000L)
    {
        lock (_lock)
        {
            _qaNs = Math.Max(0, qaNs);
            _qvNs = Math.Max(0, qvNs);
            _jitterMarginNs = Math.Max(0, jitterMarginNs);
        }
    }

    public void SetManualTrimMs(long audioTrimMs, long videoTrimMs)
    {
        lock (_lock)
        {
            _manualTrimAudioMs = Math.Clamp(audioTrimMs, -250, 250);
            _manualTrimVideoMs = Math.Clamp(videoTrimMs, -250, 250);
        }
    }

    public void RecordAudioReady(long phoneCaptureNs, long pcReadyNs)
    {
        long pcCap = _aligner.PhoneToPcNs(phoneCaptureNs);
        long readyDelay = Math.Max(0, pcReadyNs - pcCap);
        lock (_lock)
        {
            if (_audioReadySamples.Count >= 256) _audioReadySamples.RemoveAt(0);
            _audioReadySamples.Add(readyDelay);
        }
    }

    public void RecordVideoReady(long phoneCaptureNs, long pcReadyNs)
    {
        long pcCap = _aligner.PhoneToPcNs(phoneCaptureNs);
        long readyDelay = Math.Max(0, pcReadyNs - pcCap);
        lock (_lock)
        {
            if (_videoReadySamples.Count >= 256) _videoReadySamples.RemoveAt(0);
            _videoReadySamples.Add(readyDelay);
            _lastVideoFramePcNs = pcReadyNs;
        }
    }

    public void RecordVideoRepeat() => Interlocked.Increment(ref _videoRepeats);

    public long ComputeAudioSendTimePcNs(long phoneCaptureNs)
    {
        lock (_lock)
        {
            long d = ComputeCommonDelayUnsafe(out _, out _);
            long pcCap = _aligner.PhoneToPcNs(phoneCaptureNs);
            // Integra il lookahead Opus una sola volta
            return pcCap + d - _qaNs - _opusLookaheadNs + _manualTrimAudioMs * 1_000_000L;
        }
    }

    public long ComputeVideoSendTimePcNs(long phoneCaptureNs)
    {
        lock (_lock)
        {
            long d = ComputeCommonDelayUnsafe(out _, out _);
            long pcCap = _aligner.PhoneToPcNs(phoneCaptureNs);
            return pcCap + d - _qvNs + _manualTrimVideoMs * 1_000_000L;
        }
    }

    public SyncScheduleSnapshot GetSnapshot(long nowPcNs)
    {
        lock (_lock)
        {
            long d = ComputeCommonDelayUnsafe(out long bA, out long bV);
            bool videoLost = _mode != VoceSessionMode.SoloMicrofono &&
                             _lastVideoFramePcNs > 0 &&
                             (nowPcNs - _lastVideoFramePcNs) > SignalLostThresholdNs;
            long errMs = (_manualTrimAudioMs - _manualTrimVideoMs);
            return new SyncScheduleSnapshot(
                CommonDelayNs: d,
                BudgetAudioNs: bA,
                BudgetVideoNs: bV,
                OpusLookaheadNs: _opusLookaheadNs,
                ManualTrimAudioMs: _manualTrimAudioMs,
                ManualTrimVideoMs: _manualTrimVideoMs,
                EstimatedErrorMs: errMs,
                DriftPpm: _aligner.DriftPpm,
                VideoSignalLost: videoLost,
                VideoRepeatsCount: Interlocked.Read(ref _videoRepeats));
        }
    }

    public void ResetOnStop()
    {
        lock (_lock)
        {
            _audioReadySamples.Clear();
            _videoReadySamples.Clear();
            _lastVideoFramePcNs = 0;
            Interlocked.Exchange(ref _videoRepeats, 0);
        }
    }

    private long ComputeCommonDelayUnsafe(out long budgetA, out long budgetV)
    {
        budgetA = P99(_audioReadySamples, 18_000_000L) + _qaNs + _opusLookaheadNs;
        budgetV = _mode == VoceSessionMode.SoloMicrofono
            ? 0L
            : P99(_videoReadySamples, 45_000_000L) + _qvNs;

        long baseD = _mode switch
        {
            VoceSessionMode.SoloMicrofono => budgetA,
            VoceSessionMode.SoloWebcam => budgetV,
            _ => Math.Max(budgetA, budgetV)
        };
        return baseD + _jitterMarginNs;
    }

    private static long P99(List<long> list, long defaultVal)
    {
        if (list.Count == 0) return defaultVal;
        var arr = list.OrderBy(x => x).ToArray();
        int idx = Math.Clamp((int)Math.Ceiling(0.99 * arr.Length) - 1, 0, arr.Length - 1);
        return arr[idx];
    }
}
