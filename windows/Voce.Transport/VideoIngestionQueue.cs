// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Diagnostics;
using System.Threading.Channels;

namespace Voce.Transport;

public readonly record struct QueuedVideoPacket(
    long SessionGeneration,
    long EnqueuedAtMs,
    VideoRtpPacketEvent Packet);

/// <summary>
/// Coda video singolo produttore / singolo consumatore basata su BoundedChannelFullMode.Wait (TryWrite non bloccante).
/// Garantisce:
/// - rilevazione esatta dello scarto (nessun falso true come DropWrite);
/// - limiti simultanei in pacchetti, byte e ms di permanenza;
/// - overflow gestito su confini di AU (mai drop parziali silenziosi);
/// - notifica di overflow e cambio generazione consumati esclusivamente sul thread worker (nessuna race col depacketizer).
/// </summary>
public sealed class VideoIngestionQueue
{
    public const int DefaultMaxPackets = 2048;
    public const long DefaultMaxBytes = 4 * 1024 * 1024;
    public const int DefaultMaxAgeMs = 120;

    private readonly Channel<QueuedVideoPacket> _channel;
    private readonly int _maxPackets;
    private readonly long _maxBytes;
    private readonly int _maxAgeMs;
    private readonly Func<long> _clockMs;
    private readonly Action<long>? _onOverflowDetected;

    private long _queuedPackets;
    private long _queuedBytes;
    private long _queueOverflows;
    private long _packetsDroppedInOverflowAu;
    private long _staleAgeDrops;
    private long _staleGenerationDrops;
    private long _activeGeneration = 1;
    private long _pendingOverflowGeneration;
    private volatile bool _droppingOverflowAu;

    public long ActiveGeneration => Volatile.Read(ref _activeGeneration);
    public long QueueDepthPackets => Math.Max(0, Interlocked.Read(ref _queuedPackets));
    public long QueueDepthBytes => Math.Max(0, Interlocked.Read(ref _queuedBytes));
    public long QueueOverflows => Interlocked.Read(ref _queueOverflows);
    public long PacketsDroppedInOverflowAu => Interlocked.Read(ref _packetsDroppedInOverflowAu);
    public long StaleAgeDrops => Interlocked.Read(ref _staleAgeDrops);
    public long StaleGenerationDrops => Interlocked.Read(ref _staleGenerationDrops);
    public int MaxPackets => _maxPackets;
    public long MaxBytes => _maxBytes;
    public int MaxAgeMs => _maxAgeMs;

    public VideoIngestionQueue(
        int maxPackets = DefaultMaxPackets,
        long maxBytes = DefaultMaxBytes,
        int maxAgeMs = DefaultMaxAgeMs,
        Func<long>? clockMsProvider = null,
        Action<long>? onOverflowDetected = null)
    {
        _maxPackets = Math.Max(1, maxPackets);
        _maxBytes = Math.Max(1024, maxBytes);
        _maxAgeMs = Math.Max(1, maxAgeMs);
        _clockMs = clockMsProvider ?? (() => Stopwatch.GetTimestamp() * 1000L / Stopwatch.Frequency);
        _onOverflowDetected = onOverflowDetected;

        // BoundedChannelFullMode.Wait garantisce che TryWrite restituisca FALSE esattamente quando la coda e piena.
        _channel = Channel.CreateBounded<QueuedVideoPacket>(new BoundedChannelOptions(_maxPackets)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = true
        });
    }

    public bool TryEnqueue(long sessionGeneration, VideoRtpPacketEvent evt)
    {
        if (sessionGeneration != Volatile.Read(ref _activeGeneration))
        {
            Interlocked.Increment(ref _staleGenerationDrops);
            return false;
        }

        if (_droppingOverflowAu)
        {
            Interlocked.Increment(ref _packetsDroppedInOverflowAu);
            if (evt.Marker) _droppingOverflowAu = false;
            return false;
        }

        int payloadLen = evt.Payload.Length;
        long nextBytes = Interlocked.Read(ref _queuedBytes) + payloadLen;
        if (nextBytes > _maxBytes)
        {
            SignalOverflow(sessionGeneration, evt.Marker);
            return false;
        }

        var item = new QueuedVideoPacket(sessionGeneration, _clockMs(), evt);
        if (!_channel.Writer.TryWrite(item))
        {
            SignalOverflow(sessionGeneration, evt.Marker);
            return false;
        }

        Interlocked.Increment(ref _queuedPackets);
        Interlocked.Add(ref _queuedBytes, payloadLen);
        return true;
    }

    private void SignalOverflow(long sessionGeneration, bool marker)
    {
        Interlocked.Increment(ref _queueOverflows);
        _droppingOverflowAu = !marker;
        Interlocked.Exchange(ref _pendingOverflowGeneration, sessionGeneration);
        _onOverflowDetected?.Invoke(sessionGeneration);
    }

    public void InvalidateGeneration(long newGeneration)
    {
        Volatile.Write(ref _activeGeneration, newGeneration);
        _droppingOverflowAu = false;
        Interlocked.Exchange(ref _pendingOverflowGeneration, 0);
        while (_channel.Reader.TryRead(out var discarded))
        {
            Interlocked.Decrement(ref _queuedPackets);
            Interlocked.Add(ref _queuedBytes, -discarded.Packet.Payload.Length);
        }
        Interlocked.Exchange(ref _queuedPackets, 0);
        Interlocked.Exchange(ref _queuedBytes, 0);
    }

    public void ResetStats()
    {
        Interlocked.Exchange(ref _queueOverflows, 0);
        Interlocked.Exchange(ref _packetsDroppedInOverflowAu, 0);
        Interlocked.Exchange(ref _staleAgeDrops, 0);
        Interlocked.Exchange(ref _staleGenerationDrops, 0);
    }

    public bool ConsumePendingOverflow(long currentGeneration)
    {
        long gen = Interlocked.Exchange(ref _pendingOverflowGeneration, 0);
        return gen != 0 && gen == currentGeneration;
    }

    public bool TryDequeue(out QueuedVideoPacket item)
    {
        while (_channel.Reader.TryRead(out var candidate))
        {
            DecrementCounters(candidate);
            if (candidate.SessionGeneration != Volatile.Read(ref _activeGeneration))
            {
                Interlocked.Increment(ref _staleGenerationDrops);
                continue;
            }
            if (_clockMs() - candidate.EnqueuedAtMs > _maxAgeMs)
            {
                Interlocked.Increment(ref _staleAgeDrops);
                Interlocked.Exchange(ref _pendingOverflowGeneration, candidate.SessionGeneration);
                continue;
            }
            item = candidate;
            return true;
        }
        item = default;
        return false;
    }

    public async ValueTask<bool> WaitToReadAsync(CancellationToken ct)
        => await _channel.Reader.WaitToReadAsync(ct).ConfigureAwait(false);

    public void Complete() => _channel.Writer.TryComplete();

    private void DecrementCounters(in QueuedVideoPacket item)
    {
        Interlocked.Decrement(ref _queuedPackets);
        Interlocked.Add(ref _queuedBytes, -item.Packet.Payload.Length);
    }
}
