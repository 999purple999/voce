// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Runtime.InteropServices;
using Voce.Platform;

namespace Voce.Linux.PipeWire;

/// <summary>
/// Implementazione simulata del verticale Linux/PipeWire: stessa interfaccia del backend
/// Windows ma senza dipendenze native. Serve a testare il contratto di sessione e il
/// prototipo UI/Avalonia; il collegamento reale a PipeWire.NET/PipeWire daemon resta il
/// passo successivo descritto in docs/linux-pipewire.md.
/// </summary>
public sealed class SimulatedPipeWireAudioOutput : IPlatformAudioOutput
{
    private readonly object _gate = new();
    private bool _disposed;
    private bool _running;
    private float[] _tone = [];
    private int _toneRemainingSamples;
    private long _framesWritten;
    private double _peak;

    public bool IsRunning { get { lock (_gate) return _running; } }
    public string? ActiveDeviceId { get; private set; }
    public string? ActiveDeviceName { get; private set; }
    public PlatformAudioMeter LastMeter { get; private set; } = PlatformAudioMeter.Silent;
    public long FramesWritten => Interlocked.Read(ref _framesWritten);
    public long BytesWritten { get; private set; }

    public event Action<PlatformOutputStatus>? StatusChanged;

    public void Start(string deviceId)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ActiveDeviceId = deviceId;
            ActiveDeviceName = "VOCE PipeWire simulated output (voce_cable_input)";
            _running = true;
        }
        StatusChanged?.Invoke(new PlatformOutputStatus(true, "Uscita PipeWire simulata avviata."));
    }

    public void Stop()
    {
        lock (_gate)
        {
            _running = false;
        }
        StatusChanged?.Invoke(new PlatformOutputStatus(false, "Uscita PipeWire simulata fermata."));
    }

    public void TriggerTestTone(double frequencyHz = 440.0, int durationMs = 1500, float levelDbfs = -24f)
    {
        lock (_gate)
        {
            int samples = (int)(48_000L * Math.Max(1, durationMs) / 1000L);
            var tone = new float[samples];
            float amplitude = MathF.Pow(10f, levelDbfs / 20f);
            for (int i = 0; i < samples; i++)
            {
                tone[i] = amplitude * MathF.Sin((float)(2.0 * Math.PI * frequencyHz * i / 48_000.0));
            }
            _tone = tone;
            _toneRemainingSamples = samples;
        }
    }

    public void StopTestTone()
    {
        lock (_gate)
        {
            _tone = [];
            _toneRemainingSamples = 0;
        }
    }

    public void WriteDecodedAudio(ReadOnlySpan<float> samples)
    {
        lock (_gate)
        {
            if (_disposed || !_running) return;
            if (_toneRemainingSamples > 0)
            {
                int n = Math.Min(_toneRemainingSamples, samples.Length);
                samples = _tone.AsSpan(_tone.Length - _toneRemainingSamples, n);
                _toneRemainingSamples -= n;
            }
            double sumSq = 0;
            double peak = 0;
            foreach (float s in samples)
            {
                sumSq += s * s;
                double abs = Math.Abs(s);
                if (abs > peak) peak = abs;
            }
            _peak = Math.Max(_peak, peak);
            float rms = samples.Length > 0 ? (float)Math.Sqrt(sumSq / samples.Length) : 0f;
            LastMeter = new PlatformAudioMeter(
                Dbfs(rms),
                Dbfs((float)peak),
                peak >= 0.999);
            Interlocked.Add(ref _framesWritten, samples.Length);
            BytesWritten += samples.Length * sizeof(float);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _running = false;
        }
    }

    private static float Dbfs(float linear) =>
        linear <= 0.000001f ? -96f : MathF.Max(-96f, 20f * MathF.Log10(linear));
}

public sealed class SimulatedPipeWireVideoSink : IPlatformVideoSink
{
    private readonly object _gate = new();
    private bool _disposed;
    private long _frames;
    private long _dropped;
    private uint _lastEpoch;
    private string _lastError = "";

    public string Name => "VOCE PipeWire simulated video sink (voce_camera)";
    public bool IsAvailable => true;
    public PlatformVideoSinkTelemetry Telemetry
    {
        get
        {
            lock (_gate)
            {
                return new PlatformVideoSinkTelemetry(_frames, _dropped, _lastEpoch, _lastError);
            }
        }
    }

    public void PublishFrame(PlatformVideoFrame frame)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                _dropped++;
                _lastError = "sink disposed";
                return;
            }
            if (frame.Data.IsEmpty || frame.Width == 0 || frame.Height == 0)
            {
                _dropped++;
                _lastError = "frame vuoto";
                return;
            }
            _frames++;
        }
    }

    public void PublishOffline(uint epoch)
    {
        lock (_gate)
        {
            _lastEpoch = epoch;
        }
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
    }
}

public sealed class LinuxHotspotUnsupported : IPlatformHotspot
{
    public bool IsBusy => false;
    public string DiagnosticsText => "Hotspot Wi-Fi non implementato nel backend simulato: usare LAN o hotspot esterno.";

    public Task<PlatformHotspotCapabilities> ProbeCapabilitiesAsync(CancellationToken ct = default) =>
        Task.FromResult(new PlatformHotspotCapabilities(false, false, false, false, false));

    public Task<PlatformHotspotReconcile> ReconcileAsync(CancellationToken ct = default) =>
        Task.FromResult(new PlatformHotspotReconcile(false, false, DiagnosticsText));

    public Task<PlatformHotspotStartResult> StartAsync(PlatformHotspotBand band, CancellationToken ct = default) =>
        Task.FromResult(new PlatformHotspotStartResult(false, "none", "", DiagnosticsText, false));

    public Task<PlatformHotspotStopResult> StopIfOwnedAsync(CancellationToken ct = default) =>
        Task.FromResult(new PlatformHotspotStopResult(true, false, DiagnosticsText));
}

public sealed class SimulatedAudioEndpoints : IPlatformAudioEndpoints
{
    public static readonly PlatformAudioEndpoint VirtualCable = new("pipewire:voce_cable_input", "VOCE PipeWire Virtual Cable (simulated)", true);

    public IReadOnlyList<PlatformAudioEndpoint> GetRenderEndpoints() => [VirtualCable];

    public PlatformAudioEndpoint? FindPreferredCableInput() => VirtualCable;

    public bool IsVirtualCableInstalled() => true;
}

public sealed class InMemorySecretStore : IPlatformSecretStore
{
    private readonly Dictionary<string, byte[]> _items = new(StringComparer.Ordinal);

    public byte[]? Load(string key) => _items.TryGetValue(key, out var value) ? value.ToArray() : null;

    public void Save(string key, ReadOnlySpan<byte> value) => _items[key] = value.ToArray();

    public void Delete(string key) => _items.Remove(key);
}

public sealed class LinuxPlatformEnvironment : IPlatformEnvironment
{
    public PlatformEnvironmentInfo Info { get; } = new(
        "Linux (PipeWire simulated)",
        RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
        RuntimeInformation.OSDescription,
        SupportsVirtualCamera: false,
        SupportsDynamicColor: false,
        IsSimulated: true);
}

public static class SimulatedLinuxPlatform
{
    public static PlatformSessionServices Create() => new(
        new LinuxHotspotUnsupported(),
        new SimulatedPipeWireAudioOutput(),
        new SimulatedAudioEndpoints(),
        new SimulatedPipeWireVideoSink(),
        new InMemorySecretStore(),
        new LinuxPlatformEnvironment());
}
