// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Diagnostics;

namespace Voce.Audio;

public sealed record OpusConfig(
    int SampleRateHz = 48_000,
    int Channels = 1,
    int BitrateBps = 500_000,
    int FrameDurationMs = 10,
    int Complexity = 10,
    bool UseCbr = true,
    bool UseDtx = false)
{
    public int FrameSizePerChannel => SampleRateHz * FrameDurationMs / 1000; // 480 @ 48 kHz, 10 ms
    public int TargetBytesPerFrame => BitrateBps * FrameDurationMs / 8000; // 625 byte @ 500 kbps, 10 ms
}

public sealed unsafe class OpusAudioEncoder : IDisposable
{
    private nint _handle;
    private readonly OpusConfig _config;
    private readonly int _lookaheadSamples;
    private bool _disposed;

    public OpusConfig Config => _config;
    public int LookaheadSamples => _lookaheadSamples;
    public double LookaheadMs => _lookaheadSamples * 1000.0 / _config.SampleRateHz;
    public double LastEncodeMs { get; private set; }
    public double LastEffectiveKbps { get; private set; }

    public OpusAudioEncoder(OpusConfig? config = null)
    {
        _config = config ?? new OpusConfig();
        _handle = OpusNative.opus_encoder_create(
            _config.SampleRateHz,
            _config.Channels,
            OpusNative.OPUS_APPLICATION_AUDIO,
            out int err);

        if (_handle == 0 || err != OpusNative.OPUS_OK)
            throw new InvalidOperationException($"Errore creazione encoder Opus: {err}");

        Check(OpusNative.opus_encoder_ctl(_handle, OpusNative.OPUS_SET_BITRATE_REQUEST, _config.BitrateBps), "OPUS_SET_BITRATE");
        Check(OpusNative.opus_encoder_ctl(_handle, OpusNative.OPUS_SET_VBR_REQUEST, _config.UseCbr ? 0 : 1), "OPUS_SET_VBR");
        Check(OpusNative.opus_encoder_ctl(_handle, OpusNative.OPUS_SET_COMPLEXITY_REQUEST, _config.Complexity), "OPUS_SET_COMPLEXITY");
        Check(OpusNative.opus_encoder_ctl(_handle, OpusNative.OPUS_SET_BANDWIDTH_REQUEST, OpusNative.OPUS_BANDWIDTH_FULLBAND), "OPUS_SET_BANDWIDTH");
        Check(OpusNative.opus_encoder_ctl(_handle, OpusNative.OPUS_SET_DTX_REQUEST, _config.UseDtx ? 1 : 0), "OPUS_SET_DTX");

        Check(OpusNative.opus_encoder_ctl(_handle, OpusNative.OPUS_GET_LOOKAHEAD_REQUEST, out _lookaheadSamples), "OPUS_GET_LOOKAHEAD");
    }

    public int GetConfiguredBitrateBps()
    {
        Check(OpusNative.opus_encoder_ctl(_handle, OpusNative.OPUS_GET_BITRATE_REQUEST, out int br), "OPUS_GET_BITRATE");
        return br;
    }

    public int EncodeFloat(ReadOnlySpan<float> interleavedPcm, Span<byte> outPacket)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int frameSize = _config.FrameSizePerChannel;
        if (interleavedPcm.Length < frameSize * _config.Channels)
            throw new ArgumentException($"Buffer PCM troppo corto: attesi {frameSize * _config.Channels} float.");

        long t0 = Stopwatch.GetTimestamp();
        int written;
        fixed (float* pcmPtr = interleavedPcm)
        fixed (byte* dstPtr = outPacket)
        {
            written = OpusNative.opus_encode_float(_handle, pcmPtr, frameSize, dstPtr, outPacket.Length);
        }
        LastEncodeMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        if (written < 0)
            throw new InvalidOperationException($"opus_encode_float fallito: {written}");

        LastEffectiveKbps = (written * 8.0) / (_config.FrameDurationMs / 1000.0) / 1000.0;
        return written;
    }

    private static void Check(int ret, string op)
    {
        if (ret != OpusNative.OPUS_OK)
            throw new InvalidOperationException($"{op} fallito (codice {ret}).");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_handle != 0)
        {
            OpusNative.opus_encoder_destroy(_handle);
            _handle = 0;
        }
    }
}

public sealed unsafe class OpusAudioDecoder : IDisposable
{
    private nint _handle;
    private readonly int _sampleRateHz;
    private readonly int _channels;
    private readonly int _frameSizePerChannel;
    private bool _disposed;

    public int SampleRateHz => _sampleRateHz;
    public int Channels => _channels;
    public int FrameSizePerChannel => _frameSizePerChannel;
    public double LastDecodeMs { get; private set; }
    public double LastEffectiveKbps { get; private set; }
    public long DecodedPackets { get; private set; }
    public long PlcPackets { get; private set; }

    public OpusAudioDecoder(int sampleRateHz = 48_000, int channels = 1, int frameDurationMs = 10)
    {
        _sampleRateHz = sampleRateHz;
        _channels = channels;
        _frameSizePerChannel = sampleRateHz * frameDurationMs / 1000;
        _handle = OpusNative.opus_decoder_create(sampleRateHz, channels, out int err);
        if (_handle == 0 || err != OpusNative.OPUS_OK)
            throw new InvalidOperationException($"Errore creazione decoder Opus: {err}");
    }

    public int DecodeFloat(ReadOnlySpan<byte> packet, Span<float> outInterleavedPcm)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long t0 = Stopwatch.GetTimestamp();
        int decoded;
        fixed (float* pcmPtr = outInterleavedPcm)
        {
            if (packet.IsEmpty)
            {
                decoded = OpusNative.opus_decode_float(_handle, null, 0, pcmPtr, _frameSizePerChannel, 0);
                PlcPackets++;
            }
            else
            {
                fixed (byte* srcPtr = packet)
                {
                    decoded = OpusNative.opus_decode_float(_handle, srcPtr, packet.Length, pcmPtr, _frameSizePerChannel, 0);
                }
                LastEffectiveKbps = (packet.Length * 8.0) / ((_frameSizePerChannel / (double)_sampleRateHz)) / 1000.0;
                DecodedPackets++;
            }
        }
        LastDecodeMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        if (decoded < 0)
            throw new InvalidOperationException($"opus_decode_float fallito: {decoded}");
        return decoded;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_handle != 0)
        {
            OpusNative.opus_decoder_destroy(_handle);
            _handle = 0;
        }
    }
}
