// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace Voce.VirtualCamera;

public enum FrameBusReadStatus : uint
{
    Ok = 0,
    Empty = 1,
    Offline = 2,
    BufferTooSmall = 3,
    FormatMismatch = 4,
    Timeout = 5
}

public enum VirtualCameraState : uint
{
    Offline = 0,
    Live = 1,
    Paused = 2,
    SignalLost = 3
}

public enum VirtualCameraPixelFormat : uint
{
    Nv12Rec709 = 0,
    P010 = 1
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct CameraFrameHeader
{
    public uint Magic; // 0x5643414D ("VCAM")
    public uint Version;
    public uint Epoch;
    public uint Width;
    public uint Height;
    public uint Stride;
    public VirtualCameraPixelFormat Format;
    public VirtualCameraState State;
    public ulong FrameId;
    public long Pts100Ns;
    public long PublishedQpcTicks;
    public int DataLength;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct ConsumerTelemetryBlock
{
    public long ReadCount;
    public long UniqueFrames;
    public long DuplicateFrames;
    public long FallbackFrames;
    public long LastReadQpcTicks;
    public uint Width;
    public uint Height;
    public uint Upscaled; // 1 se il producer invia risoluzione minore del formato negoziato
    public double Fps;
    public int ConsumerPid;
    public uint LastEpoch;
    public ulong LastFrameId;
}

/// <summary>
/// Ring buffer lock-free double-buffered con seqlock su memoria condivisa.
/// - Percorso di default cross-session (Session 1 utente <-> Session 0 FrameServer LOCAL SERVICE):
///   C:\ProgramData\VOCE Studio\Bus\voce_framebus_v1.shm
/// - Mantiene compatibilita con mappe nominate Local\ / Global\ per test isolati.
/// - Zero Mutex globali bloccanti, zero tearing, nessuna memoria stantia dopo Stop.
/// - Include blocco telemetria consumer per misurare fps unici, duplicati e fallback realmente letti da OBS/FrameServer.
/// </summary>
public sealed unsafe class SharedCameraFrameBus : IDisposable
{
    public const string DefaultSharedBusFilePath = @"C:\ProgramData\VOCE Studio\Bus\voce_framebus_v1.shm";
    public const string FallbackLocalMapName = @"Local\VoceCameraFrameBus_v1";

    public const uint MagicCode = 0x5643414D;
    public const uint SchemaVersion = 2;
    public const int MaxPayloadBytes = 3840 * 2160 * 3; // fino a 4K NV12/P010
    public const int HeaderSize = 64;
    private const int ControlOffset = 0;
    private const int TelemetryOffset = 256;
    private const int SlotsBaseOffset = 4096;
    private const int SlotHeaderOffset = 16; // seqlock (8 byte) + allineamento
    private const int SlotDataOffset = 128;
    private static readonly int SlotStride = SlotDataOffset + MaxPayloadBytes;
    public static readonly long TotalMappedSize = SlotsBaseOffset + 2L * SlotStride;

    private readonly string _mapName;
    private readonly FileStream? _fileStream;
    private readonly MemoryMappedFile _mmf;
    private readonly MemoryMappedViewAccessor _accessor;
    private bool _disposed;

    public string MapName => _mapName;
    public bool IsCrossSessionFileBacked { get; }
    public string? InitError { get; }

    public SharedCameraFrameBus(string mapName = DefaultSharedBusFilePath)
    {
        bool isNamedMap = mapName.StartsWith(@"Local\", StringComparison.OrdinalIgnoreCase) ||
                          mapName.StartsWith(@"Global\", StringComparison.OrdinalIgnoreCase);

        if (!isNamedMap)
        {
            try
            {
                string? dir = Path.GetDirectoryName(mapName);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                _fileStream = new FileStream(
                    mapName,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.ReadWrite | FileShare.Delete);
                if (_fileStream.Length < TotalMappedSize)
                {
                    _fileStream.SetLength(TotalMappedSize);
                }
                _mmf = MemoryMappedFile.CreateFromFile(
                    _fileStream,
                    null,
                    TotalMappedSize,
                    MemoryMappedFileAccess.ReadWrite,
                    HandleInheritability.None,
                    leaveOpen: false);
                _accessor = _mmf.CreateViewAccessor(0, TotalMappedSize, MemoryMappedFileAccess.ReadWrite);
                _mapName = mapName;
                IsCrossSessionFileBacked = true;
                EnsureControlHeaderInitialized();
                return;
            }
            catch (Exception ex)
            {
                InitError = ex.Message;
                _fileStream?.Dispose();
                _fileStream = null;
                mapName = FallbackLocalMapName;
            }
        }

        _mapName = mapName;
        _mmf = MemoryMappedFile.CreateOrOpen(mapName, TotalMappedSize, MemoryMappedFileAccess.ReadWrite);
        _accessor = _mmf.CreateViewAccessor(0, TotalMappedSize, MemoryMappedFileAccess.ReadWrite);
        IsCrossSessionFileBacked = false;
        EnsureControlHeaderInitialized();
    }

    private void EnsureControlHeaderInitialized()
    {
        byte* basePtr = null;
        _accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref basePtr);
        try
        {
            uint magic = Volatile.Read(ref *(uint*)(basePtr + ControlOffset));
            uint ver = Volatile.Read(ref *(uint*)(basePtr + ControlOffset + 4));
            if (magic != MagicCode || ver != SchemaVersion)
            {
                Volatile.Write(ref *(uint*)(basePtr + ControlOffset + 4), SchemaVersion);
                Volatile.Write(ref *(int*)(basePtr + ControlOffset + 8), 0); // activeSlot
                Volatile.Write(ref *(long*)(basePtr + ControlOffset + 16), 0L); // globalPublishSeq
                Thread.MemoryBarrier();
                Volatile.Write(ref *(uint*)(basePtr + ControlOffset), MagicCode);
            }
        }
        finally
        {
            _accessor.SafeMemoryMappedViewHandle.ReleasePointer();
        }
    }

    public void PublishFrame(
        uint epoch,
        uint width,
        uint height,
        uint stride,
        VirtualCameraPixelFormat format,
        VirtualCameraState state,
        ulong frameId,
        long pts100Ns,
        ReadOnlySpan<byte> payload)
    {
        if (_disposed) return;
        if (payload.Length > MaxPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(payload), "Payload frame oltre il limite 4K del bus.");

        byte* basePtr = null;
        _accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref basePtr);
        try
        {
            int curSlot = Volatile.Read(ref *(int*)(basePtr + ControlOffset + 8));
            int targetSlot = curSlot == 0 ? 1 : 0;
            byte* slotPtr = basePtr + SlotsBaseOffset + (long)targetSlot * SlotStride;
            long* seqPtr = (long*)slotPtr;

            long prevSeq = Volatile.Read(ref *seqPtr);
            long oddSeq = (prevSeq & 1L) == 0L ? prevSeq + 1L : prevSeq + 2L;
            Volatile.Write(ref *seqPtr, oddSeq);
            Thread.MemoryBarrier();

            var hdr = new CameraFrameHeader
            {
                Magic = MagicCode,
                Version = SchemaVersion,
                Epoch = epoch,
                Width = width,
                Height = height,
                Stride = stride,
                Format = format,
                State = state,
                FrameId = frameId,
                Pts100Ns = pts100Ns,
                PublishedQpcTicks = Stopwatch.GetTimestamp(),
                DataLength = payload.Length
            };
            *(CameraFrameHeader*)(slotPtr + SlotHeaderOffset) = hdr;

            if (!payload.IsEmpty)
            {
                payload.CopyTo(new Span<byte>(slotPtr + SlotDataOffset, payload.Length));
            }

            Thread.MemoryBarrier();
            Volatile.Write(ref *seqPtr, oddSeq + 1L);
            Thread.MemoryBarrier();
            Volatile.Write(ref *(int*)(basePtr + ControlOffset + 8), targetSlot);
            Interlocked.Increment(ref *(long*)(basePtr + ControlOffset + 16));
        }
        finally
        {
            _accessor.SafeMemoryMappedViewHandle.ReleasePointer();
        }
    }

    public void PublishOfflineNeutral(uint epoch)
    {
        PublishFrame(epoch, 1920, 1080, 1920, VirtualCameraPixelFormat.Nv12Rec709, VirtualCameraState.Offline, 0, 0, ReadOnlySpan<byte>.Empty);
    }

    /// <summary>
    /// Legge solo l'header dello slot attivo (64 byte, lock-free con seqlock) senza copiare il payload da 12 MB.
    /// Usato da RequestSample per svegliare immediatamente la consegna appena arriva un nuovo FrameId/Epoch.
    /// </summary>
    public FrameBusReadStatus TryPeekLatestHeader(out CameraFrameHeader header)
    {
        header = default;
        if (_disposed) return FrameBusReadStatus.Empty;

        byte* basePtr = null;
        _accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref basePtr);
        try
        {
            uint magic = Volatile.Read(ref *(uint*)(basePtr + ControlOffset));
            uint ver = Volatile.Read(ref *(uint*)(basePtr + ControlOffset + 4));
            if (magic != MagicCode || ver != SchemaVersion) return FrameBusReadStatus.Empty;

            for (int attempt = 0; attempt < 3; attempt++)
            {
                int slot = Volatile.Read(ref *(int*)(basePtr + ControlOffset + 8));
                if (slot != 0 && slot != 1) slot = 0;
                if (attempt == 2) slot = 1 - slot;

                byte* slotPtr = basePtr + SlotsBaseOffset + (long)slot * SlotStride;
                long* seqPtr = (long*)slotPtr;

                long seq1 = Volatile.Read(ref *seqPtr);
                if ((seq1 & 1L) != 0L) continue;
                if (seq1 == 0L) return FrameBusReadStatus.Empty;
                Thread.MemoryBarrier();

                CameraFrameHeader localHdr = *(CameraFrameHeader*)(slotPtr + SlotHeaderOffset);
                Thread.MemoryBarrier();
                long seq2 = Volatile.Read(ref *seqPtr);
                if (seq2 != seq1) continue;

                header = localHdr;
                if (localHdr.Magic != MagicCode || localHdr.Version != SchemaVersion) return FrameBusReadStatus.Empty;
                if (localHdr.State != VirtualCameraState.Live) return FrameBusReadStatus.Offline;
                return FrameBusReadStatus.Ok;
            }
            return FrameBusReadStatus.Timeout;
        }
        finally
        {
            _accessor.SafeMemoryMappedViewHandle.ReleasePointer();
        }
    }

    public FrameBusReadStatus TryReadFrameDetailed(out CameraFrameHeader header, byte[] destination, out int bytesRead)
    {
        header = default;
        bytesRead = 0;
        if (_disposed) return FrameBusReadStatus.Empty;

        byte* basePtr = null;
        _accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref basePtr);
        try
        {
            uint magic = Volatile.Read(ref *(uint*)(basePtr + ControlOffset));
            uint ver = Volatile.Read(ref *(uint*)(basePtr + ControlOffset + 4));
            if (magic != MagicCode || ver != SchemaVersion) return FrameBusReadStatus.Empty;

            for (int attempt = 0; attempt < 4; attempt++)
            {
                int slot = Volatile.Read(ref *(int*)(basePtr + ControlOffset + 8));
                if (slot != 0 && slot != 1) slot = 0;
                if (attempt >= 2) slot = 1 - slot;

                byte* slotPtr = basePtr + SlotsBaseOffset + (long)slot * SlotStride;
                long* seqPtr = (long*)slotPtr;

                long seq1 = Volatile.Read(ref *seqPtr);
                if ((seq1 & 1L) != 0L) continue;
                if (seq1 == 0L) return FrameBusReadStatus.Empty;
                Thread.MemoryBarrier();

                CameraFrameHeader localHdr = *(CameraFrameHeader*)(slotPtr + SlotHeaderOffset);
                if (localHdr.Magic != MagicCode || localHdr.Version != SchemaVersion)
                {
                    long seqCheck = Volatile.Read(ref *seqPtr);
                    if (seqCheck != seq1) continue;
                    return FrameBusReadStatus.Empty;
                }
                if (localHdr.State != VirtualCameraState.Live)
                {
                    long seqCheck = Volatile.Read(ref *seqPtr);
                    if (seqCheck != seq1) continue;
                    header = localHdr;
                    return FrameBusReadStatus.Offline;
                }
                if (localHdr.DataLength <= 0 || localHdr.DataLength > MaxPayloadBytes)
                {
                    long seqCheck = Volatile.Read(ref *seqPtr);
                    if (seqCheck != seq1) continue;
                    return FrameBusReadStatus.Empty;
                }
                if (localHdr.DataLength > destination.Length)
                {
                    header = localHdr;
                    return FrameBusReadStatus.BufferTooSmall;
                }

                new ReadOnlySpan<byte>(slotPtr + SlotDataOffset, localHdr.DataLength).CopyTo(destination.AsSpan(0, localHdr.DataLength));
                Thread.MemoryBarrier();
                long seq2 = Volatile.Read(ref *seqPtr);
                if (seq2 == seq1)
                {
                    header = localHdr;
                    bytesRead = localHdr.DataLength;
                    return FrameBusReadStatus.Ok;
                }
            }
            return FrameBusReadStatus.Timeout;
        }
        finally
        {
            _accessor.SafeMemoryMappedViewHandle.ReleasePointer();
        }
    }

