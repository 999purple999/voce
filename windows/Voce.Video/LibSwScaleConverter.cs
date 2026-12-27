// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Runtime.InteropServices;

namespace Voce.Video;

public enum VideoColorMatrix
{
    Bt709Limited,
    Bt601Limited,
    Bt2020HlgLimited
}

public sealed record VideoColorMetadata(
    VideoColorMatrix Matrix,
    bool IsFullRange,
    bool IsHlg,
    int BitDepth,
    bool DownshiftedFrom10Bit)
{
    public static readonly VideoColorMetadata DefaultBt709 = new(VideoColorMatrix.Bt709Limited, false, false, 8, false);

    public string LabelIt => Matrix switch
    {
        VideoColorMatrix.Bt2020HlgLimited when IsHlg =>
            $"HLG BT.2020 -> SDR BT.709 {(DownshiftedFrom10Bit ? "(10b->8b)" : "")}".Trim(),
        VideoColorMatrix.Bt2020HlgLimited =>
            $"BT.2020 {(IsFullRange ? "Full" : "Lim")} {(DownshiftedFrom10Bit ? "(10b->8b)" : "")}".Trim(),
        VideoColorMatrix.Bt601Limited =>
            $"BT.601 {(IsFullRange ? "Full" : "Lim")} {(DownshiftedFrom10Bit ? "(10b->8b)" : "")}".Trim(),
        _ => $"BT.709 {(IsFullRange ? "Full" : "Lim")} {(DownshiftedFrom10Bit ? "(10b->8b)" : "")}".Trim()
    };
}

/// <summary>
/// Wrapper opzionale per FFmpeg libswscale (swscale-9.dll + avutil-60.dll, es. installazione OBS Studio)
/// con impostazione esplicita della matrice colore tramite sws_getCoefficients + sws_setColorspaceDetails.
/// </summary>
public sealed unsafe class LibSwScaleConverter : IDisposable
{
    private const int AV_PIX_FMT_NV12 = 23;
    private const int AV_PIX_FMT_BGRA = 28;
    private const int SWS_BILINEAR = 2;

    // Costanti SWS_CS_* di FFmpeg libswscale/swscale.h
    private const int SWS_CS_ITU709 = 1;
    private const int SWS_CS_ITU601 = 5;
    private const int SWS_CS_BT2020 = 9;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint SwsGetContextDelegate(
        int srcW, int srcH, int srcFormat,
        int dstW, int dstH, int dstFormat,
        int flags, nint srcFilter, nint dstFilter, nint param);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SwsScaleDelegate(
        nint c, nint* srcSlice, int* srcStride,
        int srcSliceY, int srcSliceH,
        nint* dst, int* dstStride);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SwsFreeContextDelegate(nint swsContext);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int* SwsGetCoefficientsDelegate(int colorspace);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SwsSetColorspaceDetailsDelegate(
        nint c, int* invTable, int srcRange,
        int* table, int dstRange,
        int brightness, int contrast, int saturation);

    private nint _avutilHandle;
    private nint _swscaleHandle;
    private SwsGetContextDelegate? _swsGetContext;
    private SwsScaleDelegate? _swsScale;
    private SwsFreeContextDelegate? _swsFreeContext;
    private SwsGetCoefficientsDelegate? _swsGetCoefficients;
    private SwsSetColorspaceDetailsDelegate? _swsSetColorspaceDetails;
    private nint _ctx;
    private int _ctxW;
    private int _ctxH;
    private VideoColorMatrix _ctxMatrix = VideoColorMatrix.Bt709Limited;
    private bool _ctxFullRange;
    private bool _disposed;

    public bool IsAvailable { get; }
    public bool SupportsExplicitColorspace { get; }
    public string LoadedFrom { get; } = "non disponibile";

