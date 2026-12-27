// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using Voce.Transport;
using Voce.Video;
using Voce.VirtualCamera;
using Voce.VirtualCamera.Source;
using Xunit;

namespace Voce.Tests;

public sealed class Rc6RegressionTests
{
    [Fact]
    public void VideoIngestionQueue_DetectsExactOverflow_AndEnforcesByteAndAgeLimits()
    {
        long now = 1000;
        long overflowCallbacks = 0;
        var q = new VideoIngestionQueue(
            maxPackets: 2048,
            maxBytes: 4 * 1024 * 1024,
            maxAgeMs: 120,
            clockMsProvider: () => now,
            onOverflowDetected: _ => Interlocked.Increment(ref overflowCallbacks));

        int accepted = 0;
        int rejected = 0;
        byte[] small = [0x26, 0x01, 0x01];
        for (int i = 0; i < 2049; i++)
        {
            var evt = new VideoRtpPacketEvent(RtpPacket.PayloadTypeHevc, (ushort)i, (uint)i, i, true, small);
            if (q.TryEnqueue(1, evt)) accepted++;
            else rejected++;
        }

        Assert.Equal(2048, accepted);
        Assert.Equal(1, rejected);
        Assert.Equal(1, q.QueueOverflows);
        Assert.Equal(1, overflowCallbacks);
        Assert.True(q.ConsumePendingOverflow(1));

        // Scadenza eta ms
        now += 150;
        Assert.False(q.TryDequeue(out _));
        Assert.Equal(2048, q.StaleAgeDrops);
        Assert.True(q.ConsumePendingOverflow(1));

        // Limite byte
        var byteQ = new VideoIngestionQueue(maxPackets: 100, maxBytes: 2048, maxAgeMs: 500);
        byte[] chunk = new byte[1200];
        Assert.True(byteQ.TryEnqueue(1, new VideoRtpPacketEvent(98, 1, 1, 1, false, chunk)));
        Assert.False(byteQ.TryEnqueue(1, new VideoRtpPacketEvent(98, 2, 1, 1, true, chunk)));
        Assert.Equal(1, byteQ.QueueOverflows);

        // Isolamento generazione
        byteQ.InvalidateGeneration(2);
        Assert.False(byteQ.TryEnqueue(1, new VideoRtpPacketEvent(98, 3, 2, 2, true, small)));
        Assert.Equal(1, byteQ.StaleGenerationDrops);
    }

    [Fact]
    public void HevcDepacketizer_DeliversAllThreeOutOfOrderAus_10_12_11()
    {
        var dep = new HevcRtpDepacketizer();
        byte[] idr = [0x26, 0x01, 0x01];
        byte[] p = [0x02, 0x01, 0x01];

        var got = new List<uint>();
        dep.ProcessPacket(10, 10, true, 10, idr, au => got.Add(au.RtpTimestamp));
        dep.ProcessPacket(12, 12, true, 12, p, au => got.Add(au.RtpTimestamp));
        dep.ProcessPacket(11, 11, true, 11, p, au => got.Add(au.RtpTimestamp));

        Assert.Equal([10u, 11u, 12u], got);
        Assert.Equal(3, dep.CompleteAccessUnits);
        Assert.Equal(0, dep.SeqGaps);
        Assert.Equal(0, dep.DuplicatesDropped);
        Assert.False(dep.NeedsIdr);
    }

