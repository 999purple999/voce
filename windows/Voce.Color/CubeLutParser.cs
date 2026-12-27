// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Globalization;
using System.Numerics;

namespace Voce.Color;

/// <summary>
/// LUT 3D in formato Iridas .cube (riferimento OpenColorIO FileFormatIridasCube.cpp, BSD-3-Clause).
/// Ordinamento dati: R più veloce, G intermedio, B più lento.
/// </summary>
public sealed class CubeLut3D
{
    public string Title { get; }
    public int Size { get; }
    public Vector3 DomainMin { get; }
    public Vector3 DomainMax { get; }
    /// <summary>Buffer RGBA float32 (Size^3 * 4) per upload diretto a Texture3D R32G32B32A32_Float / R16G16B16A16_Float.</summary>
    public float[] RgbaData { get; }

    public CubeLut3D(string title, int size, Vector3 domainMin, Vector3 domainMax, float[] rgbaData)
    {
        Title = title;
        Size = size;
        DomainMin = domainMin;
        DomainMax = domainMax;
        RgbaData = rgbaData;
    }

    public Vector3 SampleNode(int rIdx, int gIdx, int bIdx)
    {
        int i = ((bIdx * Size + gIdx) * Size + rIdx) * 4;
        return new Vector3(RgbaData[i], RgbaData[i + 1], RgbaData[i + 2]);
    }

    public static CubeLut3D CreateIdentity(int size = 17)
    {
        var data = new float[size * size * size * 4];
        float denom = Math.Max(1, size - 1);
        int idx = 0;
        for (int b = 0; b < size; b++)
        {
            for (int g = 0; g < size; g++)
            {
                for (int r = 0; r < size; r++)
                {
                    data[idx++] = r / denom;
                    data[idx++] = g / denom;
                    data[idx++] = b / denom;
                    data[idx++] = 1f;
                }
            }
        }
        return new CubeLut3D("Identità", size, Vector3.Zero, Vector3.One, data);
    }
}

public static class CubeLutParser
{
    private static readonly HashSet<int> SupportedSizes = new() { 17, 33, 65 };

    public static CubeLut3D ParseFile(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"File LUT .cube non trovato: {path}", path);
        using var stream = File.OpenRead(path);
        return Parse(stream);
    }

    public static CubeLut3D Parse(Stream stream)
    {
        using var reader = new StreamReader(stream);
        string title = "LUT senza titolo";
        int size = 0;
        var domainMin = new Vector3(0f, 0f, 0f);
        var domainMax = new Vector3(1f, 1f, 1f);
        var entries = new List<float>(65 * 65 * 65 * 4);

        string? line;
        int lineNum = 0;
        while ((line = reader.ReadLine()) != null)
        {
            lineNum++;
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;

            if (trimmed.StartsWith("TITLE", StringComparison.OrdinalIgnoreCase))
            {
                title = trimmed.Length > 5 ? trimmed[5..].Trim().Trim('"') : title;
                continue;
            }
            if (trimmed.StartsWith("LUT_1D_SIZE", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("LUT 1D non supportata per la pipeline 3D Voce.");
            }
            if (trimmed.StartsWith("LUT_3D_SIZE", StringComparison.OrdinalIgnoreCase))
            {
                var parts = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out size))
                    throw new InvalidDataException($"LUT_3D_SIZE non valido alla riga {lineNum}.");
                if (!SupportedSizes.Contains(size))
                    throw new InvalidDataException($"Dimensione LUT 3D non supportata ({size}). Valori ammessi: 17, 33, 65.");
                continue;
            }
            if (trimmed.StartsWith("DOMAIN_MIN", StringComparison.OrdinalIgnoreCase))
            {
                domainMin = ParseVec3(trimmed, lineNum, "DOMAIN_MIN");
                continue;
            }
            if (trimmed.StartsWith("DOMAIN_MAX", StringComparison.OrdinalIgnoreCase))
            {
                domainMax = ParseVec3(trimmed, lineNum, "DOMAIN_MAX");
                continue;
            }

            // Tripletta RGB numerica
            var cols = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length != 3)
                throw new InvalidDataException($"Tripletta RGB malformata alla riga {lineNum}: '{trimmed}'.");

            if (!float.TryParse(cols[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float r) ||
                !float.TryParse(cols[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float g) ||
                !float.TryParse(cols[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float b))
            {
                throw new InvalidDataException($"Valori numerici non validi alla riga {lineNum}.");
            }
            if (!float.IsFinite(r) || !float.IsFinite(g) || !float.IsFinite(b))
                throw new InvalidDataException($"Valore NaN o Infinito rilevato alla riga {lineNum}. LUT rifiutata.");

            entries.Add(r);
            entries.Add(g);
            entries.Add(b);
            entries.Add(1.0f);
        }

        if (size == 0)
            throw new InvalidDataException("Direttiva LUT_3D_SIZE mancante nel file .cube.");

        if (domainMax.X <= domainMin.X || domainMax.Y <= domainMin.Y || domainMax.Z <= domainMin.Z)
            throw new InvalidDataException("Dominio LUT non valido: DOMAIN_MAX deve essere strettamente maggiore di DOMAIN_MIN.");

        int expectedFloats = size * size * size * 4;
        if (entries.Count != expectedFloats)
            throw new InvalidDataException($"Numero campioni LUT errato: trovati {entries.Count / 4}, attesi {size * size * size}.");

        return new CubeLut3D(title, size, domainMin, domainMax, entries.ToArray());
    }

    private static Vector3 ParseVec3(string line, int lineNum, string key)
    {
        var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4 ||
            !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
            !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) ||
            !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float z) ||
            !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
        {
            throw new InvalidDataException($"{key} non valido alla riga {lineNum}.");
        }
        return new Vector3(x, y, z);
    }
}
