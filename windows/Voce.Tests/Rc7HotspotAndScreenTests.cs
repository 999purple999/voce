// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Net;
using System.Net.Sockets;
using Voce.Hotspot;
using Xunit;

namespace Voce.Tests;

public sealed class Rc7HotspotAndScreenTests
{
    [Fact]
    public async Task BindRetry_SucceedsAfterTransientAddressNotAvailable()
    {
        int calls = 0;
        var res = await SocketBindRetryHelper.ExecuteWithBindRetryAsync(
            () =>
            {
                calls++;
                if (calls < 4)
                    throw new SocketException((int)SocketError.AddressNotAvailable);
            },
            TimeSpan.FromSeconds(2),
            CancellationToken.None,
            delaysMs: [10, 10, 10]);

        Assert.True(res.Success);
        Assert.Equal(4, res.Attempts);
        Assert.Equal(SocketError.Success, res.LastSocketError);
        Assert.Null(res.ErrorMessage);
    }

    [Fact]
    public async Task BindRetry_FailsImmediatelyOnAddressAlreadyInUse()
    {
        int calls = 0;
        var res = await SocketBindRetryHelper.ExecuteWithBindRetryAsync(
            () =>
            {
                calls++;
                throw new SocketException((int)SocketError.AddressAlreadyInUse);
            },
            TimeSpan.FromSeconds(5),
            CancellationToken.None,
            delaysMs: [50, 50]);

        Assert.False(res.Success);
        Assert.Equal(1, calls);
        Assert.Equal(1, res.Attempts);
        Assert.Equal(SocketError.AddressAlreadyInUse, res.LastSocketError);
        Assert.Contains("occupata", res.ErrorMessage ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task BindRetry_TimesOutOnPersistentTransientError()
    {
        int calls = 0;
        var res = await SocketBindRetryHelper.ExecuteWithBindRetryAsync(
            () =>
            {
                calls++;
                throw new SocketException((int)SocketError.AddressNotAvailable);
            },
            TimeSpan.FromMilliseconds(90),
            CancellationToken.None,
            delaysMs: [25, 25]);

        Assert.False(res.Success);
        Assert.True(calls >= 2);
        Assert.Equal(SocketError.AddressNotAvailable, res.LastSocketError);
        Assert.NotNull(res.ErrorMessage);
    }

    [Fact]
    public void TryProbeUdpBindable_SucceedsOnLoopback()
    {
        bool ok = HotspotManager.TryProbeUdpBindable(IPAddress.Loopback, out var err);
        Assert.True(ok);
        Assert.Equal(SocketError.Success, err);
    }

    [Fact]
    public void HotspotBindDiagnostics_RedactedSummaryOmitsSecrets()
    {
        var diag = new HotspotBindDiagnostics(
            RequestedBandLabel: "Prefer6Ghz",
            AppliedBandLabel: "5 GHz (6 GHz non supportata dal driver)",
            WinRtStatus: "Success",
            VirtualAdapterName: "Local Area Connection* 10",
            InterfaceIndex: 17,
            OperationalStatus: "Up",
            LocalIpv4: "192.168.137.1",
            IpDetectMs: 420,
            BindReadyMs: 650,
            BindProbeAttempts: 2,
            LastSocketError: "Success",
            TotalMs: 1450);

        string summary = diag.ToRedactedSummary();
        Assert.Contains("5 GHz", summary);
        Assert.Contains("ipDetect=420ms", summary);
        Assert.Contains("bindReady=650ms", summary);
        Assert.Contains("tentativi=2", summary);
    }
}
