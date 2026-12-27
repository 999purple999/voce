package com.voce.mic.design

import org.junit.Assert.assertTrue
import org.junit.Test

class ContrastVerificationTest {

    @Test
    fun allPrimaryTokenPairs_meetWcagAA() {
        val pairs = listOf(
            "TestoAvorio su Fondo" to (VoceColorTokens.TestoAvorio to VoceColorTokens.Fondo),
            "TestoAvorio su Pannello" to (VoceColorTokens.TestoAvorio to VoceColorTokens.Pannello),
            "TestoSecondario su Fondo" to (VoceColorTokens.TestoSecondario to VoceColorTokens.Fondo),
            "TestoSecondario su Pannello" to (VoceColorTokens.TestoSecondario to VoceColorTokens.Pannello),
            "TestoSuRosso su RossoAttivo" to (VoceColorTokens.TestoSuRosso to VoceColorTokens.RossoAttivo),
            "Attenzione su Fondo" to (VoceColorTokens.Attenzione to VoceColorTokens.Fondo),
            "Attenzione su Pannello" to (VoceColorTokens.Attenzione to VoceColorTokens.Pannello)
        )
        for ((name, pair) in pairs) {
            val ratio = VoceColorTokens.contrastRatio(pair.first, pair.second)
            assertTrue("Contrasto insufficiente per $name: ${String.format("%.2f", ratio)}:1 (< 4.5:1)", ratio >= 4.5)
        }
    }
}
