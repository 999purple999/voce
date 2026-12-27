// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.audio

import kotlin.math.abs
import kotlin.math.log10
import kotlin.math.max
import kotlin.math.pow
import kotlin.math.sqrt

data class AudioMeterState(
    val rmsLinear: Float,
    val peakLinear: Float,
    val rmsDbfs: Float,
    val peakDbfs: Float,
    val clipping: Boolean,
) {
    companion object {
        val SILENT = AudioMeterState(0f, 0f, -96f, -96f, false)

        fun toDbfs(linear: Float): Float {
            if (linear <= 1e-5f) return -96f
            return max(-96f, 20f * log10(linear))
        }
    }
}

/**
 * Catena DSP a zero allocazioni per blocchi da 480 campioni (10 ms a 48 kHz):
 * - Gain con rampa morbida per evitare click
 * - Confronto Originale / Filtrato a volume coerente (loudness matching)
 * - Limiter di picco a −1.0 dBFS
 * - Misuratori RMS, Picco e Clipping
 */
class AudioDspChain(
    sampleRate: Int = SAMPLE_RATE,
) {
    companion object {
        const val SAMPLE_RATE = 48_000
        const val FRAME_SAMPLES = 480
        // −1.0 dBFS ≈ 0.89125094
        val LIMITER_CEILING = 10.0.pow(-1.0 / 20.0).toFloat()
    }

    @Volatile
    private var targetGainLinear = 1.0f
    private var currentGainLinear = 1.0f
    private val gainRampStepPerSample = 1.0f / (sampleRate * 0.015f) // ~15 ms rampa

    @Volatile
    var compareOriginal: Boolean = false

    @Volatile
    private var clipHoldFrames = 0

    // Stima energia RMS per loudness matching A/B Originale/Filtrato
    private var rawRmsSmoothed = 1e-4f
    private var procRmsSmoothed = 1e-4f

    fun setGainDb(gainDb: Float) {
        val clamped = gainDb.coerceIn(-12f, 24f)
        targetGainLinear = 10.0.pow(clamped / 20.0).toFloat()
    }

    fun getGainDb(): Float = (20f * log10(targetGainLinear.coerceAtLeast(1e-4f)))

    fun reset() {
        currentGainLinear = targetGainLinear
        clipHoldFrames = 0
        rawRmsSmoothed = 1e-4f
        procRmsSmoothed = 1e-4f
    }

    /**
     * Elabora in-place [output] scegliendo tra [processed] e [raw] a volume coerente,
     * applicando gain con rampa, limiter a −1 dBFS e calcolando il meter.
     */
    fun process(
        raw: FloatArray,
        processed: FloatArray,
        output: FloatArray,
        count: Int = FRAME_SAMPLES,
    ): AudioMeterState {
        val rawRms = computeRms(raw, count)
        val procRms = computeRms(processed, count)
        rawRmsSmoothed += (rawRms - rawRmsSmoothed) * 0.1f
        procRmsSmoothed += (procRms - procRmsSmoothed) * 0.1f

        val useRaw = compareOriginal
        val src = if (useRaw) raw else processed
        // Se si confronta l'originale, adegua il volume all'energia media del filtrato
        val abMatchGain = if (useRaw && rawRmsSmoothed > 1e-3f && procRmsSmoothed > 1e-3f) {
            (procRmsSmoothed / rawRmsSmoothed).coerceIn(0.25f, 4.0f)
        } else {
            1.0f
        }

        val target = targetGainLinear * abMatchGain
        var sumSq = 0.0
        var peak = 0f
        var clippedThisFrame = false

        for (i in 0 until count) {
            val delta = target - currentGainLinear
            if (abs(delta) <= gainRampStepPerSample) {
                currentGainLinear = target
            } else {
                currentGainLinear += if (delta > 0f) gainRampStepPerSample else -gainRampStepPerSample
            }

            var s = src[i] * currentGainLinear
            if (s > LIMITER_CEILING) {
                s = LIMITER_CEILING
                clippedThisFrame = true
            } else if (s < -LIMITER_CEILING) {
                s = -LIMITER_CEILING
                clippedThisFrame = true
            }
            output[i] = s

            val absS = abs(s)
            if (absS > peak) peak = absS
            sumSq += (s * s).toDouble()
        }

        if (clippedThisFrame) {
            clipHoldFrames = 60 // mantiene indicatore visibile ~600 ms
        } else if (clipHoldFrames > 0) {
            clipHoldFrames--
        }

        val rms = sqrt((sumSq / count).toFloat())
        return AudioMeterState(
            rmsLinear = rms,
            peakLinear = peak,
            rmsDbfs = AudioMeterState.toDbfs(rms),
            peakDbfs = AudioMeterState.toDbfs(peak),
            clipping = clipHoldFrames > 0,
        )
    }

    fun clearClipHold() {
        clipHoldFrames = 0
    }

    private fun computeRms(buf: FloatArray, count: Int): Float {
        var sum = 0.0
        for (i in 0 until count) {
            val v = buf[i]
            sum += (v * v).toDouble()
        }
        return sqrt((sum / count).toFloat())
    }
}
