// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.ui.theme

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import com.voce.mic.design.VoceColorTokens

/**
 * Alias retrocompatibile verso i token definitivi VOCE rosso 8-bit (Sezione J1).
 * Mappa ogni vecchio riferimento di VoceMainScreen sulla palette definitiva rosso 8-bit.
 */
object VoceColors {
    val Graphite = VoceColorTokens.Fondo
    val Background = VoceColorTokens.Fondo
    val Surface = VoceColorTokens.Pannello
    val SurfaceAlt = VoceColorTokens.Pannello
    val SurfaceCard = VoceColorTokens.Pannello
    val SurfaceElevated = VoceColorTokens.Pannello
    val Border = VoceColorTokens.BordoSecondario
    val Accent = VoceColorTokens.RossoAttivo
    val Mint = VoceColorTokens.RossoAttivo
    val AccentMint = VoceColorTokens.RossoAttivo
    val AccentMintDim = VoceColorTokens.OmbraPiena
    val Ivory = VoceColorTokens.TestoAvorio
    val TextPrimary = VoceColorTokens.TestoAvorio
    val MutedText = VoceColorTokens.TestoSecondario
    val TextSecondary = VoceColorTokens.TestoSecondario
    val Amber = VoceColorTokens.Attenzione
    val Warning = VoceColorTokens.Attenzione
    val Coral = VoceColorTokens.RossoAttivo
    val MuteCoral = VoceColorTokens.RossoAttivo
    val OnAccent = VoceColorTokens.TestoSuRosso
    val VideoBlack = VoceColorTokens.NeroVideo
}

private val VoceRossoColorScheme = darkColorScheme(
    primary = VoceColorTokens.RossoAttivo,
    onPrimary = VoceColorTokens.TestoSuRosso,
    secondary = VoceColorTokens.Attenzione,
    onSecondary = VoceColorTokens.Fondo,
    background = VoceColorTokens.Fondo,
    onBackground = VoceColorTokens.TestoAvorio,
    surface = VoceColorTokens.Pannello,
    onSurface = VoceColorTokens.TestoAvorio,
    surfaceVariant = VoceColorTokens.Pannello,
    onSurfaceVariant = VoceColorTokens.TestoSecondario,
    outline = VoceColorTokens.BordoSecondario,
    error = VoceColorTokens.RossoAttivo,
    onError = VoceColorTokens.TestoSuRosso
)

@Composable
fun VoceTheme(content: @Composable () -> Unit) {
    MaterialTheme(
        colorScheme = VoceRossoColorScheme,
        content = content
    )
}
