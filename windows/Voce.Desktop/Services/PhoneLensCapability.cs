// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

namespace Voce.Desktop.Services;

public enum ObsVideoOutputMode
{
    Auto,
    Camera,
    Screen,
    ScreenPipCamera
}

public sealed record PhoneLensCapability(
    string CameraId,
    string DisplayLabel,
    bool HasOis,
    bool SupportsHlg10,
    string[] SupportedSizes,
    long MinFrameDuration1080pNs,
    long MinFrameDuration4kNs)
{
    public IReadOnlyList<string> GetSupportedResolutions()
    {
        var list = new List<string>(3);
        if (SupportedSizes.Contains("1280x720")) list.Add("720p");
        if (SupportedSizes.Contains("1920x1080")) list.Add("1080p");
        if (SupportedSizes.Contains("3840x2160")) list.Add("4K");
        if (list.Count == 0) { list.Add("720p"); list.Add("1080p"); }
        return list;
    }

    public IReadOnlyList<int> GetSupportedFps(string resolutionLabel)
    {
        long minDurNs = resolutionLabel == "4K" ? MinFrameDuration4kNs : MinFrameDuration1080pNs;
        int maxFps = minDurNs > 0 ? (int)(1_000_000_000.0 / minDurNs + 0.5) : 60;
        var list = new List<int>(3);
        if (24 <= maxFps) list.Add(24);
        if (30 <= maxFps) list.Add(30);
        if (60 <= maxFps) list.Add(60);
        if (list.Count == 0) list.Add(30);
        return list;
    }

    public IReadOnlyList<string> GetSupportedStabilizationModes() =>
        HasOis
            ? ["OFF", "OIS Only", "EIS Only", "Hybrid", "Tripod / Studio"]
            : ["OFF", "EIS Only", "Tripod / Studio"];

    public static (int Width, int Height) ResolutionToSize(string label) => label switch
    {
        "4K" => (3840, 2160),
        "720p" => (1280, 720),
        _ => (1920, 1080)
    };

    public static string SizeToResolution(int width) => width switch
    {
        >= 3840 => "4K",
        <= 1280 => "720p",
        _ => "1080p"
    };

    /// <summary>
    /// Profilo reale verificato su 25102PCBEG (myron_eea, API 37) come fallback iniziale
    /// prima della ricezione di `device_capabilities` dal telefono.
    /// </summary>
    public static IReadOnlyList<PhoneLensCapability> DefaultFallbackLenses { get; } =
    [
        new("0", "0 · Principale 6.6mm · OIS", HasOis: true, SupportsHlg10: true, ["1280x720", "1920x1080", "3840x2160"], 16_666_666L, 33_333_333L),
        new("2", "2 · Wide 6.6mm · OIS", HasOis: true, SupportsHlg10: true, ["1280x720", "1920x1080", "3840x2160"], 16_666_666L, 33_333_333L),
        new("3", "3 · Ultrawide 2.6mm", HasOis: false, SupportsHlg10: true, ["1280x720", "1920x1080", "3840x2160"], 16_666_666L, 33_333_333L),
        new("4", "4 · Tele 17.3mm · OIS", HasOis: true, SupportsHlg10: true, ["1280x720", "1920x1080", "3840x2160"], 16_666_666L, 33_333_333L),
        new("1", "1 · Frontale 2.5mm", HasOis: false, SupportsHlg10: true, ["1280x720", "1920x1080"], 33_333_333L, 0L),
    ];
}
