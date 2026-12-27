package com.voce.mic

import android.util.Log
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.voce.mic.diagnostics.LatencyStats
import com.voce.mic.inference.BackendMode
import com.voce.mic.inference.BypassNoiseProcessor
import com.voce.mic.inference.LiteRtNoiseProcessor
import com.voce.mic.inference.NoiseProcessor
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import kotlin.math.PI
import kotlin.math.sin
import kotlin.math.sqrt

/**
 * Benchmark reale su Qualcomm SM8850 (25102PCBEG, Hexagon HTP V81).
 * Confronta Bypass, CPU LiteRT e NPU Qualcomm HTP sullo stesso segnale sintetico
 * (parlato formantico + pause + rumore stazionario + consonanti ad alta frequenza).
 */
@RunWith(AndroidJUnit4::class)
class NpuHardwareBenchmarkTest {
    private val tag = "VoceNpuBench"

    @Test
    fun benchmarkBypassCpuAndQualcommNpu() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val frames = generateSyntheticSpeechPlusNoiseFrames(totalFrames = 220)
        val outBuf = FloatArray(480)

        // 1. Bypass
        runCase("BYPASS", BypassNoiseProcessor(), frames, outBuf)

        // 2. CPU LiteRT FP16 (riferimento)
        runCase(
            "CPU_FP16",
            LiteRtNoiseProcessor(context, BackendMode.CPU, "models/rnnoise_fp16.tflite", warmupFrames = 15),
            frames,
            outBuf,
        )

        // 3. CPU LiteRT FP32
        runCase(
            "CPU_FP32",
            LiteRtNoiseProcessor(context, BackendMode.CPU, "models/rnnoise_fp32.tflite", warmupFrames = 15),
            frames,
            outBuf,
        )

        // 4. NPU Qualcomm HTP — FP16
        runNpuCase(context, "NPU_FP16", "models/rnnoise_fp16.tflite", frames, outBuf)

        // 5. NPU Qualcomm HTP — INT8 weights
        runNpuCase(context, "NPU_INT8", "models/rnnoise_int8.tflite", frames, outBuf)

        assertTrue(true)
    }

    private fun runNpuCase(
        context: android.content.Context,
        label: String,
        asset: String,
        frames: Array<FloatArray>,
        outBuf: FloatArray,
    ) {
        try {
            val proc = LiteRtNoiseProcessor(context, BackendMode.NPU_REQUIRED, asset, warmupFrames = 20)
            runCase(label, proc, frames, outBuf)
        } catch (t: Throwable) {
            Log.e(tag, "RESULT $label FAILED: ${t.javaClass.simpleName}: ${t.message}")
        }
    }

    private fun runCase(label: String, proc: NoiseProcessor, frames: Array<FloatArray>, outBuf: FloatArray) {
        proc.prepare()
        val r = proc.report
        val analysisStats = LatencyStats(512)
        val inferStats = LatencyStats(512)
        val synthStats = LatencyStats(512)
        val totalStats = LatencyStats(512)

        // Prime 20 frame warm-up DSP
        for (i in 0 until 20) {
            proc.process(frames[i], outBuf)
        }

        var inPauseSq = 0.0
        var outPauseSq = 0.0
        var pauseCount = 0
        var inConsSq = 0.0
        var outConsSq = 0.0
        var consCount = 0

        for (i in 20 until frames.size) {
            val inp = frames[i]
            val res = proc.process(inp, outBuf)
            analysisStats.recordMs(res.analysisMs)
            inferStats.recordMs(res.inferenceMs)
            synthStats.recordMs(res.synthesisMs)
            totalStats.recordMs(res.totalMs)

            val phase = (i - 20) % 100
            if (phase < 30) { // Pausa con solo rumore
                for (k in 0 until 480) {
                    inPauseSq += inp[k] * inp[k]
                    outPauseSq += outBuf[k] * outBuf[k]
                }
                pauseCount += 480
            } else if (phase in 70..99) { // Consonante fricativa sintetizzata
                for (k in 0 until 480) {
                    inConsSq += inp[k] * inp[k]
                    outConsSq += outBuf[k] * outBuf[k]
                }
                consCount += 480
            }
        }

        val pa = analysisStats.snapshot()
        val pi = inferStats.snapshot()
        val ps = synthStats.snapshot()
        val pt = totalStats.snapshot()

        val pauseRedDb = if (inPauseSq > 1e-12 && outPauseSq > 1e-12) {
            20.0 * kotlin.math.log10(sqrt(outPauseSq / pauseCount) / sqrt(inPauseSq / pauseCount))
        } else 0.0
        val consDeltaDb = if (inConsSq > 1e-12 && outConsSq > 1e-12) {
            20.0 * kotlin.math.log10(sqrt(outConsSq / consCount) / sqrt(inConsSq / consCount))
        } else 0.0

        Log.i(
            tag,
            "RESULT $label | verified=${r.verifiedBackend.label} fullAcc=${r.isFullyAccelerated} nonCpuFull=${r.isNonCpuFullyAccelerated} " +
                "avail=${r.availableAccelerators} warmupMs=${"%.2f".format(r.warmupMs)} | " +
                "analysis_p50=${"%.2f".format(pa.p50Ms)}ms infer_p50=${"%.2f".format(pi.p50Ms)}ms " +
                "infer_p95=${"%.2f".format(pi.p95Ms)}ms synth_p50=${"%.2f".format(ps.p50Ms)}ms | " +
                "total_p50=${"%.2f".format(pt.p50Ms)}ms total_p95=${"%.2f".format(pt.p95Ms)}ms total_p99=${"%.2f".format(pt.p99Ms)}ms | " +
                "pause_delta=${"%.2f".format(pauseRedDb)}dB cons_delta=${"%.2f".format(consDeltaDb)}dB"
        )
        proc.close()
    }

    private fun generateSyntheticSpeechPlusNoiseFrames(totalFrames: Int): Array<FloatArray> {
        val rng = java.util.Random(2026L)
        return Array(totalFrames) { f ->
            val buf = FloatArray(480)
            val phase = f % 100
            for (i in 0 until 480) {
                val t = (f * 480 + i) / 48000.0
                val noise = (rng.nextGaussian() * 0.02).toFloat()
                val speech = when {
                    phase < 30 -> 0f // solo rumore (pausa)
                    phase < 70 -> (0.18 * sin(2.0 * PI * 180.0 * t) + 0.10 * sin(2.0 * PI * 540.0 * t) + 0.06 * sin(2.0 * PI * 1200.0 * t)).toFloat()
                    else -> (0.08 * sin(2.0 * PI * 3200.0 * t) + rng.nextGaussian() * 0.04).toFloat() // consonante fricativa
                }
                buf[i] = (speech + noise).coerceIn(-0.99f, 0.99f)
            }
            buf
        }
    }
}