    [Fact]
    public void HevcDepacketizer_DropsBufferedDuplicateWithoutBreakingReorderWindow_10_12_12_11()
    {
        var dep = new HevcRtpDepacketizer();
        byte[] idr = [0x26, 0x01, 0x01];
        byte[] p = [0x02, 0x01, 0x01];

        var got = new List<uint>();
        dep.ProcessPacket(10, 10, true, 10, idr, au => got.Add(au.RtpTimestamp));
        dep.ProcessPacket(12, 12, true, 12, p, au => got.Add(au.RtpTimestamp));
        dep.ProcessPacket(12, 12, true, 12, p, au => got.Add(au.RtpTimestamp)); // duplicato gia bufferizzato
        dep.ProcessPacket(11, 11, true, 11, p, au => got.Add(au.RtpTimestamp));

        Assert.Equal([10u, 11u, 12u], got);
        Assert.Equal(3, dep.CompleteAccessUnits);
        Assert.Equal(0, dep.SeqGaps);
        Assert.Equal(1, dep.DuplicatesDropped);
        Assert.False(dep.NeedsIdr);
    }

    [Fact]
    public void HevcDepacketizer_ExpiresReorderWindowOnMonotonicClockTimeout_WithoutNewPackets()
    {
        long now = 1000;
        var dep = new HevcRtpDepacketizer(reorderTimeoutMs: 40, clockMsProvider: () => now);
        byte[] idr = [0x26, 0x01, 0x01];
        byte[] p = [0x02, 0x01, 0x01];

        var got = new List<uint>();
        dep.ProcessPacket(10, 10, true, 10, idr, au => got.Add(au.RtpTimestamp));
        dep.ProcessPacket(12, 12, true, 12, p, au => got.Add(au.RtpTimestamp));

        Assert.Equal([10u], got);
        Assert.True(dep.HasPendingReorder);

        now += 45;
        dep.FlushExpiredReorder(au => got.Add(au.RtpTimestamp));

        Assert.False(dep.HasPendingReorder);
        Assert.Equal(1, dep.SeqGaps);
        Assert.Equal(1, dep.ReorderTimeouts);
        Assert.True(dep.NeedsIdr);
        Assert.True(dep.IsDiscardingUntilIdr);
    }

    [Fact]
    public void HevcDepacketizer_RejectsIllegalFuStartAndEndBothSet_AndPFrameAfterReset()
    {
        var dep = new HevcRtpDepacketizer();
        byte[] illegalFu = [0x62, 0x01, 0xD3, 0x11]; // S=1, E=1, type=19
        var au1 = dep.ProcessPacket(1, 1, true, 1, illegalFu);
        Assert.Null(au1);
        Assert.True(dep.NeedsIdr);

        dep.Reset();
        Assert.True(dep.NeedsIdr);
        byte[] p = [0x02, 0x01, 0x01];
        var au2 = dep.ProcessPacket(3, 3, true, 3, p);
        Assert.Null(au2);
        Assert.True(dep.NeedsIdr);
        Assert.True(dep.IsDiscardingUntilIdr);
    }

    [Fact]
    public void HevcDepacketizer_RejectsFragmentedIdrTailAfterIntraFrameGap()
    {
        var dep = new HevcRtpDepacketizer();
        byte[] fuStart = [0x62, 0x01, 0x80 | 19, 1, 2, 3];
        byte[] fuEnd = [0x62, 0x01, 0x40 | 19, 4, 5, 6];
        byte[] idrComplete = [0x26, 0x01, 9, 9];

        // Inizia IDR (seq 1, ts 90000), salta seq 2..15, arriva solo la coda dell'IDR (seq 16, stesso ts 90000)
        Assert.Null(dep.ProcessPacket(1, 90000, false, 100, fuStart));
        Assert.Null(dep.ProcessPacket(16, 90000, true, 100, fuEnd));
        Assert.True(dep.NeedsIdr);

        // Un nuovo IDR completo su timestamp successivo recupera la pipeline
        var recovered = dep.ProcessPacket(17, 91500, true, 200, idrComplete);
        Assert.NotNull(recovered);
        Assert.True(recovered!.IsKeyFrame);
        Assert.False(dep.NeedsIdr);
    }

