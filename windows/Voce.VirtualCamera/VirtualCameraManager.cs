// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Voce.VirtualCamera;

public sealed record VirtualCameraStatus(
    bool OsSupportsMfVirtualCamera,
    int WindowsBuild,
    bool ApiExportPresent,
    bool ComHostDllPresent,
    bool ClsidRegistered,
    string ComHostDllPath,
    string FriendlyName,
    string SourceClsid,
    string DetailsIt);

/// <summary>
/// Verifica disponibilità reale di MFCreateVirtualCamera (Windows 11 build >= 22000),
/// presenza di Voce.VirtualCamera.Source.comhost.dll, registrazione HKCR CLSID
/// e helper UAC circoscritto (icacls LocalService + regsvr32 /s).
/// </summary>
public static class VirtualCameraManager
{
    public const string BaseFriendlyName = "Voce Camera";
    public const string ComHostFileName = "Voce.VirtualCamera.Source.comhost.dll";
    public static readonly Guid SourceClsid = new("A7E3C9B2-4F18-4D7A-9C21-5E8B3D0F1A62");

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint LoadLibraryW(string lpLibFileName);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern nint GetProcAddress(nint hModule, string procName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeLibrary(nint hModule);

    public static string FindComHostDllPath()
    {
        string baseDir = AppContext.BaseDirectory;
        string besideExe = Path.Combine(baseDir, ComHostFileName);
        if (File.Exists(besideExe)) return besideExe;
        return besideExe;
    }

    public static bool IsClsidRegistered()
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey($@"CLSID\{SourceClsid:B}\InprocServer32");
            return key?.GetValue(null) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch
        {
            return false;
        }
    }

    public static VirtualCameraStatus ProbeAvailability()
    {
        int build = Environment.OSVersion.Version.Build;
        bool buildOk = build >= 22000;
        bool exportFound = false;

        nint hMod = LoadLibraryW("mfsensorgroup.dll");
        if (hMod != 0)
        {
            try
            {
                exportFound = GetProcAddress(hMod, "MFCreateVirtualCamera") != 0;
            }
            finally
            {
                FreeLibrary(hMod);
            }
        }

        string dllPath = FindComHostDllPath();
        bool dllPresent = File.Exists(dllPath);
        bool clsidReg = IsClsidRegistered();

        string details;
        if (!buildOk || !exportFound)
        {
            details = $"MFCreateVirtualCamera non disponibile (build={build}, export={exportFound}). Richiede Windows 11 >= 22000.";
        }
        else if (!dllPresent)
        {
            details = $"API disponibile (build {build}), ma '{ComHostFileName}' non è presente in {AppContext.BaseDirectory}.";
        }
        else if (!clsidReg)
        {
            details = $"DLL pronta ({ComHostFileName}), CLSID {SourceClsid:B} non ancora registrato. Premi 'Installa / Ripara Voce Camera' per registrarla con elevazione UAC.";
        }
        else
        {
            details = $"'{BaseFriendlyName}' ({SourceClsid:B}) registrata in HKCR e pronta per MFCreateVirtualCamera.";
        }

        return new VirtualCameraStatus(buildOk && exportFound, build, exportFound, dllPresent, clsidReg, dllPath, BaseFriendlyName, SourceClsid.ToString("B"), details);
    }

