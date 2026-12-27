// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

namespace Voce.Sync;

public sealed class SyncedVideoFrame
{
    public byte[] Nv12Data = [];
    public int ByteLength;
    public int Width;
    public int Height;
    public ulong FrameId;
    public long CaptureNs;
    public long ReleasePcNs;
    public bool IsScreen;
}

/// <summary>
/// Coda di playout sincronizzata su QPC (RC13) con pool zero-alloc (max 8 slot per stream).
/// Rilascia i frame Camera e Schermo esattamente al tempo programmato `PC(T) + D - qV`
/// (allineato al millisecondo con l'audio Opus/WASAPI), abbinando per timestamp più vicino
/// quando entrambe le sorgenti sono attive.
/// </summary>
public sealed class SyncedVideoPlayoutQueue : IDisposable
{
    public const int MaxSlotsPerStream = 8;
    public const long MaxHoldNs = 260_000_000L; // mai accumulare più di 260 ms

    private readonly object _lock = new();
    private readonly Queue<SyncedVideoFrame> _cameraQueue = new(MaxSlotsPerStream);
    private readonly Queue<SyncedVideoFrame> _screenQueue = new(MaxSlotsPerStream);
    private readonly Stack<SyncedVideoFrame> _pool = new(MaxSlotsPerStream * 2 + 4);
    private readonly Thread _pacerThread;
    private readonly ManualResetEventSlim _signal = new(false);
    private volatile bool _disposed;

    public Action<SyncedVideoFrame, SyncedVideoFrame>? OnCompositeReady { get; set; }
    public Action<SyncedVideoFrame>? OnSingleFrameReady { get; set; }

    public int CameraDepth { get { lock (_lock) return _cameraQueue.Count; } }
    public int ScreenDepth { get { lock (_lock) return _screenQueue.Count; } }

    public SyncedVideoPlayoutQueue()
    {
        _pacerThread = new Thread(PacerLoop)
        {
            IsBackground = true,
            Name = "Voce-SyncPacer",
            Priority = ThreadPriority.AboveNormal
        };
        _pacerThread.Start();
    }

    public void EnqueueCamera(byte[] nv12, int width, int height, ulong frameId, long captureNs, long releasePcNs) =>
        EnqueueInternal(_cameraQueue, isScreen: false, nv12, width, height, frameId, captureNs, releasePcNs);

    public void EnqueueScreen(byte[] nv12, int width, int height, ulong frameId, long captureNs, long releasePcNs) =>
        EnqueueInternal(_screenQueue, isScreen: true, nv12, width, height, frameId, captureNs, releasePcNs);

    private void EnqueueInternal(
        Queue<SyncedVideoFrame> queue,
        bool isScreen,
        byte[] nv12,
        int width,
        int height,
        ulong frameId,
        long captureNs,
        long releasePcNs)
    {
        if (_disposed) return;
        int need = width * height * 3 / 2;
        if (nv12.Length < need || need <= 0) return;

        long nowNs = QpcClock.NowNs();
        long clampedRelease = releasePcNs <= 0 ? nowNs : Math.Min(releasePcNs, nowNs + MaxHoldNs);

        lock (_lock)
        {
            if (queue.Count >= MaxSlotsPerStream)
            {
                var dropped = queue.Dequeue();
                _pool.Push(dropped);
            }
            var slot = _pool.Count > 0 ? _pool.Pop() : new SyncedVideoFrame();
            if (slot.Nv12Data.Length < need) slot.Nv12Data = new byte[need];
            Buffer.BlockCopy(nv12, 0, slot.Nv12Data, 0, need);
            slot.ByteLength = need;
            slot.Width = width;
            slot.Height = height;
            slot.FrameId = frameId;
            slot.CaptureNs = captureNs;
            slot.ReleasePcNs = clampedRelease;
            slot.IsScreen = isScreen;
            queue.Enqueue(slot);
        }
        _signal.Set();
    }

