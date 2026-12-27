// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

namespace Voce.Transport;

public sealed record ReassembledHevcAccessUnit(
    uint RtpTimestamp,
    long CaptureNs,
    bool IsKeyFrame,
    byte[] AnnexBBytes);

/// <summary>
/// Depacketizer HEVC conforme a RFC 7798 (Single NAL Unit + Fragmentation Units FU type 49).
/// Blindato contro:
/// - gap tra AU, wrap 65535->0, duplicati gia bufferizzati, pacchetti fuori ordine (finestra limitata + timeout monotono);
/// - emissione multi-AU su drenaggio reorder senza sovrascritture;
/// - FU con S=E=1, origType >= 48, continuazioni incoerenti, Single NAL durante FU aperta, F=1 o temporal_id_plus1=0;
/// - gap intra-frame su IDR frammentato (frammento finale mai accettato come IDR completo);
/// - P-frame orfani dopo avvio, Reset(), overflow o perdita (discard fino a IDR integro).
/// </summary>
public sealed class HevcRtpDepacketizer
{
    public const int PtHevcVideo = 98;
    public const int NalTypeVps = 32;
    public const int NalTypeSps = 33;
    public const int NalTypePps = 34;
    public const int NalTypeIdrWRadl = 19;
    public const int NalTypeIdrNLp = 20;
    public const int NalTypeCra = 21;
    public const int NalTypeFu = 49;
    public const int DefaultMaxReorderWindow = 8;

    private static readonly byte[] StartCode = [0, 0, 0, 1];
    private readonly int _maxAccessUnitBytes;
    private readonly int _reorderTimeoutMs;
    private readonly int _maxReorderWindow;
    private readonly int _nackDelayMs;
    private readonly int _nackRetryMs;
    private readonly Func<long> _clockMs;
    private readonly bool _requireParameterSetsForIdr;

    private readonly MemoryStream _auStream = new(128 * 1024);
    private readonly MemoryStream _fuStream = new(64 * 1024);
    private readonly Dictionary<ushort, BufferedRtpPacket> _reorderBuffer = new();
    private readonly Queue<ReassembledHevcAccessUnit> _readyQueue = new();
    private readonly Dictionary<ushort, PendingNackState> _pendingNack = new();

    private sealed class PendingNackState
    {
        public long FirstSeenMs;
        public long LastSentMs = -1;
    }

    private bool _fuInProgress;
    private int _fuOrigType = -1;
    private bool _auCorrupted;
    private bool _auHasKeyFrame;
    private bool _auHasVps;
    private bool _auHasSps;
    private bool _auHasPps;
    private bool _hasVps;
    private bool _hasSps;
    private bool _hasPps;
    private bool _discardUntilIdr = true;
    private uint _currentTimestamp;
    private bool _hasActiveTimestamp;
    private uint _corruptedTimestamp;
    private bool _hasCorruptedTimestamp;
    private long _currentCaptureNs;
    private ushort _expectedSeq;
    private bool _hasExpectedSeq;

    public long PacketsReceived { get; private set; }
    public long CompleteAccessUnits { get; private set; }
    public long IncompleteAccessUnitsDropped { get; private set; }
    public long SeqGaps { get; private set; }
    public long ReorderTimeouts { get; private set; }
    public long DuplicatesDropped { get; private set; }
    public long OutOfOrderRecovered { get; private set; }
    public long DiscardedUntilIdr { get; private set; }
    public bool NeedsIdr { get; private set; } = true;
    public bool IsDiscardingUntilIdr => _discardUntilIdr;
    public bool HasPendingReorder => _reorderBuffer.Count > 0;
    public int PendingReorderCount => _reorderBuffer.Count;
    public int PendingReadyAccessUnitsCount => _readyQueue.Count;
    public bool HasParameterSets => _hasVps && _hasSps && _hasPps;

