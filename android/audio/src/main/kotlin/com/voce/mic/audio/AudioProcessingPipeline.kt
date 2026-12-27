// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.audio

import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.log10
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.sin
import kotlin.math.sqrt

data class AudioProcessingConfig(
    val highPassEnabled: Boolean = true,
    val highPassCutoffHz: Float = 80f,
    val eqEnabled: Boolean = true,
    val eqLowDb: Float = 0f,
    val eqMidDb: Float = 0f,
    val eqHighDb: Float = 0f,
    val gateEnabled: Boolean = false,
    val gateThresholdDbfs: Float = -50f,
    val gateHysteresisDb: Float = 4f,
    val compressorEnabled: Boolean = false,
    val compThresholdDbfs: Float = -18f,
    val compRatio: Float = 3.0f,
    val gainDb: Float = 0f,
    val limiterCeilingDbfs: Float = -1.0f,
    val muted: Boolean = false
)

data class ProcessedAudioTelemetry(
    val rmsDbfs: Float,
    val peakDbfs: Float,
    val clipping: Boolean,
    val gateClosed: Boolean,
    val gainReductionDb: Float
)

/**
 * Ring buffer reale di 2 secondi post-elaborazione per la waveform bipolare lineare (Sezione J2).
 * Restituisce coppie (min, max) per colonna. Mai scalato in dB.
 */
class BipolarWaveformRing(
    capacitySamples: Int = 96_000 // 2 s @ 48 kHz
) {
    private val buffer = FloatArray(capacitySamples)
    private var writeIndex = 0
    private var filled = 0
    private val lock = Any()

    fun pushMonoFrame(samples: FloatArray, count: Int = samples.size) {
        synchronized(lock) {
            for (i in 0 until count) {
                buffer[writeIndex] = samples[i].coerceIn(-1f, 1f)
                writeIndex = (writeIndex + 1) % buffer.size
                if (filled < buffer.size) filled++
            }
        }
    }

    fun snapshotColumns(columnCount: Int, outMin: FloatArray, outMax: FloatArray) {
        synchronized(lock) {
            val cols = min(columnCount, min(outMin.size, outMax.size))
            if (filled == 0 || cols == 0) {
                for (c in 0 until cols) {
                    outMin[c] = 0f
                    outMax[c] = 0f
                }
                return
            }
            val start = if (filled < buffer.size) 0 else writeIndex
            val samplesPerCol = max(1, filled / cols)
            for (c in 0 until cols) {
                var lo = 1f
                var hi = -1f
                val base = c * samplesPerCol
                for (k in 0 until samplesPerCol) {
                    val idx = (start + base + k) % buffer.size
                    val v = buffer[idx]
                    if (v < lo) lo = v
                    if (v > hi) hi = v
                }
                outMin[c] = lo
                outMax[c] = hi
            }
        }
    }

    fun clear() {
        synchronized(lock) {
            buffer.fill(0f)
            writeIndex = 0
            filled = 0
        }
    }
}

/**
 * Pipeline di elaborazione audio Float32 @ 48 kHz eseguita sul telefono prima di OPUS 500 kbps:
 * 1) HPF configurabile -> 2) EQ 3 bande -> 3) Noise Gate -> 4) Compressore + Gain rampa + Mix
 * 5) Limiter finale -1 dBFS -> 6) Mute (azzera e svuota) -> 7) Waveform 2 s + meter RMS/Peak.
 */