    public void Reset()
    {
        lock (_lock)
        {
            while (_cameraQueue.Count > 0) _pool.Push(_cameraQueue.Dequeue());
            while (_screenQueue.Count > 0) _pool.Push(_screenQueue.Dequeue());
        }
    }

    private void PacerLoop()
    {
        while (!_disposed)
        {
            SyncedVideoFrame? single = null;
            SyncedVideoFrame? compScreen = null;
            SyncedVideoFrame? compCam = null;
            int waitMs = 4;

            lock (_lock)
            {
                long nowNs = QpcClock.NowNs();
                bool camDue = _cameraQueue.Count > 0 && _cameraQueue.Peek().ReleasePcNs <= nowNs;
                bool scrDue = _screenQueue.Count > 0 && _screenQueue.Peek().ReleasePcNs <= nowNs;

                if (scrDue && camDue)
                {
                    // Abbinamento nearest-timestamp quando entrambi sono scaduti
                    compScreen = _screenQueue.Dequeue();
                    compCam = PopNearestByCaptureNs(_cameraQueue, compScreen.CaptureNs);
                }
                else if (scrDue)
                {
                    if (_cameraQueue.Count > 0)
                    {
                        compScreen = _screenQueue.Dequeue();
                        compCam = PopNearestByCaptureNs(_cameraQueue, compScreen.CaptureNs);
                    }
                    else
                    {
                        single = _screenQueue.Dequeue();
                    }
                }
                else if (camDue)
                {
                    if (_screenQueue.Count > 0)
                    {
                        compCam = _cameraQueue.Dequeue();
                        compScreen = PopNearestByCaptureNs(_screenQueue, compCam.CaptureNs);
                    }
                    else
                    {
                        single = _cameraQueue.Dequeue();
                    }
                }
                else
                {
                    long nextNs = long.MaxValue;
                    if (_cameraQueue.Count > 0) nextNs = Math.Min(nextNs, _cameraQueue.Peek().ReleasePcNs);
                    if (_screenQueue.Count > 0) nextNs = Math.Min(nextNs, _screenQueue.Peek().ReleasePcNs);
                    if (nextNs < long.MaxValue)
                    {
                        long remMs = Math.Max(1L, (nextNs - nowNs + 500_000L) / 1_000_000L);
                        waitMs = (int)Math.Min(8L, remMs);
                    }
                    else
                    {
                        waitMs = 10;
                    }
                }
            }

            if (compScreen is not null && compCam is not null)
            {
                try { OnCompositeReady?.Invoke(compScreen, compCam); }
                finally
                {
                    lock (_lock)
                    {
                        _pool.Push(compScreen);
                        _pool.Push(compCam);
                    }
                }
                continue;
            }

            if (single is not null)
            {
                try { OnSingleFrameReady?.Invoke(single); }
                finally
                {
                    lock (_lock) _pool.Push(single);
                }
                continue;
            }

            _signal.Wait(waitMs);
            _signal.Reset();
        }
    }

    private static SyncedVideoFrame PopNearestByCaptureNs(Queue<SyncedVideoFrame> queue, long targetCaptureNs)
    {
        if (queue.Count == 1 || targetCaptureNs <= 0)
            return queue.Dequeue();

        SyncedVideoFrame? best = queue.Dequeue();
        long bestDiff = Math.Abs(best.CaptureNs - targetCaptureNs);
        while (queue.Count > 0)
        {
            var next = queue.Peek();
            long diff = Math.Abs(next.CaptureNs - targetCaptureNs);
            if (diff <= bestDiff)
            {
                // Scarta il vecchio frame rimasto troppo indietro rispetto al target
                queue.Dequeue();
                best = next;
                bestDiff = diff;
            }
            else
            {
                break;
            }
        }
        return best;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _signal.Set();
        try { _pacerThread.Join(300); } catch { }
        Reset();
        _signal.Dispose();
    }
}
