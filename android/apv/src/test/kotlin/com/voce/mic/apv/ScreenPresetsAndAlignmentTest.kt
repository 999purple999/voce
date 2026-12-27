package com.voce.mic.apv

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class ScreenPresetsAndAlignmentTest {
    @Test
    fun dualProfilePresets_defaultBitratesAreCompressed() {
        assertEquals(16_000_000, DualProfilePresets.STUDIO_HEVC_1080P60.targetBitrateBps)
        assertEquals(24_000_000, DualProfilePresets.UHD_HEVC_4K30.targetBitrateBps)
        assertEquals(35_000_000, DualProfilePresets.UHD_HEVC_4K60.targetBitrateBps)
    }

    @Test
    fun screenPresets_defaultIs1080p60Sdr10Mbps() {
        val p = ScreenPresets.SCREEN_1080P60
        assertEquals("screen_1080p60", p.id)
        assertEquals(1920, p.width)
        assertEquals(1080, p.height)
        assertEquals(60, p.fpsNum)
        assertEquals(10_000_000, p.targetBitrateBps)
        assertEquals(VideoColorSource.SDR_REC709, p.colorSource)
        assertEquals(ScreenPresets.SCREEN_720P60, ScreenPresets.byId("screen_720p60"))
        assertEquals(ScreenPresets.SCREEN_1080P60, ScreenPresets.byId("unknown_id"))
    }

    @Test
    fun computeAlignedScreenSize_preservesPortraitAndLandscapeAspectAligned16() {
        val (pw, ph) = ScreenPresets.computeAlignedScreenSize(1440, 3200, maxLongEdge = 1920, maxShortEdge = 1080)
        assertEquals(0, pw % 16)
        assertEquals(0, ph % 16)
        assertTrue(ph > pw)
        assertTrue(ph <= 1920)
        val pRatioDiff = kotlin.math.abs((pw.toDouble() / ph) - (1440.0 / 3200.0))
        assertTrue("Aspect drift portrait troppo alto: $pRatioDiff", pRatioDiff < 0.02)

        val (lw, lh) = ScreenPresets.computeAlignedScreenSize(3200, 1440, maxLongEdge = 1920, maxShortEdge = 1080)
        assertEquals(0, lw % 16)
        assertEquals(0, lh % 16)
        assertTrue(lw > lh)
        assertTrue(lw <= 1920)
        val lRatioDiff = kotlin.math.abs((lw.toDouble() / lh) - (3200.0 / 1440.0))
        assertTrue("Aspect drift landscape troppo alto: $lRatioDiff", lRatioDiff < 0.02)
    }
}
