// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using Windows.Foundation.Metadata;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;

namespace Voce.Hotspot;

public enum RequestedBand
{
    Prefer6Ghz,
    FiveGhz,
    TwoPointFourGhzExplicit,
}

public sealed record HotspotCapabilities(
    bool HasInternetProfile,
    string ProfileName,
    bool IsAlreadyRunning,
    bool Supports6Ghz,
    bool Supports5Ghz,
    bool Supports24Ghz,
    bool SupportsWpa3,
    bool SupportsWpa3Transition,
    bool SupportsSessionConfig,
    bool MainWifiConnected,
    string MainWifiName,
    bool OnlyUsbTetherUplink = false);

public sealed record HotspotBindDiagnostics(
    string RequestedBandLabel,
    string AppliedBandLabel,
    string WinRtStatus,
    string VirtualAdapterName,
    int InterfaceIndex,
    string OperationalStatus,
    string LocalIpv4,
    long IpDetectMs,
    long BindReadyMs,
    int BindProbeAttempts,
    string LastSocketError,
    long TotalMs,
    string RequestedAuthKind = "",
    string ActualAuthKind = "",
    string? PersistenceWarning = null)
{
    public string ToRedactedSummary()
    {
        string authPart = string.IsNullOrEmpty(ActualAuthKind) ? "" : $" · auth={RequestedAuthKind}->{ActualAuthKind}";
        string warnPart = string.IsNullOrEmpty(PersistenceWarning) ? "" : $" · warn={PersistenceWarning}";
        return $"banda={AppliedBandLabel}{authPart} · winrt={WinRtStatus} · if={VirtualAdapterName}#{InterfaceIndex} ({OperationalStatus}) · " +
               $"ip={LocalIpv4} · ipDetect={IpDetectMs}ms · bindReady={BindReadyMs}ms (tentativi={BindProbeAttempts}, err={LastSocketError}) · tot={TotalMs}ms{warnPart}";
    }
}

public enum HotspotOwnershipDecision
{
    OwnedByVoce,
    ExternalReplaced,
    ExternalUnowned,
    Uncertain
}

public sealed record BindRetryResult(
    bool Success,
    int Attempts,
    long ElapsedMs,
    SocketError LastSocketError,
    string? ErrorMessage);

/// <summary>
/// Ritenta operazioni di bind UDP SOLO su errori transitori di indirizzo/interfaccia non ancora pronta (DAD/DHCP).
/// Fallisce immediatamente su AddressAlreadyInUse o AccessDenied.
/// </summary>
public static class SocketBindRetryHelper
{
    private static readonly int[] DefaultDelaysMs = [150, 200, 250, 300, 350, 400];

    public static bool IsTransientBindError(SocketError err) =>
        err is SocketError.AddressNotAvailable or SocketError.NetworkDown or SocketError.NetworkUnreachable;

    public static async Task<BindRetryResult> ExecuteWithBindRetryAsync(
        Action bindAction,
        TimeSpan timeout,
        CancellationToken ct = default,
        int[]? delaysMs = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var delays = delaysMs is { Length: > 0 } ? delaysMs : DefaultDelaysMs;
        int attempts = 0;
        SocketError lastErr = SocketError.Success;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            attempts++;
            try
            {
                bindAction();
                return new BindRetryResult(true, attempts, sw.ElapsedMilliseconds, SocketError.Success, null);
            }
            catch (SocketException ex)
            {
                lastErr = ex.SocketErrorCode;
                if (!IsTransientBindError(ex.SocketErrorCode))
                {
                    string msg = ex.SocketErrorCode switch
                    {
                        SocketError.AddressAlreadyInUse => "Porta UDP già occupata da un'altra istanza VOCE o applicazione.",
                        SocketError.AccessDenied => "Accesso negato alla porta UDP. Verifica firewall o permessi.",
                        _ => $"Errore socket UDP ({ex.SocketErrorCode}): {ex.Message}"
                    };
                    return new BindRetryResult(false, attempts, sw.ElapsedMilliseconds, ex.SocketErrorCode, msg);
                }

                if (sw.Elapsed >= timeout)
                {
                    return new BindRetryResult(
                        false,
                        attempts,
                        sw.ElapsedMilliseconds,
                        ex.SocketErrorCode,
                        $"Indirizzo hotspot non pronto per il bind UDP entro {timeout.TotalSeconds:0.#} s ({ex.SocketErrorCode}).");
                }

                int delay = delays[Math.Min(attempts - 1, delays.Length - 1)];
                int remaining = (int)Math.Max(10, (timeout - sw.Elapsed).TotalMilliseconds);
                await Task.Delay(Math.Min(delay, remaining), ct).ConfigureAwait(false);
            }
        }
    }
}

public sealed record ActiveHotspotInfo(
    bool CreatedByVoce,
    string Ssid,
    string SecurityLabel, // "WPA3" o "WPA2"
    string Passphrase,
    string RequestedBandLabel,
    string VirtualAdapterName,
    string LocalIpv4,
    string SubnetCidr,
    bool MainWifiStillConnected,
    string StatusMessage,
    HotspotBindDiagnostics? Diagnostics = null);

public sealed record HotspotOperationResult(
    bool Success,
    ActiveHotspotInfo? Info,
    string Message,
    bool ShouldOfferSystemSettings = false);

public sealed record HotspotStopResult(
    bool Success,
    string FinalState,
    string Message,
    bool StillRunning);

public enum HotspotReconcileKind
{
    Off,
    ReclaimedVoceHotspot,
    ExternalHotspotActive,
    TransitionTimeout,
    Unavailable
}

public sealed record HotspotReconcileResult(
    HotspotReconcileKind Kind,
    ActiveHotspotInfo? Info,
    string? ExternalSsid,
    string WindowsState,
    string Message);

