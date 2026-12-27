// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Voce.Video;

public enum ColorConverterMode
{
    ManagedParallel,
    LibSwScale
}

public sealed record DecodedVideoPreviewFrame(
    int Width,
    int Height,
    byte[] Bgra32,
    byte[]? Nv12,
    long CaptureNs,
    double DecodeMs,
    bool IsHardwareAccelerated,
    VideoColorMetadata? ColorInfo = null,
    byte[]? P010 = null);

/// <summary>
/// Decoder HEVC Main 10 reale:
///  - Backend primario hardware: NVIDIA NVDEC diretto via nvcuda.dll + nvcuvid.dll (RTX 5080).
///    Supporta HEVC Main (NV12) e Main 10 (P016 -> NV12 + BGRA32), crop display_area, low-latency (delay=0).
///  - Nessuna simulazione: errori e codici CUDA/HRESULT sono riportati fedelmente.
///  - Espone inoltre helper di conversione NV12 / APV YCbCr -> BGRA32 e NV12.
/// </summary>
public sealed unsafe class HevcHardwareDecoder : IDisposable
{
    private readonly object _lock = new();
    private bool _initialized;
    private bool _disposed;

    // Stato NVIDIA NVDEC
    private nint _cudaCtx;
    private nint _ctxLock;
    private nint _parser;
    private nint _decoder;
    private int _width;
    private int _height;
    private int _bitDepth = 8;
    private bool _isP016;
    private VideoColorMetadata _colorInfo = VideoColorMetadata.DefaultBt709;
    private bool _produceBgraNextFrame = true;
    private bool _produceNv12NextFrame = true;
    private const int PoolSlots = 3;
    // Pool per slot (3 frame in volo): NV12 8 bit, BGRA32 8 bit, P010/P016 16 bit MSB-aligned (10 bit reali).
    // Il buffer P010 è anche la destinazione diretta del D2H NVDEC per i flussi Main10: nessun downshift prima del colore.
    private readonly byte[][] _nv12Pool = new byte[PoolSlots][];
    private readonly byte[][] _bgraPool = new byte[PoolSlots][];
    private readonly byte[][] _p010Pool = new byte[PoolSlots][];
    private readonly byte[][] _rawNv12Pool = new byte[PoolSlots][];
    private int _poolCursor;
    private GCHandle _selfHandle;
    private NvdecCuvidInterop.PfnVideoSequence? _seqCb;
    private NvdecCuvidInterop.PfnVideoDecode? _decCb;
    private NvdecCuvidInterop.PfnVideoDisplay? _dispCb;
    private readonly Queue<DecodedVideoPreviewFrame> _pendingFrames = new(8);
    private readonly LibSwScaleConverter _swScale = new();
    private string? _lastCallbackError;

    public bool ProduceBgraPreview { get; set; } = true;
    public ColorConverterMode ConverterMode { get; set; } = ColorConverterMode.ManagedParallel;
    public string ActiveColorConverterName =>
        _isP016
            ? (_colorInfo.IsHlg ? "p010-hlg-10bit" : "p010-10bit")
            : ConverterMode == ColorConverterMode.LibSwScale && _swScale.IsAvailable
                ? "libswscale"
                : "managed-parallel";
    public VideoColorMetadata CurrentColorInfo => _colorInfo;
    /// <summary>Tempo dell'ultimo D2H NVDEC (Y+UV) misurato nel callback di display, in ms.</summary>
    public double LastCopyMs { get; private set; }
    /// <summary>Tempo dell'ultima conversione colore dell'ultimo frame (P016→NV12/BGRA o NV12→BGRA), in ms.</summary>
    public double LastConvertMs { get; private set; }

    private readonly List<double> _decodeTimesMs = new(256);
    private long _fpsWindowStart = Stopwatch.GetTimestamp();
    private long _fpsWindowFrames;

    public bool IsInitialized => _initialized;
    public bool IsHardwareAccelerated { get; private set; }
    public string ActiveDecoderName { get; private set; } = "Non inizializzato";
    public int LastHResult { get; private set; }
    public string StatusMessageIt { get; private set; } = "In attesa di inizializzazione.";
    public long DecodedFrameCount { get; private set; }
    public double LastDecodeMs { get; private set; }
    public double MeasuredFps { get; private set; }
    public int OutputWidth => _width;
    public int OutputHeight => _height;
    public int OutputBitDepth => _bitDepth;
    public bool HadDecodeError { get; private set; }

    public bool TryInitialize(bool allowSoftwareFallback = true)
    {
        lock (_lock)
        {
            if (_initialized) return true;
            _lastCallbackError = null;
            try
            {
                int rc = NvdecCuvidInterop.cuInit(0);
                LastHResult = rc;
                if (rc != NvdecCuvidInterop.CUDA_SUCCESS)
                {
                    StatusMessageIt = $"cuInit fallito (CUDA={rc}).";
                    return false;
                }

                rc = NvdecCuvidInterop.cuDeviceGet(out int dev, 0);
                LastHResult = rc;
                if (rc != NvdecCuvidInterop.CUDA_SUCCESS)
                {
                    StatusMessageIt = $"cuDeviceGet fallito (CUDA={rc}).";
                    return false;
                }

                string gpuName = NvdecCuvidInterop.GetDeviceName(dev);

                rc = NvdecCuvidInterop.cuCtxCreate_v2(out _cudaCtx, 0, dev);
                LastHResult = rc;
                if (rc != NvdecCuvidInterop.CUDA_SUCCESS || _cudaCtx == 0)
                {
                    StatusMessageIt = $"cuCtxCreate_v2 fallito (CUDA={rc}).";
                    return false;
                }

                rc = NvdecCuvidInterop.cuvidCtxLockCreate(out _ctxLock, _cudaCtx);
                LastHResult = rc;
                if (rc != NvdecCuvidInterop.CUDA_SUCCESS || _ctxLock == 0)
                {
                    StatusMessageIt = $"cuvidCtxLockCreate fallito (CUDA={rc}).";
                    CleanupNvdec();
                    return false;
                }

                _selfHandle = GCHandle.Alloc(this);
                _seqCb = OnVideoSequence;
                _decCb = OnVideoDecode;
                _dispCb = OnVideoDisplay;

                var pp = new NvdecCuvidInterop.CUVIDPARSERPARAMS
                {
                    CodecType = NvdecCuvidInterop.cudaVideoCodec_HEVC,
                    ulMaxNumDecodeSurfaces = 8,
                    ulClockRate = 1_000_000_000, // nanosecondi diretti
                    ulErrorThreshold = 100,
                    ulMaxDisplayDelay = 0, // zero-B-frame low latency
                    bAnnexb = 1,
                    pUserData = GCHandle.ToIntPtr(_selfHandle),
                    pfnSequenceCallback = Marshal.GetFunctionPointerForDelegate(_seqCb),
                    pfnDecodePicture = Marshal.GetFunctionPointerForDelegate(_decCb),
                    pfnDisplayPicture = Marshal.GetFunctionPointerForDelegate(_dispCb),
                };

                rc = NvdecCuvidInterop.cuvidCreateVideoParser(out _parser, ref pp);
                NvdecCuvidInterop.cuCtxPopCurrent_v2(out _);
                LastHResult = rc;
                if (rc != NvdecCuvidInterop.CUDA_SUCCESS || _parser == 0)
                {
                    StatusMessageIt = $"cuvidCreateVideoParser fallito (CUDA={rc}).";
                    CleanupNvdec();
                    return false;
                }

                IsHardwareAccelerated = true;
                ActiveDecoderName = $"NVIDIA NVDEC ({gpuName})";
                _initialized = true;
                StatusMessageIt = $"Decoder hardware attivo: {ActiveDecoderName}.";
                return true;
            }
            catch (DllNotFoundException ex)
            {
                StatusMessageIt = $"Libreria NVIDIA NVDEC non trovata: {ex.Message}";
                CleanupNvdec();
                return false;
            }
            catch (Exception ex)
            {
                StatusMessageIt = $"Errore inizializzazione NVDEC: {ex.Message}";
                CleanupNvdec();
                return false;
            }
        }
    }