    public LibSwScaleConverter()
    {
        string[] candidateDirs =
        [
            AppContext.BaseDirectory,
            @"C:\Program Files\obs-studio\bin\64bit"
        ];

        foreach (string dir in candidateDirs)
        {
            string avutil = Path.Combine(dir, "avutil-60.dll");
            string swscale = Path.Combine(dir, "swscale-9.dll");
            if (!File.Exists(avutil) || !File.Exists(swscale)) continue;

            if (NativeLibrary.TryLoad(avutil, out nint hAv) &&
                NativeLibrary.TryLoad(swscale, out nint hSw))
            {
                if (NativeLibrary.TryGetExport(hSw, "sws_getContext", out nint pGet) &&
                    NativeLibrary.TryGetExport(hSw, "sws_scale", out nint pScale) &&
                    NativeLibrary.TryGetExport(hSw, "sws_freeContext", out nint pFree))
                {
                    _avutilHandle = hAv;
                    _swscaleHandle = hSw;
                    _swsGetContext = Marshal.GetDelegateForFunctionPointer<SwsGetContextDelegate>(pGet);
                    _swsScale = Marshal.GetDelegateForFunctionPointer<SwsScaleDelegate>(pScale);
                    _swsFreeContext = Marshal.GetDelegateForFunctionPointer<SwsFreeContextDelegate>(pFree);
                    if (NativeLibrary.TryGetExport(hSw, "sws_getCoefficients", out nint pCoef) &&
                        NativeLibrary.TryGetExport(hSw, "sws_setColorspaceDetails", out nint pSetCs))
                    {
                        _swsGetCoefficients = Marshal.GetDelegateForFunctionPointer<SwsGetCoefficientsDelegate>(pCoef);
                        _swsSetColorspaceDetails = Marshal.GetDelegateForFunctionPointer<SwsSetColorspaceDetailsDelegate>(pSetCs);
                        SupportsExplicitColorspace = true;
                    }
                    IsAvailable = true;
                    LoadedFrom = swscale;
                    return;
                }
                NativeLibrary.Free(hSw);
                NativeLibrary.Free(hAv);
            }
        }
    }

    public bool TryConvertNv12ToBgra32(
        byte[] nv12,
        byte[] bgra,
        int width,
        int height,
        VideoColorMatrix matrix = VideoColorMatrix.Bt709Limited,
        bool isFullRange = false,
        int srcStride = 0,
        int dstPitch = 0)
    {
        if (!IsAvailable || _disposed || _swsGetContext is null || _swsScale is null) return false;
        int stride = srcStride > 0 ? srcStride : width;
        int outPitch = dstPitch > 0 ? dstPitch : width * 4;
        int uvOff = stride * height;
        if (stride < width || outPitch < width * 4) return false;
        if (nv12.Length < uvOff + stride * (height / 2) || bgra.Length < outPitch * height) return false;

        if (_ctx == 0 || _ctxW != width || _ctxH != height || _ctxMatrix != matrix || _ctxFullRange != isFullRange)
        {
            if (_ctx != 0)
            {
                _swsFreeContext?.Invoke(_ctx);
                _ctx = 0;
            }
            _ctx = _swsGetContext(width, height, AV_PIX_FMT_NV12, width, height, AV_PIX_FMT_BGRA, SWS_BILINEAR, 0, 0, 0);
            if (_ctx == 0) return false;
            _ctxW = width;
            _ctxH = height;
            _ctxMatrix = matrix;
            _ctxFullRange = isFullRange;

            if (_swsGetCoefficients is not null && _swsSetColorspaceDetails is not null)
            {
                int cs = matrix switch
                {
                    VideoColorMatrix.Bt601Limited => SWS_CS_ITU601,
                    VideoColorMatrix.Bt2020HlgLimited => SWS_CS_BT2020,
                    _ => SWS_CS_ITU709
                };
                int* coef = _swsGetCoefficients(cs);
                if (coef != null)
                {
                    // dstRange=1 (full 0..255 BGRA), brightness=0, contrast=1<<16, saturation=1<<16
                    _swsSetColorspaceDetails(_ctx, coef, isFullRange ? 1 : 0, coef, 1, 0, 1 << 16, 1 << 16);
                }
            }
        }

        fixed (byte* pNv12 = nv12)
        fixed (byte* pBgra = bgra)
        {
            nint* srcPlanes = stackalloc nint[4];
            srcPlanes[0] = (nint)pNv12;
            srcPlanes[1] = (nint)(pNv12 + uvOff);
            srcPlanes[2] = 0;
            srcPlanes[3] = 0;

            int* srcStrides = stackalloc int[4];
            srcStrides[0] = stride;
            srcStrides[1] = stride;
            srcStrides[2] = 0;
            srcStrides[3] = 0;

            nint* dstPlanes = stackalloc nint[4];
            dstPlanes[0] = (nint)pBgra;
            dstPlanes[1] = 0;
            dstPlanes[2] = 0;
            dstPlanes[3] = 0;

            int* dstStrides = stackalloc int[4];
            dstStrides[0] = outPitch;
            dstStrides[1] = 0;
            dstStrides[2] = 0;
            dstStrides[3] = 0;

            int rows = _swsScale(_ctx, srcPlanes, srcStrides, 0, height, dstPlanes, dstStrides);
            return rows == height;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ctx != 0)
        {
            _swsFreeContext?.Invoke(_ctx);
            _ctx = 0;
        }
        if (_swscaleHandle != 0)
        {
            NativeLibrary.Free(_swscaleHandle);
            _swscaleHandle = 0;
        }
        if (_avutilHandle != 0)
        {
            NativeLibrary.Free(_avutilHandle);
            _avutilHandle = 0;
        }
    }
}