/// <summary>
/// Gestisce l'hotspot del PC tramite WinRT NetworkOperatorTetheringManager.
/// - Ripete IsBandSupported ad ogni avvio.
/// - Preferisce 6 GHz + WPA3, poi 5 GHz + WPA3 (o WPA2). Propone 2,4 GHz solo su scelta esplicita.
/// - Usa StartTetheringAsync(sessionConfig) se disponibile per non alterare la configurazione di sistema.
/// - Non sostituisce né spegne MAI hotspot preesistenti non creati da Voce.
/// - Identifica dinamicamente l'interfaccia virtuale e il suo IPv4 senza gateway fissi.
/// </summary>
public sealed class HotspotManager
{
    private readonly HotspotOwnershipStore _ownershipStore;
    private readonly HotspotProfileStore _profileStore;
    private NetworkOperatorTetheringManager? _manager;
    private bool _createdByVoce;
    private volatile bool _startInProgressOwnedByVoce;
    private string? _startingSsid;
    private HashSet<string> _preExistingAdapterIds = new(StringComparer.OrdinalIgnoreCase);

    public HotspotManager(HotspotOwnershipStore? ownershipStore = null, HotspotProfileStore? profileStore = null)
    {
        _ownershipStore = ownershipStore ?? new HotspotOwnershipStore();
        _profileStore = profileStore ?? new HotspotProfileStore();
    }

    public HotspotProfileRecord RotateStableProfile() =>
        _profileStore.Rotate(GenerateSessionSsid, GenerateSessionPassphrase);

    public ActiveHotspotInfo? CurrentInfo { get; private set; }
    public HotspotBindDiagnostics? LastDiagnostics { get; private set; }
    public string? LastPersistenceWarning { get; private set; }
    public bool CreatedByVoce => _createdByVoce || _startInProgressOwnedByVoce;

    /// <summary>
    /// Rivalida sempre la proprietà sullo stato corrente di Windows (SSID reale attivo).
    /// Se l'SSID reale è vuoto/illeggibile restituisce Uncertain (mai spegnere o sovrascrivere).
    /// Se in memoria c'era un SSID VOCE ma Windows segnala un SSID diverso, restituisce ExternalReplaced.
    /// </summary>
    public static HotspotOwnershipDecision EvaluateOwnership(
        string? memoryExpectedSsid,
        HotspotOwnershipRecord? persistedRecord,
        string? actualWindowsSsid)
    {
        if (string.IsNullOrWhiteSpace(actualWindowsSsid))
            return HotspotOwnershipDecision.Uncertain;

        string? expected = !string.IsNullOrWhiteSpace(memoryExpectedSsid)
            ? memoryExpectedSsid
            : persistedRecord?.Ssid;

        if (string.IsNullOrWhiteSpace(expected))
            return HotspotOwnershipDecision.ExternalUnowned;

        if (string.Equals(actualWindowsSsid, expected, StringComparison.Ordinal))
            return HotspotOwnershipDecision.OwnedByVoce;

        return !string.IsNullOrWhiteSpace(memoryExpectedSsid)
            ? HotspotOwnershipDecision.ExternalReplaced
            : HotspotOwnershipDecision.ExternalUnowned;
    }

    private void RecordPersistenceResult(OwnershipStoreResult res)
    {
        LastPersistenceWarning = res.Success ? null : res.ErrorMessage;
    }

    private void ClearLocalOwnershipState(bool clearStore)
    {
        _createdByVoce = false;
        _startInProgressOwnedByVoce = false;
        _startingSsid = null;
        CurrentInfo = null;
        if (clearStore) RecordPersistenceResult(_ownershipStore.Clear());
    }

    public HotspotCapabilities ProbeCapabilities()
    {
        // Esclude il tethering USB del telefono (RNDIS/NCM/Android) e adattatori virtuali/VPN
        // per evitare di ricondividere al telefono la sua stessa connessione USB.
        var (profile, onlyUsbTether) = SelectBestHostUplinkProfile();
        var (wifiConn, wifiName) = CheckMainWifiCoexistence();

        if (profile is null)
        {
            return new HotspotCapabilities(
                HasInternetProfile: false,
                ProfileName: onlyUsbTether ? "(solo tethering USB del telefono)" : "(nessuno)",
                IsAlreadyRunning: false,
                Supports6Ghz: false,
                Supports5Ghz: false,
                Supports24Ghz: false,
                SupportsWpa3: false,
                SupportsWpa3Transition: false,
                SupportsSessionConfig: HasSessionConfigApi(),
                MainWifiConnected: wifiConn,
                MainWifiName: wifiName,
                OnlyUsbTetherUplink: onlyUsbTether);
        }

        try
        {
            var mgr = NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
            _manager = mgr;
            bool running = mgr.TetheringOperationalState == TetheringOperationalState.On;

            bool sup6 = false, sup5 = false, sup24 = false;
            bool supWpa3 = false, supWpa3T = false;
            var hasSession = HasSessionConfigApi();
            if (hasSession)
            {
                var sc = new NetworkOperatorTetheringSessionAccessPointConfiguration();
                sup6 = SafeCall(() => sc.IsBandSupported(TetheringWiFiBand.SixGigahertz));
                sup5 = SafeCall(() => sc.IsBandSupported(TetheringWiFiBand.FiveGigahertz));
                sup24 = SafeCall(() => sc.IsBandSupported(TetheringWiFiBand.TwoPointFourGigahertz));
                supWpa3 = SafeCall(() => sc.IsAuthenticationKindSupported(TetheringWiFiAuthenticationKind.Wpa3));
                supWpa3T = SafeCall(() => sc.IsAuthenticationKindSupported(TetheringWiFiAuthenticationKind.Wpa3TransitionMode));
            }
            else
            {
                var cfg = mgr.GetCurrentAccessPointConfiguration();
                sup6 = SafeCall(() => cfg.IsBandSupported(TetheringWiFiBand.SixGigahertz));
                sup5 = SafeCall(() => cfg.IsBandSupported(TetheringWiFiBand.FiveGigahertz));
                sup24 = SafeCall(() => cfg.IsBandSupported(TetheringWiFiBand.TwoPointFourGigahertz));
                supWpa3 = SafeCall(() => cfg.IsAuthenticationKindSupported(TetheringWiFiAuthenticationKind.Wpa3));
                supWpa3T = SafeCall(() => cfg.IsAuthenticationKindSupported(TetheringWiFiAuthenticationKind.Wpa3TransitionMode));
            }

            return new HotspotCapabilities(
                HasInternetProfile: true,
                ProfileName: profile.ProfileName ?? "Rete attiva",
                IsAlreadyRunning: running,
                Supports6Ghz: sup6,
                Supports5Ghz: sup5,
                Supports24Ghz: sup24,
                SupportsWpa3: supWpa3,
                SupportsWpa3Transition: supWpa3T,
                SupportsSessionConfig: hasSession,
                MainWifiConnected: wifiConn,
                MainWifiName: wifiName);
        }
        catch (Exception ex)
        {
            return new HotspotCapabilities(
                HasInternetProfile: true,
                ProfileName: $"{profile.ProfileName} (errore probe: {ex.HResult:X8})",
                IsAlreadyRunning: false,
                Supports6Ghz: false,
                Supports5Ghz: false,
                Supports24Ghz: false,
                SupportsWpa3: false,
                SupportsWpa3Transition: false,
                SupportsSessionConfig: HasSessionConfigApi(),
                MainWifiConnected: wifiConn,
                MainWifiName: wifiName);
        }
    }

