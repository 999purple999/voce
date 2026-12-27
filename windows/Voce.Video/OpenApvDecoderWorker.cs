// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Voce.Video;

public sealed record DecodedApvFrame(
    ulong FrameId,
    long CaptureNs,
    int Width,
    int Height,
    int BitDepth,
    int ChromaFormatIdc,
    int ColorSpace,
    byte[][] Planes,
    int[] PlaneWidths,
    int[] PlaneHeights,
    int[] Strides,
    bool ColorDescriptionPresent,
    byte ColorPrimaries,
    byte TransferCharacteristics,
    byte MatrixCoefficients,
    bool FullRange,
    double DecodeMs);

public sealed record DecodeTimingStats(int Count, double P50Ms, double P95Ms, double P99Ms);

/// <summary>
/// Decoder OpenAPV con separazione rigorosa tra dimensioni visibili (W, H) e dimensioni allocate
/// allineate ai macroblocchi 16×16 richiesti da oapv.c (Aw, Ah, E, S, Bsize).
/// Restituisce esclusivamente le righe visibili ritagliate, senza padding di macroblocco.
/// </summary>
public sealed unsafe class OpenApvDecoderWorker : IDisposable
{
    private const int OapvMbAlign = 16;
    private const int MaxDimension = 8192;

    private nint _decoderHandle;
    private readonly List<double> _decodeTimesMs = new(512);
    private readonly object _lock = new();
    private bool _disposed;

    // Buffer nativi allineati 16x16 riutilizzabili per l'uscita (Y, Cb, Cr)
    private int _allocW;
    private int _allocH;
    private int _allocCs;
    private readonly nint[] _planePtrs = new nint[OpenApvNative.OAPV_MAX_CC];
    private readonly int[] _planeBytes = new int[OpenApvNative.OAPV_MAX_CC];
    private readonly int[] _planeStrides = new int[OpenApvNative.OAPV_MAX_CC];
    private readonly int[] _visPlaneWidths = new int[OpenApvNative.OAPV_MAX_CC];
    private readonly int[] _visPlaneHeights = new int[OpenApvNative.OAPV_MAX_CC];
    private readonly int[] _allocPlaneWidths = new int[OpenApvNative.OAPV_MAX_CC];
    private readonly int[] _allocPlaneHeights = new int[OpenApvNative.OAPV_MAX_CC];
    private readonly int[] _visPlaneStrides = new int[OpenApvNative.OAPV_MAX_CC];
    private readonly int[] _visPlaneBytes = new int[OpenApvNative.OAPV_MAX_CC];
    private int _allocNp;

    public OpenApvDecoderWorker(int threads = OpenApvNative.OAPV_CDESC_THREADS_AUTO)
    {
        var cdesc = new OpenApvNative.OapvdCdesc
        {
            Threads = threads,
            OpsMem = 0
        };
        _decoderHandle = OpenApvNative.oapvd_create(ref cdesc, out int err);
        if (_decoderHandle == 0 || !OpenApvNative.Succeeded(err))
        {
            throw new InvalidOperationException($"Impossibile creare il decoder OpenAPV (codice {err}).");
        }
    }

    public DecodedApvFrame DecodeAccessUnit(ReadOnlySpan<byte> auBytes, ulong frameId, long captureNs)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // Se l'AU include il prefisso di 4 byte di dimensione prima di 'aPv1', rimuoviamolo
            if (!ApvHeaderParser.HasApvSignature(auBytes) && auBytes.Length >= 8 && ApvHeaderParser.HasApvSignature(auBytes[4..]))
            {
                auBytes = auBytes[4..];
            }

            if (!ApvHeaderParser.TryInspectAccessUnit(auBytes, out var info, out int infoErr) || info is null)
            {
                throw new InvalidDataException($"Intestazione APV non valida (codice {infoErr}).");
            }

            EnsureBuffers(info.Width, info.Height, info.ColorSpace);

            var imgb = new OpenApvNative.OapvImgb
            {
                Cs = _allocCs,
                Np = _allocNp,
                Refcnt = 1
            };
            for (int c = 0; c < _allocNp; c++)
            {
                imgb.W[c] = _visPlaneWidths[c];
                imgb.H[c] = _visPlaneHeights[c];
                imgb.Aw[c] = _allocPlaneWidths[c];
                imgb.Ah[c] = _allocPlaneHeights[c];
                imgb.S[c] = _planeStrides[c];
                imgb.E[c] = _allocPlaneHeights[c];
                imgb.A[c] = (ulong)_planePtrs[c];
                imgb.Baddr[c] = (ulong)_planePtrs[c];
                imgb.Bsize[c] = _planeBytes[c];
            }