    [Fact]
    public void ColorBars_Bt709Limited_ManagedMatchesReferenceAndLibSwScale()
    {
        // Barre BT.709 limited-range (Y 16..235, Cb/Cr 16..240)
        var bars = new (string Name, byte Y, byte U, byte V, byte R, byte G, byte B)[]
        {
            ("Black",   16,  128, 128,   0,   0,   0),
            ("White",   235, 128, 128, 255, 255, 255),
            ("Gray",    126, 128, 128, 128, 128, 128),
            ("Red",     63,  102, 240, 255,   0,   0),
            ("Green",   173,  42,  26,   0, 255,   0),
            ("Blue",    32,  240, 118,   0,   0, 255),
            ("Yellow",  219,  16, 138, 255, 255,   0),
            ("Cyan",    188, 154,  16,   0, 255, 255),
            ("Magenta", 79,  214, 230, 255,   0, 255),
        };

        const int w = 64, h = 64;
        using var sw = new LibSwScaleConverter();
        foreach (var bar in bars)
        {
            byte[] nv12 = new byte[w * h * 3 / 2];
            Array.Fill(nv12, bar.Y, 0, w * h);
            for (int i = w * h; i < nv12.Length; i += 2)
            {
                nv12[i] = bar.U;
                nv12[i + 1] = bar.V;
            }

            byte[] bgraManaged = new byte[w * h * 4];
            HevcHardwareDecoder.ConvertNv12ToBgra32Into(nv12, bgraManaged, w, h, VideoColorMatrix.Bt709Limited, isFullRange: false);
            Assert.InRange(Math.Abs(bgraManaged[0] - bar.B), 0, 3);
            Assert.InRange(Math.Abs(bgraManaged[1] - bar.G), 0, 3);
            Assert.InRange(Math.Abs(bgraManaged[2] - bar.R), 0, 3);

            if (sw.IsAvailable)
            {
                byte[] bgraSw = new byte[w * h * 4];
                Assert.True(sw.TryConvertNv12ToBgra32(nv12, bgraSw, w, h, VideoColorMatrix.Bt709Limited, isFullRange: false));
                Assert.InRange(Math.Abs(bgraSw[0] - bar.B), 0, 4);
                Assert.InRange(Math.Abs(bgraSw[1] - bar.G), 0, 4);
                Assert.InRange(Math.Abs(bgraSw[2] - bar.R), 0, 4);
            }
        }
    }

    [Fact]
    public void HlgBt2020_ToSdrBt709_ProducesFiniteMonotonicOutput()
    {
        const int w = 16, h = 16;
        byte[] nv12 = new byte[w * h * 3 / 2];
        Array.Fill(nv12, (byte)128, w * h, w * h / 2);

        byte prevY = 0;
        byte[] bgra = new byte[w * h * 4];
        foreach (byte y in new byte[] { 16, 64, 128, 190, 235 })
        {
            Array.Fill(nv12, y, 0, w * h);
            HevcHardwareDecoder.ConvertHlgBt2020Nv12ToSdrBgra32Into(nv12, bgra, w, h);
            byte outG = bgra[1];
            Assert.True(outG >= prevY, $"HLG->SDR non monotono: y={y} outG={outG} < prev={prevY}");
            prevY = outG;
        }
    }

