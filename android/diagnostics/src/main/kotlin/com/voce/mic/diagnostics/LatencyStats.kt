// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.diagnostics

/**
 * Raccoglie campioni di latenza in microsecondi o millisecondi in un buffer circolare
 * preallocato (zero allocazioni nel percorso audio) e calcola p50 / p95 / p99.
 */
class LatencyStats(capacity: Int = 2048) {
    private val samples = DoubleArray(capacity.coerceAtLeast(16))
    private var writeIndex = 0
    private var count = 0
    private val sortBuffer = DoubleArray(samples.size)

    @Synchronized
    fun recordMs(valueMs: Double) {
        if (!valueMs.isFinite() || valueMs < 0.0) return
        samples[writeIndex] = valueMs
        writeIndex = (writeIndex + 1) % samples.size
        if (count < samples.size) count++
    }

    @Synchronized
    fun reset() {
        writeIndex = 0
        count = 0
    }

    @Synchronized
    fun snapshot(): Percentiles {
        val n = count
        if (n == 0) return Percentiles.EMPTY
        for (i in 0 until n) sortBuffer[i] = samples[i]
        java.util.Arrays.sort(sortBuffer, 0, n)
        return Percentiles(
            count = n,
            p50Ms = percentileSorted(sortBuffer, n, 0.50),
            p95Ms = percentileSorted(sortBuffer, n, 0.95),
            p99Ms = percentileSorted(sortBuffer, n, 0.99),
            maxMs = sortBuffer[n - 1],
            minMs = sortBuffer[0],
        )
    }

    private fun percentileSorted(sorted: DoubleArray, n: Int, p: Double): Double {
        if (n == 1) return sorted[0]
        val idx = (p * (n - 1)).coerceIn(0.0, (n - 1).toDouble())
        val lo = idx.toInt()
        val hi = (lo + 1).coerceAtMost(n - 1)
        val frac = idx - lo
        return sorted[lo] * (1.0 - frac) + sorted[hi] * frac
    }

    data class Percentiles(
        val count: Int,
        val p50Ms: Double,
        val p95Ms: Double,
        val p99Ms: Double,
        val minMs: Double,
        val maxMs: Double,
    ) {
        companion object {
            val EMPTY = Percentiles(0, 0.0, 0.0, 0.0, 0.0, 0.0)
        }
    }
}
