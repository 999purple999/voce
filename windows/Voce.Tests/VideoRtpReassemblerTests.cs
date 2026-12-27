// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using Voce.Transport;
using Xunit;

namespace Voce.Tests;

public class VideoRtpReassemblerTests
{
    [Fact]
    public void FragmentAndReassemble_HandlesReorderDuplicatesAndEpochChange()
    {
        using var reasm = new VideoRtpReassembler(maxFrameBytes: 64 * 1024, maxInFlightFrames: 2);
        byte[] au = new byte[5000];
        new Random(99).NextBytes(au);

        var frags = VideoRtpReassembler.FragmentForTest(epoch: 1, frameId: 7, captureNs: 123_456_789L, au, isKey: true, isHdr: true, maxFrag: 1120);
        Assert.Equal(5, frags.Length);

        // Invia fuori ordine + duplicato
        Assert.Null(reasm.ProcessFragment(frags[4]));
        Assert.Null(reasm.ProcessFragment(frags[1]));
        Assert.Null(reasm.ProcessFragment(frags[1])); // duplicato
        Assert.Null(reasm.ProcessFragment(frags[0]));
        Assert.Null(reasm.ProcessFragment(frags[2]));
        var done = reasm.ProcessFragment(frags[3]);

        Assert.NotNull(done);
        Assert.Equal(7UL, done!.FrameId);
        Assert.Equal(123_456_789L, done.CaptureNs);
        Assert.True(done.IsKeyFrame);
        Assert.True(done.IsHdrHlg10);
        Assert.True(au.AsSpan().SequenceEqual(done.AccessUnitBytes));
        Assert.Equal(1, reasm.CompleteFrames);
        Assert.Equal(1, reasm.DuplicateFragmentsDropped);

        // Epoca obsoleta scartata
        var oldFrags = VideoRtpReassembler.FragmentForTest(epoch: 0, frameId: 1, captureNs: 1L, au[..100], true, false);
        Assert.Null(reasm.ProcessFragment(oldFrags[0]));
        Assert.Equal(1, reasm.InvalidFragmentsDropped);
    }

    [Fact]
    public void MalformedLength_IsRejectedWithoutAllocating()
    {
        using var reasm = new VideoRtpReassembler(maxFrameBytes: 4096);
        byte[] bad = new byte[32];
        bad[0] = VideoRtpReassembler.ProtocolVersion;
        // totalBytes = 100 MB (oltre il limite)
        bad[22] = 0x06;
        Assert.Null(reasm.ProcessFragment(bad));
        Assert.Equal(1, reasm.InvalidFragmentsDropped);
    }
}