    public DecodedVideoPreviewFrame? DecodeAccessUnit(
        byte[] annexB,
        long captureNs,
        bool? produceBgraOverride = null,
        bool? produceNv12Override = null)
    {
        lock (_lock)
        {
            if (_disposed || !_initialized || _parser == 0 || annexB.Length == 0)
                return null;

            _produceBgraNextFrame = produceBgraOverride ?? ProduceBgraPreview;
            _produceNv12NextFrame = produceNv12Override ?? true;
            long t0 = Stopwatch.GetTimestamp();
            int pushRc = NvdecCuvidInterop.cuCtxPushCurrent_v2(_cudaCtx);
            if (pushRc != NvdecCuvidInterop.CUDA_SUCCESS)
            {
                LastHResult = pushRc;
                StatusMessageIt = $"cuCtxPushCurrent_v2 fallito (CUDA={pushRc}).";
                return null;
            }

            try
            {
                fixed (byte* pData = annexB)
                {
                    var pkt = new NvdecCuvidInterop.CUVIDSOURCEDATAPACKET
                    {
                        flags = NvdecCuvidInterop.CUVID_PKT_TIMESTAMP | NvdecCuvidInterop.CUVID_PKT_ENDOFPICTURE,
                        payload_size = (uint)annexB.Length,
                        payload = (nint)pData,
                        timestamp = captureNs
                    };
                    int rc = NvdecCuvidInterop.cuvidParseVideoData(_parser, ref pkt);
                    LastHResult = rc;
                    if (rc != NvdecCuvidInterop.CUDA_SUCCESS)
                    {
                        HadDecodeError = true;
                        StatusMessageIt = $"cuvidParseVideoData fallito (CUDA={rc}).";
                        return null;
                    }
                }

                if (_lastCallbackError is not null)
                {
                    HadDecodeError = true;
                    StatusMessageIt = _lastCallbackError;
                    _lastCallbackError = null;
                }

                if (_pendingFrames.Count > 0)
                {
                    HadDecodeError = false;
                    var frame = _pendingFrames.Dequeue();
                    double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                    RecordTiming(ms);
                    return frame with { DecodeMs = ms };
                }
                return null;
            }
            finally
            {
                NvdecCuvidInterop.cuCtxPopCurrent_v2(out _);
            }
        }
    }

    public IReadOnlyList<DecodedVideoPreviewFrame> Drain()
    {
        lock (_lock)
        {
            if (_disposed || !_initialized || _parser == 0) return [];
            var outList = new List<DecodedVideoPreviewFrame>();
            if (NvdecCuvidInterop.cuCtxPushCurrent_v2(_cudaCtx) != NvdecCuvidInterop.CUDA_SUCCESS)
                return outList;
            try
            {
                var eos = new NvdecCuvidInterop.CUVIDSOURCEDATAPACKET
                {
                    flags = NvdecCuvidInterop.CUVID_PKT_ENDOFSTREAM
                };
                NvdecCuvidInterop.cuvidParseVideoData(_parser, ref eos);
                while (_pendingFrames.Count > 0)
                {
                    outList.Add(_pendingFrames.Dequeue());
                }
            }
            finally
            {
                NvdecCuvidInterop.cuCtxPopCurrent_v2(out _);
            }
            return outList;
        }
    }

    private static int OnVideoSequence(nint pUserData, NvdecCuvidInterop.CUVIDEOFORMAT* pFormat)
    {
        var self = (HevcHardwareDecoder)GCHandle.FromIntPtr(pUserData).Target!;
        int visW = pFormat->display_area.right > pFormat->display_area.left
            ? pFormat->display_area.right - pFormat->display_area.left
            : (int)pFormat->coded_width;
        int visH = pFormat->display_area.bottom > pFormat->display_area.top
            ? pFormat->display_area.bottom - pFormat->display_area.top
            : (int)pFormat->coded_height;
        int bitDepth = 8 + pFormat->bit_depth_luma_minus8;
        bool useP016 = bitDepth > 8;
        int minSurfaces = Math.Max(10, pFormat->min_num_decode_surfaces + 4);

        if (self._decoder != 0 && self._width == visW && self._height == visH && self._bitDepth == bitDepth)
            return minSurfaces;

        if (self._decoder != 0)
        {
            NvdecCuvidInterop.cuvidDestroyDecoder(self._decoder);
            self._decoder = 0;
        }

        var dci = new NvdecCuvidInterop.CUVIDDECODECREATEINFO
        {
            ulWidth = pFormat->coded_width,
            ulHeight = pFormat->coded_height,
            ulNumDecodeSurfaces = (uint)minSurfaces,
            CodecType = pFormat->codec,
            ChromaFormat = pFormat->chroma_format,
            ulCreationFlags = NvdecCuvidInterop.cudaVideoCreate_PreferCUVID,
            bitDepthMinus8 = pFormat->bit_depth_luma_minus8,
            ulIntraDecodeOnly = 0,
            ulMaxWidth = pFormat->coded_width,
            ulMaxHeight = pFormat->coded_height,
            display_area = new NvdecCuvidInterop.ShortRect
            {
                left = (short)pFormat->display_area.left,
                top = (short)pFormat->display_area.top,
                right = (short)pFormat->display_area.right,
                bottom = (short)pFormat->display_area.bottom
            },
            OutputFormat = useP016
                ? NvdecCuvidInterop.cudaVideoSurfaceFormat_P016
                : NvdecCuvidInterop.cudaVideoSurfaceFormat_NV12,
            DeinterlaceMode = NvdecCuvidInterop.cudaVideoDeinterlaceMode_Weave,
            ulTargetWidth = (uint)visW,
            ulTargetHeight = (uint)visH,
            ulNumOutputSurfaces = 4,
            vidLock = self._ctxLock,
        };

        int rc = NvdecCuvidInterop.cuvidCreateDecoder(out self._decoder, ref dci);
        self.LastHResult = rc;
        if (rc != NvdecCuvidInterop.CUDA_SUCCESS || self._decoder == 0)
        {
            self._lastCallbackError = $"cuvidCreateDecoder fallito (CUDA={rc}, {visW}x{visH}, {bitDepth}b).";
            return 0;
        }

        self._width = visW;
        self._height = visH;
        self._bitDepth = bitDepth;
        self._isP016 = useP016;

        // Parsing video_signal_description da CUVIDEOFORMAT (NVDEC, nvcuvid.h):
        // [0] bitfield: bit0..2 video_format, bit3 video_full_range_flag, bit4..7 reserved
        // [1] color_primaries, [2] transfer_characteristics, [3] matrix_coefficients (H.273; 2 = unspecified)
        // Nota: non esiste un bit "color_desc_present"; i byte [1..3] vanno letti sempre (un valore 2/0 ricade nei default).
        byte vsd0 = pFormat->video_signal_description[0];
        bool fullRange = (vsd0 & 0x08) != 0;
        byte primaries = pFormat->video_signal_description[1];
        byte transfer = pFormat->video_signal_description[2];
        byte matrix = pFormat->video_signal_description[3];
        bool isHlg = transfer == 18;
        VideoColorMatrix cm = isHlg
            ? VideoColorMatrix.Bt2020HlgLimited
            : (matrix is 5 or 6 || primaries is 5 or 6 ? VideoColorMatrix.Bt601Limited : VideoColorMatrix.Bt709Limited);
        self._colorInfo = new VideoColorMetadata(cm, fullRange, isHlg, bitDepth, DownshiftedFrom10Bit: useP016);

        self.StatusMessageIt = $"Decoder hardware attivo: {self.ActiveDecoderName} ({visW}×{visH} {bitDepth}-bit, {self._colorInfo.LabelIt}).";
        return minSurfaces;
    }

    private static int OnVideoDecode(nint pUserData, nint pPicParams)
    {
        var self = (HevcHardwareDecoder)GCHandle.FromIntPtr(pUserData).Target!;
        if (self._decoder == 0) return 0;
        int rc = NvdecCuvidInterop.cuvidDecodePicture(self._decoder, pPicParams);
        self.LastHResult = rc;
        if (rc != NvdecCuvidInterop.CUDA_SUCCESS)
        {
            self.HadDecodeError = true;
            self._lastCallbackError = $"cuvidDecodePicture fallito (CUDA={rc}).";
            return 0;
        }
        return 1;
    }

