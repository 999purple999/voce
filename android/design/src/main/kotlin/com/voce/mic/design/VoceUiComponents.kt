// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.design

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Button
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedCard
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import java.util.Locale
import kotlin.math.abs

/** Marchio VOCE: tre barre di livello con i colori Material 3 correnti. */
@Composable
fun VoceLogo(
    modifier: Modifier = Modifier,
    color: Color = MaterialTheme.colorScheme.primary,
    accent: Color = MaterialTheme.colorScheme.onSurface,
) {
    val barColor = color
    val accentColor = accent
    Canvas(
        modifier = modifier
            .size(28.dp)
            .semantics { contentDescription = "VOCE" },
    ) {
        val w = size.width
        val h = size.height
        val barWidth = w * 0.2f
        val heights = floatArrayOf(0.45f, 0.9f, 0.62f)
        heights.forEachIndexed { index, fraction ->
            val x = w * (0.12f + index * 0.3f)
            val barHeight = h * fraction
            drawRoundRect(
                color = if (index == 1) barColor else accentColor,
                topLeft = Offset(x, (h - barHeight) / 2f),
                size = Size(barWidth, barHeight),
                cornerRadius = CornerRadius(barWidth / 2f),
            )
        }
    }
}

/** Contenitore Material 3 (OutlinedCard) condiviso dalle schermate VOCE. */
@Composable
fun VocePanel(
    modifier: Modifier = Modifier,
    backgroundColor: Color = MaterialTheme.colorScheme.surface,
    borderColor: Color = MaterialTheme.colorScheme.outlineVariant,
    contentPadding: Dp = 16.dp,
    content: @Composable BoxScope.() -> Unit,
) {
    OutlinedCard(
        modifier = modifier.fillMaxWidth(),
        shape = MaterialTheme.shapes.medium,
        colors = CardDefaults.outlinedCardColors(containerColor = backgroundColor),
        border = BorderStroke(1.dp, borderColor),
    ) {
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .padding(contentPadding),
            content = content,
        )
    }
}

/** Pulsante Material 3 (Button / OutlinedButton) con area tattile minima 48 dp. */
@Composable
fun VoceButton(
    text: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    isPrimary: Boolean = true,
    reducedMotion: Boolean = false,
    contentDescriptionIt: String = text,
) {
    val semanticsModifier = modifier
        .heightIn(min = 48.dp)
        .semantics {
            contentDescription = contentDescriptionIt
            role = Role.Button
        }
    if (isPrimary) {
        Button(
            onClick = onClick,
            enabled = enabled,
            modifier = semanticsModifier,
        ) {
            Text(
                text = text,
                style = MaterialTheme.typography.labelLarge,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
            )
        }
    } else {
        OutlinedButton(
            onClick = onClick,
            enabled = enabled,
            modifier = semanticsModifier,
            border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline),
        ) {
            Text(
                text = text,
                style = MaterialTheme.typography.labelLarge,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
}

/**
 * Visualizzazione funzionale della forma d'onda audio (dati reali dal ring di 2 s).
 * È l'unico Canvas di dominio: colori, tipografia e contenitore sono Material 3.
 */
@Composable
fun BipolarAudioWaveform(
    minColumns: FloatArray,
    maxColumns: FloatArray,
    isLive: Boolean,
    modifier: Modifier = Modifier,
    labelIt: String = "Forma d'onda PCM",
) {
    val primaryColor = MaterialTheme.colorScheme.primary
    val tertiaryColor = MaterialTheme.colorScheme.tertiary
    val outlineColor = MaterialTheme.colorScheme.outlineVariant
    OutlinedCard(
        modifier = modifier
            .fillMaxWidth()
            .semantics {
                contentDescription = if (isLive) "$labelIt in diretta" else "$labelIt in attesa"
            },
        shape = MaterialTheme.shapes.medium,
        colors = CardDefaults.outlinedCardColors(containerColor = MaterialTheme.colorScheme.surfaceVariant),
        border = BorderStroke(1.dp, outlineColor),
    ) {
        Column(modifier = Modifier.padding(12.dp)) {
            Row(modifier = Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text(
                    text = labelIt,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    style = MaterialTheme.typography.labelSmall,
                )
                Spacer(modifier = Modifier.weight(1f))
                Text(
                    text = if (isLive) "2 s · lineare" else "In attesa",
                    color = if (isLive) MaterialTheme.colorScheme.onSurface else MaterialTheme.colorScheme.onSurfaceVariant,
                    style = MaterialTheme.typography.labelSmall,
                )
            }
            Spacer(modifier = Modifier.height(8.dp))
            Canvas(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(72.dp),
            ) {
                val midY = size.height / 2f
                drawLine(
                    color = outlineColor,
                    start = Offset(0f, midY),
                    end = Offset(size.width, midY),
                    strokeWidth = 2f,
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
                    drawRect(
                        color = if (peak >= 0.89f) tertiaryColor else primaryColor,
                        topLeft = Offset(i * stepX, yTop),
                        size = Size(barW, h),
                    )
                }
            }
        }
    }
}

/** Meter RMS e picco in dBFS separato dalla forma d'onda, in stile Material 3. */
@Composable
fun SeparateDbfsMeter(
    rmsDbfs: Float,
    peakDbfs: Float,
    clipping: Boolean,
    modifier: Modifier = Modifier,
) {
    val rmsFrac = ((rmsDbfs + 60f) / 60f).coerceIn(0f, 1f)
    val peakFrac = ((peakDbfs + 60f) / 60f).coerceIn(0f, 1f)
    val primaryColor = MaterialTheme.colorScheme.primary
    val tertiaryColor = MaterialTheme.colorScheme.tertiary
    val trackColor = MaterialTheme.colorScheme.surface
    val peakColor = MaterialTheme.colorScheme.onSurface
    val stateText = String.format(
        Locale.US,
        if (clipping) "RMS %.1f dBFS, picco %.1f dBFS, clipping" else "RMS %.1f dBFS, picco %.1f dBFS",
        rmsDbfs,
        peakDbfs,
    )
    Row(
        modifier = modifier
            .fillMaxWidth()
            .background(MaterialTheme.colorScheme.surfaceVariant, MaterialTheme.shapes.small)
            .padding(horizontal = 10.dp, vertical = 8.dp)
            .semantics { contentDescription = stateText },
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Text(
            text = String.format(Locale.US, "RMS %5.1f dBFS", rmsDbfs),
            color = MaterialTheme.colorScheme.onSurface,
            style = MaterialTheme.typography.labelSmall,
        )
        Canvas(
            modifier = Modifier
                .weight(1f)
                .height(10.dp),
        ) {
            drawRect(trackColor, size = size)
            drawRect(primaryColor, size = Size(size.width * rmsFrac, size.height))
            val px = (size.width * peakFrac - 2f).coerceIn(0f, size.width - 2f)
            drawRect(
                color = if (clipping) tertiaryColor else peakColor,
                topLeft = Offset(px, 0f),
                size = Size(2f, size.height),
            )
        }
        Text(
            text = if (clipping) "CLIP" else String.format(Locale.US, "PK %5.1f", peakDbfs),
            color = if (clipping) MaterialTheme.colorScheme.tertiary else MaterialTheme.colorScheme.onSurfaceVariant,
            style = MaterialTheme.typography.labelSmall,
        )
    }
}