            var ofrms = new OpenApvNative.OapvFrms
            {
                NumFrms = 1
            };
            ofrms.Frm0 = new OpenApvNative.OapvFrm
            {
                Imgb = &imgb,
                PbuType = OpenApvNative.OAPV_PBU_TYPE_PRIMARY_FRAME,
                GroupId = 0
            };

            long t0 = Stopwatch.GetTimestamp();
            int ret;
            fixed (byte* bsPtr = auBytes)
            {
                var bitb = new OpenApvNative.OapvBitb
                {
                    Addr = bsPtr,
                    Bsize = auBytes.Length,
                    Ssize = auBytes.Length,
                    Err = 0
                };
                ret = OpenApvNative.oapvd_decode(_decoderHandle, ref bitb, ref ofrms, 0, out _);
            }
            double decodeMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;

            if (!OpenApvNative.Succeeded(ret))
            {
                throw new InvalidDataException($"Decodifica OpenAPV fallita (codice {ret}).");
            }

            if (_decodeTimesMs.Count >= 4096)
            {
                _decodeTimesMs.RemoveAt(0);
            }
            _decodeTimesMs.Add(decodeMs);

            // Copia SOLO le righe visibili attive (ritagliando eventuale padding 16x16)
            var planes = new byte[_allocNp][];
            var pw = new int[_allocNp];
            var ph = new int[_allocNp];
            var ps = new int[_allocNp];
            for (int c = 0; c < _allocNp; c++)
            {
                int visStride = _visPlaneStrides[c];
                int allocStride = _planeStrides[c];
                int visH = _visPlaneHeights[c];
                int visBytes = _visPlaneBytes[c];
                var dst = new byte[visBytes];

                if (visStride == allocStride)
                {
                    Marshal.Copy(_planePtrs[c], dst, 0, visBytes);
                }
                else
                {
                    nint srcBase = _planePtrs[c];
                    for (int y = 0; y < visH; y++)
                    {
                        Marshal.Copy(nint.Add(srcBase, y * allocStride), dst, y * visStride, visStride);
                    }
                }

                planes[c] = dst;
                pw[c] = _visPlaneWidths[c];
                ph[c] = visH;
                ps[c] = visStride;
            }

