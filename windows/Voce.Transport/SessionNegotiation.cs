// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Text.Json;

namespace Voce.Transport;

public enum VideoSourceKind
{
    None,
    Camera,
    Screen
}

/// <summary>
/// Contratto condiviso voce-v2 per session_negotiate (RC7+).
/// I client legacy che non inviano videoSource restano in modalità CAMERA.
/// La modalità SCREEN richiede tutti i metadati di formato/colore/timestamp e
/// viene rifiutata in modo esplicito se incompleta o non supportata.
/// </summary>
public sealed record SessionNegotiation(
    string AudioCodec,
    int AudioChannels,
    int OpusLookaheadSamples,
    string VideoCodec,
    VideoSourceKind VideoSource,
    bool LegacyCamera,
    string StreamId,
    long Generation,
    uint Ssrc,
    string VideoProfile,
    int BitDepth,
    int Width,
    int Height,
    int RotationDeg,
    int FpsNum,
    int FpsDen,
    string ColorRange,
    string ColorMatrix,
    string ColorTransfer,
    string Preset,
    string AudioSource,
    string TimestampDomain,
    string? RejectCode = null,
    string? RejectMessage = null,
    string StreamRole = "",
    bool CameraActive = false,
    bool ScreenActive = false)
{
    public bool IsAccepted => RejectCode is null;
    public bool IsScreen => VideoSource == VideoSourceKind.Screen;
}

public static class SessionNegotiationContract
{
    public const string ErrSourceUnsupported = "ERR_SOURCE_UNSUPPORTED";
    public const string ErrScreenNegotiationInvalid = "ERR_SCREEN_NEGOTIATION_INVALID";
    public const string ErrScreenCodecUnsupported = "ERR_SCREEN_CODEC_UNSUPPORTED";

    private static readonly HashSet<string> AllowedRanges = new(StringComparer.OrdinalIgnoreCase) { "limited", "full" };
    private static readonly HashSet<string> AllowedMatrices = new(StringComparer.OrdinalIgnoreCase) { "bt709", "bt2020" };
    private static readonly HashSet<string> AllowedTransfers = new(StringComparer.OrdinalIgnoreCase) { "sdr", "hlg", "pq", "smpte2084" };
    private static readonly HashSet<string> AllowedAudioSources = new(StringComparer.OrdinalIgnoreCase) { "mic", "system", "mic+system", "none" };
    private static readonly HashSet<string> AllowedTimestampDomains = new(StringComparer.OrdinalIgnoreCase) { "monotonic-shared", "elapsedrealtimenanos" };
    private static readonly HashSet<string> AllowedScreenProfiles = new(StringComparer.OrdinalIgnoreCase) { "hevc_main", "hevc_main10" };

