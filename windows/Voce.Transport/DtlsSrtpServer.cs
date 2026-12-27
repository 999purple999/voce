// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using Org.BouncyCastle.X509;

namespace Voce.Transport;

public sealed record PhoneHeartbeatEvent(
    bool Muted,
    string Backend,
    double InferMs,
    int WifiFreqMhz,
    string WifiStd);

public sealed record AudioFrameEvent(
    ushort SequenceNumber,
    uint Timestamp,
    bool Marker,
    short[] PcmSamples480);

public sealed record OpusPacketEvent(
    ushort SequenceNumber,
    uint Timestamp,
    long CaptureNs,
    bool Marker,
    byte[] OpusPayload);

public sealed record VideoRtpPacketEvent(
    int PayloadType,
    ushort SequenceNumber,
    uint Timestamp,
    long CaptureNs,
    bool Marker,
    byte[] Payload,
    uint Ssrc = 0);

public sealed record TransportErrorEvent(string Code, string Message);

/// <summary>
/// Server UDP DTLS 1.2 + SRTP (RFC 5764 / RFC 7714 AEAD_AES_128_GCM).
/// - Un solo socket UDP legato all'IPv4 dinamico dell'interfaccia hotspot.
/// - Demux RFC 7983 (20..63 -> DTLS, 128..191 -> SRTP).
/// - Certificato EC P-256 effimero generato ad ogni sessione.
/// - Autenticazione segreto monouso `tok` dentro DTLS PRIMA di accettare qualsiasi pacchetto SRTP.
/// - Un solo mittente bloccato per sessione; heartbeat 1 s; timeout 15 s; nuove chiavi su riconnessione.
/// - Nessun fallback in chiaro.
/// </summary>
public sealed class DtlsSrtpServer : IDisposable
{
    public const int DefaultPort = 48720;
    public const int HotspotDiscoveryPort = 48722;
    public const string HotspotBeaconVersion = "voce-hs-v1";
    public const int TimeoutMs = 15_000;

    private readonly object _gate = new();
    private readonly SecureRandom _rng = new();
    private readonly AsymmetricCipherKeyPair _keyPair;
    private readonly X509Certificate _certificate;
    private readonly byte[] _certDer;
    private readonly BcTlsCrypto _crypto;

    private UdpClient? _udp;
    private UdpClient? _beaconUdp;
    private Task? _beaconTask;
    private CancellationTokenSource? _cts;
    private Task? _rxTask;
    private Task? _dtlsTask;
    private readonly BlockingCollection<byte[]> _dtlsRxQueue = new(256);

    private sealed record ActiveSrtpState(
        IPEndPoint Sender,
        SrtpAesGcmCipher Audio,
        SrtpAesGcmCipher CameraVideo,
        uint CameraSsrc,
        SrtpAesGcmCipher ScreenVideo,
        uint ScreenSsrc);

    private DtlsTransport? _activeDtls;
    private readonly object _dtlsSendLock = new();
    private SrtpAesGcmCipher? _srtpAudioIn;
    private SrtpAesGcmCipher? _srtpCameraIn;
    private SrtpAesGcmCipher? _srtpScreenIn;
    private ActiveSrtpState? _activeSrtpState;
    private IPEndPoint? _peerEndpoint;
    private IPEndPoint? _authorizedSender;
    private bool _tokenConsumed;
    private bool _authenticated;
    private string _expectedSessionId = "";
    private string _expectedToken = "";
    private long _tokenExpiresAtEpochSec;
    private uint _sessionSsrc;
    private uint _sessionVideoSsrc;
    private uint _sessionScreenSsrc;
    private long _lastActivityMs;
    private bool _disposed;

    // Statistiche sicurezza/demux
    public long DroppedUnauthenticatedSrtp { get; private set; }
    public long DroppedWrongSender { get; private set; }
    public long DroppedMalformed { get; private set; }
    public long DroppedReplayOrAuth { get; private set; }
    public long OpusPacketsReceived { get; private set; }
    public long VideoPacketsReceived { get; private set; }
    public long ScreenVideoPacketsReceived { get; private set; }
    public uint SessionVideoSsrc { get { lock (_gate) return _sessionVideoSsrc; } }
    public uint SessionScreenSsrc { get { lock (_gate) return _sessionScreenSsrc; } }

    public void ResetPacketCounters()
    {
        DroppedUnauthenticatedSrtp = 0;
        DroppedWrongSender = 0;
        DroppedMalformed = 0;
        DroppedReplayOrAuth = 0;
        OpusPacketsReceived = 0;
        VideoPacketsReceived = 0;
        ScreenVideoPacketsReceived = 0;
    }
    public int BoundPort { get; private set; }
    public string BoundIp { get; private set; } = "";
    /// <summary>ID della sessione di abbinamento corrente (usato per correlare tid+sid nelle offerte hotspot).</summary>
    public string CurrentSessionId { get { lock (_gate) return _expectedSessionId; } }
    public bool IsListening => Volatile.Read(ref _isListening);
    private bool _isListening;
    public string CertFingerprintSha256Hex { get; }
    public string PcName { get; }
    public bool IsAuthenticated => Volatile.Read(ref _authenticated);

