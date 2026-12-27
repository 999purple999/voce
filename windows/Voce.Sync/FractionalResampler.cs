// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

namespace Voce.Sync;

/// <summary>
/// Resampler frazionario continuo per compensare derive lente entro +/- 200 ppm (Sezione G4).
/// Conserva internamente i campioni non consumati (es. con deriva negativa e output corto)
/// così da non lanciare mai IndexOutOfRangeException né perdere continuità di fase.
/// </summary>
public sealed class FractionalResampler
{
    public const double MaxAllowedPpm = 200.0;
    private const int MaxPendingSamples = 16384;

    private float[] _pending = new float[1024];
    private int _pendingCount;
    private double _fracPos;
    private float _prevSample;
    private float[] _work = new float[2048];

    public double CurrentPpm { get; private set; }
    public int PendingSampleCount => _pendingCount;

    public void SetDriftPpm(double ppm)
    {
        CurrentPpm = Math.Clamp(ppm, -MaxAllowedPpm, MaxAllowedPpm);
    }

    public int ProcessMono(ReadOnlySpan<float> input, Span<float> output)
    {
        if (output.Length == 0)
        {
            AppendPending(input);
            return 0;
        }

        int total = _pendingCount + input.Length;
        if (total == 0) return 0;

        if (_work.Length < total)
        {
            int newLen = Math.Max(total, _work.Length * 2);
            _work = new float[newLen];
        }

        if (_pendingCount > 0)
        {
            _pending.AsSpan(0, _pendingCount).CopyTo(_work);
        }
        if (input.Length > 0)
        {
            input.CopyTo(_work.AsSpan(_pendingCount));
        }

        double ratio = 1.0 + CurrentPpm / 1_000_000.0;
        int outCount = 0;
        double pos = _fracPos;

        while (pos < total - 1 && outCount < output.Length)
        {
            int idx = (int)Math.Floor(pos);
            double frac = pos - idx;
            float s0 = idx >= 0 ? _work[idx] : _prevSample;
            int idx1 = Math.Clamp(idx + 1, 0, total - 1);
            float s1 = _work[idx1];
            output[outCount++] = (float)(s0 + (s1 - s0) * frac);
            pos += ratio;
        }

        int consumeFloor = (int)Math.Floor(pos);
        if (consumeFloor < 0)
        {
            // Ancora in attesa del campione successivo dopo interpolazione con _prevSample
            consumeFloor = 0;
            _fracPos = pos;
        }
        else if (consumeFloor >= total)
        {
            _prevSample = _work[total - 1];
            _pendingCount = 0;
            _fracPos = pos - total;
            return outCount;
        }
        else
        {
            if (consumeFloor > 0)
                _prevSample = _work[consumeFloor - 1];
            _fracPos = pos - consumeFloor;
        }

        int remaining = total - consumeFloor;
        if (remaining > 0)
        {
            if (remaining > MaxPendingSamples)
            {
                // Limite anti-crescita indefinita: conserva solo la coda recente
                int drop = remaining - MaxPendingSamples;
                _prevSample = _work[consumeFloor + drop - 1];
                consumeFloor += drop;
                remaining = MaxPendingSamples;
            }
            if (_pending.Length < remaining)
                _pending = new float[Math.Max(remaining, _pending.Length * 2)];
            _work.AsSpan(consumeFloor, remaining).CopyTo(_pending);
            _pendingCount = remaining;
        }
        else
        {
            _pendingCount = 0;
        }

        return outCount;
    }

    private void AppendPending(ReadOnlySpan<float> input)
    {
        if (input.Length == 0) return;
        int needed = _pendingCount + input.Length;
        if (needed > MaxPendingSamples)
        {
            int drop = needed - MaxPendingSamples;
            if (drop < _pendingCount)
            {
                _pending.AsSpan(drop, _pendingCount - drop).CopyTo(_pending);
                _pendingCount -= drop;
            }
            else
            {
                _pendingCount = 0;
                input = input[^Math.Min(input.Length, MaxPendingSamples)..];
            }
        }
        int newCount = _pendingCount + input.Length;
        if (_pending.Length < newCount)
            Array.Resize(ref _pending, Math.Max(newCount, _pending.Length * 2));
        input.CopyTo(_pending.AsSpan(_pendingCount));
        _pendingCount = newCount;
    }

    public void Reset()
    {
        _fracPos = 0.0;
        _prevSample = 0f;
        _pendingCount = 0;
        CurrentPpm = 0.0;
    }
}