    /// <summary>
    /// Invocato quando un intervallo di numeri di sequenza mancanti resta assente
    /// oltre il ritardo di grazia (riordino Wi-Fi) o va ritentato. Start/end sono
    /// inclusivi e possono attraversare il wrap 65535 -> 0. Il chiamante richiede
    /// la ritrasmissione (NACK) dei pacchetti per evitare scarti e tempeste di IDR.
    /// </summary>
    public Action<ushort, ushort>? MissingRangeDetected { get; set; }

    private sealed record BufferedRtpPacket(
        ushort Seq,
        uint Timestamp,
        bool Marker,
        long CaptureNs,
        byte[] Payload,
        long BufferedAtMs);

    public HevcRtpDepacketizer(
        int maxAccessUnitBytes = 4 * 1024 * 1024,
        int reorderTimeoutMs = 45,
        Func<long>? clockMsProvider = null,
        bool requireParameterSetsForIdr = false,
        int maxReorderWindow = DefaultMaxReorderWindow,
        int nackDelayMs = 18,
        int nackRetryMs = 45)
    {
        _maxAccessUnitBytes = maxAccessUnitBytes;
        _reorderTimeoutMs = Math.Max(1, reorderTimeoutMs);
        _maxReorderWindow = Math.Max(1, maxReorderWindow);
        _nackDelayMs = Math.Max(0, nackDelayMs);
        _nackRetryMs = Math.Max(1, nackRetryMs);
        _clockMs = clockMsProvider ?? (() => Environment.TickCount64);
        _requireParameterSetsForIdr = requireParameterSetsForIdr;
    }

    public void ClearNeedsIdr() => NeedsIdr = false;

    public bool TryDequeueReadyAccessUnit(out ReassembledHevcAccessUnit? au)
    {
        if (_readyQueue.Count > 0)
        {
            au = _readyQueue.Dequeue();
            return true;
        }
        au = null;
        return false;
    }

    /// <summary>
    /// Deve essere chiamato esclusivamente dal worker consumatore singolo quando la coda segnala overflow.
    /// </summary>
    public void MarkQueueOverflow()
    {
        DropCurrentAu();
        _reorderBuffer.Clear();
        _pendingNack.Clear();
        _readyQueue.Clear();
        _hasExpectedSeq = false;
        _hasCorruptedTimestamp = false;
        _discardUntilIdr = true;
        NeedsIdr = true;
    }

    /// <summary>
    /// Wrapper retrocompatibile: restituisce la prima AU pronta e accoda eventuali AU successive in _readyQueue
    /// leggibili con TryDequeueReadyAccessUnit.
    /// </summary>
    public ReassembledHevcAccessUnit? ProcessPacket(
        ushort sequenceNumber,
        uint rtpTimestamp,
        bool marker,
        long captureNs,
        ReadOnlySpan<byte> payload)
    {
        ProcessPacket(sequenceNumber, rtpTimestamp, marker, captureNs, payload, au => _readyQueue.Enqueue(au));
        return _readyQueue.Count > 0 ? _readyQueue.Dequeue() : null;
    }

    /// <summary>
    /// Restituisce tutte le AU completate in ordine da questo pacchetto (incluso drenaggio finestra di riordino).
    /// </summary>
    public IReadOnlyList<ReassembledHevcAccessUnit> ProcessPacketAll(
        ushort sequenceNumber,
        uint rtpTimestamp,
        bool marker,
        long captureNs,
        ReadOnlySpan<byte> payload)
    {
        List<ReassembledHevcAccessUnit>? list = null;
        ProcessPacket(sequenceNumber, rtpTimestamp, marker, captureNs, payload, au =>
        {
            list ??= new List<ReassembledHevcAccessUnit>(2);
            list.Add(au);
        });
        return list is null ? [] : list;
    }