    public async Task<TetheringOperationalState> WaitForTransitionCompleteAsync(
        NetworkOperatorTetheringManager mgr,
        TimeSpan timeout,
        CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (mgr.TetheringOperationalState == TetheringOperationalState.InTransition && sw.Elapsed < timeout)
        {
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
        return mgr.TetheringOperationalState;
    }

    /// <summary>
    /// Legge lo stato effettivo dell'hotspot Windows e riconcilia la proprietà dopo un riavvio o crash.
    /// - Off: pulisce stato locale e record di ownership.
    /// - On + SSID corrispondente al record DPAPI di VOCE: recupera l'hotspot esistente e trova IPv4 bindabile.
    /// - On + nessun record o SSID diverso: considera l'hotspot esterno e NON lo tocca né lo spegne.
    /// </summary>
    public async Task<HotspotReconcileResult> ReconcileStateAsync(CancellationToken ct = default)
    {
        var caps = ProbeCapabilities();
        var mgr = _manager;
        if (!caps.HasInternetProfile || mgr is null)
        {
            return new HotspotReconcileResult(
                HotspotReconcileKind.Unavailable,
                null,
                null,
                "Unavailable",
                caps.OnlyUsbTetherUplink
                    ? "L'unica rete attiva è il tethering USB del telefono."
                    : "Nessun profilo di rete attivo per verificare l'hotspot Windows.");
        }

        TetheringOperationalState state = await WaitForTransitionCompleteAsync(mgr, TimeSpan.FromSeconds(10), ct);
        if (state == TetheringOperationalState.InTransition)
        {
            return new HotspotReconcileResult(
                HotspotReconcileKind.TransitionTimeout,
                null,
                null,
                state.ToString(),
                "L'hotspot Windows è rimasto in transizione oltre 10 s. Attendi qualche secondo e riprova.");
        }

        if (state == TetheringOperationalState.Off)
        {
            ClearLocalOwnershipState(clearStore: true);
            return new HotspotReconcileResult(
                HotspotReconcileKind.Off,
                null,
                null,
                "Off",
                "Hotspot Windows spento.");
        }

        // state == On: rivalida SEMPRE l'SSID effettivo di Windows prima di riusare CurrentInfo!
        string? activeSsid = SafeGetCurrentApSsid(mgr);
        var saved = _ownershipStore.Load();
        string? memoryExpected = CurrentInfo?.Ssid ?? _startingSsid;
        var ownership = EvaluateOwnership(memoryExpected, saved, activeSsid);

        if (ownership == HotspotOwnershipDecision.OwnedByVoce)
        {
            if (_createdByVoce && CurrentInfo is { } cur)
            {
                return new HotspotReconcileResult(
                    HotspotReconcileKind.ReclaimedVoceHotspot,
                    cur,
                    null,
                    "On",
                    cur.StatusMessage);
            }

            if (saved is not null)
            {
                var found = await FindRecoveryHotspotAdapterAsync(saved, TimeSpan.FromSeconds(6), ct);
                if (found.Ip is not null)
                {
                    _createdByVoce = true;
                    _startInProgressOwnedByVoce = false;
                    _startingSsid = saved.Ssid;
                    var (wifiStillUp, _) = CheckMainWifiCoexistence();
                    var diag = new HotspotBindDiagnostics(
                        RequestedBandLabel: saved.RequestedBandLabel,
                        AppliedBandLabel: saved.RequestedBandLabel,
                        WinRtStatus: "Reclaimed",
                        VirtualAdapterName: found.Name ?? saved.VirtualAdapterName,
                        InterfaceIndex: found.IfIndex,
                        OperationalStatus: found.OpStatus,
                        LocalIpv4: found.Ip,
                        IpDetectMs: found.ElapsedMs,
                        BindReadyMs: found.ElapsedMs,
                        BindProbeAttempts: found.Attempts,
                        LastSocketError: "Success",
                        TotalMs: found.ElapsedMs,
                        RequestedAuthKind: saved.SecurityLabel,
                        ActualAuthKind: MapAuthKindToLabel(SafeGetCurrentAuthKind(mgr)),
                        PersistenceWarning: LastPersistenceWarning);
                    LastDiagnostics = diag;

                    var info = new ActiveHotspotInfo(
                        CreatedByVoce: true,
                        Ssid: saved.Ssid,
                        SecurityLabel: saved.SecurityLabel,
                        Passphrase: saved.Passphrase,
                        RequestedBandLabel: saved.RequestedBandLabel,
                        VirtualAdapterName: found.Name ?? saved.VirtualAdapterName,
                        LocalIpv4: found.Ip,
                        SubnetCidr: found.Cidr ?? saved.SubnetCidr,
                        MainWifiStillConnected: wifiStillUp,
                        StatusMessage: $"Hotspot VOCE recuperato ({saved.Ssid}) su {found.Name} ({found.Ip})",
                        Diagnostics: diag);
                    CurrentInfo = info;

                    RecordPersistenceResult(_ownershipStore.Save(saved with
                    {
                        OwnerPid = Environment.ProcessId,
                        State = "Active",
                        VirtualAdapterName = info.VirtualAdapterName,
                        LocalIpv4 = info.LocalIpv4,
                        SubnetCidr = info.SubnetCidr,
                        UpdatedUtc = DateTimeOffset.UtcNow
                    }));

                    return new HotspotReconcileResult(
                        HotspotReconcileKind.ReclaimedVoceHotspot,
                        info,
                        null,
                        "On",
                        info.StatusMessage);
                }
            }
        }

        // Hotspot attivo ma proprietà persa/sostituita/esterna o incerta: NON toccare né spegnere!
        ClearLocalOwnershipState(clearStore: true);
        string ssidLabel = string.IsNullOrWhiteSpace(activeSsid) ? "sconosciuto" : activeSsid;
        string msg = ownership switch
        {
            HotspotOwnershipDecision.ExternalReplaced =>
                $"L'hotspot VOCE non è più attivo ed è stato sostituito da un altro hotspot Windows ({ssidLabel}). Per sicurezza VOCE non lo spegne né lo sovrascrive.",
            HotspotOwnershipDecision.Uncertain =>
                "È attivo un hotspot Windows di cui non è possibile verificare l'SSID (proprietà incerta). Per sicurezza VOCE non lo spegne né lo sovrascrive.",
            _ =>
                $"È già attivo un hotspot mobile di Windows ({ssidLabel}) non riconducibile a VOCE. Per sicurezza VOCE non lo spegne né lo sovrascrive: disattivalo dalle Impostazioni di Windows o usa la rete Wi-Fi esistente (LAN)."
        };
        return new HotspotReconcileResult(
            HotspotReconcileKind.ExternalHotspotActive,
            null,
            activeSsid,
            "On",
            msg);
    }

    public async Task<HotspotOperationResult> StartSessionHotspotAsync(RequestedBand bandRequest, CancellationToken ct = default)
    {
        var totalSw = System.Diagnostics.Stopwatch.StartNew();
        var rec = await ReconcileStateAsync(ct);
        if (rec.Kind == HotspotReconcileKind.ReclaimedVoceHotspot && rec.Info is { } reclaimed)
            return new HotspotOperationResult(true, reclaimed, reclaimed.StatusMessage, false);
        if (rec.Kind == HotspotReconcileKind.ExternalHotspotActive)
            return new HotspotOperationResult(false, null, rec.Message, ShouldOfferSystemSettings: true);
        if (rec.Kind == HotspotReconcileKind.TransitionTimeout)
            return new HotspotOperationResult(false, null, rec.Message, ShouldOfferSystemSettings: true);

        var caps = ProbeCapabilities();
        if (!caps.HasInternetProfile)
        {
            string reason = caps.OnlyUsbTetherUplink
                ? "L'unica connessione Internet attiva è il tethering USB del telefono. Per evitare di condividere il telefono su sé stesso, connetti il PC al Wi-Fi/Ethernet oppure continua in modalità USB-C."
                : "Windows richiede un profilo di rete attivo per avviare l'hotspot mobile. Apri le impostazioni Hotspot mobile oppure connetti il PC a una rete.";
            return new HotspotOperationResult(
                false, null,
                reason,
                ShouldOfferSystemSettings: true);
        }

        var mgr = _manager;
        if (mgr is null)
        {
            return new HotspotOperationResult(
                false, null,
                "Impossibile creare NetworkOperatorTetheringManager (verifica capability wiFiControl / pacchetto MSIX).",
                ShouldOfferSystemSettings: true);
        }

        // Mai sostituire un hotspot già attivo non creato da Voce
        if (mgr.TetheringOperationalState == TetheringOperationalState.On && !_createdByVoce)
        {
            return new HotspotOperationResult(
                false, null,
                "È già attivo un hotspot mobile di Windows. Voce non lo sostituisce né lo spegne. Disattivalo manualmente o usa un'interfaccia locale.",
                ShouldOfferSystemSettings: true);
        }

        // Scelta banda secondo regola: 6 GHz -> 5 GHz -> 2,4 GHz solo su scelta esplicita
        TetheringWiFiBand chosenBand;
        string bandLabel;
        if (bandRequest == RequestedBand.Prefer6Ghz && caps.Supports6Ghz)
        {
            chosenBand = TetheringWiFiBand.SixGigahertz;
            bandLabel = "6 GHz (richiesta)";
        }
        else if (bandRequest == RequestedBand.TwoPointFourGhzExplicit && caps.Supports24Ghz)
        {
            chosenBand = TetheringWiFiBand.TwoPointFourGigahertz;
            bandLabel = "2,4 GHz (scelta esplicita)";
        }
        else if (caps.Supports5Ghz)
        {
            chosenBand = TetheringWiFiBand.FiveGigahertz;
            bandLabel = bandRequest == RequestedBand.Prefer6Ghz
                ? "5 GHz (6 GHz non supportata dal driver)"
                : "5 GHz (richiesta)";
        }
        else
        {
            return new HotspotOperationResult(
                false, null,
                "L'adattatore Wi-Fi non segnala supporto per 5 GHz o 6 GHz. Per usare 2,4 GHz selezionala esplicitamente.",
                ShouldOfferSystemSettings: true);
        }

        var stableProfile = _profileStore.GetOrCreate(GenerateSessionSsid, GenerateSessionPassphrase);
        string ssid = stableProfile.Ssid;
        string passphrase = stableProfile.Passphrase;
        var (authKind, secLabel) = ChooseAuthKind(caps);

        _preExistingAdapterIds = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .Select(n => n.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        _startInProgressOwnedByVoce = true;
        _startingSsid = ssid;
        RecordPersistenceResult(_ownershipStore.Save(new HotspotOwnershipRecord(
            Ssid: ssid,
            Passphrase: passphrase,
            SecurityLabel: secLabel,
            RequestedBandLabel: bandLabel,
            VirtualAdapterName: string.Empty,
            LocalIpv4: string.Empty,
            SubnetCidr: string.Empty,
            OwnerPid: Environment.ProcessId,
            State: "Starting",
            UpdatedUtc: DateTimeOffset.UtcNow)));

        try
        {
            ct.ThrowIfCancellationRequested();
            NetworkOperatorTetheringOperationResult op;
            if (caps.SupportsSessionConfig)
            {
                var sessionCfg = new NetworkOperatorTetheringSessionAccessPointConfiguration
                {
                    Ssid = ssid,
                    Passphrase = passphrase,
                    Band = chosenBand,
                    AuthenticationKind = authKind,
                };
                op = await mgr.StartTetheringAsync(sessionCfg).AsTask();
            }
            else
            {
                var cfg = mgr.GetCurrentAccessPointConfiguration();
                cfg.Ssid = ssid;
                cfg.Passphrase = passphrase;
                cfg.Band = chosenBand;
                cfg.AuthenticationKind = authKind;
                await mgr.ConfigureAccessPointAsync(cfg).AsTask();
                op = await mgr.StartTetheringAsync().AsTask();
            }

            if (ct.IsCancellationRequested)
            {
                await StopIfCreatedByVoceAsync(CancellationToken.None);
                throw new OperationCanceledException(ct);
            }

            if (op.Status != TetheringOperationStatus.Success)
            {
                if (chosenBand == TetheringWiFiBand.SixGigahertz && caps.Supports5Ghz &&
                    mgr.TetheringOperationalState == TetheringOperationalState.Off)
                {
                    _startInProgressOwnedByVoce = false;
                    _ownershipStore.Clear();
                    return await StartSessionHotspotAsync(RequestedBand.FiveGhz, ct);
                }
                _startInProgressOwnedByVoce = false;
                _ownershipStore.Clear();
                string detail = string.IsNullOrWhiteSpace(op.AdditionalErrorMessage)
                    ? op.Status.ToString()
                    : $"{op.Status}: {op.AdditionalErrorMessage}";
                LastDiagnostics = new HotspotBindDiagnostics(
                    RequestedBandLabel: bandRequest.ToString(),
                    AppliedBandLabel: bandLabel,
                    WinRtStatus: detail,
                    VirtualAdapterName: "—",
                    InterfaceIndex: -1,
                    OperationalStatus: mgr.TetheringOperationalState.ToString(),
                    LocalIpv4: "—",
                    IpDetectMs: 0,
                    BindReadyMs: 0,
                    BindProbeAttempts: 0,
                    LastSocketError: "—",
                    TotalMs: totalSw.ElapsedMilliseconds);
                return new HotspotOperationResult(
                    false, null,
                    $"Windows ha bloccato l'avvio dell'hotspot ({detail}).",
                    ShouldOfferSystemSettings: true);
            }

            // Attendi che l'interfaccia virtuale ottenga un IPv4 EFFETTIVAMENTE bindabile UDP (evita WSAEADDRNOTAVAIL a freddo)
            var (adapterName, ip, cidr, ifIndex, opStatus, ipDetectMs, bindReadyMs, probeAttempts, lastSockErr) =
                await WaitForVirtualHotspotIpv4Async(TimeSpan.FromSeconds(10), ct);
            if (ip is null)
            {
                // Rollback verificato e osservabile: segnala esplicitamente se Windows risulta ancora On
                var rb = await StopIfCreatedByVoceAsync(CancellationToken.None);
                LastDiagnostics = new HotspotBindDiagnostics(
                    RequestedBandLabel: bandRequest.ToString(),
                    AppliedBandLabel: bandLabel,
                    WinRtStatus: op.Status.ToString(),
                    VirtualAdapterName: adapterName ?? "Non rilevata",
                    InterfaceIndex: ifIndex,
                    OperationalStatus: opStatus,
                    LocalIpv4: "—",
                    IpDetectMs: ipDetectMs,
                    BindReadyMs: bindReadyMs,
                    BindProbeAttempts: probeAttempts,
                    LastSocketError: lastSockErr.ToString(),
                    TotalMs: totalSw.ElapsedMilliseconds,
                    RequestedAuthKind: secLabel,
                    ActualAuthKind: MapAuthKindToLabel(SafeGetCurrentAuthKind(mgr)),
                    PersistenceWarning: LastPersistenceWarning);
                string rbNote = rb.StillRunning
                    ? $"ATTENZIONE: rollback non completato — Windows risulta ancora {rb.FinalState} ({rb.Message})."
                    : "Rollback completato (Windows Off).";
                return new HotspotOperationResult(
                    false, null,
                    $"Hotspot avviato, ma l'indirizzo IPv4 non è diventato disponibile/bindabile entro 10 s (err={lastSockErr}, tentativi={probeAttempts}). {rbNote}",
                    ShouldOfferSystemSettings: true);
            }

            // Rileggi l'effettiva modalità di autenticazione applicata da Windows dopo StartTetheringAsync
            var actualAuthKind = SafeGetCurrentAuthKind(mgr);
            string actualSecLabel = actualAuthKind is not null ? MapAuthKindToLabel(actualAuthKind.Value) : secLabel;

            _createdByVoce = true;
            _startInProgressOwnedByVoce = false;
            var (wifiStillUp, _) = CheckMainWifiCoexistence();
            RecordPersistenceResult(_ownershipStore.Save(new HotspotOwnershipRecord(
                Ssid: ssid,
                Passphrase: passphrase,
                SecurityLabel: actualSecLabel,
                RequestedBandLabel: bandLabel,
                VirtualAdapterName: adapterName ?? "Non rilevata",
                LocalIpv4: ip,
                SubnetCidr: cidr ?? string.Empty,
                OwnerPid: Environment.ProcessId,
                State: "Active",
                UpdatedUtc: DateTimeOffset.UtcNow)));

            var diag = new HotspotBindDiagnostics(
                RequestedBandLabel: bandRequest.ToString(),
                AppliedBandLabel: bandLabel,
                WinRtStatus: op.Status.ToString(),
                VirtualAdapterName: adapterName ?? "Non rilevata",
                InterfaceIndex: ifIndex,
                OperationalStatus: opStatus,
                LocalIpv4: ip,
                IpDetectMs: ipDetectMs,
                BindReadyMs: bindReadyMs,
                BindProbeAttempts: probeAttempts,
                LastSocketError: lastSockErr.ToString(),
                TotalMs: totalSw.ElapsedMilliseconds,
                RequestedAuthKind: secLabel,
                ActualAuthKind: actualSecLabel,
                PersistenceWarning: LastPersistenceWarning);
            LastDiagnostics = diag;

            var info = new ActiveHotspotInfo(
                CreatedByVoce: true,
                Ssid: ssid,
                SecurityLabel: actualSecLabel,
                Passphrase: passphrase,
                RequestedBandLabel: bandLabel,
                VirtualAdapterName: adapterName ?? "Non rilevata",
                LocalIpv4: ip,
                SubnetCidr: cidr ?? string.Empty,
                MainWifiStillConnected: wifiStillUp,
                StatusMessage: $"Hotspot attivo ({bandLabel}, {actualSecLabel}) su {adapterName} ({ip})",
                Diagnostics: diag);

            CurrentInfo = info;
            return new HotspotOperationResult(true, info, info.StatusMessage, ShouldOfferSystemSettings: false);
        }
        catch (OperationCanceledException)
        {
            await StopIfCreatedByVoceAsync(CancellationToken.None);
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            _startInProgressOwnedByVoce = false;
            _ownershipStore.Clear();
            return new HotspotOperationResult(
                false, null,
                $"Accesso negato all'API hotspot Windows (0x{ex.HResult:X8}). Avvia il pacchetto MSIX con capability wiFiControl oppure apri le impostazioni Hotspot mobile.",
                ShouldOfferSystemSettings: true);
        }
        catch (Exception ex)
        {
            if (_startInProgressOwnedByVoce)
                await StopIfCreatedByVoceAsync(CancellationToken.None);
            return new HotspotOperationResult(
                false, null,
                $"Errore avvio hotspot (0x{ex.HResult:X8}): {ex.Message}",
                ShouldOfferSystemSettings: true);
        }
    }

    public async Task<HotspotStopResult> StopIfCreatedByVoceAsync(CancellationToken ct = default)
    {
        if (_manager is null)
            ProbeCapabilities();

        var mgr = _manager;
        var saved = _ownershipStore.Load();
        string? memoryExpected = CurrentInfo?.Ssid ?? _startingSsid;
        bool hadAnyOwnership = _createdByVoce || _startInProgressOwnedByVoce || saved is not null;

        if (!hadAnyOwnership)
        {
            string st = mgr?.TetheringOperationalState.ToString() ?? "Unknown";
            return new HotspotStopResult(true, st, "Nessun hotspot creato da VOCE da spegnere.", StillRunning: false);
        }

        if (mgr is null)
        {
            return new HotspotStopResult(
                false,
                "Unavailable",
                "Impossibile verificare lo stato dell'hotspot Windows durante la chiusura.",
                StillRunning: true);
        }

        try
        {
            var state = await WaitForTransitionCompleteAsync(mgr, TimeSpan.FromSeconds(8), ct);
            if (state == TetheringOperationalState.Off)
            {
                ClearLocalOwnershipState(clearStore: true);
                return new HotspotStopResult(true, "Off", "Hotspot creato da VOCE spento (Windows Off).", StillRunning: false);
            }

            // RC9: rivalida SEMPRE l'SSID reale di Windows ANCHE se ownedByMemory è true!
            string? activeSsid = SafeGetCurrentApSsid(mgr);
            var decision = EvaluateOwnership(memoryExpected, saved, activeSsid);
            if (decision != HotspotOwnershipDecision.OwnedByVoce)
            {
                ClearLocalOwnershipState(clearStore: true);
                string msg = decision switch
                {
                    HotspotOwnershipDecision.ExternalReplaced =>
                        $"L'hotspot VOCE è stato sostituito da un hotspot esterno ({activeSsid}): lasciato acceso senza modifiche.",
                    HotspotOwnershipDecision.Uncertain =>
                        "Impossibile confermare la proprietà dell'hotspot attivo (SSID non leggibile): lasciato acceso senza modifiche.",
                    _ =>
                        $"L'hotspot attivo ({activeSsid ?? "sconosciuto"}) appartiene a un'altra app e non è stato toccato."
                };
                return new HotspotStopResult(true, state.ToString(), msg, StillRunning: false);
            }

            var res = await mgr.StopTetheringAsync().AsTask();
            var finalState = await WaitForTransitionCompleteAsync(mgr, TimeSpan.FromSeconds(10), ct);
            var pollSw = System.Diagnostics.Stopwatch.StartNew();
            while (finalState != TetheringOperationalState.Off && pollSw.Elapsed < TimeSpan.FromSeconds(10))
            {
                await Task.Delay(200, ct).ConfigureAwait(false);
                finalState = mgr.TetheringOperationalState;
            }

            if (finalState == TetheringOperationalState.Off)
            {
                ClearLocalOwnershipState(clearStore: true);
                return new HotspotStopResult(true, "Off", "Hotspot creato da VOCE spento (Windows Off).", StillRunning: false);
            }

            string errDetail = string.IsNullOrWhiteSpace(res.AdditionalErrorMessage)
                ? $"WinRT={res.Status}, statoFinale={finalState}"
                : $"WinRT={res.Status} ({res.AdditionalErrorMessage}), statoFinale={finalState}";
            return new HotspotStopResult(
                false,
                finalState.ToString(),
                $"Windows non ha ancora spento l'hotspot VOCE ({errDetail}).",
                StillRunning: true);
        }
        catch (Exception ex)
        {
            string finalSt = "Unknown";
            try { finalSt = mgr.TetheringOperationalState.ToString(); } catch { }
            bool stillRunning = finalSt != "Off";
            return new HotspotStopResult(
                !stillRunning,
                finalSt,
                $"Errore spegnimento hotspot: {ex.Message}",
                StillRunning: stillRunning);
        }
    }

    public static (string AdapterName, string Ip, string Cidr)? GetActiveLocalLanIpv4()
    {
        var interfaces = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                        n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet &&
                        !IsExcludedAdapter(n))
            .OrderByDescending(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);

        foreach (var ni in interfaces)
        {
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var b = ua.Address.GetAddressBytes();
                bool isPrivate = b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
                if (!isPrivate) continue;
                int prefix = ua.PrefixLength is > 0 and <= 32 ? ua.PrefixLength : 24;
                return (ni.Name, ua.Address.ToString(), ComputeNetworkCidr(ua.Address, prefix));
            }
        }
        return null;
    }

