// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;

namespace Voce.Transport;

/// <summary>
/// Cifratura e decifratura SRTP `AEAD_AES_128_GCM` (RFC 7714) accelerata hardware
/// tramite `System.Security.Cryptography.AesGcm` (AES-NI / PCLMULQDQ), simmetrica
/// all'implementazione Kotlin in `:transport`. Finestra anti-replay configurabile
/// (default 128 bit; il canale video usa una finestra estesa per consentire il
/// recupero NACK dei pacchetti persi durante brevi micro-blackout Wi-Fi).
/// </summary>
public sealed class SrtpAesGcmCipher
{
    public const int KeyLen = 16;
    public const int SaltLen = 12;
    public const int TagLen = 16;
    public const int TagBits = 128;
    public const int DefaultReplayWindowBits = 128;

    private readonly byte[] _sessionKey;
    private readonly byte[] _sessionSalt;
    private AesGcm? _aesGcm;
    private readonly object _replayLock = new();
    private readonly int _replayWindowBits;
    private readonly ulong[] _replayBitmap;

    private bool _rxInitialized;
    private ulong _highestIndex;

    public SrtpAesGcmCipher(byte[] sessionKey, byte[] sessionSalt, int replayWindowBits = DefaultReplayWindowBits)
    {
        if (sessionKey.Length != KeyLen) throw new ArgumentException("sessionKey deve essere 16 byte.");
        if (sessionSalt.Length != SaltLen) throw new ArgumentException("sessionSalt deve essere 12 byte.");
        if (replayWindowBits < 64 || replayWindowBits > 4096)
            throw new ArgumentOutOfRangeException(nameof(replayWindowBits), "La finestra anti-replay deve essere tra 64 e 4096 bit.");
        _replayWindowBits = replayWindowBits;
        _replayBitmap = new ulong[(replayWindowBits + 63) / 64];
        _sessionKey = (byte[])sessionKey.Clone();
        _sessionSalt = (byte[])sessionSalt.Clone();
        _aesGcm = new AesGcm(_sessionKey, TagLen);
    }

    public int ReplayWindowBits => _replayWindowBits;

    public byte[] ComputeIv(uint ssrc, uint roc, ushort seq)
    {
        byte[] iv = new byte[SaltLen];
        ComputeIvInto(ssrc, roc, seq, iv);
        return iv;
    }

    private void ComputeIvInto(uint ssrc, uint roc, ushort seq, Span<byte> iv)
    {
        iv[0] = 0;
        iv[1] = 0;
        iv[2] = (byte)(ssrc >> 24);
        iv[3] = (byte)(ssrc >> 16);
        iv[4] = (byte)(ssrc >> 8);
        iv[5] = (byte)(ssrc & 0xFF);
        iv[6] = (byte)(roc >> 24);
        iv[7] = (byte)(roc >> 16);
        iv[8] = (byte)(roc >> 8);
        iv[9] = (byte)(roc & 0xFF);
        iv[10] = (byte)(seq >> 8);
        iv[11] = (byte)(seq & 0xFF);
        for (int i = 0; i < SaltLen; i++) iv[i] ^= _sessionSalt[i];
    }

    public byte[] Protect(ReadOnlySpan<byte> rtpHeader12, ReadOnlySpan<byte> plaintext, uint roc)
    {
        if (!RtpPacket.TryParseHeader(rtpHeader12, out var hdr))
            throw new ArgumentException("Header RTP non valido.");

        var gcm = Volatile.Read(ref _aesGcm) ?? throw new ObjectDisposedException(nameof(SrtpAesGcmCipher));
        Span<byte> iv = stackalloc byte[SaltLen];
        ComputeIvInto(hdr.Ssrc, roc, hdr.SequenceNumber, iv);

        byte[] output = new byte[rtpHeader12.Length + plaintext.Length + TagLen];
        rtpHeader12.CopyTo(output.AsSpan(0, rtpHeader12.Length));
        var ctSpan = output.AsSpan(rtpHeader12.Length, plaintext.Length);
        var tagSpan = output.AsSpan(rtpHeader12.Length + plaintext.Length, TagLen);
        gcm.Encrypt(iv, plaintext, ctSpan, tagSpan, rtpHeader12);
        return output;
    }

