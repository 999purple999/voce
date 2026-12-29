// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

namespace Voce.Platform;

/// <summary>
/// Seam di piattaforma estratti da VoceSessionManager/Windows per consentire una UI e un
/// backend Linux (PipeWire/OBS) senza referenziare WinRT, WASAPI, COM o D3D11.
/// I DTO sono volutamente indipendenti dal target framework Windows.
/// </summary>
public enum PlatformHotspotBand
{
    Prefer6Ghz,
    FiveGhz,
    TwoPointFourGhzExplicit,
}

public enum PlatformTransportPath
{
    None,
    UsbTethering,
    WifiHotspot,
    WifiLan,
}

public sealed record PlatformHotspotCapabilities(
    bool Supports6Ghz,
    bool Supports5Ghz,
    bool Supports24Ghz,
    bool SupportsWpa3,
    bool IsAlreadyRunning,
    string CurrentSsid = "");

public sealed record PlatformHotspotStartResult(
    bool Success,
    string AppliedBand,
    string Ssid,
    string Message,
    bool OwnedByVoce);

public sealed record PlatformHotspotStopResult(
    bool Success,
    bool StillRunning,
    string Message);

public sealed record PlatformHotspotReconcile(
    bool Running,
    bool OwnedByVoce,
    string Message);

public interface IPlatformHotspot
{
    bool IsBusy { get; }
    string DiagnosticsText { get; }

    Task<PlatformHotspotCapabilities> ProbeCapabilitiesAsync(CancellationToken ct = default);
    Task<PlatformHotspotReconcile> ReconcileAsync(CancellationToken ct = default);
    Task<PlatformHotspotStartResult> StartAsync(PlatformHotspotBand band, CancellationToken ct = default);
    Task<PlatformHotspotStopResult> StopIfOwnedAsync(CancellationToken ct = default);
}

public sealed record PlatformAudioEndpoint(string Id, string Name, bool IsVirtualCable);

public interface IPlatformAudioEndpoints
{
    IReadOnlyList<PlatformAudioEndpoint> GetRenderEndpoints();
    PlatformAudioEndpoint? FindPreferredCableInput();
    bool IsVirtualCableInstalled();
}

public sealed record PlatformAudioMeter(float RmsDbfs, float PeakDbfs, bool Clipping)
{
    public static readonly PlatformAudioMeter Silent = new(-96f, -96f, false);
}

public sealed record PlatformOutputStatus(bool IsConnected, string Message, bool DeviceLost = false);

/// <summary>
/// Uscita audio della sessione: su Windows adatta WASAPI verso CABLE Input, su Linux
/// pubblicherà un nodo PipeWire verso OBS. WriteDecodedAudio riceve PCM float mono 48 kHz
/// già decodificato da Opus.
/// </summary>
public interface IPlatformAudioOutput : IDisposable
{
    bool IsRunning { get; }
    string? ActiveDeviceId { get; }
    string? ActiveDeviceName { get; }
    PlatformAudioMeter LastMeter { get; }

    event Action<PlatformOutputStatus>? StatusChanged;

    void Start(string deviceId);
    void Stop();
    void TriggerTestTone(double frequencyHz = 440.0, int durationMs = 1500, float levelDbfs = -24f);
    void StopTestTone();
    void WriteDecodedAudio(ReadOnlySpan<float> samples);
}

public enum PlatformVideoPixelFormat
{
    Nv12,
    P010,
    Bgra32,
}

public sealed record PlatformVideoFrame(
    uint Width,
    uint Height,
    PlatformVideoPixelFormat Format,
    long PresentationTimeNs,
    ReadOnlyMemory<byte> Data,
    bool IsKeyFrame = false);

public sealed record PlatformVideoSinkTelemetry(
    long FramesPublished,
    long FramesDropped,
    uint LastEpoch,
    string LastError);

/// <summary>
/// Sink video della sessione: su Windows pubblica su SharedCameraFrameBus per Voce Camera,
/// su Linux pubblicherà su un nodo video PipeWire consumato da OBS.
/// </summary>
public interface IPlatformVideoSink : IDisposable
{
    string Name { get; }
    bool IsAvailable { get; }
    PlatformVideoSinkTelemetry Telemetry { get; }

    void PublishFrame(PlatformVideoFrame frame);
    void PublishOffline(uint epoch);
}

public interface IPlatformSecretStore
{
    byte[]? Load(string key);
    void Save(string key, ReadOnlySpan<byte> value);
    void Delete(string key);
}

public sealed record PlatformEnvironmentInfo(
    string PlatformName,
    string Architecture,
    string OsDescription,
    bool SupportsVirtualCamera,
    bool SupportsDynamicColor,
    bool IsSimulated);

public interface IPlatformEnvironment
{
    PlatformEnvironmentInfo Info { get; }
}

/// <summary>
/// Contenitore delle implementazioni di piattaforma iniettate nella sessione.
/// </summary>
public sealed record PlatformSessionServices(
    IPlatformHotspot Hotspot,
    IPlatformAudioOutput AudioOutput,
    IPlatformAudioEndpoints AudioEndpoints,
    IPlatformVideoSink VideoSink,
    IPlatformSecretStore Secrets,
    IPlatformEnvironment Environment) : IDisposable
{
    public void Dispose()
    {
        AudioOutput.Dispose();
        VideoSink.Dispose();
    }
}
