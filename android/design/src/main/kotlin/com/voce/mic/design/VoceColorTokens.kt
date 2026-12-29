// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.design

import androidx.compose.ui.graphics.Color
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow

/**
 * Palette di fallback del tema Material 3 (usata quando il colore dinamico Material You
 * non è attivo) e riferimento per le verifiche di contrasto WCAG AA. Le schermate usano
 * esclusivamente MaterialTheme.colorScheme / typography / shapes.
 *
 * Fondo #100A0D, pannelli #211418, accento #FF414D, testo #FFF1D6, secondario #D9B9B7.
 */
object VoceColorTokens {
    val Fondo = Color(0xFF100A0D)
    val Pannello = Color(0xFF211418)
    val RossoAttivo = Color(0xFFFF414D)
    val OmbraPiena = Color(0xFF6E1420)
    val BordoSecondario = Color(0xFF6B2D36)
    val TestoAvorio = Color(0xFFFFF1D6)
    val TestoSecondario = Color(0xFFD9B9B7)
    val Attenzione = Color(0xFFFFC052)
    val Ok = Color(0xFF72E3A4)
    val NeroVideo = Color(0xFF000000)

    /** Testo scuro obbligatorio su pulsanti rossi per contrasto WCAG AA. */
    val TestoSuRosso = Fondo

    fun relativeLuminance(c: Color): Double {
        fun channel(v: Float): Double {
            val d = v.toDouble()
            return if (d <= 0.03928) d / 12.92 else ((d + 0.055) / 1.055).pow(2.4)
        }
        return 0.2126 * channel(c.red) + 0.7152 * channel(c.green) + 0.0722 * channel(c.blue)
    }

    fun contrastRatio(a: Color, b: Color): Double {
        val la = relativeLuminance(a)
        val lb = relativeLuminance(b)
        val hi = max(la, lb)
        val lo = min(la, lb)
        return (hi + 0.05) / (lo + 0.05)
    }
}