    public event Action<string>? PhonePaired; // device model
    public event Action<PhoneHeartbeatEvent>? HeartbeatReceived;
    public event Action<AudioFrameEvent>? AudioFrameReceived;
    public event Action<OpusPacketEvent>? OpusPacketReceived;
    public event Action<VideoRtpPacketEvent>? VideoPacketReceived;
    public event Action<VideoRtpPacketEvent>? ScreenVideoPacketReceived;
    public event Action<string, System.Text.Json.JsonElement>? ControlMessageReceived;
    public event Action<TransportErrorEvent>? ErrorOccurred;
    public event Action<string>? SessionClosed;

    public Func<(double BufMs, double LossPct, double JitterMs)>? StatsProvider { get; set; }
    public TrustedPeerStore? PeerStore { get; set; }

    public DtlsSrtpServer(string? pcName = null, string? identityFile = null)
    {
        PcName = string.IsNullOrWhiteSpace(pcName) ? Environment.MachineName : pcName;
        _crypto = new BcTlsCrypto(_rng);
        (_keyPair, _certificate, _certDer) = identityFile == null ? GenerateEphemeralEcCertificate(_rng) : LoadCertificate(identityFile, _rng);
        CertFingerprintSha256Hex = Convert.ToHexString(SHA256.HashData(_certDer)).ToLowerInvariant();
    }

