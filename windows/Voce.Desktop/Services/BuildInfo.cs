// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Reflection;
using System.Runtime.InteropServices;
using Voce.Audio;
using Voce.Video;

namespace Voce.Desktop.Services;

/// <summary>
/// Informazioni reali di build e runtime esposte in Impostazioni (P0-001).
/// </summary>
public static class BuildInfo
{
    public const string BuildId = "20261229-rc13";
    public const string ProtocolVersion = "voce-v2";

    public static string Version =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString()
        ?? "1.6.1-rc13";

    public static string ExecutablePath => Environment.ProcessPath ?? "(sconosciuto)";
    public static string RuntimeArch => RuntimeInformation.ProcessArchitecture.ToString();

    public static bool IsPackagedMsix
    {
        get
        {
            try
            {
                _ = Windows.ApplicationModel.Package.Current;
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public static string PackagingModeLabel => IsPackagedMsix ? "MSIX (con identità di pacchetto)" : "Unpackaged (cartella publish)";

    public static string BuildSummaryText =>
        $"Versione: {Version} | Build ID: {BuildId} | Protocollo: {ProtocolVersion}\n" +
        $"Modalità: {PackagingModeLabel} | Arch: {RuntimeArch}\n" +
        $"libopus: {OpusNative.GetVersionString()} | OpenAPV: {OpenApvNative.GetVersionString()}\n" +
        $"Eseguibile: {ExecutablePath}";
}
