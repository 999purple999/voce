// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.inference

enum class BackendMode(val label: String) {
    AUTO("Auto (NPU → CPU)"),
    CPU("CPU (LiteRT)"),
    NPU_REQUIRED("NPU obbligatoria"),
    BYPASS("Bypass"),
}

enum class VerifiedBackend(val label: String, val isNpu: Boolean) {
    BYPASS("Bypass", false),
    CPU_LITERT("CPU LiteRT", false),
    NPU_HTP_FULL("NPU HTP V81", true),
    NPU_HTP_PARTIAL("NPU parziale", true),
}

data class ProcessFrameResult(
    val vadProbability: Float,
    val analysisMs: Double,
    val inferenceMs: Double,
    val synthesisMs: Double,
    val totalMs: Double,
    val verifiedBackend: VerifiedBackend,
)

data class BackendReport(
    val requestedMode: BackendMode,
    val verifiedBackend: VerifiedBackend,
    val modelFile: String,
    val isFullyAccelerated: Boolean,
    val isNonCpuFullyAccelerated: Boolean,
    val availableAccelerators: Set<String>,
    val fallbackReason: String? = null,
    val warmupMs: Double = 0.0,
)

/**
 * Interfaccia comune di elaborazione audio per frame da 480 campioni (10 ms a 48 kHz).
 * Contratto: prepare -> process* -> reset* -> close.
 */
interface NoiseProcessor : AutoCloseable {
    val report: BackendReport

    fun prepare()
    fun process(input480: FloatArray, output480: FloatArray): ProcessFrameResult
    fun reset()
    override fun close()
}
