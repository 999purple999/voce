// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Diagnostics;
using Voce.Video;
using Xunit;
using Xunit.Abstractions;

namespace Voce.Tests;

public class OpenApvParityTests
{
    private readonly ITestOutputHelper _output;

    public OpenApvParityTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void OpenApv_CSharpBinding_MatchesReferenceCliDecoder_BitExact()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string sampleApv = Path.Combine(repoRoot, "docs", "test-vectors", "sample_synth_422_10.apv");
        string refDecExe = Path.Combine(repoRoot, "windows", "native", "x64", "oapv_app_dec.exe");

        Assert.True(File.Exists(sampleApv), $"Campione mancante: {sampleApv}");
        Assert.True(File.Exists(refDecExe), $"Decoder CLI mancante: {refDecExe}");

        string refYuvPath = Path.Combine(Path.GetTempPath(), $"voce_oapv_ref_{Guid.NewGuid():N}.yuv");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = refDecExe,
                Arguments = $"-i \"{sampleApv}\" -o \"{refYuvPath}\" --output-csp 0",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var proc = Process.Start(psi)!)
            {
                proc.WaitForExit(15000);
                Assert.Equal(0, proc.ExitCode);
            }

            byte[] refYuv = File.ReadAllBytes(refYuvPath);
            byte[] rawApv = File.ReadAllBytes(sampleApv);
            var aus = ApvHeaderParser.SplitRawBitstreamAus(rawApv);
            Assert.Equal(5, aus.Count);

            _output.WriteLine($"OpenAPV DLL version: {OpenApvNative.GetVersionString()}, AUs: {aus.Count}");

            using var decoder = new OpenApvDecoderWorker(threads: 2);
            using var decodedConcat = new MemoryStream(refYuv.Length);
            for (int i = 0; i < aus.Count; i++)
            {
                var frame = decoder.DecodeAccessUnit(aus[i], (ulong)i, i * 40_000_000L);
                Assert.Equal(320, frame.Width);
                Assert.Equal(240, frame.Height);
                Assert.Equal(10, frame.BitDepth);
                Assert.Equal(3, frame.Planes.Length);
                foreach (var plane in frame.Planes)
                {
                    decodedConcat.Write(plane, 0, plane.Length);
                }
            }

            byte[] csharpYuv = decodedConcat.ToArray();
            Assert.Equal(refYuv.Length, csharpYuv.Length);
            Assert.True(refYuv.AsSpan().SequenceEqual(csharpYuv), "I byte decodificati da C# oapv.dll non coincidono bit-a-bit con oapv_app_dec.exe!");

            var stats = decoder.GetTimingStats();
            _output.WriteLine($"PARITÀ BIT-A-BIT VERIFICATA ({csharpYuv.Length} byte, 5 frame). p50={stats.P50Ms:F2} ms, p95={stats.P95Ms:F2} ms, p99={stats.P99Ms:F2} ms");
        }
        finally
        {
            if (File.Exists(refYuvPath)) File.Delete(refYuvPath);
        }
    }
}
