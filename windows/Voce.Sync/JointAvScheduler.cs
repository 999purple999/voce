// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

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
    long VideoRepeatsCount,
    long BudgetScreenNs = 0,
    double MeasuredAvSkewMs = 0.0);

/// <summary>
/// Pianificatore A/V/Schermo congiunto (RC13) con integrazione unica di OPUS_GET_LOOKAHEAD.
/// D = max(budgetAudio, budgetCamera, budgetScreen) + margineJitter.
/// Smoothing asimmetrico (salita rapida, discesa lenta) per zero micro-scatti e convergenza
/// di tutti i flussi sullo stesso istante di presentazione PC(T) + D senza offset manuale in OBS.
/// </summary>
public sealed class JointAvScheduler
{
    public const long SignalLostThresholdNs = 250_000_000L; // 250 ms
    public const long MinCommonDelayNs = 40_000_000L;       // 40 ms
    public const long MaxCommonDelayNs = 260_000_000L;      // 260 ms

    private readonly AffineClockAligner _aligner;
    private readonly List<long> _audioReadySamples = new(256);
    private readonly List<long> _videoReadySamples = new(256);
    private readonly List<long> _screenReadySamples = new(256);
    private readonly object _lock = new();

    private VoceSessionMode _mode = VoceSessionMode.StudioAv;
    private long _qaNs = 20_000_000L;          // buffer WASAPI 20 ms
    private long _qvNs = 8_333_333L;           // consegna FrameServer ~half-frame @60 fps
    private long _jitterMarginNs = 12_000_000L;
    private long _opusLookaheadNs;
    private long _manualTrimAudioMs;
    private long _manualTrimVideoMs;
    private long _lastVideoFramePcNs;
    private long _lastScreenFramePcNs;
    private long _videoRepeats;

    private bool _hasSmoothedDelay;
    private double _smoothedCommonDelayNs = 65_000_000.0;
    private long _lastAudioPlayoutOffsetNs;
    private long _lastVideoPlayoutOffsetNs;
    private bool _hasAudioPlayout;
    private bool _hasVideoPlayout;
    private double _measuredAvSkewMs;

    public double MeasuredAvSkewMs
    {
        get { lock (_lock) return _measuredAvSkewMs; }
    }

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

