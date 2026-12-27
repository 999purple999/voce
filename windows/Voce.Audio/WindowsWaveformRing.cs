// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

namespace Voce.Audio;

/// <summary>
/// Ring buffer reale di 2 secondi (96.000 campioni @ 48 kHz) sul PC Windows per la waveform
/// bipolare lineare calcolata esclusivamente dai campioni effettivamente decodificati / in uscita.
/// </summary>
public sealed class WindowsWaveformRing
{
    private readonly float[] _buffer;
    private readonly bool[] _lossFlags;
    private int _writeIndex;
    private int _filled;
    private readonly object _lock = new();

    public WindowsWaveformRing(int capacitySamples = 96_000)
    {
        _buffer = new float[capacitySamples];
        _lossFlags = new bool[capacitySamples];
    }

    public void PushFrame(ReadOnlySpan<float> samples, bool wasLossConcealed = false)
    {
        lock (_lock)
        {
            for (int i = 0; i < samples.Length; i++)
            {
                _buffer[_writeIndex] = Math.Clamp(samples[i], -1f, 1f);
                _lossFlags[_writeIndex] = wasLossConcealed;
                _writeIndex = (_writeIndex + 1) % _buffer.Length;
                if (_filled < _buffer.Length) _filled++;
            }
        }
    }

    public void SnapshotColumns(int columnCount, float[] outMin, float[] outMax, bool[]? outLoss = null)
    {
        lock (_lock)
        {
            int cols = Math.Min(columnCount, Math.Min(outMin.Length, outMax.Length));
            if (_filled == 0 || cols == 0)
            {
                Array.Clear(outMin, 0, cols);
                Array.Clear(outMax, 0, cols);
                if (outLoss is not null) Array.Clear(outLoss, 0, Math.Min(cols, outLoss.Length));
                return;
            }
            int start = _filled < _buffer.Length ? 0 : _writeIndex;
            int samplesPerCol = Math.Max(1, _filled / cols);
            for (int c = 0; c < cols; c++)
            {
                float lo = 1f, hi = -1f;
                bool loss = false;
                int baseOff = c * samplesPerCol;
                for (int k = 0; k < samplesPerCol; k++)
                {
                    int idx = (start + baseOff + k) % _buffer.Length;
                    float v = _buffer[idx];
                    if (v < lo) lo = v;
                    if (v > hi) hi = v;
                    if (_lossFlags[idx]) loss = true;
                }
                outMin[c] = lo;
                outMax[c] = hi;
                if (outLoss is not null && c < outLoss.Length) outLoss[c] = loss;
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            Array.Clear(_buffer);
            Array.Clear(_lossFlags);
            _writeIndex = 0;
            _filled = 0;
        }
    }
}