    private static int OnVideoDisplay(nint pUserData, NvdecCuvidInterop.CUVIDPARSERDISPINFO* pDispInfo)
    {
        var self = (HevcHardwareDecoder)GCHandle.FromIntPtr(pUserData).Target!;
        if (self._decoder == 0 || pDispInfo == null) return 0;

        var vpp = new NvdecCuvidInterop.CUVIDPROCPARAMS
        {
            progressive_frame = pDispInfo->progressive_frame,
            top_field_first = pDispInfo->top_field_first,
            second_field = 0,
            unpaired_field = 0,
        };

        int rc = NvdecCuvidInterop.cuvidMapVideoFrame64(self._decoder, pDispInfo->picture_index, out ulong devPtr, out uint pitch, ref vpp);
        if (rc != NvdecCuvidInterop.CUDA_SUCCESS || devPtr == 0)
        {
            self.LastHResult = rc;
            self._lastCallbackError = $"cuvidMapVideoFrame64 fallito (CUDA={rc}).";
            return 0;
        }

        try
        {
            int w = self._width;
            int h = self._height;
            bool p016 = self._isP016;
            int bitDepth = self._bitDepth;
            int slot = self._poolCursor++ % PoolSlots;
            var cInfo = self._colorInfo;
            bool wantBgra = self._produceBgraNextFrame;
            bool wantNv12 = self._produceNv12NextFrame;
            int nv12Len = w * h * 3 / 2;

            // 1) D2H NVDEC direttamente nel buffer del pool:
            //    - Main10 (P016): 16 bit MSB-aligned, 10 bit reali conservati (Y piano + UV interleaved)
            //    - 8 bit: NV12 (o raw NV12 per HLG, che richiede conversione SDR in un secondo buffer)
            long tCopy = Stopwatch.GetTimestamp();
            byte[]? p010 = null;
            byte[]? nv12 = null;
            byte[]? rawNv12 = null;

            if (p016)
            {
                int p010Len = w * h * 3; // 2 byte per campione: w*h Y + w*h/2 coppie UV*2 = 3*w*h byte
                byte[] p010Buf = self._p010Pool[slot] is { Length: var curP } && curP == p010Len
                    ? self._p010Pool[slot]!
                    : (self._p010Pool[slot] = new byte[p010Len]);
                int copyRc = CopySurfaceToHost(devPtr, pitch, w, h, bytesPerSample: 2, p010Buf, out string? copyErr);
                if (copyRc != NvdecCuvidInterop.CUDA_SUCCESS)
                {
                    self.LastHResult = copyRc;
                    self._lastCallbackError = copyErr;
                    return 0;
                }
                p010 = p010Buf;
            }
            else if (cInfo.IsHlg)
            {
                byte[] rawBuf = self._rawNv12Pool[slot] is { Length: var curR } && curR == nv12Len
                    ? self._rawNv12Pool[slot]!
                    : (self._rawNv12Pool[slot] = new byte[nv12Len]);
                int copyRc = CopySurfaceToHost(devPtr, pitch, w, h, bytesPerSample: 1, rawBuf, out string? copyErr);
                if (copyRc != NvdecCuvidInterop.CUDA_SUCCESS)
                {
                    self.LastHResult = copyRc;
                    self._lastCallbackError = copyErr;
                    return 0;
                }
                rawNv12 = rawBuf;
            }
            else
            {
                byte[] nv12Buf = self._nv12Pool[slot] is { Length: var curN } && curN == nv12Len
                    ? self._nv12Pool[slot]!
                    : (self._nv12Pool[slot] = new byte[nv12Len]);
                int copyRc = CopySurfaceToHost(devPtr, pitch, w, h, bytesPerSample: 1, nv12Buf, out string? copyErr);
                if (copyRc != NvdecCuvidInterop.CUDA_SUCCESS)
                {
                    self.LastHResult = copyRc;
                    self._lastCallbackError = copyErr;
                    return 0;
                }
                nv12 = nv12Buf;
            }
            self.LastCopyMs = Stopwatch.GetElapsedTime(tCopy).TotalMilliseconds;

            // 2) Conversioni: il grading BGRA legge direttamente P010 a 10 bit (nessun downshift preventivo a 8 bit);
            //    quando GPU D3D11 gestisce direttamente P010 (wantNv12=false, wantBgra=false), si salta la conversione CPU.
            //    Quando servono sia NV12 sia BGRA su HLG 10-bit, si usa una singola passata fusa.
            long tConv = Stopwatch.GetTimestamp();
            byte[] bgra = Array.Empty<byte>();
            bool fusedDone = false;

            if (p016 && cInfo.IsHlg && wantNv12 && wantBgra)
            {
                byte[] nv12Buf = self._nv12Pool[slot] is { Length: var curN } && curN == nv12Len
                    ? self._nv12Pool[slot]!
                    : (self._nv12Pool[slot] = new byte[nv12Len]);
                int bgraLen = w * h * 4;
                bgra = self._bgraPool[slot] is { Length: var curB } && curB == bgraLen
                    ? self._bgraPool[slot]!
                    : (self._bgraPool[slot] = new byte[bgraLen]);
                ConvertP016HlgToSdrNv12AndBgraInto(p010!, nv12Buf, bgra, w, h, bitDepth);
                nv12 = nv12Buf;
                fusedDone = true;
            }
            else if (p016 && wantNv12)
            {
                byte[] nv12Buf = self._nv12Pool[slot] is { Length: var curN } && curN == nv12Len
                    ? self._nv12Pool[slot]!
                    : (self._nv12Pool[slot] = new byte[nv12Len]);
                if (cInfo.IsHlg) ConvertP016HlgToSdrNv12Into(p010!, nv12Buf, w, h, bitDepth);
                else ConvertP016ToNv12Into(p010!, nv12Buf, w, h, bitDepth);
                nv12 = nv12Buf;
            }
            else if (!p016 && cInfo.IsHlg)
            {
                if (wantNv12)
                {
                    byte[] nv12Buf = self._nv12Pool[slot] is { Length: var curN } && curN == nv12Len
                        ? self._nv12Pool[slot]!
                        : (self._nv12Pool[slot] = new byte[nv12Len]);
                    ConvertHlgBt2020Nv12ToSdrNv12Into(rawNv12!, nv12Buf, w, h);
                    nv12 = nv12Buf;
                }
            }

            if (!fusedDone && wantBgra)
            {
                int bgraLen = w * h * 4;
                bgra = self._bgraPool[slot] is { Length: var curB } && curB == bgraLen
                    ? self._bgraPool[slot]!
                    : (self._bgraPool[slot] = new byte[bgraLen]);
                if (p016)
                {
                    if (cInfo.IsHlg) ConvertP016HlgToSdrBgra32Into(p010!, bgra, w, h, bitDepth);
                    else ConvertP010ToBgra32Into(p010!, bgra, w, h, cInfo.Matrix, cInfo.IsFullRange, bitDepth);
                }
                else if (cInfo.IsHlg && nv12 is not null)
                {
                    // nv12 è già SDR BT.709 limited: la matrice va applicata come BT.709
                    ConvertNv12ToBgra32Into(nv12, bgra, w, h, VideoColorMatrix.Bt709Limited, false);
                }
                else if (cInfo.IsHlg && rawNv12 is not null)
                {
                    ConvertHlgBt2020Nv12ToSdrBgra32Into(rawNv12, bgra, w, h);
                }
                else if (self.ConverterMode == ColorConverterMode.LibSwScale &&
                         self._swScale.TryConvertNv12ToBgra32(nv12!, bgra, w, h, cInfo.Matrix, cInfo.IsFullRange))
                {
                    // convertito con libswscale e matrice esplicita (solo flussi 8 bit)
                }
                else if (nv12 is not null)
                {
                    ConvertNv12ToBgra32Into(nv12, bgra, w, h, cInfo.Matrix, cInfo.IsFullRange);
                }
            }
            self.LastConvertMs = Stopwatch.GetElapsedTime(tConv).TotalMilliseconds;

            self._pendingFrames.Enqueue(new DecodedVideoPreviewFrame(
                w, h, bgra, nv12, pDispInfo->timestamp, 0.0, true, cInfo, p016 ? p010 : null));
            return 1;
        }
        finally
        {
            NvdecCuvidInterop.cuvidUnmapVideoFrame64(self._decoder, devPtr);
        }
    }

