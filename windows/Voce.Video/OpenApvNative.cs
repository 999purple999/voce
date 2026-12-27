// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Runtime.InteropServices;

namespace Voce.Video;

/// <summary>
/// Binding P/Invoke fedele ad inc/oapv.h (OpenAPV v1.1.4.0, commit c1d5c27c43b38345d9caa4fab23fb77384ec5179, BSD-3-Clause).
/// </summary>
public static unsafe class OpenApvNative
{
    private const string DllName = "oapv.dll";

    public const int OAPV_OK = 0;
    public const int OAPV_MAX_CC = 4;
    public const int OAPV_BLK_D = 64;
    public const int OAPV_MAX_NUM_FRAMES = 16;
    public const int OAPV_CDESC_THREADS_AUTO = 0;

    public const int OAPV_CF_UNKNOWN = 0;
    public const int OAPV_CF_YCBCR400 = 10;
    public const int OAPV_CF_YCBCR420 = 11;
    public const int OAPV_CF_YCBCR422 = 12;
    public const int OAPV_CF_YCBCR444 = 13;
    public const int OAPV_CF_YCBCR4444 = 14;
    public const int OAPV_CF_PLANAR2 = 20;

    public const int OAPV_PBU_TYPE_PRIMARY_FRAME = 1;

    public static int CsSet(int format, int bitDepth, int endian) => ((endian & 1) << 14) | ((bitDepth & 0x3F) << 8) | (format & 0xFF);
    public static int CsGetFormat(int cs) => cs & 0xFF;
    public static int CsGetBitDepth(int cs) => (cs >> 8) & 0x3F;
    public static int CsGetByteDepth(int cs) => (CsGetBitDepth(cs) + 7) >> 3;

    public static readonly int OAPV_CS_YCBCR422_10LE = CsSet(OAPV_CF_YCBCR422, 10, 0);
    public static readonly int OAPV_CS_P210 = CsSet(OAPV_CF_PLANAR2, 10, 0);

    public static bool Succeeded(int ret) => ret >= OAPV_OK;

    [StructLayout(LayoutKind.Sequential)]
    public struct OapvImgb
    {
        public int Cs;
        public int Np;
        public fixed int W[OAPV_MAX_CC];
        public fixed int H[OAPV_MAX_CC];
        public fixed int X[OAPV_MAX_CC];
        public fixed int Y[OAPV_MAX_CC];
        public fixed int S[OAPV_MAX_CC];
        public fixed int E[OAPV_MAX_CC];
        public fixed ulong A[OAPV_MAX_CC]; // void* a[4]
        public fixed byte Hash[OAPV_MAX_CC * 16];
        public fixed long Ts[4];
        public fixed int Ndata[4];
        public fixed ulong Pdata[4]; // void* pdata[4]
        public fixed int Aw[OAPV_MAX_CC];
        public fixed int Ah[OAPV_MAX_CC];
        public fixed int Padl[OAPV_MAX_CC];
        public fixed int Padr[OAPV_MAX_CC];
        public fixed int Padu[OAPV_MAX_CC];
        public fixed int Padb[OAPV_MAX_CC];
        public fixed ulong Baddr[OAPV_MAX_CC]; // void* baddr[4]
        public fixed int Bsize[OAPV_MAX_CC];
        public int Refcnt;
        public nint Addref;
        public nint Getref;
        public nint Release;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OapvFrm
    {
        public OapvImgb* Imgb;
        public int PbuType;
        public int GroupId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OapvFrms
    {
        public int NumFrms;
        // 16 * sizeof(OapvFrm) = 16 * 16 = 256 byte (64-bit aligned)
        public OapvFrm Frm0;
        public OapvFrm Frm1;
        public OapvFrm Frm2;
        public OapvFrm Frm3;
        public OapvFrm Frm4;
        public OapvFrm Frm5;
        public OapvFrm Frm6;
        public OapvFrm Frm7;
        public OapvFrm Frm8;
        public OapvFrm Frm9;
        public OapvFrm Frm10;
        public OapvFrm Frm11;
        public OapvFrm Frm12;
        public OapvFrm Frm13;
        public OapvFrm Frm14;
        public OapvFrm Frm15;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OapvBitb
    {
        public void* Addr;
        public void* Pddr;
        public int Bsize;
        public int Ssize;
        public int Err;
        public fixed int Ndata[4];
        public fixed ulong Pdata[4];
        public fixed long Ts[4];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OapvFrmInfo
    {
        public int W;
        public int H;
        public int Cs;
        public int PbuType;
        public int GroupId;
        public int ProfileIdc;
        public int LevelIdc;
        public int BandIdc;
        public int ChromaFormatIdc;
        public int BitDepth;
        public int CaptureTimeDistance;
        public int UseCompanding;
        public int UseQMatrix;
        public fixed byte QMatrix[OAPV_MAX_CC * OAPV_BLK_D];
        public int ColorDescriptionPresentFlag;
        public byte ColorPrimaries;
        public byte TransferCharacteristics;
        public byte MatrixCoefficients;
        public int FullRangeFlag;
        public int TileWidthInMbs;
        public int TileHeightInMbs;
        public int TileCols;
        public int TileRows;
        public int NumTiles;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OapvAuInfo
    {
        public int NumFrms;
        // 16 * OapvFrmInfo — usiamo buffer inline fisso tramite InlineArray in .NET 10
        public FrmInfoArray FrmInfo;

        [System.Runtime.CompilerServices.InlineArray(OAPV_MAX_NUM_FRAMES)]
        public struct FrmInfoArray
        {
            private OapvFrmInfo _element0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OapvdCdesc
    {
        public int Threads;
        public nint OpsMem; // const oapv_ops_mem_t*
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OapvdStat
    {
        public int Read;
        public OapvAuInfo Aui;
        public fixed int FrmSize[OAPV_MAX_NUM_FRAMES];
    }

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint oapv_version(out uint verNum);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint oapvd_create(ref OapvdCdesc cdesc, out int err);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void oapvd_delete(nint did);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int oapvd_info(void* au, int auSize, out OapvAuInfo aui);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int oapvd_decode(nint did, ref OapvBitb bitb, ref OapvFrms ofrms, nint mid, out OapvdStat stat);

    public static string GetVersionString()
    {
        nint ptr = oapv_version(out _);
        return Marshal.PtrToStringAnsi(ptr) ?? "unknown";
    }
}
