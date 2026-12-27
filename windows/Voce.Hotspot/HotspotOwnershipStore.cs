// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Voce.Hotspot;

public sealed record HotspotOwnershipRecord(
    string Ssid,
    string Passphrase,
    string SecurityLabel,
    string RequestedBandLabel,
    string VirtualAdapterName,
    string LocalIpv4,
    string SubnetCidr,
    int OwnerPid,
    string State,
    DateTimeOffset UpdatedUtc);

public sealed record OwnershipStoreResult(bool Success, string? ErrorMessage);

/// <summary>
/// Persiste in modo cifrato (Windows DPAPI via crypt32.dll, zero dipendenze NuGet)
/// la proprietà dell'hotspot creato da VOCE per la riconciliazione sicura dopo crash.
/// Espone esplicitamente eventuali errori di persistenza DPAPI/I/O.
/// </summary>
public sealed class HotspotOwnershipStore
{
    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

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
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        nint ppszDataDescr,
        nint pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint hMem);

    private readonly string _filePath;

    public HotspotOwnershipStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Voce",
                "hotspot-owner.bin")
            : filePath;
    }

    public string FilePath => _filePath;
    public string? LastError { get; private set; }

    public OwnershipStoreResult Save(HotspotOwnershipRecord record)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(record);
            byte[] cipher;
            try
            {
                cipher = DpapiProtect(plain);
            }
            finally
            {
                Array.Clear(plain, 0, plain.Length);
            }

            string tmp = _filePath + ".tmp";
            File.WriteAllBytes(tmp, cipher);
            File.Move(tmp, _filePath, overwrite: true);
            LastError = null;
            return new OwnershipStoreResult(true, null);
        }
        catch (Exception ex)
        {
            string msg = $"Errore persistenza proprietà hotspot ({ex.GetType().Name}): {ex.Message}";
            LastError = msg;
            return new OwnershipStoreResult(false, msg);
        }
    }

    public HotspotOwnershipRecord? Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return null;
            byte[] cipher = File.ReadAllBytes(_filePath);
            byte[]? plain = DpapiUnprotect(cipher);
            if (plain is null)
            {
                LastError = "Impossibile decifrare il file di proprietà hotspot (DPAPI).";
                return null;
            }
            try
            {
                LastError = null;
                return JsonSerializer.Deserialize<HotspotOwnershipRecord>(plain);
            }
            finally
            {
                Array.Clear(plain, 0, plain.Length);
            }
        }
        catch (Exception ex)
        {
            LastError = $"Errore lettura proprietà hotspot ({ex.GetType().Name}): {ex.Message}";
            return null;
        }
    }

    public OwnershipStoreResult Clear()
    {
        try
        {
            if (File.Exists(_filePath)) File.Delete(_filePath);
            LastError = null;
            return new OwnershipStoreResult(true, null);
        }
        catch (Exception ex)
        {
            string msg = $"Errore rimozione proprietà hotspot ({ex.GetType().Name}): {ex.Message}";
            LastError = msg;
            return new OwnershipStoreResult(false, msg);
        }
    }

    /// <summary>
    /// Riconosce l'hotspot attivo di Windows come appartenente a VOCE solo se
    /// l'SSID attivo corrisponde esattamente all'SSID salvato.
    /// </summary>
    public static bool MatchesActiveAp(HotspotOwnershipRecord? record, string? activeWindowsSsid) =>
        record is not null &&
        !string.IsNullOrWhiteSpace(record.Ssid) &&
        !string.IsNullOrWhiteSpace(activeWindowsSsid) &&
        string.Equals(record.Ssid, activeWindowsSsid, StringComparison.Ordinal);

    internal static byte[] DpapiProtect(byte[] plain)
    {
        GCHandle hIn = GCHandle.Alloc(plain, GCHandleType.Pinned);
        try
        {
            var blobIn = new DATA_BLOB { cbData = plain.Length, pbData = hIn.AddrOfPinnedObject() };
            if (!CryptProtectData(ref blobIn, "VoceHotspotOwner", 0, 0, 0, CRYPTPROTECT_UI_FORBIDDEN, out var blobOut))
                throw new CryptographicException(Marshal.GetLastWin32Error());
            try
            {
                byte[] res = new byte[blobOut.cbData];
                Marshal.Copy(blobOut.pbData, res, 0, blobOut.cbData);
                return res;
            }
            finally { LocalFree(blobOut.pbData); }
        }
        finally { hIn.Free(); }
    }

    internal static byte[]? DpapiUnprotect(byte[] enc)
    {
        GCHandle hIn = GCHandle.Alloc(enc, GCHandleType.Pinned);
        try
        {
            var blobIn = new DATA_BLOB { cbData = enc.Length, pbData = hIn.AddrOfPinnedObject() };
            if (!CryptUnprotectData(ref blobIn, 0, 0, 0, 0, CRYPTPROTECT_UI_FORBIDDEN, out var blobOut))
                return null;
            try
            {
                byte[] res = new byte[blobOut.cbData];
                Marshal.Copy(blobOut.pbData, res, 0, blobOut.cbData);
                return res;
            }
            finally { LocalFree(blobOut.pbData); }
        }
        finally { hIn.Free(); }
    }
}

