// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Voce.Color;
using Xunit;
using Xunit.Abstractions;

namespace Voce.Tests;

public class ColorPipelineTests
{
    private readonly ITestOutputHelper _output;

    public ColorPipelineTests(ITestOutputHelper output) => _output = output;

    private static string LutsDir => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Assets", "Luts"));

    [Fact]
    public void AllEightLuts_MatchCatalogSha256_AndAreMonotonicAndFinite()
    {
        string catalogPath = Path.Combine(LutsDir, "catalog.json");
        Assert.True(File.Exists(catalogPath), $"Catalogo LUT mancante: {catalogPath}");
        using var doc = JsonDocument.Parse(File.ReadAllText(catalogPath));
        var luts = doc.RootElement.GetProperty("luts");
        Assert.Equal(8, luts.GetArrayLength());

        foreach (var item in luts.EnumerateArray())
        {
            string file = item.GetProperty("file").GetString()!;
            string expectedHash = item.GetProperty("sha256").GetString()!;
            string fullPath = Path.Combine(LutsDir, file);
            Assert.True(File.Exists(fullPath));

            string actualHash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(fullPath)));
            Assert.Equal(expectedHash, actualHash);

            var lut = CubeLutParser.ParseFile(fullPath);
            Assert.Equal(65, lut.Size);

            // Verifica monotonia della scala di grigi (0 -> 64) e assenza NaN/Inf
            float prevLum = -1f;
            for (int i = 0; i < lut.Size; i++)
            {
                var c = lut.SampleNode(i, i, i);
                Assert.True(float.IsFinite(c.X) && float.IsFinite(c.Y) && float.IsFinite(c.Z));
                float lum = 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;
                Assert.True(lum >= prevLum - 1e-5f, $"Scala di grigi non monotona in {file} a indice {i}");
                prevLum = lum;

                if (file == "argento.cube")
                {
                    Assert.Equal(c.X, c.Y, 5);
                    Assert.Equal(c.Y, c.Z, 5);
                }
            }
        }
    }

    [Fact]
    public void MalformedCube_IsRejectedBeforeGpuUpload()
    {
        string nanCube = "LUT_3D_SIZE 17\n" + string.Concat(Enumerable.Repeat("NaN 0.0 0.0\n", 17 * 17 * 17));
        using var ms1 = new MemoryStream(Encoding.ASCII.GetBytes(nanCube));
        Assert.Throws<InvalidDataException>(() => CubeLutParser.Parse(ms1));

        string badDomain = "LUT_3D_SIZE 17\nDOMAIN_MIN 1 1 1\nDOMAIN_MAX 0 0 0\n" + string.Concat(Enumerable.Repeat("0.1 0.1 0.1\n", 17 * 17 * 17));
        using var ms2 = new MemoryStream(Encoding.ASCII.GetBytes(badDomain));
        Assert.Throws<InvalidDataException>(() => CubeLutParser.Parse(ms2));

        string badCount = "LUT_3D_SIZE 17\n0.1 0.2 0.3\n";
        using var ms3 = new MemoryStream(Encoding.ASCII.GetBytes(badCount));
        Assert.Throws<InvalidDataException>(() => CubeLutParser.Parse(ms3));
    }

    [Fact]
    public void GpuPipeline_MatchesCpuTetrahedralReference_Within1CodeAt10Bit()
    {
        var neutra = CubeLutParser.ParseFile(Path.Combine(LutsDir, "neutra.cube"));
        var argento = CubeLutParser.ParseFile(Path.Combine(LutsDir, "argento.cube"));

        // 1024 campioni: rampa grigia 10-bit + campioni deterministici casuali/incarnati
        const int w = 64, h = 16;
        float[] src = new float[w * h * 4];
        var rng = new Random(42);
        for (int i = 0; i < w * h; i++)
        {
            float r, g, b;
            if (i < 1024 && i % 4 == 0)
            {
                r = g = b = i / 1023f;
            }
            else
            {
                r = (float)rng.NextDouble();
                g = (float)rng.NextDouble();
                b = (float)rng.NextDouble();
            }
            src[i * 4] = r; src[i * 4 + 1] = g; src[i * 4 + 2] = b; src[i * 4 + 3] = 1f;
        }

        using var gpu = new GpuColorPipeline(allowWarpFallback: true);
        _output.WriteLine($"GPU Color Adapter: {gpu.AdapterName}");

        var grade = new ColorGradeParams(LutIntensity: 1.0f, ExposureEv: 0.0f, Saturation: 1.0f, Bypass: false);
        gpu.UploadLut(neutra);
        float[] gpuNeutra = gpu.ProcessRgbaFloat(src, w, h, grade);

        float maxErrCodes10Bit = 0f;
        for (int i = 0; i < w * h; i++)
        {
            var inPx = new Vector3(src[i * 4], src[i * 4 + 1], src[i * 4 + 2]);
            var cpuPx = CpuColorReference.ProcessPixel(inPx, neutra, grade);
            float er = MathF.Abs(gpuNeutra[i * 4] - cpuPx.X) * 1023f;
            float eg = MathF.Abs(gpuNeutra[i * 4 + 1] - cpuPx.Y) * 1023f;
            float eb = MathF.Abs(gpuNeutra[i * 4 + 2] - cpuPx.Z) * 1023f;
            maxErrCodes10Bit = MathF.Max(maxErrCodes10Bit, MathF.Max(er, MathF.Max(eg, eb)));
        }
        _output.WriteLine($"Neutra CPU-vs-GPU max err = {maxErrCodes10Bit:F5} codici @ 10-bit");
        Assert.True(maxErrCodes10Bit <= 1.0f, $"Errore Neutra > 1 codice @ 10-bit: {maxErrCodes10Bit}");

        // Verifica Argento 100%: R == G == B esatto su GPU
        gpu.UploadLut(argento);
        float[] gpuArgento = gpu.ProcessRgbaFloat(src, w, h, grade);
        for (int i = 0; i < w * h; i++)
        {
            float r = gpuArgento[i * 4], g = gpuArgento[i * 4 + 1], b = gpuArgento[i * 4 + 2];
            Assert.True(float.IsFinite(r) && float.IsFinite(g) && float.IsFinite(b));
            Assert.True(MathF.Abs(r - g) < 1e-4f && MathF.Abs(g - b) < 1e-4f);
        }

        // Verifica intensità 0% identica a bypass tecnico
        float[] gpuZero = gpu.ProcessRgbaFloat(src, w, h, grade with { LutIntensity = 0f });
        float[] gpuBypass = gpu.ProcessRgbaFloat(src, w, h, grade with { Bypass = true });
        for (int i = 0; i < src.Length; i++)
        {
            Assert.Equal(gpuBypass[i], gpuZero[i], 5);
        }
    }
}
