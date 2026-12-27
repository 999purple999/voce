// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

namespace Voce.Audio;

public sealed record JitterBufferStats(
    double CurrentBufferMs,
    double TargetBufferMs,
    double JitterMs,
    long PacketsReceived,
    long PacketsLost,
    long PacketsDuplicate,
    long PacketsLate,
    long PacketsOutOfOrder,
    long Underruns,
    double DriftPpm)
{
    public double LossPercent =>
        (PacketsReceived + PacketsLost) == 0
            ? 0.0
            : 100.0 * PacketsLost / (PacketsReceived + PacketsLost);
}

/// <summary>
/// Jitter buffer adattivo (10–40 ms) per pacchetti RTP L16 mono 48 kHz da 480 campioni (10 ms).
/// Gestisce riordino con wraparound 16-bit, scarto duplicati/tardivi, compensazione deriva,
/// breve dissolvenza/PLC su perdite e silenzio pulito su underrun.
/// </summary>
public sealed class AdaptiveJitterBuffer
{
    public const int SampleRate = 48000;
    public const int FrameSamples = 480; // 10 ms a 48 kHz
    public const double FrameMs = 10.0;
    public const int MinTargetMs = 10;
    public const int MaxTargetMs = 300;
    private const int MaxBufferedFrames = 40; // 400 ms hard cap per assorbire sync A/V + NACK

    private readonly object _gate = new();
    private readonly SortedDictionary<uint, (short[] Samples, long CaptureNs)> _frames = new();
    private readonly float[] _lastFrame = new float[FrameSamples];
    private readonly float[] _plcFadeOut = new float[FrameSamples];

    private bool _initialized;
    private bool _playing;
    private uint _nextSeq; // sequenza estesa 32-bit
    private ushort _highestSeq16;
    private uint _roc;
    private double _targetMs = 10.0;
    private double _manualTargetMs = 10.0;
    private bool _autoAdapt = true;
    private long _lastNackSentTicks;

    public long LastReadCaptureNs { get; private set; }
    public Action<ushort, ushort>? MissingAudioRangeDetected { get; set; }

    // RFC 3550 jitter estimator (in unità di ms)
    private double _jitterMs;
    private long _lastTransitTicks;
    private uint _lastTimestamp;
    private bool _hasLastTiming;

    // Statistiche
    private long _received;
    private long _lost;
    private long _duplicate;
    private long _late;
    private long _outOfOrder;
    private long _underruns;
    private int _consecutiveLosses;

    // Compensazione deriva leggera (in parti per milione, limitata a ±5000 ppm)
    private double _driftPpm;
    private double _smoothedFillFrames;
    private double _resamplePhase;
    private float _prevSample;

    public AdaptiveJitterBuffer(int initialTargetMs = 10, bool autoAdapt = true)
    {
        _autoAdapt = autoAdapt;
        SetTargetBufferMs(initialTargetMs);
        for (int i = 0; i < FrameSamples; i++)
        {
            _plcFadeOut[i] = 1f - (float)i / FrameSamples;
        }
    }

    public void SetTargetBufferMs(int ms)
    {
        lock (_gate)
        {
            int clamped = Math.Clamp(ms, MinTargetMs, MaxTargetMs);
            _manualTargetMs = clamped;
            if (!_autoAdapt)
            {
                _targetMs = clamped;
            }
            else
            {
                _targetMs = Math.Max(_targetMs, clamped);
            }
        }
    }

    /// <summary>
    /// Imposta il target sincronizzato con il delay comune D (in salita e in discesa con smoothing).
    /// </summary>
    public void SetSyncedTargetBufferMs(double ms)
    {
        lock (_gate)
        {
            double clamped = Math.Clamp(ms, MinTargetMs, MaxTargetMs);
            _manualTargetMs = clamped;
            double alpha = clamped > _targetMs ? 0.25 : 0.05;
            _targetMs += (clamped - _targetMs) * alpha;
        }
    }

    public void SetAutoAdapt(bool enabled)
    {
        lock (_gate)
        {
            _autoAdapt = enabled;
            if (!enabled) _targetMs = _manualTargetMs;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _frames.Clear();
            Array.Clear(_lastFrame);
            _initialized = false;
            _playing = false;
            _nextSeq = 0;
            _highestSeq16 = 0;
            _roc = 0;
            _targetMs = _manualTargetMs;
            _jitterMs = 0;
            _hasLastTiming = false;
            _consecutiveLosses = 0;
            _driftPpm = 0;
            _smoothedFillFrames = 0;
            _resamplePhase = 0;
            _prevSample = 0;
        }
    }

    public void PushFloatFrame(ushort seq16, uint timestamp, ReadOnlySpan<float> float480, bool marker = false, long arrivalTicks = 0, long captureNs = 0)
    {
        Span<short> pcm16 = stackalloc short[FrameSamples];
        int n = Math.Min(FrameSamples, float480.Length);
        for (int i = 0; i < n; i++)
        {
            float clamped = Math.Clamp(float480[i], -1f, 1f);
            pcm16[i] = (short)Math.Clamp((int)(clamped * 32767f), -32768, 32767);
        }
        PushPacket(seq16, timestamp, pcm16, marker, arrivalTicks, captureNs);
    }

