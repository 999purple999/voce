// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using Voce.Transport;
using Xunit;

namespace Voce.Tests;

public sealed class TransportMigrationAndIdentityTests
{
    [Fact]
    public void PcDurableIdentity_PersistsAcrossInstances()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"voce_id_{Guid.NewGuid():N}.bin");
        try
        {
            var id1 = new PcDurableIdentity(tmp);
            var id2 = new PcDurableIdentity(tmp);
            Assert.Equal(64, id1.IdentityHex.Length);
            Assert.Equal(id1.IdentityHex, id2.IdentityHex);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void TransportMigrationCoordinator_EnforcesIdentityAndHysteresis()
    {
        var coord = new TransportMigrationCoordinator();
        var t0 = DateTimeOffset.UtcNow;
        coord.AttachPrimary("aaaa1111", ActivePathKind.WifiHotspot);

        // Peer diverso rifiutato
        var mismatch = coord.BeginCandidate("bbbb2222", ActivePathKind.UsbC, t0.AddSeconds(20));
        Assert.False(mismatch.Accepted);

        // Stesso peer dentro isteresi 10 s rifiutato
        var early = coord.BeginCandidate("aaaa1111", ActivePathKind.UsbC, t0.AddSeconds(3));
        Assert.False(early.Accepted);

        // Stesso peer dopo 10 s accettato + commit
        var ok = coord.BeginCandidate("aaaa1111", ActivePathKind.UsbC, t0.AddSeconds(12));
        Assert.True(ok.Accepted);
        var committed = coord.CommitCandidate(t0.AddSeconds(12));
        Assert.True(committed.Accepted);
        Assert.Equal(ActivePathKind.UsbC, committed.ActivePath);
        Assert.True(committed.Generation > ok.Generation);
    }
}