class AudioProcessingPipeline(
    private val sampleRateHz: Int = 48_000,
    val waveformRing: BipolarWaveformRing = BipolarWaveformRing(sampleRateHz * 2)
) {
    private var hpfPrevIn = 0f
    private var hpfPrevOut = 0f
    private var lpState = 0f
    private var hpState = 0f
    private var gateOpen = true
    private var gateEnv = 1f
    private var compEnvDb = -60f
    private var currentGainLin = 1f

    fun processInPlace(
        samples: FloatArray,
        count: Int,
        config: AudioProcessingConfig,
        auxMixSamples: FloatArray? = null,
        auxMixLevel: Float = 0f
    ): ProcessedAudioTelemetry {
        if (config.muted) {
            for (i in 0 until count) samples[i] = 0f
            waveformRing.clear()
            return ProcessedAudioTelemetry(rmsDbfs = -96f, peakDbfs = -96f, clipping = false, gateClosed = true, gainReductionDb = 0f)
        }

        val targetGainLin = dbToLin(config.gainDb)
        val ceilingLin = dbToLin(config.limiterCeilingDbfs)
        val hpfAlpha = computeHpfAlpha(config.highPassCutoffHz)
        val eqLowLin = dbToLin(config.eqLowDb)
        val eqMidLin = dbToLin(config.eqMidDb)
        val eqHighLin = dbToLin(config.eqHighDb)

        val lowAlpha = 1f - kotlin.math.exp(-2f * Math.PI.toFloat() * 250f / sampleRateHz)
        val highAlpha = 1f - kotlin.math.exp(-2f * Math.PI.toFloat() * 3500f / sampleRateHz)

        val gateOpenLin = dbToLin(config.gateThresholdDbfs)
        val gateCloseLin = dbToLin(config.gateThresholdDbfs - config.gateHysteresisDb)
        val gainStep = (targetGainLin - currentGainLin) / max(1, count)

        var sumSq = 0.0
        var peak = 0f
        var maxGrDb = 0f
        var clipped = false

        for (i in 0 until count) {
            var x = samples[i]
            if (auxMixSamples != null && i < auxMixSamples.size && auxMixLevel > 0f) {
                x += auxMixSamples[i] * auxMixLevel
            }

            // 1. High-Pass Filter
            if (config.highPassEnabled) {
                val y = hpfAlpha * (hpfPrevOut + x - hpfPrevIn)
                hpfPrevIn = x
                hpfPrevOut = y
                x = y
            }

            // 2. EQ 3 bande (tilt/splitting parallelo a fase leggera)
            if (config.eqEnabled && (config.eqLowDb != 0f || config.eqMidDb != 0f || config.eqHighDb != 0f)) {
                lpState += lowAlpha * (x - lpState)
                hpState += highAlpha * (x - hpState)
                val low = lpState
                val high = x - hpState
                val mid = x - low - high
                x = low * eqLowLin + mid * eqMidLin + high * eqHighLin
            }

            // 3. Noise gate con isteresi
            if (config.gateEnabled) {
                val env = abs(x)
                if (gateOpen && env < gateCloseLin) gateOpen = false
                else if (!gateOpen && env > gateOpenLin) gateOpen = true
                val targetGate = if (gateOpen) 1f else 0f
                gateEnv += (targetGate - gateEnv) * (if (gateOpen) 0.02f else 0.004f)
                x *= gateEnv
            }

            // 4. Compressore dinamico
            if (config.compressorEnabled) {
                val levelDb = linToDb(abs(x))
                val coeff = if (levelDb > compEnvDb) 0.01f else 0.001f
                compEnvDb += coeff * (levelDb - compEnvDb)
                val over = compEnvDb - config.compThresholdDbfs
                if (over > 0f) {
                    val grDb = over * (1f - 1f / max(1f, config.compRatio))
                    if (grDb > maxGrDb) maxGrDb = grDb
                    x *= dbToLin(-grDb)
                }
            }

            // 5. Gain con rampa morbida
            currentGainLin += gainStep
            x *= currentGainLin

            // 6. Limiter finale a -1 dBFS e protezione clipping
            if (abs(x) > ceilingLin) {
                clipped = true
                x = if (x > 0f) ceilingLin else -ceilingLin
            }

            samples[i] = x
            sumSq += (x * x).toDouble()
            val ax = abs(x)
            if (ax > peak) peak = ax
        }

        currentGainLin = targetGainLin
        waveformRing.pushMonoFrame(samples, count)

        val rms = sqrt(sumSq / max(1, count)).toFloat()
        return ProcessedAudioTelemetry(
            rmsDbfs = linToDb(rms),
            peakDbfs = linToDb(peak),
            clipping = clipped,
            gateClosed = config.gateEnabled && !gateOpen,
            gainReductionDb = maxGrDb
        )
    }

    private fun computeHpfAlpha(cutoffHz: Float): Float {
        val rc = 1f / (2f * Math.PI.toFloat() * cutoffHz.coerceIn(20f, 400f))
        val dt = 1f / sampleRateHz.toFloat()
        return rc / (rc + dt)
    }

    fun reset() {
        hpfPrevIn = 0f
        hpfPrevOut = 0f
        lpState = 0f
        hpState = 0f
        gateOpen = true
        gateEnv = 1f
        compEnvDb = -60f
        currentGainLin = 1f
        waveformRing.clear()
    }

    companion object {
        fun dbToLin(db: Float): Float = 10f.pow(db / 20f)
        fun linToDb(lin: Float): Float = if (lin <= 1e-5f) -96f else (20f * log10(lin)).coerceAtLeast(-96f)
    }
}
