// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

namespace Voce.Sync;

public sealed record ClockSyncSample(long T1PcSendNs, long T2PhoneRecvNs, long T3PhoneSendNs, long T4PcRecvNs)
{
    public long RttNs => (T4PcRecvNs - T1PcSendNs) - (T3PhoneSendNs - T2PhoneRecvNs);
    public long OffsetPhoneMinusPcNs => ((T2PhoneRecvNs - T1PcSendNs) + (T3PhoneSendNs - T4PcRecvNs)) / 2;
}

/// <summary>
/// Allineamento affine tra telefono e PC (Sezione G2):
/// PC(t) = p0 + a * (t - t0).
/// Inizializza con >= 12 scambi selezionando il cluster a RTT basso, aggiorna a 1 Hz.
/// </summary>
public sealed class AffineClockAligner
{
    private readonly List<ClockSyncSample> _history = new(64);
    private readonly object _lock = new();

    private bool _initialized;
    private long _t0PhoneNs;
    private long _p0PcNs;
    private double _slope = 1.0; // a
    private long _lastMinRttNs;

    public bool IsInitialized => _initialized;
    public long LastMinRttNs => _lastMinRttNs;
    public double DriftPpm => (_slope - 1.0) * 1_000_000.0;

    public void Reset()
    {
        lock (_lock)
        {
            _history.Clear();
            _initialized = false;
            _t0PhoneNs = 0;
            _p0PcNs = 0;
            _slope = 1.0;
            _lastMinRttNs = 0;
        }
    }

    public void AddSample(ClockSyncSample sample)
    {
        if (sample.RttNs < 0 || sample.RttNs > 250_000_000L) return; // Scarta RTT negativi o > 250 ms
        lock (_lock)
        {
            if (_history.Count >= 64) _history.RemoveAt(0);
            _history.Add(sample);
            if (_history.Count < 12) return;

            // Seleziona il 35% dei campioni con RTT più basso
            var best = _history.OrderBy(s => s.RttNs).Take(Math.Max(6, _history.Count * 35 / 100)).ToList();
            _lastMinRttNs = best[0].RttNs;

            // Ancora centrale (mediana offset)
            var offsets = best.Select(s => s.OffsetPhoneMinusPcNs).OrderBy(x => x).ToArray();
            long medianOffset = offsets[offsets.Length / 2];

            var latest = best.OrderByDescending(s => s.T2PhoneRecvNs).First();
            _t0PhoneNs = latest.T2PhoneRecvNs;
            _p0PcNs = _t0PhoneNs - medianOffset;

            // Stima della pendenza (deriva) solo se abbiamo almeno 2 secondi di finestra
            long minT = best.Min(s => s.T2PhoneRecvNs);
            long maxT = best.Max(s => s.T2PhoneRecvNs);
            if (maxT - minT >= 2_000_000_000L)
            {
                double meanT = best.Average(s => (double)(s.T2PhoneRecvNs - _t0PhoneNs));
                double meanP = best.Average(s => (double)((s.T2PhoneRecvNs - s.OffsetPhoneMinusPcNs) - _p0PcNs));
                double num = 0, den = 0;
                foreach (var s in best)
                {
                    double dt = s.T2PhoneRecvNs - _t0PhoneNs - meanT;
                    double dp = (s.T2PhoneRecvNs - s.OffsetPhoneMinusPcNs) - _p0PcNs - meanP;
                    num += dt * dp;
                    den += dt * dt;
                }
                if (den > 1e6)
                {
                    double candidate = num / den;
                    // Limita la deriva stimata a +/- 500 ppm
                    if (Math.Abs(candidate - 1.0) <= 0.0005)
                    {
                        _slope = candidate;
                    }
                }
            }
            _initialized = true;
        }
    }

    public long PhoneToPcNs(long phoneNs)
    {
        lock (_lock)
        {
            if (!_initialized) return phoneNs;
            return _p0PcNs + (long)Math.Round(_slope * (phoneNs - _t0PhoneNs));
        }
    }
}
