// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voce.Audio;
using Voce.Desktop.Services;
using Voce.Hotspot;
using Voce.Transport;
using Voce.Video;
using Voce.VirtualCamera;

namespace Voce.Desktop.ViewModels;

public enum VocePage
{
    Onboarding,
    Monitor,
    Schermo,
    Audio,
    Video,
    Colore,
    Rete,
    Sincronia,
    Impostazioni
}

public sealed record DiagnosticComponentRow(
    string Name,
    string StatusLabel,
    string Evidence,
    string ActionLabel,
    string ActionKey)
{
    public string AutomationName => $"{ActionLabel} {Name}";
}

public sealed class MainViewModel : ObservableObject, IDisposable
{
    public VoceSessionManager Session { get; }
    private readonly DesktopSettingsStore _settingsStore = new();
    private bool _loadingSettings;
    private readonly DispatcherTimer _uiTimer;

    private VocePage _currentPage = VocePage.Monitor; // Dashboard unica OBS-style come vista principale
    public VocePage CurrentPage
    {
        get => _currentPage;
        set
        {
            if (SetProperty(ref _currentPage, value))
            {
                OnPropertyChanged(nameof(CurrentPageTitle));
                OnPropertyChanged(nameof(IsOnboarding));
                OnPropertyChanged(nameof(IsMonitor));
                OnPropertyChanged(nameof(IsSchermo));
                OnPropertyChanged(nameof(IsAudio));
                OnPropertyChanged(nameof(IsVideo));
                OnPropertyChanged(nameof(IsColore));
                OnPropertyChanged(nameof(IsRete));
                OnPropertyChanged(nameof(IsSincronia));
                OnPropertyChanged(nameof(IsImpostazioni));
                OnPropertyChanged(nameof(ShowSidebar));
            }
        }
    }

    public string CurrentPageTitle => CurrentPage switch
    {
        VocePage.Onboarding => "DISPOSITIVI",
        VocePage.Monitor => "STUDIO",
        VocePage.Schermo => "STUDIO · SCHERMO",
        VocePage.Audio => "STUDIO · AUDIO",
        VocePage.Video => "STUDIO · VIDEO",
        VocePage.Colore => "STUDIO · COLORE",
        VocePage.Rete => "DISPOSITIVI · RETE",
        VocePage.Sincronia => "SINCRONIA",
        VocePage.Impostazioni => "IMPOSTAZIONI",
        _ => "STUDIO"
    };

    // Proprietà unificate OBS-style (RC12)
    public ObservableCollection<PhoneLensCapability> AvailableLenses { get; } = new();
    public ObservableCollection<string> AvailableResolutions { get; } = new();
    public ObservableCollection<int> AvailableFps { get; } = new();
    public ObservableCollection<string> AvailableStabModes { get; } = new();
    public ObservableCollection<string> ObsOutputModes { get; } = new() { "Auto", "Camera", "Screen", "ScreenPipCamera" };
    public ObservableCollection<string> ScreenResolutions { get; } = new() { "720p", "1080p", "Nativo" };
    public ObservableCollection<int> ScreenFpsOptions { get; } = new() { 30, 60 };
    public ObservableCollection<string> ScreenOrientations { get; } = new() { "Auto", "Verticale", "Orizzontale" };
    public ObservableCollection<string> CameraCodecs { get; } = new() { "HEVC_8", "HEVC_10", "APV" };

    private int _selectedDockTabIndex;
    public int SelectedDockTabIndex { get => _selectedDockTabIndex; set => SetProperty(ref _selectedDockTabIndex, value); }

    private bool _cameraSourceEnabled = true;
    public bool CameraSourceEnabled
    {
        get => _cameraSourceEnabled;
        set
        {
            if (SetProperty(ref _cameraSourceEnabled, value) && !_loadingSettings)
            {
                Session.SendSourceToggle("camera", value);
                SaveSettings();
            }
        }
    }

    private bool _screenSourceEnabled;
    public bool ScreenSourceEnabled
    {
        get => _screenSourceEnabled;
        set
        {
            if (SetProperty(ref _screenSourceEnabled, value) && !_loadingSettings)
            {
                Session.SendSourceToggle("screen", value);
                SaveSettings();
            }
        }
    }

    private bool _audioSourceEnabled = true;
    public bool AudioSourceEnabled
    {
        get => _audioSourceEnabled;
        set
        {
            if (SetProperty(ref _audioSourceEnabled, value) && !_loadingSettings)
            {
                Session.SendSourceToggle("audio", value);
                SaveSettings();
            }
        }
    }

    private string _selectedObsOutputMode = "Auto";
    public string SelectedObsOutputMode
    {
        get => _selectedObsOutputMode;
        set
        {
            if (SetProperty(ref _selectedObsOutputMode, value))
            {
                if (Enum.TryParse<ObsVideoOutputMode>(value, true, out var m))
                    Session.ObsOutputMode = m;
                if (!_loadingSettings) SaveSettings();
            }
        }
    }

    private PhoneLensCapability? _selectedLensCap;
    public PhoneLensCapability? SelectedLensCap
    {
        get => _selectedLensCap;
        set
        {
            if (SetProperty(ref _selectedLensCap, value) && value is not null)
            {
                RefreshCapabilityFilters(value);
                if (!_loadingSettings) { PushCameraConfigLive(); SaveSettings(); }
            }
        }
    }

    private string _cameraResolution = "1080p";
    public string CameraResolution
    {
        get => _cameraResolution;
        set
        {
            if (SetProperty(ref _cameraResolution, value))
            {
                if (_selectedLensCap is not null)
                {
                    AvailableFps.Clear();
                    foreach (var f in _selectedLensCap.GetSupportedFps(value)) AvailableFps.Add(f);
                    if (!AvailableFps.Contains(_cameraFps)) CameraFps = AvailableFps.LastOrDefault(30);
                }
                if (!_loadingSettings) { PushCameraConfigLive(); SaveSettings(); }
            }
        }
    }

    private int _cameraFps = 60;
    public int CameraFps
    {
        get => _cameraFps;
        set
        {
            if (SetProperty(ref _cameraFps, value) && !_loadingSettings) { PushCameraConfigLive(); SaveSettings(); }
        }
    }

    private int _cameraBitrateMbps = 16;
    public int CameraBitrateMbps
    {
        get => _cameraBitrateMbps;
        set
        {
            if (SetProperty(ref _cameraBitrateMbps, Math.Clamp(value, 4, 45)) && !_loadingSettings) { PushCameraConfigLive(); SaveSettings(); }
        }
    }

    private string _cameraCodec = "HEVC_8";
    public string CameraCodec
    {
        get => _cameraCodec;
        set
        {
            if (SetProperty(ref _cameraCodec, value) && !_loadingSettings) { PushCameraConfigLive(); SaveSettings(); }
        }
    }

    private string _screenResolution = "1080p";
    public string ScreenResolution
    {
        get => _screenResolution;
        set
        {
            if (SetProperty(ref _screenResolution, value) && !_loadingSettings) { PushScreenConfigLive(); SaveSettings(); }
        }
    }

    private int _screenFps = 60;
    public int ScreenFps
    {
        get => _screenFps;
        set
        {
            if (SetProperty(ref _screenFps, value <= 30 ? 30 : 60) && !_loadingSettings) { PushScreenConfigLive(); SaveSettings(); }
        }
    }

    private int _screenBitrateMbps = 10;
    public int ScreenBitrateMbps
    {
        get => _screenBitrateMbps;
        set
        {
            if (SetProperty(ref _screenBitrateMbps, Math.Clamp(value, 4, 20)) && !_loadingSettings) { PushScreenConfigLive(); SaveSettings(); }
        }
    }

    private string _screenOrientation = "Auto";
    public string ScreenOrientation
    {
        get => _screenOrientation;
        set
        {
            if (SetProperty(ref _screenOrientation, value) && !_loadingSettings) { PushScreenConfigLive(); SaveSettings(); }
        }
    }