    public void SetEndpointDelays(long qaNs, long qvNs, long jitterMarginNs = 12_000_000L)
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
        long readyDelay = Math.Clamp(pcReadyNs - pcCap, 0L, 400_000_000L);
        lock (_lock)
        {
            if (_audioReadySamples.Count >= 256) _audioReadySamples.RemoveAt(0);
            _audioReadySamples.Add(readyDelay);
            UpdateSmoothedDelayUnsafe();
        }
    }

    public void RecordVideoReady(long phoneCaptureNs, long pcReadyNs)
    {
        long pcCap = _aligner.PhoneToPcNs(phoneCaptureNs);
        long readyDelay = Math.Clamp(pcReadyNs - pcCap, 0L, 400_000_000L);
        lock (_lock)
        {
            if (_videoReadySamples.Count >= 256) _videoReadySamples.RemoveAt(0);
            _videoReadySamples.Add(readyDelay);
            _lastVideoFramePcNs = pcReadyNs;
            UpdateSmoothedDelayUnsafe();
        }
    }

    public void RecordScreenReady(long phoneCaptureNs, long pcReadyNs)
    {
        long pcCap = _aligner.PhoneToPcNs(phoneCaptureNs);
        long readyDelay = Math.Clamp(pcReadyNs - pcCap, 0L, 400_000_000L);
        lock (_lock)
        {
            if (_screenReadySamples.Count >= 256) _screenReadySamples.RemoveAt(0);
            _screenReadySamples.Add(readyDelay);
            _lastScreenFramePcNs = pcReadyNs;
            UpdateSmoothedDelayUnsafe();
        }
    }

    public void RecordActualPlayout(bool isAudio, long phoneCaptureNs, long actualPlayoutPcNs)
    {
        if (phoneCaptureNs <= 0) return;
        long pcCap = _aligner.PhoneToPcNs(phoneCaptureNs);
        long offsetNs = actualPlayoutPcNs - pcCap;
        if (Math.Abs(offsetNs) > 1_000_000_000L) return;
        lock (_lock)
        {
            if (isAudio)
            {
                _lastAudioPlayoutOffsetNs = offsetNs + _qaNs;
                _hasAudioPlayout = true;
            }
            else
            {
                _lastVideoPlayoutOffsetNs = offsetNs + _qvNs;
                _hasVideoPlayout = true;
            }
            if (_hasAudioPlayout && _hasVideoPlayout)
            {
                double rawSkewMs = (_lastAudioPlayoutOffsetNs - _lastVideoPlayoutOffsetNs) / 1_000_000.0;
                _measuredAvSkewMs += (rawSkewMs - _measuredAvSkewMs) * 0.15;
            }
        }
    }

    public void RecordVideoRepeat() => Interlocked.Increment(ref _videoRepeats);

    public double ComputeDesiredAudioBufferMs()
    {
        lock (_lock)
        {
            long d = ComputeCommonDelayUnsafe(out _, out _, out _);
            long audioReady = Percentile(_audioReadySamples, 0.95, 18_000_000L);
            long holdNs = d - audioReady - _qaNs - _opusLookaheadNs + _manualTrimAudioMs * 1_000_000L;
            return Math.Clamp(holdNs / 1_000_000.0, 10.0, 260.0);
        }
    }

    public long ComputeAudioSendTimePcNs(long phoneCaptureNs)
    {
        lock (_lock)
        {
            long d = ComputeCommonDelayUnsafe(out _, out _, out _);
            long pcCap = _aligner.PhoneToPcNs(phoneCaptureNs);
            // Integra il lookahead Opus una sola volta
            return pcCap + d - _qaNs - _opusLookaheadNs + _manualTrimAudioMs * 1_000_000L;
        }
    }

    public long ComputeVideoSendTimePcNs(long phoneCaptureNs) => ComputeCameraReleaseTimePcNs(phoneCaptureNs);

    public long ComputeCameraReleaseTimePcNs(long phoneCaptureNs)
    {
        lock (_lock)
        {
            long d = ComputeCommonDelayUnsafe(out _, out _, out _);
            long pcCap = _aligner.PhoneToPcNs(phoneCaptureNs);
            return pcCap + d - _qvNs + _manualTrimVideoMs * 1_000_000L;
        }
    }

    public long ComputeScreenReleaseTimePcNs(long phoneCaptureNs)
    {
        lock (_lock)
        {
            long d = ComputeCommonDelayUnsafe(out _, out _, out _);
            long pcCap = _aligner.PhoneToPcNs(phoneCaptureNs);
            return pcCap + d - _qvNs + _manualTrimVideoMs * 1_000_000L;
        }
    }

    public SyncScheduleSnapshot GetSnapshot(long nowPcNs)
    {
        lock (_lock)
        {
            long d = ComputeCommonDelayUnsafe(out long bA, out long bV, out long bS);
            long lastAnyVideo = Math.Max(_lastVideoFramePcNs, _lastScreenFramePcNs);
            bool videoLost = _mode != VoceSessionMode.SoloMicrofono &&
                             lastAnyVideo > 0 &&
                             (nowPcNs - lastAnyVideo) > SignalLostThresholdNs;
            long errMs = _manualTrimAudioMs - _manualTrimVideoMs;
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
                VideoRepeatsCount: Interlocked.Read(ref _videoRepeats),
                BudgetScreenNs: bS,
                MeasuredAvSkewMs: _measuredAvSkewMs);
        }
    }

    public void ResetOnStop()
    {
        lock (_lock)
        {
            _audioReadySamples.Clear();
            _videoReadySamples.Clear();
            _screenReadySamples.Clear();
            _lastVideoFramePcNs = 0;
            _lastScreenFramePcNs = 0;
            _hasSmoothedDelay = false;
            _smoothedCommonDelayNs = 65_000_000.0;
            _hasAudioPlayout = false;
            _hasVideoPlayout = false;
            _measuredAvSkewMs = 0.0;
            Interlocked.Exchange(ref _videoRepeats, 0);
        }
    }

    private void UpdateSmoothedDelayUnsafe()
    {
        long raw = ComputeRawCommonDelayUnsafe(out _, out _, out _);
        if (!_hasSmoothedDelay)
        {
            _hasSmoothedDelay = true;
            _smoothedCommonDelayNs = raw;
            return;
        }
        // Rampa rapida verso l'alto per assorbire subito spike, discesa lentissima per zero click/scatti
        double alpha = raw > _smoothedCommonDelayNs ? 0.25 : 0.02;
        _smoothedCommonDelayNs += (raw - _smoothedCommonDelayNs) * alpha;
    }

    private long ComputeCommonDelayUnsafe(out long budgetA, out long budgetV, out long budgetS)
    {
        long raw = ComputeRawCommonDelayUnsafe(out budgetA, out budgetV, out budgetS);
        if (!_hasSmoothedDelay) return raw;
        return Math.Clamp((long)Math.Round(_smoothedCommonDelayNs), MinCommonDelayNs, MaxCommonDelayNs);
    }

    private long ComputeRawCommonDelayUnsafe(out long budgetA, out long budgetV, out long budgetS)
    {
        budgetA = Percentile(_audioReadySamples, 0.95, 18_000_000L) + _qaNs + _opusLookaheadNs;
        budgetV = _mode == VoceSessionMode.SoloMicrofono
            ? 0L
            : Percentile(_videoReadySamples, 0.95, _videoReadySamples.Count > 0 ? 45_000_000L : 0L) + (_videoReadySamples.Count > 0 ? _qvNs : 0L);
        budgetS = _mode == VoceSessionMode.SoloMicrofono || _screenReadySamples.Count == 0
            ? 0L
            : Percentile(_screenReadySamples, 0.95, 35_000_000L) + _qvNs;

        long maxVideo = Math.Max(budgetV, budgetS);
        long baseD = _mode switch
        {
            VoceSessionMode.SoloMicrofono => budgetA,
            VoceSessionMode.SoloWebcam => maxVideo > 0 ? maxVideo : 45_000_000L + _qvNs,
            _ => Math.Max(budgetA, maxVideo > 0 ? maxVideo : 45_000_000L + _qvNs)
        };
        return Math.Clamp(baseD + _jitterMarginNs, MinCommonDelayNs, MaxCommonDelayNs);
    }

    private static long Percentile(List<long> list, double p, long defaultVal)
    {
        if (list.Count == 0) return defaultVal;
        var arr = list.ToArray();
        Array.Sort(arr);
        int idx = Math.Clamp((int)Math.Ceiling(p * arr.Length) - 1, 0, arr.Length - 1);
        return arr[idx];
    }
}
