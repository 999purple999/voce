// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Buffers.Binary;

namespace Voce.Video;

public sealed record ApvAccessUnitInfo(
    int Width,
    int Height,
    int ProfileIdc,
    int LevelIdc,
    int BandIdc,
    int ChromaFormatIdc,
    int BitDepth,
    int ColorSpace,
    bool ColorDescriptionPresent,
    byte ColorPrimaries,
    byte TransferCharacteristics,
    byte MatrixCoefficients,
    bool FullRange);

/// <summary>
/// Parser RFC 9924 per Raw Bitstream Access Units APV ('aPv1' signature + PBU framing).
/// </summary>
public static unsafe class ApvHeaderParser
{
    public const uint ApvSignature = 0x61507631; // 'aPv1' big-endian

    /// <summary>
    /// Divide un file raw bitstream APV (ogni AU preceduta da au_size u32 big-endian) nelle singole AU.
    /// </summary>
    public static List<byte[]> SplitRawBitstreamAus(ReadOnlySpan<byte> rawBytes)
    {
        var aus = new List<byte[]>();
        int pos = 0;
        while (pos + 4 <= rawBytes.Length)
        {
            uint auSize = BinaryPrimitives.ReadUInt32BigEndian(rawBytes.Slice(pos, 4));
            pos += 4;
            if (auSize == 0 || auSize > (uint)(rawBytes.Length - pos))
            {
                break;
            }
            aus.Add(rawBytes.Slice(pos, (int)auSize).ToArray());
            pos += (int)auSize;
        }
        return aus;
    }

    public static bool HasApvSignature(ReadOnlySpan<byte> au)
    {
        return au.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(au[..4]) == ApvSignature;
    }

    /// <summary>
    /// Interroga oapvd_info senza decodificare il frame per verificare profilo, bit depth, campionamento e metadati colore.
    /// </summary>
    public static bool TryInspectAccessUnit(ReadOnlySpan<byte> au, out ApvAccessUnitInfo? info, out int errorCode)
    {
        info = null;
        if (au.Length < 8)
        {
            errorCode = -202;
            return false;
        }

        // Se l'AU include il prefisso au_size (4 byte) prima di 'aPv1', saltiamolo.
        if (!HasApvSignature(au) && au.Length >= 8 && HasApvSignature(au[4..]))
        {
            uint declared = BinaryPrimitives.ReadUInt32BigEndian(au[..4]);
            if (declared <= (uint)(au.Length - 4))
            {
                au = au.Slice(4, (int)declared);
            }
        }

        fixed (byte* ptr = au)
        {
            errorCode = OpenApvNative.oapvd_info(ptr, au.Length, out var aui);
            if (!OpenApvNative.Succeeded(errorCode) || aui.NumFrms <= 0)
            {
                return false;
            }

            ref readonly var f = ref aui.FrmInfo[0];
            info = new ApvAccessUnitInfo(
                Width: f.W,
                Height: f.H,
                ProfileIdc: f.ProfileIdc,
                LevelIdc: f.LevelIdc,
                BandIdc: f.BandIdc,
                ChromaFormatIdc: f.ChromaFormatIdc,
                BitDepth: f.BitDepth,
                ColorSpace: f.Cs,
                ColorDescriptionPresent: f.ColorDescriptionPresentFlag != 0,
                ColorPrimaries: f.ColorPrimaries,
                TransferCharacteristics: f.TransferCharacteristics,
                MatrixCoefficients: f.MatrixCoefficients,
                FullRange: f.FullRangeFlag != 0);
            return true;
        }
    }
}