    public bool TryUnprotect(ReadOnlySpan<byte> srtpPacket, out RtpHeader header, out byte[] plaintext, uint? forcedRoc = null)
    {
        header = default;
        plaintext = [];
        var gcm = Volatile.Read(ref _aesGcm);
        if (gcm is null || srtpPacket.Length < RtpPacket.HeaderSize + TagLen) return false;

        if (!RtpPacket.TryParseHeader(srtpPacket, out header)) return false;
        int hdrLen = header.HeaderLength;
        if (srtpPacket.Length < hdrLen + TagLen) return false;

        ReadOnlySpan<byte> hdrBytes = srtpPacket[..hdrLen];
        int plainLen = srtpPacket.Length - hdrLen - TagLen;
        ReadOnlySpan<byte> ciphertext = srtpPacket.Slice(hdrLen, plainLen);
        ReadOnlySpan<byte> tag = srtpPacket.Slice(hdrLen + plainLen, TagLen);

        uint candidateRoc;
        ulong index;
        lock (_replayLock)
        {
            candidateRoc = forcedRoc ?? EstimateRoc(header.SequenceNumber);
            index = ((ulong)candidateRoc << 16) | header.SequenceNumber;
            if (forcedRoc is null && IsReplay(index)) return false;
        }

        Span<byte> iv = stackalloc byte[SaltLen];
        ComputeIvInto(header.Ssrc, candidateRoc, header.SequenceNumber, iv);

        byte[] plain = new byte[plainLen];
        try
        {
            gcm.Decrypt(iv, ciphertext, tag, plain, hdrBytes);
            if (forcedRoc is null)
            {
                lock (_replayLock) AcceptReplay(index);
            }
            plaintext = plain;
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    public void ClearKeys()
    {
        var gcm = Interlocked.Exchange(ref _aesGcm, null);
        gcm?.Dispose();
        CryptographicOperations.ZeroMemory(_sessionKey);
        CryptographicOperations.ZeroMemory(_sessionSalt);
    }

    private uint EstimateRoc(ushort seq)
    {
        if (!_rxInitialized) return 0;
        uint lastRoc = (uint)(_highestIndex >> 16);
        ushort lastSeq = (ushort)(_highestIndex & 0xFFFF);
        if (seq < lastSeq && (lastSeq - seq) > 32768) return lastRoc + 1;
        if (seq > lastSeq && (seq - lastSeq) > 32768 && lastRoc > 0) return lastRoc - 1;
        return lastRoc;
    }

    private bool IsReplay(ulong index)
    {
        if (!_rxInitialized) return false;
        if (index > _highestIndex) return false;
        ulong diff = _highestIndex - index;
        if (diff >= (ulong)_replayWindowBits) return true;
        int bit = (int)diff;
        return ((_replayBitmap[bit >> 6] >> (bit & 63)) & 1UL) != 0;
    }

    private void AcceptReplay(ulong index)
    {
        if (!_rxInitialized)
        {
            _rxInitialized = true;
            _highestIndex = index;
            Array.Clear(_replayBitmap);
            _replayBitmap[0] = 1UL;
            return;
        }
        if (index > _highestIndex)
        {
            ulong diff = index - _highestIndex;
            if (diff >= (ulong)_replayWindowBits)
            {
                Array.Clear(_replayBitmap);
                _replayBitmap[0] = 1UL;
            }
            else
            {
                int wordShift = (int)(diff >> 6);
                int bitShift = (int)(diff & 63);
                for (int i = _replayBitmap.Length - 1; i >= 0; i--)
                {
                    ulong value = 0;
                    int src = i - wordShift;
                    if (src >= 0)
                    {
                        value = _replayBitmap[src] << bitShift;
                        if (bitShift != 0 && src - 1 >= 0)
                            value |= _replayBitmap[src - 1] >> (64 - bitShift);
                    }
                    _replayBitmap[i] = value;
                }
                _replayBitmap[0] |= 1UL;
                int tailBits = _replayWindowBits & 63;
                if (tailBits != 0)
                    _replayBitmap[^1] &= (1UL << tailBits) - 1UL;
            }
            _highestIndex = index;
        }
        else
        {
            int back = (int)(_highestIndex - index);
            if (back is >= 0 && back < _replayWindowBits)
                _replayBitmap[back >> 6] |= 1UL << (back & 63);
        }
    }

    public static (byte[] SessionKey, byte[] SessionSalt) DeriveSessionKeys(byte[] masterKey, byte[] masterSalt)
    {
        byte[] kE = KdfAes128(masterKey, masterSalt, 0x00, KeyLen);
        byte[] kS = KdfAes128(masterKey, masterSalt, 0x02, SaltLen);
        return (kE, kS);
    }

    private static byte[] KdfAes128(byte[] masterKey, byte[] masterSalt, byte label, int outLen)
    {
        byte[] x = new byte[16];
        Array.Copy(masterSalt, 0, x, 0, Math.Min(masterSalt.Length, 14));
        x[7] ^= label;

        var aes = new AesEngine();
        aes.Init(true, new KeyParameter(masterKey));
        byte[] output = new byte[outLen];
        byte[] block = new byte[16];
        int produced = 0;
        int counter = 0;
        while (produced < outLen)
        {
            x[14] = (byte)(counter >> 8);
            x[15] = (byte)(counter & 0xFF);
            aes.ProcessBlock(x, 0, block, 0);
            int copy = Math.Min(16, outLen - produced);
            Array.Copy(block, 0, output, produced, copy);
            produced += copy;
            counter++;
        }
        return output;
    }
}