    private static int CopySurfaceToHost(ulong devPtr, uint pitch, int w, int h, int bytesPerSample, byte[] dst, out string? error)
    {
        error = null;
        int rowBytes = w * bytesPerSample;
        int yBytes = rowBytes * h;
        if (dst.Length < yBytes + rowBytes * (h / 2))
        {
            error = $"Buffer host P010/NV12 troppo piccolo ({dst.Length} byte).";
            return -1;
        }
        fixed (byte* dstBase = dst)
        {
            var copyY = new NvdecCuvidInterop.CUDA_MEMCPY2D
            {
                srcMemoryType = NvdecCuvidInterop.CU_MEMORYTYPE_DEVICE,
                srcDevice = devPtr,
                srcPitch = pitch,
                dstMemoryType = NvdecCuvidInterop.CU_MEMORYTYPE_HOST,
                dstHost = (nint)dstBase,
                dstPitch = (nuint)rowBytes,
                WidthInBytes = (nuint)rowBytes,
                Height = (nuint)h,
            };
            int rcY = NvdecCuvidInterop.cuMemcpy2D_v2(ref copyY);
            if (rcY != NvdecCuvidInterop.CUDA_SUCCESS)
            {
                error = $"cuMemcpy2D_v2 Y fallito (CUDA={rcY}).";
                return rcY;
            }

            // Piano UV è offsettato verticalmente di `h` (P016/NV12 con altezza target = h)
            var copyUv = new NvdecCuvidInterop.CUDA_MEMCPY2D
            {
                srcMemoryType = NvdecCuvidInterop.CU_MEMORYTYPE_DEVICE,
                srcDevice = devPtr + (ulong)pitch * (ulong)h,
                srcPitch = pitch,
                dstMemoryType = NvdecCuvidInterop.CU_MEMORYTYPE_HOST,
                dstHost = (nint)(dstBase + yBytes),
                dstPitch = (nuint)rowBytes,
                WidthInBytes = (nuint)rowBytes,
                Height = (nuint)(h / 2),
            };
            int rcUv = NvdecCuvidInterop.cuMemcpy2D_v2(ref copyUv);
            if (rcUv != NvdecCuvidInterop.CUDA_SUCCESS)
            {
                error = $"cuMemcpy2D_v2 UV fallito (CUDA={rcUv}).";
                return rcUv;
            }
        }
        return NvdecCuvidInterop.CUDA_SUCCESS;
    }

    private void RecordTiming(double ms)
    {
        LastDecodeMs = ms;
        DecodedFrameCount++;
        _decodeTimesMs.Add(ms);
        if (_decodeTimesMs.Count > 256) _decodeTimesMs.RemoveAt(0);
        _fpsWindowFrames++;
        double elapsed = Stopwatch.GetElapsedTime(_fpsWindowStart).TotalSeconds;
        if (elapsed >= 0.5)
        {
            MeasuredFps = _fpsWindowFrames / elapsed;
            _fpsWindowFrames = 0;
            _fpsWindowStart = Stopwatch.GetTimestamp();
        }
    }

    public static byte[] ConvertNv12ToBgra32(
        ReadOnlySpan<byte> nv12,
        int width,
        int height,
        VideoColorMatrix matrix = VideoColorMatrix.Bt709Limited,
        bool isFullRange = false)
    {
        byte[] bgra = new byte[width * height * 4];
        if (nv12.Length < width * height + (width * height) / 2) return bgra;
        byte[] srcArr = nv12.ToArray();
        ConvertNv12ToBgra32Into(srcArr, bgra, width, height, matrix, isFullRange);
        return bgra;
    }

    public static void ConvertNv12ToBgra32Into(
        byte[] nv12,
        byte[] bgra,
        int width,
        int height,
        VideoColorMatrix matrix = VideoColorMatrix.Bt709Limited,
        bool isFullRange = false,
        int srcStride = 0,
        int dstPitch = 0)
    {
        int stride = srcStride > 0 ? srcStride : width;
        int outPitch = dstPitch > 0 ? dstPitch : width * 4;
        int uvOffset = stride * height;
        if (stride < width || outPitch < width * 4) return;
        if (nv12.Length < uvOffset + stride * (height / 2) || bgra.Length < outPitch * height) return;

        if (matrix == VideoColorMatrix.Bt2020HlgLimited)
        {
            ConvertHlgBt2020Nv12ToSdrBgra32Into(nv12, bgra, width, height, stride, outPitch);
            return;
        }

        // Coefficienti interi scalati x1024 (>> 10)
        // BT.709 limited: R=(1192*C + 1836*E)>>10, G=(1192*C - 218*D - 546*E)>>10, B=(1192*C + 2163*D)>>10
        // BT.601 limited: R=(1192*C + 1634*E)>>10, G=(1192*C - 401*D - 832*E)>>10, B=(1192*C + 2066*D)>>10
        int cy = isFullRange ? 1024 : 1192;
        int yBias = isFullRange ? 0 : 16;
        int cRv, cGu, cGv, cBu;
        if (matrix == VideoColorMatrix.Bt601Limited)
        {
            cRv = isFullRange ? 1436 : 1634;
            cGu = isFullRange ? 352 : 401;
            cGv = isFullRange ? 731 : 832;
            cBu = isFullRange ? 1815 : 2066;
        }
        else
        {
            cRv = isFullRange ? 1613 : 1836;
            cGu = isFullRange ? 192 : 218;
            cGv = isFullRange ? 479 : 546;
            cBu = isFullRange ? 1900 : 2163;
        }

        Parallel.For(0, height, y =>
        {
            int yRow = y * stride;
            int uvRow = uvOffset + (y >> 1) * stride;
            int dstRow = y * outPitch;
            for (int x = 0; x < width; x++)
            {
                int c = nv12[yRow + x] - yBias;
                if (c < 0) c = 0;
                int uvIdx = uvRow + (x & ~1);
                int cb = nv12[uvIdx] - 128;
                int cr = nv12[uvIdx + 1] - 128;

                int r = (cy * c + cRv * cr + 512) >> 10;
                int g = (cy * c - cGu * cb - cGv * cr + 512) >> 10;
                int b = (cy * c + cBu * cb + 512) >> 10;

                int p = dstRow + x * 4;
                bgra[p] = (byte)(b < 0 ? 0 : (b > 255 ? 255 : b));
                bgra[p + 1] = (byte)(g < 0 ? 0 : (g > 255 ? 255 : g));
                bgra[p + 2] = (byte)(r < 0 ? 0 : (r > 255 ? 255 : r));
                bgra[p + 3] = 255;
            }
        });
    }

    /// <summary>
    /// Trasformazione esplicita HLG BT.2020 (limited 8-bit) -> SDR BT.709 (BGRA32 full range):
    /// inverse HLG OETF (ITU-R BT.2100) + soft highlight roll-off + matrice 3x3 BT.2020->BT.709 + OETF BT.709.
    /// </summary>
    public static void ConvertHlgBt2020Nv12ToSdrBgra32Into(
        byte[] nv12,
        byte[] bgra,
        int width,
        int height,
        int srcStride = 0,
        int dstPitch = 0)
    {
        int stride = srcStride > 0 ? srcStride : width;
        int outPitch = dstPitch > 0 ? dstPitch : width * 4;
        int uvOffset = stride * height;
        if (stride < width || outPitch < width * 4) return;
        if (nv12.Length < uvOffset + stride * (height / 2) || bgra.Length < outPitch * height) return;

        Parallel.For(0, height, y =>
        {
            int yRow = y * stride;
            int uvRow = uvOffset + (y >> 1) * stride;
            int dstRow = y * outPitch;
            for (int x = 0; x < width; x++)
            {
                float yN = Math.Clamp((nv12[yRow + x] - 16f) / 219f, 0f, 1f);
                int uvIdx = uvRow + (x & ~1);
                float cb = (nv12[uvIdx] - 128f) / 224f;
                float cr = (nv12[uvIdx + 1] - 128f) / 224f;

                // YCbCr BT.2020 -> R'G'B' non-lineare HLG
                float rHlg = Math.Clamp(yN + 1.4746f * cr, 0f, 1f);
                float gHlg = Math.Clamp(yN - 0.16455f * cb - 0.57135f * cr, 0f, 1f);
                float bHlg = Math.Clamp(yN + 1.8814f * cb, 0f, 1f);

                // Inverse HLG OETF -> luce lineare scena [0..1]
                float rL = HlgInverseOetf(rHlg);
                float gL = HlgInverseOetf(gHlg);
                float bL = HlgInverseOetf(bHlg);

                // Matrice BT.2020 -> BT.709 lineare
                float r709 = 1.6605f * rL - 0.5876f * gL - 0.0728f * bL;
                float g709 = -0.1246f * rL + 1.1329f * gL - 0.0083f * bL;
                float b709 = -0.0182f * rL - 0.1006f * gL + 1.1187f * bL;

                // Soft highlight roll-off semplice verso SDR
                r709 = ToneMapSoft(r709);
                g709 = ToneMapSoft(g709);
                b709 = ToneMapSoft(b709);

                int p = dstRow + x * 4;
                bgra[p] = (byte)Math.Clamp((int)MathF.Round(Bt709Oetf(b709) * 255f), 0, 255);
                bgra[p + 1] = (byte)Math.Clamp((int)MathF.Round(Bt709Oetf(g709) * 255f), 0, 255);
                bgra[p + 2] = (byte)Math.Clamp((int)MathF.Round(Bt709Oetf(r709) * 255f), 0, 255);
                bgra[p + 3] = 255;
            }
        });
    }

