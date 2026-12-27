// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Text.Json;
using System.Threading.Channels;
using Voce.Audio;
using Voce.Color;
using Voce.Hotspot;
using Voce.Sync;
using Voce.Transport;
using Voce.Video;
using Voce.VirtualCamera;

namespace Voce.Desktop.Services;

public enum VoceSessionState
{
    Idle,
    Initializing,
    HotspotStarting,
    HotspotReady,
    ReceiverListening,
    WaitingForPhone,
    Pairing,
    Authenticating,
    Negotiating,
    Connected,
    Ready,
    StreamingAudio,
    StreamingVideo,
    StreamingAv,
    Reconnecting,
    Stopping,
    Error
}

/// <summary>
/// Orchestratore centrale unico della sessione Windows Voce.
/// Mantiene istanze condivise di Hotspot, DTLS-SRTP, OPUS, HEVC/APV, Color, Sync, WASAPI e VirtualCamera.
/// La UI deriva interamente il proprio stato da questo servizio.
/// </summary>
public enum TransportPreference
{
    Auto,
    UsbC,
    Wifi
}

public sealed record SessionStopResult(
    bool Success,
    bool HotspotStillRunning,
    string FinalHotspotState,
    string Message);

public sealed class VoceSessionManager : IDisposable
{
    public DiagnosticLogService Log { get; } = new();
    public HotspotManager Hotspot { get; } = new();
    public DtlsSrtpServer Server { get; private set; } = new(identityFile: System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Voce", "dtls-identity.bin"));
    public PcDurableIdentity DurableIdentity { get; } = new();
    public TrustedPeerStore PeerStore { get; } = new();
    public TransportMigrationCoordinator MigrationCoordinator { get; } = new();
    public UsbNetworkDiscoveryService UsbDiscovery { get; }
    public AudioEndpointService AudioEndpoints { get; } = new();
    public AdaptiveJitterBuffer JitterBuffer { get; } = new(initialTargetMs: 10, autoAdapt: true);
    public WasapiCableOutput AudioOutput { get; }
    public AffineClockAligner ClockAligner { get; } = new();
    public JointAvScheduler SyncScheduler { get; }
    // Finestra ampia + timeout NACK: i micro-blackout Wi-Fi dell'hotspot arrivano a ~180 pacchetti;
    // la ritrasmissione NACK li recupera senza scartare l'AU ne' richiedere un IDR.
    public HevcRtpDepacketizer HevcDepacketizer { get; } = new(maxReorderWindow: 1024, reorderTimeoutMs: 300);
    public HevcRtpDepacketizer ScreenDepacketizer { get; } = new(maxReorderWindow: 1024, reorderTimeoutMs: 300);
    public VideoRtpReassembler ApvReassembler { get; } = new();
    public SharedCameraFrameBus FrameBus { get; } = new();

    private readonly object _opusGate = new();
    private readonly object _videoGate = new();
    private readonly object _screenVideoGate = new();
    private readonly object _publishLock = new();
    private OpusAudioDecoder? _opusDecoder;
    private float[] _opusDecodeScratch = new float[480 * 2];
    private OpenApvDecoderWorker? _apvDecoder;
    private HevcHardwareDecoder? _hevcDecoder;
    private HevcHardwareDecoder? _screenHevcDecoder;
    private GpuColorPipeline? _colorPipeline;
    private GpuVideoCompositor? _gpuCompositor;
    private bool _gpuCompositorDisabled;
    private readonly SyncedVideoPlayoutQueue _syncPlayoutQueue = new();
    private ColorGradeParams _colorGrade = new(1f, 0f, 1f, Bypass: true);
    private byte[] _gradedBgraScratch = [];
    private byte[] _gradedNv12Scratch = [];
    private byte[] _screenRotBgraScratch = [];
    private byte[] _screenRotNv12Scratch = [];
    private byte[] _latestCameraNv12 = [];
    private int _latestCameraW;
    private int _latestCameraH;
    private byte[] _latestScreenNv12 = [];
    private int _latestScreenW;
    private int _latestScreenH;
    private byte[] _pipNv12Scratch = [];
    private readonly object _colorLock = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly object _hotspotCtsLock = new();
    private CancellationTokenSource? _hotspotStartCts;

    private readonly Channel<OpusPacketEvent> _opusChannel =
        Channel.CreateBounded<OpusPacketEvent>(new BoundedChannelOptions(16) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly VideoIngestionQueue _videoQueue;
    private readonly VideoIngestionQueue _screenVideoQueue;
    private long _screenSessionGeneration = 1;
    private long _screenDecodedFrames;
    private long _screenBytesWindow;
    private long _screenKbpsWindowStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
    private long _lastScreenIdrRequestTicks;
    public ObsVideoOutputMode ObsOutputMode { get; set; } = ObsVideoOutputMode.Auto;
    public bool CameraTrackActive { get; private set; }
    public bool ScreenTrackActive { get; private set; }
    public double ScreenVideoFps { get; private set; }
    public double ScreenVideoKbps { get; private set; }
    public long ScreenDecodedFrames => Interlocked.Read(ref _screenDecodedFrames);
    public string ScreenVideoFormatLabel { get; private set; } = "—";
    public IReadOnlyList<PhoneLensCapability> PhoneLenses { get; private set; } = PhoneLensCapability.DefaultFallbackLenses;
    public event Action? CapabilitiesReceived;
    public event Action<byte[], int, int>? ScreenPreviewFrameReady;
    public Func<bool>? ShouldProduceScreenPreviewBgra { get; set; }
    private readonly CancellationTokenSource _workerCts = new();
    private CancellationTokenSource? _clockSyncCts;
    private string _activeSubnetCidr = string.Empty;
    private bool _gpuP010Disabled;
    private readonly double[] _interFrameMsRing = new double[120];
    private int _interFrameRingIdx;
    private int _interFrameRingCount;
    private long _lastDecodedFrameQpcTicks;
    private long _videoDropoutsOver50Ms;
    public long VideoStaleAgeDrops => _videoQueue.StaleAgeDrops;
    public long VideoDropoutsOver50Ms => Interlocked.Read(ref _videoDropoutsOver50Ms);
    public double VideoInterFrameP95Ms
    {
        get
        {
            int count = Volatile.Read(ref _interFrameRingCount);
            if (count == 0) return 0.0;
            var copy = new double[count];
            for (int i = 0; i < count; i++) copy[i] = _interFrameMsRing[i];
            Array.Sort(copy);
            int idx = Math.Clamp((int)Math.Ceiling(count * 0.95) - 1, 0, count - 1);
            return copy[idx];
        }
    }
    public double LastPublishMs { get; private set; }
    private long _lastIdrRequestTicks;
    private long _lastIdrRequestQpcTicks;
    private long _idrRequestsSent;
    private long _nackRequestsSent;
    private long _videoSessionGeneration = 1;
    private long _videoBytesWindow;
    private long _videoKbpsWindowStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
    private long _publishedFramesWindow;
    private long _publishedWindowStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
    private long _videoPublishedUniqueFrames;
    private long _videoDecodedFrames;
    private string _activeColorSpaceLabel = "BT.709 Lim";
    private string _activeColorConverterName = "managed-parallel";
    private double _lastVideoDecodeMs;
    private double _lastIdrRecoveryMs;
    private AudioMeterSnapshot _lastOpusDecodedMeter = AudioMeterSnapshot.Silent;
    private DtlsSrtpServer? _candidateServer;
    private TaskCompletionSource<WifiOfferAckResult>? _pendingWifiOfferAck;
    private TaskCompletionSource<bool>? _pendingWifiMigrationPaired;
    private string? _pendingWifiOfferTid;
    private string? _pendingWifiOfferSessionId;
    private string _activeUsbSessionId = "";
    private long _activeVideoGeneration;
    private long _screenRequestRevision;
    private readonly object _serverSwapLock = new();

    private enum WifiOfferAckKind { Acked, Rejected }
    private sealed record WifiOfferAckResult(WifiOfferAckKind Kind, string Tid, string Reason);

    public long VideoQueueOverflows => _videoQueue.QueueOverflows;
    public long VideoQueueDepthPackets => _videoQueue.QueueDepthPackets;
    public long VideoQueueDepthBytes => _videoQueue.QueueDepthBytes;
    public long VideoSeqGaps => HevcDepacketizer.SeqGaps;
    public long VideoDuplicatesDropped => HevcDepacketizer.DuplicatesDropped;
    public long VideoOutOfOrderRecovered => HevcDepacketizer.OutOfOrderRecovered;
    public long VideoDiscardedUntilIdr => HevcDepacketizer.DiscardedUntilIdr;
    public long VideoReorderTimeouts => HevcDepacketizer.ReorderTimeouts;
    public long VideoDiscardedUntilIdrCount => HevcDepacketizer.DiscardedUntilIdr;
    public long SrtpDroppedReplayOrAuth => Server.DroppedReplayOrAuth;
    public long SrtpDroppedWrongSender => Server.DroppedWrongSender;
    public long SrtpDroppedMalformed => Server.DroppedMalformed;
    public long SrtpDroppedUnauthenticated => Server.DroppedUnauthenticatedSrtp;
    public long IdrRequestsSent => Interlocked.Read(ref _idrRequestsSent);
    public long VideoNackRequestsSent => Interlocked.Read(ref _nackRequestsSent);
    public double LastIdrRecoveryMs => Volatile.Read(ref _lastIdrRecoveryMs);
    public long VideoDecodedFrames => Interlocked.Read(ref _videoDecodedFrames);
    public long VideoPublishedUniqueFrames => Interlocked.Read(ref _videoPublishedUniqueFrames);
    public double LastVideoDecodeMs => Volatile.Read(ref _lastVideoDecodeMs);
    public double VideoPublishFps { get; private set; }
    public string ActiveColorSpaceLabel => _activeColorSpaceLabel;
    public string ActiveColorConverterName => _activeColorConverterName;
    public string DecoderBitstreamSummary { get; private set; } = "—";
    public AudioMeterSnapshot LastOpusDecodedMeter => Volatile.Read(ref _lastOpusDecodedMeter);
    public ConsumerTelemetryBlock LastObsConsumerTelemetry => FrameBus.ReadConsumerTelemetry();
    public Func<bool>? ShouldProducePreviewBgra { get; set; }
    private volatile bool _isHotspotBusy;
    public bool IsHotspotBusy => _isHotspotBusy;
    public string HotspotDiagnosticsText { get; private set; } = "Hotspot non ancora avviato.";

    // Stato sorgente video negoziata (CAMERA / SCREEN / NONE) — RC7/RC9
    public string ActiveVideoSource { get; private set; } = "NONE";
    public int ActiveVideoStreamId { get; private set; }
    public int ActiveVideoRotationDeg { get; private set; }
    public int ManualRotationOffsetDeg { get; private set; }
    public int EffectiveVideoRotationDeg => VideoFrameTransform.NormalizeRotation(ActiveVideoRotationDeg + ManualRotationOffsetDeg);
    public int ActiveVideoWidth { get; private set; }
    public int ActiveVideoHeight { get; private set; }
    public string ScreenConsentState { get; private set; } = "idle";
    public string ScreenConsentDetail { get; private set; } = "Condivisione schermo non attiva.";

    // Diagnostica encoder HW / colore 10-bit / stadi (RC9)
    public bool PhoneAppliedColorGrade { get; private set; }
    public int CameraSourceBitDepth { get; private set; } = 8;
    public string CameraColorCurve { get; private set; } = "SDR";
    public string PhoneEncoderName { get; private set; } = "—";
    public bool PhoneEncoderHw { get; private set; }
    public string PhoneEncoderProfile { get; private set; } = "—";
    public long PhoneCamFrames { get; private set; }
    public long PhoneEncFrames { get; private set; }
    public long PhoneTxFrames { get; private set; }
    public long PhoneTxPackets { get; private set; }
    public long PhoneRetxPackets { get; private set; }
    public long PhoneEglFrames { get; private set; }
    public double LastDecoderCopyMs { get; private set; }
    public double LastDecoderConvertMs { get; private set; }
    public double LastLutMs { get; private set; }
    private byte[] _rotBgraScratch = [];
    private byte[] _rotNv12Scratch = [];

    public void RotateManual90()
    {
        ManualRotationOffsetDeg = (ManualRotationOffsetDeg + 90) % 360;
        Log.Info("VIDEO", "ROTATE_MANUAL", $"Offset rotazione manuale: {ManualRotationOffsetDeg}° (effettiva: {EffectiveVideoRotationDeg}°)");
        Notify();
    }

    public bool HasActiveColorGrade
    {
        get
        {
            if (string.Equals(ActiveVideoSource, "SCREEN", StringComparison.OrdinalIgnoreCase)) return false;
            if (PhoneAppliedColorGrade) return false;
            lock (_colorLock) return !_colorGrade.Bypass && _colorPipeline is not null;
        }
    }
    public long VideoSessionGeneration => Volatile.Read(ref _videoSessionGeneration);

    private VoceSessionState _state = VoceSessionState.Idle;
    private int _activeOpusChannels = 1;
    private long _cmdRevision;
    private long _controlEpoch = 1;
    private long _frameBusGeneration = 1;
    private readonly object _usbGate = new();
    private QrPairingPayload? _usbInvite;
    private DiscoveredUsbPeer? _approvedUsbPeer;
    private bool _disposed;

    public string LastCommandStatus { get; private set; } = "";
    public string LastUsbSearchStatus { get; private set; } = "";
    public int UsbSearchSeq { get; private set; }

    public VoceSessionState State => _state;
    public int SetupStep { get; private set; }
    public string SetupStepMessage { get; private set; } = "In attesa";
    public string? LastError { get; private set; }
    public string? LastErrorSolution { get; private set; }
    public QrPairingPayload? CurrentQr { get; private set; }
    public byte[]? CurrentQrPng { get; private set; }
    public ActiveHotspotInfo? ActiveHotspot { get; private set; }
    public string ActiveNetworkMode { get; private set; } = "Nessuna";
    public string ActiveBandLabel { get; private set; } = "—";
    public TransportPreference TransportPreference { get; private set; } = TransportPreference.Auto;
    public string ActiveTransportPathLabel { get; private set; } = "Nessuno";
    public string? PendingUsbPairingCode { get; private set; }
    public DiscoveredUsbPeer? PendingUsbPeer { get; private set; }
    public string ActiveSubnetCidr => !string.IsNullOrEmpty(ActiveHotspot?.SubnetCidr) ? ActiveHotspot!.SubnetCidr : _activeSubnetCidr;
    public string PairedPhoneName { get; private set; } = "Nessun telefono collegato";
    public bool IsMuted { get; private set; }
    public bool IsVideoPaused { get; private set; }
    public bool IsBlackScreen { get; private set; }
    public double MeasuredOpusKbps { get; private set; }
    public double MeasuredOpusDecodeMs { get; private set; }
    public double LastInferMs { get; private set; }
    public string VerifiedAudioBackend { get; private set; } = "—";
    public int WifiFreqMhz { get; private set; }
    public string WifiStd { get; private set; } = "—";
    public bool IsTestTonePlaying { get; private set; }
    public string AudioOutputStatus { get; private set; } = "Non avviato";
    public string VirtualCameraStatusText { get; private set; } = "Non registrata";
    public string ActiveVideoCodecLabel { get; private set; } = "—";
    public string ActiveVideoFormatLabel { get; private set; } = "—";
    public double MeasuredVideoFps { get; private set; }
    public double MeasuredVideoKbps { get; private set; }
    public long CompleteVideoFrames { get; private set; }
    public long IncompleteVideoFrames { get; private set; }
    public long OpusPacketsReceived => Server.OpusPacketsReceived;
    public long VideoPacketsReceived => Server.VideoPacketsReceived;

    public string? SelectedRenderEndpointId { get; set; }
    public event Action? StateChanged;
    public event Action<byte[], int, int>? PreviewFrameReady;

    public VoceSessionManager()
    {
        _videoQueue = new VideoIngestionQueue(
            maxPackets: VideoIngestionQueue.DefaultMaxPackets,
            maxBytes: VideoIngestionQueue.DefaultMaxBytes,
            maxAgeMs: 350,
            onOverflowDetected: _ => ScheduleRequestIdr("camera"));
        _screenVideoQueue = new VideoIngestionQueue(
            maxPackets: VideoIngestionQueue.DefaultMaxPackets,
            maxBytes: VideoIngestionQueue.DefaultMaxBytes,
            maxAgeMs: 350,
            onOverflowDetected: _ => ScheduleRequestIdr("screen"));
        HevcDepacketizer.MissingRangeDetected = (start, end) => RequestVideoNack(start, end, "camera");
        ScreenDepacketizer.MissingRangeDetected = (start, end) => RequestVideoNack(start, end, "screen");
        JitterBuffer.MissingAudioRangeDetected = (start, end) => RequestVideoNack(start, end, "audio");

        _syncPlayoutQueue.OnSingleFrameReady = frame =>
        {
            PublishToObsBus(frame.IsScreen, frame.Nv12Data, frame.Width, frame.Height, frame.FrameId, frame.CaptureNs / 100);
            SyncScheduler.RecordActualPlayout(isAudio: false, frame.CaptureNs, QpcClock.NowNs());
        };
        _syncPlayoutQueue.OnCompositeReady = (scrFrame, camFrame) =>
        {
            PublishSyncedPairToObsBus(scrFrame, camFrame);
            SyncScheduler.RecordActualPlayout(isAudio: false, scrFrame.CaptureNs, QpcClock.NowNs());
        };

        AudioOutput = new WasapiCableOutput(JitterBuffer);
        SyncScheduler = new JointAvScheduler(ClockAligner);

        AudioOutput.StatusChanged += evt =>
        {
            AudioOutputStatus = evt.Message;
            Log.Info("WASAPI", evt.DeviceLost ? "DEV_LOST" : "DEV_OK", evt.Message);
            Notify();
        };

        WireServerEvents(Server);

        var vcamProbe = VirtualCameraManager.ProbeAvailability();
        VirtualCameraStatusText = vcamProbe.OsSupportsMfVirtualCamera
            ? (vcamProbe.ClsidRegistered ? "Voce Camera: avvio…" : "Voce Camera: COM non registrato")
            : "Non supportata su questa build Windows";

        // Discovery continua USB-C con identità durevole DPAPI (separata dal certificato TLS effimero di sessione)
        string pcPeerId = $"pc-{Environment.MachineName.ToLowerInvariant()}";
        UsbDiscovery = new UsbNetworkDiscoveryService(pcPeerId, Environment.MachineName, Server.CertFingerprintSha256Hex, DtlsSrtpServer.DefaultPort);
        UsbDiscovery.SnapshotChanged += snap =>
        {
            if (snap.Status is UsbPathStatus.NoUsbInterface or UsbPathStatus.Paused)
            {
                if (snap.Status == UsbPathStatus.NoUsbInterface && ActiveNetworkMode == "USB-C" &&
                    Server.IsListening && _state != VoceSessionState.Stopping)
                    _ = StopSessionAsync();
                lock (_usbGate)
                {
                    PendingUsbPeer = null;
                    PendingUsbPairingCode = null;
                    _usbInvite = null;
                    _approvedUsbPeer = null;
                    LastUsbSearchStatus = "";
                }
            }
            Notify();
        };
        UsbDiscovery.PeerDiscovered += peer =>
        {
            if (PreferWifi || _disposed || _state == VoceSessionState.Stopping) return;
            if (!Server.IsAuthenticated)
            {
                lock (_usbGate)
                {
                    if (Server.IsAuthenticated || PreferWifi) return;
                    bool same = PendingUsbPeer is { } previous && previous.NonceHex == peer.NonceHex
                        && previous.FingerprintHex == peer.FingerprintHex && previous.PeerIp == peer.PeerIp
                        && previous.LocalUsbIp == peer.LocalUsbIp;
                    if (!same) { _usbInvite = null; _approvedUsbPeer = null; }
                    PendingUsbPeer = peer;
                    if (_approvedUsbPeer != null || PeerStore.FindByFingerprint(peer.FingerprintHex) != null)
                    {
                        PendingUsbPairingCode = null;
                        _approvedUsbPeer = peer;
                        StartUsbSessionForPeer(peer);
                    }
                    else
                    {
                        LastUsbSearchStatus = "Confronta il codice sui due schermi.";
                        PendingUsbPairingCode = TrustedPeerStore.ComputeVerificationCode6(
                            Server.CertFingerprintSha256Hex, peer.FingerprintHex, peer.NonceHex);
                    }
                }
                Log.Info("USB", "PEER_FOUND", $"Rilevato {peer.Name} su {peer.AdapterName} ({peer.PeerIp})");
                Notify();
            }
            else if (TransportPreference == TransportPreference.Auto)
            {
                // Registra candidato per migrazione senza interrompere la sessione attiva
                var dec = MigrationCoordinator.BeginCandidate(peer.FingerprintHex, ActivePathKind.UsbC, DateTimeOffset.UtcNow);
                if (dec.Accepted)
                {
                    Log.Info("MIGRATE", "USB_CANDIDATE", dec.ReasonIt);
                }
            }
        };

        if (vcamProbe.ClsidRegistered) StartCameraAsync();
        // Worker separati non bloccanti per audio, camera e schermo (RC12 parallelo)
        _ = Task.Run(() => RunOpusWorkerAsync(_workerCts.Token));
        _ = Task.Run(() => RunVideoWorkerAsync(_workerCts.Token));
        _ = Task.Run(() => RunScreenVideoWorkerAsync(_workerCts.Token));
    }

    private void WireServerEvents(DtlsSrtpServer srv)
    {
        srv.PeerStore = PeerStore;
        srv.StatsProvider = () =>
        {
            var s = JitterBuffer.GetStats();
            return (s.CurrentBufferMs, s.LossPercent, s.JitterMs);
        };
        srv.PhonePaired += model => { if (ReferenceEquals(srv, Server)) OnPhonePaired(model); };
        srv.HeartbeatReceived += hb => { if (ReferenceEquals(srv, Server)) OnHeartbeat(hb); };
        srv.OpusPacketReceived += evt => { if (ReferenceEquals(srv, Server)) OnOpusPacket(evt); };
        srv.AudioFrameReceived += evt => { if (ReferenceEquals(srv, Server)) OnL16Frame(evt); };
        srv.VideoPacketReceived += evt => { if (ReferenceEquals(srv, Server)) OnVideoPacket(evt); };
        srv.ScreenVideoPacketReceived += evt => { if (ReferenceEquals(srv, Server)) OnScreenVideoPacket(evt); };
        srv.ControlMessageReceived += (type, root) => { if (ReferenceEquals(srv, Server)) OnControlMessage(type, root); };
        srv.ErrorOccurred += err =>
        {
            if (!ReferenceEquals(srv, Server)) return;
            Log.Error("DTLS", err.Code, err.Message);
            LastError = $"{err.Code}: {err.Message}";
            if (_state != VoceSessionState.Stopping && _state != VoceSessionState.Idle)
            {
                SetState(VoceSessionState.Error);
            }
            Notify();
        };
        srv.SessionClosed += reason =>
        {
            if (!ReferenceEquals(srv, Server)) return;
            Log.Info("DTLS", "SESSION_CLOSED", $"Sessione chiusa: {reason}");
            AdvanceVideoSessionGeneration();
            if (_state != VoceSessionState.Stopping && _state != VoceSessionState.Idle)
            {
                _usbInvite = null;
                _approvedUsbPeer = null;
                PairedPhoneName = "Nessun telefono collegato";
                MeasuredOpusKbps = 0;
                MeasuredVideoFps = 0;
                MeasuredVideoKbps = 0;
                VideoPublishFps = 0;
                SetState(VoceSessionState.WaitingForPhone);
            }
            Notify();
        };
    }

    private void AdvanceVideoSessionGeneration()
    {
        long nextGen = Interlocked.Increment(ref _videoSessionGeneration);
        _videoQueue.InvalidateGeneration(nextGen);
        long nextScrGen = Interlocked.Increment(ref _screenSessionGeneration);
        _screenVideoQueue.InvalidateGeneration(nextScrGen);
    }

    private void ScheduleRequestIdr(string stream = "camera")
    {
        bool isScreen = string.Equals(stream, "screen", StringComparison.OrdinalIgnoreCase);
        long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        if (isScreen)
        {
            long prevScr = Interlocked.Read(ref _lastScreenIdrRequestTicks);
            if (prevScr != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(prevScr, nowTicks).TotalMilliseconds < 500.0) return;
            if (Interlocked.CompareExchange(ref _lastScreenIdrRequestTicks, nowTicks, prevScr) != prevScr) return;
            if (Server.SendControlJson("{\"type\":\"request_idr\",\"stream\":\"screen\"}"))
                Interlocked.Increment(ref _idrRequestsSent);
            return;
        }
        long prevTicks = Interlocked.Read(ref _lastIdrRequestTicks);
        if (prevTicks != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(prevTicks, nowTicks).TotalMilliseconds < 500.0) return;
        if (Interlocked.CompareExchange(ref _lastIdrRequestTicks, nowTicks, prevTicks) != prevTicks) return;
        if (Server.SendControlJson("{\"type\":\"request_idr\",\"stream\":\"camera\"}"))
        {
            Interlocked.Exchange(ref _lastIdrRequestQpcTicks, nowTicks);
            Interlocked.Increment(ref _idrRequestsSent);
        }
    }

    private void RequestVideoNack(ushort startSeq, ushort endSeq, string stream = "camera")
    {
        if (!Server.IsAuthenticated || _state is VoceSessionState.Stopping or VoceSessionState.Idle or VoceSessionState.Error)
            return;
        string json = $"{{\"type\":\"nack\",\"stream\":\"{stream}\",\"ranges\":[[{startSeq},{endSeq}]]}}";
        if (Server.SendControlJson(json))
            Interlocked.Increment(ref _nackRequestsSent);
    }

    private void DisposeCandidateServer()
    {
        DtlsSrtpServer? cand;
        lock (_serverSwapLock)
        {
            cand = _candidateServer;
            _candidateServer = null;
            _pendingWifiMigrationPaired = null;
            _pendingWifiOfferAck = null;
            _pendingWifiOfferTid = null;
            _pendingWifiOfferSessionId = null;
        }
        try { cand?.Dispose(); } catch { }
    }

    private void PromoteCandidateServer(DtlsSrtpServer candidate, ActiveHotspotInfo hsInfo, QrPairingPayload qr, string deviceModel)
    {
        DtlsSrtpServer oldUsb;
        lock (_serverSwapLock)
        {
            if (!ReferenceEquals(_candidateServer, candidate)) return;
            oldUsb = Server;
            Server = candidate;
            _candidateServer = null;
            _pendingWifiOfferAck = null;
            _pendingWifiMigrationPaired = null;
            _pendingWifiOfferTid = null;
            _pendingWifiOfferSessionId = null;
        }
        WireServerEvents(candidate);
        AdvanceVideoSessionGeneration();
        lock (_usbGate)
        {
            _approvedUsbPeer = null;
            _usbInvite = null;
            PendingUsbPeer = null;
            PendingUsbPairingCode = null;
        }
        PairedPhoneName = deviceModel;
        ActiveHotspot = hsInfo;
        ActiveNetworkMode = "Hotspot PC";
        ActiveBandLabel = hsInfo.RequestedBandLabel;
        ActiveTransportPathLabel = $"Hotspot PC ({hsInfo.VirtualAdapterName})";
        CurrentQr = qr;
        CurrentQrPng = null;
        MigrationCoordinator.AttachPrimary(candidate.CertFingerprintSha256Hex, ActivePathKind.WifiHotspot);
        StartClockSyncLoop();
        try { oldUsb.Dispose(); } catch { }
        SetStep(8, $"08 — Migrato su Hotspot PC ({hsInfo.LocalIpv4})", VoceSessionState.Connected);
        Log.Info("HOTSPOT", "MIGRATE_OK", $"Migrazione USB -> Hotspot completata ({hsInfo.LocalIpv4})");
        Notify();
    }

    public void StartCameraAsync()
    {
        _ = Task.Run(() =>
        {
            if (_disposed) return;
            try { VirtualCameraStatusText = VirtualCameraManager.StartForCurrentUser(); }
            catch (Exception ex) { VirtualCameraStatusText = "Voce Camera: " + ex.Message; }
            if (_disposed) { VirtualCameraManager.StopForCurrentUser(); return; }
            Log.Info("VCAM", "START", VirtualCameraStatusText);
            Notify();
        });
    }

    private volatile bool _startingWifi;
    private bool PreferWifi => _startingWifi || TransportPreference == TransportPreference.Wifi ||
        (TransportPreference == TransportPreference.Auto && ActiveHotspot != null);

    public void SetTransportPreference(TransportPreference pref)
    {
        TransportPreference = pref;
        UsbDiscovery.SetPaused(PreferWifi);
        Log.Info("TRANSPORT", "PREF_CHANGE", $"Preferenza trasporto: {pref}");
        Notify();
    }

    public void TriggerManualUsbSearch()
    {
        if (PreferWifi)
        {
            LastUsbSearchStatus = "Ricerca USB sospesa in modalità Wi-Fi.";
            Notify();
            return;
        }
        if (!Server.IsAuthenticated)
        {
            lock (_usbGate)
            {
                if (_usbInvite != null) Server.Stop();
                _usbInvite = null;
                _approvedUsbPeer = null;
                PendingUsbPeer = null;
                PendingUsbPairingCode = null;
                UsbDiscovery.RenewCode();
            }
        }
        UsbDiscovery.SetPaused(false);
        UsbSearchSeq++;
        LastUsbSearchStatus = $"Ricerca #{UsbSearchSeq} avviata ({DateTime.Now:HH:mm:ss})...";
        UsbDiscovery.SearchNow();
        Notify();
    }

    public void ConfirmUsbPairing()
    {
        lock (_usbGate)
        {
        var peer = PendingUsbPeer;
        if (peer is null || PendingUsbPairingCode == null || Server.IsAuthenticated) return;
        // Non persistere in PeerStore prima dell'handshake DTLS autenticato da entrambi i lati!
        _approvedUsbPeer = peer;
        PendingUsbPairingCode = null;
        Log.Info("USB", "PAIR_CODE_APPROVED", $"Codice confermato per {peer.Name}; avvio DTLS-SRTP...");
        StartUsbSessionForPeer(peer);
        }
        Notify();
    }

    public bool StartUsbSessionForPeer(DiscoveredUsbPeer peer)
    {
        try
        {
            if (Server.IsAuthenticated) return true;
            if (!Server.IsListening || !string.Equals(Server.BoundIp, peer.LocalUsbIp, StringComparison.OrdinalIgnoreCase))
            {
                Server.StartListening(peer.LocalUsbIp, DtlsSrtpServer.DefaultPort);
            }
            if (_usbInvite == null || _usbInvite.IsExpired() || _usbInvite.Ip != Server.BoundIp)
                _usbInvite = Server.CreatePairingSession("USB-C", "LAN", "", ttlSeconds: 60);
            var session = _usbInvite;
            LastUsbSearchStatus = "PC confermato. Conferma anche sul telefono.";
            CurrentQrPng = null;
            bool sent = UsbDiscovery.SendPairAccept(peer, session.SessionId, session.Token, session.Port);
            if (!sent)
            {
                Log.Error("USB", "ACCEPT_SEND_FAIL", $"Invio pair_accept fallito verso {peer.PeerIp}");
                return false;
            }
            ActiveNetworkMode = "USB-C";
            ActiveTransportPathLabel = $"USB-C ({peer.AdapterName})";
            SetStep(6, $"06 — Handshake DTLS USB-C con {peer.Name}...", VoceSessionState.WaitingForPhone);
            Log.Info("USB", "ACCEPT_SENT", $"Invitato {peer.Name} a connettersi via DTLS-SRTP su {peer.LocalUsbIp}:{session.Port}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("USB", "START_FAIL", ex.Message);
            LastError = ex.Message;
            Notify();
            return false;
        }
    }

    public void RejectUsbPairing()
    {
        UsbDiscovery.SetPaused(true);
        LastUsbSearchStatus = "Rifiutato. Premi Cerca ora per riprovare.";
        PendingUsbPeer = null;
        PendingUsbPairingCode = null;
        Log.Info("USB", "PAIR_REJECTED", "Abbinamento USB-C rifiutato dall'utente.");
        Notify();
    }

    public void ForgetPeer(string peerId)
    {
        PeerStore.Remove(peerId);
        Log.Info("PAIRING", "PEER_FORGOTTEN", $"Dispositivo rimosso: {peerId}");
        Notify();
    }

    public HotspotCapabilities ProbeHotspotCapabilities() => Hotspot.ProbeCapabilities();

    public IReadOnlyList<AudioEndpointInfo> GetRenderEndpoints() => AudioEndpoints.GetRenderEndpoints();

    /// <summary>
    /// Sequenza reale 01..08 per avviare hotspot BE200, socket UDP DTLS-SRTP e generare il QR v2 scansionabile.
    /// </summary>
    /// <summary>
    /// Riconcilia lo stato dell'hotspot Windows all'avvio:
    /// - Se trova un hotspot creato da VOCE (match SSID DPAPI), ripristina listener UDP e QR.
    /// - Se trova un hotspot esterno, NON lo spegne né lo sovrascrive e spiega all'utente.
    /// </summary>
    public async Task<bool> ReconcileHotspotOnStartupAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            if (_disposed || _state is VoceSessionState.StreamingAv or VoceSessionState.StreamingVideo or VoceSessionState.StreamingAudio)
                return false;

            var rec = await Hotspot.ReconcileStateAsync();
            if (rec.Kind == HotspotReconcileKind.ReclaimedVoceHotspot && rec.Info is { } info)
            {
                ActiveHotspot = info;
                ActiveNetworkMode = "Hotspot PC";
                ActiveBandLabel = info.RequestedBandLabel;
                if (info.Diagnostics is { } d) HotspotDiagnosticsText = d.ToRedactedSummary();

                var bindRes = await SocketBindRetryHelper.ExecuteWithBindRetryAsync(
                    () => Server.StartListening(info.LocalIpv4, DtlsSrtpServer.DefaultPort),
                    TimeSpan.FromSeconds(8));
                if (bindRes.Success)
                {
                    CurrentQr = Server.CreatePairingSession(info.Ssid, info.SecurityLabel, info.Passphrase, ttlSeconds: 180);
                    CurrentQrPng = CurrentQr.RenderQrPng(pixelsPerModule: 10);
                    SetStep(6, "06 — Hotspot VOCE recuperato dopo riavvio. QR pronto.", VoceSessionState.WaitingForPhone);
                    Log.Info("HOTSPOT", "RECLAIMED", $"Recuperato hotspot VOCE {info.Ssid} su {info.LocalIpv4}:{DtlsSrtpServer.DefaultPort}");
                    return true;
                }

                LastError = bindRes.ErrorMessage ?? $"Bind UDP fallito su hotspot recuperato ({bindRes.LastSocketError}).";
                LastErrorSolution = "Verifica che nessun'altra istanza VOCE occupi la porta UDP 48720.";
                Log.Error("HOTSPOT", "RECLAIM_BIND_FAIL", LastError);
                SetState(VoceSessionState.Error);
                return false;
            }

            if (rec.Kind == HotspotReconcileKind.ExternalHotspotActive)
            {
                LastError = rec.Message;
                LastErrorSolution = "Disattiva l'hotspot esterno dalle Impostazioni di Windows oppure usa 'Utilizza rete Wi-Fi esistente (LAN)'.";
                SetupStepMessage = rec.Message;
                Log.Info("HOTSPOT", "EXTERNAL_DETECTED", $"Hotspot esterno rilevato ({rec.ExternalSsid ?? "sconosciuto"}); lasciato attivo.");
                Notify();
                return false;
            }

            return false;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task<bool> CreateHotspotAndStartReceiverAsync(RequestedBand band = RequestedBand.Prefer6Ghz)
    {
        CancellationTokenSource startCts;
        lock (_hotspotCtsLock)
        {
            _hotspotStartCts?.Cancel();
            _hotspotStartCts?.Dispose();
            _hotspotStartCts = new CancellationTokenSource();
            startCts = _hotspotStartCts;
        }
        var ct = startCts.Token;

        await _lifecycleLock.WaitAsync();
        try
        {
            ct.ThrowIfCancellationRequested();
            LastError = null;
            LastErrorSolution = null;
            if (_state is VoceSessionState.StreamingAv or VoceSessionState.StreamingVideo or VoceSessionState.StreamingAudio)
            {
                LastError = "Termina la diretta prima di cambiare rete.";
                Notify();
                return false;
            }
            if (Server.IsAuthenticated && ActiveNetworkMode == "Hotspot PC") return true;
            if (_isHotspotBusy) return false;
            _isHotspotBusy = true;
            _startingWifi = true;
            UsbDiscovery.SetPaused(true);
            bool transfer = Server.IsAuthenticated && ActiveNetworkMode == "USB-C";
            SetStep(1, "01 — Inizializzazione scheda Wi-Fi", VoceSessionState.Initializing);
            var caps = Hotspot.ProbeCapabilities();
            Log.Info("HOTSPOT", "PROBE", $"6GHz={caps.Supports6Ghz}, 5GHz={caps.Supports5Ghz}, 2.4GHz={caps.Supports24Ghz}, WPA3={caps.SupportsWpa3}");

            SetStep(2, "02 — Creazione hotspot Windows", VoceSessionState.HotspotStarting);
            var res = await Hotspot.StartSessionHotspotAsync(band, ct);
            if (Hotspot.LastDiagnostics is { } failDiag)
                HotspotDiagnosticsText = failDiag.ToRedactedSummary();
            if (!res.Success || res.Info is null)
            {
                LastError = res.Message;
                LastErrorSolution = "Puoi riprovare, aprire le impostazioni Hotspot mobile di Windows, oppure premere 'Utilizza rete Wi-Fi esistente'.";
                Log.Error("HOTSPOT", "START_FAIL", $"{res.Message} | {HotspotDiagnosticsText}");
                SetState(VoceSessionState.Error);
                return false;
            }

            if (res.Info.Diagnostics is { } okDiag)
                HotspotDiagnosticsText = okDiag.ToRedactedSummary();

            var invite = QrPairingPayload.CreateNew(res.Info.Ssid, res.Info.SecurityLabel, res.Info.Passphrase,
                res.Info.LocalIpv4, DtlsSrtpServer.DefaultPort, Server.CertFingerprintSha256Hex, Environment.MachineName, 180);

            if (transfer && Server.IsAuthenticated)
            {
                // Listener separato: prepara il percorso hotspot SENZA chiudere il listener USB funzionante!
                DisposeCandidateServer();
                string identityPath = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Voce", "dtls-identity.bin");
                var candidate = new DtlsSrtpServer(identityFile: identityPath) { PeerStore = PeerStore };
                var candBind = await SocketBindRetryHelper.ExecuteWithBindRetryAsync(
                    () => candidate.StartListening(res.Info.LocalIpv4, DtlsSrtpServer.DefaultPort),
                    TimeSpan.FromSeconds(8));
                if (!candBind.Success)
                {
                    candidate.Dispose();
                    LastError = candBind.ErrorMessage ?? $"Bind UDP candidato fallito ({candBind.LastSocketError}).";
                    Log.Error("HOTSPOT", "CAND_BIND_FAIL", $"{LastError} (tentativi={candBind.Attempts}, {candBind.ElapsedMs}ms)");
                    Notify();
                    return false;
                }
                var candQr = candidate.CreatePairingSession(res.Info.Ssid, res.Info.SecurityLabel, res.Info.Passphrase, ttlSeconds: 180, prepared: invite);
                var pairedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                int promoted = 0;
                candidate.PhonePaired += deviceModel =>
                {
                    pairedTcs.TrySetResult(true);
                    // Promozione automatica anche se il telefono scansiona manualmente il QR di fallback dopo il timeout
                    if (Interlocked.CompareExchange(ref promoted, 1, 0) == 0)
                    {
                        PromoteCandidateServer(candidate, res.Info, candQr, deviceModel);
                    }
                };

                string tid = Guid.NewGuid().ToString("N")[..12];
                string sid = !string.IsNullOrEmpty(_activeUsbSessionId) ? _activeUsbSessionId : Server.CurrentSessionId;
                if (string.IsNullOrEmpty(sid))
                {
                    DisposeCandidateServer();
                    LastError = "Sessione USB senza identificativo: impossibile correlare tid e sid dell'offerta hotspot.";
                    Log.Error("HOTSPOT", "WIFI_OFFER_SID_MISSING", LastError);
                    Notify();
                    return false;
                }
                var ackTcs = new TaskCompletionSource<WifiOfferAckResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_serverSwapLock)
                {
                    _candidateServer = candidate;
                    _pendingWifiOfferTid = tid;
                    _pendingWifiOfferSessionId = sid;
                    _pendingWifiOfferAck = ackTcs;
                    _pendingWifiMigrationPaired = pairedTcs;
                }

                bool sent = Server.SendControlJson(JsonSerializer.Serialize(new { type = "wifi_offer", tid, sid, uri = invite.ToUriString() }));
                if (!sent)
                {
                    Log.Error("HOTSPOT", "WIFI_OFFER_SEND_FAIL", "Invio wifi_offer su USB fallito. Connessione USB mantenuta.");
                    DisposeCandidateServer();
                    LastError = "Impossibile inviare l'invito hotspot sul canale USB. Collegamento USB mantenuto attivo.";
                    Notify();
                    return false;
                }

                // Attendi ACK esplicito (o rifiuto) con tid esattamente corrispondente (max 2000 ms)
                var winner = await Task.WhenAny(ackTcs.Task, Task.Delay(2000));
                if (winner != ackTcs.Task)
                {
                    Log.Info("HOTSPOT", "WIFI_OFFER_TIMEOUT", $"Nessun wifi_offer_ack entro 2000 ms ({tid}). USB mantenuto attivo; QR disponibile.");
                    ActiveHotspot = res.Info;
                    ActiveBandLabel = res.Info.RequestedBandLabel;
                    CurrentQr = candQr;
                    CurrentQrPng = candQr.RenderQrPng(pixelsPerModule: 10);
                    SetStep(6, "06 — Timeout conferma telefono. USB attivo; QR hotspot pronto.", VoceSessionState.Ready);
                    return false;
                }

                var ackRes = await ackTcs.Task;
                if (ackRes.Kind == WifiOfferAckKind.Rejected)
                {
                    Log.Info("HOTSPOT", "WIFI_OFFER_REJECTED", $"Migrazione rifiutata dal telefono ({ackRes.Reason}). USB mantenuto.");
                    DisposeCandidateServer();
                    LastCommandStatus = $"Passaggio a Wi-Fi rifiutato dal telefono ({ackRes.Reason}). USB attivo.";
                    Notify();
                    return false;
                }

                Log.Info("HOTSPOT", "WIFI_OFFER_ACK", $"Invito hotspot confermato ({tid}); attesa handshake DTLS hotspot...");
                SetStep(6, "06 — Attesa connessione DTLS su hotspot (USB resta attivo)...", VoceSessionState.Ready);
                var pairWinner = await Task.WhenAny(pairedTcs.Task, Task.Delay(20_000));
                if (pairWinner != pairedTcs.Task || !await pairedTcs.Task)
                {
                    Log.Info("HOTSPOT", "WIFI_MIGRATE_FALLBACK", "Handshake DTLS hotspot non completato. USB mantenuto; QR disponibile.");
                    ActiveHotspot = res.Info;
                    ActiveBandLabel = res.Info.RequestedBandLabel;
                    CurrentQr = candQr;
                    CurrentQrPng = candQr.RenderQrPng(pixelsPerModule: 10);
                    SetStep(6, "06 — Passaggio hotspot non riuscito. USB attivo; scansiona il QR per riprovare.", VoceSessionState.Ready);
                    return false;
                }

                return true;
            }

            StopClockSyncLoop();
            lock (_usbGate)
            {
                _approvedUsbPeer = null;
                _usbInvite = null;
                PendingUsbPeer = null;
                PendingUsbPairingCode = null;
            }
            TransportPreference = TransportPreference.Auto;
            ActiveHotspot = res.Info;
            ActiveNetworkMode = "Hotspot PC";
            ActiveBandLabel = res.Info.RequestedBandLabel;

            SetStep(3, "03 — Configurazione rete locale", VoceSessionState.HotspotReady);
            Log.Info("HOTSPOT", "READY", $"Interfaccia {res.Info.VirtualAdapterName} IP {res.Info.LocalIpv4}");

            SetStep(4, "04 — Avvio ricevitore DTLS-SRTP", VoceSessionState.ReceiverListening);
            var bindRes = await SocketBindRetryHelper.ExecuteWithBindRetryAsync(
                () => Server.StartListening(res.Info.LocalIpv4, DtlsSrtpServer.DefaultPort),
                TimeSpan.FromSeconds(8),
                ct);
            if (!bindRes.Success)
            {
                // Rollback osservabile solo se creato da Voce in questo avvio; evita QR fantasma
                string rbNote = "";
                if (Hotspot.CreatedByVoce)
                {
                    var rb = await Hotspot.StopIfCreatedByVoceAsync();
                    rbNote = rb.StillRunning
                        ? $" | ATTENZIONE: rollback non completato — Windows risulta ancora {rb.FinalState} ({rb.Message})."
                        : " | Rollback completato (Windows Off).";
                    if (!rb.StillRunning)
                    {
                        ActiveHotspot = null;
                        ActiveNetworkMode = "Nessuna";
                        ActiveBandLabel = "—";
                    }
                }
                CurrentQr = null;
                CurrentQrPng = null;
                LastError = (bindRes.ErrorMessage ?? $"Bind UDP fallito ({bindRes.LastSocketError}).") + rbNote;
                LastErrorSolution = "Verifica che nessun'altra istanza VOCE occupi la porta UDP 48720 e riprova.";
                Log.Error("HOTSPOT", "BIND_FAIL", $"{LastError} (tentativi={bindRes.Attempts}, {bindRes.ElapsedMs}ms) | {HotspotDiagnosticsText}");
                SetState(VoceSessionState.Error);
                return false;
            }
            if (!string.IsNullOrEmpty(Hotspot.LastPersistenceWarning))
                Log.Error("HOTSPOT", "PERSIST_WARN", Hotspot.LastPersistenceWarning);
            Log.Info("HOTSPOT", "BIND_OK", $"Bind UDP {res.Info.LocalIpv4}:{DtlsSrtpServer.DefaultPort} ok (tentativi={bindRes.Attempts}, {bindRes.ElapsedMs}ms)");

            SetStep(5, "05 — Generazione QR monouso", VoceSessionState.WaitingForPhone);
            CurrentQr = Server.CreatePairingSession(res.Info.Ssid, res.Info.SecurityLabel, res.Info.Passphrase, ttlSeconds: 180, prepared: invite);
            CurrentQrPng = CurrentQr.RenderQrPng(pixelsPerModule: 10);

            SetStep(6, "06 — In attesa del telefono...", VoceSessionState.WaitingForPhone);
            Log.Info("PAIRING", "QR_CREATED", CurrentQr.ToString());
            return true;
        }
        catch (OperationCanceledException)
        {
            Log.Info("HOTSPOT", "START_CANCELLED", "Avvio hotspot annullato durante la chiusura o stop.");
            return false;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            LastErrorSolution = "Verifica permessi di rete e firewall oppure usa la modalità LAN esistente.";
            Log.Error("HOTSPOT", "EXCEPTION", ex.Message);
            SetState(VoceSessionState.Error);
            return false;
        }
        finally
        {
            _isHotspotBusy = false;
            _startingWifi = false;
            UsbDiscovery.SetPaused(PreferWifi);
            if (_state == VoceSessionState.Error && Server.IsAuthenticated) SetState(VoceSessionState.Ready);
            _lifecycleLock.Release();
        }
    }

    /// <summary>
    /// Percorso alternativo immediato: utilizza la rete Wi-Fi/LAN privata esistente senza hotspot Windows.
    /// </summary>
    public async Task<bool> UseExistingLanAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            LastError = null;
            LastErrorSolution = null;
            SetStep(3, "03 — Rilevamento rete Wi-Fi/LAN esistente", VoceSessionState.Initializing);
            var lan = HotspotManager.GetActiveLocalLanIpv4();
            if (lan is null)
            {
                LastError = "Nessuna interfaccia Wi-Fi o Ethernet privata attiva trovata.";
                LastErrorSolution = "Connetti il PC al Wi-Fi locale oppure premi CREA HOTSPOT.";
                SetState(VoceSessionState.Error);
                return false;
            }

            ActiveNetworkMode = "LAN locale";
            ActiveBandLabel = lan.Value.AdapterName;
            _activeSubnetCidr = lan.Value.Cidr;
            ActiveHotspot = null;

            SetStep(4, $"04 — Avvio ricevitore su {lan.Value.Ip}:{DtlsSrtpServer.DefaultPort}", VoceSessionState.ReceiverListening);
            Server.StartListening(lan.Value.Ip, DtlsSrtpServer.DefaultPort);

            SetStep(5, "05 — Generazione QR LAN monouso", VoceSessionState.WaitingForPhone);
            CurrentQr = Server.CreatePairingSession(ssid: "", security: "LAN", passphrase: "", ttlSeconds: 180);
            CurrentQrPng = CurrentQr.RenderQrPng(pixelsPerModule: 10);

            SetStep(6, $"06 — In attesa del telefono su {lan.Value.Ip}...", VoceSessionState.WaitingForPhone);
            Log.Info("PAIRING", "QR_LAN_CREATED", CurrentQr.ToString());
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            LastErrorSolution = "Verifica che la porta UDP 48720 non sia occupata e che il profilo di rete sia Privato.";
            Log.Error("LAN", "START_FAIL", ex.Message);
            SetState(VoceSessionState.Error);
            return false;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public void RegenerateQr()
    {
        if (!Server.IsListening || string.IsNullOrEmpty(Server.BoundIp) || Server.BoundPort <= 0)
        {
            LastError = "Il ricevitore UDP non è in ascolto. Avvia prima hotspot o modalità LAN.";
            Notify();
            return;
        }
        bool isLan = ActiveNetworkMode == "LAN locale" || ActiveHotspot is null;
        string ssid = isLan ? "" : ActiveHotspot!.Ssid;
        string sec = isLan ? "LAN" : ActiveHotspot!.SecurityLabel;
        string pwd = isLan ? "" : ActiveHotspot!.Passphrase;
        CurrentQr = Server.CreatePairingSession(ssid, sec, pwd, ttlSeconds: 180);
        CurrentQrPng = CurrentQr.RenderQrPng(pixelsPerModule: 10);
        SetStep(6, "06 — Nuovo QR generato. In attesa del telefono...", VoceSessionState.WaitingForPhone);
        Log.Info("PAIRING", "QR_REGENERATED", CurrentQr.ToString());
        Notify();
    }

    public void EnsureAudioOutputStarted(string? preferredDeviceId = null)
    {
        if (AudioOutput.IsRunning && (preferredDeviceId is null || AudioOutput.ActiveDeviceId == preferredDeviceId))
            return;

        string? id = preferredDeviceId ?? AudioEndpoints.FindPreferredVbCableInput()?.Id;
        if (string.IsNullOrEmpty(id))
        {
            throw new InvalidOperationException("VB-CABLE (CABLE Input) non trovato. Installalo manualmente da https://vb-audio.com/Cable/ (nessun ripiego sugli altoparlanti).");
        }
        AudioOutput.Start(id);
    }

    /// <summary>
    /// Riproduce realmente un tono sinusoidale 440 Hz a −24 dBFS per 1500 ms sull'endpoint selezionato.
    /// </summary>
    public async Task<string> TriggerTestToneAsync(string? deviceId = null, double freqHz = 440.0, int durationMs = 1500, float levelDbfs = -24f)
    {
        try
        {
            EnsureAudioOutputStarted(deviceId);
            IsTestTonePlaying = true;
            AudioOutput.TriggerTestTone(freqHz, durationMs, levelDbfs);
            Log.Info("AUDIO", "TEST_TONE_START", $"Tono {freqHz:0} Hz a {levelDbfs:0} dBFS per {durationMs} ms su {AudioOutput.ActiveDeviceName}");
            Notify();
            await Task.Delay(durationMs + 100);
            IsTestTonePlaying = false;
            Notify();
            return $"Tono test completato su {AudioOutput.ActiveDeviceName} ({freqHz:0} Hz, {levelDbfs:0} dBFS).";
        }
        catch (Exception ex)
        {
            IsTestTonePlaying = false;
            Log.Error("AUDIO", "TEST_TONE_FAIL", ex.Message);
            Notify();
            return $"Errore test tono: {ex.Message}";
        }
    }

    public bool SendCameraCommand(string property, object value)
    {
        long rev = Interlocked.Increment(ref _cmdRevision);
        string id = $"cmd-{rev}";
        long expMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 3000;
        string json = JsonSerializer.Serialize(new
        {
            type = "camera_cmd",
            id,
            epoch = _controlEpoch,
            rev,
            prop = property,
            value,
            expMs
        });
        bool sent = Server.SendControlJson(json);
        Log.Info("CONTROL", sent ? "CMD_SENT" : "CMD_DROPPED", $"{property}={value} ({id})");
        return sent;
    }

    public bool SendAudioConfig(object configPayload)
    {
        string json = JsonSerializer.Serialize(new { type = "audio_config", payload = configPayload });
        return Server.SendControlJson(json);
    }

    public bool RequestScreenStart(string presetId, bool includeAudio)
    {
        string requestId = $"scr-{Interlocked.Increment(ref _screenRequestRevision)}";
        string json = JsonSerializer.Serialize(new
        {
            type = "screen_start_req",
            requestId,
            preset = presetId,
            includeAudio,
            preferredFormat = new { width = 1920, height = 1080, fpsNum = 60, fpsDen = 1, colorMatrix = "bt709", colorTransfer = "sdr" }
        });
        bool sent = Server.SendControlJson(json);
        if (sent)
        {
            ScreenConsentState = ScreenConsentContract.AwaitingConsent;
            ScreenConsentDetail = "Richiesta inviata al telefono: conferma la condivisione schermo su Android.";
        }
        Log.Info("SCREEN", sent ? "START_REQ_SENT" : "START_REQ_DROPPED", $"preset={presetId} includeAudio={includeAudio} requestId={requestId}");
        Notify();
        return sent;
    }

    public bool RequestScreenStop()
    {
        string requestId = $"scr-{Interlocked.Increment(ref _screenRequestRevision)}";
        bool sent = Server.SendControlJson(JsonSerializer.Serialize(new { type = "screen_stop_req", requestId }));
        Log.Info("SCREEN", sent ? "STOP_REQ_SENT" : "STOP_REQ_DROPPED", $"Richiesta stop condivisione schermo requestId={requestId}");
        Notify();
        return sent;
    }

    public bool SendColorConfig(object colorPayload)
    {
        string json = JsonSerializer.Serialize(new { type = "color_config", payload = colorPayload });
        return Server.SendControlJson(json);
    }

    public bool SendCameraConfig(object cameraPayload)
    {
        string json = JsonSerializer.Serialize(new { type = "camera_config", payload = cameraPayload });
        return Server.SendControlJson(json);
    }

    public bool SendScreenConfig(object screenPayload)
    {
        string json = JsonSerializer.Serialize(new { type = "screen_config", payload = screenPayload });
        return Server.SendControlJson(json);
    }

    public bool SendSourceToggle(string source, bool enabled)
    {
        string json = JsonSerializer.Serialize(new { type = "source_toggle", source, enabled });
        return Server.SendControlJson(json);
    }

    private void TryAutoStartAudioOutput()
    {
        if (AudioOutput.IsRunning) return;
        try
        {
            EnsureAudioOutputStarted(SelectedRenderEndpointId);
        }
        catch (Exception ex)
        {
            AudioOutputStatus = ex.Message;
            Log.Error("WASAPI", "AUTO_START_FAIL", ex.Message);
        }
    }

    public void SetMute(bool muted)
    {
        IsMuted = muted;
        SendAudioConfig(new { muted });
        Notify();
    }

    public void SetVideoPaused(bool paused)
    {
        IsVideoPaused = paused;
        SendCameraCommand("videoPaused", paused);
        Notify();
    }

    public void SetManualSyncTrimMs(long audioTrimMs, long videoTrimMs)
    {
        SyncScheduler.SetManualTrimMs(audioTrimMs, videoTrimMs);
        Log.Info("SYNC", "TRIM_SET", $"Trim manuale: audio={audioTrimMs} ms, video={videoTrimMs} ms");
        Notify();
    }

    public void ConfigureColorGrade(CubeLut3D? lut, ColorGradeParams grade)
    {
        lock (_colorLock)
        {
            _colorGrade = grade;
            if (!grade.Bypass)
            {
                try
                {
                    _colorPipeline ??= new GpuColorPipeline(allowWarpFallback: true);
                    if (lut is not null) _colorPipeline.UploadLut(lut);
                    else _colorPipeline.UploadLut(CubeLut3D.CreateIdentity(17));
                }
                catch (Exception ex)
                {
                    Log.Error("COLOR", "GPU_INIT_FAIL", ex.Message);
                    _colorGrade = grade with { Bypass = true };
                }
            }
        }
    }

    private byte[] ApplyColorGradeIfEnabled(byte[] bgra, int width, int height)
    {
        lock (_colorLock)
        {
            if (_colorGrade.Bypass || _colorPipeline is null) return bgra;
            try
            {
                if (_gradedBgraScratch.Length < bgra.Length) _gradedBgraScratch = new byte[bgra.Length];
                _colorPipeline.ProcessBgraFrame(bgra, _gradedBgraScratch.AsSpan(0, bgra.Length), width, height, _colorGrade);
                return _gradedBgraScratch;
            }
            catch (Exception ex)
            {
                Log.Error("COLOR", "GPU_FRAME_ERR", ex.Message);
                return bgra;
            }
        }
    }

    private byte[]? ApplyColorGradeFromP010IfEnabled(byte[] p010, int width, int height, VideoColorMetadata? colorInfo)
    {
        lock (_colorLock)
        {
            if (_colorGrade.Bypass || _colorPipeline is null) return null;
            int dstBytes = width * height * 4;
            try
            {
                if (_gradedBgraScratch.Length < dstBytes) _gradedBgraScratch = new byte[dstBytes];
                bool isHlg = colorInfo?.IsHlg == true;
                bool isFullRange = colorInfo?.IsFullRange == true;
                bool isBt601 = colorInfo?.Matrix == VideoColorMatrix.Bt601Limited;
                _colorPipeline.ProcessP010ToBgraFrame(
                    p010.AsSpan(0, width * height * 3),
                    _gradedBgraScratch.AsSpan(0, dstBytes),
                    width, height, _colorGrade, isHlg, isFullRange, isBt601);
                return _gradedBgraScratch;
            }
            catch (Exception ex)
            {
                Log.Error("COLOR", "GPU_P010_FRAME_ERR", ex.Message);
                return null;
            }
        }
    }

    private unsafe byte[] ConvertBgraToNv12Reusable(byte[] bgra, int width, int height)
    {
        int ySize = width * height;
        int total = ySize + ySize / 2;
        if (_gradedNv12Scratch.Length < total) _gradedNv12Scratch = new byte[total];
        byte[] dst = _gradedNv12Scratch;
        int bands = height < 64 ? 1 : Math.Clamp(Environment.ProcessorCount, 1, 16);
        int chromaRows = height / 2;
        // BT.709 limited-range esatto (coefficienti interi x1024 >> 10), passata a bande unsafe zero bounds-check
        Parallel.For(0, bands, band =>
        {
            int cyStart = band * chromaRows / bands;
            int cyEnd = (band + 1) * chromaRows / bands;
            fixed (byte* sb = bgra)
            fixed (byte* db = dst)
            {
                for (int cy = cyStart; cy < cyEnd; cy++)
                {
                    int y0 = cy * 2;
                    int y1 = y0 + 1;
                    byte* s0 = sb + y0 * width * 4;
                    byte* s1 = sb + y1 * width * 4;
                    byte* d0 = db + y0 * width;
                    byte* d1 = db + y1 * width;
                    byte* duv = db + ySize + cy * width;
                    for (int x = 0; x < width; x += 2)
                    {
                        int p0 = x * 4;
                        int b00 = s0[p0], g00 = s0[p0 + 1], r00 = s0[p0 + 2];
                        int b01 = s0[p0 + 4], g01 = s0[p0 + 5], r01 = s0[p0 + 6];
                        int b10 = s1[p0], g10 = s1[p0 + 1], r10 = s1[p0 + 2];
                        int b11 = s1[p0 + 4], g11 = s1[p0 + 5], r11 = s1[p0 + 6];

                        int yv00 = ((187 * r00 + 629 * g00 + 64 * b00 + 512) >> 10) + 16;
                        int yv01 = ((187 * r01 + 629 * g01 + 64 * b01 + 512) >> 10) + 16;
                        int yv10 = ((187 * r10 + 629 * g10 + 64 * b10 + 512) >> 10) + 16;
                        int yv11 = ((187 * r11 + 629 * g11 + 64 * b11 + 512) >> 10) + 16;

                        d0[x] = (byte)(yv00 < 16 ? 16 : yv00 > 235 ? 235 : yv00);
                        d0[x + 1] = (byte)(yv01 < 16 ? 16 : yv01 > 235 ? 235 : yv01);
                        d1[x] = (byte)(yv10 < 16 ? 16 : yv10 > 235 ? 235 : yv10);
                        d1[x + 1] = (byte)(yv11 < 16 ? 16 : yv11 > 235 ? 235 : yv11);

                        int ar = (r00 + r01 + r10 + r11 + 2) >> 2;
                        int ag = (g00 + g01 + g10 + g11 + 2) >> 2;
                        int ab = (b00 + b01 + b10 + b11 + 2) >> 2;
                        int u = ((-101 * ar - 338 * ag + 439 * ab + 512) >> 10) + 128;
                        int v = ((439 * ar - 399 * ag - 40 * ab + 512) >> 10) + 128;
                        duv[x] = (byte)(u < 16 ? 16 : u > 240 ? 240 : u);
                        duv[x + 1] = (byte)(v < 16 ? 16 : v > 240 ? 240 : v);
                    }
                }
            }
        });
        return dst;
    }

    public void SetBlackScreen(bool black)
    {
        IsBlackScreen = black;
        SendCameraCommand("blackMode", black);
        Notify();
    }

    public async Task<SessionStopResult> StopSessionAsync(bool alsoStopHotspot = false)
    {
        // Cancella subito un eventuale avvio hotspot in corso così l'uscita non resta bloccata
        if (alsoStopHotspot)
        {
            lock (_hotspotCtsLock)
            {
                try { _hotspotStartCts?.Cancel(); } catch { }
            }
        }

        await _lifecycleLock.WaitAsync();
        try
        {
            SetState(VoceSessionState.Stopping);
            Log.Info("SESSION", "STOP_BEGIN", "Arresto sessione multimediale in corso...");

            Server.SendControlJson("{\"type\":\"stop\",\"reason\":\"pc_stop\"}");
            StopClockSyncLoop();
            DisposeCandidateServer();
            AdvanceVideoSessionGeneration();
            _videoQueue.ResetStats();
            _usbInvite = null;
            _approvedUsbPeer = null;
            _activeUsbSessionId = "";
            Interlocked.Exchange(ref _activeVideoGeneration, 0);
            Server.Stop();
            lock (_opusGate)
            lock (_videoGate)
            {
            AudioOutput.StopTestTone();
            AudioOutput.Stop();
            JitterBuffer.Reset();
            HevcDepacketizer.Reset();
            HevcDepacketizer.ResetStats();
            ScreenDepacketizer.Reset();
            ScreenDepacketizer.ResetStats();
            Server.ResetPacketCounters();
            ApvReassembler.Reset();
            SyncScheduler.ResetOnStop();
            _syncPlayoutQueue.Reset();
            ClockAligner.Reset();
            _opusDecoder?.Dispose();
            _opusDecoder = null;
            _apvDecoder?.Dispose();
            _apvDecoder = null;
            _hevcDecoder?.Dispose();
            _hevcDecoder = null;
            lock (_screenVideoGate)
            {
                _screenHevcDecoder?.Dispose();
                _screenHevcDecoder = null;
            }
            CameraTrackActive = false;
            ScreenTrackActive = false;
            ScreenVideoFps = 0;
            ScreenVideoKbps = 0;
            Interlocked.Exchange(ref _screenDecodedFrames, 0);
            lock (_publishLock)
            {
                _latestCameraW = 0;
                _latestCameraH = 0;
                _latestScreenW = 0;
                _latestScreenH = 0;
            }
            FrameBus.PublishOfflineNeutral(epoch: (uint)Interlocked.Increment(ref _frameBusGeneration));

            }
            CurrentQr = null;
            CurrentQrPng = null;
            PairedPhoneName = "Nessun telefono collegato";
            MeasuredOpusKbps = 0;
            MeasuredOpusDecodeMs = 0;
            MeasuredVideoFps = 0;
            MeasuredVideoKbps = 0;
            VideoPublishFps = 0;
            CompleteVideoFrames = 0;
            IncompleteVideoFrames = 0;
            Interlocked.Exchange(ref _videoDecodedFrames, 0);
            Interlocked.Exchange(ref _videoPublishedUniqueFrames, 0);
            Interlocked.Exchange(ref _idrRequestsSent, 0);
            Interlocked.Exchange(ref _nackRequestsSent, 0);
            Interlocked.Exchange(ref _videoBytesWindow, 0);
            _publishedFramesWindow = 0;
            Volatile.Write(ref _lastIdrRecoveryMs, 0);
            Volatile.Write(ref _lastVideoDecodeMs, 0);
            Volatile.Write(ref _lastOpusDecodedMeter, AudioMeterSnapshot.Silent);
            ActiveVideoCodecLabel = "—";
            ActiveVideoFormatLabel = "—";
            ActiveVideoSource = "NONE";
            ActiveVideoStreamId = 0;
            ActiveVideoRotationDeg = 0;
            ActiveVideoWidth = 0;
            ActiveVideoHeight = 0;
            ScreenConsentState = ScreenConsentContract.Idle;
            ScreenConsentDetail = "Condivisione schermo non attiva.";
            VerifiedAudioBackend = "—";
            IsMuted = false;
            IsVideoPaused = false;
            IsBlackScreen = false;

            HotspotStopResult hsStop = new(true, "NotRequested", "Hotspot non richiesto.", StillRunning: false);
            if (alsoStopHotspot)
            {
                hsStop = await Hotspot.StopIfCreatedByVoceAsync();
                Log.Info("HOTSPOT", hsStop.Success ? "STOP_OK" : "STOP_FAIL", $"{hsStop.Message} (stato={hsStop.FinalState})");
                if (!hsStop.Success && hsStop.StillRunning)
                {
                    LastError = hsStop.Message;
                    SetState(VoceSessionState.Error);
                    return new SessionStopResult(false, true, hsStop.FinalState, hsStop.Message);
                }
                ActiveHotspot = null;
                UsbDiscovery.SetPaused(PreferWifi);
                ActiveBandLabel = "—";
                ActiveNetworkMode = "Nessuna";
            }

            if (ActiveNetworkMode == "USB-C") ActiveNetworkMode = "Nessuna";
            SetStep(0, "Sessione terminata.", VoceSessionState.Idle);
            Log.Info("SESSION", "STOP_DONE", "Risorse audio, video, rete e QR rilasciate.");
            return new SessionStopResult(true, false, hsStop.FinalState, hsStop.Message);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private void OnPhonePaired(string deviceModel)
    {
        PairedPhoneName = deviceModel;
        AdvanceVideoSessionGeneration();
        _videoQueue.ResetStats();
        HevcDepacketizer.ResetStats();
        Server.ResetPacketCounters();
        CompleteVideoFrames = 0;
        IncompleteVideoFrames = 0;
        Interlocked.Exchange(ref _videoDecodedFrames, 0);
        Interlocked.Exchange(ref _videoPublishedUniqueFrames, 0);
        Interlocked.Exchange(ref _idrRequestsSent, 0);
        Interlocked.Exchange(ref _nackRequestsSent, 0);
        Interlocked.Exchange(ref _videoDropoutsOver50Ms, 0);
        Interlocked.Exchange(ref _lastDecodedFrameQpcTicks, 0);
        Volatile.Write(ref _interFrameRingIdx, 0);
        Volatile.Write(ref _interFrameRingCount, 0);
        LastPublishMs = 0;
        Interlocked.Exchange(ref _videoBytesWindow, 0);
        _videoKbpsWindowStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        _publishedWindowStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        _publishedFramesWindow = 0;
        VideoPublishFps = 0;
        MeasuredVideoKbps = 0;
        MeasuredVideoFps = 0;
        Volatile.Write(ref _lastIdrRecoveryMs, 0);
        Volatile.Write(ref _lastIdrRequestQpcTicks, 0);
        // Persisti il peer USB-C SOLO dopo autenticazione DTLS completata!
        _activeVideoGeneration = 0;
        ActiveVideoSource = "NONE";
        ScreenConsentState = ScreenConsentContract.Idle;
        ScreenConsentDetail = "Condivisione schermo non attiva.";
        if (_approvedUsbPeer is { } usbPeer)
        {
            _activeUsbSessionId = Server.CurrentSessionId;
            PeerStore.Upsert(new TrustedPeerRecord(
                usbPeer.PeerId, usbPeer.Name, usbPeer.FingerprintHex, DateTimeOffset.UtcNow, ["USB-C"], IsPreferred: true));
            _usbInvite = null;
            PendingUsbPeer = null;
            LastUsbSearchStatus = "Connessione USB-C autenticata.";
            MigrationCoordinator.AttachPrimary(usbPeer.FingerprintHex, ActivePathKind.UsbC);
            _approvedUsbPeer = null;
        }
        else
        {
            _activeUsbSessionId = "";
            var path = ActiveNetworkMode == "Hotspot PC" ? ActivePathKind.WifiHotspot : ActivePathKind.WifiLan;
            MigrationCoordinator.AttachPrimary(Server.CertFingerprintSha256Hex, path);
        }
        // Nasconde QR subito dopo abbinamento
        CurrentQrPng = null;
        StartClockSyncLoop();
        SetStep(8, $"08 — Connesso a {deviceModel}", VoceSessionState.Connected);
        Log.Info("PAIRING", "PAIRED", $"Telefono autenticato: {deviceModel}");
        Notify();
    }

    private void OnHeartbeat(PhoneHeartbeatEvent hb)
    {
        IsMuted = hb.Muted;
        VerifiedAudioBackend = hb.Backend;
        LastInferMs = hb.InferMs;
        WifiFreqMhz = hb.WifiFreqMhz;
        WifiStd = hb.WifiStd;
        Notify();
    }

    private void OnOpusPacket(OpusPacketEvent evt) => _opusChannel.Writer.TryWrite(evt);
    private void OnVideoPacket(VideoRtpPacketEvent evt)
    {
        // Zero lock, zero mutazioni del depacketizer, zero chiamate DTLS sul thread di ricezione UDP!
        long gen = Volatile.Read(ref _videoSessionGeneration);
        _videoQueue.TryEnqueue(gen, evt);
    }

    private void OnScreenVideoPacket(VideoRtpPacketEvent evt)
    {
        long gen = Volatile.Read(ref _screenSessionGeneration);
        _screenVideoQueue.TryEnqueue(gen, evt);
    }

    private void StartClockSyncLoop()
    {
        StopClockSyncLoop();
        _clockSyncCts = new CancellationTokenSource();
        var ct = _clockSyncCts.Token;
        _ = Task.Run(async () =>
        {
            int count = 0;
            while (!ct.IsCancellationRequested)
            {
                long t1 = QpcClock.NowNs();
                Server.SendControlJson($"{{\"type\":\"clock_sync_req\",\"t1\":{t1}}}");
                count++;
                try { await Task.Delay(count <= 12 ? 120 : 1000, ct); } catch { break; }
            }
        }, ct);
    }

    private void StopClockSyncLoop()
    {
        _clockSyncCts?.Cancel();
        _clockSyncCts?.Dispose();
        _clockSyncCts = null;
    }

    private async Task RunOpusWorkerAsync(CancellationToken ct)
    {
        await foreach (var evt in _opusChannel.Reader.ReadAllAsync(ct))
        {
            lock (_opusGate) if (!_disposed && Server.IsAuthenticated && _state != VoceSessionState.Stopping) ProcessOpusPacketOnWorker(evt);
        }
    }

    private async Task RunVideoWorkerAsync(CancellationToken ct)
    {
        long lastSeenGen = Volatile.Read(ref _videoSessionGeneration);
        while (!ct.IsCancellationRequested)
        {
            bool gotPacket = _videoQueue.TryDequeue(out var item);
            if (!gotPacket)
            {
                if (HevcDepacketizer.HasPendingReorder)
                {
                    try { await Task.Delay(15, ct); } catch (OperationCanceledException) { break; }
                    lock (_videoGate)
                    {
                        if (!_disposed && Server.IsAuthenticated && _state != VoceSessionState.Stopping)
                        {
                            HevcDepacketizer.FlushExpiredReorder(HandleReassembledHevcAu);
                            if (HevcDepacketizer.NeedsIdr) ScheduleRequestIdr();
                        }
                    }
                    continue;
                }
                try
                {
                    if (!await _videoQueue.WaitToReadAsync(ct)) break;
                }
                catch (OperationCanceledException) { break; }
                continue;
            }

            long currentGen = Volatile.Read(ref _videoSessionGeneration);
            lock (_videoGate)
            {
                if (_disposed || !Server.IsAuthenticated || _state == VoceSessionState.Stopping)
                    continue;

                if (currentGen != lastSeenGen)
                {
                    lastSeenGen = currentGen;
                    HevcDepacketizer.Reset();
                    ApvReassembler.Reset();
                    _hevcDecoder?.Dispose();
                    _hevcDecoder = null;
                    _apvDecoder?.Dispose();
                    _apvDecoder = null;
                }

                if (_videoQueue.ConsumePendingOverflow(currentGen))
                {
                    HevcDepacketizer.MarkQueueOverflow();
                    ScheduleRequestIdr();
                }

                if (item.SessionGeneration != currentGen) continue;
                ProcessVideoPacketOnWorker(item.Packet);
            }
        }
    }

    private void ProcessOpusPacketOnWorker(OpusPacketEvent evt)
    {
        try
        {
            _opusDecoder ??= new OpusAudioDecoder(48_000, _activeOpusChannels, 10);
            int needed = _opusDecoder.FrameSizePerChannel * _opusDecoder.Channels;
            if (_opusDecodeScratch.Length < needed) _opusDecodeScratch = new float[needed];
            int decoded = _opusDecoder.DecodeFloat(evt.OpusPayload, _opusDecodeScratch.AsSpan(0, needed));
            if (decoded > 0)
            {
                TryAutoStartAudioOutput();
                MeasuredOpusKbps = _opusDecoder.LastEffectiveKbps;
                MeasuredOpusDecodeMs = _opusDecoder.LastDecodeMs;
                if (_opusDecoder.Channels == 1)
                {
                    var monoSpan = _opusDecodeScratch.AsSpan(0, decoded);
                    Volatile.Write(ref _lastOpusDecodedMeter, AudioMeterSnapshot.Compute(monoSpan));
                    JitterBuffer.PushFloatFrame(evt.SequenceNumber, evt.Timestamp, monoSpan, evt.Marker, captureNs: evt.CaptureNs);
                }
                else
                {
                    Span<float> mono = stackalloc float[decoded];
                    for (int i = 0; i < decoded; i++) mono[i] = 0.5f * (_opusDecodeScratch[i * 2] + _opusDecodeScratch[i * 2 + 1]);
                    Volatile.Write(ref _lastOpusDecodedMeter, AudioMeterSnapshot.Compute(mono));
                    JitterBuffer.PushFloatFrame(evt.SequenceNumber, evt.Timestamp, mono, evt.Marker, captureNs: evt.CaptureNs);
                }

                if (evt.CaptureNs > 0)
                {
                    long nowNs = QpcClock.NowNs();
                    SyncScheduler.RecordAudioReady(evt.CaptureNs, nowNs);
                    if (ClockAligner.IsInitialized)
                    {
                        double targetMs = SyncScheduler.ComputeDesiredAudioBufferMs();
                        JitterBuffer.SetSyncedTargetBufferMs(targetMs);
                        if (JitterBuffer.LastReadCaptureNs > 0)
                            SyncScheduler.RecordActualPlayout(isAudio: true, JitterBuffer.LastReadCaptureNs, nowNs);
                    }
                }
                if (_state is VoceSessionState.Connected or VoceSessionState.Ready)
                    SetState(VoceSessionState.StreamingAudio);
                else if (_state == VoceSessionState.StreamingVideo)
                    SetState(VoceSessionState.StreamingAv);
            }
        }
        catch (Exception ex)
        {
            Log.Error("OPUS", "DECODE_ERR", ex.Message);
        }
    }

    private void OnL16Frame(AudioFrameEvent evt)
    {
        TryAutoStartAudioOutput();
        JitterBuffer.PushPacket(evt.SequenceNumber, evt.Timestamp, evt.PcmSamples480, evt.Marker);
        if (_state is VoceSessionState.Connected or VoceSessionState.Ready)
            SetState(VoceSessionState.StreamingAudio);
    }

    private void ProcessVideoPacketOnWorker(VideoRtpPacketEvent evt)
    {
        // Calcolo reale bitrate video in ingresso (finestra 500 ms)
        long winBytes = Interlocked.Add(ref _videoBytesWindow, evt.Payload.Length);
        double kbpsSec = System.Diagnostics.Stopwatch.GetElapsedTime(_videoKbpsWindowStartTicks).TotalSeconds;
        if (kbpsSec >= 0.5)
        {
            MeasuredVideoKbps = (winBytes * 8.0) / (kbpsSec * 1000.0);
            Interlocked.Exchange(ref _videoBytesWindow, 0);
            _videoKbpsWindowStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        if (evt.PayloadType == RtpPacket.PayloadTypeHevc)
        {
            ActiveVideoCodecLabel = "HEVC Main 10";
            HevcDepacketizer.ProcessPacket(
                evt.SequenceNumber, evt.Timestamp, evt.Marker, evt.CaptureNs, evt.Payload, HandleReassembledHevcAu);
            CompleteVideoFrames = HevcDepacketizer.CompleteAccessUnits;
            IncompleteVideoFrames = HevcDepacketizer.IncompleteAccessUnitsDropped;
            if (HevcDepacketizer.NeedsIdr)
            {
                ScheduleRequestIdr();
            }
        }
        else if (evt.PayloadType == RtpPacket.PayloadTypeApv)
        {
            ActiveVideoCodecLabel = "APV 4:2:2 10-bit";
            var frame = ApvReassembler.ProcessFragment(evt.Payload);
            if (frame is not null)
            {
                CompleteVideoFrames = ApvReassembler.CompleteFrames;
                IncompleteVideoFrames = ApvReassembler.IncompleteFramesDropped;
                if (frame.CaptureNs > 0) SyncScheduler.RecordVideoReady(frame.CaptureNs, QpcClock.NowNs());
                try
                {
                    _apvDecoder ??= new OpenApvDecoderWorker(threads: 2);
                    var decoded = _apvDecoder.DecodeAccessUnit(frame.AccessUnitBytes, frame.FrameId, frame.CaptureNs);
                    Interlocked.Increment(ref _videoDecodedFrames);
                    ActiveVideoFormatLabel = $"{decoded.Width}×{decoded.Height} · {decoded.BitDepth}b";
                    bool hasGrade = HasActiveColorGrade;
                    bool wantPreview = hasGrade || (ShouldProducePreviewBgra?.Invoke() ?? true);
                    if (wantPreview)
                    {
                        var bgra = HevcHardwareDecoder.ConvertApvToBgra32(decoded);
                        var graded = ApplyColorGradeIfEnabled(bgra, decoded.Width, decoded.Height);
                        PreviewFrameReady?.Invoke(graded, decoded.Width, decoded.Height);
                    }
                    var nv12 = HevcHardwareDecoder.ConvertApvToNv12(decoded);
                    FrameBus.PublishFrame(
                        epoch: (uint)Volatile.Read(ref _frameBusGeneration),
                        width: (uint)decoded.Width,
                        height: (uint)decoded.Height,
                        stride: (uint)decoded.Width,
                        format: VirtualCameraPixelFormat.Nv12Rec709,
                        state: IsVideoPaused ? VirtualCameraState.Paused : VirtualCameraState.Live,
                        frameId: frame.FrameId,
                        pts100Ns: frame.CaptureNs / 100,
                        payload: nv12);
                    RecordPublishedFrame();
                }
                catch (Exception ex)
                {
                    Log.Error("OPENAPV", "DECODE_ERR", ex.Message);
                }
            }
        }
    }

    private GpuVideoCompositor? EnsureGpuVideoCompositor()
    {
        if (_gpuCompositorDisabled) return null;
        lock (_colorLock)
        {
            if (_gpuCompositor is not null) return _gpuCompositor;
            try
            {
                _gpuCompositor = new GpuVideoCompositor(allowWarpFallback: false);
                Log.Info("VIDEO", "GPU_COMP_INIT", $"Compositore video D3D11 attivo su {_gpuCompositor.AdapterName}.");
                return _gpuCompositor;
            }
            catch (Exception ex)
            {
                _gpuCompositorDisabled = true;
                Log.Error("VIDEO", "GPU_COMP_UNAVAIL", $"Fallback compositing CPU: {ex.Message}");
                return null;
            }
        }
    }

    public string HardwarePipelineSummary =>
        $"NVDEC {(_hevcDecoder?.IsHardwareAccelerated == true ? "HW" : "—")} + " +
        $"D3D11 {(_gpuCompositor?.IsHardwareAccelerated == true ? "HW" : "CPU")} + " +
        $"Skew {SyncScheduler.MeasuredAvSkewMs:+0.0;-0.0;0.0} ms";

    private byte[] TransformNv12WithGpuOrCpu(byte[] srcNv12, int srcW, int srcH, int rotDeg, ref byte[] dstScratch, int canvasW, int canvasH)
    {
        if (rotDeg == 0 && srcW == canvasW && srcH == canvasH) return srcNv12;
        var gpu = EnsureGpuVideoCompositor();
        if (gpu is not null && gpu.TryRotateAndFitNv12(srcNv12, srcW, srcH, rotDeg, canvasW, canvasH, ref dstScratch))
            return dstScratch;
        return VideoFrameTransform.RotateAndFitNv12ToCanvas(srcNv12, srcW, srcH, rotDeg, ref dstScratch, canvasW, canvasH);
    }

    private byte[] CompositePipWithGpuOrCpu(byte[] mainNv12, int mainW, int mainH, byte[] pipNv12, int pipW, int pipH)
    {
        var gpu = EnsureGpuVideoCompositor();
        if (gpu is not null && gpu.TryCompositePipNv12(mainNv12, mainW, mainH, pipNv12, pipW, pipH, ref _pipNv12Scratch))
            return _pipNv12Scratch;
        return VideoFrameTransform.CompositePipNv12(mainNv12, mainW, mainH, pipNv12, pipW, pipH, ref _pipNv12Scratch);
    }

    private void PublishSyncedPairToObsBus(SyncedVideoFrame scrFrame, SyncedVideoFrame camFrame)
    {
        lock (_publishLock)
        {
            var mode = ObsOutputMode;
            byte[] outBuf;
            int outW, outH;
            ulong fid;
            long pts100;

            if (mode == ObsVideoOutputMode.Camera)
            {
                outBuf = camFrame.Nv12Data; outW = camFrame.Width; outH = camFrame.Height; fid = camFrame.FrameId; pts100 = camFrame.CaptureNs / 100;
            }
            else if (mode == ObsVideoOutputMode.Screen)
            {
                outBuf = scrFrame.Nv12Data; outW = scrFrame.Width; outH = scrFrame.Height; fid = scrFrame.FrameId; pts100 = scrFrame.CaptureNs / 100;
            }
            else
            {
                outBuf = CompositePipWithGpuOrCpu(scrFrame.Nv12Data, scrFrame.Width, scrFrame.Height, camFrame.Nv12Data, camFrame.Width, camFrame.Height);
                outW = scrFrame.Width; outH = scrFrame.Height; fid = scrFrame.FrameId; pts100 = scrFrame.CaptureNs / 100;
            }

            FrameBus.PublishFrame(
                epoch: (uint)Volatile.Read(ref _frameBusGeneration),
                width: (uint)outW,
                height: (uint)outH,
                stride: (uint)outW,
                format: VirtualCameraPixelFormat.Nv12Rec709,
                state: IsVideoPaused ? VirtualCameraState.Paused : VirtualCameraState.Live,
                frameId: fid,
                pts100Ns: pts100,
                payload: outBuf.AsSpan(0, outW * outH * 3 / 2));
        }
    }

    private GpuColorPipeline? EnsureGpuColorPipelineForP010()
    {
        if (_gpuP010Disabled) return null;
        lock (_colorLock)
        {
            if (_colorPipeline is not null) return _colorPipeline;
            try
            {
                var pipe = new GpuColorPipeline(allowWarpFallback: false);
                pipe.UploadLut(CubeLut3D.CreateIdentity(17));
                _colorPipeline = pipe;
                Log.Info("COLOR", "GPU_P010_INIT", $"Pipeline GPU P010 HLG attiva su {pipe.AdapterName}.");
                return pipe;
            }
            catch (Exception ex)
            {
                _gpuP010Disabled = true;
                Log.Error("COLOR", "GPU_P010_UNAVAIL", $"Fallback CPU LUT ottimizzata: {ex.Message}");
                return null;
            }
        }
    }

    private byte[]? ProcessP010GpuToBgra(byte[] p010, int width, int height, VideoColorMetadata? colorInfo, bool bypassGrade)
    {
        lock (_colorLock)
        {
            if (_colorPipeline is null) return null;
            int dstBytes = width * height * 4;
            try
            {
                if (_gradedBgraScratch.Length < dstBytes) _gradedBgraScratch = new byte[dstBytes];
                bool isHlg = colorInfo?.IsHlg == true;
                bool isFullRange = colorInfo?.IsFullRange == true;
                bool isBt601 = colorInfo?.Matrix == VideoColorMatrix.Bt601Limited;
                var effectiveParams = bypassGrade
                    ? new ColorGradeParams(1f, 0f, 1f, Bypass: true)
                    : _colorGrade;
                _colorPipeline.ProcessP010ToBgraFrame(
                    p010.AsSpan(0, width * height * 3),
                    _gradedBgraScratch.AsSpan(0, dstBytes),
                    width, height, effectiveParams, isHlg, isFullRange, isBt601);
                return _gradedBgraScratch;
            }
            catch (Exception ex)
            {
                Log.Error("COLOR", "GPU_P010_FRAME_ERR", ex.Message);
                return null;
            }
        }
    }

    private void HandleReassembledHevcAu(ReassembledHevcAccessUnit au)
    {
        CompleteVideoFrames = HevcDepacketizer.CompleteAccessUnits;
        IncompleteVideoFrames = HevcDepacketizer.IncompleteAccessUnitsDropped;

        _hevcDecoder ??= new HevcHardwareDecoder();
        if (_hevcDecoder.IsInitialized || _hevcDecoder.TryInitialize(allowSoftwareFallback: true))
        {
            _activeColorConverterName = _hevcDecoder.ActiveColorConverterName;
            bool hasGrade = HasActiveColorGrade;
            bool isHlg10 = _hevcDecoder.OutputBitDepth > 8 && _hevcDecoder.CurrentColorInfo.IsHlg;
            bool p010GradePath = hasGrade && _hevcDecoder.OutputBitDepth > 8;
            bool useGpuP010 = (p010GradePath || isHlg10) && EnsureGpuColorPipelineForP010() is not null;
            bool wantPreview = ShouldProducePreviewBgra?.Invoke() ?? true;
            bool wantDecoderBgra = !useGpuP010 && (hasGrade || wantPreview);
            bool wantDecoderNv12 = !useGpuP010;

            var preview = _hevcDecoder.DecodeAccessUnit(
                au.AnnexBBytes,
                au.CaptureNs,
                produceBgraOverride: wantDecoderBgra,
                produceNv12Override: wantDecoderNv12);
            if (preview is not null)
            {
                long nowDecTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                long prevDecTicks = Interlocked.Exchange(ref _lastDecodedFrameQpcTicks, nowDecTicks);
                if (prevDecTicks > 0)
                {
                    double gapMs = System.Diagnostics.Stopwatch.GetElapsedTime(prevDecTicks, nowDecTicks).TotalMilliseconds;
                    int idx = _interFrameRingIdx;
                    _interFrameMsRing[idx] = gapMs;
                    _interFrameRingIdx = (idx + 1) % _interFrameMsRing.Length;
                    if (_interFrameRingCount < _interFrameMsRing.Length) _interFrameRingCount++;
                    if (gapMs > 50.0) Interlocked.Increment(ref _videoDropoutsOver50Ms);
                }

                Interlocked.Increment(ref _videoDecodedFrames);
                Volatile.Write(ref _lastVideoDecodeMs, preview.DecodeMs);
                LastDecoderCopyMs = _hevcDecoder.LastCopyMs;
                LastDecoderConvertMs = _hevcDecoder.LastConvertMs;
                if (preview.ColorInfo is not null && !hasGrade) _activeColorSpaceLabel = preview.ColorInfo.LabelIt;

                if (au.IsKeyFrame)
                {
                    long reqTicks = Interlocked.Exchange(ref _lastIdrRequestQpcTicks, 0);
                    if (reqTicks > 0)
                    {
                        Volatile.Write(ref _lastIdrRecoveryMs, System.Diagnostics.Stopwatch.GetElapsedTime(reqTicks).TotalMilliseconds);
                    }
                }

                if (preview.CaptureNs > 0) SyncScheduler.RecordVideoReady(preview.CaptureNs, QpcClock.NowNs());
                if (_state is VoceSessionState.Connected or VoceSessionState.Ready) SetState(VoceSessionState.StreamingVideo);
                else if (_state == VoceSessionState.StreamingAudio) SetState(VoceSessionState.StreamingAv);

                MeasuredVideoFps = _hevcDecoder.MeasuredFps;
                DecoderBitstreamSummary = $"{_hevcDecoder.OutputBitDepth}b/{(_hevcDecoder.OutputBitDepth > 8 ? "P016" : "NV12")}/{_hevcDecoder.CurrentColorInfo.LabelIt}";
                ActiveVideoFormatLabel = $"{preview.Width}×{preview.Height} ({(preview.IsHardwareAccelerated ? "HW" : "SW")})";
                byte[]? outNv12 = preview.Nv12;
                byte[]? previewSrc = null;

                if (useGpuP010 && preview.P010 is { Length: > 0 } p010Data)
                {
                    // Percorso 10-bit reale su GPU D3D11 (HLG->Rec.709 + eventuale LUT 3D FP32 in una sola passata).
                    long tLut = System.Diagnostics.Stopwatch.GetTimestamp();
                    var gradedP010 = ProcessP010GpuToBgra(p010Data, preview.Width, preview.Height, preview.ColorInfo, bypassGrade: !hasGrade);
                    LastLutMs = System.Diagnostics.Stopwatch.GetElapsedTime(tLut).TotalMilliseconds;
                    if (gradedP010 is not null)
                    {
                        previewSrc = gradedP010;
                        outNv12 = ConvertBgraToNv12Reusable(gradedP010, preview.Width, preview.Height);
                        _activeColorSpaceLabel = hasGrade
                            ? "P010 10-bit - LUT GPU FP32 - NV12 8-bit"
                            : "P010 HLG 10-bit → GPU Rec.709 → NV12 8-bit";
                    }
                    else
                    {
                        // Fallback sicuro CPU LUT ottimizzata (singola passata fusa se serve anche preview).
                        int nvLen = preview.Width * preview.Height * 3 / 2;
                        if (_gradedNv12Scratch.Length < nvLen) _gradedNv12Scratch = new byte[nvLen];
                        if (preview.ColorInfo?.IsHlg == true)
                        {
                            if (wantPreview)
                            {
                                int bgLen = preview.Width * preview.Height * 4;
                                if (_gradedBgraScratch.Length < bgLen) _gradedBgraScratch = new byte[bgLen];
                                HevcHardwareDecoder.ConvertP016HlgToSdrNv12AndBgraInto(p010Data, _gradedNv12Scratch, _gradedBgraScratch, preview.Width, preview.Height, _hevcDecoder.OutputBitDepth);
                                previewSrc = _gradedBgraScratch;
                            }
                            else
                            {
                                HevcHardwareDecoder.ConvertP016HlgToSdrNv12Into(p010Data, _gradedNv12Scratch, preview.Width, preview.Height, _hevcDecoder.OutputBitDepth);
                            }
                        }
                        else
                        {
                            HevcHardwareDecoder.ConvertP016ToNv12Into(p010Data, _gradedNv12Scratch, preview.Width, preview.Height, _hevcDecoder.OutputBitDepth);
                        }
                        outNv12 = _gradedNv12Scratch;
                    }
                }
                else if (hasGrade && preview.Bgra32.Length > 0)
                {
                    long tLut = System.Diagnostics.Stopwatch.GetTimestamp();
                    var graded = ApplyColorGradeIfEnabled(preview.Bgra32, preview.Width, preview.Height);
                    LastLutMs = System.Diagnostics.Stopwatch.GetElapsedTime(tLut).TotalMilliseconds;
                    previewSrc = graded;
                    outNv12 = ConvertBgraToNv12Reusable(graded, preview.Width, preview.Height);
                }
                else if (wantPreview && preview.Bgra32.Length > 0)
                {
                    LastLutMs = 0;
                    previewSrc = preview.Bgra32;
                }

                int effRot = EffectiveVideoRotationDeg;
                if (previewSrc is not null && previewSrc.Length > 0 && wantPreview)
                {
                    var rotBgra = VideoFrameTransform.RotateBgra32(
                        previewSrc, preview.Width, preview.Height, effRot,
                        ref _rotBgraScratch, out int pW, out int pH);
                    PreviewFrameReady?.Invoke(rotBgra, pW, pH);
                }

                if (outNv12 is not null)
                {
                    long tPub = System.Diagnostics.Stopwatch.GetTimestamp();
                    int canvasW = preview.Width >= 2560 || preview.Height >= 2560 ? 3840 : 1920;
                    int canvasH = canvasW == 3840 ? 2160 : 1080;
                    var pubNv12 = TransformNv12WithGpuOrCpu(outNv12, preview.Width, preview.Height, effRot, ref _rotNv12Scratch, canvasW, canvasH);
                    int pubW = (effRot != 0 || preview.Width != canvasW || preview.Height != canvasH) ? canvasW : preview.Width;
                    int pubH = (effRot != 0 || preview.Width != canvasW || preview.Height != canvasH) ? canvasH : preview.Height;
                    bool isLegacyScr = string.Equals(ActiveVideoSource, "SCREEN", StringComparison.OrdinalIgnoreCase) && !ScreenTrackActive;
                    long releasePcNs = (ClockAligner.IsInitialized && preview.CaptureNs > 0)
                        ? SyncScheduler.ComputeCameraReleaseTimePcNs(preview.CaptureNs)
                        : 0L;
                    if (isLegacyScr)
                        _syncPlayoutQueue.EnqueueScreen(pubNv12, pubW, pubH, (ulong)Interlocked.Read(ref _videoDecodedFrames), preview.CaptureNs, releasePcNs);
                    else
                        _syncPlayoutQueue.EnqueueCamera(pubNv12, pubW, pubH, (ulong)Interlocked.Read(ref _videoDecodedFrames), preview.CaptureNs, releasePcNs);
                    LastPublishMs = System.Diagnostics.Stopwatch.GetElapsedTime(tPub).TotalMilliseconds;
                    RecordPublishedFrame();
                    MarkScreenFirstFrameLive(preview.Width, preview.Height);
                }
            }
            else if (_hevcDecoder.HadDecodeError)
            {
                ScheduleRequestIdr("camera");
                if (_hevcDecoder.LastHResult != 0)
                    ActiveVideoFormatLabel = $"{_hevcDecoder.StatusMessageIt} (code=0x{_hevcDecoder.LastHResult:X8})";
            }
            else if (_hevcDecoder.LastHResult != 0)
            {
                ActiveVideoFormatLabel = $"{_hevcDecoder.StatusMessageIt} (code=0x{_hevcDecoder.LastHResult:X8})";
            }
        }
        else
        {
            ActiveVideoFormatLabel = _hevcDecoder.StatusMessageIt;
        }
    }

    private async Task RunScreenVideoWorkerAsync(CancellationToken ct)
    {
        long lastSeenGen = Volatile.Read(ref _screenSessionGeneration);
        while (!ct.IsCancellationRequested)
        {
            bool gotPacket = _screenVideoQueue.TryDequeue(out var item);
            if (!gotPacket)
            {
                if (ScreenDepacketizer.HasPendingReorder)
                {
                    try { await Task.Delay(15, ct); } catch (OperationCanceledException) { break; }
                    lock (_screenVideoGate)
                    {
                        if (!_disposed && Server.IsAuthenticated && _state != VoceSessionState.Stopping)
                        {
                            ScreenDepacketizer.FlushExpiredReorder(HandleReassembledScreenHevcAu);
                            if (ScreenDepacketizer.NeedsIdr) ScheduleRequestIdr("screen");
                        }
                    }
                    continue;
                }
                try
                {
                    if (!await _screenVideoQueue.WaitToReadAsync(ct)) break;
                }
                catch (OperationCanceledException) { break; }
                continue;
            }

            long currentGen = Volatile.Read(ref _screenSessionGeneration);
            lock (_screenVideoGate)
            {
                if (_disposed || !Server.IsAuthenticated || _state == VoceSessionState.Stopping)
                    continue;

                if (currentGen != lastSeenGen)
                {
                    lastSeenGen = currentGen;
                    ScreenDepacketizer.Reset();
                    _screenHevcDecoder?.Dispose();
                    _screenHevcDecoder = null;
                }

                if (_screenVideoQueue.ConsumePendingOverflow(currentGen))
                {
                    ScreenDepacketizer.MarkQueueOverflow();
                    ScheduleRequestIdr("screen");
                }

                if (item.SessionGeneration != currentGen) continue;
                var evt = item.Packet;
                long winBytes = Interlocked.Add(ref _screenBytesWindow, evt.Payload.Length);
                double kbpsSec = System.Diagnostics.Stopwatch.GetElapsedTime(_screenKbpsWindowStartTicks).TotalSeconds;
                if (kbpsSec >= 0.5)
                {
                    ScreenVideoKbps = (winBytes * 8.0) / (kbpsSec * 1000.0);
                    Interlocked.Exchange(ref _screenBytesWindow, 0);
                    _screenKbpsWindowStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                }

                ScreenDepacketizer.ProcessPacket(
                    evt.SequenceNumber, evt.Timestamp, evt.Marker, evt.CaptureNs, evt.Payload, HandleReassembledScreenHevcAu);
                if (ScreenDepacketizer.NeedsIdr) ScheduleRequestIdr("screen");
            }
        }
    }

    private void HandleReassembledScreenHevcAu(ReassembledHevcAccessUnit au)
    {
        _screenHevcDecoder ??= new HevcHardwareDecoder();
        if (!_screenHevcDecoder.IsInitialized && !_screenHevcDecoder.TryInitialize(allowSoftwareFallback: true))
        {
            ScreenVideoFormatLabel = _screenHevcDecoder.StatusMessageIt;
            return;
        }
        bool wantPreview = ShouldProduceScreenPreviewBgra?.Invoke() ?? true;
        var frame = _screenHevcDecoder.DecodeAccessUnit(au.AnnexBBytes, au.CaptureNs, produceBgraOverride: wantPreview, produceNv12Override: true);
        if (frame is null)
        {
            if (_screenHevcDecoder.HadDecodeError) ScheduleRequestIdr("screen");
            return;
        }

        if (frame.CaptureNs > 0) SyncScheduler.RecordScreenReady(frame.CaptureNs, QpcClock.NowNs());
        Interlocked.Increment(ref _screenDecodedFrames);
        ScreenTrackActive = true;
        ScreenVideoFps = _screenHevcDecoder.MeasuredFps;
        ScreenVideoFormatLabel = $"{frame.Width}×{frame.Height} · {ScreenVideoFps:0.0} fps";
        if (_state is VoceSessionState.Connected or VoceSessionState.Ready) SetState(VoceSessionState.StreamingVideo);
        else if (_state == VoceSessionState.StreamingAudio) SetState(VoceSessionState.StreamingAv);

        if (wantPreview && frame.Bgra32.Length > 0)
        {
            var rot = VideoFrameTransform.RotateBgra32(frame.Bgra32, frame.Width, frame.Height, 0, ref _screenRotBgraScratch, out int pw, out int ph);
            ScreenPreviewFrameReady?.Invoke(rot, pw, ph);
        }

        if (frame.Nv12 is not null)
        {
            int canvasW = 1920;
            int canvasH = 1080;
            var pubNv12 = TransformNv12WithGpuOrCpu(frame.Nv12, frame.Width, frame.Height, 0, ref _screenRotNv12Scratch, canvasW, canvasH);
            long releasePcNs = (ClockAligner.IsInitialized && frame.CaptureNs > 0)
                ? SyncScheduler.ComputeScreenReleaseTimePcNs(frame.CaptureNs)
                : 0L;
            _syncPlayoutQueue.EnqueueScreen(
                pubNv12, canvasW, canvasH,
                (ulong)Interlocked.Read(ref _screenDecodedFrames),
                frame.CaptureNs, releasePcNs);
            RecordPublishedFrame();
            MarkScreenFirstFrameLive(frame.Width, frame.Height);
        }
    }

    private void PublishToObsBus(bool fromScreen, byte[] nv12, int width, int height, ulong frameId, long pts100Ns)
    {
        lock (_publishLock)
        {
            int bytes = width * height * 3 / 2;
            if (nv12.Length < bytes) return;

            if (fromScreen)
            {
                if (_latestScreenNv12.Length < bytes) _latestScreenNv12 = new byte[bytes];
                Buffer.BlockCopy(nv12, 0, _latestScreenNv12, 0, bytes);
                _latestScreenW = width;
                _latestScreenH = height;
            }
            else
            {
                if (_latestCameraNv12.Length < bytes) _latestCameraNv12 = new byte[bytes];
                Buffer.BlockCopy(nv12, 0, _latestCameraNv12, 0, bytes);
                _latestCameraW = width;
                _latestCameraH = height;
            }

            bool hasCam = _latestCameraW > 0 && _latestCameraNv12.Length >= _latestCameraW * _latestCameraH * 3 / 2;
            bool hasScr = _latestScreenW > 0 && _latestScreenNv12.Length >= _latestScreenW * _latestScreenH * 3 / 2;
            bool both = hasCam && hasScr && CameraTrackActive && ScreenTrackActive;

            var mode = ObsOutputMode;
            byte[] outBuf;
            int outW, outH;

            if (mode == ObsVideoOutputMode.Camera && hasCam)
            {
                if (fromScreen && both) return;
                outBuf = _latestCameraNv12; outW = _latestCameraW; outH = _latestCameraH;
            }
            else if (mode == ObsVideoOutputMode.Screen && hasScr)
            {
                if (!fromScreen && both) return;
                outBuf = _latestScreenNv12; outW = _latestScreenW; outH = _latestScreenH;
            }
            else if ((mode == ObsVideoOutputMode.ScreenPipCamera || mode == ObsVideoOutputMode.Auto) && both)
            {
                outBuf = CompositePipWithGpuOrCpu(
                    _latestScreenNv12, _latestScreenW, _latestScreenH,
                    _latestCameraNv12, _latestCameraW, _latestCameraH);
                outW = _latestScreenW; outH = _latestScreenH;
            }
            else
            {
                outBuf = nv12; outW = width; outH = height;
            }

            FrameBus.PublishFrame(
                epoch: (uint)Volatile.Read(ref _frameBusGeneration),
                width: (uint)outW,
                height: (uint)outH,
                stride: (uint)outW,
                format: VirtualCameraPixelFormat.Nv12Rec709,
                state: IsVideoPaused ? VirtualCameraState.Paused : VirtualCameraState.Live,
                frameId: frameId,
                pts100Ns: pts100Ns,
                payload: outBuf);
        }
    }

    private void MarkScreenFirstFrameLive(int width, int height)
    {
        if (!string.Equals(ActiveVideoSource, "SCREEN", StringComparison.OrdinalIgnoreCase)) return;
        if (ScreenConsentState == ScreenConsentContract.Live) return;
        if (!ScreenConsentContract.CanTransition(ScreenConsentState, ScreenConsentContract.Live)) return;
        ScreenConsentState = ScreenConsentContract.Live;
        if (width > 0) ActiveVideoWidth = width;
        if (height > 0) ActiveVideoHeight = height;
        ScreenConsentDetail = $"Schermo in diretta ({ActiveVideoWidth}x{ActiveVideoHeight} @ rot {ActiveVideoRotationDeg}?, SDR Rec.709, LUT bypass).";
        Log.Info("SCREEN", "LIVE_FIRST_FRAME", ScreenConsentDetail);
        Notify();
    }

    private void RecordPublishedFrame()
    {
        Interlocked.Increment(ref _videoPublishedUniqueFrames);
        _publishedFramesWindow++;
        double pubSec = System.Diagnostics.Stopwatch.GetElapsedTime(_publishedWindowStartTicks).TotalSeconds;
        if (pubSec >= 0.5)
        {
            VideoPublishFps = _publishedFramesWindow / pubSec;
            _publishedFramesWindow = 0;
            _publishedWindowStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        }
    }

    internal void ProcessControlMessageForTest(string type, JsonElement root) => OnControlMessage(type, root);

    internal static bool IsWifiOfferAckMatch(string expectedTid, string expectedSid, string gotTid, string gotSid) =>
        WifiOfferProtocol.IsCorrelated(expectedTid, expectedSid, gotTid, gotSid);

    private void OnControlMessage(string type, JsonElement root)
    {
        if (type == "clock_sync_resp")
        {
            if (root.TryGetProperty("t1", out var t1El) &&
                root.TryGetProperty("t2", out var t2El) &&
                root.TryGetProperty("t3", out var t3El))
            {
                long t4 = QpcClock.NowNs();
                ClockAligner.AddSample(new ClockSyncSample(t1El.GetInt64(), t2El.GetInt64(), t3El.GetInt64(), t4));
            }
            return;
        }
        if (type == "wifi_offer_ack")
        {
            string tid = root.TryGetProperty("tid", out var tEl) ? tEl.GetString() ?? "" : "";
            string sid = root.TryGetProperty("sid", out var sEl) ? sEl.GetString() ?? "" : "";
            lock (_serverSwapLock)
            {
                // RC8: tid E sid devono essere entrambi non vuoti e corrispondere esattamente all'offerta pendente.
                if (IsWifiOfferAckMatch(_pendingWifiOfferTid ?? "", _pendingWifiOfferSessionId ?? "", tid, sid))
                {
                    _pendingWifiOfferAck?.TrySetResult(new WifiOfferAckResult(WifiOfferAckKind.Acked, tid, "ok"));
                }
                else
                {
                    Log.Info("HOTSPOT", "WIFI_OFFER_ACK_IGNORED", $"ACK non correlato (tid={tid.Length > 0}, sid={sid.Length > 0}); attesa ancora valida.");
                }
            }
            return;
        }
        if (type == "wifi_offer_reject")
        {
            string tid = root.TryGetProperty("tid", out var tEl) ? tEl.GetString() ?? "" : "";
            string sid = root.TryGetProperty("sid", out var sEl) ? sEl.GetString() ?? "" : "";
            string reason = root.TryGetProperty("reason", out var rEl) ? rEl.GetString() ?? "rejected" : "rejected";
            lock (_serverSwapLock)
            {
                if (IsWifiOfferAckMatch(_pendingWifiOfferTid ?? "", _pendingWifiOfferSessionId ?? "", tid, sid))
                {
                    _pendingWifiOfferAck?.TrySetResult(new WifiOfferAckResult(WifiOfferAckKind.Rejected, tid, reason));
                }
                else
                {
                    Log.Info("HOTSPOT", "WIFI_OFFER_REJECT_IGNORED", $"Rifiuto non correlato (tid={tid.Length > 0}, sid={sid.Length > 0}); attesa ancora valida.");
                }
            }
            return;
        }
        if (type == "wifi_migrate_failed")
        {
            string tid = root.TryGetProperty("tid", out var tEl) ? tEl.GetString() ?? "" : "";
            string sid = root.TryGetProperty("sid", out var sEl) ? sEl.GetString() ?? "" : "";
            string reason = root.TryGetProperty("reason", out var rEl) ? rEl.GetString() ?? "failed" : "failed";
            lock (_serverSwapLock)
            {
                if (IsWifiOfferAckMatch(_pendingWifiOfferTid ?? "", _pendingWifiOfferSessionId ?? "", tid, sid))
                {
                    Log.Error("HOTSPOT", "WIFI_MIGRATE_FAILED", $"Migrazione fallita lato Android ({reason}). USB mantenuto.");
                    _pendingWifiMigrationPaired?.TrySetResult(false);
                }
            }
            return;
        }
        if (type == "screen_consent_state")
        {
            if (!ScreenConsentContract.TryParse(root, out var upd))
            {
                Log.Error("SCREEN", "STATE_INVALID", $"Stato consenso schermo non valido: {upd.State}");
                return;
            }
            string phoneState = upd.State;
            // "live" dal telefono significa VirtualDisplay avviato: sul PC si resta in preparing
            // finché non viene decodificato e pubblicato il primo frame HEVC valido.
            string mapped = ScreenConsentContract.NormalizeForReceiver(phoneState);
            if (!ScreenConsentContract.CanTransition(ScreenConsentState, mapped))
            {
                Log.Info("SCREEN", "STATE_IGNORED", $"Transizione non ammessa {ScreenConsentState} -> {mapped} (telefono={phoneState}).");
                return;
            }
            ScreenConsentState = mapped;
            string defaultDetail = mapped switch
            {
                ScreenConsentContract.AwaitingConsent => "In attesa della conferma dell'utente sul telefono.",
                ScreenConsentContract.Preparing when phoneState == ScreenConsentContract.Live => "VirtualDisplay avviato; attesa del primo frame HEVC valido.",
                ScreenConsentContract.Preparing => "Preparazione condivisione schermo in corso.",
                ScreenConsentContract.Denied => "Consenso condivisione schermo rifiutato sul telefono.",
                ScreenConsentContract.Revoked => "Condivisione schermo interrotta dal sistema Android.",
                ScreenConsentContract.Stopped => "Condivisione schermo fermata.",
                ScreenConsentContract.Error => "Errore condivisione schermo sul telefono.",
                _ => "Condivisione schermo non attiva."
            };
            ScreenConsentDetail = !string.IsNullOrWhiteSpace(upd.Detail)
                ? (mapped == ScreenConsentContract.Preparing && phoneState == ScreenConsentContract.Live ? $"{upd.Detail} — attesa primo frame valido." : upd.Detail)
                : defaultDetail;
            if (upd.Width > 0) ActiveVideoWidth = upd.Width;
            if (upd.Height > 0) ActiveVideoHeight = upd.Height;
            if (upd.RotationDeg is 0 or 90 or 180 or 270) ActiveVideoRotationDeg = upd.RotationDeg;
            if (mapped is ScreenConsentContract.Revoked or ScreenConsentContract.Stopped or ScreenConsentContract.Denied or ScreenConsentContract.Error)
            {
                if (string.Equals(ActiveVideoSource, "SCREEN", StringComparison.OrdinalIgnoreCase))
                {
                    ActiveVideoSource = "NONE";
                    _activeVideoGeneration = 0;
                    AdvanceVideoSessionGeneration();
                    lock (_videoGate)
                    {
                        HevcDepacketizer.Reset();
                        _hevcDecoder?.Dispose();
                        _hevcDecoder = null;
                    }
                    FrameBus.PublishOfflineNeutral(epoch: (uint)Interlocked.Increment(ref _frameBusGeneration));
                }
            }
            Log.Info("SCREEN", $"CONSENT_{phoneState.ToUpperInvariant()}", $"mapped={mapped}: {ScreenConsentDetail}");
            Notify();
            return;
        }
        if (type == "video_rotation")
        {
            if (root.TryGetProperty("rotationDeg", out var rotEl) && rotEl.TryGetInt32(out int deg))
            {
                ActiveVideoRotationDeg = VideoFrameTransform.NormalizeRotation(deg);
                Log.Info("VIDEO", "PHONE_ROTATE", $"Rotazione telefono: {ActiveVideoRotationDeg}° (effettiva: {EffectiveVideoRotationDeg}°)");
                Notify();
            }
            return;
        }
        if (type == "video_telemetry")
        {
            if (root.TryGetProperty("camFrames", out var cf) && cf.TryGetInt64(out long cVal)) PhoneCamFrames = cVal;
            if (root.TryGetProperty("encFrames", out var ef) && ef.TryGetInt64(out long eVal)) PhoneEncFrames = eVal;
            if (root.TryGetProperty("txFrames", out var tf) && tf.TryGetInt64(out long tVal)) PhoneTxFrames = tVal;
            if (root.TryGetProperty("txPackets", out var tp) && tp.TryGetInt64(out long tpVal)) PhoneTxPackets = tpVal;
            if (root.TryGetProperty("retxPackets", out var rp) && rp.TryGetInt64(out long rpVal)) PhoneRetxPackets = rpVal;
            if (root.TryGetProperty("eglFrames", out var eg) && eg.TryGetInt64(out long egVal)) PhoneEglFrames = egVal;
            if (root.TryGetProperty("encoderName", out var en)) PhoneEncoderName = en.GetString() ?? "—";
            if (root.TryGetProperty("encoderHw", out var eh)) PhoneEncoderHw = eh.GetBoolean();
            if (root.TryGetProperty("encoderProfile", out var ep)) PhoneEncoderProfile = ep.GetString() ?? "—";
            return;
        }
        if (type == "session_negotiate")
        {
            if (root.TryGetProperty("colorGradedOnPhone", out var cgEl)) PhoneAppliedColorGrade = cgEl.GetBoolean();
            if (root.TryGetProperty("cameraSourceBitDepth", out var cbd) && cbd.TryGetInt32(out int bd)) CameraSourceBitDepth = bd;
            if (root.TryGetProperty("cameraColorCurve", out var ccc)) CameraColorCurve = ccc.GetString() ?? "SDR";
            if (root.TryGetProperty("encoderName", out var enEl)) PhoneEncoderName = enEl.GetString() ?? "—";
            if (root.TryGetProperty("encoderHw", out var ehEl)) PhoneEncoderHw = ehEl.GetBoolean();
            if (root.TryGetProperty("encoderProfile", out var epEl)) PhoneEncoderProfile = epEl.GetString() ?? "—";
            var neg = SessionNegotiationContract.Parse(root, out bool parseOk);
            if (!neg.IsAccepted)
            {
                string code = neg.RejectCode ?? SessionNegotiationContract.ErrScreenNegotiationInvalid;
                string msg = neg.RejectMessage ?? "Negoziazione sessione rifiutata.";
                Log.Error("NEGOTIATE", "REJECT", $"{code}: {msg}");
                Server.SendControlJson(JsonSerializer.Serialize(new
                {
                    type = "session_ack",
                    ok = false,
                    errorCode = code,
                    errorMessage = msg
                }));
                if (neg.VideoSource == VideoSourceKind.Screen || string.Equals(ActiveVideoSource, "SCREEN", StringComparison.OrdinalIgnoreCase))
                {
                    ScreenConsentState = ScreenConsentContract.Error;
                    ScreenConsentDetail = $"{code}: {msg}";
                }
                Notify();
                return;
            }

            string audioCodec = neg.AudioCodec;
            string videoCodec = neg.VideoCodec;
            string newSource = neg.VideoSource switch
            {
                VideoSourceKind.Screen => "SCREEN",
                VideoSourceKind.Camera => "CAMERA",
                _ => "NONE"
            };
            int streamId = int.TryParse(neg.StreamId, out int parsedStreamId) ? parsedStreamId : 0;
            int w = neg.Width;
            int h = neg.Height;
            int rot = neg.RotationDeg;
            long generation = neg.Generation;
            bool sourceChanged = !string.Equals(ActiveVideoSource, newSource, StringComparison.OrdinalIgnoreCase);
            bool streamChanged = streamId > 0 && streamId != ActiveVideoStreamId;
            bool generationChanged = generation > 0 && generation != _activeVideoGeneration;
            bool isParallelScreen = string.Equals(neg.StreamRole, "screen", StringComparison.OrdinalIgnoreCase);
            bool isParallelCamera = string.Equals(neg.StreamRole, "camera", StringComparison.OrdinalIgnoreCase);

            if (isParallelScreen)
            {
                long nextScrGen = Interlocked.Increment(ref _screenSessionGeneration);
                _screenVideoQueue.InvalidateGeneration(nextScrGen);
                lock (_screenVideoGate)
                {
                    ScreenDepacketizer.Reset();
                    _screenHevcDecoder?.Dispose();
                    _screenHevcDecoder = null;
                }
                ScreenTrackActive = neg.ScreenActive && newSource == "SCREEN";
                if (!ScreenTrackActive)
                {
                    ScreenVideoFps = 0;
                    ScreenVideoKbps = 0;
                }
            }
            else if (isParallelCamera)
            {
                long nextCamGen = Interlocked.Increment(ref _videoSessionGeneration);
                _videoQueue.InvalidateGeneration(nextCamGen);
                lock (_videoGate)
                {
                    HevcDepacketizer.Reset();
                    _hevcDecoder?.Dispose();
                    _hevcDecoder = null;
                }
                CameraTrackActive = neg.CameraActive && newSource == "CAMERA";
            }
            else if (sourceChanged || streamChanged || generationChanged)
            {
                AdvanceVideoSessionGeneration();
                Interlocked.Exchange(ref _activeVideoGeneration, generation);
                lock (_videoGate)
                {
                    HevcDepacketizer.Reset();
                    _hevcDecoder?.Dispose();
                    _hevcDecoder = null;
                }
                CameraTrackActive = newSource == "CAMERA";
                ScreenTrackActive = newSource == "SCREEN";
                // Feed neutro durante il cambio sorgente/generazione: nessun frame vecchio attraversa la transizione.
                FrameBus.PublishOfflineNeutral(epoch: (uint)Interlocked.Increment(ref _frameBusGeneration));
            }
            else if (generation > 0)
            {
                Interlocked.Exchange(ref _activeVideoGeneration, generation);
            }
            ActiveVideoSource = (CameraTrackActive && ScreenTrackActive) ? "DUAL" : newSource;
            ActiveVideoStreamId = streamId;
            if (w > 0) ActiveVideoWidth = w;
            if (h > 0) ActiveVideoHeight = h;
            ActiveVideoRotationDeg = rot;
            if (newSource == "SCREEN")
            {
                _activeColorSpaceLabel = "SDR Rec.709 (Schermo - LUT bypass)";
                if (ScreenConsentState != ScreenConsentContract.Live)
                {
                    const string next = ScreenConsentContract.Preparing;
                    if (ScreenConsentContract.CanTransition(ScreenConsentState, next))
                        ScreenConsentState = next;
                    ScreenConsentDetail = $"Schermo in preparazione ({w}x{h} @ {neg.FpsNum}/{neg.FpsDen}, rot {rot}, {neg.ColorMatrix}/{neg.ColorTransfer}/{neg.ColorRange}, {neg.VideoProfile} {neg.BitDepth}b).";
                }
            }
            else if (newSource == "CAMERA")
            {
                _activeColorSpaceLabel = "BT.709 / HLG10";
                if (ScreenConsentState != ScreenConsentContract.Idle)
                {
                    ScreenConsentState = ScreenConsentContract.CanTransition(ScreenConsentState, ScreenConsentContract.Stopped)
                        ? ScreenConsentContract.Stopped
                        : ScreenConsentContract.Idle;
                    ScreenConsentDetail = "Ritorno alla sorgente Camera.";
                }
            }
            else if (newSource == "NONE" && ScreenConsentState != ScreenConsentContract.Idle)
            {
                ScreenConsentState = ScreenConsentContract.CanTransition(ScreenConsentState, ScreenConsentContract.Stopped)
                    ? ScreenConsentContract.Stopped
                    : ScreenConsentContract.Idle;
                ScreenConsentDetail = "Sorgente video non attiva.";
            }

            lock (_opusGate) if (neg.AudioChannels != _activeOpusChannels)
            {
                _opusDecoder?.Dispose();
                _opusDecoder = null;
                _activeOpusChannels = neg.AudioChannels;
            }
            int lookahead = neg.OpusLookaheadSamples;
            var mode = (audioCodec != "NONE", videoCodec != "NONE") switch
            {
                (true, true) => VoceSessionMode.StudioAv,
                (false, true) => VoceSessionMode.SoloWebcam,
                _ => VoceSessionMode.SoloMicrofono
            };
            SyncScheduler.Configure(mode, lookahead, 48_000);
            ActiveVideoCodecLabel = videoCodec == "NONE"
                ? "?"
                : videoCodec == "HEVC"
                    ? (neg.VideoProfile == "hevc_main" ? "HEVC Main (8-bit)" : "HEVC Main 10")
                    : videoCodec == "APV" ? "APV 4:2:2 10-bit" : videoCodec;
            Log.Info("NEGOTIATE", "SESSION_ACK", $"mode={mode}, source={ActiveVideoSource}, legacy={neg.LegacyCamera}, stream={streamId}, generation={generation}, profile={neg.VideoProfile}, depth={neg.BitDepth}, {w}x{h}@{neg.FpsNum}/{neg.FpsDen}, color={neg.ColorMatrix}/{neg.ColorTransfer}/{neg.ColorRange}, audio={audioCodec}, ch={_activeOpusChannels}, video={ActiveVideoCodecLabel}");
            Server.SendControlJson(JsonSerializer.Serialize(new
            {
                type = "session_ack",
                ok = true,
                source = newSource.ToLowerInvariant(),
                legacyCamera = neg.LegacyCamera,
                streamId = streamId,
                generation = generation,
                videoProfile = neg.VideoProfile,
                bitDepth = neg.BitDepth
            }));
            Notify();
        }
        else if (type == "device_capabilities")
        {
            if (root.TryGetProperty("lenses", out var lensesEl) && lensesEl.ValueKind == JsonValueKind.Array)
            {
                var parsed = new List<PhoneLensCapability>();
                foreach (var item in lensesEl.EnumerateArray())
                {
                    string camId = item.TryGetProperty("cameraId", out var idEl) ? idEl.GetString() ?? "0" : "0";
                    bool hasOis = item.TryGetProperty("hasOis", out var oEl) && oEl.GetBoolean();
                    bool hasHlg = item.TryGetProperty("supportsHlg10", out var hEl) && hEl.GetBoolean();
                    string facing = item.TryGetProperty("facing", out var fEl) ? fEl.GetString() ?? "back" : "back";
                    long min1080 = item.TryGetProperty("minFrameDuration1080pNs", out var m1) && m1.TryGetInt64(out var m1v) ? m1v : 16_666_666L;
                    long min4k = item.TryGetProperty("minFrameDuration4kNs", out var m4) && m4.TryGetInt64(out var m4v) ? m4v : 33_333_333L;
                    var sizes = new List<string>();
                    if (item.TryGetProperty("supportedOutputSizes", out var sArr) && sArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var s in sArr.EnumerateArray())
                            if (s.GetString() is { Length: > 0 } str) sizes.Add(str);
                    }
                    string role = facing == "front" ? "Frontale" : camId switch
                    {
                        "0" => "Principale",
                        "2" => "Wide",
                        "3" => "Ultrawide",
                        "4" => "Tele",
                        _ => "Lente"
                    };
                    string focal = "";
                    if (item.TryGetProperty("focalLengthsMm", out var fArr) && fArr.ValueKind == JsonValueKind.Array && fArr.GetArrayLength() > 0)
                    {
                        focal = $" {fArr[0].GetDouble():0.0}mm";
                    }
                    string label = $"{camId} · {role}{focal}{(hasOis ? " · OIS" : "")}";
                    parsed.Add(new PhoneLensCapability(camId, label, hasOis, hasHlg, sizes.ToArray(), min1080, min4k));
                }
                if (parsed.Count > 0)
                {
                    PhoneLenses = parsed;
                    Log.Info("CAPS", "PHONE_LENSES", $"Ricevute {parsed.Count} lenti hardware dal telefono.");
                    CapabilitiesReceived?.Invoke();
                    Notify();
                }
            }
        }
        else if (type == "camera_cmd_ack")
        {
            string prop = root.TryGetProperty("prop", out var p) ? p.GetString() ?? "" : "";
            bool ok = root.TryGetProperty("applied", out var a) && a.GetBoolean();
            string errCode = root.TryGetProperty("errorCode", out var ec) ? ec.GetString() ?? "" : "";
            LastCommandStatus = ok
                ? $"{prop}: confermato dal telefono."
                : (string.IsNullOrEmpty(errCode) ? $"{prop}: non applicato." : $"{prop}: {errCode}");
            Log.Info("CONTROL", ok ? "ACK_OK" : "ACK_FAIL", $"{prop}: applied={ok} {errCode}");
            Notify();
        }
    }

    private void SetStep(int step, string msg, VoceSessionState state)
    {
        SetupStep = step;
        SetupStepMessage = msg;
        SetState(state);
    }

    private void SetState(VoceSessionState state)
    {
        _state = state;
        Notify();
    }

    private void Notify() => StateChanged?.Invoke();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopClockSyncLoop();
        _workerCts.Cancel();
        _opusChannel.Writer.TryComplete();
        _videoQueue.Complete();
        _screenVideoQueue.Complete();
        _syncPlayoutQueue.Dispose();
        DisposeCandidateServer();
        UsbDiscovery.Dispose();
        Server.Dispose();
        VirtualCameraManager.StopForCurrentUser();
        lock (_opusGate)
        lock (_videoGate)
        lock (_screenVideoGate)
        {
        AudioOutput.Dispose();
        _opusDecoder?.Dispose();
        _apvDecoder?.Dispose();
        _hevcDecoder?.Dispose();
        _screenHevcDecoder?.Dispose();
        _colorPipeline?.Dispose();
        _gpuCompositor?.Dispose();
        FrameBus.Dispose();
        ApvReassembler.Dispose();
        }
        _lifecycleLock.Dispose();
        _workerCts.Dispose();
    }
}