    public static SessionNegotiation Parse(JsonElement root, out bool ok)
    {
        ok = true;
        string audioCodec = ReadString(root, "audioCodec", "NONE").ToUpperInvariant();
        int audioChannels = Math.Clamp(ReadInt(root, "audioChannels", 1), 1, 2);
        int lookahead = Math.Max(0, ReadInt(root, "opusLookaheadSamples", 0));

        string videoCodec = ReadString(root, "videoCodec", "NONE").ToUpperInvariant();
        if (videoCodec is not ("HEVC" or "APV" or "NONE"))
            return Reject(ErrSourceUnsupported, $"Codec video non supportato: {videoCodec}", audioCodec, audioChannels, lookahead, videoCodec, VideoSourceKind.None, ref ok);

        string? rawSource = TryGetProperty(root, out var sourceEl, "videoSource", "source") && sourceEl.ValueKind == JsonValueKind.String
            ? sourceEl.GetString()
            : null;
        bool legacyCamera = string.IsNullOrWhiteSpace(rawSource);
        VideoSourceKind kind;
        if (legacyCamera)
        {
            kind = videoCodec == "NONE" ? VideoSourceKind.None : VideoSourceKind.Camera;
        }
        else
        {
            switch (rawSource!.Trim().ToUpperInvariant())
            {
                case "CAMERA": kind = VideoSourceKind.Camera; break;
                case "SCREEN": kind = VideoSourceKind.Screen; break;
                case "NONE": kind = VideoSourceKind.None; break;
                default:
                    return Reject(ErrSourceUnsupported, $"Sorgente video non supportata: {rawSource}", audioCodec, audioChannels, lookahead, videoCodec, VideoSourceKind.None, ref ok);
            }
        }

        string streamId = ReadStringOrNumber(root, "streamId", "");
        long generation = ReadLong(root, "generation", 0);
        uint ssrc = ReadUInt(root, "ssrc", 0);
        int width = ReadInt(root, "width", 0);
        int height = ReadInt(root, "height", 0);
        int rotation = ReadInt(root, "rotationDeg", 0);
        int fpsNum = ReadInt(root, "fpsNum", 0);
        int fpsDen = ReadInt(root, "fpsDen", 1);

        string defaultProfile = videoCodec switch
        {
            "APV" => "apv_422_10",
            "HEVC" => "hevc_main10",
            _ => "none"
        };
        string profile = ReadString(root, "videoProfile", defaultProfile).ToLowerInvariant();
        int bitDepth = ReadInt(root, "bitDepth", videoCodec == "NONE" ? 0 : 10);
        string colorRange = ReadString(root, "colorRange", "limited").ToLowerInvariant();
        string colorMatrix = ReadString(root, "colorMatrix", "bt709").ToLowerInvariant();
        string colorTransfer = ReadString(root, "colorTransfer", "sdr").ToLowerInvariant();
        string preset = ReadString(root, "preset", kind == VideoSourceKind.Screen ? "" : "camera-default");
        string audioSource = ReadString(root, "audioSource", "mic").ToLowerInvariant();
        string timestampDomain = ReadString(root, "timestampDomain", "monotonic-shared").ToLowerInvariant();
        string streamRole = ReadString(root, "streamRole", "").ToLowerInvariant();
        bool cameraActive = ReadBool(root, "cameraActive", kind == VideoSourceKind.Camera);
        bool screenActive = ReadBool(root, "screenActive", kind == VideoSourceKind.Screen);

        SessionNegotiation Result(VideoSourceKind k, string? code = null, string? message = null) => new(
            audioCodec, audioChannels, lookahead, videoCodec, k, legacyCamera, streamId, generation, ssrc,
            profile, bitDepth, width, height, rotation, fpsNum, fpsDen,
            colorRange, colorMatrix, colorTransfer, preset, audioSource, timestampDomain, code, message,
            streamRole, cameraActive, screenActive);

        if (kind == VideoSourceKind.Screen)
        {
            if (!string.Equals(videoCodec, "HEVC", StringComparison.Ordinal))
                return Result(VideoSourceKind.None, ErrScreenCodecUnsupported, "La modalità Schermo supporta solo HEVC SDR/Main10 negoziato.");
            if (string.IsNullOrWhiteSpace(streamId) || generation < 1)
                return Result(VideoSourceKind.None, ErrScreenNegotiationInvalid, "streamId e generation >= 1 sono obbligatori per la modalità Schermo.");
            if (width is < 320 or > 7680 || height is < 240 or > 4320)
                return Result(VideoSourceKind.None, ErrScreenNegotiationInvalid, $"Dimensioni Schermo non valide: {width}x{height}.");
            if (rotation is not (0 or 90 or 180 or 270))
                return Result(VideoSourceKind.None, ErrScreenNegotiationInvalid, $"Rotazione non valida: {rotation}.");
            if (fpsNum is < 1 or > 240 || fpsDen is < 1 or > 1001)
                return Result(VideoSourceKind.None, ErrScreenNegotiationInvalid, $"Frequenza nominale non valida: {fpsNum}/{fpsDen}.");
            if (!AllowedScreenProfiles.Contains(profile))
                return Result(VideoSourceKind.None, ErrScreenNegotiationInvalid, $"Profilo HEVC Schermo non supportato: {profile}.");
            if (bitDepth is not (8 or 10))
                return Result(VideoSourceKind.None, ErrScreenNegotiationInvalid, $"Bit depth non valido: {bitDepth}.");
            if ((profile == "hevc_main" && bitDepth != 8) || (profile == "hevc_main10" && bitDepth != 10))
                return Result(VideoSourceKind.None, ErrScreenNegotiationInvalid, $"Profilo {profile} incoerente con bitDepth {bitDepth}.");
            if (!AllowedRanges.Contains(colorRange))
                return Result(VideoSourceKind.None, ErrScreenNegotiationInvalid, $"Range colore non supportato: {colorRange}.");
            if (!AllowedMatrices.Contains(colorMatrix))
                return Result(VideoSourceKind.None, ErrScreenNegotiationInvalid, $"Matrice colore non supportata: {colorMatrix}.");
            if (!AllowedTransfers.Contains(colorTransfer))
                return Result(VideoSourceKind.None, ErrScreenNegotiationInvalid, $"Transfer colore non supportato: {colorTransfer}.");
            if (string.IsNullOrWhiteSpace(preset))
                return Result(VideoSourceKind.None, ErrScreenNegotiationInvalid, "Preset Schermo obbligatorio.");
            if (!AllowedAudioSources.Contains(audioSource))
                return Result(VideoSourceKind.None, ErrScreenNegotiationInvalid, $"Sorgente audio non supportata: {audioSource}.");
            if (!AllowedTimestampDomains.Contains(timestampDomain))
                return Result(VideoSourceKind.None, ErrScreenNegotiationInvalid, $"Dominio timestamp non supportato: {timestampDomain}.");
            return Result(VideoSourceKind.Screen);
        }

        return Result(kind);
    }

