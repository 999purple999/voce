// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.inference

import android.content.Context
import android.util.Log
import com.google.ai.edge.litert.Accelerator
import com.google.ai.edge.litert.CompiledModel
import com.google.ai.edge.litert.Environment
import com.google.ai.edge.litert.TensorBuffer
import java.io.File

/**
 * Processore neurale RNNoise basato esclusivamente sull'API moderna LiteRT CompiledModel.
 *
 * Rispetta i requisiti vincolanti:
 * - Nessun mix con Interpreter legacy.
 * - `Environment` configurato con `DispatchLibraryDir` e `CompilerPluginLibraryDir`
 *   puntati a `context.applicationInfo.nativeLibraryDir`.
 * - In modalità `NPU_REQUIRED` disabilita il fallback automatico su CPU e lancia errore
 *   leggibile in italiano se la delega Qualcomm HTP non riesce.
 * - Riporta `VerifiedBackend.NPU_HTP_FULL` SOLO se `isNonCpuFullyAccelerated()` è true,
 *   oppure `NPU_HTP_PARTIAL` se solo parte del grafo è delegata.
 * - Ping-pong degli stati ricorrenti su TensorBuffer preallocati (5 stati).
 */
class LiteRtNoiseProcessor(
    private val context: Context,
    private val requestedMode: BackendMode,
    private val modelAssetPath: String = "models/rnnoise_fp16.tflite",
    private val warmupFrames: Int = 15,
) : NoiseProcessor {
    private val tag = "VoceLiteRt"
    private val dsp = RnnoiseFrontendDsp()

    private var env: Environment? = null
    private var model: CompiledModel? = null
    private var inBuffers: List<TensorBuffer> = emptyList()
    private var outBuffers: List<TensorBuffer> = emptyList()

    // Array di lavoro preallocati
    private val features65 = FloatArray(RnnoiseFrontendDsp.NB_FEATURES)
    private val gains32 = FloatArray(32)
    private val conv1State = FloatArray(CONV1_STATE_SIZE)
    private val conv2State = FloatArray(CONV2_STATE_SIZE)
    private val gru1State = FloatArray(GRU_STATE_SIZE)
    private val gru2State = FloatArray(GRU_STATE_SIZE)
    private val gru3State = FloatArray(GRU_STATE_SIZE)

    private var _report = BackendReport(
        requestedMode = requestedMode,
        verifiedBackend = VerifiedBackend.CPU_LITERT,
        modelFile = modelAssetPath,
        isFullyAccelerated = false,
        isNonCpuFullyAccelerated = false,
        availableAccelerators = emptySet(),
    )
    override val report: BackendReport get() = _report

    private var prepared = false

    override fun prepare() {
        close()
        dsp.reset()
        clearStates()

        val nativeDir = context.applicationInfo.nativeLibraryDir
        Log.i(tag, "Preparazione LiteRT: mode=$requestedMode, model=$modelAssetPath, nativeDir=$nativeDir")

        val envOptions = mapOf(
            Environment.Option.DispatchLibraryDir to nativeDir,
            Environment.Option.CompilerPluginLibraryDir to nativeDir,
        )
        val createdEnv = try {
            Environment.create(context, envOptions)
        } catch (t: Throwable) {
            Log.w(tag, "Environment con opzioni Qualcomm fallito: ${t.message}; provo default", t)
            Environment.create(context)
        }
        env = createdEnv

        val avail = try {
            createdEnv.getAvailableAccelerators().map { it.name }.toSet()
        } catch (_: Throwable) {
            emptySet()
        }
        Log.i(tag, "Acceleratori LiteRT rilevati: $avail")

        var fallbackReason: String? = null
        var compiled: CompiledModel? = null
        var verified = VerifiedBackend.CPU_LITERT

        when (requestedMode) {
            BackendMode.BYPASS -> error("Usare BypassNoiseProcessor per modalità Bypass.")
            BackendMode.CPU -> {
                compiled = createCpuModel(createdEnv)
                verified = VerifiedBackend.CPU_LITERT
            }
            BackendMode.NPU_REQUIRED -> {
                if (!avail.contains(Accelerator.NPU.name)) {
                    throw IllegalStateException(
                        "Acceleratore NPU Qualcomm non rilevato da LiteRT (disponibili: $avail)."
                    )
                }
                compiled = createNpuModel(createdEnv)
                val nonCpuFull = safeBool { compiled.isNonCpuFullyAccelerated() }
                val anyFull = safeBool { compiled.isFullyAccelerated() }
                if (!nonCpuFull && !anyFull) {
                    compiled.close()
                    throw IllegalStateException(
                        "Il modello '$modelAssetPath' non è stato delegato alla NPU Qualcomm HTP (isNonCpuFullyAccelerated=false, isFullyAccelerated=false)."
                    )
                }
                verified = if (nonCpuFull) VerifiedBackend.NPU_HTP_FULL else VerifiedBackend.NPU_HTP_PARTIAL
            }
            BackendMode.AUTO -> {
                if (avail.contains(Accelerator.NPU.name)) {
                    try {
                        val candidate = createNpuModel(createdEnv)
                        val nonCpuFull = safeBool { candidate.isNonCpuFullyAccelerated() }
                        val anyFull = safeBool { candidate.isFullyAccelerated() }
                        if (nonCpuFull || anyFull) {
                            compiled = candidate
                            verified = if (nonCpuFull) VerifiedBackend.NPU_HTP_FULL else VerifiedBackend.NPU_HTP_PARTIAL
                            if (!nonCpuFull) {
                                fallbackReason = "Delega HTP parziale: alcuni operatori restano su CPU."
                            }
                        } else {
                            candidate.close()
                            fallbackReason = "Modello non delegato a HTP: passaggio a CPU."
                        }
                    } catch (t: Throwable) {
                        fallbackReason = "NPU non disponibile (${t.message ?: t.javaClass.simpleName}): passaggio a CPU."
                        Log.w(tag, fallbackReason, t)
                    }
                } else {
                    fallbackReason = "Acceleratore NPU non esposto dal runtime: passaggio a CPU."
                }
                if (compiled == null) {
                    compiled = createCpuModel(createdEnv)
                    verified = VerifiedBackend.CPU_LITERT
                }
            }
        }

        model = compiled
        inBuffers = compiled.createInputBuffers()
        outBuffers = compiled.createOutputBuffers()

        // Riscaldamento prima della diretta
        val tWarm0 = System.nanoTime()
        repeat(warmupFrames.coerceAtLeast(1)) {
            runNetworkStep()
        }
        val warmupMs = (System.nanoTime() - tWarm0) / 1_000_000.0
        clearStates()

        val fullAcc = safeBool { compiled.isFullyAccelerated() }
        val nonCpuFull = safeBool { compiled.isNonCpuFullyAccelerated() }
        _report = BackendReport(
            requestedMode = requestedMode,
            verifiedBackend = verified,
            modelFile = modelAssetPath,
            isFullyAccelerated = fullAcc,
            isNonCpuFullyAccelerated = nonCpuFull,
            availableAccelerators = avail,
            fallbackReason = fallbackReason,
            warmupMs = warmupMs,
        )
        prepared = true
        Log.i(
            tag,
            "LiteRT pronto: verified=${verified.label}, fullAcc=$fullAcc, nonCpuFull=$nonCpuFull, warmupMs=${"%.2f".format(warmupMs)}, fallback=${fallbackReason ?: "nessuno"}"
        )
    }

    override fun process(input480: FloatArray, output480: FloatArray): ProcessFrameResult {
        check(prepared) { "LiteRtNoiseProcessor non inizializzato: chiamare prepare()." }
        val t0 = System.nanoTime()
        val isSilence = dsp.extractFeatures(input480, features65)
        val t1 = System.nanoTime()

        var vad = 0f
        if (!isSilence) {
            vad = runNetworkStep()
        }
        val t2 = System.nanoTime()

        dsp.applyGainsAndSynthesize(gains32, isSilence, output480)
        val t3 = System.nanoTime()

        return ProcessFrameResult(
            vadProbability = vad,
            analysisMs = (t1 - t0) / 1_000_000.0,
            inferenceMs = (t2 - t1) / 1_000_000.0,
            synthesisMs = (t3 - t2) / 1_000_000.0,
            totalMs = (t3 - t0) / 1_000_000.0,
            verifiedBackend = _report.verifiedBackend,
        )
    }

    private fun runNetworkStep(): Float {
        val m = model ?: return 0f
        // Ordine input statici: features, conv1_state, conv2_state, gru1_state, gru2_state, gru3_state
        inBuffers[0].writeFloat(features65)
        inBuffers[1].writeFloat(conv1State)
        inBuffers[2].writeFloat(conv2State)
        inBuffers[3].writeFloat(gru1State)
        inBuffers[4].writeFloat(gru2State)
        inBuffers[5].writeFloat(gru3State)

        m.run(inBuffers, outBuffers)

        // Ordine output statici: gains, vad, conv1_out, conv2_out, gru1_out, gru2_out, gru3_out
        val gOut = outBuffers[0].readFloat()
        System.arraycopy(gOut, 0, gains32, 0, minOf(gOut.size, gains32.size))
        val vadOut = outBuffers[1].readFloat()
        copyInto(outBuffers[2].readFloat(), conv1State)
        copyInto(outBuffers[3].readFloat(), conv2State)
        copyInto(outBuffers[4].readFloat(), gru1State)
        copyInto(outBuffers[5].readFloat(), gru2State)
        copyInto(outBuffers[6].readFloat(), gru3State)
        return vadOut.firstOrNull() ?: 0f
    }

    private fun copyInto(src: FloatArray, dst: FloatArray) {
        System.arraycopy(src, 0, dst, 0, minOf(src.size, dst.size))
    }

    override fun reset() {
        dsp.reset()
        clearStates()
    }

    override fun close() {
        prepared = false
        inBuffers.forEach { runCatching { it.close() } }
        outBuffers.forEach { runCatching { it.close() } }
        inBuffers = emptyList()
        outBuffers = emptyList()
        runCatching { model?.close() }
        model = null
        runCatching { env?.close() }
        env = null
    }

    private fun clearStates() {
        features65.fill(0f)
        gains32.fill(1f)
        conv1State.fill(0f)
        conv2State.fill(0f)
        gru1State.fill(0f)
        gru2State.fill(0f)
        gru3State.fill(0f)
    }

    private fun createCpuModel(environment: Environment): CompiledModel {
        val options = CompiledModel.Options(Accelerator.CPU)
        return CompiledModel.create(context.assets, modelAssetPath, options, environment)
    }

    private fun createNpuModel(environment: Environment): CompiledModel {
        val options = CompiledModel.Options(Accelerator.NPU).apply {
            qualcommOptions = CompiledModel.QualcommOptions(
                logLevel = CompiledModel.QualcommOptions.LogLevel.INFO,
                useHtpPreference = true,
                useQint16AsQuint16 = null,
                enableWeightSharing = null,
                dumpTensorIds = null,
                useConvHmx = null,
                useFoldRelu = null,
                htpPerformanceMode = CompiledModel.QualcommOptions.HtpPerformanceMode.BURST,
                profiling = CompiledModel.QualcommOptions.Profiling.DETAILED,
                irJsonDir = null,
                dlcDir = null,
                vtcmSize = null,
                numHvxThreads = null,
                optimizationLevel = CompiledModel.QualcommOptions.OptimizationLevel.HTP_OPTIMIZE_FOR_INFERENCE_O3,
                htpDlbc = null,
                htpDlbcWeights = null,
                graphPriority = CompiledModel.QualcommOptions.GraphPriority.HIGH,
                enableJustInTime = true,
            )
        }
        return CompiledModel.create(context.assets, modelAssetPath, options, environment)
    }

    private fun safeBool(block: () -> Boolean): Boolean = try {
        block()
    } catch (_: Throwable) {
        false
    }

    companion object {
        const val CONV1_STATE_SIZE = 130 // 2 * 65
        const val CONV2_STATE_SIZE = 256 // 2 * 128
        const val GRU_STATE_SIZE = 384

        fun ensureAssetExists(context: Context, assetPath: String): Boolean = try {
            context.assets.open(assetPath).use { true }
        } catch (_: Throwable) {
            File(assetPath).exists()
        }
    }
}
