// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.ui.theme

import android.os.Build
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.dynamicDarkColorScheme
import androidx.compose.material3.dynamicLightColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import com.voce.mic.design.VoceColorTokens

/**
 * Tema Material 3 di VOCE Studio.
 *
 * Su Android 12+ (minSdk 37) usa di default Material You (dynamicDark/LightColorScheme)
 * così i componenti seguono il design system di sistema. Se il colore dinamico non è
 * disponibile o viene disattivato, resta una palette di fallback ad alto contrasto
 * (verificata WCAG AA da ContrastVerificationTest).
 *
 * Tipografia e forme sono quelle standard Material 3: nessun font monospace o forma
 * "pixel" personalizzata.
 */
private val VoceDarkFallbackScheme = darkColorScheme(
    primary = VoceColorTokens.RossoAttivo,
    onPrimary = VoceColorTokens.TestoSuRosso,
    primaryContainer = VoceColorTokens.OmbraPiena,
    onPrimaryContainer = VoceColorTokens.TestoAvorio,
    secondary = VoceColorTokens.Attenzione,
    onSecondary = VoceColorTokens.Fondo,
    secondaryContainer = Color(0xFF4A3310),
    onSecondaryContainer = Color(0xFFFFE0B2),
    tertiary = VoceColorTokens.Ok,
    onTertiary = VoceColorTokens.Fondo,
    tertiaryContainer = Color(0xFF124A2E),
    onTertiaryContainer = Color(0xFFA8F0CA),
    background = VoceColorTokens.Fondo,
    onBackground = VoceColorTokens.TestoAvorio,
    surface = VoceColorTokens.Pannello,
    onSurface = VoceColorTokens.TestoAvorio,
    surfaceVariant = Color(0xFF331A20),
    onSurfaceVariant = VoceColorTokens.TestoSecondario,
    outline = Color(0xFF9A6A72),
    outlineVariant = VoceColorTokens.BordoSecondario,
    error = Color(0xFFFFB4AB),
    onError = Color(0xFF690005),
    errorContainer = Color(0xFF93000A),
    onErrorContainer = Color(0xFFFFDAD6),
)

private val VoceLightFallbackScheme = lightColorScheme(
    primary = Color(0xFFB32630),
    onPrimary = Color(0xFFFFFFFF),
    primaryContainer = Color(0xFFFFDADB),
    onPrimaryContainer = Color(0xFF400009),
    secondary = Color(0xFF7A5900),
    onSecondary = Color(0xFFFFFFFF),
    secondaryContainer = Color(0xFFFFDEA6),
    onSecondaryContainer = Color(0xFF271900),
    tertiary = Color(0xFF2E6B47),
    onTertiary = Color(0xFFFFFFFF),
    tertiaryContainer = Color(0xFFB4F1CC),
    onTertiaryContainer = Color(0xFF002112),
    background = Color(0xFFFFF8F6),
    onBackground = Color(0xFF22191A),
    surface = Color(0xFFFFF8F6),
    onSurface = Color(0xFF22191A),
    surfaceVariant = Color(0xFFF5DDDF),
    onSurfaceVariant = Color(0xFF534345),
    outline = Color(0xFF857374),
    outlineVariant = Color(0xFFD8C2C3),
    error = Color(0xFFBA1A1A),
    onError = Color(0xFFFFFFFF),
    errorContainer = Color(0xFFFFDAD6),
    onErrorContainer = Color(0xFF410002),
)

@Composable
fun VoceTheme(
    darkTheme: Boolean = isSystemInDarkTheme(),
    dynamicColor: Boolean = true,
    content: @Composable () -> Unit,
) {
    val context = LocalContext.current
    val colorScheme = when {
        dynamicColor && Build.VERSION.SDK_INT >= Build.VERSION_CODES.S -> {
            if (darkTheme) dynamicDarkColorScheme(context) else dynamicLightColorScheme(context)
        }
        darkTheme -> VoceDarkFallbackScheme
        else -> VoceLightFallbackScheme
    }
    MaterialTheme(
        colorScheme = colorScheme,
        content = content,
    )
}
