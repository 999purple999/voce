// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Buffers.Binary;
using System.Text.Json;

namespace Voce.Video;

public sealed record MasterColorSidecar(
    string Version,
    string Codec,
    int Width,
    int Height,
    string RationalFps,
    string Transfer,
    string Primaries,
    string Matrix,
    bool FullRange,
    bool PreLut,
    int AudioSampleRateHz,
    string AudioFormat,
    long FrameCount,
    long AudioBytes);

/// <summary>
/// Registrazione opzionale locale (disattivata per impostazione predefinita) del master APV pre-LUT
/// con audio PCM 48 kHz, timestamp monotoni e sidecar colore JSON. Nessuna ricodifica nascosta.
/// </summary>
public sealed class MasterApvRecorder : IDisposable
{
    private const long MinFreeSpaceBytes = 512L * 1024 * 1024; // 512 MB

    private FileStream? _apvStream;
    private FileStream? _pcmStream;
    private StreamWriter? _tsStream;
    private string? _basePath;
    private long _frameCount;
    private long _audioBytes;
    private bool _recording;

    public bool IsRecording => _recording;
    public long FrameCount => _frameCount;
    public long AudioBytes => _audioBytes;

    public static bool HasSufficientDiskSpace(string directory, long minimumBytes = MinFreeSpaceBytes)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(directory));
        if (string.IsNullOrEmpty(root)) return false;
        var drive = new DriveInfo(root);
        return drive.IsReady && drive.AvailableFreeSpace >= minimumBytes;
    }

    public void Start(string outputDirectory, string baseName, MasterColorSidecar initialSidecar)
    {
        if (_recording) throw new InvalidOperationException("Registrazione master già attiva.");
        Directory.CreateDirectory(outputDirectory);
        if (!HasSufficientDiskSpace(outputDirectory))
        {
            throw new IOException("Spazio su disco insufficiente (< 512 MB) per la registrazione master APV.");
        }

        _basePath = Path.Combine(outputDirectory, baseName);
        _apvStream = new FileStream(_basePath + ".apv", FileMode.Create, FileAccess.Write, FileShare.Read, 65536);
        _pcmStream = new FileStream(_basePath + ".pcm", FileMode.Create, FileAccess.Write, FileShare.Read, 65536);
        _tsStream = new StreamWriter(_basePath + ".timestamps.csv", false);
        _tsStream.WriteLine("kind,index,capture_ns,byte_length");
        _frameCount = 0;
        _audioBytes = 0;
        _recording = true;
        WriteSidecar(initialSidecar);
    }

    public void WriteVideoAccessUnit(ReadOnlySpan<byte> au, long captureNs)
    {
        if (!_recording || _apvStream is null || _tsStream is null) return;
        Span<byte> sizePrefix = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(sizePrefix, (uint)au.Length);
        _apvStream.Write(sizePrefix);
        _apvStream.Write(au);
        _tsStream.WriteLine($"V,{_frameCount},{captureNs},{au.Length}");
        _frameCount++;
    }

    public void WriteAudioPcm(ReadOnlySpan<byte> pcmBytes, long captureNs, ulong sampleIndex)
    {
        if (!_recording || _pcmStream is null || _tsStream is null) return;
        _pcmStream.Write(pcmBytes);
        _tsStream.WriteLine($"A,{sampleIndex},{captureNs},{pcmBytes.Length}");
        _audioBytes += pcmBytes.Length;
    }

    public MasterColorSidecar? Stop(MasterColorSidecar finalSidecar)
    {
        if (!_recording) return null;
        _recording = false;
        _apvStream?.Flush();
        _pcmStream?.Flush();
        _tsStream?.Flush();
        _apvStream?.Dispose();
        _pcmStream?.Dispose();
        _tsStream?.Dispose();
        _apvStream = null;
        _pcmStream = null;
        _tsStream = null;

        var completed = finalSidecar with { FrameCount = _frameCount, AudioBytes = _audioBytes };
        WriteSidecar(completed);
        return completed;
    }

    /// <summary>
    /// Rilegge il contenitore raw APV per confermare l'integrità dei frame scritti.
    /// </summary>
    public static int VerifyApvContainerReadBack(string apvPath)
    {
        var bytes = File.ReadAllBytes(apvPath);
        var aus = ApvHeaderParser.SplitRawBitstreamAus(bytes);
        int valid = 0;
        foreach (var au in aus)
        {
            if (ApvHeaderParser.TryInspectAccessUnit(au, out _, out _))
            {
                valid++;
            }
        }
        return valid;
    }

    private void WriteSidecar(MasterColorSidecar sidecar)
    {
        if (_basePath is null) return;
        var json = JsonSerializer.Serialize(sidecar, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_basePath + ".sidecar.json", json);
    }

    public void Dispose()
    {
        if (_recording)
        {
            _apvStream?.Dispose();
            _pcmStream?.Dispose();
            _tsStream?.Dispose();
            _recording = false;
        }
    }
}
