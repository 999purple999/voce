// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.design

import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import kotlin.math.abs

/**
 * Logo pixel originale Voce: microfono + tre barre crescenti (Sezione J1).
 */
@Composable
fun VocePixelLogo(
    modifier: Modifier = Modifier,
    color: Color = VoceColorTokens.RossoAttivo,
    accent: Color = VoceColorTokens.TestoAvorio
) {
    Canvas(modifier = modifier.size(width = 28.dp, height = 24.dp)) {
        val u = size.minDimension / 12f
        // Capsula microfono
        drawRect(accent, topLeft = Offset(1f * u, 1f * u), size = Size(4f * u, 6f * u))
        drawRect(color, topLeft = Offset(2f * u, 2f * u), size = Size(2f * u, 4f * u))
        // Forcella + base
        drawRect(accent, topLeft = Offset(0f * u, 5f * u), size = Size(1f * u, 3f * u))
        drawRect(accent, topLeft = Offset(5f * u, 5f * u), size = Size(1f * u, 3f * u))
        drawRect(accent, topLeft = Offset(1f * u, 8f * u), size = Size(4f * u, 1f * u))
        drawRect(accent, topLeft = Offset(2.5f * u, 9f * u), size = Size(1f * u, 2f * u))
        drawRect(accent, topLeft = Offset(1f * u, 11f * u), size = Size(4f * u, 1f * u))
        // Tre barre crescenti
        drawRect(color, topLeft = Offset(8f * u, 7f * u), size = Size(1.5f * u, 4f * u))
        drawRect(color, topLeft = Offset(10.5f * u, 4.5f * u), size = Size(1.5f * u, 6.5f * u))
        drawRect(color, topLeft = Offset(13f * u, 2f * u), size = Size(1.5f * u, 9f * u))
    }
}

/**
 * Contenitore ortogonale rosso 8-bit con contorno 2 dp e ombra piatta inferiore 4 dp.
 */
@Composable
fun VocePixelPanel(
    modifier: Modifier = Modifier,
    backgroundColor: Color = VoceColorTokens.Pannello,
    borderColor: Color = VoceColorTokens.BordoSecondario,
    shadowColor: Color = VoceColorTokens.OmbraPiena,
    contentPadding: Dp = 12.dp,
    content: @Composable BoxScope.() -> Unit
) {
    Box(modifier = modifier) {
        // Ombra piatta inferiore 4 dp
        Box(
            modifier = Modifier
                .matchParentSize()
                .padding(top = 4.dp)
                .background(shadowColor)
        )
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .padding(bottom = 4.dp)
                .background(backgroundColor)
                .border(1.dp, borderColor)
                .padding(contentPadding),
            content = content
        )
    }
}

/**
 * Pulsante pixel rosso 8-bit con pressione +2 dp e ritorno 80 ms (rispetta riduzione movimento).
 */
@Composable
fun VocePixelButton(
    text: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    isPrimary: Boolean = true,
    reducedMotion: Boolean = false,
    contentDescriptionIt: String = text
) {
    val interaction = remember { MutableInteractionSource() }
    val pressed by interaction.collectIsPressedAsState()
    val targetOffset = if (pressed && enabled) 2.dp else 0.dp
    val offsetY by if (reducedMotion) {
        remember(targetOffset) { androidx.compose.runtime.mutableStateOf(targetOffset) }
    } else {
        animateDpAsState(targetValue = targetOffset, animationSpec = tween(durationMillis = 80), label = "btnPress")
    }

    val bg = when {
        !enabled -> VoceColorTokens.Pannello
        isPrimary -> VoceColorTokens.RossoAttivo
        else -> VoceColorTokens.Pannello
    }
    val fg = when {
        !enabled -> VoceColorTokens.TestoSecondario
        isPrimary -> VoceColorTokens.TestoSuRosso
        else -> VoceColorTokens.TestoAvorio
    }
    val border = if (isPrimary && enabled) VoceColorTokens.TestoAvorio else VoceColorTokens.BordoSecondario

    Box(
        modifier = modifier
            .height(52.dp)
            .semantics {
                contentDescription = contentDescriptionIt
            }
            .clickable(
                interactionSource = interaction,
                indication = null,
                enabled = enabled,
                role = Role.Button,
                onClick = onClick
            )
    ) {
        Box(
            modifier = Modifier
                .matchParentSize()
                .padding(top = 4.dp)
                .background(VoceColorTokens.OmbraPiena)
        )
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .height(48.dp)
                .offset(y = offsetY)
                .background(bg)
                .border(2.dp, border),
            contentAlignment = Alignment.Center
        ) {
            Text(
                text = text.uppercase(),
                color = fg,
                fontSize = 15.sp,
                fontWeight = FontWeight.Bold,
                fontFamily = FontFamily.Monospace,
                letterSpacing = 1.sp
            )
        }
    }
}

