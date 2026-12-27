// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.IO;
using System.Text.Json;

namespace Voce.Desktop.Services;

public sealed class DesktopSettings
{
    // Sorgenti attive (dashboard unica OBS-style)
    public bool CameraEnabled { get; set; } = true;
    public bool ScreenEnabled { get; set; }
    public bool AudioEnabled { get; set; } = true;
    public string ObsOutputMode { get; set; } = "Auto"; // Auto, Camera, Screen, ScreenPipCamera

    // Audio
    public string? SelectedRenderEndpointId { get; set; }
    public float AudioGainDb { get; set; }
    public bool HighPassOn { get; set; } = true;
    public bool GateOn { get; set; }
    public bool CompressorOn { get; set; }
    public string SelectedNoiseMode { get; set; } = "AUTO (NPU HTP V81)";

    // Video (Camera - granulare allineato ad hardware reale telefono)
    public string SelectedLensId { get; set; } = "0";
    public int CameraWidth { get; set; } = 1920;
    public int CameraHeight { get; set; } = 1080;
    public int CameraFps { get; set; } = 60;
    public int CameraBitrateMbps { get; set; } = 16;
    public string CameraCodec { get; set; } = "HEVC_8"; // HEVC_8, HEVC_10, APV
    public string SelectedStabMode { get; set; } = "OIS Only";
    public bool FullSensor { get; set; } = true;
    public bool Oversampling { get; set; } = true;
    public bool ShowSensorOverlay { get; set; }
    public double ZoomRatio { get; set; } = 1.0;

    // Schermo (configurabile live)
    public string ScreenResolution { get; set; } = "1080p"; // 720p, 1080p, Nativo
    public int ScreenFps { get; set; } = 60;
    public int ScreenBitrateMbps { get; set; } = 10;
    public string ScreenOrientation { get; set; } = "Auto"; // Auto, Verticale, Orizzontale

    // Colore / LUT
    public string SelectedLut { get; set; } = "Neutra";
    public double LutIntensity { get; set; } = 100.0;
    public double ExposureEv { get; set; }
    public double Saturation { get; set; } = 1.0;

    // Sincronia & UI
    public int ManualSyncTrimMs { get; set; }
    public string TransportPreference { get; set; } = "Auto";
    public bool RailExpanded { get; set; } = true;
}

/// <summary>
/// Archivio persistente delle impostazioni Desktop Windows su JSON atomico
/// (%LOCALAPPDATA%\Voce\settings.json). Tollera file mancanti o corrotti senza crash.
/// </summary>
public sealed class DesktopSettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath;
    private readonly object _lock = new();

    public DesktopSettingsStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Voce", "settings.json")
            : filePath;
    }

    public string FilePath => _filePath;

    public DesktopSettings Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_filePath)) return new DesktopSettings();
                string json = File.ReadAllText(_filePath);
                var loaded = JsonSerializer.Deserialize<DesktopSettings>(json, JsonOpts) ?? new DesktopSettings();
                return Sanitize(loaded);
            }
            catch
            {
                return new DesktopSettings();
            }
        }
    }

    public void Save(DesktopSettings settings)
    {
        lock (_lock)
        {
            try
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(_filePath))!;
                Directory.CreateDirectory(dir);
                string json = JsonSerializer.Serialize(Sanitize(settings), JsonOpts);
                string tmp = _filePath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, _filePath, overwrite: true);
            }
            catch
            {
                // Non interrompere il flusso media su errore I/O locale delle preferenze.
            }
        }
    }

    private static DesktopSettings Sanitize(DesktopSettings s)
    {
        s.CameraBitrateMbps = Math.Clamp(s.CameraBitrateMbps, 4, 45);
        s.ScreenBitrateMbps = Math.Clamp(s.ScreenBitrateMbps, 4, 20);
        s.ScreenFps = s.ScreenFps <= 30 ? 30 : 60;
        s.AudioGainDb = Math.Clamp(s.AudioGainDb, -12f, 24f);
        s.ZoomRatio = Math.Clamp(s.ZoomRatio, 0.6, 5.0);
        s.LutIntensity = Math.Clamp(s.LutIntensity, 0.0, 100.0);
        s.ExposureEv = Math.Clamp(s.ExposureEv, -2.0, 2.0);
        s.Saturation = Math.Clamp(s.Saturation, 0.0, 2.0);
        s.ManualSyncTrimMs = Math.Clamp(s.ManualSyncTrimMs, -250, 250);
        if (string.IsNullOrWhiteSpace(s.SelectedLensId)) s.SelectedLensId = "0";
        if (string.IsNullOrWhiteSpace(s.ObsOutputMode)) s.ObsOutputMode = "Auto";
        if (string.IsNullOrWhiteSpace(s.SelectedLut)) s.SelectedLut = "Neutra";
        return s;
    }
}
