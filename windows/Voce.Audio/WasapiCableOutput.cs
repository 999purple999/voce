// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace Voce.Audio;

public sealed record OutputStatusEvent(bool IsConnected, string Message, bool DeviceLost = false);

/// <summary>
/// Riproduce audio mono 48 kHz verso l'endpoint WASAPI selezionato (tipicamente CABLE Input)
/// adattando frequenza/canali in modalità Shared e duplicando mono sui due canali se stereo.
/// Non esegue MAI ripiego automatico sugli altoparlanti di sistema.
/// </summary>
public sealed class WasapiCableOutput : IDisposable
{
    private const int SourceSampleRate = AdaptiveJitterBuffer.SampleRate;
    private const int SourceBlock = AdaptiveJitterBuffer.FrameSamples;

    private readonly object _gate = new();
    private readonly AdaptiveJitterBuffer _jitterBuffer;
    private readonly MMDeviceEnumerator _enumerator = new();

    private WasapiOut? _wasapiOut;
    private MMDevice? _activeDevice;
    private string? _targetDeviceId;
    private bool _disposed;
    private bool _stoppedByUser = true;
    private bool _deviceLost;
    private Timer? _deviceMonitorTimer;

    // Stato generatore tono sintetico (-24 dBFS = 10^(-24/20) ≈ 0.063096)
    private volatile int _testToneRemainingSamples;
    private double _testTonePhase;
    private float _testToneGain = MathF.Pow(10f, -24f / 20f);
    private double _testToneFreqHz = 440.0;

    // Meter in tempo reale + waveform bipolare reale 2 s
    private AudioMeterSnapshot _lastMeter = AudioMeterSnapshot.Silent;
    public AudioMeterSnapshot LastMeter => Volatile.Read(ref _lastMeter);
    public WindowsWaveformRing WaveformRing { get; } = new();

    private int _testToneTotalSamples;

    public bool IsRunning { get; private set; }
    public string? ActiveDeviceName { get; private set; }
    public string? ActiveDeviceId => _targetDeviceId;
    public int OutputSampleRate { get; private set; }
    public int OutputChannels { get; private set; }

    public event Action<OutputStatusEvent>? StatusChanged;

    public WasapiCableOutput(AdaptiveJitterBuffer jitterBuffer)
    {
        _jitterBuffer = jitterBuffer;
        _deviceMonitorTimer = new Timer(PollDeviceState, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public void Start(string deviceId)
    {
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(WasapiCableOutput));
            StopInternal(userInitiated: false);
            _targetDeviceId = deviceId;
            _stoppedByUser = false;
            _deviceLost = false;
            OpenAndStartLocked(deviceId);
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            StopInternal(userInitiated: true);
        }
    }

    /// <summary>
    /// Invia un tono sinusoidale breve a −24 dBFS (default 440 Hz, 1500 ms) sull'endpoint attivo.
    /// </summary>
    public void TriggerTestTone(double frequencyHz = 440.0, int durationMs = 1500, float levelDbfs = -24f)
    {
        _testToneFreqHz = frequencyHz;
        _testToneGain = MathF.Pow(10f, Math.Clamp(levelDbfs, -60f, -6f) / 20f);
        _testTonePhase = 0;
        int total = (int)(SourceSampleRate * Math.Clamp(durationMs, 100, 5000) / 1000.0);
        _testToneTotalSamples = total;
        _testToneRemainingSamples = total;
    }

    public void StopTestTone()
    {
        _testToneRemainingSamples = 0;
    }

    private void OpenAndStartLocked(string deviceId)
    {
        MMDevice device = _enumerator.GetDevice(deviceId)
            ?? throw new InvalidOperationException("Endpoint WASAPI selezionato non trovato.");

        if (device.State != DeviceState.Active)
            throw new InvalidOperationException($"L'endpoint '{device.FriendlyName}' non è attivo ({device.State}).");

        _activeDevice = device;
        ActiveDeviceName = device.FriendlyName;

        var mixFormat = device.AudioClient.MixFormat;
        OutputSampleRate = mixFormat.SampleRate;
        OutputChannels = mixFormat.Channels;

        _pcmCount = 0;
        _phase = 0;
        var provider = new VoceWaveProvider(this, mixFormat);
        var wasapi = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: true, latency: 20);
        wasapi.PlaybackStopped += OnPlaybackStopped;
        wasapi.Init(provider);
        wasapi.Play();

