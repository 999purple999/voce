// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Buffers;
using System.Buffers.Binary;

namespace Voce.Transport;

public sealed record ReassembledVideoFrame(
    uint Epoch,
    ulong FrameId,
    long CaptureNs,
    bool IsKeyFrame,
    bool IsHdrHlg10,
    byte[] AccessUnitBytes);

/// <summary>
/// Riassemblatore video RTP/SRTP con pool limitato (Sezione F.2/F.3).
/// Header big-endian 32 byte identico a VideoRtpPacketizer.kt:
///   version(u8=1), flags(u8), epoch(u32), frameId(u64), captureNs(u64), totalBytes(u32), offset(u32), length(u16).
/// Scarta frammenti duplicati, sovrapposti, fuori limite o di epoca obsoleta. Mai decodifica frame incompleti.
/// </summary>
public sealed class VideoRtpReassembler : IDisposable
{
    public const int HeaderBytes = 32;
    public const byte ProtocolVersion = 1;
    public const byte FlagKeyframe = 0x01;
    public const byte FlagEndOfFrame = 0x02;
    public const byte FlagHdrHlg10 = 0x04;

    public const int PtOpusAudio = 111;
    public const int PtApvVideo = 97;
    public const int PtHevcVideo = 98;

    private readonly int _maxFrameBytes;
    private readonly int _maxInFlightFrames;
    private readonly Dictionary<ulong, FrameSlot> _inFlight = new();
    private uint _currentEpoch;

    public long CompleteFrames { get; private set; }
    public long IncompleteFramesDropped { get; private set; }
    public long DuplicateFragmentsDropped { get; private set; }
    public long InvalidFragmentsDropped { get; private set; }

    private sealed class FrameSlot : IDisposable
    {
        public byte[] Buffer;
        public int TotalBytes;
        public int ReceivedBytes;
        public long CaptureNs;
        public bool IsKeyFrame;
        public bool IsHdrHlg10;
        public HashSet<int> SeenOffsets = new();

        public FrameSlot(int totalBytes, long captureNs, bool isKey, bool isHdr)
        {
            TotalBytes = totalBytes;
            Buffer = ArrayPool<byte>.Shared.Rent(totalBytes);
            CaptureNs = captureNs;
            IsKeyFrame = isKey;
            IsHdrHlg10 = isHdr;
        }

        public void Dispose()
        {
            if (Buffer.Length > 0)
            {
                ArrayPool<byte>.Shared.Return(Buffer);
                Buffer = Array.Empty<byte>();
            }
        }
    }

    public VideoRtpReassembler(int maxFrameBytes = 4 * 1024 * 1024, int maxInFlightFrames = 4)
    {
        _maxFrameBytes = maxFrameBytes;
        _maxInFlightFrames = maxInFlightFrames;
    }

    public static byte[][] FragmentForTest(uint epoch, ulong frameId, long captureNs, ReadOnlySpan<byte> au, bool isKey, bool isHdr, int maxFrag = 1120)
    {
        var list = new List<byte[]>();
        int offset = 0;
        while (offset < au.Length)
        {
            int len = Math.Min(maxFrag, au.Length - offset);
            bool last = (offset + len) == au.Length;
            byte flags = 0;
            if (isKey) flags |= FlagKeyframe;
            if (last) flags |= FlagEndOfFrame;
            if (isHdr) flags |= FlagHdrHlg10;

            byte[] pkt = new byte[HeaderBytes + len];
            pkt[0] = ProtocolVersion;
            pkt[1] = flags;
            BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(2, 4), epoch);
            BinaryPrimitives.WriteUInt64BigEndian(pkt.AsSpan(6, 8), frameId);
            BinaryPrimitives.WriteInt64BigEndian(pkt.AsSpan(14, 8), captureNs);
            BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(22, 4), (uint)au.Length);
            BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(26, 4), (uint)offset);
            BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(30, 2), (ushort)len);
            au.Slice(offset, len).CopyTo(pkt.AsSpan(HeaderBytes, len));
            list.Add(pkt);
            offset += len;
        }
        return list.ToArray();
    }

    public ReassembledVideoFrame? ProcessFragment(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < HeaderBytes || packet[0] != ProtocolVersion)
        {
            InvalidFragmentsDropped++;
            return null;
        }

        byte flags = packet[1];
        uint epoch = BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(2, 4));
        ulong frameId = BinaryPrimitives.ReadUInt64BigEndian(packet.Slice(6, 8));
        long captureNs = BinaryPrimitives.ReadInt64BigEndian(packet.Slice(14, 8));
        uint totalBytesU = BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(22, 4));
        uint offsetU = BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(26, 4));
        ushort len = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(30, 2));

        // Valida dimensioni prima di allocare
        if (totalBytesU == 0 || totalBytesU > (uint)_maxFrameBytes ||
            offsetU + len > totalBytesU ||
            HeaderBytes + len != packet.Length)
        {
            InvalidFragmentsDropped++;
            return null;
        }

        if (epoch < _currentEpoch)
        {
            InvalidFragmentsDropped++;
            return null;
        }
        if (epoch > _currentEpoch)
        {
            Reset();
            _currentEpoch = epoch;
        }

        if (!_inFlight.TryGetValue(frameId, out var slot))
        {
            if (_inFlight.Count >= _maxInFlightFrames)
            {
                ulong oldest = _inFlight.Keys.Min();
                _inFlight[oldest].Dispose();
                _inFlight.Remove(oldest);
                IncompleteFramesDropped++;
            }
            slot = new FrameSlot((int)totalBytesU, captureNs, (flags & FlagKeyframe) != 0, (flags & FlagHdrHlg10) != 0);
            _inFlight[frameId] = slot;
        }

        if (!slot.SeenOffsets.Add((int)offsetU))
        {
            DuplicateFragmentsDropped++;
            return null;
        }

        packet.Slice(HeaderBytes, len).CopyTo(slot.Buffer.AsSpan((int)offsetU, len));
        slot.ReceivedBytes += len;

        if (slot.ReceivedBytes == slot.TotalBytes)
        {
            byte[] outBytes = new byte[slot.TotalBytes];
            Buffer.BlockCopy(slot.Buffer, 0, outBytes, 0, slot.TotalBytes);
            var completed = new ReassembledVideoFrame(epoch, frameId, slot.CaptureNs, slot.IsKeyFrame, slot.IsHdrHlg10, outBytes);
            slot.Dispose();
            _inFlight.Remove(frameId);
            CompleteFrames++;
            return completed;
        }

        return null;
    }

    public void Reset()
    {
        foreach (var s in _inFlight.Values) s.Dispose();
        _inFlight.Clear();
    }

    public void Dispose() => Reset();
}