    /// <summary>
    /// Core privo di sovrascrittura: emette ogni AU completa tramite callback nello stesso worker.
    /// </summary>
    public void ProcessPacket(
        ushort sequenceNumber,
        uint rtpTimestamp,
        bool marker,
        long captureNs,
        ReadOnlySpan<byte> payload,
        Action<ReassembledHevcAccessUnit> onAccessUnit)
    {
        FlushExpiredReorderInternal(onAccessUnit);
        PacketsReceived++;

        if (!_hasExpectedSeq)
        {
            _expectedSeq = sequenceNumber;
            _hasExpectedSeq = true;
        }

        ushort delta = unchecked((ushort)(sequenceNumber - _expectedSeq));
        if (delta == 0)
        {
            ProcessInOrderPacket(sequenceNumber, rtpTimestamp, marker, captureNs, payload, onAccessUnit);
            DrainConsecutiveBuffered(onAccessUnit);
            return;
        }

        // Pacchetto vecchio oppure duplicato gia presente nella finestra di riordino
        if (delta > 0x8000 || _reorderBuffer.ContainsKey(sequenceNumber))
        {
            DuplicatesDropped++;
            return;
        }

        // Pacchetto futuro entro la finestra di riordino
        if (delta <= _maxReorderWindow && _reorderBuffer.Count < _maxReorderWindow)
        {
            long nowMs = _clockMs();
            TrackMissingRanges(sequenceNumber, delta, nowMs);
            _pendingNack.Remove(sequenceNumber);
            _reorderBuffer[sequenceNumber] = new BufferedRtpPacket(
                sequenceNumber, rtpTimestamp, marker, captureNs, payload.ToArray(), nowMs);
            EmitDueNacks(nowMs);
            return;
        }

        // Gap confermato (inclusa perdita primo pacchetto AU, intera AU o frammento intra-frame)
        ConfirmGapAndJump(sequenceNumber);
        ProcessInOrderPacket(sequenceNumber, rtpTimestamp, marker, captureNs, payload, onAccessUnit);
        DrainConsecutiveBuffered(onAccessUnit);
    }

    /// <summary>
    /// Verifica la scadenza temporale della finestra di riordino senza bisogno di nuovi pacchetti.
    /// </summary>
    public void FlushExpiredReorder(Action<ReassembledHevcAccessUnit> onAccessUnit)
        => FlushExpiredReorderInternal(onAccessUnit);

    public IReadOnlyList<ReassembledHevcAccessUnit> FlushExpiredReorder()
    {
        List<ReassembledHevcAccessUnit>? list = null;
        FlushExpiredReorderInternal(au =>
        {
            list ??= new List<ReassembledHevcAccessUnit>(2);
            list.Add(au);
        });
        return list is null ? [] : list;
    }

    private void FlushExpiredReorderInternal(Action<ReassembledHevcAccessUnit> onAccessUnit)
    {
        if (_reorderBuffer.Count == 0)
        {
            if (_pendingNack.Count > 0) _pendingNack.Clear();
            return;
        }

        long nowMs = _clockMs();
        EmitDueNacks(nowMs);
        long oldestMs = long.MaxValue;
        ushort bestSeq = 0;
        ushort bestDelta = ushort.MaxValue;

        foreach (var kv in _reorderBuffer)
        {
            if (kv.Value.BufferedAtMs < oldestMs) oldestMs = kv.Value.BufferedAtMs;
            ushort d = unchecked((ushort)(kv.Key - _expectedSeq));
            if (d > 0 && d < 0x8000 && d < bestDelta)
            {
                bestDelta = d;
                bestSeq = kv.Key;
            }
        }

        if (nowMs - oldestMs < _reorderTimeoutMs) return;

        SeqGaps++;
        ReorderTimeouts++;
        MarkActiveTimestampCorrupted();
        _discardUntilIdr = true;
        NeedsIdr = true;
        DropCurrentAu();

        _pendingNack.Clear();
        if (bestDelta == ushort.MaxValue)
        {
            _reorderBuffer.Clear();
            return;
        }

        _expectedSeq = bestSeq;
        _hasExpectedSeq = true;
        DrainConsecutiveBuffered(onAccessUnit);
    }