    public static void OpenWindowsHotspotSettings()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "ms-settings:network-mobilehotspot",
                UseShellExecute = true,
            });
        }
        catch { }
    }

    public static bool TryProbeUdpBindable(IPAddress ip, out SocketError error)
    {
        try
        {
            using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            probe.Bind(new IPEndPoint(ip, 0));
            error = SocketError.Success;
            return true;
        }
        catch (SocketException ex)
        {
            error = ex.SocketErrorCode;
            return false;
        }
    }

    private async Task<(string? Name, string? Ip, string? Cidr, int IfIndex, string OpStatus, long IpDetectMs, long BindReadyMs, int ProbeAttempts, SocketError LastErr)>
        WaitForVirtualHotspotIpv4Async(TimeSpan timeout, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long ipDetectMs = 0;
        int probeAttempts = 0;
        SocketError lastErr = SocketError.Success;
        string? lastAdapter = null;
        int lastIfIndex = -1;
        string lastOpStatus = "Unknown";

        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            var found = FindVirtualHotspotAdapter();
            if (found.Ip is not null)
            {
                lastAdapter = found.Name;
                lastIfIndex = found.IfIndex;
                lastOpStatus = found.OpStatus;
                if (ipDetectMs == 0) ipDetectMs = sw.ElapsedMilliseconds;

                if (IPAddress.TryParse(found.Ip, out var parsed))
                {
                    probeAttempts++;
                    if (TryProbeUdpBindable(parsed, out lastErr))
                    {
                        return (found.Name, found.Ip, found.Cidr, found.IfIndex, found.OpStatus, ipDetectMs, sw.ElapsedMilliseconds, probeAttempts, SocketError.Success);
                    }
                    if (!SocketBindRetryHelper.IsTransientBindError(lastErr))
                    {
                        return (found.Name, null, null, found.IfIndex, found.OpStatus, ipDetectMs, sw.ElapsedMilliseconds, probeAttempts, lastErr);
                    }
                }
            }
            await Task.Delay(200, ct);
        }
        return (lastAdapter, null, null, lastIfIndex, lastOpStatus, ipDetectMs, sw.ElapsedMilliseconds, probeAttempts, lastErr);
    }

    private (string? Name, string? Ip, string? Cidr, int IfIndex, string OpStatus) FindVirtualHotspotAdapter()
    {
        var all = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .OrderByDescending(n => !_preExistingAdapterIds.Contains(n.Id))
            .ThenByDescending(n => n.Description.Contains("Wi-Fi Direct Virtual Adapter", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(n => n.Name.Contains("Local Area Connection", StringComparison.OrdinalIgnoreCase));

        foreach (var ni in all)
        {
            if (IsVirtualOrVpnAdapter(ni) && !ni.Description.Contains("Wi-Fi Direct Virtual Adapter", StringComparison.OrdinalIgnoreCase) &&
                !ni.Description.Contains("Hosted Network", StringComparison.OrdinalIgnoreCase)) continue;
            bool looksVirtual = !_preExistingAdapterIds.Contains(ni.Id) ||
                                ni.Description.Contains("Wi-Fi Direct Virtual Adapter", StringComparison.OrdinalIgnoreCase) ||
                                ni.Description.Contains("Hosted Network", StringComparison.OrdinalIgnoreCase);
            if (!looksVirtual) continue;
            if (IsUsbTetherAdapter(ni)) continue;

            var ipProps = ni.GetIPProperties();
            int ifIndex = -1;
            try { ifIndex = ipProps.GetIPv4Properties()?.Index ?? -1; } catch { }

            foreach (var ua in ipProps.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var b = ua.Address.GetAddressBytes();
                bool isPrivate = b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
                if (!isPrivate) continue;
                int prefix = ua.PrefixLength is > 0 and <= 32 ? ua.PrefixLength : 24;
                string cidr = ComputeNetworkCidr(ua.Address, prefix);
                return (ni.Name, ua.Address.ToString(), cidr, ifIndex, ni.OperationalStatus.ToString());
            }
        }
        return (null, null, null, -1, "Down");
    }

    private static (ConnectionProfile? Profile, bool OnlyUsbTether) SelectBestHostUplinkProfile()
    {
        var profiles = NetworkInformation.GetConnectionProfiles().ToList();
        var nics = NetworkInterface.GetAllNetworkInterfaces();
        bool sawUsbTetherInternet = false;

        NetworkInterface? FindNic(ConnectionProfile p)
        {
            try
            {
                Guid id = p.NetworkAdapter?.NetworkAdapterId ?? Guid.Empty;
                if (id == Guid.Empty) return null;
                return nics.FirstOrDefault(n => Guid.TryParse(n.Id, out var nicId) && nicId == id);
            }
            catch { return null; }
        }

        var usable = new List<(ConnectionProfile Profile, int Priority)>();
        foreach (var p in profiles)
        {
            var level = p.GetNetworkConnectivityLevel();
            var nic = FindNic(p);
            if (nic != null && IsUsbTetherAdapter(nic))
            {
                if (level == NetworkConnectivityLevel.InternetAccess) sawUsbTetherInternet = true;
                continue;
            }
            if (nic != null && IsVirtualOrVpnAdapter(nic)) continue;

            if (p.IsWlanConnectionProfile && level == NetworkConnectivityLevel.InternetAccess)
                usable.Add((p, 1));
            else if (nic?.NetworkInterfaceType == NetworkInterfaceType.Ethernet && level == NetworkConnectivityLevel.InternetAccess)
                usable.Add((p, 2));
            else if (p.IsWlanConnectionProfile && level != NetworkConnectivityLevel.None)
                usable.Add((p, 3));
            else if (p.IsWlanConnectionProfile)
                usable.Add((p, 4)); // Profilo WLAN salvato anche se disconnesso (es. unico Internet = USB tether telefono)
        }

        var best = usable.OrderBy(x => x.Priority).FirstOrDefault().Profile;
        return (best, best is null && sawUsbTetherInternet);
    }

    internal static bool IsUsbTetherAdapter(NetworkInterface ni)
    {
        string text = $"{ni.Name} {ni.Description}";
        return text.Contains("RNDIS", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Remote NDIS", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("NCM", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Android", StringComparison.OrdinalIgnoreCase) ||
               (text.Contains("USB", StringComparison.OrdinalIgnoreCase) && ni.NetworkInterfaceType != NetworkInterfaceType.Wireless80211);
    }

    internal static bool IsVirtualOrVpnAdapter(NetworkInterface ni)
    {
        string text = $"{ni.Name} {ni.Description}";
        return text.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("vEthernet", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("NordLynx", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("TAP-", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("OpenVPN", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Loopback", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Virtual", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsExcludedAdapter(NetworkInterface ni)
        => IsUsbTetherAdapter(ni) || IsVirtualOrVpnAdapter(ni);

    private static string ComputeNetworkCidr(IPAddress ip, int prefixLength)
    {
        uint addr = BitConverter.ToUInt32(ip.GetAddressBytes().Reverse().ToArray(), 0);
        uint mask = prefixLength == 0 ? 0 : uint.MaxValue << (32 - prefixLength);
        uint net = addr & mask;
        byte[] netBytes = BitConverter.GetBytes(net).Reverse().ToArray();
        return $"{new IPAddress(netBytes)}/{prefixLength}";
    }

    private static (bool Connected, string Name) CheckMainWifiCoexistence()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.NetworkInterfaceType != NetworkInterfaceType.Wireless80211) continue;
            if (ni.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)) continue;
            if (ni.OperationalStatus == OperationalStatus.Up)
                return (true, ni.Name);
        }
        return (false, "(disconnesso)");
    }

    private static (TetheringWiFiAuthenticationKind Kind, string Label) ChooseAuthKind(HotspotCapabilities caps)
    {
        // Preferisce WPA3 TransitionMode quando supportato (consente fallback WPA2 automatico su Android senza riavvio)
        if (caps.SupportsWpa3Transition) return (TetheringWiFiAuthenticationKind.Wpa3TransitionMode, "WPA3T");
        if (caps.SupportsWpa3) return (TetheringWiFiAuthenticationKind.Wpa3, "WPA3");
        return (TetheringWiFiAuthenticationKind.Wpa2, "WPA2");
    }

    private static string MapAuthKindToLabel(TetheringWiFiAuthenticationKind? kind) => kind switch
    {
        TetheringWiFiAuthenticationKind.Wpa3TransitionMode => "WPA3T",
        TetheringWiFiAuthenticationKind.Wpa3 => "WPA3",
        TetheringWiFiAuthenticationKind.Wpa2 => "WPA2",
        _ => "WPA2"
    };

    private static TetheringWiFiAuthenticationKind? SafeGetCurrentAuthKind(NetworkOperatorTetheringManager mgr)
    {
        try { return mgr.GetCurrentAccessPointConfiguration()?.AuthenticationKind; }
        catch { return null; }
    }

    private static bool HasSessionConfigApi() =>
        SafeCall(() => ApiInformation.IsTypePresent("Windows.Networking.NetworkOperators.NetworkOperatorTetheringSessionAccessPointConfiguration"));

    private static string GenerateSessionSsid()
    {
        byte[] rnd = RandomNumberGenerator.GetBytes(3);
        return $"Voce-{Convert.ToHexString(rnd)}";
    }

    private static string GenerateSessionPassphrase()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        byte[] rnd = RandomNumberGenerator.GetBytes(16);
        char[] chars = new char[16];
        for (int i = 0; i < chars.Length; i++) chars[i] = alphabet[rnd[i] % alphabet.Length];
        return new string(chars);
    }

    private static string? SafeGetCurrentApSsid(NetworkOperatorTetheringManager mgr)
    {
        try { return mgr.GetCurrentAccessPointConfiguration()?.Ssid; }
        catch { return null; }
    }

    private async Task<(string? Name, string? Ip, string? Cidr, int IfIndex, string OpStatus, long ElapsedMs, int Attempts)>
        FindRecoveryHotspotAdapterAsync(HotspotOwnershipRecord saved, TimeSpan timeout, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int attempts = 0;
        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            attempts++;
            var candidate = FindRecoveryHotspotCandidate(saved);
            if (candidate.Ip is not null && IPAddress.TryParse(candidate.Ip, out var parsed))
            {
                if (TryProbeUdpBindable(parsed, out _))
                    return (candidate.Name, candidate.Ip, candidate.Cidr, candidate.IfIndex, candidate.OpStatus, sw.ElapsedMilliseconds, attempts);
            }
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
        return (null, null, null, -1, "Down", sw.ElapsedMilliseconds, attempts);
    }

    private static (string? Name, string? Ip, string? Cidr, int IfIndex, string OpStatus) FindRecoveryHotspotCandidate(HotspotOwnershipRecord saved)
    {
        var all = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && !IsUsbTetherAdapter(n))
            .OrderByDescending(n => !string.IsNullOrEmpty(saved.VirtualAdapterName) &&
                                    string.Equals(n.Name, saved.VirtualAdapterName, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(n => n.Description.Contains("Wi-Fi Direct Virtual Adapter", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(n => n.Name.Contains("Local Area Connection", StringComparison.OrdinalIgnoreCase));

        foreach (var ni in all)
        {
            var ipProps = ni.GetIPProperties();
            int ifIndex = -1;
            try { ifIndex = ipProps.GetIPv4Properties()?.Index ?? -1; } catch { }

            foreach (var ua in ipProps.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                string ipStr = ua.Address.ToString();
                bool exactIpMatch = !string.IsNullOrEmpty(saved.LocalIpv4) && string.Equals(ipStr, saved.LocalIpv4, StringComparison.Ordinal);
                bool isWindowsIcs = ipStr.StartsWith("192.168.137.", StringComparison.Ordinal);
                if (!exactIpMatch && !isWindowsIcs) continue;
                int prefix = ua.PrefixLength is > 0 and <= 32 ? ua.PrefixLength : 24;
                return (ni.Name, ipStr, ComputeNetworkCidr(ua.Address, prefix), ifIndex, ni.OperationalStatus.ToString());
            }
        }
        return (null, null, null, -1, "Down");
    }

    private static bool SafeCall(Func<bool> f)
    {
        try { return f(); } catch { return false; }
    }
}