    private static SessionNegotiation Reject(string code, string message, string audioCodec, int audioChannels, int lookahead, string videoCodec, VideoSourceKind kind, ref bool ok)
    {
        ok = false;
        return new SessionNegotiation(audioCodec, audioChannels, lookahead, videoCodec, kind, false, "", 0, 0, "none", 0, 0, 0, 0, 0, 1, "limited", "bt709", "sdr", "", "mic", "monotonic-shared", code, message);
    }

    private static bool TryGetProperty(JsonElement root, out JsonElement el, params string[] names)
    {
        foreach (string name in names)
        {
            if (root.TryGetProperty(name, out el)) return true;
        }
        el = default;
        return false;
    }

    private static string ReadString(JsonElement root, string name, string fallback)
    {
        if (!root.TryGetProperty(name, out var el)) return fallback;
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString() ?? fallback,
            JsonValueKind.Number => el.GetRawText(),
            _ => fallback
        };
    }

    private static string ReadStringOrNumber(JsonElement root, string name, string fallback)
    {
        if (!root.TryGetProperty(name, out var el)) return fallback;
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString() ?? fallback,
            JsonValueKind.Number => el.GetRawText(),
            _ => fallback
        };
    }

    private static int ReadInt(JsonElement root, string name, int fallback)
    {
        if (!root.TryGetProperty(name, out var el)) return fallback;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int i)) return i;
        if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out i)) return i;
        return fallback;
    }

    private static long ReadLong(JsonElement root, string name, long fallback)
    {
        if (!root.TryGetProperty(name, out var el)) return fallback;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long l)) return l;
        if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), out l)) return l;
        return fallback;
    }

    private static uint ReadUInt(JsonElement root, string name, uint fallback)
    {
        if (!root.TryGetProperty(name, out var el)) return fallback;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetUInt32(out uint u)) return u;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long l) && l >= 0 && l <= uint.MaxValue) return (uint)l;
        if (el.ValueKind == JsonValueKind.String && uint.TryParse(el.GetString(), out u)) return u;
        return fallback;
    }

    private static bool ReadBool(JsonElement root, string name, bool fallback)
    {
        if (!root.TryGetProperty(name, out var el)) return fallback;
        if (el.ValueKind == JsonValueKind.True) return true;
        if (el.ValueKind == JsonValueKind.False) return false;
        if (el.ValueKind == JsonValueKind.String && bool.TryParse(el.GetString(), out bool b)) return b;
        return fallback;
    }
}

public sealed record ScreenConsentUpdate(
    string State,
    string Detail,
    int Width,
    int Height,
    int Fps,
    int RotationDeg,
    bool IsValid,
    string? ErrorCode = null);

