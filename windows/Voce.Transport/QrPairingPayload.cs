// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using QRCoder;

namespace Voce.Transport;

public sealed record QrPairingPayload(
    string Ssid,
    string Security,
    string Passphrase,
    string Ip,
    int Port,
    string CertFingerprintSha256Hex,
    string SessionId,
    string Token,
    long ExpiresAtEpochSec,
    string PcName)
{
    public bool IsExpired(long? nowEpochSec = null) =>
        (nowEpochSec ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()) > ExpiresAtEpochSec;

    public string ToUriString()
    {
        static string Esc(string v) => Uri.EscapeDataString(v);
        return $"voce://v2?ssid={Esc(Ssid)}&sec={Esc(Security)}&pwd={Esc(Passphrase)}" +
               $"&ip={Esc(Ip)}&port={Port}&fp={Esc(CertFingerprintSha256Hex.ToLowerInvariant())}" +
               $"&sid={Esc(SessionId)}&tok={Esc(Token)}&exp={ExpiresAtEpochSec}&pc={Esc(PcName)}";
    }

    public byte[] RenderQrPng(int pixelsPerModule = 10)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(ToUriString(), QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data);
        return png.GetGraphic(pixelsPerModule);
    }

    /// <summary>Mai esporre passphrase o token monouso nei log.</summary>
    public override string ToString()
    {
        string shortFp = CertFingerprintSha256Hex.Length <= 12
            ? CertFingerprintSha256Hex
            : $"{CertFingerprintSha256Hex[..8]}…{CertFingerprintSha256Hex[^4..]}";
        string tokMask = Token.Length <= 4 ? "****" : $"{Token[..2]}***{Token[^2..]}";
        return $"QrPairingPayload(ssid={Ssid}, sec={Security}, pwd=***, ip={Ip}, port={Port}, fp={shortFp}, sid={SessionId}, tok={tokMask}, exp={ExpiresAtEpochSec}, pc={PcName})";
    }

    public static QrPairingPayload CreateNew(
        string ssid,
        string security,
        string passphrase,
        string localIpv4,
        int udpPort,
        string certFingerprintHex,
        string pcName,
        int ttlSeconds = 120)
    {
        string sid = "s_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        string tok = Convert.ToHexString(RandomNumberGenerator.GetBytes(20)).ToLowerInvariant();
        long exp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Math.Clamp(ttlSeconds, 30, 600);
        return new QrPairingPayload(ssid, security, passphrase, localIpv4, udpPort, certFingerprintHex.ToLowerInvariant(), sid, tok, exp, pcName);
    }

    public static bool TryParse(string raw, out QrPairingPayload? payload, out string errorCode, out string errorMessage, long? nowEpochSec = null)
    {
        payload = null;
        errorCode = "ERR_QR_INVALID";
        errorMessage = "Formato QR non valido.";

        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, "voce", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, "v2", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var query = ParseQuery(uri.Query);
        string ssid = query.GetValueOrDefault("ssid", "");
        string sec = query.GetValueOrDefault("sec", "").ToUpperInvariant();
        string pwd = query.GetValueOrDefault("pwd", "");
        string ip = query.GetValueOrDefault("ip", "");
        string portStr = query.GetValueOrDefault("port", "");
        string fp = query.GetValueOrDefault("fp", "").ToLowerInvariant();
        string sid = query.GetValueOrDefault("sid", "");
        string tok = query.GetValueOrDefault("tok", "");
        string expStr = query.GetValueOrDefault("exp", "");
        string pc = query.GetValueOrDefault("pc", "PC Windows");
        if (string.IsNullOrWhiteSpace(pc)) pc = "PC Windows";

        if (string.Equals(sec, "LAN", StringComparison.OrdinalIgnoreCase))
        {
            // Modalità LAN esistente (senza hotspot Windows): SSID e password opzionali
            if (!IsPrivateIpv4(ip)) return false;
            if (!int.TryParse(portStr, out int lanPort) || lanPort is < 1024 or > 65535) return false;
            if (fp.Length != 64 || !fp.All(Uri.IsHexDigit)) return false;
            if (sid.Length is < 16 or > 64) return false;
            if (tok.Length is < 32 or > 128) return false;
            if (!long.TryParse(expStr, out long lanExp)) return false;
            long lanNow = nowEpochSec ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (lanNow > lanExp)
            {
                errorCode = "ERR_QR_EXPIRED";
                errorMessage = "QR scaduto.";
                return false;
            }
            payload = new QrPairingPayload(ssid, "LAN", pwd, ip, lanPort, fp, sid, tok, lanExp, pc[..Math.Min(pc.Length, 64)]);
            errorCode = "";
            errorMessage = "";
            return true;
        }

        if (ssid.Length == 0 || System.Text.Encoding.UTF8.GetByteCount(ssid) > 32) return false;
        if (sec is not ("WPA3T" or "WPA3" or "WPA2")) return false;
        if (pwd.Length is < 8 or > 63) return false;
        if (!IsPrivateIpv4(ip)) return false;
        if (!int.TryParse(portStr, out int port) || port is < 1024 or > 65535) return false;
        if (fp.Length != 64 || !fp.All(Uri.IsHexDigit)) return false;
        if (sid.Length is < 16 or > 64) return false;
        if (tok.Length is < 32 or > 128) return false;
        if (!long.TryParse(expStr, out long exp)) return false;

        long now = nowEpochSec ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (now > exp)
        {
            errorCode = "ERR_QR_EXPIRED";
            errorMessage = "QR scaduto.";
            return false;
        }

        payload = new QrPairingPayload(ssid, sec, pwd, ip, port, fp, sid, tok, exp, pc[..Math.Min(pc.Length, 64)]);
        errorCode = "";
        errorMessage = "";
        return true;
    }

    public static bool IsPrivateIpv4(string ip)
    {
        if (!IPAddress.TryParse(ip, out var addr) || addr.AddressFamily != AddressFamily.InterNetwork)
            return false;
        byte[] b = addr.GetAddressBytes();
        return b[0] == 10 ||
               (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
               (b[0] == 192 && b[1] == 168) ||
               (b[0] == 169 && b[1] == 254) ||
               b[0] == 127;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(query)) return dict;
        foreach (string pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            string k = Uri.UnescapeDataString(pair[..eq]);
            string v = Uri.UnescapeDataString(pair[(eq + 1)..]);
            dict[k] = v;
        }
        return dict;
    }
}
