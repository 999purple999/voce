package com.voce.mic.audio

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.sin

class AudioDspChainTest {
    @Test
    fun limiterClampsAtMinusOneDbfsAndFlagsClipping() {
        val dsp = AudioDspChain()
        dsp.setGainDb(12f)
        dsp.reset()
        val raw = FloatArray(AudioDspChain.FRAME_SAMPLES) { 0.8f }
        val out = FloatArray(AudioDspChain.FRAME_SAMPLES)

        val meter = dsp.process(raw, raw, out)
        assertTrue(meter.clipping)
        assertTrue(out.all { abs(it) <= AudioDspChain.LIMITER_CEILING + 1e-5f })
    }

    @Test
    fun gainRampHasNoSuddenStepDiscontinuity() {
        val dsp = AudioDspChain()
        dsp.setGainDb(0f)
        dsp.reset()
        val raw = FloatArray(AudioDspChain.FRAME_SAMPLES) { 0.1f }
        val out = FloatArray(AudioDspChain.FRAME_SAMPLES)
        dsp.process(raw, raw, out)
        val before = out.last()

        dsp.setGainDb(12f)
        dsp.process(raw, raw, out)
        val step = abs(out[0] - before)
        assertTrue("Rampa gain troppo brusca: $step", step < 0.01f)
    }

    @Test
    fun resamplerConverts44100To48000() {
        val resampler = PcmResampler(44100, 48000)
        assertFalse(resampler.isPassThrough)
        val input = FloatArray(441) { i -> sin(2.0 * PI * 440.0 * i / 44100.0).toFloat() }
        val output = FloatArray(600)
        val produced = resampler.process(input, input.size, output)
        assertTrue("Attesi ~480 campioni, ottenuti $produced", produced in 475..485)
    }
}