    private WriteableBitmap? _screenPreviewBitmap;
    public WriteableBitmap? ScreenPreviewBitmap
    {
        get => _screenPreviewBitmap;
        set
        {
            if (SetProperty(ref _screenPreviewBitmap, value))
                OnPropertyChanged(nameof(HasScreenPreviewFrame));
        }
    }
    public bool HasScreenPreviewFrame => _screenPreviewBitmap is not null;
    public bool ShowDualPreview => HasPreviewFrame && HasScreenPreviewFrame;
    public string DualStreamStatusText =>
        $"CAM {(Session.CameraTrackActive ? $"{Session.MeasuredVideoFps:0.0} fps" : "OFF")} · " +
        $"SCHERMO {(Session.ScreenTrackActive ? $"{Session.ScreenVideoFps:0.0} fps" : "OFF")} · " +
        $"NACK {Session.VideoNackRequestsSent}";

    private void RefreshCapabilityFilters(PhoneLensCapability lens)
    {
        AvailableResolutions.Clear();
        foreach (var r in lens.GetSupportedResolutions()) AvailableResolutions.Add(r);
        if (!AvailableResolutions.Contains(_cameraResolution))
            _cameraResolution = AvailableResolutions.Last();
        OnPropertyChanged(nameof(CameraResolution));

        AvailableFps.Clear();
        foreach (var f in lens.GetSupportedFps(_cameraResolution)) AvailableFps.Add(f);
        if (!AvailableFps.Contains(_cameraFps))
            _cameraFps = AvailableFps.Last();
        OnPropertyChanged(nameof(CameraFps));

        AvailableStabModes.Clear();
        foreach (var s in lens.GetSupportedStabilizationModes()) AvailableStabModes.Add(s);
        if (!AvailableStabModes.Contains(_selectedStabMode))
            _selectedStabMode = AvailableStabModes.First();
        OnPropertyChanged(nameof(SelectedStabMode));
    }

    private void PushCameraConfigLive()
    {
        var (w, h) = PhoneLensCapability.ResolutionToSize(_cameraResolution);
        Session.SendCameraConfig(new
        {
            lensId = _selectedLensCap?.CameraId ?? "0",
            width = w,
            height = h,
            fps = _cameraFps,
            bitrateMbps = _cameraBitrateMbps,
            codec = _cameraCodec,
            stabilization = _selectedStabMode,
            fullSensor = _fullSensor,
            aspectRatio = _selectedAspect,
            zoom = _zoomRatio
        });
    }

    private void PushScreenConfigLive()
    {
        Session.SendScreenConfig(new
        {
            resolution = _screenResolution,
            fps = _screenFps,
            bitrateMbps = _screenBitrateMbps,
            orientation = _screenOrientation
        });
    }

    private void LoadSettings()
    {
        _loadingSettings = true;
        try
        {
            var s = _settingsStore.Load();
            _cameraSourceEnabled = s.CameraEnabled;
            _screenSourceEnabled = s.ScreenEnabled;
            _audioSourceEnabled = s.AudioEnabled;
            _selectedObsOutputMode = s.ObsOutputMode;
            if (Enum.TryParse<ObsVideoOutputMode>(s.ObsOutputMode, true, out var om)) Session.ObsOutputMode = om;
            _audioGainDb = s.AudioGainDb;
            _highPassOn = s.HighPassOn;
            _gateOn = s.GateOn;
            _compressorOn = s.CompressorOn;
            _selectedNoiseMode = s.SelectedNoiseMode;
            _cameraResolution = PhoneLensCapability.SizeToResolution(s.CameraWidth);
            _cameraFps = s.CameraFps;
            _cameraBitrateMbps = s.CameraBitrateMbps;
            _cameraCodec = s.CameraCodec;
            _selectedStabMode = s.SelectedStabMode;
            _fullSensor = s.FullSensor;
            _oversampling = s.Oversampling;
            _showSensorOverlay = s.ShowSensorOverlay;
            _zoomRatio = s.ZoomRatio;
            _screenResolution = s.ScreenResolution;
            _screenFps = s.ScreenFps;
            _screenBitrateMbps = s.ScreenBitrateMbps;
            _screenOrientation = s.ScreenOrientation;
            _selectedLut = s.SelectedLut;
            _lutIntensity = s.LutIntensity;
            _exposureEv = s.ExposureEv;
            _saturation = s.Saturation;
            _manualSyncTrimMs = s.ManualSyncTrimMs;
            _railExpanded = s.RailExpanded;
            if (Enum.TryParse<TransportPreference>(s.TransportPreference, true, out var tp))
                Session.SetTransportPreference(tp);

            AvailableLenses.Clear();
            foreach (var l in Session.PhoneLenses) AvailableLenses.Add(l);
            _selectedLensCap = AvailableLenses.FirstOrDefault(l => l.CameraId == s.SelectedLensId) ?? AvailableLenses.FirstOrDefault();
            if (_selectedLensCap is not null) RefreshCapabilityFilters(_selectedLensCap);
        }
        finally
        {
            _loadingSettings = false;
        }
    }

    private void SaveSettings()
    {
        var (w, h) = PhoneLensCapability.ResolutionToSize(_cameraResolution);
        _settingsStore.Save(new DesktopSettings
        {
            CameraEnabled = _cameraSourceEnabled,
            ScreenEnabled = _screenSourceEnabled,
            AudioEnabled = _audioSourceEnabled,
            ObsOutputMode = _selectedObsOutputMode,
            SelectedRenderEndpointId = _selectedRenderEndpoint?.Id,
            AudioGainDb = _audioGainDb,
            HighPassOn = _highPassOn,
            GateOn = _gateOn,
            CompressorOn = _compressorOn,
            SelectedNoiseMode = _selectedNoiseMode,
            SelectedLensId = _selectedLensCap?.CameraId ?? "0",
            CameraWidth = w,
            CameraHeight = h,
            CameraFps = _cameraFps,
            CameraBitrateMbps = _cameraBitrateMbps,
            CameraCodec = _cameraCodec,
            SelectedStabMode = _selectedStabMode,
            FullSensor = _fullSensor,
            Oversampling = _oversampling,
            ShowSensorOverlay = _showSensorOverlay,
            ZoomRatio = _zoomRatio,
            ScreenResolution = _screenResolution,
            ScreenFps = _screenFps,
            ScreenBitrateMbps = _screenBitrateMbps,
            ScreenOrientation = _screenOrientation,
            SelectedLut = _selectedLut,
            LutIntensity = _lutIntensity,
            ExposureEv = _exposureEv,
            Saturation = _saturation,
            ManualSyncTrimMs = _manualSyncTrimMs,
            TransportPreference = Session.TransportPreference.ToString(),
            RailExpanded = _railExpanded
        });
    }

    public bool ShowSidebar => true;
    public bool IsOnboarding => CurrentPage == VocePage.Onboarding;
    public bool IsMonitor => CurrentPage == VocePage.Monitor;
    public bool IsSchermo => CurrentPage == VocePage.Schermo;
    public bool IsAudio => CurrentPage == VocePage.Audio;
    public bool IsVideo => CurrentPage == VocePage.Video;
    public bool IsColore => CurrentPage == VocePage.Colore;
    public bool IsRete => CurrentPage == VocePage.Rete;
    public bool IsSincronia => CurrentPage == VocePage.Sincronia;
    public bool IsImpostazioni => CurrentPage == VocePage.Impostazioni;

    // Stato globale reale (ZERO valori hardcoded!)
    public string StatusBadgeText => Session.State switch
    {
        VoceSessionState.Idle => "DISCONNESSO",
        VoceSessionState.Initializing => "INIZIALIZZAZIONE",
        VoceSessionState.HotspotStarting => "AVVIO HOTSPOT",
        VoceSessionState.HotspotReady => "HOTSPOT ATTIVO",
        VoceSessionState.ReceiverListening => "RICEVITORE ATTIVO",
        VoceSessionState.WaitingForPhone => "ATTESA TELEFONO",
        VoceSessionState.Pairing => "ABBINAMENTO",
        VoceSessionState.Authenticating => "AUTENTICAZIONE",
        VoceSessionState.Negotiating => "NEGOZIAZIONE",
        VoceSessionState.Connected or VoceSessionState.Ready => "CONNESSO",
        VoceSessionState.StreamingAudio or VoceSessionState.StreamingVideo or VoceSessionState.StreamingAv => "IN DIRETTA",
        VoceSessionState.Reconnecting => "RICONNESSIONE",
        VoceSessionState.Stopping => "ARRESTO",
        VoceSessionState.Error => "ERRORE",
        _ => "DISCONNESSO"
    };

