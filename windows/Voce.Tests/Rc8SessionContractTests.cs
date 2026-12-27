// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Text.Json;
using Voce.Transport;
using Xunit;

namespace Voce.Tests;

public sealed class Rc8SessionContractTests
{
    private static SessionNegotiation Parse(string json) =>
        SessionNegotiationContract.Parse(JsonDocument.Parse(json).RootElement, out _);

    [Fact]
    public void LegacyCameraWithoutVideoSource_IsAcceptedAsCamera()
    {
        var neg = Parse("""{"type":"session_negotiate","audioCodec":"OPUS","audioChannels":2,"opusLookaheadSamples":312,"videoCodec":"HEVC"}""");
        Assert.True(neg.IsAccepted);
        Assert.True(neg.LegacyCamera);
        Assert.Equal(VideoSourceKind.Camera, neg.VideoSource);
        Assert.Equal("hevc_main10", neg.VideoProfile);
    }

    [Fact]
    public void ScreenNegotiation_WithFullMetadata_IsAccepted()
    {
        var neg = Parse("""
        {"type":"session_negotiate","audioCodec":"OPUS","audioChannels":2,"opusLookaheadSamples":312,
         "videoCodec":"HEVC","videoSource":"SCREEN","streamId":3,"generation":2,"ssrc":12345,
         "videoProfile":"hevc_main","bitDepth":8,"width":1920,"height":1080,"rotationDeg":0,
         "fpsNum":60,"fpsDen":1,"colorRange":"limited","colorMatrix":"bt709","colorTransfer":"sdr",
         "preset":"screen_1080p60","audioSource":"mic","timestampDomain":"monotonic-shared"}
        """);
        Assert.True(neg.IsAccepted);
        Assert.True(neg.IsScreen);
        Assert.Equal("3", neg.StreamId);
        Assert.Equal(2, neg.Generation);
        Assert.Equal(12345u, neg.Ssrc);
        Assert.Equal(60, neg.FpsNum);
    }

    [Theory]
    [InlineData("""{"videoCodec":"HEVC","videoSource":"SCREEN","streamId":1,"generation":1,"width":1920,"height":1080,"rotationDeg":0,"fpsNum":60,"fpsDen":1,"videoProfile":"hevc_main","bitDepth":8,"colorRange":"limited","colorMatrix":"bt709","colorTransfer":"sdr"}""")]
    [InlineData("""{"videoCodec":"HEVC","videoSource":"SCREEN","streamId":1,"generation":1,"width":1920,"height":1080,"rotationDeg":45,"fpsNum":60,"fpsDen":1,"videoProfile":"hevc_main","bitDepth":8,"colorRange":"limited","colorMatrix":"bt709","colorTransfer":"sdr","preset":"p","audioSource":"mic","timestampDomain":"monotonic-shared"}""")]
    [InlineData("""{"videoCodec":"HEVC","videoSource":"SCREEN","streamId":1,"generation":0,"width":1920,"height":1080,"rotationDeg":0,"fpsNum":60,"fpsDen":1,"videoProfile":"hevc_main","bitDepth":8,"colorRange":"limited","colorMatrix":"bt709","colorTransfer":"sdr","preset":"p","audioSource":"mic","timestampDomain":"monotonic-shared"}""")]
    [InlineData("""{"videoCodec":"HEVC","videoSource":"SCREEN","streamId":1,"generation":1,"width":1920,"height":1080,"rotationDeg":0,"fpsNum":60,"fpsDen":1,"videoProfile":"hevc_main","bitDepth":10,"colorRange":"limited","colorMatrix":"bt709","colorTransfer":"sdr","preset":"p","audioSource":"mic","timestampDomain":"monotonic-shared"}""")]
    [InlineData("""{"videoCodec":"HEVC","videoSource":"SCREEN","streamId":1,"generation":1,"width":100,"height":100,"rotationDeg":0,"fpsNum":60,"fpsDen":1,"videoProfile":"hevc_main10","bitDepth":10,"colorRange":"limited","colorMatrix":"bt709","colorTransfer":"sdr","preset":"p","audioSource":"mic","timestampDomain":"monotonic-shared"}""")]
    public void ScreenNegotiation_IncompleteOrInvalid_IsRejected(string json)
    {
        var neg = Parse(json);
        Assert.False(neg.IsAccepted);
        Assert.False(string.IsNullOrEmpty(neg.RejectCode));
    }

    [Fact]
    public void ScreenNegotiation_WithApv_IsRejectedWithSpecificCode()
    {
        var neg = Parse("""{"videoCodec":"APV","videoSource":"SCREEN","streamId":1,"generation":1,"width":1920,"height":1080,"rotationDeg":0,"fpsNum":60,"fpsDen":1,"videoProfile":"apv_422_10","bitDepth":10,"colorRange":"limited","colorMatrix":"bt709","colorTransfer":"sdr","preset":"p","audioSource":"mic","timestampDomain":"monotonic-shared"}""");
        Assert.False(neg.IsAccepted);
        Assert.Equal(SessionNegotiationContract.ErrScreenCodecUnsupported, neg.RejectCode);
    }

    [Fact]
    public void UnknownVideoSource_IsRejectedClearly()
    {
        var neg = Parse("""{"type":"session_negotiate","videoCodec":"HEVC","videoSource":"FILES"}""");
        Assert.False(neg.IsAccepted);
        Assert.Equal(SessionNegotiationContract.ErrSourceUnsupported, neg.RejectCode);
    }

    [Fact]
    public void ScreenConsent_LiveFromPhone_MapsToPreparingUntilFirstFrame()
    {
        string phoneLive = ScreenConsentContract.NormalizeForReceiver("live");
        Assert.Equal(ScreenConsentContract.Preparing, phoneLive);
        Assert.True(ScreenConsentContract.CanTransition(ScreenConsentContract.Preparing, ScreenConsentContract.Live));
        Assert.False(ScreenConsentContract.CanTransition(ScreenConsentContract.Idle, ScreenConsentContract.Live));
    }

    [Fact]
    public void ScreenConsent_TryParse_RejectsUnknownState()
    {
        using var doc = JsonDocument.Parse("""{"state":"bogus","detail":"x"}""");
        Assert.False(ScreenConsentContract.TryParse(doc.RootElement, out var upd));
        Assert.Equal("ERR_SCREEN_STATE_INVALID", upd.ErrorCode);
    }

    [Fact]
    public void WifiOfferProtocol_RequiresNonEmptyMatchingTidAndSid()
    {
        Assert.True(WifiOfferProtocol.IsCorrelated("tid-1", "sid-1", "tid-1", "sid-1"));
        Assert.False(WifiOfferProtocol.IsCorrelated("tid-1", "sid-1", "tid-1", ""));
        Assert.False(WifiOfferProtocol.IsCorrelated("tid-1", "sid-1", "tid-1", "sid-x"));
        Assert.False(WifiOfferProtocol.IsCorrelated("tid-1", "sid-1", "tid-x", "sid-1"));
        Assert.False(WifiOfferProtocol.IsCorrelated("tid-1", "", "tid-1", ""));
        Assert.False(WifiOfferProtocol.IsCorrelated("", "sid-1", "", "sid-1"));
    }
}