/**
 * Waveform audio bipolare lineare (Sezione J2): min/max per colonna da ring reale di 2 s,
 * baseline centrale, NESSUNA scala dB sull'asse lineare!
 */
@Composable
fun BipolarAudioWaveform(
    minColumns: FloatArray,
    maxColumns: FloatArray,
    isLive: Boolean,
    modifier: Modifier = Modifier,
    labelIt: String = "FORMA D'ONDA PCM"
) {
    Column(
        modifier = modifier
            .fillMaxWidth()
            .background(VoceColorTokens.NeroVideo)
            .border(2.dp, VoceColorTokens.BordoSecondario)
            .padding(8.dp)
    ) {
        Row(modifier = Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text(
                text = labelIt,
                color = VoceColorTokens.TestoSecondario,
                fontSize = 11.sp,
                fontFamily = FontFamily.Monospace
            )
            Spacer(modifier = Modifier.weight(1f))
            Text(
                text = if (isLive) "2 s · LINEARE" else "IN ATTESA",
                color = if (isLive) VoceColorTokens.TestoAvorio else VoceColorTokens.TestoSecondario,
                fontSize = 11.sp,
                fontFamily = FontFamily.Monospace
            )
        }
        Spacer(modifier = Modifier.height(6.dp))
        Canvas(
            modifier = Modifier
                .fillMaxWidth()
                .height(72.dp)
        ) {
            val midY = size.height / 2f
            // Baseline centrale
            drawLine(
                color = VoceColorTokens.BordoSecondario,
                start = Offset(0f, midY),
                end = Offset(size.width, midY),
                strokeWidth = 2f
            )
            val cols = minColumns.size.coerceAtMost(maxColumns.size)
            if (!isLive || cols == 0) return@Canvas
            val stepX = size.width / cols.toFloat()
            val barW = (stepX * 0.72f).coerceAtLeast(2f)
            for (i in 0 until cols) {
                val lo = minColumns[i].coerceIn(-1f, 1f)
                val hi = maxColumns[i].coerceIn(-1f, 1f)
                val yTop = midY - hi * (size.height * 0.48f)
                val yBot = midY - lo * (size.height * 0.48f)
                val h = (yBot - yTop).coerceAtLeast(2f)
                val peak = maxOf(abs(lo), abs(hi))
                val barColor = if (peak >= 0.89f) VoceColorTokens.Attenzione else VoceColorTokens.RossoAttivo
                drawRect(
                    color = barColor,
                    topLeft = Offset(i * stepX, yTop),
                    size = Size(barW, h)
                )
            }
        }
    }
}

/**
 * Meter RMS e Picco in dBFS SEPARATO dalla waveform bipolare (Sezione J2).
 */
@Composable
fun SeparateDbfsMeter(
    rmsDbfs: Float,
    peakDbfs: Float,
    clipping: Boolean,
    modifier: Modifier = Modifier
) {
    val rmsFrac = ((rmsDbfs + 60f) / 60f).coerceIn(0f, 1f)
    val peakFrac = ((peakDbfs + 60f) / 60f).coerceIn(0f, 1f)
    Row(
        modifier = modifier
            .fillMaxWidth()
            .background(VoceColorTokens.Pannello)
            .border(2.dp, VoceColorTokens.BordoSecondario)
            .padding(horizontal = 8.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(
            text = String.format("RMS %5.1f dBFS", rmsDbfs),
            color = VoceColorTokens.TestoAvorio,
            fontSize = 11.sp,
            fontFamily = FontFamily.Monospace
        )
        Spacer(modifier = Modifier.width(8.dp))
        Canvas(
            modifier = Modifier
                .weight(1f)
                .height(10.dp)
        ) {
            drawRect(VoceColorTokens.NeroVideo, size = size)
            drawRect(VoceColorTokens.RossoAttivo, size = Size(size.width * rmsFrac, size.height))
            val px = (size.width * peakFrac - 2f).coerceIn(0f, size.width - 2f)
            drawRect(
                color = if (clipping) VoceColorTokens.Attenzione else VoceColorTokens.TestoAvorio,
                topLeft = Offset(px, 0f),
                size = Size(2f, size.height)
            )
        }
        Spacer(modifier = Modifier.width(8.dp))
        Text(
            text = if (clipping) "CLIP" else String.format("PK %5.1f", peakDbfs),
            color = if (clipping) VoceColorTokens.Attenzione else VoceColorTokens.TestoSecondario,
            fontSize = 11.sp,
            fontWeight = FontWeight.Bold,
            fontFamily = FontFamily.Monospace
        )
    }
}