    public bool IsConnected => Session.State is VoceSessionState.Connected or VoceSessionState.Ready
        or VoceSessionState.StreamingAudio or VoceSessionState.StreamingVideo or VoceSessionState.StreamingAv;

    public bool HasQrVisible => Session.CurrentQrPng is { Length: > 0 } && !IsConnected;
    public bool HasHotspotError => Session.State == VoceSessionState.Error && !string.IsNullOrEmpty(Session.LastError);
    public bool IsHotspotBusy => Session.IsHotspotBusy || Session.State is VoceSessionState.HotspotStarting or VoceSessionState.Initializing;
    public bool CanClickGlobalHotspot => !IsHotspotBusy;
    public string GlobalHotspotButtonText => IsHotspotBusy
        ? "AVVIO…"
        : (Session.ActiveHotspot is not null ? "HOTSPOT ON" : "CREA HOTSPOT");
    public bool CanShowGlobalQrButton => HasQrVisible || HasHotspotError || Session.ActiveHotspot is not null;
    public string HotspotDiagnosticsText => Session.HotspotDiagnosticsText;

    private bool _isQrDrawerOpen;
    public bool IsQrDrawerOpen
    {
        get => _isQrDrawerOpen;
        set => SetProperty(ref _isQrDrawerOpen, value);
    }

    // Sorgente attiva e pagina SCHERMO (RC7)
    public string ActiveVideoSourceLabel => Session.ActiveVideoSource switch
    {
        "SCREEN" => "Schermo",
        "CAMERA" => "Camera",
        _ => MediaActive ? "Solo Audio" : "Nessuna"
    };
    public string ScreenConsentBanner => Session.ScreenConsentDetail;
    public string ScreenConsentStateLabel => Session.ScreenConsentState switch
    {
        "awaiting_consent" => "In attesa di consenso su Android",
        "preparing" => "Preparazione MediaProjection",
        "live" => "Condivisione attiva",
        "denied" => "Consenso rifiutato",
        "revoked" => "Interrotta dal sistema",
        "stopped" => "Arrestata",
        _ => "Pronto"
    };
    public string ScreenFormatSummary =>
        Session.ActiveVideoWidth > 0 && Session.ActiveVideoHeight > 0
            ? $"{Session.ActiveVideoWidth}×{Session.ActiveVideoHeight} · rot {Session.ActiveVideoRotationDeg}° · SDR Rec.709 (LUT off)"
            : "SDR Rec.709 · LUT Log disattivata automaticamente";
    public string ScreenObsSourceLabel => "Voce Camera (Windows Virtual Camera) — modalità Schermo";

    private string _selectedScreenPreset = "Schermo 1080p60 · 10 Mbps";
    public string SelectedScreenPreset
    {
        get => _selectedScreenPreset;
        set => SetProperty(ref _selectedScreenPreset, value);
    }

    private bool _screenIncludeAudio = true;
    public bool ScreenIncludeAudio
    {
        get => _screenIncludeAudio;
        set => SetProperty(ref _screenIncludeAudio, value);
    }

    public string SetupStepMessage => Session.SetupStepMessage;
    public int SetupStep => Session.SetupStep;
    public string ErrorText => Session.LastError ?? "";
    public string ErrorSolution => Session.LastErrorSolution ?? "";
    public string PairedPhoneName => Session.PairedPhoneName;
    public string ActiveNetworkMode => Session.ActiveNetworkMode;
    public string ActiveBandLabel => Session.ActiveBandLabel;
    public string ActiveSsid => Session.ActiveHotspot?.Ssid ?? (Session.CurrentQr?.Security == "LAN" ? "Rete Wi-Fi locale" : "—");
    public string ActiveIp => string.IsNullOrEmpty(Session.Server.BoundIp) ? "—" : Session.Server.BoundIp;
    public string ActivePort => Session.Server.BoundPort > 0 ? Session.Server.BoundPort.ToString() : "—";
    public string ActivePasswordMasked => _showPassword ? (Session.ActiveHotspot?.Passphrase ?? "—") : (Session.ActiveHotspot is null ? "—" : "••••••••••••••••");
    public string AdapterName => _adapterSummary;
    public string HotspotStateLabel => Session.ActiveHotspot is not null ? "attivo" : "non attivo";
    public string ReceiverStateLabel => Session.Server.IsListening ? $"attivo (UDP {Session.Server.BoundPort})" : "non avviato";

    public bool MediaActive => Session.State is VoceSessionState.StreamingAudio or VoceSessionState.StreamingVideo or VoceSessionState.StreamingAv;
    public string VideoCodecText => Session.MeasuredVideoFps > 0 ? $"{Session.ActiveVideoCodecLabel} · {VideoFpsText}" : Session.ActiveVideoCodecLabel;
    public string VideoFormatText => Session.ActiveVideoFormatLabel;
    public string VideoFpsText => Session.MeasuredVideoFps > 0 ? $"{Session.MeasuredVideoFps:0.0} fps" : "—";
    public string VideoBitrateText => Session.MeasuredVideoKbps > 0 ? $"{Session.MeasuredVideoKbps / 1000.0:0.0} Mbps" : "—";
    public string VideoDiagnosticsText =>
        $"CAM {Session.PhoneCamFrames} - ENC {Session.PhoneEncFrames} ({Session.PhoneEncoderName}/{(Session.PhoneEncoderHw ? "HW" : "SW")}) - TX {Session.PhoneTxFrames}f/{Session.PhoneTxPackets}p - retx {Session.PhoneRetxPackets} - EGL {Session.PhoneEglFrames} - " +
        $"RX {Session.VideoPacketsReceived}p - {VideoBitrateText} - ovf {Session.VideoQueueOverflows} - ageDrop {Session.VideoStaleAgeDrops} - qd {Session.VideoQueueDepthPackets} - gap {Session.VideoSeqGaps} - idr {Session.IdrRequestsSent} - nack {Session.VideoNackRequestsSent} - " +
        $"SRTP a/t/m/u={Session.SrtpDroppedReplayOrAuth}/{Session.SrtpDroppedWrongSender}/{Session.SrtpDroppedMalformed}/{Session.SrtpDroppedUnauthenticated} - " +
        $"AU {Session.CompleteVideoFrames}/{Session.IncompleteVideoFrames} to {Session.VideoReorderTimeouts} disc {Session.VideoDiscardedUntilIdrCount} ooo {Session.VideoOutOfOrderRecovered} dup {Session.VideoDuplicatesDropped} - " +
        $"DEC {Session.VideoDecodedFrames} ({Session.MeasuredVideoFps:0.0} fps, {Session.DecoderBitstreamSummary}, {Session.LastVideoDecodeMs:0.0} ms [copy {Session.LastDecoderCopyMs:0.0}/conv {Session.LastDecoderConvertMs:0.0}/lut {Session.LastLutMs:0.0}/pub {Session.LastPublishMs:0.0}]) - " +
        $"p95={Session.VideoInterFrameP95Ms:0.0} ms - stall>50ms={Session.VideoDropoutsOver50Ms} - PREV {PreviewMeasuredFps:0.0} fps - " +
        $"PUB {Session.VideoPublishedUniqueFrames} ({Session.VideoPublishFps:0.0} fps) - rot {Session.EffectiveVideoRotationDeg} - src {Session.CameraSourceBitDepth}b {Session.CameraColorCurve} - phoneGrade={(Session.PhoneAppliedColorGrade ? "ON" : "OFF")} - {Session.ActiveColorSpaceLabel}";
    public string RotateButtonText => $"RUOTA 90° ({Session.EffectiveVideoRotationDeg}°)";
    public double PreviewMeasuredFps { get; private set; }
    private long _previewFpsWindowFrames;
    private long _previewFpsWindowStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
    public string ObsConsumerDiagnosticsText
    {
        get
        {
            var t = Session.LastObsConsumerTelemetry;
            if (t.ReadCount <= 0) return "OBS / FrameServer: nessun consumatore attivo sul bus";
            string up = t.Upscaled != 0 ? " · UPSCALED" : "";
            return $"OBS / FrameServer: {t.Width}×{t.Height} · {t.Fps:0.0} fps · unici {t.UniqueFrames} · dup {t.DuplicateFrames} · fallback {t.FallbackFrames}{up}";
        }
    }
    public string AudioCodecText => Session.MeasuredOpusKbps > 0 ? "OPUS Dual Mono" : "—";
    public string OpusDecodedMeterText
    {
        get
        {
            var m = Session.LastOpusDecodedMeter;
            return $"Opus decode RMS {m.RmsDbfs:0.0} dBFS | PK {m.PeakDbfs:0.0} dBFS";
        }
    }
    public string AudioBitrateText => Session.MeasuredOpusKbps > 0 ? $"{Session.MeasuredOpusKbps:0.0} kbps" : "—";
    public string AudioLatencyText => Session.MeasuredOpusDecodeMs > 0 ? $"{Session.MeasuredOpusDecodeMs:0.00} ms" : "—";
    public string AudioBackendText => Session.VerifiedAudioBackend;
    public string AudioOutputText => Session.AudioOutput.IsRunning ? $"{Session.AudioOutput.ActiveDeviceName}" : "Non avviato";
    public string VirtualCameraText => Session.VirtualCameraStatusText;
    public string WifiStatusText => Session.WifiFreqMhz > 0 ? $"{Session.WifiFreqMhz} MHz · {Session.WifiStd}" : ActiveBandLabel;

