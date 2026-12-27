// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Diagnostics;

namespace Voce.Hotspot;

/// <summary>
/// Costruisce e (solo su azione esplicita con elevazione UAC) applica una regola
/// Windows Firewall strettamente delimitata a app, interfaccia, porta UDP, sottorete
/// e profili private/domain (mai public).
/// </summary>
public static class FirewallRuleService
{
    public const string RuleName = "Voce-UDP-Hotspot-In";
    public const string PermanentRuleName = "VOCE-Studio-UDP-Local-In";
    public const string CanonicalExeRuleName = "VOCE-Studio-Current-Exe-In";
    public static readonly int[] DefaultVoceUdpPorts = [48720, 48721, 48722];

    public static string BuildPermanentLocalPortsNetshCommand(int[]? udpPorts = null)
    {
        var ports = udpPorts is { Length: > 0 } ? udpPorts : DefaultVoceUdpPorts;
        string portList = string.Join(",", ports);
        return $"advfirewall firewall add rule name=\"{PermanentRuleName}\" dir=in action=allow " +
               $"protocol=UDP localport={portList} remoteip=localsubnet profile=domain,private,public enable=yes";
    }

    public static bool ApplyPermanentLocalPortsRuleWithUacPrompt(
        string? canonicalExePath,
        out string statusMessage)
    {
        try
        {
            string delPerm = $"advfirewall firewall delete rule name=\"{PermanentRuleName}\"";
            string addPerm = BuildPermanentLocalPortsNetshCommand();
            string psScript = $"netsh {delPerm} | Out-Null; netsh {addPerm}";
            if (!string.IsNullOrWhiteSpace(canonicalExePath))
            {
                string portList = string.Join(",", DefaultVoceUdpPorts);
                string delExe = $"advfirewall firewall delete rule name=\"{CanonicalExeRuleName}\"";
                string addExe = $"advfirewall firewall add rule name=\"{CanonicalExeRuleName}\" dir=in action=allow " +
                                $"protocol=UDP program=\"{canonicalExePath}\" localport={portList} remoteip=localsubnet profile=domain,private,public enable=yes";
                psScript += $"; netsh {delExe} | Out-Null; netsh {addExe}";
            }
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -Command \"{psScript.Replace("\"", "\\\"")}\"",
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(15000);
            bool ok = proc is not null && proc.ExitCode == 0;
            statusMessage = ok
                ? $"Regola firewall permanente '{PermanentRuleName}' applicata (UDP 48720,48721,48722, solo LocalSubnet)."
                : "Regola firewall permanente non applicata o elevazione UAC annullata.";
            return ok;
        }
        catch (Exception ex)
        {
            statusMessage = $"Operazione firewall annullata o non riuscita: {ex.Message}";
            return false;
        }
    }

    public static string BuildNetshCommand(
        string executablePath,
        string localIp,
        string subnetCidr,
        int udpPort)
    {
        return $"advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow " +
               $"protocol=UDP program=\"{executablePath}\" localip={localIp} localport={udpPort} " +
               $"remoteip={subnetCidr} profile=private,domain";
    }

    public static bool ApplyRuleWithUacPrompt(
        string executablePath,
        string localIp,
        string subnetCidr,
        int udpPort,
        out string statusMessage)
    {
        try
        {
            string deleteArgs = $"advfirewall firewall delete rule name=\"{RuleName}\"";
            string addArgs = BuildNetshCommand(executablePath, localIp, subnetCidr, udpPort);
            string delPerm = $"advfirewall firewall delete rule name=\"{PermanentRuleName}\"";
            string addPerm = BuildPermanentLocalPortsNetshCommand();
            string psScript = $"netsh {deleteArgs} | Out-Null; netsh {addArgs}; netsh {delPerm} | Out-Null; netsh {addPerm}";
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -Command \"{psScript.Replace("\"", "\\\"")}\"",
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(15000);
            bool ok = proc is not null && proc.ExitCode == 0;
            statusMessage = ok
                ? $"Regola firewall '{RuleName}' applicata (UDP {udpPort}, {subnetCidr}, profili privati)."
                : "Regola firewall non applicata o elevazione UAC annullata.";
            return ok;
        }
        catch (Exception ex)
        {
            statusMessage = $"Operazione firewall annullata o non riuscita: {ex.Message}";
            return false;
        }
    }
}
