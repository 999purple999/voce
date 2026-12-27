// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Numerics;

namespace Voce.Color;

public sealed record ColorGradeParams(
    float LutIntensity = 1.0f,
    float ExposureEv = 0.0f,
    float Saturation = 1.0f,
    bool Bypass = false);

/// <summary>
/// Riferimento CPU indipendente per la pipeline colore Voce e l'interpolazione tetraedrica 3D LUT (Sezione E).
/// </summary>
public static class CpuColorReference
{
    public static Vector3 EvaluateTetrahedral(CubeLut3D lut, Vector3 rgb)
    {
        var domRange = lut.DomainMax - lut.DomainMin;
        var norm = Vector3.Clamp((rgb - lut.DomainMin) / domRange, Vector3.Zero, Vector3.One);

        float scale = lut.Size - 1;
        float x = norm.X * scale;
        float y = norm.Y * scale;
        float z = norm.Z * scale;

        int x0 = Math.Clamp((int)MathF.Floor(x), 0, lut.Size - 1);
        int y0 = Math.Clamp((int)MathF.Floor(y), 0, lut.Size - 1);
        int z0 = Math.Clamp((int)MathF.Floor(z), 0, lut.Size - 1);
        int x1 = Math.Min(x0 + 1, lut.Size - 1);
        int y1 = Math.Min(y0 + 1, lut.Size - 1);
        int z1 = Math.Min(z0 + 1, lut.Size - 1);

        float fx = x - x0;
        float fy = y - y0;
        float fz = z - z0;

        Vector3 c000 = lut.SampleNode(x0, y0, z0);
        Vector3 c111 = lut.SampleNode(x1, y1, z1);

        if (fx >= fy)
        {
            if (fy >= fz)
            {
                Vector3 c100 = lut.SampleNode(x1, y0, z0);
                Vector3 c110 = lut.SampleNode(x1, y1, z0);
                return c000 + fx * (c100 - c000) + fy * (c110 - c100) + fz * (c111 - c110);
            }
            if (fx >= fz)
            {
                Vector3 c100 = lut.SampleNode(x1, y0, z0);
                Vector3 c101 = lut.SampleNode(x1, y0, z1);
                return c000 + fx * (c100 - c000) + fz * (c101 - c100) + fy * (c111 - c101);
            }
            else
            {
                Vector3 c001 = lut.SampleNode(x0, y0, z1);
                Vector3 c101 = lut.SampleNode(x1, y0, z1);
                return c000 + fz * (c001 - c000) + fx * (c101 - c001) + fy * (c111 - c101);
            }
        }
        else
        {
            if (fz >= fy)
            {
                Vector3 c001 = lut.SampleNode(x0, y0, z1);
                Vector3 c011 = lut.SampleNode(x0, y1, z1);
                return c000 + fz * (c001 - c000) + fy * (c011 - c001) + fx * (c111 - c011);
            }
            if (fz >= fx)
            {
                Vector3 c010 = lut.SampleNode(x0, y1, z0);
                Vector3 c011 = lut.SampleNode(x0, y1, z1);
                return c000 + fy * (c010 - c000) + fz * (c011 - c010) + fx * (c111 - c011);
            }
            else
            {
                Vector3 c010 = lut.SampleNode(x0, y1, z0);
                Vector3 c110 = lut.SampleNode(x1, y1, z0);
                return c000 + fy * (c010 - c000) + fx * (c110 - c010) + fz * (c111 - c110);
            }
        }
    }

    public static Vector3 ProcessPixel(Vector3 rgbRec709Display, CubeLut3D lut, ColorGradeParams p)
    {
        var tech = Vector3.Clamp(rgbRec709Display, Vector3.Zero, Vector3.One);
        if (MathF.Abs(p.ExposureEv) > 1e-6f)
        {
            float gain = MathF.Pow(2.0f, p.ExposureEv);
            tech = Vector3.Clamp(tech * gain, Vector3.Zero, Vector3.One);
        }
        if (MathF.Abs(p.Saturation - 1.0f) > 1e-6f)
        {
            float lum = 0.2126f * tech.X + 0.7152f * tech.Y + 0.0722f * tech.Z;
            var l = new Vector3(lum);
            tech = Vector3.Clamp(l + (tech - l) * p.Saturation, Vector3.Zero, Vector3.One);
        }
        if (p.Bypass || p.LutIntensity <= 0.0f)
        {
            return tech;
        }
        var graded = EvaluateTetrahedral(lut, tech);
        float t = Math.Clamp(p.LutIntensity, 0.0f, 1.0f);
        return Vector3.Clamp(tech * (1.0f - t) + graded * t, Vector3.Zero, Vector3.One);
    }
}