    public string RmsPeakText
    {
        get
        {
            var m = Session.AudioOutput.LastMeter;
            return $"RMS {m.RmsDbfs:0.0} dBFS  |  PK {m.PeakDbfs:0.0} dBFS";
        }
    }

    public double PacketLossPct => Session.JitterBuffer.GetStats().LossPercent;
    public double JitterMs => Session.JitterBuffer.GetStats().JitterMs;
    public double BufferMs => Session.JitterBuffer.GetStats().CurrentBufferMs;
    public string NetworkStatsSummary => $"loss {PacketLossPct:0.0}% · jitter {JitterMs:0.0} ms · buf {BufferMs:0.0} ms";

    private string _qrCountdown = "—";
    public string QrCountdown { get => _qrCountdown; set => SetProperty(ref _qrCountdown, value); }

    private BitmapImage? _qrImage;
    public BitmapImage? QrImage { get => _qrImage; set => SetProperty(ref _qrImage, value); }

    private WriteableBitmap? _previewBitmap;
    public WriteableBitmap? PreviewBitmap
    {
        get => _previewBitmap;
        set
        {
            if (SetProperty(ref _previewBitmap, value))
                OnPropertyChanged(nameof(HasPreviewFrame));
        }
    }
    public bool HasPreviewFrame => _previewBitmap is not null;

    private bool _showPassword;
    public bool ShowPassword
    {
        get => _showPassword;
        set
        {
            if (SetProperty(ref _showPassword, value))
                OnPropertyChanged(nameof(ActivePasswordMasked));
        }
    }

    private string _adapterSummary = "Rilevamento scheda Wi-Fi...";

    // Endpoint audio WASAPI reali
    public ObservableCollection<AudioEndpointInfo> RenderEndpoints { get; } = new();
    private sealed record PreviewFrameData(byte[] Bgra, int Width, int Height, long Generation);
    public string BuildInfoText => BuildInfo.BuildSummaryText;
    public string SyncStatusLabel => Session.ClockAligner.IsInitialized ? "SINCRONIA ATTIVA" : "SINCRONIZZAZIONE IN CORSO";
    private int _previewPending;
    private long _previewGeneration = 1;
    private byte[] _previewBufA = [];
    private byte[] _previewBufB = [];
    private int _previewWriteSlot;
    private PreviewFrameData? _latestPreview;

    private AudioEndpointInfo? _selectedRenderEndpoint;
    public AudioEndpointInfo? SelectedRenderEndpoint
    {
        get => _selectedRenderEndpoint;
        set
        {
            if (SetProperty(ref _selectedRenderEndpoint, value))
            {
                Session.SelectedRenderEndpointId = value?.Id;
                if (value is not null && Session.AudioOutput.IsRunning)
                {
                    try { Session.EnsureAudioOutputStarted(value.Id); }
                    catch (Exception ex) { AudioStatusBanner = $"Cambio endpoint fallito: {ex.Message}"; }
                }
            }
        }
    }

    private string _audioStatusBanner = "Premi TEST TONO per verificare VB-CABLE (CABLE Input → CABLE Output).";
    public string AudioStatusBanner { get => _audioStatusBanner; set => SetProperty(ref _audioStatusBanner, value); }

    // Parametri Audio DSP / OPUS / RNNoise
    private float _audioGainDb;
    public float AudioGainDb { get => _audioGainDb; set { if (SetProperty(ref _audioGainDb, value)) Session.SendAudioConfig(new { gainDb = value }); } }

    private bool _highPassOn = true;
    public bool HighPassOn { get => _highPassOn; set { if (SetProperty(ref _highPassOn, value)) Session.SendAudioConfig(new { highPassEnabled = value }); } }

    private bool _gateOn;
    public bool GateOn { get => _gateOn; set { if (SetProperty(ref _gateOn, value)) Session.SendAudioConfig(new { gateEnabled = value }); } }

    private bool _compressorOn;
    public bool CompressorOn { get => _compressorOn; set { if (SetProperty(ref _compressorOn, value)) Session.SendAudioConfig(new { compressorEnabled = value }); } }

    private string _selectedNoiseMode = "AUTO (NPU HTP V81)";
    public string SelectedNoiseMode { get => _selectedNoiseMode; set { if (SetProperty(ref _selectedNoiseMode, value)) Session.SendAudioConfig(new { noiseMode = value }); } }

    private string _selectedAudioPreset = "Studio";
    public string SelectedAudioPreset { get => _selectedAudioPreset; set => SetProperty(ref _selectedAudioPreset, value); }

    // Parametri Video & Stabilizzazione
    private bool _fullSensor = true;
    public bool FullSensor { get => _fullSensor; set { if (SetProperty(ref _fullSensor, value)) Session.SendCameraCommand("fullSensor", value); } }

    private bool _oversampling = true;
    public bool Oversampling { get => _oversampling; set { if (SetProperty(ref _oversampling, value)) Session.SendCameraCommand("oversampling", value); } }

    private bool _showSensorOverlay = true;
    public bool ShowSensorOverlay { get => _showSensorOverlay; set => SetProperty(ref _showSensorOverlay, value); }

    private bool _torchOn;
    public bool TorchOn { get => _torchOn; set { if (SetProperty(ref _torchOn, value)) Session.SendCameraCommand("torch", value); } }

    private double _zoomRatio = 1.0;
    public double ZoomRatio { get => _zoomRatio; set { if (SetProperty(ref _zoomRatio, value)) Session.SendCameraCommand("zoom", value); } }

    private string _selectedVideoPreset = "Studio HEVC 60 · 16 Mbps";
    public string SelectedVideoPreset
    {
        get => _selectedVideoPreset;
        set
        {
            if (SetProperty(ref _selectedVideoPreset, value))
            {
                string id = value switch
                {
                    "UHD HEVC 30 · 24 Mbps" => "uhd_hevc_4k30",
                    "UHD HEVC 60 · 35 Mbps" => "uhd_hevc_4k60",
                    "APV Studio 60 · 4:2:2 10-bit" => "studio_60",
                    "APV UHD 30 · 4:2:2 10-bit" => "uhd_30",
                    _ => "studio_hevc_1080p60"
                };
                Session.SendCameraCommand("preset", id);
            }
        }
    }

    private string _selectedLens = "0 (Principale)";
    public string SelectedLens
    {
        get => _selectedLens;
        set
        {
            if (SetProperty(ref _selectedLens, value))
            {
                string lensId = value.Split(' ')[0];
                Session.SendCameraCommand("lens", lensId);
            }
        }
    }

    private string _selectedStabMode = "OIS Only";
    public string SelectedStabMode { get => _selectedStabMode; set { if (SetProperty(ref _selectedStabMode, value)) Session.SendCameraCommand("stabilization", value); } }

    private string _selectedAspect = "Full Sensor / Open Gate";
    public string SelectedAspect { get => _selectedAspect; set { if (SetProperty(ref _selectedAspect, value)) Session.SendCameraCommand("aspect", value); } }

