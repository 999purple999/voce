package com.voce.mic.color

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayInputStream

class CubeLut3DTest {
    @Test
    fun identityLutPreservesColors() {
        val lut = CubeLut3D.createIdentity(17)
        val out = lut.evaluateCpu(0.25f, 0.5f, 0.75f)
        assertEquals(0.25f, out[0], 0.002f)
        assertEquals(0.50f, out[1], 0.002f)
        assertEquals(0.75f, out[2], 0.002f)
    }

    @Test
    fun parseCubeWithCommentsAndDomain() {
        val id = CubeLut3D.createIdentity(17)
        val sb = StringBuilder()
        sb.appendLine("# Commento di prova")
        sb.appendLine("TITLE \"Test 17\"")
        sb.appendLine("LUT_3D_SIZE 17")
        sb.appendLine("DOMAIN_MIN 0.0 0.0 0.0")
        sb.appendLine("DOMAIN_MAX 1.0 1.0 1.0")
        var idx = 0
        while (idx < id.rgbData.size) {
            sb.appendLine("${id.rgbData[idx]} ${id.rgbData[idx + 1]} ${id.rgbData[idx + 2]}")
            idx += 3
        }
        val parsed = CubeLut3D.parse(ByteArrayInputStream(sb.toString().toByteArray()))
        assertEquals("Test 17", parsed.title)
        assertEquals(17, parsed.size)
        val clamped = parsed.evaluateCpu(-0.5f, 1.5f, 0.5f)
        assertEquals(0f, clamped[0], 0.001f)
        assertEquals(1f, clamped[1], 0.001f)
        assertTrue(clamped[2] in 0.49f..0.51f)
    }

    @Test
    fun builtInLooksAlignWithCatalogAndGenerateValid33Luts() {
        assertEquals(
            listOf("neutra", "pelle", "ambra", "notte", "argento", "porcellana", "bosco", "palco"),
            CubeLut3D.BUILT_IN_LOOKS,
        )
        val neutra = CubeLut3D.createBuiltInLook("neutra", 33)
        val idOut = neutra.evaluateCpu(0.3f, 0.6f, 0.9f)
        assertEquals(0.3f, idOut[0], 0.002f)
        assertEquals(0.6f, idOut[1], 0.002f)
        assertEquals(0.9f, idOut[2], 0.002f)

        val argento = CubeLut3D.createBuiltInLook("argento", 33)
        val monoOut = argento.evaluateCpu(0.8f, 0.2f, 0.4f)
        assertEquals(monoOut[0], monoOut[1], 0.001f)
        assertEquals(monoOut[1], monoOut[2], 0.001f)

        for (id in CubeLut3D.BUILT_IN_LOOKS) {
            val lut = CubeLut3D.createBuiltInLook(id, 33)
            assertEquals(33, lut.size)
            assertEquals(33 * 33 * 33 * 3, lut.rgbData.size)
        }
    }
}
