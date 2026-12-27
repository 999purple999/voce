// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Voce.Hotspot;

public enum UsbPathStatus
{
    NoUsbInterface,
    InterfaceUpNoPeer,
    PeerDiscovered,
    Paused
}

public sealed record DiscoveredUsbPeer(
    string PeerId,
    string Name,
    string FingerprintHex,
    string PeerIp,
    int DtlsPort,
    string NonceHex,
    string LocalUsbIp,
    string AdapterName,
    DateTimeOffset SeenAtUtc);

public sealed record UsbDiscoverySnapshot(
    UsbPathStatus Status,
    string AdapterName,
    string LocalIpv4,
    string GatewayIpv4,
    string StatusMessageIt,
    DiscoveredUsbPeer? LastPeer);

/// <summary>
/// Ricerca continua event-driven di telefoni VOCE via tethering USB Android (senza QR e senza ADB).
/// - Ascolta NetworkAddressChanged / NetworkAvailabilityChanged (debounce 300 ms).
/// - Backoff esponenziale 1/2/4/8 s poi 15 s con jitter; nessun ciclo occupato né scansione sottoreti.
/// - Beacon UDP JSON `voce-disc-v1` sulla porta 48721 (broadcast sottorete + unicast al gateway USB).
/// </summary>
public sealed class UsbNetworkDiscoveryService : IDisposable
{
    public const int DiscoveryPort = 48721;
    public const string BeaconVersion = "voce-disc-v1";
    private static readonly int[] BackoffSec = [1, 2, 4, 8, 15];

    private readonly string _pcPeerId;
    private readonly string _pcName;
    private readonly string _pcFingerprintHex;
    private readonly int _dtlsPort;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _trigger = new(0, 1);
    private readonly Task _loopTask;

    private bool _paused;
    private bool _disposed;
    private long _lastEventMs;
    private DiscoveredUsbPeer? _lastPeer;
    private readonly Dictionary<string, (string NonceHex, DateTimeOffset ExpiresAtUtc)> _pendingNonces = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _nonceLock = new();
    private UsbDiscoverySnapshot _snapshot = new(
        UsbPathStatus.NoUsbInterface, "", "", "",
        "Nessun cavo dati USB con tethering rilevato. Collega il cavo e abilita Tethering USB su Android.", null);

    public UsbDiscoverySnapshot Snapshot => Volatile.Read(ref _snapshot);
    public event Action<UsbDiscoverySnapshot>? SnapshotChanged;
    public event Action<DiscoveredUsbPeer>? PeerDiscovered;

    public UsbNetworkDiscoveryService(string pcPeerId, string pcName, string pcFingerprintHex, int dtlsPort = 48720)
    {
        _pcPeerId = pcPeerId;
        _pcName = pcName;
        _pcFingerprintHex = pcFingerprintHex;
        _dtlsPort = dtlsPort;

        NetworkChange.NetworkAddressChanged += OnNetworkEvent;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityEvent;

        _loopTask = Task.Run(() => DiscoveryLoopAsync(_cts.Token));
    }

    public void SearchNow()
    {
        if (_paused || _disposed) return;
        try { _trigger.Release(); } catch (SemaphoreFullException) { }
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (paused)
        {
            UpdateSnapshot(new UsbDiscoverySnapshot(
                UsbPathStatus.Paused, "", "", "", "Ricerca USB in pausa.", _lastPeer));
        }
        else
        {
            SearchNow();
        }
    }