    // Parametri Colore / LUT
    public ObservableCollection<string> LutNames { get; } = new()
    {
        "Neutra", "Pelle", "Ambra", "Notte", "Argento", "Porcellana", "Bosco", "Palco"
    };
    private string _selectedLut = "Neutra";
    public string SelectedLut
    {
        get => _selectedLut;
        set
        {
            if (SetProperty(ref _selectedLut, value))
            {
                ApplyLocalColorGrade();
                Session.SendColorConfig(new { lutId = value.ToLowerInvariant(), intensity = _lutIntensity / 100.0 });
            }
        }
    }

    private double _lutIntensity = 100.0;
    public double LutIntensity
    {
        get => _lutIntensity;
        set
        {
            if (SetProperty(ref _lutIntensity, value))
            {
                ApplyLocalColorGrade();
                Session.SendColorConfig(new { lutId = _selectedLut.ToLowerInvariant(), intensity = value / 100.0 });
            }
        }
    }

    private double _exposureEv;
    public double ExposureEv
    {
        get => _exposureEv;
        set
        {
            if (SetProperty(ref _exposureEv, value))
            {
                ApplyLocalColorGrade();
                Session.SendColorConfig(new { exposureEv = value });
            }
        }
    }

    private double _saturation = 1.0;
    public double Saturation
    {
        get => _saturation;
        set
        {
            if (SetProperty(ref _saturation, value))
            {
                ApplyLocalColorGrade();
                Session.SendColorConfig(new { saturation = value });
            }
        }
    }

    private void ApplyLocalColorGrade()
    {
        bool isNeutral = string.Equals(_selectedLut, "Neutra", StringComparison.OrdinalIgnoreCase);
        bool bypass = (isNeutral || _lutIntensity <= 0.001) && Math.Abs(_exposureEv) < 0.001 && Math.Abs(_saturation - 1.0) < 0.001;
        if (bypass)
        {
            Session.ConfigureColorGrade(null, new Voce.Color.ColorGradeParams(0f, 0f, 1f, Bypass: true));
            return;
        }
        try
        {
            string file = $"{_selectedLut.ToLowerInvariant()}.cube";
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Luts", file);
            Voce.Color.CubeLut3D? lut = File.Exists(path) ? Voce.Color.CubeLutParser.ParseFile(path) : null;
            Session.ConfigureColorGrade(lut, new Voce.Color.ColorGradeParams(
                (float)(_lutIntensity / 100.0),
                (float)_exposureEv,
                (float)_saturation,
                Bypass: false));
        }
        catch (Exception ex)
        {
            DiagnosticsSummary = $"Errore caricamento LUT '{_selectedLut}': {ex.Message}";
        }
    }

    private double _splitPosition = 0.5;
    public double SplitPosition { get => _splitPosition; set => SetProperty(ref _splitPosition, value); }

    // Sincronia
    private int _manualSyncTrimMs;
    public int ManualSyncTrimMs
    {
        get => _manualSyncTrimMs;
        set
        {
            if (SetProperty(ref _manualSyncTrimMs, value))
                Session.SyncScheduler.SetManualTrimMs(value, 0);
        }
    }
    public string SyncSummaryText
    {
        get
        {
            var s = Session.SyncScheduler.GetSnapshot(Voce.Sync.QpcClock.NowNs());
            double bufMs = Session.SyncScheduler.ComputeDesiredAudioBufferMs();
            return $"Delay D: {s.CommonDelayNs / 1_000_000.0:0.0} ms · Audio buf: {bufMs:0.0} ms · Skew: {s.MeasuredAvSkewMs:+0.0;-0.0;0.0} ms · Opus LA: {s.OpusLookaheadNs / 1_000_000.0:0.00} ms · Drift: {s.DriftPpm:0.0} ppm";
        }
    }

    // Impostazioni & diagnostica
    private string _diagnosticsSummary = "Pronto.";
    public string DiagnosticsSummary { get => _diagnosticsSummary; set => SetProperty(ref _diagnosticsSummary, value); }

    public ObservableCollection<DiagnosticLogEntry> Logs => Session.Log.Entries;

    // Comandi reali
    public ObservableCollection<TrustedPeerRecord> TrustedPeers { get; } = new();
    public ObservableCollection<DiagnosticComponentRow> DiagnosticRows { get; } = new();

    public bool IsRailExpanded => _railExpanded;
    public bool IsDisconnected => !IsConnected;
    public bool IsConnectedOverlayVisible => IsConnected && ShowSensorOverlay;
    public string LastCommandStatusText => Session.LastCommandStatus;

    private bool _railExpanded = true;
    public bool RailExpanded
    {
        get => _railExpanded;
        set
        {
            if (SetProperty(ref _railExpanded, value))
            {
                OnPropertyChanged(nameof(RailWidth));
                OnPropertyChanged(nameof(IsRailExpanded));
            }
        }
    }
    public GridLength RailWidth => new(_railExpanded ? 176.0 : 56.0);

    public string UsbStatusText => Session.Server.IsAuthenticated && Session.ActiveNetworkMode == "USB-C"
        ? "USB-C connesso · sessione autenticata"
        : Session.UsbDiscovery.Snapshot.StatusMessageIt + " " + Session.LastUsbSearchStatus;
    public bool HasUsbPairingCode => !string.IsNullOrEmpty(Session.PendingUsbPairingCode);
    public string PendingUsbPairingCode => Session.PendingUsbPairingCode ?? "";
    public string PendingUsbPeerName => Session.PendingUsbPeer?.Name ?? "";
    public string ActiveTransportBadge => Session.Server.IsAuthenticated
        ? (Session.ActiveNetworkMode == "USB-C" ? "USB-C" : Session.ActiveNetworkMode)
        : (Session.UsbDiscovery.Snapshot.Status == UsbPathStatus.PeerDiscovered ? "USB pronto" : "Offline");

    public string PcHostName => Environment.MachineName;

    public RelayCommand ToggleRailCommand { get; }
    public RelayCommand SetTransportAutoCommand { get; }
    public RelayCommand SetTransportUsbCommand { get; }
    public RelayCommand SetTransportWifiCommand { get; }
    public RelayCommand SearchUsbNowCommand { get; }
    public RelayCommand ConfirmUsbPairingCommand { get; }
    public RelayCommand RejectUsbPairingCommand { get; }
    public RelayCommand ForgetPeerCommand { get; }
    public RelayCommand RunDiagActionCommand { get; }

    public RelayCommand NavigateCommand { get; }
    public AsyncRelayCommand CreateHotspotCommand { get; }
    public RelayCommand GlobalHotspotActionCommand { get; }
    public RelayCommand ToggleGlobalQrDrawerCommand { get; }
    public RelayCommand CloseQrDrawerCommand { get; }
    public RelayCommand StartScreenShareCommand { get; }
    public RelayCommand StopScreenShareCommand { get; }
    public AsyncRelayCommand UseExistingLanCommand { get; }
    public RelayCommand RegenerateQrCommand { get; }
    public AsyncRelayCommand StopHotspotCommand { get; }
    public AsyncRelayCommand TestToneCommand { get; }
    public RelayCommand OpenHotspotSettingsCommand { get; }
    public RelayCommand ToggleMuteCommand { get; }
    public RelayCommand TogglePauseVideoCommand { get; }
    public RelayCommand ToggleTorchCommand { get; }
    public RelayCommand ToggleBlackScreenCommand { get; }
    public RelayCommand RotateVideo90Command { get; }
    public RelayCommand ResetFovCommand { get; }
    public RelayCommand ResetColorCommand { get; }
    public RelayCommand ResetSyncCommand { get; }
    public RelayCommand ProbeDecodersCommand { get; }
    public RelayCommand ProbeVirtualCamCommand { get; }
    public RelayCommand ToggleShowPasswordCommand { get; }
    public RelayCommand ApplyFirewallRuleCommand { get; }
    public RelayCommand ClearLogsCommand { get; }
    public AsyncRelayCommand StopSessionCommand { get; }

    public event Action? WaveformTick;

