// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Threading;

namespace Voce.AvaloniaShell;

/// <summary>
/// Stato simulato della shell Avalonia: nessuna rete, nessun hardware e nessun modulo
/// Windows referenziato. Serve a validare layout e flusso Studio/Dispositivi/Opzioni
/// prima della migrazione reale descritta in docs/adr/0001-desktop-ui-avalonia.md.
/// </summary>
public sealed class SimulatedSessionViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly DispatcherTimer _timer;
    private int _tick;
    private bool _cameraEnabled = true;
    private bool _screenEnabled = false;
    private bool _audioEnabled = true;
    private bool _streaming;
    private string _phase = "DISCONNECTED";
    private string _pcName = "Nessun PC abbinato";
    private string _activeTab = "Studio";
    private double _meter = -96;
    private string _selectedPreset = "studio_hevc_1080p60";

    public SimulatedSessionViewModel()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        SelectedDevices.Add(new SimulatedDevice("PC-Studio (simulato)", "Connesso", true));
        SelectedDevices.Add(new SimulatedDevice("Notebook-LAB (simulato)", "Salvato", false));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<string> Tabs { get; } = ["Studio", "Dispositivi", "Opzioni"];

    public List<SimulatedDevice> SelectedDevices { get; } = [];

    public IReadOnlyList<string> Presets { get; } =
    [
        "studio_hevc_1080p30",
        "studio_hevc_1080p60",
        "studio_hevc_4k30",
        "screen_1080p60",
    ];

    public string ActiveTab
    {
        get => _activeTab;
        set => Set(ref _activeTab, value);
    }

    public string Phase
    {
        get => _phase;
        private set => Set(ref _phase, value);
    }

    public string PcName
    {
        get => _pcName;
        set => Set(ref _pcName, value);
    }

    public bool CameraEnabled
    {
        get => _cameraEnabled;
        set
        {
            if (Set(ref _cameraEnabled, value)) OnStateChanged(nameof(CameraSummary));
        }
    }

    public bool ScreenEnabled
    {
        get => _screenEnabled;
        set
        {
            if (Set(ref _screenEnabled, value)) OnStateChanged(nameof(ScreenSummary));
        }
    }

    public bool AudioEnabled
    {
        get => _audioEnabled;
        set
        {
            if (Set(ref _audioEnabled, value)) OnStateChanged(nameof(AudioSummary));
        }
    }

    public bool IsStreaming
    {
        get => _streaming;
        private set
        {
            if (Set(ref _streaming, value))
            {
                OnStateChanged(nameof(StartStopLabel));
                OnStateChanged(nameof(CanStart));
                OnStateChanged(nameof(StatusDetail));
            }
        }
    }

    public string StartStopLabel => IsStreaming ? "Ferma diretta" : "Avvia diretta";
    public bool CanStart => CameraEnabled || ScreenEnabled || AudioEnabled;
    public string CameraSummary => CameraEnabled ? "1080p60 · HEVC 10b" : "OFF";
    public string ScreenSummary => ScreenEnabled ? "1080p60 · HEVC SDR" : "OFF";
    public string AudioSummary => AudioEnabled ? "Opus 500 kbps" : "OFF";
    public string MeterText => $"RMS {_meter:0.0} dBFS";
    public double MeterValue => Math.Clamp((_meter + 60.0) / 60.0 * 100.0, 0.0, 100.0);
    public string StatusDetail => IsStreaming
        ? "Sessione simulata attiva: preview, meter e stato sono generati localmente."
        : "Prototipo Avalonia con stato simulato. Nessun modulo hardware Windows è collegato.";

    public string SelectedPreset
    {
        get => _selectedPreset;
        set => Set(ref _selectedPreset, value);
    }

    public void StartStop()
    {
        if (IsStreaming)
        {
            IsStreaming = false;
            Phase = "READY";
            _meter = -96;
            OnStateChanged(nameof(MeterText));
            OnStateChanged(nameof(MeterValue));
        }
        else if (CanStart)
        {
            IsStreaming = true;
            Phase = AudioEnabled && (CameraEnabled || ScreenEnabled)
                ? "LIVE_AV"
                : AudioEnabled ? "LIVE_AUDIO" : "LIVE_VIDEO";
        }
    }

    private void Tick()
    {
        _tick++;
        if (!IsStreaming)
        {
            return;
        }
        _meter = AudioEnabled ? -24.0 + 6.0 * Math.Sin(_tick * 0.7) : -96.0;
        OnStateChanged(nameof(MeterText));
        OnStateChanged(nameof(MeterValue));
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnStateChanged(propertyName);
        return true;
    }

    private void OnStateChanged(string? propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        _timer.Stop();
    }
}

public sealed record SimulatedDevice(string Name, string Status, bool Connected);
