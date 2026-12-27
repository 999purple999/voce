package com.voce.mic.apv

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ApvPresetsAndInspectorTest {

    @Test
    fun builtInPresets_matchSectionCContract() {
        assertEquals(4, BuiltInApvPresets.ALL.size)
        assertEquals("Studio 60", BuiltInApvPresets.STUDIO_60.nameIt)
        assertEquals(1920, BuiltInApvPresets.STUDIO_60.width)
        assertEquals(1080, BuiltInApvPresets.STUDIO_60.height)
        assertEquals(60, BuiltInApvPresets.STUDIO_60.fpsNum)
        assertFalse(BuiltInApvPresets.STUDIO_60.requiresBandwidthCheck)

        assertTrue(BuiltInApvPresets.UHD_60.requiresBandwidthCheck)
        assertEquals(3840, BuiltInApvPresets.UHD_60.width)
        assertEquals(2160, BuiltInApvPresets.UHD_60.height)
    }

    @Test
    fun bitstreamInspector_detectsApv1Signature() {
        val fake = ByteArray(32)
        // 'aPv1'
        fake[0] = 0x61; fake[1] = 0x50; fake[2] = 0x76; fake[3] = 0x31
        // pbu_size = 20
        fake[4] = 0; fake[5] = 0; fake[6] = 0; fake[7] = 20
        // pbu_type = 1 (primary frame)
        fake[8] = 1
        // profile_idc = 33 (422_10), level_idc = 123, band_idc = 1
        fake[12] = 33; fake[13] = 123; fake[14] = (1 shl 5).toByte()
        // width = 1920 (0x000780)
        fake[15] = 0x00; fake[16] = 0x07; fake[17] = 0x80.toByte()
        // height = 1080 (0x000438)
        fake[18] = 0x00; fake[19] = 0x04; fake[20] = 0x38
        // chroma 4:2:2 (2) << 4 | bit_depth_minus_8 (2 => 10-bit)
        fake[21] = ((2 shl 4) or 2).toByte()

        val summary = ApvBitstreamInspector.inspectAccessUnit(fake)
        assertTrue(summary.hasValidSignature)
        assertEquals(1, summary.pbuType)
        assertEquals(33, summary.profileIdc)
        assertEquals(1920, summary.width)
        assertEquals(1080, summary.height)
        assertEquals(2, summary.chromaFormatIdc)
        assertEquals(10, summary.bitDepth)
    }
}
