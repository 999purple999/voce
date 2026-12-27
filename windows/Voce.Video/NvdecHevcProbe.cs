// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Runtime.InteropServices;

namespace Voce.Video;

public sealed record HardwareDecoderInfo(
    string Name,
    bool IsHardwareAccelerated,
    bool IsNvidiaNvdec,
    string CodecMime,
    string StatusMessageIt);

/// <summary>
/// Verifica separatamente:
///  1) Backend primario NVIDIA NVDEC (nvcuda.dll + nvcuvid.dll) con nome reale della GPU.
///  2) Enumerazione Media Foundation MFT (distinguendo S_OK con 0 candidati da errore reale).
/// </summary>
public static class NvdecHevcProbe
{
    private static readonly Guid MFT_CATEGORY_VIDEO_DECODER = new("d6c02d4b-6833-45b4-971a-05a4b04bab91");
    private static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00AA00389B71");
    private static readonly Guid MFVideoFormat_HEVC = new("43564548-0000-0010-8000-00AA00389B71");
    private const uint MFT_ENUM_FLAG_HARDWARE = 0x00000004;
    private const uint MFT_ENUM_FLAG_ASYNCMFT = 0x00000002;
    private const uint MFT_ENUM_FLAG_SORTANDFILTER = 0x00000040;

    [StructLayout(LayoutKind.Sequential)]
    private struct MFT_REGISTER_TYPE_INFO
    {
        public Guid guidMajorType;
        public Guid guidSubtype;
    }

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(uint version, uint dwFlags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFTEnumEx(
        Guid guidCategory,
        uint flags,
        ref MFT_REGISTER_TYPE_INFO pInputType,
        nint pOutputType,
        out nint pppMFTActivate,
        out uint pnumMFTActivate);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoTaskMemFree(nint pv);

    public static HardwareDecoderInfo ProbeHevcMain10Decoder()
    {
        // 1) Backend primario: NVIDIA NVDEC diretto
        try
        {
            if (NvdecCuvidInterop.cuInit(0) == NvdecCuvidInterop.CUDA_SUCCESS &&
                NvdecCuvidInterop.cuDeviceGet(out int dev, 0) == NvdecCuvidInterop.CUDA_SUCCESS)
            {
                string gpu = NvdecCuvidInterop.GetDeviceName(dev);
                return new HardwareDecoderInfo(
                    Name: $"NVIDIA NVDEC ({gpu})",
                    IsHardwareAccelerated: true,
                    IsNvidiaNvdec: true,
                    CodecMime: "video/hevc",
                    StatusMessageIt: $"Backend primario NVDEC pronto su {gpu} (Main 10 P016 / Main NV12).");
            }
        }
        catch
        {
            // Se CUDA/NVDEC non è presente, prosegui con verifica MFT
        }

        // 2) Verifica Media Foundation MFT
        try
        {
            const uint MF_VERSION = 0x00020070;
            int hrInit = MFStartup(MF_VERSION, 0);
            if (hrInit < 0)
            {
                return new HardwareDecoderInfo("Nessuno", false, false, "video/hevc", $"MFStartup fallito (0x{hrInit:X8}).");
            }

            var inType = new MFT_REGISTER_TYPE_INFO
            {
                guidMajorType = MFMediaType_Video,
                guidSubtype = MFVideoFormat_HEVC
            };

            uint flags = MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_ASYNCMFT | MFT_ENUM_FLAG_SORTANDFILTER;
            int hr = MFTEnumEx(MFT_CATEGORY_VIDEO_DECODER, flags, ref inType, 0, out nint ppAct, out uint count);
            if (hr >= 0 && count > 0 && ppAct != 0)
            {
                try
                {
                    for (uint i = 0; i < count; i++)
                    {
                        nint unk = Marshal.ReadIntPtr(ppAct, (int)(i * IntPtr.Size));
                        if (unk != 0) Marshal.Release(unk);
                    }
                    return new HardwareDecoderInfo(
                        Name: "Hardware HEVC MFT (Media Foundation)",
                        IsHardwareAccelerated: true,
                        IsNvidiaNvdec: false,
                        CodecMime: "video/hevc",
                        StatusMessageIt: $"Rilevati {count} decoder MFT hardware HEVC in Media Foundation (non verificato come NVDEC).");
                }
                finally
                {
                    CoTaskMemFree(ppAct);
                }
            }

            string msg = hr >= 0 && count == 0
                ? "Nessun decoder MFT compatibile rilevato (S_OK, 0 candidati)."
                : $"Enumerazione MFT fallita (hr=0x{hr:X8}).";
            return new HardwareDecoderInfo("Non rilevato", false, false, "video/hevc", msg);
        }
        catch (Exception ex)
        {
            return new HardwareDecoderInfo("Errore", false, false, "video/hevc", $"Errore probe decoder HEVC: {ex.Message}");
        }
    }
}