            return new DecodedApvFrame(
                FrameId: frameId,
                CaptureNs: captureNs,
                Width: info.Width,
                Height: info.Height,
                BitDepth: info.BitDepth,
                ChromaFormatIdc: info.ChromaFormatIdc,
                ColorSpace: info.ColorSpace,
                Planes: planes,
                PlaneWidths: pw,
                PlaneHeights: ph,
                Strides: ps,
                ColorDescriptionPresent: info.ColorDescriptionPresent,
                ColorPrimaries: info.ColorPrimaries,
                TransferCharacteristics: info.TransferCharacteristics,
                MatrixCoefficients: info.MatrixCoefficients,
                FullRange: info.FullRange,
                DecodeMs: decodeMs);
        }
    }

    public DecodeTimingStats GetTimingStats()
    {
        lock (_lock)
        {
            if (_decodeTimesMs.Count == 0) return new DecodeTimingStats(0, 0, 0, 0);
            var sorted = _decodeTimesMs.OrderBy(x => x).ToArray();
            double Pct(double p) => sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1)];
            return new DecodeTimingStats(sorted.Length, Pct(0.50), Pct(0.95), Pct(0.99));
        }
    }

    private void EnsureBuffers(int width, int height, int cs)
    {
        if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"Dimensioni APV fuori intervallo supportato: {width}×{height}.");
        }

        if (_allocW == width && _allocH == height && _allocCs == cs && _planePtrs[0] != 0)
        {
            return;
        }

        FreeBuffers();
        int fmt = OpenApvNative.CsGetFormat(cs);
        int byteDepth = OpenApvNative.CsGetByteDepth(cs);
        if (byteDepth is < 1 or > 2)
        {
            throw new NotSupportedException($"Profondità byte OpenAPV non supportata: {byteDepth} (cs=0x{cs:X}).");
        }

        int alignedW = checked((width + OapvMbAlign - 1) & ~(OapvMbAlign - 1));
        int alignedH = checked((height + OapvMbAlign - 1) & ~(OapvMbAlign - 1));

        switch (fmt)
        {
            case OpenApvNative.OAPV_CF_YCBCR422:
                _allocNp = 3;
                _visPlaneWidths[0] = width; _visPlaneHeights[0] = height;
                _allocPlaneWidths[0] = alignedW; _allocPlaneHeights[0] = alignedH;
                _visPlaneWidths[1] = (width + 1) / 2; _visPlaneHeights[1] = height;
                _allocPlaneWidths[1] = alignedW / 2; _allocPlaneHeights[1] = alignedH;
                _visPlaneWidths[2] = (width + 1) / 2; _visPlaneHeights[2] = height;
                _allocPlaneWidths[2] = alignedW / 2; _allocPlaneHeights[2] = alignedH;
                break;
            case OpenApvNative.OAPV_CF_PLANAR2:
                _allocNp = 2;
                _visPlaneWidths[0] = width; _visPlaneHeights[0] = height;
                _allocPlaneWidths[0] = alignedW; _allocPlaneHeights[0] = alignedH;
                _visPlaneWidths[1] = width; _visPlaneHeights[1] = height;
                _allocPlaneWidths[1] = alignedW; _allocPlaneHeights[1] = alignedH;
                break;
            case OpenApvNative.OAPV_CF_YCBCR420:
                _allocNp = 3;
                _visPlaneWidths[0] = width; _visPlaneHeights[0] = height;
                _allocPlaneWidths[0] = alignedW; _allocPlaneHeights[0] = alignedH;
                _visPlaneWidths[1] = (width + 1) / 2; _visPlaneHeights[1] = (height + 1) / 2;
                _allocPlaneWidths[1] = alignedW / 2; _allocPlaneHeights[1] = alignedH / 2;
                _visPlaneWidths[2] = (width + 1) / 2; _visPlaneHeights[2] = (height + 1) / 2;
                _allocPlaneWidths[2] = alignedW / 2; _allocPlaneHeights[2] = alignedH / 2;
                break;
            case OpenApvNative.OAPV_CF_YCBCR444:
                _allocNp = 3;
                for (int c = 0; c < 3; c++)
                {
                    _visPlaneWidths[c] = width; _visPlaneHeights[c] = height;
                    _allocPlaneWidths[c] = alignedW; _allocPlaneHeights[c] = alignedH;
                }
                break;
            case OpenApvNative.OAPV_CF_YCBCR400:
                _allocNp = 1;
                _visPlaneWidths[0] = width; _visPlaneHeights[0] = height;
                _allocPlaneWidths[0] = alignedW; _allocPlaneHeights[0] = alignedH;
                break;
            default:
                throw new NotSupportedException($"Formato colore OpenAPV non supportato: 0x{cs:X}.");
        }

        for (int c = 0; c < _allocNp; c++)
        {
            _visPlaneStrides[c] = checked(_visPlaneWidths[c] * byteDepth);
            _visPlaneBytes[c] = checked(_visPlaneStrides[c] * _visPlaneHeights[c]);
            _planeStrides[c] = checked(_allocPlaneWidths[c] * byteDepth);
            _planeBytes[c] = checked(_planeStrides[c] * _allocPlaneHeights[c]);
            _planePtrs[c] = Marshal.AllocHGlobal(_planeBytes[c]);
        }

        _allocW = width;
        _allocH = height;
        _allocCs = cs;
    }

    private void FreeBuffers()
    {
        for (int c = 0; c < OpenApvNative.OAPV_MAX_CC; c++)
        {
            if (_planePtrs[c] != 0)
            {
                Marshal.FreeHGlobal(_planePtrs[c]);
                _planePtrs[c] = 0;
            }
            _planeBytes[c] = 0;
            _visPlaneBytes[c] = 0;
        }
        _allocNp = 0;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            FreeBuffers();
            if (_decoderHandle != 0)
            {
                OpenApvNative.oapvd_delete(_decoderHandle);
                _decoderHandle = 0;
            }
        }
    }
}