    public bool TryReadFrame(out CameraFrameHeader header, byte[] destination, out int bytesRead)
    {
        var status = TryReadFrameDetailed(out header, destination, out bytesRead);
        return status == FrameBusReadStatus.Ok || status == FrameBusReadStatus.Offline;
    }

    public void UpdateConsumerTelemetry(in ConsumerTelemetryBlock stats)
    {
        if (_disposed) return;
        byte* basePtr = null;
        _accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref basePtr);
        try
        {
            *(ConsumerTelemetryBlock*)(basePtr + TelemetryOffset) = stats;
        }
        finally
        {
            _accessor.SafeMemoryMappedViewHandle.ReleasePointer();
        }
    }

    public ConsumerTelemetryBlock ReadConsumerTelemetry()
    {
        if (_disposed) return default;
        byte* basePtr = null;
        _accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref basePtr);
        try
        {
            return *(ConsumerTelemetryBlock*)(basePtr + TelemetryOffset);
        }
        finally
        {
            _accessor.SafeMemoryMappedViewHandle.ReleasePointer();
        }
    }

    /// <summary>
    /// Genera un pattern NV12 sintetico numerato per la Prova #3 (multi-consumer senza telecamera reale).
    /// </summary>
    public static byte[] GenerateNumberedNv12Pattern(int width, int height, ulong frameNumber)
    {
        int ySize = width * height;
        int uvSize = ySize / 2;
        byte[] nv12 = new byte[ySize + uvSize];

        // Fondo #12080A approssimato in YUV limited
        byte baseY = 20;
        Array.Fill(nv12, baseY, 0, ySize);
        Array.Fill(nv12, (byte)128, ySize, uvSize);

        // Barra mobile proporzionale al frameNumber per verifica unicita
        int barX = (int)((frameNumber * 12) % (ulong)Math.Max(1, width - 32));
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = barX; x < barX + 32 && x < width; x++)
            {
                nv12[row + x] = 190;
            }
        }
        // Codifica i primi 8 byte della riga 0 col frameNumber per verifica deterministica consumer
        BitConverter.TryWriteBytes(nv12.AsSpan(0, 8), frameNumber);
        return nv12;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _accessor.Dispose();
        _mmf.Dispose();
        _fileStream?.Dispose();
    }
}
