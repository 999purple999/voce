// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Voce.Transport;

/// <summary>
/// Identità durevole del PC (64 hex SHA-256) salvata con Windows DPAPI in %LOCALAPPDATA%\Voce\pc_identity.bin.
/// Separata dai certificati TLS/DTLS effimeri di sessione: resta stabile tra riavvii dell'app.
/// </summary>
public sealed class PcDurableIdentity
{
    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public nint pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string? szDataDescr, nint pOptionalEntropy, nint pvReserved, nint pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, nint ppszDataDescr, nint pOptionalEntropy, nint pvReserved, nint pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint hMem);

    public string IdentityHex { get; }
    public string StoragePath { get; }

    public PcDurableIdentity(string? customPath = null)
    {
        StoragePath = customPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Voce",
            "pc_identity.bin");
        IdentityHex = LoadOrCreate();
    }

    private string LoadOrCreate()
    {
        try
        {
            if (File.Exists(StoragePath))
            {
                byte[] enc = File.ReadAllBytes(StoragePath);
                byte[]? plain = Unprotect(enc);
                if (plain != null)
                {
                    string hex = Encoding.UTF8.GetString(plain).Trim().ToLowerInvariant();
                    if (hex.Length == 64 && hex.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                        return hex;
                }
            }
        }
        catch { }

        byte[] seed = RandomNumberGenerator.GetBytes(32);
        string created = Convert.ToHexString(SHA256.HashData(seed)).ToLowerInvariant();
        try
        {
            string? dir = Path.GetDirectoryName(StoragePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            byte[] enc = Protect(Encoding.UTF8.GetBytes(created));
            File.WriteAllBytes(StoragePath, enc);
        }
        catch { }
        return created;
    }

    internal static byte[] Protect(byte[] plain)
    {
        GCHandle hIn = GCHandle.Alloc(plain, GCHandleType.Pinned);
        try
        {
            var blobIn = new DATA_BLOB { cbData = plain.Length, pbData = hIn.AddrOfPinnedObject() };
            if (!CryptProtectData(ref blobIn, "VocePcIdentity", 0, 0, 0, CRYPTPROTECT_UI_FORBIDDEN, out var blobOut))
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

    internal static byte[]? Unprotect(byte[] enc)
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
