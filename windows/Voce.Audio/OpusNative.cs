// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Runtime.InteropServices;

namespace Voce.Audio;

/// <summary>
/// Binding P/Invoke ufficiale Xiph libopus v1.5.2 (opus.dll, BSD-3-Clause).
/// </summary>
public static unsafe class OpusNative
{
    private const string DllName = "opus.dll";

    public const int OPUS_OK = 0;
    public const int OPUS_APPLICATION_AUDIO = 2049;
    public const int OPUS_BANDWIDTH_FULLBAND = 1105;

    public const int OPUS_SET_BITRATE_REQUEST = 4002;
    public const int OPUS_GET_BITRATE_REQUEST = 4003;
    public const int OPUS_SET_VBR_REQUEST = 4006;
    public const int OPUS_SET_BANDWIDTH_REQUEST = 4008;
    public const int OPUS_SET_COMPLEXITY_REQUEST = 4010;
    public const int OPUS_SET_DTX_REQUEST = 4016;
    public const int OPUS_GET_LOOKAHEAD_REQUEST = 4027;
    public const int OPUS_SET_SIGNAL_REQUEST = 4024;
    public const int OPUS_AUTO = -1000;

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint opus_get_version_string();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint opus_encoder_create(int fs, int channels, int application, out int error);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int opus_encode_float(nint st, float* pcm, int frameSize, byte* data, int maxDataBytes);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int opus_encoder_ctl(nint st, int request, int value);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int opus_encoder_ctl(nint st, int request, out int value);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void opus_encoder_destroy(nint st);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint opus_decoder_create(int fs, int channels, out int error);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int opus_decode_float(nint st, byte* data, int len, float* pcm, int frameSize, int decodeFec);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int opus_decoder_ctl(nint st, int request, out int value);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void opus_decoder_destroy(nint st);

    public static string GetVersionString()
    {
        nint ptr = opus_get_version_string();
        return Marshal.PtrToStringAnsi(ptr) ?? "unknown";
    }
}