    private void OnNetworkEvent(object? sender, EventArgs e)
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Exchange(ref _lastEventMs, now) < 300) return;
        SearchNow();
    }

    private void OnNetworkAvailabilityEvent(object? sender, NetworkAvailabilityEventArgs e) => OnNetworkEvent(sender, e);

    private async Task DiscoveryLoopAsync(CancellationToken ct)
    {
        int attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            if (!_paused)
            {
                try
                {
                    bool found = await ProbeOnceAsync(ct);
                    attempt = found ? 0 : Math.Min(attempt + 1, BackoffSec.Length - 1);
                }
                catch
                {
                    attempt = Math.Min(attempt + 1, BackoffSec.Length - 1);
                }
            }

            int baseMs = BackoffSec[attempt] * 1000;
            int jitterMs = RandomNumberGenerator.GetInt32(0, 350);
            try
            {
                bool signaled = await _trigger.WaitAsync(baseMs + jitterMs, ct);
                if (signaled)
                {
                    // Debounce 300 ms e reset backoff SOLO su evento reale (mai su timeout!)
                    await Task.Delay(300, ct);
                    attempt = 0;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task<bool> ProbeOnceAsync(CancellationToken ct)
    {
        var candidate = FindCandidateUsbInterface();
        if (candidate is null)
        {
            lock (_nonceLock) _pendingNonces.Clear();
            _lastPeer = null;
            UpdateSnapshot(new UsbDiscoverySnapshot(
                UsbPathStatus.NoUsbInterface, "", "", "",
                "Nessuna rete USB-C attiva. Collega un cavo dati e abilita Tethering USB su Android.", null));
            return false;
        }

        var (name, localIp, mask, gatewayIp) = candidate.Value;
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Parse(localIp), 0));
        udp.EnableBroadcast = true;
        udp.Client.ReceiveTimeout = 650;

        string nonce = GetOrCreateStableNonce("link:" + localIp, "");
        string beacon = JsonSerializer.Serialize(new
        {
            v = BeaconVersion,
            role = "pc",
            peerId = _pcPeerId,
            name = _pcName,
            fp = _pcFingerprintHex,
            dtlsPort = _dtlsPort,
            nonce,
            ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        });
        byte[] payload = Encoding.UTF8.GetBytes(beacon);

        // 1) Broadcast limitato al link USB
        string bcastIp = ComputeBroadcastIpv4(localIp, mask);
        try { await udp.SendAsync(payload, new IPEndPoint(IPAddress.Parse(bcastIp), DiscoveryPort), ct); } catch { }

        // 2) Unicast diretto al gateway USB (spesso il telefono stesso) se multicast/broadcast filtrato
        if (!string.IsNullOrEmpty(gatewayIp))
        {
            try { await udp.SendAsync(payload, new IPEndPoint(IPAddress.Parse(gatewayIp), DiscoveryPort), ct); } catch { }
        }

        try
        {
            using var rxCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            rxCts.CancelAfter(600);
            var rx = await udp.ReceiveAsync(rxCts.Token);
            var parsed = TryParsePhoneBeacon(rx.Buffer, rx.RemoteEndPoint.Address.ToString(), localIp, name, nonce);
            if (parsed is not null && parsed.NonceHex == nonce && parsed.FingerprintHex.Length == 64 && parsed.FingerprintHex.All(Uri.IsHexDigit))
            {
                var stabilized = parsed;
                _lastPeer = stabilized;
                UpdateSnapshot(new UsbDiscoverySnapshot(
                    UsbPathStatus.PeerDiscovered, name, localIp, gatewayIp,
                    $"Trovato {stabilized.Name} su USB-C ({stabilized.PeerIp}).", stabilized));
                PeerDiscovered?.Invoke(stabilized);
                return true;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (SocketException) { }

        UpdateSnapshot(new UsbDiscoverySnapshot(
            UsbPathStatus.InterfaceUpNoPeer, name, localIp, gatewayIp,
            $"Rete USB attiva ({name}, {localIp}), in attesa di VOCE sul telefono.", _lastPeer));
        return false;
    }

    public static DiscoveredUsbPeer? TryParsePhoneBeacon(
        ReadOnlySpan<byte> utf8,
        string remoteIp,
        string localUsbIp,
        string adapterName,
        string fallbackNonce)
    {
        try
        {
            using var doc = JsonDocument.Parse(utf8.ToArray());
            var root = doc.RootElement;
            if (!root.TryGetProperty("v", out var v) || v.GetString() != BeaconVersion) return null;
            if (!root.TryGetProperty("role", out var r) || r.GetString() != "phone") return null;

            string peerId = root.TryGetProperty("peerId", out var pid) ? pid.GetString() ?? "" : "";
            string name = root.TryGetProperty("name", out var nm) ? nm.GetString() ?? "Android" : "Android";
            string fp = root.TryGetProperty("fp", out var fpe) ? fpe.GetString() ?? "" : "";
            int port = root.TryGetProperty("dtlsPort", out var dp) ? dp.GetInt32() : 48720;
            string nonce = root.TryGetProperty("nonce", out var nc) ? nc.GetString() ?? fallbackNonce : fallbackNonce;
            if (string.IsNullOrEmpty(peerId) || fp.Length < 16) return null;

            return new DiscoveredUsbPeer(peerId, name, fp.ToLowerInvariant(), remoteIp, port, nonce, localUsbIp, adapterName, DateTimeOffset.UtcNow);
        }
        catch
        {
            return null;
        }
    }

    public static (string Name, string LocalIp, IPAddress Mask, string GatewayIp)? FindCandidateUsbInterface()
    {
        var interfaces = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                        n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                        n.NetworkInterfaceType != NetworkInterfaceType.Wireless80211 &&
                        LooksLikeUsbTether(n));

        foreach (var ni in interfaces)
        {
            var props = ni.GetIPProperties();
            string gw = props.GatewayAddresses
                .FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "";

            foreach (var ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var b = ua.Address.GetAddressBytes();
                bool isPrivate = b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
                if (!isPrivate) continue;
                return (ni.Name, ua.Address.ToString(), ua.IPv4Mask ?? IPAddress.Parse("255.255.255.0"), gw);
            }
        }
        return null;
    }

    private static bool LooksLikeUsbTether(NetworkInterface ni)
    {
        string text = $"{ni.Name} {ni.Description}";
        return text.Contains("RNDIS", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("USB", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("NCM", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Remote NDIS", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Android", StringComparison.OrdinalIgnoreCase);
    }

    private static string ComputeBroadcastIpv4(string ipStr, IPAddress mask)
    {
        byte[] ip = IPAddress.Parse(ipStr).GetAddressBytes();
        byte[] m = mask.GetAddressBytes();
        byte[] b = new byte[4];
        for (int i = 0; i < 4; i++) b[i] = (byte)(ip[i] | ~m[i]);
        return new IPAddress(b).ToString();
    }

    private string GetOrCreateStableNonce(string peerId, string candidateNonce)
    {
        lock (_nonceLock)
        {
            var now = DateTimeOffset.UtcNow;
            if (_pendingNonces.TryGetValue(peerId, out var entry) && now < entry.ExpiresAtUtc)
            {
                return entry.NonceHex;
            }
            string nonce = string.IsNullOrWhiteSpace(candidateNonce)
                ? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()
                : candidateNonce;
            _pendingNonces[peerId] = (nonce, now.AddSeconds(60));
            return nonce;
        }
    }

    public void RenewCode() { lock (_nonceLock) _pendingNonces.Clear(); SearchNow(); }

    public void ClearPendingNonce(string peerId)
    {
        lock (_nonceLock) _pendingNonces.Remove(peerId);
    }

    public bool SendPairAccept(DiscoveredUsbPeer peer, string sessionId, string token, int dtlsPort)
    {
        try
        {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Parse(peer.LocalUsbIp), 0));
            string json = JsonSerializer.Serialize(new
            {
                v = BeaconVersion,
                role = "pair_accept",
                peerId = _pcPeerId,
                name = _pcName,
                fp = _pcFingerprintHex,
                dtlsPort,
                nonce = peer.NonceHex,
                sid = sessionId,
                tok = token,
                exp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 60
            });
            byte[] payload = Encoding.UTF8.GetBytes(json);
            udp.Send(payload, payload.Length, new IPEndPoint(IPAddress.Parse(peer.PeerIp), DiscoveryPort));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void UpdateSnapshot(UsbDiscoverySnapshot snap)
    {
        Volatile.Write(ref _snapshot, snap);
        SnapshotChanged?.Invoke(snap);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        NetworkChange.NetworkAddressChanged -= OnNetworkEvent;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityEvent;
        _cts.Cancel();
        try { _loopTask.Wait(400); } catch { }
        _trigger.Dispose();
        _cts.Dispose();
    }
}
