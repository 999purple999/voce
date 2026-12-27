package com.voce.mic.inference

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.PI
import kotlin.math.sin

class RnnoiseDspTest {
    @Test
    fun bypassProcessorPreservesSamplesBitForBit() {
        val proc = BypassNoiseProcessor()
        proc.prepare()
        val input = FloatArray(480) { i -> sin(2.0 * PI * 440.0 * i / 48000.0).toFloat() }
        val output = FloatArray(480)
        val res = proc.process(input, output)
        assertArrayEquals(input, output, 0f)
        assertEquals(VerifiedBackend.BYPASS, res.verifiedBackend)
        proc.close()
    }

    @Test
    fun frontendResetIsDeterministicAndHandlesSilence() {
        val dsp = RnnoiseFrontendDsp()
        val silent = FloatArray(480)
        val feats = FloatArray(65)
        assertTrue(dsp.extractFeatures(silent, feats))
        assertTrue(feats.all { it == 0f })

        val tone = FloatArray(480) { i -> (0.25 * sin(2.0 * PI * 220.0 * i / 48000.0)).toFloat() }
        val f1 = FloatArray(65)
        val f2 = FloatArray(65)
        assertFalse(dsp.extractFeatures(tone, f1))
        assertTrue(f1.all { it.isFinite() })

        dsp.reset()
        assertFalse(dsp.extractFeatures(tone, f2))
        assertArrayEquals(f1, f2, 1e-6f)
    }

    @Test
    fun fft960RoundTripMatchesInput() {
        val fft = Fft960()
        val n = 960
        val re = FloatArray(n) { i -> sin(2.0 * PI * 1000.0 * i / 48000.0).toFloat() }
        val orig = re.copyOf()
        val im = FloatArray(n)
        val tmpRe = FloatArray(n)
        val tmpIm = FloatArray(n)

        fft.transform(re, im, tmpRe, tmpIm, inverse = false)
        fft.transform(re, im, tmpRe, tmpIm, inverse = true)
        for (i in 0 until n) {
            assertEquals(orig[i], re[i] / n, 1e-4f)
        }
    }
}