    public void PushPacket(ushort seq16, uint timestamp, ReadOnlySpan<short> pcm480, bool marker = false, long arrivalTicks = 0, long captureNs = 0)
    {
        if (pcm480.Length != FrameSamples)
            throw new ArgumentException($"Attesi esattamente {FrameSamples} campioni, ricevuti {pcm480.Length}.", nameof(pcm480));

        if (arrivalTicks == 0) arrivalTicks = System.Diagnostics.Stopwatch.GetTimestamp();

        ushort? nackStart = null;
        ushort? nackEnd = null;
        lock (_gate)
        {
            // Se il mittente segnala ripresa dopo muto (marker), svuota eventuali vecchi pacchetti
            if (marker && _initialized && _frames.Count > 0)
            {
                _frames.Clear();
                _nextSeq = ExtendSequence(seq16, commit: true);
                _playing = false;
            }

            if (!_initialized)
            {
                _initialized = true;
                _highestSeq16 = seq16;
                _roc = 0;
                _nextSeq = seq16;
                _frames[_nextSeq] = (pcm480.ToArray(), captureNs);
                _received++;
                _lastTransitTicks = arrivalTicks;
                _lastTimestamp = timestamp;
                _hasLastTiming = true;
                return;
            }

            uint extSeq = ExtendSequence(seq16, commit: false);

            // Scarto pacchetti tardivi (già riprodotti)
            if (_playing && extSeq < _nextSeq)
            {
                _late++;
                return;
            }

            // Scarto duplicati
            if (_frames.ContainsKey(extSeq))
            {
                _duplicate++;
                return;
            }

            // Rilevazione fuori ordine / gap per Audio NACK se margine buffer >= 15 ms
            uint highestExt = (_roc << 16) | _highestSeq16;
            if (extSeq < highestExt)
            {
                _outOfOrder++;
            }
            else
            {
                if (extSeq > highestExt + 1 && extSeq - highestExt <= 16)
                {
                    long elapsedMs = _lastNackSentTicks == 0
                        ? long.MaxValue
                        : (long)System.Diagnostics.Stopwatch.GetElapsedTime(_lastNackSentTicks, arrivalTicks).TotalMilliseconds;
                    if (elapsedMs >= 25 && (_frames.Count * FrameMs >= 15.0 || !_playing))
                    {
                        nackStart = unchecked((ushort)(highestExt + 1));
                        nackEnd = unchecked((ushort)(extSeq - 1));
                        _lastNackSentTicks = arrivalTicks;
                    }
                }
                ExtendSequence(seq16, commit: true);
            }

            // Aggiornamento stima jitter RFC 3550
            if (_hasLastTiming)
            {
                double arrivalDeltaMs = (arrivalTicks - _lastTransitTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                double tsDeltaMs = unchecked((int)(timestamp - _lastTimestamp)) * 1000.0 / SampleRate;
                double d = Math.Abs(arrivalDeltaMs - tsDeltaMs);
                _jitterMs += (d - _jitterMs) / 16.0;
                if (_autoAdapt)
                {
                    double desired = Math.Clamp(Math.Max(_manualTargetMs, Math.Ceiling(_jitterMs * 2.5 / 5.0) * 5.0), MinTargetMs, MaxTargetMs);
                    _targetMs += (desired - _targetMs) * 0.1;
                }
            }
            _lastTransitTicks = arrivalTicks;
            _lastTimestamp = timestamp;
            _hasLastTiming = true;

            _frames[extSeq] = (pcm480.ToArray(), captureNs);
            _received++;

            // Protezione anti-accumulo latenza: se il buffer supera il limite massimo, scarta i più vecchi
            while (_frames.Count > MaxBufferedFrames)
            {
                uint oldestKey = _frames.Keys.First();
                _frames.Remove(oldestKey);
                if (oldestKey >= _nextSeq)
                {
                    _lost++;
                    _nextSeq = oldestKey + 1;
                }
            }
        }
        if (nackStart.HasValue && nackEnd.HasValue)
        {
            MissingAudioRangeDetected?.Invoke(nackStart.Value, nackEnd.Value);
        }
    }

    /// <summary>
    /// Estrae esattamente 480 campioni float normalizzati [-1, +1] per il frame audio successivo.
    /// </summary>
    public int ReadFrame(Span<float> destination)
    {
        if (destination.Length < FrameSamples)
            throw new ArgumentException($"Destination troppo piccolo: {destination.Length} < {FrameSamples}");

        lock (_gate)
        {
            double targetFrames = Math.Max(1.0, _targetMs / FrameMs);

            if (!_initialized)
            {
                destination[..FrameSamples].Clear();
                return FrameSamples;
            }

            if (!_playing)
            {
                if (_frames.Count < (int)Math.Ceiling(targetFrames))
                {
                    destination[..FrameSamples].Clear();
                    return FrameSamples;
                }
                _playing = true;
                _nextSeq = _frames.Keys.First();
                _smoothedFillFrames = _frames.Count;
            }

            // Controllo deriva clock quando il buffer è stabile
            _smoothedFillFrames += (_frames.Count - _smoothedFillFrames) * 0.05;
            double errorFrames = _smoothedFillFrames - targetFrames;
            if (Math.Abs(errorFrames) > 0.35)
            {
                // Aggiustamento dolce fino a ±5000 ppm (±0.5%)
                _driftPpm = Math.Clamp(errorFrames * 800.0, -5000.0, 5000.0);
            }
            else
            {
                _driftPpm *= 0.9;
            }

            if (_frames.Remove(_nextSeq, out var entry))
            {
                _nextSeq++;
                _consecutiveLosses = 0;
                LastReadCaptureNs = entry.CaptureNs;
                WriteConvertedAndResampled(entry.Samples, destination[..FrameSamples]);
                return FrameSamples;
            }

            // Se ci sono frame futuri -> perdita pacchetto
            if (_frames.Count > 0 && _frames.Keys.First() > _nextSeq)
            {
                _lost++;
                _nextSeq++;
                _consecutiveLosses++;
                ApplyPacketLossConcealment(destination[..FrameSamples]);
                return FrameSamples;
            }

            // Underrun: nessun pacchetto pronto
            _underruns++;
            _consecutiveLosses++;
            if (_consecutiveLosses <= 2)
            {
                ApplyPacketLossConcealment(destination[..FrameSamples]);
            }
            else
            {
                destination[..FrameSamples].Clear();
                Array.Clear(_lastFrame);
            }
            return FrameSamples;
        }
    }

    public JitterBufferStats GetStats()
    {
        lock (_gate)
        {
            return new JitterBufferStats(
                CurrentBufferMs: _frames.Count * FrameMs,
                TargetBufferMs: _targetMs,
                JitterMs: _jitterMs,
                PacketsReceived: _received,
                PacketsLost: _lost,
                PacketsDuplicate: _duplicate,
                PacketsLate: _late,
                PacketsOutOfOrder: _outOfOrder,
                Underruns: _underruns,
                DriftPpm: _driftPpm);
        }
    }

    private void WriteConvertedAndResampled(short[] pcm, Span<float> dst)
    {
        const float scale = 1f / 32768f;
        double step = 1.0 + _driftPpm / 1_000_000.0;
        // Compensazione molto lieve a campione con interpolazione lineare (senza click)
        if (Math.Abs(_driftPpm) < 50.0)
        {
            for (int i = 0; i < FrameSamples; i++)
            {
                float s = pcm[i] * scale;
                dst[i] = s;
                _lastFrame[i] = s;
            }
            _prevSample = dst[FrameSamples - 1];
            _resamplePhase = 0;
            return;
        }

        double pos = _resamplePhase;
        for (int i = 0; i < FrameSamples; i++)
        {
            int idx = (int)Math.Floor(pos);
            float frac = (float)(pos - idx);
            float s0 = idx <= 0 ? _prevSample : (idx >= FrameSamples ? pcm[FrameSamples - 1] * scale : pcm[idx - 1] * scale);
            float s1 = idx < 0 ? _prevSample : (idx >= FrameSamples ? pcm[FrameSamples - 1] * scale : pcm[idx] * scale);
            float val = s0 + (s1 - s0) * frac;
            dst[i] = val;
            _lastFrame[i] = val;
            pos += step;
        }
        _prevSample = pcm[FrameSamples - 1] * scale;
        _resamplePhase = Math.Clamp(pos - FrameSamples, -0.5, 0.5);
    }

    private void ApplyPacketLossConcealment(Span<float> dst)
    {
        float atten = _consecutiveLosses == 1 ? 0.65f : 0.25f;
        for (int i = 0; i < FrameSamples; i++)
        {
            float v = _lastFrame[i] * atten * _plcFadeOut[i];
            dst[i] = v;
            _lastFrame[i] = v;
        }
        _prevSample = dst[FrameSamples - 1];
    }

    private uint ExtendSequence(ushort seq16, bool commit)
    {
        int delta = unchecked((short)(seq16 - _highestSeq16));
        uint candidateRoc = _roc;
        if (delta > 0 && seq16 < _highestSeq16)
        {
            candidateRoc = _roc + 1;
        }
        else if (delta < 0 && seq16 > _highestSeq16 && _roc > 0)
        {
            candidateRoc = _roc - 1;
        }

        if (commit && delta > 0)
        {
            _roc = candidateRoc;
            _highestSeq16 = seq16;
        }
        return (candidateRoc << 16) | seq16;
    }
}