    [Fact]
    public void VirtualCameraSource_SdkConstants_AndFileBackedLockFreeBus_Work()
    {
        // Costanti verificate direttamente su Windows SDK 10.0.26100.0 mfobjects.h e mfidl.h
        Assert.Equal(201u, VoceCameraMediaSource.ME_SOURCE_STARTED);
        Assert.Equal(202u, VoceCameraMediaSource.ME_STREAM_STARTED);
        Assert.Equal(205u, VoceCameraMediaSource.ME_NEW_STREAM);
        Assert.Equal(206u, VoceCameraMediaSource.ME_UPDATED_STREAM);
        Assert.Equal(207u, VoceCameraMediaSource.ME_SOURCE_STOPPED);
        Assert.Equal(208u, VoceCameraMediaSource.ME_STREAM_STOPPED);
        Assert.Equal(209u, VoceCameraMediaSource.ME_SOURCE_PAUSED);
        Assert.Equal(210u, VoceCameraMediaSource.ME_STREAM_PAUSED);
        Assert.Equal(213u, VoceCameraMediaSource.ME_MEDIA_SAMPLE);

        string tempBus = Path.Combine(Path.GetTempPath(), $"voce_bus_rc6_{Guid.NewGuid():N}.shm");
        try
        {
            using var writer = new SharedCameraFrameBus(tempBus);
            using var reader = new SharedCameraFrameBus(tempBus);
            Assert.True(writer.IsCrossSessionFileBacked);
            Assert.True(reader.IsCrossSessionFileBacked);

            byte[] px = SharedCameraFrameBus.GenerateNumberedNv12Pattern(64, 64, 42);
            writer.PublishFrame(1, 64, 64, 64, VirtualCameraPixelFormat.Nv12Rec709, VirtualCameraState.Live, 42, 1000, px);

            byte[] dst = new byte[px.Length];
            Assert.Equal(FrameBusReadStatus.Ok, reader.TryReadFrameDetailed(out var hdr, dst, out int read));
            Assert.Equal(px.Length, read);
            Assert.Equal(42UL, hdr.FrameId);
            Assert.Equal(42UL, BitConverter.ToUInt64(dst, 0));

            reader.UpdateConsumerTelemetry(new ConsumerTelemetryBlock
            {
                ReadCount = 10,
                UniqueFrames = 8,
                DuplicateFrames = 2,
                FallbackFrames = 0,
                Width = 1920,
                Height = 1080,
                Fps = 59.9
            });
            var tel = writer.ReadConsumerTelemetry();
            Assert.Equal(10, tel.ReadCount);
            Assert.Equal(8, tel.UniqueFrames);
            Assert.Equal(2, tel.DuplicateFrames);

            // TryPeekLatestHeader verifica lettura rapida header senza copia payload
            Assert.Equal(FrameBusReadStatus.Ok, reader.TryPeekLatestHeader(out var peek));
            Assert.Equal(42UL, peek.FrameId);
            Assert.Equal(VirtualCameraState.Live, peek.State);
        }
        finally
        {
            if (File.Exists(tempBus)) File.Delete(tempBus);
        }
    }

    [Fact]
    public async Task VideoIngestionQueue_IntegratedSlowConsumer_RecoversCleanlyAndIsolatesGeneration()
    {
        var q = new VideoIngestionQueue(maxPackets: 32, maxBytes: 256 * 1024, maxAgeMs: 500);
        var dep = new HevcRtpDepacketizer();
        byte[] idr = [0x26, 0x01, 0x10];
        byte[] p = [0x02, 0x01, 0x20];
        long gen = 1;
        long consumed = 0;

        var consumer = Task.Run(async () =>
        {
            while (consumed < 10 || q.QueueDepthPackets > 0)
            {
                if (!q.TryDequeue(out var item))
                {
                    await Task.Delay(5);
                    continue;
                }
                if (q.ConsumePendingOverflow(Volatile.Read(ref gen)))
                {
                    dep.MarkQueueOverflow();
                }
                dep.ProcessPacket(item.Packet.SequenceNumber, item.Packet.Timestamp, item.Packet.Marker, item.Packet.CaptureNs, item.Packet.Payload, _ => { });
                consumed++;
                await Task.Delay(2);
            }
        });

        for (int i = 0; i < 64; i++)
        {
            q.TryEnqueue(1, new VideoRtpPacketEvent(98, (ushort)i, (uint)i, i, true, i == 0 || i == 63 ? idr : p));
        }

        // Attendi almeno un piccolo drenaggio, poi invalida generazione (simula Stop/cambio rete)
        await Task.Delay(40);
        gen = 2;
        q.InvalidateGeneration(2);
        Assert.False(q.TryEnqueue(1, new VideoRtpPacketEvent(98, 100, 100, 100, true, idr)));
        Assert.True(q.StaleGenerationDrops >= 1);

        // Consenti chiusura pulita del task consumer
        q.TryEnqueue(2, new VideoRtpPacketEvent(98, 1, 1, 1, true, idr));
        await Task.WhenAny(consumer, Task.Delay(500));
        Assert.True(q.QueueOverflows >= 1);
    }