public sealed record HotspotProfileRecord(
    string Ssid,
    string Passphrase,
    DateTimeOffset CreatedUtc);

/// <summary>
/// Mantiene un profilo hotspot stabile per questo PC (SSID e passphrase ad alta entropia cifrati DPAPI)
/// così i telefoni già abbinati possono ritrovarlo e riconnettersi automaticamente senza QR.
/// </summary>
public sealed class HotspotProfileStore
{
    private readonly string _filePath;
    private readonly object _lock = new();

    public HotspotProfileStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Voce",
                "hotspot-profile.bin")
            : filePath;
    }

    public string FilePath => _filePath;

    public HotspotProfileRecord GetOrCreate(Func<string> ssidFactory, Func<string> passphraseFactory)
    {
        lock (_lock)
        {
            var existing = LoadLocked();
            if (existing is not null &&
                !string.IsNullOrWhiteSpace(existing.Ssid) &&
                !string.IsNullOrWhiteSpace(existing.Passphrase) &&
                existing.Passphrase.Length >= 8)
            {
                return existing;
            }
            var created = new HotspotProfileRecord(ssidFactory(), passphraseFactory(), DateTimeOffset.UtcNow);
            SaveLocked(created);
            return created;
        }
    }

    public HotspotProfileRecord Rotate(Func<string> ssidFactory, Func<string> passphraseFactory)
    {
        lock (_lock)
        {
            var rotated = new HotspotProfileRecord(ssidFactory(), passphraseFactory(), DateTimeOffset.UtcNow);
            SaveLocked(rotated);
            return rotated;
        }
    }

    private HotspotProfileRecord? LoadLocked()
    {
        try
        {
            if (!File.Exists(_filePath)) return null;
            byte[] cipher = File.ReadAllBytes(_filePath);
            byte[]? plain = HotspotOwnershipStore.DpapiUnprotect(cipher);
            if (plain is null) return null;
            try { return JsonSerializer.Deserialize<HotspotProfileRecord>(plain); }
            finally { Array.Clear(plain, 0, plain.Length); }
        }
        catch
        {
            return null;
        }
    }

    private void SaveLocked(HotspotProfileRecord record)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(record);
            byte[] cipher;
            try { cipher = HotspotOwnershipStore.DpapiProtect(plain); }
            finally { Array.Clear(plain, 0, plain.Length); }
            string tmp = _filePath + ".tmp";
            File.WriteAllBytes(tmp, cipher);
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch
        {
            // Se DPAPI/filesystem non è scrivibile si continua col profilo in memoria.
        }
    }
}