    private void ConfirmGapAndJump(ushort targetSeq)
    {
        SeqGaps++;
        MarkActiveTimestampCorrupted();
        _auCorrupted = true;
        _discardUntilIdr = true;
        NeedsIdr = true;
        _reorderBuffer.Clear();
        _pendingNack.Clear();
        DropCurrentAu();
        _expectedSeq = targetSeq;
        _hasExpectedSeq = true;
    }

    /// <summary>
    /// Inoltra subito i NACK scaduti (usato anche dal timer del worker quando la coda e' vuota).
    /// </summary>
    public void FlushDueNacks() => EmitDueNacks(_clockMs());

    private void TrackMissingRanges(ushort futureSeq, ushort delta, long nowMs)
    {
        ushort seq = _expectedSeq;
        for (int i = 0; i < delta; i++)
        {
            if (!_reorderBuffer.ContainsKey(seq) && !_pendingNack.ContainsKey(seq))
                _pendingNack[seq] = new PendingNackState { FirstSeenMs = nowMs };
            seq = unchecked((ushort)(seq + 1));
        }
        EmitDueNacks(nowMs);
    }

    private void EmitDueNacks(long nowMs)
    {
        if (_pendingNack.Count == 0 || MissingRangeDetected is null) return;
        List<ushort>? due = null;
        foreach (var kv in _pendingNack)
        {
            var st = kv.Value;
            if (nowMs - st.FirstSeenMs >= _nackDelayMs &&
                (st.LastSentMs < 0 || nowMs - st.LastSentMs >= _nackRetryMs))
            {
                due ??= new List<ushort>(_pendingNack.Count);
                due.Add(kv.Key);
            }
        }
        if (due is null || due.Count == 0) return;
        if (due.Count > 1)
        {
            due.Sort((a, b) =>
                unchecked((ushort)(a - _expectedSeq)).CompareTo(unchecked((ushort)(b - _expectedSeq))));
        }

        ushort rangeStart = due[0];
        ushort rangeEnd = due[0];
        _pendingNack[due[0]].LastSentMs = nowMs;
        for (int i = 1; i < due.Count; i++)
        {
            ushort seq = due[i];
            _pendingNack[seq].LastSentMs = nowMs;
            if (unchecked((ushort)(seq - rangeEnd)) == 1)
            {
                rangeEnd = seq;
            }
            else
            {
                MissingRangeDetected(rangeStart, rangeEnd);
                rangeStart = seq;
                rangeEnd = seq;
            }
        }
        MissingRangeDetected(rangeStart, rangeEnd);
    }

    private void MarkActiveTimestampCorrupted()
    {
        if (_hasActiveTimestamp)
        {
            _corruptedTimestamp = _currentTimestamp;
            _hasCorruptedTimestamp = true;
        }
    }

    private void DrainConsecutiveBuffered(Action<ReassembledHevcAccessUnit> onAccessUnit)
    {
        while (_reorderBuffer.Count > 0 && _reorderBuffer.Remove(_expectedSeq, out var buffered))
        {
            OutOfOrderRecovered++;
            ProcessInOrderPacket(buffered.Seq, buffered.Timestamp, buffered.Marker, buffered.CaptureNs, buffered.Payload, onAccessUnit);
        }
        if (_reorderBuffer.Count == 0) _pendingNack.Clear();
    }