    [Fact]
    public void VoceCameraMediaSource_SetsCurrentMediaType_AndAppliesNegotiated4K30Format()
    {
        string tempBus = Path.Combine(Path.GetTempPath(), $"voce_bus_fmt_{Guid.NewGuid():N}.shm");
        try
        {
            using var bus = new SharedCameraFrameBus(tempBus);
            var src = new VoceCameraMediaSource(null, frameBus: bus, width: 1920, height: 1080, fpsNum: 60, fpsDen: 1);
            try
            {
                Assert.Equal(0, src.Stream.StreamDescriptor.GetMediaTypeHandler(out var mth));
                Assert.NotNull(mth);
                Assert.Equal(0, mth!.GetCurrentMediaType(out var curMt));
                Assert.NotNull(curMt);
                Assert.Equal(0, mth.GetMediaTypeCount(out uint count));
                Assert.True(count >= 3, $"Attesi almeno 3 media type (1080p60/1080p30/4K30), trovati {count}");

                // Seleziona media type 3840x2160@30 (indice 2) e verifica applicazione in Start()
                Assert.Equal(0, mth.GetMediaTypeByIndex(2, out var uhd30));
                Assert.NotNull(uhd30);
                Assert.Equal(0, mth.SetCurrentMediaType(uhd30!));
                Assert.Equal(0, src.CreatePresentationDescriptor(out var pd));
                Assert.NotNull(pd);
                Assert.Equal(0, src.Start(pd!, 0, 0));
                Assert.Equal(3840, src.Stream.Width);
                Assert.Equal(2160, src.Stream.Height);
                Assert.Equal(30, src.Stream.FpsNum);
                Assert.Equal(1, src.Stream.FpsDen);
            }
            finally
            {
                src.Shutdown();
            }
        }
        finally
        {
            if (File.Exists(tempBus)) File.Delete(tempBus);
        }
    }

    [Fact]
    public void ConvertNv12ToBgra32Into_SupportsCustomStrideAndPitch()
    {
        const int w = 16, h = 16;
        const int srcStride = 32; // padding +16 byte per riga
        const int dstPitch = 80;  // 16*4=64 + 16 byte padding
        byte[] nv12 = new byte[srcStride * h + srcStride * (h / 2)];
        Array.Fill(nv12, (byte)255); // riempi padding di valori spuri
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                nv12[y * srcStride + x] = 63; // Red BT.709 Y=63
        for (int y = 0; y < h / 2; y++)
            for (int x = 0; x < w; x += 2)
            {
                nv12[srcStride * h + y * srcStride + x] = 102;     // Cb
                nv12[srcStride * h + y * srcStride + x + 1] = 240; // Cr
            }

        byte[] bgra = new byte[dstPitch * h];
        HevcHardwareDecoder.ConvertNv12ToBgra32Into(nv12, bgra, w, h, VideoColorMatrix.Bt709Limited, false, srcStride, dstPitch);

        for (int y = 0; y < h; y++)
        {
            int row = y * dstPitch;
            // Primo e ultimo pixel della riga devono essere rosso BT.709 (255, 0, 0)
            Assert.InRange(bgra[row + 0], 0, 3);
            Assert.InRange(bgra[row + 1], 0, 3);
            Assert.InRange(bgra[row + 2], 252, 255);
            Assert.Equal(255, bgra[row + 3]);

            int last = row + (w - 1) * 4;
            Assert.InRange(bgra[last + 0], 0, 3);
            Assert.InRange(bgra[last + 1], 0, 3);
            Assert.InRange(bgra[last + 2], 252, 255);
            // I byte di padding a fine riga devono restare intatti (0)
            Assert.Equal(0, bgra[row + w * 4]);
        }
    }

