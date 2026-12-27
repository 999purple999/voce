package com.voce.mic.audio

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.sin

class AudioPipelineAndOpusTest {

    @Test
    fun processingPipeline_muteZerosAndLimiterClamps() {
        val pipeline = AudioProcessingPipeline(48_000)
        val buf = FloatArray(480) { 2.5f } // over full scale
        val t1 = pipeline.processInPlace(buf, 480, AudioProcessingConfig(limiterCeilingDbfs = -1.0f))
        assertTrue(t1.clipping)
        val ceiling = AudioProcessingPipeline.dbToLin(-1.0f)
        for (v in buf) {
            assertTrue(abs(v) <= ceiling + 1e-4f)
        }

        val tMute = pipeline.processInPlace(buf, 480, AudioProcessingConfig(muted = true))
        assertEquals(-96f, tMute.peakDbfs, 0.1f)
        for (v in buf) assertEquals(0f, v, 0f)
    }

    @Test
    fun opus500Encoder_producesValidCbrPacketsWithinMtu() {
        val encMono = Opus500Encoder(channels = 1, targetBitrateBps = 500_000)
        assertTrue("Lookahead deve essere > 0", encMono.lookaheadSamples > 0)

        val pcm = FloatArray(480) { i -> (0.5 * sin(2.0 * PI * 1000.0 * i / 48_000.0)).toFloat() }
        val frame = encMono.encodeFloatFrame(pcm, captureNs = 123_456_789L, sampleIndex = 0L)
        assertEquals(123_456_789L, frame.captureNs)
        assertTrue("Pacchetto OPUS vuoto", frame.length > 0)
        assertTrue("Pacchetto OPUS supera MTU con header RTP/SRTP: ${frame.length}", frame.length + 68 <= 1200)

        val encStereo = Opus500Encoder(channels = 2, targetBitrateBps = 500_000)
        val pcmStereo = FloatArray(960) { i -> (0.5 * sin(2.0 * PI * 1000.0 * (i / 2) / 48_000.0)).toFloat() }
        val frameStereo = encStereo.encodeFloatFrame(pcmStereo, captureNs = 999L, sampleIndex = 480L)
        assertTrue("Pacchetto stereo OPUS supera MTU: ${frameStereo.length}", frameStereo.length + 68 <= 1200)
        assertTrue("Bitrate stereo effettivo troppo basso: ${frameStereo.effectiveKbps}", frameStereo.effectiveKbps >= 400.0)
    }
}