    private void ProcessInOrderPacket(
        ushort sequenceNumber,
        uint rtpTimestamp,
        bool marker,
        long captureNs,
        ReadOnlySpan<byte> payload,
        Action<ReassembledHevcAccessUnit> onAccessUnit)
    {
        _pendingNack.Remove(sequenceNumber);
        _expectedSeq = unchecked((ushort)(sequenceNumber + 1));

        if (!IsValidHevcRtpHeader(payload))
        {
            MarkCorruptedAndRequireIdr();
            if (marker) DropCurrentAu();
            return;
        }

        if (_hasActiveTimestamp && rtpTimestamp != _currentTimestamp)
        {
            // Cambio timestamp senza marker -> AU precedente incompleta
            MarkActiveTimestampCorrupted();
            DropCurrentAu();
        }

        if (!_hasActiveTimestamp)
        {
            _hasActiveTimestamp = true;
            _currentTimestamp = rtpTimestamp;
            _currentCaptureNs = captureNs;
            if (_hasCorruptedTimestamp && rtpTimestamp == _corruptedTimestamp)
            {
                // Frammento finale di un fotogramma gia colpito da gap: mai accettarlo come IDR completo
                _auCorrupted = true;
            }
            else if (_hasCorruptedTimestamp && rtpTimestamp != _corruptedTimestamp)
            {
                _hasCorruptedTimestamp = false;
            }
        }

        if (!_auCorrupted)
        {
            int nalType = (payload[0] >> 1) & 0x3F;
            if (nalType == NalTypeFu)
            {
                ProcessFuPayload(payload);
            }
            else if (nalType < 48)
            {
                if (_fuInProgress)
                {
                    // Single NAL in mezzo a una Fragmentation Unit aperta -> corrotto
                    MarkCorruptedAndRequireIdr();
                }
                else
                {
                    TrackNalType(nalType);
                    AppendNalToAu(payload);
                }
            }
            else
            {
                // Tipo NAL non supportato (es. AP 48, PACI 50, riservati)
                MarkCorruptedAndRequireIdr();
            }
        }

        if (marker)
        {
            if (!_auCorrupted && !_fuInProgress && _auStream.Length > 0)
            {
                if (_auHasVps) _hasVps = true;
                if (_auHasSps) _hasSps = true;
                if (_auHasPps) _hasPps = true;

                bool keyReady = _auHasKeyFrame && (!_requireParameterSetsForIdr || HasParameterSets);
                if (_discardUntilIdr && !keyReady)
                {
                    DiscardedUntilIdr++;
                    if (_auHasKeyFrame && _requireParameterSetsForIdr && !HasParameterSets)
                    {
                        NeedsIdr = true;
                    }
                    ResetCurrentAu();
                    return;
                }

                var au = new ReassembledHevcAccessUnit(
                    _currentTimestamp,
                    _currentCaptureNs,
                    _auHasKeyFrame,
                    _auStream.ToArray());
                ResetCurrentAu();
                CompleteAccessUnits++;
                if (au.IsKeyFrame)
                {
                    _discardUntilIdr = false;
                    NeedsIdr = false;
                }
                onAccessUnit(au);
                return;
            }
            DropCurrentAu();
        }
    }