public static class ScreenConsentContract
{
    public const string Idle = "idle";
    public const string AwaitingConsent = "awaiting_consent";
    public const string Preparing = "preparing";
    public const string Live = "live";
    public const string Denied = "denied";
    public const string Revoked = "revoked";
    public const string Stopped = "stopped";
    public const string Error = "error";

    private static readonly HashSet<string> States = new(StringComparer.OrdinalIgnoreCase)
    {
        Idle, AwaitingConsent, Preparing, Live, Denied, Revoked, Stopped, Error
    };

    public static bool TryParse(JsonElement root, out ScreenConsentUpdate update)
    {
        string state = root.TryGetProperty("state", out var stEl) && stEl.ValueKind == JsonValueKind.String
            ? (stEl.GetString() ?? Idle).Trim().ToLowerInvariant()
            : Idle;
        if (!States.Contains(state))
        {
            update = new ScreenConsentUpdate(state, "", 0, 0, 0, 0, false, "ERR_SCREEN_STATE_INVALID");
            return false;
        }
        string detail = root.TryGetProperty("detail", out var detEl) && detEl.ValueKind == JsonValueKind.String ? detEl.GetString() ?? "" : "";
        int width = root.TryGetProperty("width", out var wEl) && wEl.TryGetInt32(out int w) ? w : 0;
        int height = root.TryGetProperty("height", out var hEl) && hEl.TryGetInt32(out int h) ? h : 0;
        int fps = root.TryGetProperty("fps", out var fEl) && fEl.TryGetInt32(out int f) ? f : 0;
        int rot = root.TryGetProperty("rotationDeg", out var rEl) && rEl.TryGetInt32(out int r) ? r : 0;
        update = new ScreenConsentUpdate(state, detail, width, height, fps, rot, true);
        return true;
    }

    /// <summary>
    /// Il telefono segnala "live" appena avvia VirtualDisplay; il PC conferma "live"
    /// solo al primo frame HEVC valido pubblicato (prima resta in "preparing").
    /// </summary>
    public static string NormalizeForReceiver(string phoneState) =>
        phoneState.Trim().ToLowerInvariant() switch
        {
            AwaitingConsent => AwaitingConsent,
            Preparing => Preparing,
            Live => Preparing,
            Denied => Denied,
            Revoked => Revoked,
            Stopped => Stopped,
            Error => Error,
            _ => Idle
        };

    public static bool CanTransition(string from, string to)
    {
        from = string.IsNullOrWhiteSpace(from) ? Idle : from.Trim().ToLowerInvariant();
        to = string.IsNullOrWhiteSpace(to) ? Idle : to.Trim().ToLowerInvariant();
        if (from == to) return true;
        return from switch
        {
            Idle => to is AwaitingConsent or Preparing or Denied or Revoked or Stopped or Error,
            AwaitingConsent => to is Preparing or Live or Denied or Revoked or Stopped or Error,
            Preparing => to is Live or Denied or Revoked or Stopped or Error,
            Live => to is Preparing or Denied or Revoked or Stopped or Error,
            Denied => to is AwaitingConsent or Preparing or Stopped or Error,
            Revoked => to is AwaitingConsent or Preparing or Stopped or Error,
            Stopped => to is AwaitingConsent or Preparing or Error,
            Error => to is AwaitingConsent or Preparing or Stopped or Error,
            _ => false
        };
    }
}

/// <summary>
/// Correlazione rigorosa degli ACK di migrazione hotspot: tid e sid devono essere
/// entrambi non vuoti e corrispondere esattamente a quelli dell'offerta pendente.
/// </summary>
public static class WifiOfferProtocol
{
    public static bool IsCorrelated(string? expectedTid, string? expectedSid, string? gotTid, string? gotSid) =>
        !string.IsNullOrEmpty(expectedTid) &&
        !string.IsNullOrEmpty(expectedSid) &&
        string.Equals(gotTid, expectedTid, StringComparison.Ordinal) &&
        string.Equals(gotSid, expectedSid, StringComparison.Ordinal);
}
