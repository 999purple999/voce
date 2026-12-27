// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.audio

/**
 * Ricampionatore lineare leggero verso 48 kHz nel caso raro in cui AudioRecord
 * restituisca una frequenza diversa da 48000 Hz.
 */
class PcmResampler(
    private val inputRate: Int,
    private val outputRate: Int = AudioDspChain.SAMPLE_RATE,
) {
    private var phase = 0.0
    private var prevSample = 0f
    private val step = inputRate.toDouble() / outputRate.toDouble()

    val isPassThrough: Boolean = inputRate == outputRate

    fun reset() {
        phase = 0.0
        prevSample = 0f
    }

    /**
     * Ricampiona [input] (di lunghezza [inputCount]) scrivendo fino a [output.size] campioni.
     * Ritorna il numero di campioni prodotti.
     */
    fun process(input: FloatArray, inputCount: Int, output: FloatArray): Int {
        if (isPassThrough) {
            val n = inputCount.coerceAtMost(output.size)
            System.arraycopy(input, 0, output, 0, n)
            return n
        }
        if (inputCount <= 0) return 0
        var outIdx = 0
        while (outIdx < output.size) {
            val idx = phase.toInt()
            if (idx >= inputCount) break
            val frac = (phase - idx).toFloat()
            val s0 = if (idx == 0) prevSample else input[idx - 1]
            val s1 = input[idx]
            output[outIdx++] = s0 + (s1 - s0) * frac
            phase += step
        }
        phase -= inputCount
        prevSample = input[inputCount - 1]
        return outIdx
    }
}