        _wasapiOut = wasapi;
        IsRunning = true;
        StatusChanged?.Invoke(new OutputStatusEvent(true, $"Uscita attiva: {ActiveDeviceName} ({OutputSampleRate} Hz, {OutputChannels} ch)"));
    }

    private void StopInternal(bool userInitiated)
    {
        if (userInitiated)
        {
            _stoppedByUser = true;
            _deviceLost = false;
        }
        _testToneRemainingSamples = 0;
        IsRunning = false;

        if (_wasapiOut is not null)
        {
            try
            {
                _wasapiOut.PlaybackStopped -= OnPlaybackStopped;
                _wasapiOut.Stop();
                _wasapiOut.Dispose();
            }
            catch { }
            _wasapiOut = null;
        }

        if (_activeDevice is not null)
        {
            try { _activeDevice.Dispose(); } catch { }
            _activeDevice = null;
        }
        Volatile.Write(ref _lastMeter, AudioMeterSnapshot.Silent);
        WaveformRing.Clear();
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        bool lost;
        lock (_gate)
        {
            if (_stoppedByUser || _disposed) return;
            lost = e.Exception is not null || IsRunning;
            if (lost)
            {
                _deviceLost = true;
                StopInternal(userInitiated: false);
            }
        }
        if (lost)
        {
            StatusChanged?.Invoke(new OutputStatusEvent(
                false,
                $"Dispositivo audio interrotto o scollegato: {e.Exception?.Message ?? "nessun dispositivo"}",
                DeviceLost: true));
        }
    }

    private readonly float[] _block = new float[SourceBlock];
    private float[] _pcm = new float[SourceBlock * 6];
    private int _pcmCount;
    private double _phase;

    private void FillOutputBuffer(Span<float> targetBuffer, int framesToWrite, int outSampleRate, int outChannels)
    {
        if (framesToWrite <= 0) return;
        var mono48 = _block;
        double ratio = (double)SourceSampleRate / outSampleRate;
        int srcFramesNeeded = Math.Max((int)(_phase + framesToWrite * ratio),
            (int)Math.Ceiling(_phase + (framesToWrite - 1) * ratio) + 1);
        if (_pcm.Length < srcFramesNeeded + SourceBlock)
            Array.Resize(ref _pcm, srcFramesNeeded + SourceBlock);
        var srcStream = _pcm;
        int produced = _pcmCount;
        while (produced < srcFramesNeeded)
        {
            int toneRem = _testToneRemainingSamples;
            if (toneRem > 0)
            {
                int count = Math.Min(SourceBlock, toneRem);
                double inc = 2.0 * Math.PI * _testToneFreqHz / SourceSampleRate;
                int totalTone = Math.Max(1, _testToneTotalSamples);
                int fadeSamples = Math.Min(240, totalTone / 4); // 5 ms fade-in / fade-out
                for (int i = 0; i < count; i++)
                {
                    int played = totalTone - toneRem + i;
                    int remain = toneRem - i;
                    float env = 1f;
                    if (played < fadeSamples) env = played / (float)fadeSamples;
                    else if (remain < fadeSamples) env = remain / (float)fadeSamples;
                    mono48[i] = MathF.Sin((float)_testTonePhase) * _testToneGain * env;
                    _testTonePhase += inc;
                    if (_testTonePhase >= 2.0 * Math.PI) _testTonePhase -= 2.0 * Math.PI;
                }
                if (count < SourceBlock)
                {
                    Array.Clear(mono48, count, SourceBlock - count);
                }
                _testToneRemainingSamples = Math.Max(0, toneRem - count);
            }
            else
            {
                _jitterBuffer.ReadFrame(mono48);
            }

            int copy = Math.Min(SourceBlock, srcStream.Length - produced);
            Array.Copy(mono48, 0, srcStream, produced, copy);
            produced += copy;
        }

        // Meter + ring waveform reale 2 s su sorgente mono 48 kHz
        int meterCount = Math.Min(srcFramesNeeded, srcStream.Length);
        var meterSpan = srcStream.AsSpan(0, meterCount);
        Volatile.Write(ref _lastMeter, AudioMeterSnapshot.Compute(meterSpan));
        WaveformRing.PushFrame(meterSpan);

        // Adattamento sample rate (se != 48 kHz) + duplicazione mono sui canali richiesti
        for (int f = 0; f < framesToWrite; f++)
        {
            float sample;
            if (outSampleRate == SourceSampleRate)
            {
                sample = f < srcStream.Length ? srcStream[f] : 0f;
            }
            else
            {
                double pos = _phase + f * ratio;
                int idx = (int)pos;
                float frac = (float)(pos - idx);
                float s0 = idx < srcStream.Length ? srcStream[idx] : 0f;
                float s1 = (idx + 1) < srcStream.Length ? srcStream[idx + 1] : s0;
                sample = s0 + (s1 - s0) * frac;
            }

            sample = Math.Clamp(sample, -1f, 1f);
            int baseIdx = f * outChannels;
            if (outChannels == 1)
            {
                targetBuffer[baseIdx] = sample;
            }
            else
            {
                // Duplica mono su L e R (canali extra eventuali lasciati a 0)
                targetBuffer[baseIdx] = sample;
                targetBuffer[baseIdx + 1] = sample;
                for (int c = 2; c < outChannels; c++) targetBuffer[baseIdx + c] = 0f;
            }
        }
        double end = _phase + framesToWrite * ratio;
        int consumed = (int)end;
        _phase = end - consumed;
        _pcmCount = produced - consumed;
        if (_pcmCount > 0) Array.Copy(srcStream, consumed, srcStream, 0, _pcmCount);
    }

    private void PollDeviceState(object? state)
    {
        string? devId;
        bool wasRunning;
        bool wasLost;
        lock (_gate)
        {
            if (_disposed || _stoppedByUser || _targetDeviceId is null) return;
            devId = _targetDeviceId;
            wasRunning = IsRunning;
            wasLost = _deviceLost;
        }

        DeviceState currentState = DeviceState.NotPresent;
        try
        {
            using var dev = _enumerator.GetDevice(devId);
            currentState = dev.State;
        }
        catch
        {
            currentState = DeviceState.NotPresent;
        }

        if (wasRunning && currentState != DeviceState.Active)
        {
            OnDeviceStateChanged(devId, currentState);
        }
        else if (wasLost && currentState == DeviceState.Active)
        {
            OnDeviceStateChanged(devId, currentState);
        }
    }

    public void OnDeviceStateChanged(string deviceId, DeviceState newState)
    {
        bool notifyLost = false;
        bool notifyRestored = false;
        lock (_gate)
        {
            if (_disposed || _stoppedByUser || !string.Equals(deviceId, _targetDeviceId, StringComparison.OrdinalIgnoreCase))
                return;

            if (newState != DeviceState.Active && IsRunning)
            {
                _deviceLost = true;
                StopInternal(userInitiated: false);
                notifyLost = true;
            }
            else if (newState == DeviceState.Active && _deviceLost)
            {
                try
                {
                    OpenAndStartLocked(deviceId);
                    _deviceLost = false;
                    notifyRestored = true;
                }
                catch { }
            }
        }

        if (notifyLost)
            StatusChanged?.Invoke(new OutputStatusEvent(false, "Dispositivo audio scollegato. In attesa del ripristino...", DeviceLost: true));
        else if (notifyRestored)
            StatusChanged?.Invoke(new OutputStatusEvent(true, $"Dispositivo audio ripristinato: {ActiveDeviceName}", DeviceLost: false));
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            StopInternal(userInitiated: true);
        }
        try
        {
            _deviceMonitorTimer?.Dispose();
            _deviceMonitorTimer = null;
            _enumerator.Dispose();
        }
        catch { }
    }

    private sealed class VoceWaveProvider : ISampleProvider
    {
        private readonly WasapiCableOutput _owner;
        private readonly int _channels;
        private readonly int _sampleRate;
        public WaveFormat WaveFormat { get; }

        public VoceWaveProvider(WasapiCableOutput owner, WaveFormat mixFormat)
        {
            _owner = owner;
            _sampleRate = mixFormat.SampleRate;
            _channels = mixFormat.Channels;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(_sampleRate, _channels);
        }

        public int Read(Span<float> buffer)
        {
            int frames = buffer.Length / _channels;
            _owner.FillOutputBuffer(buffer, frames, _sampleRate, _channels);
            buffer[(frames * _channels)..].Clear();
            return buffer.Length;
        }
    }
}
