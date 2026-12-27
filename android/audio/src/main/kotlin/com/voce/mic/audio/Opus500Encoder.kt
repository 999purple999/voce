// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.audio

import io.github.jaredmdobson.concentus.OpusApplication
import io.github.jaredmdobson.concentus.OpusBandwidth
import io.github.jaredmdobson.concentus.OpusEncoder
import io.github.jaredmdobson.concentus.OpusSignal

data class EncodedOpusFrame(
    val packetBytes: ByteArray,
    val length: Int,
    val captureNs: Long,
    val sampleIndex: Long,
    val encodeLatencyMs: Double,
    val effectiveKbps: Double,
    val lookaheadSamples: Int
)

/**
 * Encoder OPUS 500 kbps CBR 10 ms Fullband (48 kHz, Complexity 10, DTX OFF).
 * Usa Concentus (port diretto Xiph libopus, BSD-3-Clause, 100% compatibile con pagine 16 KB).
 * Nota verificata empiricamente: su libopus/Concentus stereo accetta esattamente 500.000 bps;
 * in mono il codec applica il limite interno di 300.000 bps senza riduzioni imposte dall'app.
 */
class Opus500Encoder(
    val sampleRateHz: Int = 48_000,
    val channels: Int = 1,
    val targetBitrateBps: Int = 500_000,
    val frameDurationMs: Int = 10
) {
    val frameSizePerChannel: Int = sampleRateHz * frameDurationMs / 1000 // 480 @ 48 kHz / 10 ms
    private val encoder: OpusEncoder
    private val pcm16Scratch = ShortArray(frameSizePerChannel * channels)
    private val outScratch = ByteArray(1275)

    val lookaheadSamples: Int
    val actualConfiguredBitrateBps: Int

    init {
        require(sampleRateHz == 48_000) { "OPUS pipeline richiede 48.000 Hz." }
        require(channels == 1 || channels == 2) { "Canali OPUS supportati: 1 (mono) o 2 (stereo)." }

        encoder = OpusEncoder(sampleRateHz, channels, OpusApplication.OPUS_APPLICATION_AUDIO).apply {
            bitrate = targetBitrateBps
            useVBR = false // CBR obbligatorio
            useConstrainedVBR = false
            useDTX = false // DTX disabilitato
            complexity = 10
            forceChannels = channels
            maxBandwidth = OpusBandwidth.OPUS_BANDWIDTH_FULLBAND
            bandwidth = OpusBandwidth.OPUS_BANDWIDTH_FULLBAND
            signalType = OpusSignal.OPUS_SIGNAL_MUSIC
        }
        lookaheadSamples = encoder.lookahead
        actualConfiguredBitrateBps = encoder.bitrate
    }

    /**
     * Codifica un frame Float32 interleaved (480 campioni/canale = 10 ms) preservando captureNs originale.
     */
    fun encodeFloatFrame(
        floatPcm: FloatArray,
        captureNs: Long,
        sampleIndex: Long
    ): EncodedOpusFrame {
        val needed = frameSizePerChannel * channels
        require(floatPcm.size >= needed) { "Frame Float32 troppo corto: ${floatPcm.size} < $needed" }

        for (i in 0 until needed) {
            val clamped = floatPcm[i].coerceIn(-1f, 1f)
            pcm16Scratch[i] = (clamped * 32767f).toInt().toShort()
        }

        val t0 = System.nanoTime()
        val encodedLen = encoder.encode(pcm16Scratch, 0, frameSizePerChannel, outScratch, 0, outScratch.size)
        val latencyMs = (System.nanoTime() - t0) / 1_000_000.0
        val effectiveKbps = (encodedLen * 8.0) / (frameDurationMs / 1000.0) / 1000.0

        return EncodedOpusFrame(
            packetBytes = outScratch.copyOf(encodedLen),
            length = encodedLen,
            captureNs = captureNs,
            sampleIndex = sampleIndex,
            encodeLatencyMs = latencyMs,
            effectiveKbps = effectiveKbps,
            lookaheadSamples = lookaheadSamples
        )
    }

    fun resetState() {
        encoder.resetState()
    }
}