    [Fact]
    public void VoceCameraMediaSource_ImplementsMediaSource2_AndDelivers2DBufferWithCleanPointAndSystemTime()
    {
        string tempBus = Path.Combine(Path.GetTempPath(), $"voce_bus_ms2_{Guid.NewGuid():N}.shm");
        try
        {
            using var bus = new SharedCameraFrameBus(tempBus);
            var src = new VoceCameraMediaSource(null, frameBus: bus, width: 1920, height: 1080, fpsNum: 60, fpsDen: 1);
            try
            {
                Assert.IsAssignableFrom<IMFMediaSource2>(src);

                Assert.Equal(0, src.Stream.StreamDescriptor.GetMediaTypeHandler(out var mth));
                Assert.NotNull(mth);
                Assert.Equal(0, mth!.GetMediaTypeByIndex(2, out var uhd30));
                Assert.NotNull(uhd30);

                // Verifica SetMediaType via IMFMediaSource2
                Assert.Equal(0, src.SetMediaType(0, uhd30!));
                Assert.Equal(3840, src.Stream.Width);
                Assert.Equal(2160, src.Stream.Height);
                Assert.Equal(30, src.Stream.FpsNum);

                // Verifica SetMediaType rifiuta stream ID inesistente
                Assert.Equal(unchecked((int)0xC00D36B3), src.SetMediaType(1, uhd30!));

                // Torna a 1080p60 per verifica RequestSample con IMF2DBuffer, CleanPoint e MFGetSystemTime
                Assert.Equal(0, mth.GetMediaTypeByIndex(0, out var fhd60));
                Assert.Equal(0, src.SetMediaType(0, fhd60!));
                Assert.Equal(0, src.CreatePresentationDescriptor(out var pd));
                Assert.Equal(0, src.Start(pd!, 0, 0));

                // Drena eventi iniziali (ME_STREAM_STARTED) prima di RequestSample
                Assert.Equal(0, src.Stream.GetEvent(0, out var startEvt));
                Assert.NotNull(startEvt);

                long beforeSys = NativeTestMf.MFGetSystemTime();
                Assert.Equal(0, src.Stream.RequestSample(null));
                Assert.Equal(0, src.Stream.GetEvent(0, out var sampleEvt));
                Assert.NotNull(sampleEvt);

                var evtVal = (NativeTestMf.IMFMediaEventQuery)sampleEvt!;
                Assert.Equal(0, evtVal.GetType(out uint evtType));
                Assert.Equal(VoceCameraMediaSource.ME_MEDIA_SAMPLE, evtType);
                Assert.Equal(0, evtVal.GetValue(out var pv));
                try
                {
                    Assert.Equal((ushort)13 /* VT_UNKNOWN */, pv.vt);
                    var sample = (IMFSample)System.Runtime.InteropServices.Marshal.GetObjectForIUnknown(pv.ptr);
                    Assert.Equal(0, sample.GetBufferByIndex(0, out var buf));
                    Assert.NotNull(buf);
                    Assert.True(buf is IMF2DBuffer, "Il buffer del sample deve implementare IMF2DBuffer (QI)");

                    Assert.Equal(0, sample.GetSampleTime(out long sampleTime));
                    long afterSys = NativeTestMf.MFGetSystemTime();
                    Assert.InRange(sampleTime, beforeSys - 100_000, afterSys + 100_000);

                    Guid keyClean = new("9CDF01D8-A0F0-43BA-B077-EAA06CBD728A");
                    Assert.Equal(0, ((IMFAttributes)sample).GetUINT32(ref keyClean, out uint cleanPoint));
                    Assert.Equal(1u, cleanPoint);
                }
                finally
                {
                    NativeTestMf.PropVariantClear(ref pv);
                }
            }
            finally
            {
                src.Shutdown();
            }
        }
        finally
        {
            if (File.Exists(tempBus)) File.Delete(tempBus);
        }
    }