    private static bool IsValidHevcRtpHeader(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 2) return false;
        // RFC 7798 §1.1.4: forbidden_zero_bit (F) == 0, TID (nuh_temporal_id_plus1) != 0
        if ((payload[0] & 0x80) != 0) return false;
        if ((payload[1] & 0x07) == 0) return false;
        return true;
    }

    private void TrackNalType(int nalType)
    {
        switch (nalType)
        {
            case NalTypeVps: _auHasVps = true; break;
            case NalTypeSps: _auHasSps = true; break;
            case NalTypePps: _auHasPps = true; break;
            case NalTypeIdrWRadl:
            case NalTypeIdrNLp:
                _auHasKeyFrame = true;
                break;
        }
    }

    private void ProcessFuPayload(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 4)
        {
            MarkCorruptedAndRequireIdr();
            return;
        }

        byte fuHeader = payload[2];
        bool isStart = (fuHeader & 0x80) != 0;
        bool isEnd = (fuHeader & 0x40) != 0;
        int origType = fuHeader & 0x3F;

        // RFC 7798 §4.4.3: S ed E non possono essere entrambi 1; FU non puo incapsulare AP/FU/riservati (>=48)
        if ((isStart && isEnd) || origType >= 48)
        {
            MarkCorruptedAndRequireIdr();
            return;
        }

        if (isStart)
        {
            if (_fuInProgress)
            {
                MarkCorruptedAndRequireIdr();
                return;
            }

            long initialLen = 2L + (payload.Length - 3);
            if (_auStream.Length + 4 + initialLen > _maxAccessUnitBytes)
            {
                MarkCorruptedAndRequireIdr();
                return;
            }

            _fuStream.SetLength(0);
            byte origH0 = (byte)((payload[0] & 0x81) | (origType << 1));
            byte origH1 = payload[1];
            _fuStream.WriteByte(origH0);
            _fuStream.WriteByte(origH1);
            _fuInProgress = true;
            _fuOrigType = origType;
            TrackNalType(origType);
        }
        else if (!_fuInProgress || origType != _fuOrigType)
        {
            MarkCorruptedAndRequireIdr();
            return;
        }

        int fragLen = payload.Length - 3;
        if (_auStream.Length + 4 + _fuStream.Length + fragLen > _maxAccessUnitBytes)
        {
            MarkCorruptedAndRequireIdr();
            return;
        }

        _fuStream.Write(payload[3..]);
        if (isEnd)
        {
            AppendNalToAu(_fuStream.GetBuffer().AsSpan(0, (int)_fuStream.Length));
            _fuStream.SetLength(0);
            _fuInProgress = false;
            _fuOrigType = -1;
        }
    }

    private void MarkCorruptedAndRequireIdr()
    {
        _auCorrupted = true;
        _fuInProgress = false;
        _fuOrigType = -1;
        _discardUntilIdr = true;
        NeedsIdr = true;
    }

    private void AppendNalToAu(ReadOnlySpan<byte> nal)
    {
        if (_auStream.Length + 4 + nal.Length > _maxAccessUnitBytes)
        {
            MarkCorruptedAndRequireIdr();
            return;
        }
        _auStream.Write(StartCode);
        _auStream.Write(nal);
    }

    private void DropCurrentAu()
    {
        if (_auStream.Length > 0 || _fuInProgress || _auCorrupted)
        {
            IncompleteAccessUnitsDropped++;
            _discardUntilIdr = true;
            NeedsIdr = true;
        }
        ResetCurrentAu();
    }

    /// <summary>
    /// Ripulisce lo stato della singola AU SENZA azzerare _hasExpectedSeq (i gap tra AU devono restare visibili!).
    /// </summary>
    private void ResetCurrentAu()
    {
        _auStream.SetLength(0);
        _fuStream.SetLength(0);
        _fuInProgress = false;
        _fuOrigType = -1;
        _auCorrupted = false;
        _auHasKeyFrame = false;
        _auHasVps = false;
        _auHasSps = false;
        _auHasPps = false;
        _hasActiveTimestamp = false;
    }

    public void ResetStats()
    {
        PacketsReceived = 0;
        CompleteAccessUnits = 0;
        IncompleteAccessUnitsDropped = 0;
        SeqGaps = 0;
        ReorderTimeouts = 0;
        DuplicatesDropped = 0;
        OutOfOrderRecovered = 0;
        DiscardedUntilIdr = 0;
    }

    public void Reset()
    {
        ResetCurrentAu();
        _reorderBuffer.Clear();
        _pendingNack.Clear();
        _readyQueue.Clear();
        _hasExpectedSeq = false;
        _expectedSeq = 0;
        _hasCorruptedTimestamp = false;
        _corruptedTimestamp = 0;
        _hasVps = false;
        _hasSps = false;
        _hasPps = false;
        _discardUntilIdr = true;
        NeedsIdr = true;
    }
}
