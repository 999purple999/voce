// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.inference

/**
 * Pass-through trasparente a zero latenza usato come baseline di confronto A/B.
 */
class BypassNoiseProcessor : NoiseProcessor {
    override val report = BackendReport(
        requestedMode = BackendMode.BYPASS,
        verifiedBackend = VerifiedBackend.BYPASS,
        modelFile = "(nessuno)",
        isFullyAccelerated = false,
        isNonCpuFullyAccelerated = false,
        availableAccelerators = setOf("CPU"),
    )

    override fun prepare() {}

    override fun process(input480: FloatArray, output480: FloatArray): ProcessFrameResult {
        val t0 = System.nanoTime()
        System.arraycopy(input480, 0, output480, 0, minOf(input480.size, output480.size))
        val ms = (System.nanoTime() - t0) / 1_000_000.0
        return ProcessFrameResult(
            vadProbability = 1.0f,
            analysisMs = 0.0,
            inferenceMs = 0.0,
            synthesisMs = 0.0,
            totalMs = ms,
            verifiedBackend = VerifiedBackend.BYPASS,
        )
    }

    override fun reset() {}
    override fun close() {}
}