    private static class NativeTestMf
    {
        [System.Runtime.InteropServices.DllImport("mfplat.dll", ExactSpelling = true)]
        public static extern long MFGetSystemTime();

        [System.Runtime.InteropServices.DllImport("ole32.dll", ExactSpelling = true)]
        public static extern int PropVariantClear(ref PropVariant pv);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct PropVariant
        {
            public ushort vt;
            public ushort wReserved1;
            public ushort wReserved2;
            public ushort wReserved3;
            public nint ptr;
            public nint pad;
        }

        [System.Runtime.InteropServices.ComImport]
        [System.Runtime.InteropServices.Guid("DF598932-F10C-4E39-BBA2-C308F101DAA3")]
        [System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFMediaEventQuery
        {
            [System.Runtime.InteropServices.PreserveSig] int GetItem(ref Guid guidKey, nint pValue);
            [System.Runtime.InteropServices.PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
            [System.Runtime.InteropServices.PreserveSig] int CompareItem(ref Guid guidKey, nint Value, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] out bool pbResult);
            [System.Runtime.InteropServices.PreserveSig] int Compare(IMFAttributes pTheirs, int MatchType, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] out bool pbResult);
            [System.Runtime.InteropServices.PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
            [System.Runtime.InteropServices.PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
            [System.Runtime.InteropServices.PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
            [System.Runtime.InteropServices.PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
            [System.Runtime.InteropServices.PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
            [System.Runtime.InteropServices.PreserveSig] int GetString(ref Guid guidKey, nint pwszValue, uint cchBufSize, out uint pcchLength);
            [System.Runtime.InteropServices.PreserveSig] int GetAllocatedString(ref Guid guidKey, out nint ppwszValue, out uint pcchLength);
            [System.Runtime.InteropServices.PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
            [System.Runtime.InteropServices.PreserveSig] int GetBlob(ref Guid guidKey, [System.Runtime.InteropServices.Out] byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
            [System.Runtime.InteropServices.PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out nint ppBuf, out uint pcbSize);
            [System.Runtime.InteropServices.PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out nint ppv);
            [System.Runtime.InteropServices.PreserveSig] int SetItem(ref Guid guidKey, nint Value);
            [System.Runtime.InteropServices.PreserveSig] int DeleteItem(ref Guid guidKey);
            [System.Runtime.InteropServices.PreserveSig] int DeleteAllItems();
            [System.Runtime.InteropServices.PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
            [System.Runtime.InteropServices.PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
            [System.Runtime.InteropServices.PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
            [System.Runtime.InteropServices.PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
            [System.Runtime.InteropServices.PreserveSig] int SetString(ref Guid guidKey, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string wszValue);
            [System.Runtime.InteropServices.PreserveSig] int SetBlob(ref Guid guidKey, [System.Runtime.InteropServices.In] byte[] pBuf, uint cbBufSize);
            [System.Runtime.InteropServices.PreserveSig] int SetUnknown(ref Guid guidKey, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.IUnknown)] object? pUnknown);
            [System.Runtime.InteropServices.PreserveSig] int LockStore();
            [System.Runtime.InteropServices.PreserveSig] int UnlockStore();
            [System.Runtime.InteropServices.PreserveSig] int GetCount(out uint pcItems);
            [System.Runtime.InteropServices.PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, nint pValue);
            [System.Runtime.InteropServices.PreserveSig] int CopyAllItems(IMFAttributes pDest);

            [System.Runtime.InteropServices.PreserveSig] int GetType(out uint pmet);
            [System.Runtime.InteropServices.PreserveSig] int GetExtendedType(out Guid pguidExtendedType);
            [System.Runtime.InteropServices.PreserveSig] int GetStatus(out int phrStatus);
            [System.Runtime.InteropServices.PreserveSig] int GetValue(out PropVariant pvValue);
        }
    }

    [Fact]
    public void SrtpAesGcmCipher_HardwareThroughput5000Packets_And128BitAntiReplay()
    {
        byte[] key = new byte[SrtpAesGcmCipher.KeyLen];
        byte[] salt = new byte[SrtpAesGcmCipher.SaltLen];
        for (int i = 0; i < key.Length; i++) key[i] = (byte)(i + 1);
        for (int i = 0; i < salt.Length; i++) salt[i] = (byte)(0xA0 + i);

        var tx = new SrtpAesGcmCipher(key, salt);
        var rx = new SrtpAesGcmCipher(key, salt);
        try
        {
            byte[] payload = new byte[1130];
            Random.Shared.NextBytes(payload);
            byte[] hdr = new byte[RtpPacket.HeaderSize];

            // Warmup
            RtpPacket.WriteHeader(hdr, sequenceNumber: 0, timestamp: 90000, ssrc: 0x12345678, marker: false, payloadType: RtpPacket.PayloadTypeHevc);
            byte[] warm = tx.Protect(hdr, payload, 0);
            Assert.True(rx.TryUnprotect(warm, out _, out byte[] warmOut));
            Assert.Equal(payload, warmOut);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 1; i <= 5000; i++)
            {
                RtpPacket.WriteHeader(hdr, sequenceNumber: (ushort)i, timestamp: (uint)(90000 + i), ssrc: 0x12345678, marker: (i % 20 == 0), payloadType: RtpPacket.PayloadTypeHevc);
                byte[] pkt = tx.Protect(hdr, payload, 0);
                Assert.True(rx.TryUnprotect(pkt, out var outHdr, out byte[] plain));
                Assert.Equal((ushort)i, outHdr.SequenceNumber);
                Assert.Equal(payload.Length, plain.Length);
            }
            sw.Stop();
            Assert.True(sw.ElapsedMilliseconds < 500, $"SRTP hardware AES-GCM troppo lento: {sw.ElapsedMilliseconds} ms per 5000 pacchetti");

            // Verifica finestra anti-replay a 128 bit: seq 5200 -> 5100 (diff=100 < 128) accettato, 5070 (diff=130 >= 128) rifiutato
            var rxReplay = new SrtpAesGcmCipher(key, salt);
            try
            {
                RtpPacket.WriteHeader(hdr, sequenceNumber: 5200, timestamp: 1, ssrc: 42, marker: false, payloadType: 98);
                byte[] p5200 = tx.Protect(hdr, payload, 0);
                RtpPacket.WriteHeader(hdr, sequenceNumber: 5100, timestamp: 1, ssrc: 42, marker: false, payloadType: 98);
                byte[] p5100 = tx.Protect(hdr, payload, 0);
                RtpPacket.WriteHeader(hdr, sequenceNumber: 5070, timestamp: 1, ssrc: 42, marker: false, payloadType: 98);
                byte[] p5070 = tx.Protect(hdr, payload, 0);

                Assert.True(rxReplay.TryUnprotect(p5200, out _, out _));
                Assert.True(rxReplay.TryUnprotect(p5100, out _, out _));  // diff=100 accettato nella finestra 128
                Assert.False(rxReplay.TryUnprotect(p5100, out _, out _)); // duplicato rifiutato
                Assert.False(rxReplay.TryUnprotect(p5070, out _, out _)); // diff=130 fuori finestra rifiutato
            }
            finally
            {
                rxReplay.ClearKeys();
            }
        }
        finally
        {
            tx.ClearKeys();
            rx.ClearKeys();
        }
    }
}