    public MainViewModel(VoceSessionManager session)
    {
        Session = session;
        Session.ShouldProducePreviewBgra = IsPreviewReadyForFrame;
        Session.ShouldProduceScreenPreviewBgra = IsScreenPreviewReadyForFrame;
        Session.StateChanged += OnSessionStateChanged;
        Session.PreviewFrameReady += OnPreviewFrameReady;
        Session.ScreenPreviewFrameReady += OnScreenPreviewFrameReady;
        Session.CapabilitiesReceived += OnPhoneCapabilitiesReceived;
        LoadSettings();

        NavigateCommand = new RelayCommand(p =>
        {
            if (p is string s && Enum.TryParse<VocePage>(s, ignoreCase: true, out var page))
            {
                // Mantiene compatibilità con tutti gli automation ID mappando sulla dashboard unica Studio
                switch (page)
                {
                    case VocePage.Video: CurrentPage = VocePage.Monitor; SelectedDockTabIndex = 0; break;
                    case VocePage.Schermo: CurrentPage = VocePage.Monitor; SelectedDockTabIndex = 1; break;
                    case VocePage.Colore: CurrentPage = VocePage.Monitor; SelectedDockTabIndex = 2; break;
                    case VocePage.Audio: CurrentPage = VocePage.Monitor; break;
                    case VocePage.Rete: CurrentPage = VocePage.Onboarding; break;
                    default: CurrentPage = page; break;
                }
            }
        });

        ToggleRailCommand = new RelayCommand(() => RailExpanded = !RailExpanded);
        SetTransportAutoCommand = new RelayCommand(() => { Session.SetTransportPreference(TransportPreference.Auto); RaiseAllStateProps(); });
        SetTransportUsbCommand = new RelayCommand(() => { Session.SetTransportPreference(TransportPreference.UsbC); RaiseAllStateProps(); });
        SetTransportWifiCommand = new RelayCommand(() => { Session.SetTransportPreference(TransportPreference.Wifi); RaiseAllStateProps(); });
        SearchUsbNowCommand = new RelayCommand(() => { Session.TriggerManualUsbSearch(); OnPropertyChanged(nameof(UsbStatusText)); });
        ConfirmUsbPairingCommand = new RelayCommand(() => { Session.ConfirmUsbPairing(); RefreshPeers(); RaiseAllStateProps(); });
        RejectUsbPairingCommand = new RelayCommand(() => { Session.RejectUsbPairing(); RaiseAllStateProps(); });
        ForgetPeerCommand = new RelayCommand(param =>
        {
            if (param is string id)
            {
                var res = MessageBox.Show(
                    $"Vuoi davvero revocare l'abbinamento del dispositivo '{id}'?",
                    "Conferma revoca dispositivo",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (res == MessageBoxResult.Yes)
                {
                    Session.ForgetPeer(id);
                    RefreshPeers();
                }
            }
        });
        RunDiagActionCommand = new RelayCommand(param =>
        {
            string key = param as string ?? "";
            switch (key)
            {
                case "hevc":
                case "apv":
                case "opus":
                    ProbeDecodersCommand?.Execute(null);
                    break;
                case "vcam":
                    ProbeVirtualCamCommand?.Execute(null);
                    break;
                case "vbcable":
                    TestToneCommand?.Execute(null);
                    break;
            }
            RefreshDiagnosticRows();
        });
        RefreshPeers();
        RefreshDiagnosticRows();

        CreateHotspotCommand = new AsyncRelayCommand(async () =>
        {
            // Non forzare MAI il cambio pagina: l'utente resta sulla scheda corrente (RC7)
            if (Session.IsHotspotBusy) return;
            OnPropertyChanged(nameof(IsHotspotBusy));
            OnPropertyChanged(nameof(CanClickGlobalHotspot));
            OnPropertyChanged(nameof(GlobalHotspotButtonText));
            bool ok = await Session.CreateHotspotAndStartReceiverAsync(RequestedBand.Prefer6Ghz);
            UpdateQrImage();
            if (!ok) DiagnosticsSummary = Session.LastError ?? "Errore avvio hotspot.";
            if (CurrentPage != VocePage.Onboarding && CurrentPage != VocePage.Rete && (HasQrVisible || HasHotspotError))
                IsQrDrawerOpen = true;
            RaiseAllStateProps();
        });

        GlobalHotspotActionCommand = new RelayCommand(() =>
        {
            if (Session.ActiveHotspot is not null && HasQrVisible)
            {
                if (CurrentPage != VocePage.Onboarding && CurrentPage != VocePage.Rete)
                    IsQrDrawerOpen = !IsQrDrawerOpen;
                return;
            }
            if (!Session.IsHotspotBusy)
                CreateHotspotCommand.Execute(null);
        });

        ToggleGlobalQrDrawerCommand = new RelayCommand(() => IsQrDrawerOpen = !IsQrDrawerOpen);
        CloseQrDrawerCommand = new RelayCommand(() => IsQrDrawerOpen = false);

        StartScreenShareCommand = new RelayCommand(() =>
        {
            string id = SelectedScreenPreset switch
            {
                "Schermo 720p60 · 6 Mbps" => "screen_720p60",
                "Schermo 1080p30 · 8 Mbps" => "screen_1080p30",
                _ => "screen_1080p60"
            };
            bool sent = Session.RequestScreenStart(id, ScreenIncludeAudio);
            DiagnosticsSummary = sent
                ? $"Richiesta condivisione schermo inviata ({id}). Conferma sul telefono."
                : "Nessun telefono connesso: collega prima il telefono via Hotspot o USB-C.";
            RaiseAllStateProps();
        });

        StopScreenShareCommand = new RelayCommand(() =>
        {
            bool sent = Session.RequestScreenStop();
            DiagnosticsSummary = sent ? "Richiesta stop schermo inviata." : "Nessun telefono connesso.";
            RaiseAllStateProps();
        });

        UseExistingLanCommand = new AsyncRelayCommand(async () =>
        {
            bool ok = await Session.UseExistingLanAsync();
            UpdateQrImage();
            if (!ok) DiagnosticsSummary = Session.LastError ?? "Errore modalità LAN.";
            RaiseAllStateProps();
        });

        RegenerateQrCommand = new RelayCommand(() =>
        {
            Session.RegenerateQr();
            UpdateQrImage();
            RaiseAllStateProps();
        });

        StopHotspotCommand = new AsyncRelayCommand(async () =>
        {
            await Session.StopSessionAsync(alsoStopHotspot: true);
            UpdateQrImage();
            RaiseAllStateProps();
        });

        TestToneCommand = new AsyncRelayCommand(async () =>
        {
            AudioStatusBanner = "Riproduzione tono 440 Hz a −24 dBFS in corso...";
            string res = await Session.TriggerTestToneAsync(SelectedRenderEndpoint?.Id, 440.0, 1500, -24f);
            AudioStatusBanner = res;
            DiagnosticsSummary = res;
            RaiseAllStateProps();
        });

        OpenHotspotSettingsCommand = new RelayCommand(HotspotManager.OpenWindowsHotspotSettings);
        ToggleMuteCommand = new RelayCommand(() => Session.SetMute(!Session.IsMuted));
        TogglePauseVideoCommand = new RelayCommand(() => Session.SetVideoPaused(!Session.IsVideoPaused));
        ToggleTorchCommand = new RelayCommand(() => TorchOn = !TorchOn);
        ToggleBlackScreenCommand = new RelayCommand(() => Session.SetBlackScreen(!Session.IsBlackScreen));
        RotateVideo90Command = new RelayCommand(() =>
        {
            Session.RotateManual90();
            OnPropertyChanged(nameof(RotateButtonText));
        });

        ResetFovCommand = new RelayCommand(() =>
        {
            FullSensor = true;
            SelectedAspect = "Full Sensor / Open Gate";
            SelectedStabMode = "OIS Only";
            ZoomRatio = 1.0;
            DiagnosticsSummary = "Campo visivo ripristinato (comando inviato al telefono se connesso).";
        });

        ResetColorCommand = new RelayCommand(() =>
        {
            SelectedLut = "Neutra";
            LutIntensity = 100.0;
            ExposureEv = 0.0;
            Saturation = 1.0;
        });

        ResetSyncCommand = new RelayCommand(() => ManualSyncTrimMs = 0);

        ProbeDecodersCommand = new RelayCommand(() =>
        {
            var nv = NvdecHevcProbe.ProbeHevcMain10Decoder();
            DiagnosticsSummary = $"HEVC: {nv.StatusMessageIt} | OpenAPV v{OpenApvNative.GetVersionString()} | libopus: {Voce.Audio.OpusNative.GetVersionString()}";
        });

        ProbeVirtualCamCommand = new RelayCommand(() =>
        {
            var st = VirtualCameraManager.ProbeAvailability();
            if (st.OsSupportsMfVirtualCamera && st.ComHostDllPresent && !st.ClsidRegistered)
            {
                var (ok, regMsg) = VirtualCameraManager.TryRegisterWithUac(st.ComHostDllPath);
                if (ok) Session.StartCameraAsync();
                DiagnosticsSummary = regMsg;
                Session.Log.Info("VCAM", ok ? "COM_REGISTERED" : "COM_REG_FAIL", regMsg);
            }
            else
            {
                if (st.ClsidRegistered) Session.StartCameraAsync();
                var (hr, hrMsg) = VirtualCameraManager.ProbeCreateCall();
                DiagnosticsSummary = $"{st.DetailsIt} | {hrMsg} (0x{hr:X8})";
            }
            RefreshDiagnosticRows();
        });

        ToggleShowPasswordCommand = new RelayCommand(() => ShowPassword = !ShowPassword);

        ApplyFirewallRuleCommand = new RelayCommand(() =>
        {
            string exe = Environment.ProcessPath ?? "";
            string ip = Session.Server.BoundIp;
            string cidr = Session.ActiveSubnetCidr;
            int port = Session.Server.BoundPort > 0 ? Session.Server.BoundPort : 48720;
            if (string.IsNullOrEmpty(ip) || string.IsNullOrEmpty(cidr))
            {
                DiagnosticsSummary = "Avvia prima hotspot o rete LAN per rilevare IP, sottorete reale e porta.";
                return;
            }
            FirewallRuleService.ApplyRuleWithUacPrompt(exe, ip, cidr, port, out string msg);
            DiagnosticsSummary = msg;
        });

        ClearLogsCommand = new RelayCommand(() => Session.Log.Clear());

        StopSessionCommand = new AsyncRelayCommand(async () =>
        {
            Interlocked.Increment(ref _previewGeneration);
            Volatile.Write(ref _latestPreview, null);
            await Session.StopSessionAsync(alsoStopHotspot: false);
            PreviewBitmap = null;
            UpdateQrImage();
            RaiseAllStateProps();
        });

        // Probe iniziale asincrona + riconciliazione hotspot (non blocca il thread UI)
        _ = Task.Run(async () =>
        {
            var caps = Session.ProbeHotspotCapabilities();
            string band = caps.Supports6Ghz ? "6/5 GHz" : (caps.Supports5Ghz ? "5 GHz" : "2.4 GHz");
            string summary = $"Intel Wi-Fi / {caps.ProfileName} (bande: {band})";
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                _adapterSummary = summary;
                OnPropertyChanged(nameof(AdapterName));
            });

            bool reclaimed = await Session.ReconcileHotspotOnStartupAsync();
            if (!reclaimed &&
                Session.ActiveHotspot is null &&
                Session.LastError is null &&
                Session.TransportPreference != TransportPreference.UsbC &&
                Session.PeerStore.HasAutoReconnectHotspotPeers())
            {
                await Session.CreateHotspotAndStartReceiverAsync();
            }
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (reclaimed || Session.ActiveHotspot is not null) UpdateQrImage();
                RefreshPeers();
                RaiseAllStateProps();
            });

