// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.clock

import kotlin.random.Random

/**
 * Orologi RTP razionali con base casuale per SSRC (Sezione G1).
 * Audio: 48 kHz (480 campioni/blocco 10 ms).
 * Video: 90 kHz con conservazione esatta del resto per 59.94 fps (60000/1001 => 1501.5 tick/frame).
 */
class RationalRtpClock(
    private val clockRateHz: Long,
    initialTimestamp: Long = Random.nextLong(0L, 1L shl 32)
) {
    private var currentTick: Long = initialTimestamp and 0xFFFF_FFFFL
    private var remainderNum: Long = 0L

    fun current(): Long = currentTick

    /**
     * Avanza di esattamente (clockRateHz * fpsDen / fpsNum) tick conservando il resto razionale.
     */
    fun advanceFrame(fpsNum: Long, fpsDen: Long): Long {
        require(fpsNum > 0L && fpsDen > 0L) { "Frame rate razionale non valido: $fpsNum/$fpsDen" }
        val totalNum = clockRateHz * fpsDen + remainderNum
        val step = totalNum / fpsNum
        remainderNum = totalNum % fpsNum
        val result = currentTick
        currentTick = (currentTick + step) and 0xFFFF_FFFFL
        return result
    }

    /**
     * Converte una differenza in nanosecondi in tick RTP senza perdita di precisione.
     */
    fun timestampFromDeltaNs(deltaNs: Long, baseTick: Long): Long {
        val ticks = (deltaNs.toDouble() * clockRateHz.toDouble() / 1_000_000_000.0).toLong()
        return (baseTick + ticks) and 0xFFFF_FFFFL
    }

    companion object {
        const val AUDIO_CLOCK_HZ = 48_000L
        const val VIDEO_CLOCK_HZ = 90_000L
    }
}
