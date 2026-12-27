// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Runtime.InteropServices;
using System.Text;

namespace Voce.Video;

/// <summary>
/// Interop minimo Windows x64 (LLP64) per CUDA Driver API (nvcuda.dll) e NVIDIA Video Codec SDK (nvcuvid.dll).
/// Nota ABI Windows x64 (LLP64): `unsigned long` è uint (4 byte), mentre `size_t`, `CUdeviceptr` e puntatori sono 8 byte.
/// </summary>
internal static unsafe class NvdecCuvidInterop
{
    public const int CUDA_SUCCESS = 0;

    // cudaVideoCodec
    public const int cudaVideoCodec_HEVC = 8;

    // cudaVideoChromaFormat
    public const int cudaVideoChromaFormat_420 = 1;

    // cudaVideoSurfaceFormat
    public const int cudaVideoSurfaceFormat_NV12 = 0;
    public const int cudaVideoSurfaceFormat_P016 = 1;

    // cudaVideoDeinterlaceMode
    public const int cudaVideoDeinterlaceMode_Weave = 0;

    // cudaVideoCreateFlags
    public const uint cudaVideoCreate_PreferCUVID = 0x01;

    // CUvideopacketflags
    public const uint CUVID_PKT_ENDOFSTREAM = 0x01;
    public const uint CUVID_PKT_TIMESTAMP = 0x02;
    public const uint CUVID_PKT_ENDOFPICTURE = 0x08;

