// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

namespace Voce.Audio;

public sealed record AudioEndpointInfo(
    string Id,
    string FriendlyName,
    bool IsRender,
    bool IsVbCablePreferred,
    bool IsVbCable16ch)
{
    public override string ToString() => FriendlyName;
}

public sealed record AudioMeterSnapshot(
    float RmsLinear,
    float PeakLinear,
    float RmsDbfs,
    float PeakDbfs,
    bool Clipping)
{
    public static readonly AudioMeterSnapshot Silent = new(0f, 0f, -96f, -96f, false);

    public static float ToDbfs(float linear)
    {
        if (linear <= 1e-5f) return -96f;
        return Math.Max(-96f, 20f * MathF.Log10(linear));
    }

    public static AudioMeterSnapshot Compute(ReadOnlySpan<float> samples, float clipThreshold = 0.99f)
    {
        if (samples.Length == 0) return Silent;
        double sumSq = 0;
        float peak = 0f;
        foreach (float s in samples)
        {
            float abs = MathF.Abs(s);
            if (abs > peak) peak = abs;
            sumSq += (double)s * s;
        }
        float rms = MathF.Sqrt((float)(sumSq / samples.Length));
        return new AudioMeterSnapshot(
            RmsLinear: rms,
            PeakLinear: peak,
            RmsDbfs: ToDbfs(rms),
            PeakDbfs: ToDbfs(peak),
            Clipping: peak >= clipThreshold);
    }
}