    [DllImport("mfsensorgroup.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int MFCreateVirtualCamera(
        int type,
        int lifetime,
        int access,
        string friendlyName,
        string sourceId,
        nint categories,
        uint categoryCount,
        out nint virtualCamera);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(int version, int flags);
    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFShutdown();
    private static readonly object CameraGate = new();
    private static nint _activeCamera;

    // IMFVirtualCamera inherits IMFAttributes. Slots from Windows SDK mfvirtualcamera.h.
    private static unsafe int StartDevice(nint camera)
    {
        var table = *(nint**)camera;
        return ((delegate* unmanaged[Stdcall]<nint, nint, int>)table[36])(camera, 0);
    }

    private static unsafe void ReleaseDevice(nint camera)
    {
        var table = *(nint**)camera;
        ((delegate* unmanaged[Stdcall]<nint, int>)table[37])(camera); // Stop
        ((delegate* unmanaged[Stdcall]<nint, int>)table[38])(camera); // Remove
        ((delegate* unmanaged[Stdcall]<nint, int>)table[43])(camera); // Shutdown
        Marshal.Release(camera);
    }

    public static string StartForCurrentUser()
    {
        lock (CameraGate)
        {
            if (_activeCamera != 0) return "Voce Camera: attiva";
            if (!IsClsidRegistered()) return "Voce Camera: registrazione necessaria";
            int hr = MFStartup(0x20070, 0);
            if (hr < 0) return $"Voce Camera: MFStartup 0x{hr:X8}";
            nint candidate = 0;
            try
            {
                hr = MFCreateVirtualCamera(0, 0, 0, BaseFriendlyName, SourceClsid.ToString("B"), 0, 0, out candidate);
                if (hr < 0 || candidate == 0) return $"Voce Camera: creazione 0x{hr:X8}";
                hr = StartDevice(candidate);
                if (hr < 0) return $"Voce Camera: avvio 0x{hr:X8}";
                _activeCamera = candidate;
                return "Voce Camera: attiva";
            }
            finally
            {
                if (_activeCamera == 0)
                {
                    if (candidate != 0) Marshal.Release(candidate);
                    MFShutdown();
                }
            }
        }
    }

    public static void StopForCurrentUser()
    {
        lock (CameraGate)
        {
            if (_activeCamera == 0) return;
            ReleaseDevice(_activeCamera);
            _activeCamera = 0;
            MFShutdown();
        }
    }

    /// <summary>
    /// Esegue una chiamata reale a MFCreateVirtualCamera restituendo l'HRESULT effettivo di Windows.
    /// Non simula mai il successo: riporta REGDB_E_CLASSNOTREG / E_ACCESSDENIED se il COM server manca.
    /// </summary>
    public static (int HResult, string MessageIt) ProbeCreateCall()
    {
        try
        {
            // MFVirtualCameraType_SoftwareCameraSource=0, Session=0, CurrentUser=0
            int hr = MFCreateVirtualCamera(0, 0, 0, BaseFriendlyName, SourceClsid.ToString("B"), 0, 0, out nint vcam);
            if (hr >= 0 && vcam != 0)
            {
                Marshal.Release(vcam);
                return (hr, $"MFCreateVirtualCamera riuscito (0x{hr:X8}).");
            }
            return (hr, $"MFCreateVirtualCamera bloccato da Windows (HRESULT=0x{hr:X8}). Registra {ComHostFileName} con ACL LocalService.");
        }
        catch (Exception ex)
        {
            return (-1, $"Errore invocazione MFCreateVirtualCamera: {ex.Message}");
        }
    }

    /// <summary>
    /// Richiede una singola elevazione UAC circoscritta per impostare ACL LocalService (RX)
    /// sulla cartella del COM host e registrarlo con regsvr32 /s. Non simula mai il successo.
    /// </summary>
    public static (bool Success, string MessageIt) TryRegisterWithUac(string? comHostDllPath = null)
    {
        string dllPath = string.IsNullOrWhiteSpace(comHostDllPath) ? FindComHostDllPath() : comHostDllPath;
        if (!File.Exists(dllPath))
        {
            return (false, $"File COM host non trovato: {dllPath}");
        }

        string dir = Path.GetDirectoryName(dllPath) ?? AppContext.BaseDirectory;
        string args = $"/c icacls \"{dir}\" /grant \"NT AUTHORITY\\LOCAL SERVICE\":(OI)(CI)(RX) /T /Q && regsvr32 /s \"{dllPath}\"";
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", args)
            {
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return (false, "Impossibile avviare il processo elevato di registrazione COM.");
            }
            proc.WaitForExit(30_000);
            if (proc.ExitCode != 0)
            {
                return (false, $"Registrazione COM fallita (exit={proc.ExitCode}). Verifica autorizzazioni amministratore.");
            }

            bool registered = IsClsidRegistered();
            var (hr, msg) = ProbeCreateCall();
            if (registered && hr >= 0)
            {
                return (true, $"Voce Camera registrata e verificata ({msg}).");
            }
            return (registered, $"CLSID registrato={registered}. Esito MFCreateVirtualCamera: {msg}");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Registrazione annullata dall'utente (UAC rifiutato).");
        }
        catch (Exception ex)
        {
            return (false, $"Errore registrazione UAC Voce Camera: {ex.Message}");
        }
    }
}