    // ---------------------------------------------------------------------------------------------------------
    // Percorso 10 bit (P016/P010): NVDEC Main10 produce superfici P016 con campioni 16 bit MSB-aligned
    // (10 bit reali in bits 15..6). Il decoder conserva il piano P010 nel frame e converte direttamente da
    // 10 bit verso BGRA (grading/preview) e NV12 8 bit (FrameBus/OBS, unico formato negoziato oggi).
    // I metodi seguenti accettano P010/P016 contiguous con stride = width campioni (Y piano w*h, poi UV intrecciato w/2 coppie).
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// P016/P010 (16 bit MSB-aligned, 10 bit reali) → NV12 8 bit con arrotondamento (u+128)>>8 e clamp 0..255.
    /// Parallelizzato a grana grossa su chunk; usato per l'output FrameBus NV12 (quantizzazione finale documentata).
    /// </summary>
    public static unsafe void ConvertP016ToNv12Into(byte[] p016, byte[] nv12, int width, int height, int bitDepth = 10)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0) return;
        int samples = width * height * 3 / 2;
        if (p016.Length < samples * 2 || nv12.Length < samples) return;
        int parts = samples >= 262144 ? Math.Clamp(Environment.ProcessorCount, 1, 16) : 1;
        if (parts == 1) { DownshiftP016Chunk(p016, nv12, 0, samples); return; }
        Parallel.For(0, parts, part =>
        {
            int start = part == 0 ? 0 : (int)((long)samples * part / parts) & ~15;
            int end = part == parts - 1 ? samples : (int)((long)samples * (part + 1) / parts) & ~15;
            if (end > start) DownshiftP016Chunk(p016, nv12, start, end);
        });
    }

    private static unsafe void DownshiftP016Chunk(byte[] p016, byte[] nv12, int start, int end)
    {
        fixed (byte* sb = p016)
        fixed (byte* d = nv12)
        {
            ushort* s = (ushort*)sb;
            int i = start;
            for (; i + 7 < end; i += 8)
            {
                uint v0 = (uint)((s[i] + 128) >> 8); if (v0 > 255) v0 = 255;
                uint v1 = (uint)((s[i + 1] + 128) >> 8); if (v1 > 255) v1 = 255;
                uint v2 = (uint)((s[i + 2] + 128) >> 8); if (v2 > 255) v2 = 255;
                uint v3 = (uint)((s[i + 3] + 128) >> 8); if (v3 > 255) v3 = 255;
                uint v4 = (uint)((s[i + 4] + 128) >> 8); if (v4 > 255) v4 = 255;
                uint v5 = (uint)((s[i + 5] + 128) >> 8); if (v5 > 255) v5 = 255;
                uint v6 = (uint)((s[i + 6] + 128) >> 8); if (v6 > 255) v6 = 255;
                uint v7 = (uint)((s[i + 7] + 128) >> 8); if (v7 > 255) v7 = 255;
                d[i] = (byte)v0; d[i + 1] = (byte)v1; d[i + 2] = (byte)v2; d[i + 3] = (byte)v3;
                d[i + 4] = (byte)v4; d[i + 5] = (byte)v5; d[i + 6] = (byte)v6; d[i + 7] = (byte)v7;
            }
            for (; i < end; i++)
            {
                uint v = (uint)((s[i] + 128) >> 8);
                d[i] = (byte)(v > 255 ? 255 : v);
            }
        }
    }

    /// <summary>
    /// P010/P016 10 bit → BGRA32 8 bit full-range con matrice BT.709/BT.601 e range limited/full espliciti.
    /// L'aritmetica avviene sui codici a 10 bit (fixed point Q16) senza passare da NV12 8 bit.
    /// Per HLG BT.2020 delega a ConvertP016HlgToSdrBgra32Into.
    /// </summary>
    public static unsafe void ConvertP010ToBgra32Into(
        byte[] p010,
        byte[] bgra,
        int width,
        int height,
        VideoColorMatrix matrix = VideoColorMatrix.Bt709Limited,
        bool isFullRange = false,
        int bitDepth = 10,
        int dstPitch = 0)
    {
        if (matrix == VideoColorMatrix.Bt2020HlgLimited)
        {
            ConvertP016HlgToSdrBgra32Into(p010, bgra, width, height, bitDepth, dstPitch);
            return;
        }
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0) return;
        int outPitch = dstPitch > 0 ? dstPitch : width * 4;
        if (outPitch < width * 4) return;
        int samples = width * height * 3 / 2;
        if (p010.Length < samples * 2 || bgra.Length < outPitch * height) return;

        int bd = Math.Clamp(bitDepth, 9, 16);
        int shift = 16 - bd;
        int maxCode = (1 << bd) - 1;
        int yOff = isFullRange ? 0 : 16 << (bd - 8);
        int ySpan = isFullRange ? maxCode : 219 << (bd - 8);
        int cCenter = 1 << (bd - 1);
        int cSpan = isFullRange ? maxCode : 224 << (bd - 8);
        bool bt601 = matrix == VideoColorMatrix.Bt601Limited;
        float kr = bt601 ? 0.299f : 0.2126f;
        float kb = bt601 ? 0.114f : 0.0722f;
        float kg = 1f - kr - kb;
        float yScale = 255f / ySpan;
        float rCr = 255f * (2f * (1f - kr)) / cSpan;
        float bCb = 255f * (2f * (1f - kb)) / cSpan;
        float gCb = 255f * (2f * (1f - kb) * kb / kg) / cSpan;
        float gCr = 255f * (2f * (1f - kr) * kr / kg) / cSpan;
        const float one = 65536f;
        int cy = (int)MathF.Round(yScale * one);
        int cRv = (int)MathF.Round(rCr * one);
        int cBu = (int)MathF.Round(bCb * one);
        int cGu = (int)MathF.Round(gCb * one);
        int cGv = (int)MathF.Round(gCr * one);
        int ySamples = width * height;
        int bands = height < 64 ? 1 : Math.Clamp(Environment.ProcessorCount, 1, 16);

        Parallel.For(0, bands, band =>
        {
            int yStart = band * height / bands;
            int yEnd = (band + 1) * height / bands;
            fixed (byte* sb = p010)
            fixed (byte* d = bgra)
            {
                ushort* s = (ushort*)sb;
                for (int y = yStart; y < yEnd; y++)
                {
                    ushort* yRow = s + y * width;
                    ushort* uvRow = s + ySamples + (y >> 1) * width;
                    byte* dp = d + y * outPitch;
                    for (int x = 0; x < width; x += 2)
                    {
                        int uCode = uvRow[x] >> shift;
                        int vCode = uvRow[x + 1] >> shift;
                        int cb = uCode - cCenter;
                        int cr = vCode - cCenter;
                        int c0 = (yRow[x] >> shift) - yOff;
                        int c1 = (yRow[x + 1] >> shift) - yOff;

                        int r = (cy * c0 + cRv * cr + 32768) >> 16;
                        int g = (cy * c0 - cGu * cb - cGv * cr + 32768) >> 16;
                        int b = (cy * c0 + cBu * cb + 32768) >> 16;
                        int p0 = x * 4;
                        dp[p0] = (byte)(b < 0 ? 0 : b > 255 ? 255 : b);
                        dp[p0 + 1] = (byte)(g < 0 ? 0 : g > 255 ? 255 : g);
                        dp[p0 + 2] = (byte)(r < 0 ? 0 : r > 255 ? 255 : r);
                        dp[p0 + 3] = 255;

                        r = (cy * c1 + cRv * cr + 32768) >> 16;
                        g = (cy * c1 - cGu * cb - cGv * cr + 32768) >> 16;
                        b = (cy * c1 + cBu * cb + 32768) >> 16;
                        int p1 = p0 + 4;
                        dp[p1] = (byte)(b < 0 ? 0 : b > 255 ? 255 : b);
                        dp[p1 + 1] = (byte)(g < 0 ? 0 : g > 255 ? 255 : g);
                        dp[p1 + 2] = (byte)(r < 0 ? 0 : r > 255 ? 255 : r);
                        dp[p1 + 3] = 255;
                    }
                }
            }
        });
    }

    /// <summary>
    /// HLG BT.2020 10 bit (P016/P010) → SDR BT.709 BGRA32 8 bit:
    /// inverse HLG OETF, matrice BT.2020→BT.709 lineare, tone mapping soft, OETF BT.709.
    /// Precisione 10 bit mantenuta fino alla trasformazione; solo l'uscita preview è 8 bit.
    /// </summary>
    public static unsafe void ConvertP016HlgToSdrBgra32Into(
        byte[] p016,
        byte[] bgra,
        int width,
        int height,
        int bitDepth = 10,
        int dstPitch = 0)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0) return;
        int outPitch = dstPitch > 0 ? dstPitch : width * 4;
        if (outPitch < width * 4) return;
        int samples = width * height * 3 / 2;
        if (p016.Length < samples * 2 || bgra.Length < outPitch * height) return;

        int bd = Math.Clamp(bitDepth, 9, 16);
        int shift = 16 - bd;
        int yOff = 16 << (bd - 8);
        int ySpan = 219 << (bd - 8);
        int cCenter = 1 << (bd - 1);
        int cSpan = 224 << (bd - 8);
        int ySamples = width * height;
        int bands = height < 64 ? 1 : Math.Clamp(Environment.ProcessorCount, 1, 16);

        Parallel.For(0, bands, band =>
        {
            int yStart = band * height / bands;
            int yEnd = (band + 1) * height / bands;
            fixed (byte* sb = p016)
            fixed (byte* d = bgra)
            {
                ushort* s = (ushort*)sb;
                for (int y = yStart; y < yEnd; y++)
                {
                    ushort* yRow = s + y * width;
                    ushort* uvRow = s + ySamples + (y >> 1) * width;
                    byte* dp = d + y * outPitch;
                    for (int x = 0; x < width; x += 2)
                    {
                        int uCode = uvRow[x] >> shift;
                        int vCode = uvRow[x + 1] >> shift;
                        float cb = (uCode - cCenter) / (float)cSpan;
                        float cr = (vCode - cCenter) / (float)cSpan;

                        float yN0 = Math.Clamp(((yRow[x] >> shift) - yOff) / (float)ySpan, 0f, 1f);
                        HlgToSdr(yN0, cb, cr, out float r, out float g, out float b);
                        int p0 = x * 4;
                        dp[p0] = (byte)Math.Clamp((int)MathF.Round(b * 255f), 0, 255);
                        dp[p0 + 1] = (byte)Math.Clamp((int)MathF.Round(g * 255f), 0, 255);
                        dp[p0 + 2] = (byte)Math.Clamp((int)MathF.Round(r * 255f), 0, 255);
                        dp[p0 + 3] = 255;

                        float yN1 = Math.Clamp(((yRow[x + 1] >> shift) - yOff) / (float)ySpan, 0f, 1f);
                        HlgToSdr(yN1, cb, cr, out r, out g, out b);
                        int p1 = p0 + 4;
                        dp[p1] = (byte)Math.Clamp((int)MathF.Round(b * 255f), 0, 255);
                        dp[p1 + 1] = (byte)Math.Clamp((int)MathF.Round(g * 255f), 0, 255);
                        dp[p1 + 2] = (byte)Math.Clamp((int)MathF.Round(r * 255f), 0, 255);
                        dp[p1 + 3] = 255;
                    }
                }
            }
        });
    }

    /// <summary>
    /// HLG BT.2020 10 bit (P016/P010) → SDR BT.709 NV12 8 bit limited (Y 16..235, CbCr 16..240, sottocampionamento 2x2 medio).
    /// Usato per pubblicare sul FrameBus un NV12 realmente Rec.709 quando il flusso è HLG.
    /// </summary>
    public static unsafe void ConvertP016HlgToSdrNv12Into(byte[] p016, byte[] nv12, int width, int height, int bitDepth = 10)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0) return;
        int samples = width * height * 3 / 2;
        int nv12Len = width * height * 3 / 2;
        if (p016.Length < samples * 2 || nv12.Length < nv12Len) return;

        int bd = Math.Clamp(bitDepth, 9, 16);
        int shift = 16 - bd;
        int yOff = 16 << (bd - 8);
        int ySpan = 219 << (bd - 8);
        int cCenter = 1 << (bd - 1);
        int cSpan = 224 << (bd - 8);
        int ySamples = width * height;
        int chromaRows = height / 2;
        int bands = chromaRows < 32 ? 1 : Math.Clamp(Environment.ProcessorCount, 1, 16);

        Parallel.For(0, bands, band =>
        {
            int cyStart = band * chromaRows / bands;
            int cyEnd = (band + 1) * chromaRows / bands;
            fixed (byte* sb = p016)
            fixed (byte* d = nv12)
            {
                ushort* s = (ushort*)sb;
                for (int cy = cyStart; cy < cyEnd; cy++)
                {
                    int y0 = cy * 2, y1 = y0 + 1;
                    ushort* yRow0 = s + y0 * width;
                    ushort* yRow1 = s + y1 * width;
                    ushort* uvRow = s + ySamples + cy * width;
                    byte* dstY0 = d + y0 * width;
                    byte* dstY1 = d + y1 * width;
                    byte* dstUv = d + ySamples + cy * width;
                    for (int x = 0; x < width; x += 2)
                    {
                        float cb = ((uvRow[x] >> shift) - cCenter) / (float)cSpan;
                        float cr = ((uvRow[x + 1] >> shift) - cCenter) / (float)cSpan;
                        float rSum = 0f, gSum = 0f, bSum = 0f;

                        HlgToSdr(Math.Clamp(((yRow0[x] >> shift) - yOff) / (float)ySpan, 0f, 1f), cb, cr, out float r, out float g, out float b);
                        rSum += r; gSum += g; bSum += b;
                        float yl = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                        dstY0[x] = (byte)Math.Clamp((int)MathF.Round(16f + 219f * yl), 16, 235);

                        HlgToSdr(Math.Clamp(((yRow0[x + 1] >> shift) - yOff) / (float)ySpan, 0f, 1f), cb, cr, out r, out g, out b);
                        rSum += r; gSum += g; bSum += b;
                        yl = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                        dstY0[x + 1] = (byte)Math.Clamp((int)MathF.Round(16f + 219f * yl), 16, 235);

                        HlgToSdr(Math.Clamp(((yRow1[x] >> shift) - yOff) / (float)ySpan, 0f, 1f), cb, cr, out r, out g, out b);
                        rSum += r; gSum += g; bSum += b;
                        yl = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                        dstY1[x] = (byte)Math.Clamp((int)MathF.Round(16f + 219f * yl), 16, 235);

                        HlgToSdr(Math.Clamp(((yRow1[x + 1] >> shift) - yOff) / (float)ySpan, 0f, 1f), cb, cr, out r, out g, out b);
                        rSum += r; gSum += g; bSum += b;
                        yl = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                        dstY1[x + 1] = (byte)Math.Clamp((int)MathF.Round(16f + 219f * yl), 16, 235);

                        float avgR = rSum * 0.25f, avgG = gSum * 0.25f, avgB = bSum * 0.25f;
                        float yAvg = 0.2126f * avgR + 0.7152f * avgG + 0.0722f * avgB;
                        float cbSdr = (avgB - yAvg) / 1.8556f;
                        float crSdr = (avgR - yAvg) / 1.5748f;
                        dstUv[x] = (byte)Math.Clamp((int)MathF.Round(128f + 224f * cbSdr), 16, 240);
                        dstUv[x + 1] = (byte)Math.Clamp((int)MathF.Round(128f + 224f * crSdr), 16, 240);
                    }
                }
            }
        });
    }

    /// <summary>
    /// Fallback HLG 8 bit (NV12 HLG BT.2020 limited → NV12 SDR BT.709 limited). Stessa trasformazione del percorso 10 bit.
    /// </summary>
    public static unsafe void ConvertHlgBt2020Nv12ToSdrNv12Into(byte[] hlgNv12, byte[] sdrNv12, int width, int height)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0) return;
        int ySamples = width * height;
        int len = ySamples * 3 / 2;
        if (hlgNv12.Length < len || sdrNv12.Length < len) return;
        int chromaRows = height / 2;
        int bands = chromaRows < 32 ? 1 : Math.Clamp(Environment.ProcessorCount, 1, 16);
        Parallel.For(0, bands, band =>
        {
            int cyStart = band * chromaRows / bands;
            int cyEnd = (band + 1) * chromaRows / bands;
            fixed (byte* s = hlgNv12)
            fixed (byte* d = sdrNv12)
            {
                for (int cy = cyStart; cy < cyEnd; cy++)
                {
                    int y0 = cy * 2, y1 = y0 + 1;
                    byte* yRow0 = s + y0 * width;
                    byte* yRow1 = s + y1 * width;
                    byte* uvRow = s + ySamples + cy * width;
                    byte* dstY0 = d + y0 * width;
                    byte* dstY1 = d + y1 * width;
                    byte* dstUv = d + ySamples + cy * width;
                    for (int x = 0; x < width; x += 2)
                    {
                        float cb = (uvRow[x] - 128f) / 224f;
                        float cr = (uvRow[x + 1] - 128f) / 224f;
                        float rSum = 0f, gSum = 0f, bSum = 0f;

                        HlgToSdr(Math.Clamp((yRow0[x] - 16f) / 219f, 0f, 1f), cb, cr, out float r, out float g, out float b);
                        rSum += r; gSum += g; bSum += b;
                        dstY0[x] = (byte)Math.Clamp((int)MathF.Round(16f + 219f * (0.2126f * r + 0.7152f * g + 0.0722f * b)), 16, 235);

                        HlgToSdr(Math.Clamp((yRow0[x + 1] - 16f) / 219f, 0f, 1f), cb, cr, out r, out g, out b);
                        rSum += r; gSum += g; bSum += b;
                        dstY0[x + 1] = (byte)Math.Clamp((int)MathF.Round(16f + 219f * (0.2126f * r + 0.7152f * g + 0.0722f * b)), 16, 235);

                        HlgToSdr(Math.Clamp((yRow1[x] - 16f) / 219f, 0f, 1f), cb, cr, out r, out g, out b);
                        rSum += r; gSum += g; bSum += b;
                        dstY1[x] = (byte)Math.Clamp((int)MathF.Round(16f + 219f * (0.2126f * r + 0.7152f * g + 0.0722f * b)), 16, 235);

                        HlgToSdr(Math.Clamp((yRow1[x + 1] - 16f) / 219f, 0f, 1f), cb, cr, out r, out g, out b);
                        rSum += r; gSum += g; bSum += b;
                        dstY1[x + 1] = (byte)Math.Clamp((int)MathF.Round(16f + 219f * (0.2126f * r + 0.7152f * g + 0.0722f * b)), 16, 235);

                        float avgR = rSum * 0.25f, avgG = gSum * 0.25f, avgB = bSum * 0.25f;
                        float yAvg = 0.2126f * avgR + 0.7152f * avgG + 0.0722f * avgB;
                        dstUv[x] = (byte)Math.Clamp((int)MathF.Round(128f + 224f * ((avgB - yAvg) / 1.8556f)), 16, 240);
                        dstUv[x + 1] = (byte)Math.Clamp((int)MathF.Round(128f + 224f * ((avgR - yAvg) / 1.5748f)), 16, 240);
                    }
                }
            }
        });
    }

    /// <summary>
    /// Passata singola fusa HLG BT.2020 10 bit (P016/P010) → NV12 SDR BT.709 + BGRA32 SDR BT.709.
    /// Calcola HlgToSdr una sola volta per pixel dimezzando il costo CPU rispetto alle due conversioni separate.
    /// </summary>
    public static unsafe void ConvertP016HlgToSdrNv12AndBgraInto(
        byte[] p016,
        byte[] nv12,
        byte[] bgra,
        int width,
        int height,
        int bitDepth = 10,
        int dstPitch = 0)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0) return;
        int outPitch = dstPitch > 0 ? dstPitch : width * 4;
        int samples = width * height * 3 / 2;
        if (p016.Length < samples * 2 || nv12.Length < samples || bgra.Length < outPitch * height) return;

        int bd = Math.Clamp(bitDepth, 9, 16);
        int shift = 16 - bd;
        int yOff = 16 << (bd - 8);
        int ySpan = 219 << (bd - 8);
        int cCenter = 1 << (bd - 1);
        int cSpan = 224 << (bd - 8);
        float invYSpan = 1f / ySpan;
        float invCSpan = 1f / cSpan;
        int ySamples = width * height;
        int chromaRows = height / 2;
        int bands = chromaRows < 32 ? 1 : Math.Clamp(Environment.ProcessorCount, 1, 16);

        Parallel.For(0, bands, band =>
        {
            int cyStart = band * chromaRows / bands;
            int cyEnd = (band + 1) * chromaRows / bands;
            fixed (byte* sb = p016)
            fixed (byte* dn = nv12)
            fixed (byte* db = bgra)
            {
                ushort* s = (ushort*)sb;
                for (int cy = cyStart; cy < cyEnd; cy++)
                {
                    int y0 = cy * 2, y1 = y0 + 1;
                    ushort* yRow0 = s + y0 * width;
                    ushort* yRow1 = s + y1 * width;
                    ushort* uvRow = s + ySamples + cy * width;
                    byte* dstY0 = dn + y0 * width;
                    byte* dstY1 = dn + y1 * width;
                    byte* dstUv = dn + ySamples + cy * width;
                    byte* dstB0 = db + y0 * outPitch;
                    byte* dstB1 = db + y1 * outPitch;
                    for (int x = 0; x < width; x += 2)
                    {
                        float cb = ((uvRow[x] >> shift) - cCenter) * invCSpan;
                        float cr = ((uvRow[x + 1] >> shift) - cCenter) * invCSpan;
                        int p0 = x * 4;
                        int p1 = p0 + 4;

                        float yN = Math.Clamp(((yRow0[x] >> shift) - yOff) * invYSpan, 0f, 1f);
                        HlgToSdr(yN, cb, cr, out float r00, out float g00, out float b00);
                        dstB0[p0] = (byte)(int)(b00 * 255f + 0.5f);
                        dstB0[p0 + 1] = (byte)(int)(g00 * 255f + 0.5f);
                        dstB0[p0 + 2] = (byte)(int)(r00 * 255f + 0.5f);
                        dstB0[p0 + 3] = 255;
                        dstY0[x] = (byte)Math.Clamp((int)(16f + 219f * (0.2126f * r00 + 0.7152f * g00 + 0.0722f * b00) + 0.5f), 16, 235);

                        yN = Math.Clamp(((yRow0[x + 1] >> shift) - yOff) * invYSpan, 0f, 1f);
                        HlgToSdr(yN, cb, cr, out float r01, out float g01, out float b01);
                        dstB0[p1] = (byte)(int)(b01 * 255f + 0.5f);
                        dstB0[p1 + 1] = (byte)(int)(g01 * 255f + 0.5f);
                        dstB0[p1 + 2] = (byte)(int)(r01 * 255f + 0.5f);
                        dstB0[p1 + 3] = 255;
                        dstY0[x + 1] = (byte)Math.Clamp((int)(16f + 219f * (0.2126f * r01 + 0.7152f * g01 + 0.0722f * b01) + 0.5f), 16, 235);

                        yN = Math.Clamp(((yRow1[x] >> shift) - yOff) * invYSpan, 0f, 1f);
                        HlgToSdr(yN, cb, cr, out float r10, out float g10, out float b10);
                        dstB1[p0] = (byte)(int)(b10 * 255f + 0.5f);
                        dstB1[p0 + 1] = (byte)(int)(g10 * 255f + 0.5f);
                        dstB1[p0 + 2] = (byte)(int)(r10 * 255f + 0.5f);
                        dstB1[p0 + 3] = 255;
                        dstY1[x] = (byte)Math.Clamp((int)(16f + 219f * (0.2126f * r10 + 0.7152f * g10 + 0.0722f * b10) + 0.5f), 16, 235);

                        yN = Math.Clamp(((yRow1[x + 1] >> shift) - yOff) * invYSpan, 0f, 1f);
                        HlgToSdr(yN, cb, cr, out float r11, out float g11, out float b11);
                        dstB1[p1] = (byte)(int)(b11 * 255f + 0.5f);
                        dstB1[p1 + 1] = (byte)(int)(g11 * 255f + 0.5f);
                        dstB1[p1 + 2] = (byte)(int)(r11 * 255f + 0.5f);
                        dstB1[p1 + 3] = 255;
                        dstY1[x + 1] = (byte)Math.Clamp((int)(16f + 219f * (0.2126f * r11 + 0.7152f * g11 + 0.0722f * b11) + 0.5f), 16, 235);

                        float avgR = (r00 + r01 + r10 + r11) * 0.25f;
                        float avgG = (g00 + g01 + g10 + g11) * 0.25f;
                        float avgB = (b00 + b01 + b10 + b11) * 0.25f;
                        float yAvg = 0.2126f * avgR + 0.7152f * avgG + 0.0722f * avgB;
                        dstUv[x] = (byte)Math.Clamp((int)(128f + 224f * ((avgB - yAvg) * 0.53890925f) + 0.5f), 16, 240);
                        dstUv[x + 1] = (byte)Math.Clamp((int)(128f + 224f * ((avgR - yAvg) * 0.63500127f) + 0.5f), 16, 240);
                    }
                }
            }
        });
    }

    private static readonly float[] HlgInvLut = BuildHlgInvLut();
    private static readonly float[] Bt709OetfLut = BuildBt709OetfLut();

    private static float[] BuildHlgInvLut()
    {
        const int maxIdx = 1024;
        const float a = 0.17883277f;
        const float b = 0.28466892f;
        const float c = 0.55991073f;
        var lut = new float[maxIdx + 1];
        for (int i = 0; i <= maxIdx; i++)
        {
            float e = i / (float)maxIdx;
            lut[i] = e <= 0.5f ? (e * e) / 3.0f : (MathF.Exp((e - c) / a) + b) / 12.0f;
        }
        return lut;
    }

    private static float[] BuildBt709OetfLut()
    {
        const int maxIdx = 4096;
        var lut = new float[maxIdx + 1];
        for (int i = 0; i <= maxIdx; i++)
        {
            float v = i / (float)maxIdx;
            lut[i] = v < 0.018f ? 4.5f * v : 1.099f * MathF.Pow(v, 0.45f) - 0.099f;
        }
        return lut;
    }

    private static void HlgToSdr(float yN, float cb, float cr, out float r, out float g, out float b)
    {
        float rHlg = Math.Clamp(yN + 1.4746f * cr, 0f, 1f);
        float gHlg = Math.Clamp(yN - 0.16455f * cb - 0.57135f * cr, 0f, 1f);
        float bHlg = Math.Clamp(yN + 1.8814f * cb, 0f, 1f);

        float rL = HlgInverseOetf(rHlg);
        float gL = HlgInverseOetf(gHlg);
        float bL = HlgInverseOetf(bHlg);

        float r709 = 1.6605f * rL - 0.5876f * gL - 0.0728f * bL;
        float g709 = -0.1246f * rL + 1.1329f * gL - 0.0083f * bL;
        float b709 = -0.0182f * rL - 0.1006f * gL + 1.1187f * bL;

        r = Bt709Oetf(ToneMapSoft(r709));
        g = Bt709Oetf(ToneMapSoft(g709));
        b = Bt709Oetf(ToneMapSoft(b709));
    }

    private static float HlgInverseOetf(float e)
    {
        float pos = Math.Clamp(e, 0f, 1f) * 1024f;
        int idx = (int)pos;
        if (idx >= 1024) return HlgInvLut[1024];
        float frac = pos - idx;
        float v0 = HlgInvLut[idx];
        return v0 + (HlgInvLut[idx + 1] - v0) * frac;
    }

    private static float ToneMapSoft(float linear)
    {
        if (linear <= 0f) return 0f;
        // Scale scene-referred HLG midpoint (0.0833 ~ 75% HLG SDR white)
        float x = linear * 1.6f;
        return x / (1f + 0.6f * x);
    }

    private static float Bt709Oetf(float l)
    {
        float pos = Math.Clamp(l, 0f, 1f) * 4096f;
        int idx = (int)pos;
        if (idx >= 4096) return Bt709OetfLut[4096];
        float frac = pos - idx;
        float v0 = Bt709OetfLut[idx];
        return v0 + (Bt709OetfLut[idx + 1] - v0) * frac;
    }

    public static byte[] ConvertApvToBgra32(DecodedApvFrame frame)
    {
        int w = frame.Width;
        int h = frame.Height;
        if (frame.Planes.Length < 3)
            throw new InvalidDataException("Frame APV privo di 3 piani Y/U/V.");
        byte[] bgra = new byte[w * h * 4];

        bool is10Bit = frame.BitDepth > 8;
        int shift = is10Bit ? (frame.BitDepth - 8) : 0;
        byte[] yPlane = frame.Planes[0];
        byte[] uPlane = frame.Planes[1];
        byte[] vPlane = frame.Planes[2];
        int yStride = frame.Strides[0];
        int uStride = frame.Strides[1];
        int vStride = frame.Strides[2];
        int cw = frame.PlaneWidths[1];
        int ch = frame.PlaneHeights[1];

        for (int y = 0; y < h; y++)
        {
            int cy = (y * ch) / h;
            for (int x = 0; x < w; x++)
            {
                int cx = (x * cw) / w;
                int yVal, uVal, vVal;
                if (is10Bit)
                {
                    yVal = BitConverter.ToUInt16(yPlane, y * yStride + x * 2) >> shift;
                    uVal = BitConverter.ToUInt16(uPlane, cy * uStride + cx * 2) >> shift;
                    vVal = BitConverter.ToUInt16(vPlane, cy * vStride + cx * 2) >> shift;
                }
                else
                {
                    yVal = yPlane[y * yStride + x];
                    uVal = uPlane[cy * uStride + cx];
                    vVal = vPlane[cy * vStride + cx];
                }

                int c = Math.Max(0, yVal - 16);
                int cb = uVal - 128;
                int cr = vVal - 128;
                int r = (298 * c + 409 * cr + 128) >> 8;
                int g = (298 * c - 100 * cb - 208 * cr + 128) >> 8;
                int b = (298 * c + 516 * cb + 128) >> 8;

                int p = (y * w + x) * 4;
                bgra[p] = (byte)Math.Clamp(b, 0, 255);
                bgra[p + 1] = (byte)Math.Clamp(g, 0, 255);
                bgra[p + 2] = (byte)Math.Clamp(r, 0, 255);
                bgra[p + 3] = 255;
            }
        }
        return bgra;
    }

    public static byte[] ConvertApvToNv12(DecodedApvFrame frame)
    {
        int w = frame.Width;
        int h = frame.Height;
        if (frame.Planes.Length < 3)
            throw new InvalidDataException("Frame APV privo di 3 piani Y/U/V.");
        byte[] nv12 = new byte[w * h * 3 / 2];

        bool is10Bit = frame.BitDepth > 8;
        int shift = is10Bit ? (frame.BitDepth - 8) : 0;
        byte[] yPlane = frame.Planes[0];
        byte[] uPlane = frame.Planes[1];
        byte[] vPlane = frame.Planes[2];
        int yStride = frame.Strides[0];
        int uStride = frame.Strides[1];
        int vStride = frame.Strides[2];
        int cw = frame.PlaneWidths[1];
        int ch = frame.PlaneHeights[1];

        for (int y = 0; y < h; y++)
        {
            int dstRow = y * w;
            for (int x = 0; x < w; x++)
            {
                nv12[dstRow + x] = is10Bit
                    ? (byte)Math.Clamp(BitConverter.ToUInt16(yPlane, y * yStride + x * 2) >> shift, 0, 255)
                    : yPlane[y * yStride + x];
            }
        }

        int uvOffset = w * h;
        for (int y = 0; y < h / 2; y++)
        {
            int cy = (y * 2 * ch) / h;
            int dstRow = uvOffset + y * w;
            for (int x = 0; x < w / 2; x++)
            {
                int cx = (x * 2 * cw) / w;
                byte u = is10Bit
                    ? (byte)Math.Clamp(BitConverter.ToUInt16(uPlane, cy * uStride + cx * 2) >> shift, 0, 255)
                    : uPlane[cy * uStride + cx];
                byte v = is10Bit
                    ? (byte)Math.Clamp(BitConverter.ToUInt16(vPlane, cy * vStride + cx * 2) >> shift, 0, 255)
                    : vPlane[cy * vStride + cx];
                nv12[dstRow + x * 2] = u;
                nv12[dstRow + x * 2 + 1] = v;
            }
        }
        return nv12;
    }

    private void CleanupNvdec()
    {
        if (_parser != 0)
        {
            try { NvdecCuvidInterop.cuvidDestroyVideoParser(_parser); } catch { }
            _parser = 0;
        }
        if (_decoder != 0)
        {
            try { NvdecCuvidInterop.cuvidDestroyDecoder(_decoder); } catch { }
            _decoder = 0;
        }
        if (_ctxLock != 0)
        {
            try { NvdecCuvidInterop.cuvidCtxLockDestroy(_ctxLock); } catch { }
            _ctxLock = 0;
        }
        if (_cudaCtx != 0)
        {
            try { NvdecCuvidInterop.cuCtxDestroy_v2(_cudaCtx); } catch { }
            _cudaCtx = 0;
        }
        if (_selfHandle.IsAllocated)
        {
            _selfHandle.Free();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            CleanupNvdec();
            _swScale.Dispose();
            _initialized = false;
        }
    }
}
