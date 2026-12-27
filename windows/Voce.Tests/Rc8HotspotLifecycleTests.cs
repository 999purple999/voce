// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.IO;
using Voce.Hotspot;
using Xunit;

namespace Voce.Tests;

public sealed class Rc8HotspotLifecycleTests
{
    [Fact]
    public void OwnershipStore_SaveLoadClear_RoundTripsViaDpapi()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"voce-owner-test-{Guid.NewGuid():N}.bin");
        var store = new HotspotOwnershipStore(tempPath);
        try
        {
            Assert.Null(store.Load());

            var rec = new HotspotOwnershipRecord(
                Ssid: "Voce-ABC123",
                Passphrase: "SecretTestPassphrase1",
                SecurityLabel: "WPA2",
                RequestedBandLabel: "5 GHz",
                VirtualAdapterName: "WiFi 5",
                LocalIpv4: "192.168.137.1",
                SubnetCidr: "192.168.137.0/24",
                OwnerPid: 12345,
                State: "Active",
                UpdatedUtc: DateTimeOffset.UtcNow);

            store.Save(rec);
            Assert.True(File.Exists(tempPath));

            // Verifica che la passphrase NON sia salvata in chiaro su disco
            string rawText = File.ReadAllText(tempPath);
            Assert.DoesNotContain("SecretTestPassphrase1", rawText);

            var loaded = store.Load();
            Assert.NotNull(loaded);
            Assert.Equal("Voce-ABC123", loaded!.Ssid);
            Assert.Equal("192.168.137.1", loaded.LocalIpv4);
            Assert.Equal("Active", loaded.State);

            store.Clear();
            Assert.False(File.Exists(tempPath));
            Assert.Null(store.Load());
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void OwnershipStore_MatchesActiveAp_RequiresExactSsidMatch_RejectsExternal()
    {
        var rec = new HotspotOwnershipRecord(
            Ssid: "Voce-ABC123",
            Passphrase: "p",
            SecurityLabel: "WPA2",
            RequestedBandLabel: "5 GHz",
            VirtualAdapterName: "WiFi 5",
            LocalIpv4: "192.168.137.1",
            SubnetCidr: "192.168.137.0/24",
            OwnerPid: 100,
            State: "Active",
            UpdatedUtc: DateTimeOffset.UtcNow);

        Assert.True(HotspotOwnershipStore.MatchesActiveAp(rec, "Voce-ABC123"));
        Assert.False(HotspotOwnershipStore.MatchesActiveAp(rec, "External-AP"));
        Assert.False(HotspotOwnershipStore.MatchesActiveAp(rec, "voce-abc123"));
        Assert.False(HotspotOwnershipStore.MatchesActiveAp(rec, ""));
        Assert.False(HotspotOwnershipStore.MatchesActiveAp(rec, null));
        Assert.False(HotspotOwnershipStore.MatchesActiveAp(null, "Voce-ABC123"));
    }

    [Fact]
    public void OwnershipStore_NullOrEmptySsid_NeverMatches()
    {
        var empty = new HotspotOwnershipRecord(
            Ssid: "",
            Passphrase: "p",
            SecurityLabel: "WPA2",
            RequestedBandLabel: "5 GHz",
            VirtualAdapterName: "WiFi 5",
            LocalIpv4: "192.168.137.1",
            SubnetCidr: "192.168.137.0/24",
            OwnerPid: 100,
            State: "Starting",
            UpdatedUtc: DateTimeOffset.UtcNow);

        Assert.False(HotspotOwnershipStore.MatchesActiveAp(empty, ""));
        Assert.False(HotspotOwnershipStore.MatchesActiveAp(empty, "Voce-ABC123"));
    }

    [Fact]
    public void OwnershipStore_SaveFailure_ReturnsErrorAndSetsLastError()
    {
        // Usa un percorso con directory bloccata da un file esistente o carattere non valido
        string invalidPath = Path.Combine(Path.GetTempPath(), $"voce-bad-path-{Guid.NewGuid():N}", "a<>b.bin");
        var store = new HotspotOwnershipStore(invalidPath);
        var rec = new HotspotOwnershipRecord(
            Ssid: "Voce-ERR01",
            Passphrase: "p",
            SecurityLabel: "WPA3T",
            RequestedBandLabel: "5 GHz",
            VirtualAdapterName: "WiFi 5",
            LocalIpv4: "192.168.137.1",
            SubnetCidr: "192.168.137.0/24",
            OwnerPid: 100,
            State: "Starting",
            UpdatedUtc: DateTimeOffset.UtcNow);

        var res = store.Save(rec);
        Assert.False(res.Success);
        Assert.False(string.IsNullOrWhiteSpace(res.ErrorMessage));
        Assert.Equal(res.ErrorMessage, store.LastError);
    }

    [Fact]
    public void EvaluateOwnership_ExternalReplacedMidSession_ProtectsExternalHotspot()
    {
        var saved = new HotspotOwnershipRecord(
            Ssid: "Voce-OWNED1",
            Passphrase: "p",
            SecurityLabel: "WPA3T",
            RequestedBandLabel: "5 GHz",
            VirtualAdapterName: "WiFi 5",
            LocalIpv4: "192.168.137.1",
            SubnetCidr: "192.168.137.0/24",
            OwnerPid: 100,
            State: "Active",
            UpdatedUtc: DateTimeOffset.UtcNow);

        Assert.Equal(
            HotspotOwnershipDecision.ExternalReplaced,
            HotspotManager.EvaluateOwnership("Voce-OWNED1", saved, "External-Replace-AP"));
        Assert.Equal(
            HotspotOwnershipDecision.Uncertain,
            HotspotManager.EvaluateOwnership("Voce-OWNED1", saved, ""));
        Assert.Equal(
            HotspotOwnershipDecision.Uncertain,
            HotspotManager.EvaluateOwnership("Voce-OWNED1", saved, null));
        Assert.Equal(
            HotspotOwnershipDecision.OwnedByVoce,
            HotspotManager.EvaluateOwnership("Voce-OWNED1", saved, "Voce-OWNED1"));
        Assert.Equal(
            HotspotOwnershipDecision.OwnedByVoce,
            HotspotManager.EvaluateOwnership(null, saved, "Voce-OWNED1"));
        Assert.Equal(
            HotspotOwnershipDecision.ExternalUnowned,
            HotspotManager.EvaluateOwnership(null, null, "External-AP"));
    }
}