    public void StartListening(string bindIpv4, int port = DefaultPort)
    {
        Stop();
        UdpClient? udp = null;
        try
        {
            var ip = IPAddress.Parse(bindIpv4);
            udp = new UdpClient(new IPEndPoint(ip, port));
            udp.Client.ReceiveBufferSize = 16 * 1024 * 1024;
            udp.Client.SendBufferSize = 256 * 1024;
            _udp = udp;
            BoundIp = bindIpv4;
            BoundPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            lock (_gate)
            {
                if (_sessionSsrc == 0) _sessionSsrc = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
                if (_sessionVideoSsrc == 0 || _sessionVideoSsrc == _sessionSsrc)
                    _sessionVideoSsrc = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
                if (_sessionVideoSsrc == _sessionSsrc) _sessionVideoSsrc++;
                if (_sessionScreenSsrc == 0 || _sessionScreenSsrc == _sessionSsrc || _sessionScreenSsrc == _sessionVideoSsrc)
                    _sessionScreenSsrc = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
                while (_sessionScreenSsrc == _sessionSsrc || _sessionScreenSsrc == _sessionVideoSsrc)
                    _sessionScreenSsrc++;
            }
            Volatile.Write(ref _isListening, true);
            _rxTask = Task.Factory.StartNew(
                () => ReceiveLoop(udp, token),
                token,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            StartHotspotBeaconResponder(bindIpv4, token);
        }
        catch
        {
            Volatile.Write(ref _isListening, false);
            BoundIp = "";
            BoundPort = 0;
            try { udp?.Close(); udp?.Dispose(); } catch { }
            _udp = null;
            throw;
        }
    }

    public QrPairingPayload CreatePairingSession(string ssid, string security, string passphrase, int ttlSeconds = 120, QrPairingPayload? prepared = null)
    {
        lock (_gate)
        {
            if (!IsListening || string.IsNullOrEmpty(BoundIp) || BoundPort <= 0)
            {
                throw new InvalidOperationException("Impossibile generare un QR: il ricevitore UDP non è in ascolto.");
            }
            ResetSessionLocked();
            if (prepared != null && (prepared.Ip != BoundIp || prepared.Port != BoundPort ||
                prepared.CertFingerprintSha256Hex != CertFingerprintSha256Hex.ToLowerInvariant() ||
                prepared.ExpiresAtEpochSec <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
                prepared.Ssid != ssid || prepared.Security != security || prepared.Passphrase != passphrase))
                throw new InvalidOperationException("Invito hotspot non valido.");
            var qr = prepared ?? QrPairingPayload.CreateNew(
                ssid, security, passphrase, BoundIp, BoundPort, CertFingerprintSha256Hex, PcName, ttlSeconds);
            _expectedSessionId = qr.SessionId;
            _expectedToken = qr.Token;
            _tokenExpiresAtEpochSec = qr.ExpiresAtEpochSec;
            _tokenConsumed = false;
            _sessionSsrc = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
            _sessionVideoSsrc = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
            if (_sessionVideoSsrc == _sessionSsrc) _sessionVideoSsrc++;
            _sessionScreenSsrc = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
            while (_sessionScreenSsrc == _sessionSsrc || _sessionScreenSsrc == _sessionVideoSsrc)
                _sessionScreenSsrc++;
            return qr;
        }
    }

    public bool SendControlJson(string json)
    {
        DtlsTransport? dtls;
        lock (_gate)
        {
            if (!_authenticated || _activeDtls is null) return false;
            dtls = _activeDtls;
        }
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json.EndsWith('\n') ? json : json + "\n");
            lock (_dtlsSendLock)
            {
                dtls.Send(bytes, 0, bytes.Length);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void InvalidateSession(string reason = "session_reset")
    {
        bool hadAuth;
        lock (_gate)
        {
            hadAuth = _authenticated;
            ResetSessionLocked();
        }
        if (hadAuth) SessionClosed?.Invoke(reason);
    }

    public void Stop()
    {
        Volatile.Write(ref _isListening, false);
        _cts?.Cancel();
        InvalidateSession("server_stop");
        try { _beaconUdp?.Close(); _beaconUdp?.Dispose(); } catch { }
        _beaconUdp = null;
        try { _beaconTask?.Wait(200); } catch { }
        _beaconTask = null;
        try { _udp?.Close(); _udp?.Dispose(); } catch { }
        _udp = null;
        try { _rxTask?.Wait(300); } catch { }
        try { _dtlsTask?.Wait(300); } catch { }
        _rxTask = null;
        _dtlsTask = null;
        _cts?.Dispose();
        _cts = null;
        lock (_gate)
        {
            BoundIp = "";
            BoundPort = 0;
            _expectedSessionId = "";
            _expectedToken = "";
            _tokenExpiresAtEpochSec = 0;
        }
    }

    private void ResetSessionLocked()
    {
        _authenticated = false;
        _tokenConsumed = true;
        _authorizedSender = null;
        _peerEndpoint = null;
        _lastActivityMs = 0;

        if (_activeDtls is not null)
        {
            try
            {
                byte[] stop = Encoding.UTF8.GetBytes("{\"type\":\"stop\",\"reason\":\"server_close\"}\n");
                _activeDtls.Send(stop, 0, stop.Length);
            }
            catch { }
            try { _activeDtls.Close(); } catch { }
            _activeDtls = null;
        }
        Volatile.Write(ref _activeSrtpState, null);
        _srtpAudioIn?.ClearKeys();
        _srtpAudioIn = null;
        _srtpCameraIn?.ClearKeys();
        _srtpCameraIn = null;
        _srtpScreenIn?.ClearKeys();
        _srtpScreenIn = null;

        while (_dtlsRxQueue.TryTake(out _)) { }
    }

    private void ReceiveLoop(UdpClient udp, CancellationToken ct)
    {
        try
        {
            Thread.CurrentThread.Name = "Voce-UdpRx";
            Thread.CurrentThread.Priority = ThreadPriority.Highest;
        }
        catch { }
        bool dtlsStarting = false;
        byte[] rxBuf = new byte[2048];
        EndPoint remoteEp = new IPEndPoint(IPAddress.Any, 0);
        Socket sock = udp.Client;
        while (!ct.IsCancellationRequested)
        {
            int len;
            try
            {
                len = sock.ReceiveFrom(rxBuf, 0, rxBuf.Length, SocketFlags.None, ref remoteEp);
            }
            catch
            {
                if (ct.IsCancellationRequested) break;
                continue;
            }

            if (len <= 0)
            {
                DroppedMalformed++;
                continue;
            }

            var remote = (IPEndPoint)remoteEp;
            byte first = rxBuf[0];
            if (first is >= 20 and <= 63)
            {
                byte[] copy = new byte[len];
                Buffer.BlockCopy(rxBuf, 0, copy, 0, len);
                // DTLS record
                lock (_gate)
                {
                    if (_authorizedSender is not null && !remote.Equals(_authorizedSender))
                    {
                        DroppedWrongSender++;
                        continue;
                    }
                    _peerEndpoint ??= remote;
                    if (_activeDtls is null && !dtlsStarting)
                    {
                        dtlsStarting = true;
                        _dtlsRxQueue.TryAdd(copy);
                        _dtlsTask = Task.Run(() => RunDtlsServerSession(udp, remote, ct, () => dtlsStarting = false), ct);
                        continue;
                    }
                }
                _dtlsRxQueue.TryAdd(copy);
            }
            else if (first is >= 128 and <= 191)
            {
                // Percorso caldo SRTP senza lock (_gate)
                var srtp = Volatile.Read(ref _activeSrtpState);
                if (srtp is null)
                {
                    DroppedUnauthenticatedSrtp++;
                    continue;
                }

                if (!remote.Equals(srtp.Sender))
                {
                    DroppedWrongSender++;
                    continue;
                }

                var packetSpan = rxBuf.AsSpan(0, len);
                if (!RtpPacket.TryParseHeader(packetSpan, out var peekHdr))
                {
                    DroppedMalformed++;
                    continue;
                }

                if (peekHdr.Ssrc == srtp.ScreenSsrc)
                {
                    if (!srtp.ScreenVideo.TryUnprotect(packetSpan, out var sHdr, out var sPlain))
                    {
                        DroppedReplayOrAuth++;
                        continue;
                    }
                    ScreenVideoPacketsReceived++;
                    VideoPacketsReceived++;
                    Volatile.Write(ref _lastActivityMs, Environment.TickCount64);
                    ScreenVideoPacketReceived?.Invoke(new VideoRtpPacketEvent(sHdr.PayloadType, sHdr.SequenceNumber, sHdr.Timestamp, sHdr.CaptureNs, sHdr.Marker, sPlain, sHdr.Ssrc));
                    continue;
                }

                if (peekHdr.PayloadType is RtpPacket.PayloadTypeHevc or RtpPacket.PayloadTypeApv || peekHdr.Ssrc == srtp.CameraSsrc)
                {
                    if (!srtp.CameraVideo.TryUnprotect(packetSpan, out var vHdr, out var vPlain))
                    {
                        DroppedReplayOrAuth++;
                        continue;
                    }
                    VideoPacketsReceived++;
                    Volatile.Write(ref _lastActivityMs, Environment.TickCount64);
                    VideoPacketReceived?.Invoke(new VideoRtpPacketEvent(vHdr.PayloadType, vHdr.SequenceNumber, vHdr.Timestamp, vHdr.CaptureNs, vHdr.Marker, vPlain, vHdr.Ssrc));
                    continue;
                }

                if (!srtp.Audio.TryUnprotect(packetSpan, out var hdr, out var plain))
                {
                    DroppedReplayOrAuth++;
                    continue;
                }

                Volatile.Write(ref _lastActivityMs, Environment.TickCount64);
                if (hdr.PayloadType == RtpPacket.PayloadTypeOpus)
                {
                    OpusPacketsReceived++;
                    OpusPacketReceived?.Invoke(new OpusPacketEvent(hdr.SequenceNumber, hdr.Timestamp, hdr.CaptureNs, hdr.Marker, plain));
                }
                else if (hdr.PayloadType == RtpPacket.PayloadTypeL16 && plain.Length == RtpPacket.PayloadSize)
                {
                    short[] pcm = new short[RtpPacket.FrameSamples];
                    RtpPacket.ReadPcmBigEndian(plain, pcm);
                    AudioFrameReceived?.Invoke(new AudioFrameEvent(hdr.SequenceNumber, hdr.Timestamp, hdr.Marker, pcm));
                }
                else
                {
                    DroppedMalformed++;
                }
            }
            else
            {
                DroppedMalformed++;
            }
        }
    }

    private void RunDtlsServerSession(UdpClient udp, IPEndPoint remote, CancellationToken ct, Action onFinished)
    {
        try
        {
            var transport = new UdpServerMuxTransport(udp, remote, _dtlsRxQueue);
            byte[]? exportedEkm = null;

            var server = new VoceDtlsServer(_crypto, _keyPair, _certificate, ekm => exportedEkm = ekm);
            var proto = new DtlsServerProtocol();
            var dtls = proto.Accept(server, transport);

            lock (_gate)
            {
                _activeDtls = dtls;
            }

            if (exportedEkm is null || exportedEkm.Length < 56)
            {
                SendErrorAndClose(dtls, "ERR_SRTP_EXPORT", "Export chiavi SRTP non riuscito.");
                return;
            }

            byte[] clientMasterKey = exportedEkm[..16];
            byte[] clientMasterSalt = exportedEkm[32..44];
            var (kE, kS) = SrtpAesGcmCipher.DeriveSessionKeys(clientMasterKey, clientMasterSalt);
            Array.Clear(clientMasterKey);
            Array.Clear(clientMasterSalt);
            Array.Clear(exportedEkm);

            // Finestra estesa anche sull'audio per recupero NACK Opus senza falsi replay.
            var srtpAudioCipher = new SrtpAesGcmCipher(kE, kS, replayWindowBits: 512);
            // Finestra estesa sui due canali video indipendenti per recupero NACK.
            var srtpCameraCipher = new SrtpAesGcmCipher(kE, kS, replayWindowBits: 2048);
            var srtpScreenCipher = new SrtpAesGcmCipher(kE, kS, replayWindowBits: 2048);
            Volatile.Write(ref _lastActivityMs, Environment.TickCount64);

            // Loop controllo dentro DTLS (auth obbligatorio prima dell'audio)
            byte[] rx = new byte[16384];
            while (!ct.IsCancellationRequested)
            {
                long elapsed = Environment.TickCount64 - Volatile.Read(ref _lastActivityMs);
                if (elapsed > TimeoutMs)
                {
                    ErrorOccurred?.Invoke(new TransportErrorEvent("ERR_TIMEOUT", "Timeout comunicazione telefono (15 s)."));
                    break;
                }

                int n;
                try
                {
                    n = dtls.Receive(rx, 0, rx.Length, 500);
                }
                catch
                {
                    continue;
                }
                if (n <= 0) continue;

                string raw = Encoding.UTF8.GetString(rx, 0, n).Trim();
                foreach (string line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!HandleControlMessage(line, dtls, remote, srtpAudioCipher, srtpCameraCipher, srtpScreenCipher))
                    {
                        return;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(new TransportErrorEvent("ERR_DTLS", $"Sessione DTLS terminata: {ex.Message}"));
        }
        finally
        {
            bool wasAuth;
            lock (_gate)
            {
                wasAuth = _authenticated;
                ResetSessionLocked();
            }
            onFinished();
            if (wasAuth) SessionClosed?.Invoke("disconnected");
        }
    }

    private bool HandleControlMessage(string json, DtlsTransport dtls, IPEndPoint remote, SrtpAesGcmCipher srtpAudioCipher, SrtpAesGcmCipher srtpCameraCipher, SrtpAesGcmCipher srtpScreenCipher)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string type = root.TryGetProperty("type", out var tEl) ? tEl.GetString() ?? "" : "";

            switch (type)
            {
                case "auth":
                {
                    string sid = root.TryGetProperty("sid", out var sEl) ? sEl.GetString() ?? "" : "";
                    string tok = root.TryGetProperty("tok", out var kEl) ? kEl.GetString() ?? "" : "";
                    string device = root.TryGetProperty("device", out var dEl) ? dEl.GetString() ?? "Android" : "Android";
                    string peerId = root.TryGetProperty("peerId", out var pEl) ? pEl.GetString() ?? "" : "";
                    string phoneFp = root.TryGetProperty("phoneFp", out var fpEl) ? fpEl.GetString() ?? "" : "";

                    long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    bool valid;
                    lock (_gate)
                    {
                        bool sidOk = ConstantTimeEquals(sid, _expectedSessionId);
                        bool tokOk = ConstantTimeEquals(tok, _expectedToken);
                        bool notExpired = now <= _tokenExpiresAtEpochSec;
                        valid = !_tokenConsumed && sidOk && tokOk && notExpired;
                        if (valid)
                        {
                            _tokenConsumed = true;
                            _authenticated = true;
                            _authorizedSender = remote;
                            _srtpAudioIn = srtpAudioCipher;
                            _srtpCameraIn = srtpCameraCipher;
                            _srtpScreenIn = srtpScreenCipher;
                            Volatile.Write(ref _activeSrtpState, new ActiveSrtpState(remote, srtpAudioCipher, srtpCameraCipher, _sessionVideoSsrc, srtpScreenCipher, _sessionScreenSsrc));
                        }
                    }

                    if (!valid)
                    {
                        SendErrorAndClose(dtls, "ERR_TOKEN_INVALID", "Token non valido, scaduto o già usato.");
                        ErrorOccurred?.Invoke(new TransportErrorEvent("ERR_TOKEN_INVALID", "Tentativo di abbinamento rifiutato (token non valido/scaduto)."));
                        return false;
                    }

                    string? issuedReconnectSecret = null;
                    if (PeerStore is not null && !string.IsNullOrWhiteSpace(peerId) && !string.IsNullOrWhiteSpace(phoneFp))
                    {
                        issuedReconnectSecret = TrustedPeerStore.GenerateReconnectSecretHex();
                        var existing = PeerStore.GetAll().FirstOrDefault(p => string.Equals(p.PeerId, peerId, StringComparison.OrdinalIgnoreCase));
                        var transports = existing is not null
                            ? existing.SupportedTransports.Append("Hotspot").Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                            : new[] { "Hotspot" };
                        PeerStore.Upsert(new TrustedPeerRecord(
                            PeerId: peerId,
                            Alias: device,
                            CertFingerprintHex: phoneFp,
                            LastSeenUtc: DateTimeOffset.UtcNow,
                            SupportedTransports: transports,
                            IsPreferred: true,
                            ReconnectSecretHex: issuedReconnectSecret));
                    }

                    Volatile.Write(ref _lastActivityMs, Environment.TickCount64);
                    string readyJson = issuedReconnectSecret is not null
                        ? JsonSerializer.Serialize(new { type = "ready", pcName = PcName, ssrc = _sessionSsrc, videoSsrc = _sessionVideoSsrc, screenSsrc = _sessionScreenSsrc, reconnectSecret = issuedReconnectSecret }) + "\n"
                        : JsonSerializer.Serialize(new { type = "ready", pcName = PcName, ssrc = _sessionSsrc, videoSsrc = _sessionVideoSsrc, screenSsrc = _sessionScreenSsrc }) + "\n";
                    byte[] readyBytes = Encoding.UTF8.GetBytes(readyJson);
                    lock (_dtlsSendLock) { dtls.Send(readyBytes, 0, readyBytes.Length); }
                    PhonePaired?.Invoke(device);
                    return true;
                }

                case "auth_trusted":
                {
                    string peerId = root.TryGetProperty("peerId", out var pEl) ? pEl.GetString() ?? "" : "";
                    string phoneFp = root.TryGetProperty("phoneFp", out var fpEl) ? fpEl.GetString() ?? "" : "";
                    string secret = root.TryGetProperty("reconnectSecret", out var secEl) ? secEl.GetString() ?? "" : "";
                    string device = root.TryGetProperty("device", out var dEl) ? dEl.GetString() ?? "Android" : "Android";

                    var matched = PeerStore?.FindByTrustedAuth(peerId, phoneFp, secret);
                    if (matched is null)
                    {
                        SendErrorAndClose(dtls, "ERR_PEER_REVOKED", "Dispositivo non abbinato o revocato sul PC. Scansiona il QR per riabbinare.");
                        ErrorOccurred?.Invoke(new TransportErrorEvent("ERR_PEER_REVOKED", "Tentativo di riconnessione automatica rifiutato (dispositivo sconosciuto o revocato)."));
                        return false;
                    }

                    lock (_gate)
                    {
                        _tokenConsumed = true;
                        _authenticated = true;
                        _authorizedSender = remote;
                        _srtpAudioIn = srtpAudioCipher;
                        _srtpCameraIn = srtpCameraCipher;
                        _srtpScreenIn = srtpScreenCipher;
                        Volatile.Write(ref _activeSrtpState, new ActiveSrtpState(remote, srtpAudioCipher, srtpCameraCipher, _sessionVideoSsrc, srtpScreenCipher, _sessionScreenSsrc));
                    }

                    PeerStore?.Upsert(matched with { Alias = device, LastSeenUtc = DateTimeOffset.UtcNow });
                    Volatile.Write(ref _lastActivityMs, Environment.TickCount64);
                    string readyJson = JsonSerializer.Serialize(new
                    {
                        type = "ready",
                        pcName = PcName,
                        ssrc = _sessionSsrc,
                        videoSsrc = _sessionVideoSsrc,
                        screenSsrc = _sessionScreenSsrc,
                        trustedReconnect = true,
                    }) + "\n";
                    byte[] readyBytes = Encoding.UTF8.GetBytes(readyJson);
                    lock (_dtlsSendLock) { dtls.Send(readyBytes, 0, readyBytes.Length); }
                    PhonePaired?.Invoke(device);
                    return true;
                }

                case "clock_sync_req":
                {
                    if (!IsAuthenticated) return false;
                    Volatile.Write(ref _lastActivityMs, Environment.TickCount64);
                    long t1 = root.TryGetProperty("t1", out var t1El) ? t1El.GetInt64() : 0;
                    long freq = System.Diagnostics.Stopwatch.Frequency;
                    long t2 = (long)((Int128)System.Diagnostics.Stopwatch.GetTimestamp() * 1_000_000_000L / freq);
                    long t3 = (long)((Int128)System.Diagnostics.Stopwatch.GetTimestamp() * 1_000_000_000L / freq);
                    string resp = JsonSerializer.Serialize(new { type = "clock_sync_resp", t1, t2, t3 }) + "\n";
                    byte[] respBytes = Encoding.UTF8.GetBytes(resp);
                    lock (_dtlsSendLock) { dtls.Send(respBytes, 0, respBytes.Length); }
                    return true;
                }

                case "hb":
                {
                    if (!IsAuthenticated) return false;
                    Volatile.Write(ref _lastActivityMs, Environment.TickCount64);
                    bool muted = root.TryGetProperty("muted", out var mEl) && mEl.GetBoolean();
                    string backend = root.TryGetProperty("backend", out var bEl) ? bEl.GetString() ?? "n/d" : "n/d";
                    double inferMs = root.TryGetProperty("inferMs", out var iEl) ? iEl.GetDouble() : 0.0;
                    int freq = root.TryGetProperty("wifiFreqMhz", out var fEl) ? fEl.GetInt32() : 0;
                    string std = root.TryGetProperty("wifiStd", out var wEl) ? wEl.GetString() ?? "" : "";
                    HeartbeatReceived?.Invoke(new PhoneHeartbeatEvent(muted, backend, inferMs, freq, std));

                    var stats = StatsProvider?.Invoke() ?? (0.0, 0.0, 0.0);
                    string ackJson = JsonSerializer.Serialize(new
                    {
                        type = "hb_ack",
                        t = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                        bufMs = Math.Round(stats.BufMs, 1),
                        lossPct = Math.Round(stats.LossPct, 2),
                        jitterMs = Math.Round(stats.JitterMs, 2),
                    }) + "\n";
                    byte[] ackBytes = Encoding.UTF8.GetBytes(ackJson);
                    lock (_dtlsSendLock) { dtls.Send(ackBytes, 0, ackBytes.Length); }
                    return true;
                }

                case "stop":
                    return false;

                default:
                    if (IsAuthenticated)
                    {
                        Volatile.Write(ref _lastActivityMs, Environment.TickCount64);
                        ControlMessageReceived?.Invoke(type, root.Clone());
                    }
                    return true;
            }
        }
        catch
        {
            DroppedMalformed++;
            return true;
        }
    }

    private void StartHotspotBeaconResponder(string bindIpv4, CancellationToken ct)
    {
        try
        {
            var ip = IPAddress.Parse(bindIpv4);
            var beacon = new UdpClient(new IPEndPoint(ip, HotspotDiscoveryPort));
            _beaconUdp = beacon;
            _beaconTask = Task.Run(() =>
            {
                EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                byte[] buf = new byte[512];
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        int n = beacon.Client.ReceiveFrom(buf, 0, buf.Length, SocketFlags.None, ref remote);
                        if (n <= 0) continue;
                        string text = Encoding.UTF8.GetString(buf, 0, n);
                        if (!text.Contains(HotspotBeaconVersion, StringComparison.Ordinal) ||
                            !text.Contains("\"probe\"", StringComparison.Ordinal)) continue;
                        byte[] reply = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
                        {
                            v = HotspotBeaconVersion,
                            role = "pc",
                            pcName = PcName,
                            fp = CertFingerprintSha256Hex,
                            dtlsPort = BoundPort,
                        }));
                        beacon.Client.SendTo(reply, reply.Length, SocketFlags.None, remote);
                    }
                    catch
                    {
                        if (ct.IsCancellationRequested) break;
                    }
                }
            }, ct);
        }
        catch
        {
            // Non fatale (es. porta 48722 già occupata in test unitari paralleli).
        }
    }

    private static void SendErrorAndClose(DtlsTransport dtls, string code, string message)
    {
        try
        {
            string json = JsonSerializer.Serialize(new { type = "error", code, message }) + "\n";
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            dtls.Send(bytes, 0, bytes.Length);
        }
        catch { }
    }

    private static bool ConstantTimeEquals(string a, string b)
    {
        byte[] ba = Encoding.UTF8.GetBytes(a);
        byte[] bb = Encoding.UTF8.GetBytes(b);
        return CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    // USB discovery and DTLS must use the exact same pin, including across restarts.
    private static (AsymmetricCipherKeyPair, X509Certificate, byte[]) LoadCertificate(string file, SecureRandom rng)
    {
        if (File.Exists(file))
        {
            byte[] plain = PcDurableIdentity.Unprotect(File.ReadAllBytes(file))
                ?? throw new CryptographicException("Identità DTLS non leggibile per questo account Windows.");
            try
            {
                using var input = new BinaryReader(new MemoryStream(plain));
                var cert = new X509CertificateParser().ReadCertificate(input.ReadBytes(input.ReadInt32()));
                var key = PrivateKeyFactory.CreateKey(input.ReadBytes(input.ReadInt32()));
                if (cert.IsValid(DateTime.UtcNow.AddDays(1)))
                    return (new AsymmetricCipherKeyPair(cert.GetPublicKey(), key), cert, cert.GetEncoded());
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        var fresh = GenerateEphemeralEcCertificate(rng, 365);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var secret = Org.BouncyCastle.Pkcs.PrivateKeyInfoFactory.CreatePrivateKeyInfo(fresh.KeyPair.Private).GetEncoded();
        using var buffer = new MemoryStream();
        try
        {
            using var writer = new BinaryWriter(buffer, Encoding.UTF8, true);
            writer.Write(fresh.Der.Length); writer.Write(fresh.Der);
            writer.Write(secret.Length); writer.Write(secret);
            var bytes = buffer.ToArray();
            try
            {
                var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(tmp, PcDurableIdentity.Protect(bytes));
                File.Move(tmp, file, true);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        finally { CryptographicOperations.ZeroMemory(secret); CryptographicOperations.ZeroMemory(buffer.GetBuffer()); }
        return fresh;
    }

    private static (AsymmetricCipherKeyPair KeyPair, X509Certificate Cert, byte[] Der) GenerateEphemeralEcCertificate(SecureRandom rng, int days = 1)
    {
        var gen = new ECKeyPairGenerator("ECDSA");
        gen.Init(new Org.BouncyCastle.Crypto.Parameters.ECKeyGenerationParameters(
            Org.BouncyCastle.Asn1.Sec.SecNamedCurves.GetOid("secp256r1"), rng));
        var kp = gen.GenerateKeyPair();

        var certGen = new X509V3CertificateGenerator();
        certGen.SetSerialNumber(BigInteger.ValueOf(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        var name = new X509Name("CN=Voce Local Session");
        certGen.SetIssuerDN(name);
        certGen.SetSubjectDN(name);
        certGen.SetNotBefore(DateTime.UtcNow.AddMinutes(-5));
        certGen.SetNotAfter(DateTime.UtcNow.AddDays(days));
        certGen.SetPublicKey(kp.Public);

        var signer = new Asn1SignatureFactory("SHA256WITHECDSA", kp.Private, rng);
        var cert = certGen.Generate(signer);
        return (kp, cert, cert.GetEncoded());
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _dtlsRxQueue.Dispose();
    }

    private sealed class VoceDtlsServer : DefaultTlsServer
    {
        private readonly AsymmetricCipherKeyPair _kp;
        private readonly X509Certificate _cert;
        private readonly Action<byte[]> _onEkm;
        private readonly BcTlsCrypto _bcCrypto;

        public VoceDtlsServer(BcTlsCrypto crypto, AsymmetricCipherKeyPair kp, X509Certificate cert, Action<byte[]> onEkm)
            : base(crypto)
        {
            _bcCrypto = crypto;
            _kp = kp;
            _cert = cert;
            _onEkm = onEkm;
        }

        protected override ProtocolVersion[] GetSupportedVersions() => ProtocolVersion.DTLSv12.Only();

        protected override int[] GetSupportedCipherSuites() =>
        [
            CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,
            CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,
        ];

        public override IDictionary<int, byte[]> GetServerExtensions()
        {
            var exts = base.GetServerExtensions() ?? new Dictionary<int, byte[]>();
            var srtp = new UseSrtpData([SrtpProtectionProfile.SRTP_AEAD_AES_128_GCM], []);
            TlsSrtpUtilities.AddUseSrtpExtension(exts, srtp);
            return exts;
        }

        public override void ProcessClientExtensions(IDictionary<int, byte[]> clientExtensions)
        {
            base.ProcessClientExtensions(clientExtensions);
            var srtp = TlsSrtpUtilities.GetUseSrtpExtension(clientExtensions);
            if (srtp is null || !srtp.ProtectionProfiles.Contains(SrtpProtectionProfile.SRTP_AEAD_AES_128_GCM))
            {
                throw new TlsFatalAlert(AlertDescription.illegal_parameter);
            }
        }

        protected override TlsCredentialedSigner GetECDsaSignerCredentials()
        {
            var chain = new Certificate([new BcTlsCertificate(_bcCrypto, _cert.GetEncoded())]);
            var sigAlg = new SignatureAndHashAlgorithm(Org.BouncyCastle.Tls.HashAlgorithm.sha256, SignatureAlgorithm.ecdsa);
            var cp = new TlsCryptoParameters(m_context);
            return new BcDefaultTlsCredentialedSigner(cp, _bcCrypto, _kp.Private, chain, sigAlg);
        }

        public override void NotifyHandshakeComplete()
        {
            base.NotifyHandshakeComplete();
            byte[] ekm = m_context.ExportKeyingMaterial(ExporterLabel.dtls_srtp, null, 56);
            _onEkm(ekm);
        }
    }

    private sealed class UdpServerMuxTransport : DatagramTransport
    {
        private readonly UdpClient _udp;
        private readonly IPEndPoint _remote;
        private readonly BlockingCollection<byte[]> _rxQueue;

        public UdpServerMuxTransport(UdpClient udp, IPEndPoint remote, BlockingCollection<byte[]> rxQueue)
        {
            _udp = udp;
            _remote = remote;
            _rxQueue = rxQueue;
        }

        public int GetReceiveLimit() => 1450;
        public int GetSendLimit() => 1400;

        public int Receive(byte[] buf, int off, int len, int waitMillis)
        {
            if (!_rxQueue.TryTake(out byte[]? pkt, Math.Max(1, waitMillis)))
                throw new SocketException((int)SocketError.TimedOut);
            int copy = Math.Min(len, pkt.Length);
            Buffer.BlockCopy(pkt, 0, buf, off, copy);
            return copy;
        }

        public int Receive(Span<byte> buf, int waitMillis)
        {
            if (!_rxQueue.TryTake(out byte[]? pkt, Math.Max(1, waitMillis)))
                throw new SocketException((int)SocketError.TimedOut);
            int copy = Math.Min(buf.Length, pkt.Length);
            pkt.AsSpan(0, copy).CopyTo(buf);
            return copy;
        }

        public void Send(byte[] buf, int off, int len)
        {
            byte[] data = off == 0 && len == buf.Length ? buf : buf[off..(off + len)];
            _udp.Send(data, data.Length, _remote);
        }

        public void Send(ReadOnlySpan<byte> buf)
        {
            byte[] data = buf.ToArray();
            _udp.Send(data, data.Length, _remote);
        }

        public void Close() { }
    }
}
