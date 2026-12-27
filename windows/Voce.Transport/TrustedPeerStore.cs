// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Voce.Transport;

public sealed record TrustedPeerRecord(
    string PeerId,
    string Alias,
    string CertFingerprintHex,
    DateTimeOffset LastSeenUtc,
    string[] SupportedTransports,
    bool IsPreferred,
    string? ReconnectSecretHex = null);

/// <summary>
/// Archivio sicuro dei dispositivi abbinati su Windows (protetto con DPAPI CurrentUser).
/// Espone anche il calcolo canonico del codice di confronto numerico a 6 cifre (voce-pair-v1)
/// identico bit-per-bit all'implementazione Android.
/// </summary>
public sealed class TrustedPeerStore
{
    private readonly string _filePath;
    private readonly object _lock = new();
    private List<TrustedPeerRecord> _peers = [];

    public TrustedPeerStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Voce",
            "trusted_peers.dat");
        Load();
    }

    public static string ComputeVerificationCode6(string pcFpHex, string phoneFpHex, string nonceHex)
    {
        string input = $"voce-pair-v1|{pcFpHex.Trim().ToLowerInvariant()}|{phoneFpHex.Trim().ToLowerInvariant()}|{nonceHex.Trim().ToLowerInvariant()}";
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        uint val = BinaryPrimitives.ReadUInt32BigEndian(digest.AsSpan(0, 4)) % 1_000_000u;
        return val.ToString("D6");
    }

    public IReadOnlyList<TrustedPeerRecord> GetAll()
    {
        lock (_lock) return _peers.OrderByDescending(p => p.IsPreferred).ThenByDescending(p => p.LastSeenUtc).ToList();
    }

    public static string GenerateReconnectSecretHex() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    public TrustedPeerRecord? FindByTrustedAuth(string peerId, string phoneFpHex, string reconnectSecretHex)
    {
        if (string.IsNullOrWhiteSpace(peerId) || string.IsNullOrWhiteSpace(phoneFpHex) || string.IsNullOrWhiteSpace(reconnectSecretHex))
            return null;
        string normFp = phoneFpHex.Trim().ToLowerInvariant();
        byte[] suppliedBytes = Encoding.UTF8.GetBytes(reconnectSecretHex.Trim().ToLowerInvariant());
        lock (_lock)
        {
            foreach (var p in _peers)
            {
                if (!string.Equals(p.PeerId, peerId, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(p.CertFingerprintHex, normFp, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrWhiteSpace(p.ReconnectSecretHex)) continue;
                byte[] expectedBytes = Encoding.UTF8.GetBytes(p.ReconnectSecretHex.Trim().ToLowerInvariant());
                if (expectedBytes.Length == suppliedBytes.Length &&
                    CryptographicOperations.FixedTimeEquals(expectedBytes, suppliedBytes))
                {
                    return p;
                }
            }
            return null;
        }
    }

    public bool HasAutoReconnectHotspotPeers()
    {
        lock (_lock) return _peers.Any(p => !string.IsNullOrWhiteSpace(p.ReconnectSecretHex));
    }

    public TrustedPeerRecord? FindByFingerprint(string fpHex)
    {
        string norm = fpHex.Trim().ToLowerInvariant();
        lock (_lock) return _peers.FirstOrDefault(p => string.Equals(p.CertFingerprintHex, norm, StringComparison.OrdinalIgnoreCase));
    }

    public void Upsert(TrustedPeerRecord record)
    {
        lock (_lock)
        {
            _peers.RemoveAll(p => string.Equals(p.PeerId, record.PeerId, StringComparison.OrdinalIgnoreCase));
            _peers.Add(record with { CertFingerprintHex = record.CertFingerprintHex.Trim().ToLowerInvariant() });
            SaveLocked();
        }
    }

    public bool Remove(string peerId)
    {
        lock (_lock)
        {
            int removed = _peers.RemoveAll(p => string.Equals(p.PeerId, peerId, StringComparison.OrdinalIgnoreCase));
            if (removed > 0) SaveLocked();
            return removed > 0;
        }
    }

    public void SetPreferred(string peerId)
    {
        lock (_lock)
        {
            _peers = _peers.Select(p => p with { IsPreferred = string.Equals(p.PeerId, peerId, StringComparison.OrdinalIgnoreCase) }).ToList();
            SaveLocked();
        }
    }

    private void Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_filePath)) return;
                byte[] encrypted = File.ReadAllBytes(_filePath);
                byte[] jsonBytes = DpapiUnprotect(encrypted);
                var loaded = JsonSerializer.Deserialize<List<TrustedPeerRecord>>(jsonBytes);
                if (loaded is not null) _peers = loaded;
            }
            catch
            {
                _peers = [];
            }
        }
    }

    private void SaveLocked()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(_peers);
            byte[] encrypted = DpapiProtect(jsonBytes);
            string tmp = _filePath + ".tmp";
            File.WriteAllBytes(tmp, encrypted);
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch
        {
            // Non bloccare il thread di sessione se il filesystem utente è in sola lettura
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public nint pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        nint pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        nint ppszDataDescr,
        nint pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint LocalFree(nint hMem);

    private static byte[] DpapiProtect(byte[] plain)
    {
        nint inPtr = Marshal.AllocHGlobal(plain.Length);
        try
        {
            Marshal.Copy(plain, 0, inPtr, plain.Length);
            var inBlob = new DATA_BLOB { cbData = plain.Length, pbData = inPtr };
            if (!CryptProtectData(ref inBlob, "VoceTrustedPeers", 0, 0, 0, 0x01 /* CRYPTPROTECT_UI_FORBIDDEN */, out var outBlob))
                throw new CryptographicException($"CryptProtectData fallito (win32={Marshal.GetLastWin32Error()}).");
            try
            {
                byte[] res = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, res, 0, outBlob.cbData);
                return res;
            }
            finally
            {
                LocalFree(outBlob.pbData);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
        }
    }

    private static byte[] DpapiUnprotect(byte[] encrypted)
    {
        nint inPtr = Marshal.AllocHGlobal(encrypted.Length);
        try
        {
            Marshal.Copy(encrypted, 0, inPtr, encrypted.Length);
            var inBlob = new DATA_BLOB { cbData = encrypted.Length, pbData = inPtr };
            if (!CryptUnprotectData(ref inBlob, 0, 0, 0, 0, 0x01 /* CRYPTPROTECT_UI_FORBIDDEN */, out var outBlob))
                throw new CryptographicException($"CryptUnprotectData fallito (win32={Marshal.GetLastWin32Error()}).");
            try
            {
                byte[] res = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, res, 0, outBlob.cbData);
                return res;
            }
            finally
            {
                LocalFree(outBlob.pbData);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
        }
    }
}