    // CUmemorytype
    public const int CU_MEMORYTYPE_HOST = 1;
    public const int CU_MEMORYTYPE_DEVICE = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct ShortRect
    {
        public short left;
        public short top;
        public short right;
        public short bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct IntRect
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FrameRate
    {
        public uint numerator;
        public uint denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DisplayAspectRatio
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CUVIDEOFORMAT
    {
        public int codec;
        public FrameRate frame_rate;
        public byte progressive_sequence;
        public byte bit_depth_luma_minus8;
        public byte bit_depth_chroma_minus8;
        public byte min_num_decode_surfaces;
        public uint coded_width;
        public uint coded_height;
        public IntRect display_area;
        public int chroma_format;
        public uint bitrate;
        public DisplayAspectRatio display_aspect_ratio;
        public fixed byte video_signal_description[8];
        public uint seqhdr_data_length;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CUVIDDECODECREATEINFO
    {
        public uint ulWidth;
        public uint ulHeight;
        public uint ulNumDecodeSurfaces;
        public int CodecType;
        public int ChromaFormat;
        public uint ulCreationFlags;
        public uint bitDepthMinus8;
        public uint ulIntraDecodeOnly;
        public uint ulMaxWidth;
        public uint ulMaxHeight;
        public uint Reserved1;
        public ShortRect display_area;
        public int OutputFormat;
        public int DeinterlaceMode;
        public uint ulTargetWidth;
        public uint ulTargetHeight;
        public uint ulNumOutputSurfaces;
        public nint vidLock;
        public ShortRect target_rect;
        public uint enableHistogram;
        public fixed ulong Reserved2[4];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CUVIDPARSERPARAMS
    {
        public int CodecType;
        public uint ulMaxNumDecodeSurfaces;
        public uint ulClockRate;
        public uint ulErrorThreshold;
        public uint ulMaxDisplayDelay;
        public uint bAnnexb; // bit 0 = bAnnexb
        public fixed uint uReserved1[4];
        public nint pUserData;
        public nint pfnSequenceCallback;
        public nint pfnDecodePicture;
        public nint pfnDisplayPicture;
        public nint pfnGetOperatingPoint;
        public nint pfnGetSEIMsg;
        public fixed ulong pvReserved2[5];
        public nint pExtVideoInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CUVIDSOURCEDATAPACKET
    {
        public uint flags;
        public uint payload_size;
        public nint payload;
        public long timestamp;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CUVIDPARSERDISPINFO
    {
        public int picture_index;
        public int progressive_frame;
        public int top_field_first;
        public int repeat_first_field;
        public long timestamp;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CUVIDPROCPARAMS
    {
        public int progressive_frame;
        public int second_field;
        public int top_field_first;
        public int unpaired_field;
        public uint reserved_flags;
        public uint reserved_zero;
        public ulong raw_input_dptr;
        public uint raw_input_pitch;
        public uint raw_input_format;
        public ulong raw_output_dptr;
        public uint raw_output_pitch;
        public uint Reserved1;
        public nint output_stream;
        public fixed uint Reserved[46];
        public nint histogram_dptr;
        public nint Reserved2;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CUDA_MEMCPY2D
    {
        public nuint srcXInBytes;
        public nuint srcY;
        public int srcMemoryType;
        public nint srcHost;
        public ulong srcDevice;
        public nint srcArray;
        public nuint srcPitch;

        public nuint dstXInBytes;
        public nuint dstY;
        public int dstMemoryType;
        public nint dstHost;
        public ulong dstDevice;
        public nint dstArray;
        public nuint dstPitch;

        public nuint WidthInBytes;
        public nuint Height;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int PfnVideoSequence(nint pUserData, CUVIDEOFORMAT* pVideoFormat);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int PfnVideoDecode(nint pUserData, nint pPicParams);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int PfnVideoDisplay(nint pUserData, CUVIDPARSERDISPINFO* pDispInfo);

    [DllImport("nvcuda.dll", ExactSpelling = true)]
    public static extern int cuInit(uint flags);

    [DllImport("nvcuda.dll", ExactSpelling = true)]
    public static extern int cuDeviceGet(out int device, int ordinal);

    [DllImport("nvcuda.dll", ExactSpelling = true)]
    public static extern int cuDeviceGetName(byte[] name, int len, int dev);

    [DllImport("nvcuda.dll", ExactSpelling = true)]
    public static extern int cuCtxCreate_v2(out nint pctx, uint flags, int dev);

    [DllImport("nvcuda.dll", ExactSpelling = true)]
    public static extern int cuCtxDestroy_v2(nint ctx);

    [DllImport("nvcuda.dll", ExactSpelling = true)]
    public static extern int cuCtxPushCurrent_v2(nint ctx);

    [DllImport("nvcuda.dll", ExactSpelling = true)]
    public static extern int cuCtxPopCurrent_v2(out nint pctx);

    [DllImport("nvcuda.dll", ExactSpelling = true)]
    public static extern int cuMemcpy2D_v2(ref CUDA_MEMCPY2D pCopy);

    [DllImport("nvcuvid.dll", ExactSpelling = true)]
    public static extern int cuvidCtxLockCreate(out nint pLock, nint ctx);

    [DllImport("nvcuvid.dll", ExactSpelling = true)]
    public static extern int cuvidCtxLockDestroy(nint lck);

    [DllImport("nvcuvid.dll", ExactSpelling = true)]
    public static extern int cuvidCreateVideoParser(out nint pObj, ref CUVIDPARSERPARAMS pParams);

    [DllImport("nvcuvid.dll", ExactSpelling = true)]
    public static extern int cuvidDestroyVideoParser(nint obj);

    [DllImport("nvcuvid.dll", ExactSpelling = true)]
    public static extern int cuvidParseVideoData(nint obj, ref CUVIDSOURCEDATAPACKET pPacket);

    [DllImport("nvcuvid.dll", ExactSpelling = true)]
    public static extern int cuvidCreateDecoder(out nint phDecoder, ref CUVIDDECODECREATEINFO pdci);

    [DllImport("nvcuvid.dll", ExactSpelling = true)]
    public static extern int cuvidDestroyDecoder(nint hDecoder);

    [DllImport("nvcuvid.dll", ExactSpelling = true)]
    public static extern int cuvidDecodePicture(nint hDecoder, nint pPicParams);

    [DllImport("nvcuvid.dll", ExactSpelling = true)]
    public static extern int cuvidMapVideoFrame64(
        nint hDecoder,
        int nPicIdx,
        out ulong pDevPtr,
        out uint pPitch,
        ref CUVIDPROCPARAMS pVPP);

    [DllImport("nvcuvid.dll", ExactSpelling = true)]
    public static extern int cuvidUnmapVideoFrame64(nint hDecoder, ulong devPtr);

    public static string GetDeviceName(int dev)
    {
        byte[] buf = new byte[256];
        if (cuDeviceGetName(buf, buf.Length, dev) != CUDA_SUCCESS) return $"CUDA Device #{dev}";
        int nul = Array.IndexOf(buf, (byte)0);
        return Encoding.ASCII.GetString(buf, 0, nul >= 0 ? nul : buf.Length).Trim();
    }
}
