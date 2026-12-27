// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

namespace Voce.Transport;

public enum ActivePathKind
{
    None,
    WifiHotspot,
    WifiLan,
    UsbC
}

public sealed record PathMigrationDecision(
    bool Accepted,
    ActivePathKind ActivePath,
    long Generation,
    string ReasonIt);

/// <summary>
/// Coordinatore unico della migrazione tra percorsi di trasporto (Wi-Fi <-> USB-C).
/// - Mantiene generazione, identità peer verificata, isteresi di 10 s dopo switch riuscito.
/// - Prepara il canale candidato senza interrompere quello attivo; annulla senza impatto se fallisce.
/// </summary>
public sealed class TransportMigrationCoordinator
{
    public const double HysteresisSeconds = 10.0;
    public const double UsbStabilityThresholdSeconds = 2.0;

    private readonly object _lock = new();
    private string? _activePeerFingerprint;
    private ActivePathKind _activePath = ActivePathKind.None;
    private long _generation = 1;
    private DateTimeOffset _lastSwitchAtUtc = DateTimeOffset.MinValue;
    private ActivePathKind? _candidatePath;
    private string? _candidatePeerFingerprint;

    public ActivePathKind ActivePath { get { lock (_lock) return _activePath; } }
    public long Generation { get { lock (_lock) return _generation; } }
    public string? ActivePeerFingerprint { get { lock (_lock) return _activePeerFingerprint; } }

    public void AttachPrimary(string peerFingerprintHex, ActivePathKind path)
    {
        lock (_lock)
        {
            _activePeerFingerprint = peerFingerprintHex.Trim().ToLowerInvariant();
            _activePath = path;
            _generation++;
            _candidatePath = null;
            _candidatePeerFingerprint = null;
            _lastSwitchAtUtc = DateTimeOffset.UtcNow;
        }
    }

    public PathMigrationDecision BeginCandidate(string peerFingerprintHex, ActivePathKind candidatePath, DateTimeOffset nowUtc, bool manualOverride = false, bool primaryLost = false)
    {
        string norm = peerFingerprintHex.Trim().ToLowerInvariant();
        lock (_lock)
        {
            if (_activePath == ActivePathKind.None || _activePeerFingerprint is null)
            {
                _candidatePath = candidatePath;
                _candidatePeerFingerprint = norm;
                return new PathMigrationDecision(true, _activePath, _generation, "Nessun percorso attivo: candidato pronto.");
            }
            if (!string.Equals(_activePeerFingerprint, norm, StringComparison.OrdinalIgnoreCase))
            {
                return new PathMigrationDecision(false, _activePath, _generation, "Identità peer diversa: cambio automatico rifiutato.");
            }
            if (candidatePath == _activePath)
            {
                return new PathMigrationDecision(false, _activePath, _generation, "Percorso già attivo.");
            }
            if (!manualOverride && !primaryLost && (nowUtc - _lastSwitchAtUtc).TotalSeconds < HysteresisSeconds)
            {
                return new PathMigrationDecision(false, _activePath, _generation, "Isteresi anti-oscillazione attiva (10 s).");
            }
            _candidatePath = candidatePath;
            _candidatePeerFingerprint = norm;
            return new PathMigrationDecision(true, _activePath, _generation, $"Candidato {candidatePath} in preparazione.");
        }
    }

    public PathMigrationDecision CommitCandidate(DateTimeOffset nowUtc)
    {
        lock (_lock)
        {
            if (_candidatePath is null || _candidatePeerFingerprint is null)
            {
                return new PathMigrationDecision(false, _activePath, _generation, "Nessun candidato da confermare.");
            }
            _activePath = _candidatePath.Value;
            _activePeerFingerprint = _candidatePeerFingerprint;
            _generation++;
            _lastSwitchAtUtc = nowUtc;
            _candidatePath = null;
            _candidatePeerFingerprint = null;
            return new PathMigrationDecision(true, _activePath, _generation, $"Migrazione completata su {_activePath}.");
        }
    }

    public void AbortCandidate()
    {
        lock (_lock)
        {
            _candidatePath = null;
            _candidatePeerFingerprint = null;
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _activePeerFingerprint = null;
            _activePath = ActivePathKind.None;
            _candidatePath = null;
            _candidatePeerFingerprint = null;
        }
    }
}
