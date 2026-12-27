// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.clock

import java.util.concurrent.ConcurrentHashMap
import kotlin.math.abs

enum class SyncDomainQuality(val labelIt: String) {
    /** Camera2 SENSOR_INFO_TIMESTAMP_SOURCE == REALTIME + AudioTimestamp TIMEBASE_BOOTTIME. */
    REALTIME_COMMON("Sincronia reale"),
    /** Camera2 timestamp domain UNKNOWN: stima affine con avviso esplicito. */
    ESTIMATED("Sincronia stimata"),
    /** Solo Audio o Solo Video. */
    SINGLE_STREAM("Singolo flusso")
}

data class CaptureTimeRecord(
    val frameNumber: Long,
    val sensorStartNs: Long,
    val exposureNs: Long,
    val rollingShutterSkewNs: Long,
    val captureMidNs: Long,
    val ptsUs: Long
)

data class AudioTimestampAnchor(
    val framePosition: Long,
    val nanoTime: Long
)

/**
 * Coordinatore temporale comune in nanosecondi sul telefono (Sezione G1).
 * Usa esclusivamente orologi monotoni (elapsedRealtimeNanos / TIMEBASE_BOOTTIME), mai l'orologio civile.
 */
class CommonClockCoordinator(
    private val nominalSampleRateHz: Int = 48_000,
    private val maxAnchors: Int = 24,
    private val maxPtsMapSize: Int = 256
) {
    private val lock = Any()
    private val audioAnchors = ArrayDeque<AudioTimestampAnchor>(maxAnchors)
    private var estimatedSamplePeriodNs: Double = 1_000_000_000.0 / nominalSampleRateHz.toDouble()
    private var lastValidAnchor: AudioTimestampAnchor? = null

    private var cameraIsRealtime: Boolean = false
    private var unknownOffsetNs: Long = 0L
    private var unknownCalibrated: Boolean = false

    private val ptsToCapture = ConcurrentHashMap<Long, CaptureTimeRecord>()
    private val ptsOrder = ArrayDeque<Long>(maxPtsMapSize)

    @Volatile
    var syncQuality: SyncDomainQuality = SyncDomainQuality.SINGLE_STREAM
        private set

    fun configureCameraTimestampSource(isRealtime: Boolean) {
        synchronized(lock) {
            cameraIsRealtime = isRealtime
            syncQuality = if (isRealtime) {
                SyncDomainQuality.REALTIME_COMMON
            } else {
                SyncDomainQuality.ESTIMATED
            }
        }
    }

    /**
     * Da chiamare ad ogni riapertura di AudioRecord: invalida ancore e stima del periodo.
     */
    fun resetAudioAnchors() {
        synchronized(lock) {
            audioAnchors.clear()
            lastValidAnchor = null
            estimatedSamplePeriodNs = 1_000_000_000.0 / nominalSampleRateHz.toDouble()
        }
    }

    /**
     * Registra un'ancora AudioTimestamp(TIMEBASE_BOOTTIME) valida ed aggiorna la pendenza robusta (median-of-slopes).
     */
    fun recordAudioAnchor(framePosition: Long, nanoTime: Long) {
        if (framePosition < 0L || nanoTime <= 0L) return
        synchronized(lock) {
            val prev = lastValidAnchor
            if (prev != null && framePosition <= prev.framePosition) {
                return
            }
            if (audioAnchors.size >= maxAnchors) {
                audioAnchors.removeFirst()
            }
            val anchor = AudioTimestampAnchor(framePosition, nanoTime)
            audioAnchors.addLast(anchor)
            lastValidAnchor = anchor

            if (audioAnchors.size >= 4) {
                val slopes = ArrayList<Double>()
                val list = audioAnchors.toList()
                val nominal = 1_000_000_000.0 / nominalSampleRateHz.toDouble()
                for (i in 0 until list.size) {
                    for (j in i + 1 until list.size) {
                        val df = list[j].framePosition - list[i].framePosition
                        if (df >= nominalSampleRateHz / 20) { // >= 50 ms
                            val dt = (list[j].nanoTime - list[i].nanoTime).toDouble()
                            val period = dt / df.toDouble()
                            // Scarta outlier oltre +/- 500 ppm
                            if (abs(period - nominal) / nominal <= 0.0005) {
                                slopes.add(period)
                            }
                        }
                    }
                }
                if (slopes.isNotEmpty()) {
                    slopes.sort()
                    estimatedSamplePeriodNs = slopes[slopes.size / 2]
                }
            }
        }
    }

    fun getEstimatedSamplePeriodNs(): Double = synchronized(lock) { estimatedSamplePeriodNs }

    /**
     * Calcola Ta(n) = anchorNs + (n - anchorFrame) * periodoNs per il primo campione del blocco.
     */
    fun computeAudioTimestampNs(sampleIndex: Long, fallbackBootTimeNs: Long): Long {
        synchronized(lock) {
            val anchor = lastValidAnchor ?: return fallbackBootTimeNs
            val deltaFrames = sampleIndex - anchor.framePosition
            return anchor.nanoTime + (deltaFrames.toDouble() * estimatedSamplePeriodNs).toLong()
        }
    }

    /**
     * Registra un frame Camera2 calcolando il centro esposizione Tv = sensorStart + exposure/2 + skew/2.
     */
    fun recordVideoCaptureResult(
        frameNumber: Long,
        sensorStartNs: Long,
        exposureNs: Long,
        rollingShutterSkewNs: Long,
        elapsedRealtimeFallbackNs: Long
    ): CaptureTimeRecord {
        val safeExposure = exposureNs.coerceAtLeast(0L)
        val safeSkew = rollingShutterSkewNs.coerceAtLeast(0L)
        val commonStartNs = synchronized(lock) {
            if (cameraIsRealtime) {
                sensorStartNs
            } else {
                val sampleOffset = elapsedRealtimeFallbackNs - sensorStartNs
                if (!unknownCalibrated) {
                    unknownOffsetNs = sampleOffset
                    unknownCalibrated = true
                } else {
                    // Filtro lento per evitare salti dovuti a jitter di callback
                    val diff = sampleOffset - unknownOffsetNs
                    if (abs(diff) < 50_000_000L) {
                        unknownOffsetNs += diff / 8L
                    }
                }
                sensorStartNs + unknownOffsetNs
            }
        }
        val captureMidNs = commonStartNs + (safeExposure / 2L) + (safeSkew / 2L)
        val ptsUs = sensorStartNs / 1_000L
        val record = CaptureTimeRecord(
            frameNumber = frameNumber,
            sensorStartNs = sensorStartNs,
            exposureNs = safeExposure,
            rollingShutterSkewNs = safeSkew,
            captureMidNs = captureMidNs,
            ptsUs = ptsUs
        )
        synchronized(lock) {
            if (ptsOrder.size >= maxPtsMapSize) {
                val oldest = ptsOrder.removeFirst()
                ptsToCapture.remove(oldest)
            }
            ptsOrder.addLast(ptsUs)
            ptsToCapture[ptsUs] = record
        }
        return record
    }

    /**
     * Associa il PTS emesso da MediaCodec al record di cattura effettivo (mai per semplice ordine callback).
     */
    fun lookupVideoCaptureByPtsUs(ptsUs: Long, toleranceUs: Long = 2_000L): CaptureTimeRecord? {
        ptsToCapture[ptsUs]?.let { return it }
        var best: CaptureTimeRecord? = null
        var bestDiff = toleranceUs + 1L
        for (entry in ptsToCapture.values) {
            val diff = abs(entry.ptsUs - ptsUs)
            if (diff < bestDiff) {
                bestDiff = diff
                best = entry
            }
        }
        return best
    }

    fun clearVideoMap() {
        synchronized(lock) {
            ptsToCapture.clear()
            ptsOrder.clear()
        }
    }
}
