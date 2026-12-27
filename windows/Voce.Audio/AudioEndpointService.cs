// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using NAudio.CoreAudioApi;

namespace Voce.Audio;

/// <summary>
/// Enumera gli endpoint WASAPI e identifica VB-CABLE senza mai effettuare
/// ripiego automatico sugli altoparlanti di sistema.
/// </summary>
public sealed class AudioEndpointService
{
    public const string VbCableOfficialUrl = "https://vb-audio.com/Cable/";
    public const string VbCableLicenseNote =
        "VB-CABLE è software esterno distribuito da VB-Audio (Donationware / Freeware). " +
        "Non viene incluso né installato in silenzio da Voce. " +
        "Scaricare il pacchetto ufficiale dal sito VB-Audio, eseguire il setup come amministratore e riavviare Windows se richiesto.";

    public IReadOnlyList<AudioEndpointInfo> GetRenderEndpoints()
    {
        using var enumerator = new MMDeviceEnumerator();
        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        var list = new List<AudioEndpointInfo>(devices.Count);
        foreach (var d in devices)
        {
            string name = d.FriendlyName ?? d.ID;
            bool is16ch = name.Contains("CABLE In 16ch", StringComparison.OrdinalIgnoreCase);
            bool isPreferred = !is16ch && name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase);
            list.Add(new AudioEndpointInfo(d.ID, name, IsRender: true, isPreferred, is16ch));
        }
        return list
            .OrderByDescending(x => x.IsVbCablePreferred)
            .ThenBy(x => x.FriendlyName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<AudioEndpointInfo> GetCaptureEndpoints()
    {
        using var enumerator = new MMDeviceEnumerator();
        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
        var list = new List<AudioEndpointInfo>(devices.Count);
        foreach (var d in devices)
        {
            string name = d.FriendlyName ?? d.ID;
            bool is16ch = name.Contains("CABLE Output 16ch", StringComparison.OrdinalIgnoreCase);
            bool isPreferred = !is16ch && name.Contains("CABLE Output", StringComparison.OrdinalIgnoreCase);
            list.Add(new AudioEndpointInfo(d.ID, name, IsRender: false, isPreferred, is16ch));
        }
        return list
            .OrderByDescending(x => x.IsVbCablePreferred)
            .ThenBy(x => x.FriendlyName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public AudioEndpointInfo? FindPreferredVbCableInput() =>
        GetRenderEndpoints().FirstOrDefault(e => e.IsVbCablePreferred);

    public AudioEndpointInfo? FindPreferredVbCableOutput() =>
        GetCaptureEndpoints().FirstOrDefault(e => e.IsVbCablePreferred);

    public bool IsVbCableInstalled() => FindPreferredVbCableInput() is not null;
}
