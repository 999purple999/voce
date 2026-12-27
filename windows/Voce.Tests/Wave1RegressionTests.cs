// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Net;
using System.Net.Sockets;
using Voce.Sync;
using Voce.Transport;
using Xunit;

namespace Voce.Tests;

public sealed class Wave1RegressionTests
{
    [Theory]
    [InlineData(480, -200.0)]
    [InlineData(480, -100.0)]
    [InlineData(480, 0.0)]
    [InlineData(480, 100.0)]
    [InlineData(480, 200.0)]
    [InlineData(482, -200.0)]
    [InlineData(482, 200.0)]
    public void FractionalResampler_Handles6000BlocksWithoutOverflowOrException(int dstLen, double ppm)
    {
        var rs = new FractionalResampler();
        rs.SetDriftPpm(ppm);
        float[] input = new float[480];
        float[] output = new float[dstLen];
        long total = 0;
        for (int i = 0; i < 6000; i++)
        {
            total += rs.ProcessMono(input, output);
        }
        Assert.True(total > 2_800_000);
    }

    [Fact]
    public void DtlsSrtpServer_StopClearsEndpointAndRejectsQrGeneration_20Cycles()
    {
        using var server = new DtlsSrtpServer("VoceRegression");
        for (int i = 0; i < 20; i++)
        {
            server.StartListening("127.0.0.1", 0);
            Assert.True(server.IsListening);
            int port = server.BoundPort;
            Assert.True(port > 0);

            server.Stop();
            Assert.False(server.IsListening);
            Assert.Equal(0, server.BoundPort);
            Assert.Equal(string.Empty, server.BoundIp);

            // Socket deve essere realmente rilasciato
            using (var check = new UdpClient(new IPEndPoint(IPAddress.Loopback, port))) { }

            // Nessun QR fantasma consentito a server chiuso
            Assert.Throws<InvalidOperationException>(() => server.CreatePairingSession("", "LAN", ""));
        }
    }
}