            var eps = Session.GetRenderEndpoints();
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                RenderEndpoints.Clear();
                foreach (var e in eps) RenderEndpoints.Add(e);
                var vb = eps.FirstOrDefault(e => e.IsVbCablePreferred);
                SelectedRenderEndpoint = vb;
                if (vb is null)
                {
                    AudioStatusBanner = "VB-CABLE (CABLE Input) non rilevato. Nessun ripiego automatico sugli altoparlanti. Installalo da https://vb-audio.com/Cable/";
                }
            });
        });

        // Timer UI 30 Hz per waveform, meter e countdown QR
        _uiTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _uiTimer.Tick += (_, _) =>
        {
            OnPropertyChanged(nameof(RmsPeakText));
            OnPropertyChanged(nameof(OpusDecodedMeterText));
            OnPropertyChanged(nameof(NetworkStatsSummary));
            OnPropertyChanged(nameof(DualStreamStatusText));
            OnPropertyChanged(nameof(ShowDualPreview));
            OnPropertyChanged(nameof(AudioBitrateText));
            OnPropertyChanged(nameof(VideoCodecText));
            OnPropertyChanged(nameof(VideoBitrateText));
            OnPropertyChanged(nameof(VideoDiagnosticsText));
            OnPropertyChanged(nameof(ObsConsumerDiagnosticsText));
            OnPropertyChanged(nameof(AudioCodecText));
            OnPropertyChanged(nameof(AudioLatencyText));
            OnPropertyChanged(nameof(SyncSummaryText));
            if (Session.CurrentQr is { } qr && !IsConnected)
            {
                long rem = Math.Max(0, qr.ExpiresAtEpochSec - DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                QrCountdown = rem > 0 ? $"Scade tra {rem} s" : "QR scaduto — rigenera";
            }
            WaveformTick?.Invoke();
        };
        _uiTimer.Start();
    }

    private bool _wasConnected;
    private void OnSessionStateChanged()
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            UpdateQrImage();
            // Naviga a Monitor solo al primo abbinamento da Onboarding; non forzare mai il ritorno da altre pagine
            if (!_wasConnected && IsConnected)
            {
                IsQrDrawerOpen = false;
                RefreshPeers();
                if (CurrentPage == VocePage.Onboarding)
                    CurrentPage = VocePage.Monitor;
            }
            if (!IsConnected && _wasConnected)
            {
                Interlocked.Increment(ref _previewGeneration);
                Volatile.Write(ref _latestPreview, null);
                PreviewBitmap = null;
            }
            _wasConnected = IsConnected;
            RaiseAllStateProps();
        });
    }

    private void UpdateQrImage()
    {
        byte[]? png = Session.CurrentQrPng;
        if (png is null || png.Length == 0)
        {
            QrImage = null;
            return;
        }
        using var ms = new MemoryStream(png);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        QrImage = bmp;
    }

    private void RefreshPeers()
    {
        TrustedPeers.Clear();
        foreach (var p in Session.PeerStore.GetAll()) TrustedPeers.Add(p);
    }

    private void RefreshDiagnosticRows()
    {
        DiagnosticRows.Clear();
        var hevc = NvdecHevcProbe.ProbeHevcMain10Decoder();
        DiagnosticRows.Add(new DiagnosticComponentRow(
            "HEVC Main 10",
            hevc.IsNvidiaNvdec ? "Hardware pronto" : (hevc.IsHardwareAccelerated ? "MFT rilevato" : "Non rilevato"),
            hevc.StatusMessageIt,
            "Verifica",
            "hevc"));
        DiagnosticRows.Add(new DiagnosticComponentRow(
            "OpenAPV 4:2:2",
            "Pronto",
            $"oapv.dll v{OpenApvNative.GetVersionString()} (allineamento 16×16 attivo)",
            "Verifica",
            "apv"));
        DiagnosticRows.Add(new DiagnosticComponentRow(
            "Opus Audio",
            "Pronto",
            $"{Voce.Audio.OpusNative.GetVersionString()} (CBR 10 ms Fullband)",
            "Verifica",
            "opus"));
        var vcam = VirtualCameraManager.ProbeAvailability();
        string vcamStatusLabel = !vcam.OsSupportsMfVirtualCamera
            ? "Non supportata"
            : (!vcam.ComHostDllPresent
                ? "DLL mancante"
                : (vcam.ClsidRegistered ? "Registrata" : "COM non registrato"));
        string vcamActionLabel = (!vcam.ClsidRegistered && vcam.ComHostDllPresent)
            ? "Installa / Ripara"
            : "Verifica";
        DiagnosticRows.Add(new DiagnosticComponentRow(
            "Voce Camera",
            vcamStatusLabel,
            vcam.DetailsIt,
            vcamActionLabel,
            "vcam"));
        bool hasCable = Session.AudioEndpoints.IsVbCableInstalled();
        DiagnosticRows.Add(new DiagnosticComponentRow(
            "VB-CABLE",
            hasCable ? "Installato" : "Mancante",
            hasCable ? "Endpoint CABLE Input rilevato (nessun fallback altoparlanti)." : "Installa manualmente da https://vb-audio.com/Cable/",
            hasCable ? "Test tono" : "Verifica",
            "vbcable"));
    }

    private void RaiseAllStateProps()
    {
        OnPropertyChanged(nameof(MediaActive));
        OnPropertyChanged(nameof(UsbStatusText));
        OnPropertyChanged(nameof(HasUsbPairingCode));
        OnPropertyChanged(nameof(PendingUsbPairingCode));
        OnPropertyChanged(nameof(PendingUsbPeerName));
        OnPropertyChanged(nameof(ActiveTransportBadge));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsDisconnected));
        OnPropertyChanged(nameof(IsConnectedOverlayVisible));
        OnPropertyChanged(nameof(LastCommandStatusText));
        OnPropertyChanged(nameof(HasQrVisible));
        OnPropertyChanged(nameof(HasHotspotError));
        OnPropertyChanged(nameof(IsHotspotBusy));
        OnPropertyChanged(nameof(CanClickGlobalHotspot));
        OnPropertyChanged(nameof(GlobalHotspotButtonText));
        OnPropertyChanged(nameof(CanShowGlobalQrButton));
        OnPropertyChanged(nameof(HotspotDiagnosticsText));
        OnPropertyChanged(nameof(ActiveVideoSourceLabel));
        OnPropertyChanged(nameof(ScreenConsentBanner));
        OnPropertyChanged(nameof(ScreenConsentStateLabel));
        OnPropertyChanged(nameof(ScreenFormatSummary));
        OnPropertyChanged(nameof(SetupStepMessage));
        OnPropertyChanged(nameof(SetupStep));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(ErrorSolution));
        OnPropertyChanged(nameof(PairedPhoneName));
        OnPropertyChanged(nameof(ActiveNetworkMode));
        OnPropertyChanged(nameof(ActiveBandLabel));
        OnPropertyChanged(nameof(ActiveSsid));
        OnPropertyChanged(nameof(ActiveIp));
        OnPropertyChanged(nameof(ActivePort));
        OnPropertyChanged(nameof(ActivePasswordMasked));
        OnPropertyChanged(nameof(HotspotStateLabel));
        OnPropertyChanged(nameof(ReceiverStateLabel));
        OnPropertyChanged(nameof(VideoCodecText));
        OnPropertyChanged(nameof(VideoFormatText));
        OnPropertyChanged(nameof(VideoFpsText));
        OnPropertyChanged(nameof(VideoBitrateText));
        OnPropertyChanged(nameof(VideoDiagnosticsText));
        OnPropertyChanged(nameof(RotateButtonText));
        OnPropertyChanged(nameof(ObsConsumerDiagnosticsText));
        OnPropertyChanged(nameof(OpusDecodedMeterText));
        OnPropertyChanged(nameof(AudioCodecText));
        OnPropertyChanged(nameof(AudioBitrateText));
        OnPropertyChanged(nameof(AudioLatencyText));
        OnPropertyChanged(nameof(AudioBackendText));
        OnPropertyChanged(nameof(AudioOutputText));
        OnPropertyChanged(nameof(VirtualCameraText));
        OnPropertyChanged(nameof(WifiStatusText));
        OnPropertyChanged(nameof(RmsPeakText));
        OnPropertyChanged(nameof(NetworkStatsSummary));
    }

    private long _lastPreviewPushTicks;

    private bool IsPreviewReadyForFrame()
    {
        if (!IsMonitor && !IsSchermo) return false;
        long prevTicks = Volatile.Read(ref _lastPreviewPushTicks);
        if (prevTicks > 0 && System.Diagnostics.Stopwatch.GetElapsedTime(prevTicks).TotalMilliseconds < 8.0) return false;
        return Volatile.Read(ref _previewPending) == 0;
    }

    private void OnPreviewFrameReady(byte[] bgra, int width, int height)
    {
        if (bgra.Length == 0) return;
        // Double-buffer + generazione atomica con QPC ad alta risoluzione: niente battimento TickCount64 (15.6 ms)
        if (Interlocked.Exchange(ref _previewPending, 1) != 0) return;
        Volatile.Write(ref _lastPreviewPushTicks, System.Diagnostics.Stopwatch.GetTimestamp());

        int need = width * height * 4;
        if (bgra.Length < need)
        {
            Interlocked.Exchange(ref _previewPending, 0);
            return;
        }
        int slot = _previewWriteSlot;
        _previewWriteSlot = slot ^ 1;
        ref byte[] dst = ref (slot == 0 ? ref _previewBufA : ref _previewBufB);
        if (dst.Length < need) dst = new byte[need];
        Buffer.BlockCopy(bgra, 0, dst, 0, need);
        long gen = Volatile.Read(ref _previewGeneration);
        var snap = new PreviewFrameData(dst, width, height, gen);
        Volatile.Write(ref _latestPreview, snap);

        Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            try
            {
                var latest = Interlocked.Exchange(ref _latestPreview, null);
                if (latest is null || latest.Generation != Volatile.Read(ref _previewGeneration)) return;
                var (buf, w, h) = (latest.Bgra, latest.Width, latest.Height);
                if (_previewBitmap is null || _previewBitmap.PixelWidth != w || _previewBitmap.PixelHeight != h)
                {
                    PreviewBitmap = new WriteableBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                }
                _previewBitmap!.WritePixels(new Int32Rect(0, 0, w, h), buf, w * 4, 0);
                _previewFpsWindowFrames++;
                double dt = System.Diagnostics.Stopwatch.GetElapsedTime(_previewFpsWindowStartTicks).TotalSeconds;
                if (dt >= 0.5)
                {
                    PreviewMeasuredFps = _previewFpsWindowFrames / dt;
                    _previewFpsWindowFrames = 0;
                    _previewFpsWindowStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                }
            }
            finally
            {
                Interlocked.Exchange(ref _previewPending, 0);
            }
        });
    }

    private int _screenPreviewPending;
    private byte[] _screenPreviewBuf = [];

    private bool IsScreenPreviewReadyForFrame() => (IsMonitor || IsSchermo) && Volatile.Read(ref _screenPreviewPending) == 0;

    private void OnPhoneCapabilitiesReceived()
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            string prevId = _selectedLensCap?.CameraId ?? "0";
            AvailableLenses.Clear();
            foreach (var l in Session.PhoneLenses) AvailableLenses.Add(l);
            _selectedLensCap = AvailableLenses.FirstOrDefault(l => l.CameraId == prevId) ?? AvailableLenses.FirstOrDefault();
            OnPropertyChanged(nameof(SelectedLensCap));
            if (_selectedLensCap is not null) RefreshCapabilityFilters(_selectedLensCap);
        });
    }

    private void OnScreenPreviewFrameReady(byte[] bgra, int width, int height)
    {
        if (bgra.Length == 0 || Interlocked.Exchange(ref _screenPreviewPending, 1) != 0) return;
        int need = width * height * 4;
        if (bgra.Length < need) { Interlocked.Exchange(ref _screenPreviewPending, 0); return; }
        if (_screenPreviewBuf.Length < need) _screenPreviewBuf = new byte[need];
        Buffer.BlockCopy(bgra, 0, _screenPreviewBuf, 0, need);
        var buf = _screenPreviewBuf;
        Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            try
            {
                if (_screenPreviewBitmap is null || _screenPreviewBitmap.PixelWidth != width || _screenPreviewBitmap.PixelHeight != height)
                    ScreenPreviewBitmap = new WriteableBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                _screenPreviewBitmap!.WritePixels(new Int32Rect(0, 0, width, height), buf, width * 4, 0);
                OnPropertyChanged(nameof(ShowDualPreview));
            }
            finally
            {
                Interlocked.Exchange(ref _screenPreviewPending, 0);
            }
        });
    }

    public void Dispose()
    {
        _uiTimer.Stop();
        SaveSettings();
        Interlocked.Increment(ref _previewGeneration);
        Session.ShouldProducePreviewBgra = null;
        Session.ShouldProduceScreenPreviewBgra = null;
        Session.StateChanged -= OnSessionStateChanged;
        Session.PreviewFrameReady -= OnPreviewFrameReady;
        Session.ScreenPreviewFrameReady -= OnScreenPreviewFrameReady;
        Session.CapabilitiesReceived -= OnPhoneCapabilitiesReceived;
        Session.Dispose();
    }
}
