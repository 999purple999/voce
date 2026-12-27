// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.camera

import kotlin.math.abs
import kotlin.math.roundToInt

/**
 * Modalita di lettura sensore / inquadratura (Full Sensor Readout & Open Gate).
 * Distingue chiaramente l'area attiva del sensore dal rapporto di uscita. Mai stretching.
 */
enum class SensorReadoutMode(val labelIt: String, val targetAspect: Float?) {
    FULL_SENSOR_OPEN_GATE("Full Sensor / Open Gate", null),
    FULL_FOV("Full Field of View", null),
    NATIVE_4_3_PILLARBOX("4:3 nativo (pillarbox)", 4f / 3f),
    STANDARD_16_9("16:9 standard", 16f / 9f),
    CINEMA_21_9("21:9 cinematografico", 21f / 9f),
    VERTICAL_9_16("9:16 verticale", 9f / 16f),
    CUSTOM_CROP("Crop personalizzato", null)
}

/**
 * Le 5 modalita obbligatorie di stabilizzazione hardware/elettronica.
 */
enum class StabilizationMode(val labelIt: String, val descriptionIt: String) {
    OFF("OFF", "OIS e EIS disattivate — massimo campo visivo"),
    OIS_ONLY("OIS Only", "Stabilizzazione ottica hardware attiva, EIS off, nessun crop digitale aggiuntivo"),
    EIS_ONLY("EIS Only", "Stabilizzazione elettronica interna con crop digitale"),
    HYBRID("Hybrid", "OIS + EIS simultanee (solo se verificate dal dispositivo)"),
    TRIPOD_STUDIO("Tripod / Studio", "Supporto fisso: EIS off, OIS configurabile contro micro-oscillazioni")
}

data class CropRectF(
    val left: Float = 0f,
    val top: Float = 0f,
    val width: Float = 1f,
    val height: Float = 1f
) {
    val right: Float get() = left + width
    val bottom: Float get() = top + height
    val aspect: Float get() = if (height > 0f) width / height else 1f
}

/**
 * Calcola il rettangolo SCALER_CROP_REGION senza mai applicare stretching all'immagine.
 */
object SensorCropMath {
    fun computeNormalizedCrop(
        mode: SensorReadoutMode,
        sensorWidth: Int,
        sensorHeight: Int,
        customCrop: CropRectF = CropRectF(),
        offsetX: Float = 0f,
        offsetY: Float = 0f
    ): CropRectF {
        if (sensorWidth <= 0 || sensorHeight <= 0) return CropRectF()
        val nativeAspect = sensorWidth.toFloat() / sensorHeight.toFloat()

        return when (mode) {
            SensorReadoutMode.FULL_SENSOR_OPEN_GATE,
            SensorReadoutMode.FULL_FOV,
            SensorReadoutMode.NATIVE_4_3_PILLARBOX -> CropRectF(0f, 0f, 1f, 1f)

            SensorReadoutMode.CUSTOM_CROP -> {
                val w = customCrop.width.coerceIn(0.2f, 1f)
                val h = customCrop.height.coerceIn(0.2f, 1f)
                val l = customCrop.left.coerceIn(0f, 1f - w)
                val t = customCrop.top.coerceIn(0f, 1f - h)
                CropRectF(l, t, w, h)
            }

            SensorReadoutMode.STANDARD_16_9,
            SensorReadoutMode.CINEMA_21_9,
            SensorReadoutMode.VERTICAL_9_16 -> {
                val target = mode.targetAspect ?: nativeAspect
                if (abs(target - nativeAspect) < 0.01f) {
                    CropRectF(0f, 0f, 1f, 1f)
                } else if (target > nativeAspect) {
                    // Taglia in verticale
                    val h = (nativeAspect / target).coerceIn(0.1f, 1f)
                    val maxTop = 1f - h
                    val top = (maxTop * 0.5f + offsetY * maxTop * 0.5f).coerceIn(0f, maxTop)
                    CropRectF(0f, top, 1f, h)
                } else {
                    // Taglia in orizzontale
                    val w = (target / nativeAspect).coerceIn(0.1f, 1f)
                    val maxLeft = 1f - w
                    val left = (maxLeft * 0.5f + offsetX * maxLeft * 0.5f).coerceIn(0f, maxLeft)
                    CropRectF(left, 0f, w, 1f)
                }
            }
        }
    }

    fun toPixelRect(norm: CropRectF, sensorW: Int, sensorH: Int): IntArray {
        val left = (norm.left * sensorW).roundToInt().coerceIn(0, sensorW - 2)
        val top = (norm.top * sensorH).roundToInt().coerceIn(0, sensorH - 2)
        val w = (norm.width * sensorW).roundToInt().coerceIn(2, sensorW - left)
        val h = (norm.height * sensorH).roundToInt().coerceIn(2, sensorH - top)
        return intArrayOf(left, top, left + w, top + h)
    }

    /**
     * Risolve la combinazione effettiva (OIS, EIS) rifiutando Hybrid se non supportato.
     */
    fun resolveStabilization(
        mode: StabilizationMode,
        hasOis: Boolean,
        hasEis: Boolean,
        supportsSimultaneousOisEis: Boolean,
        tripodOisEnabled: Boolean = false
    ): Pair<Boolean, Boolean> {
        return when (mode) {
            StabilizationMode.OFF -> false to false
            StabilizationMode.OIS_ONLY -> hasOis to false
            StabilizationMode.EIS_ONLY -> false to hasEis
            StabilizationMode.HYBRID -> {
                if (hasOis && hasEis && supportsSimultaneousOisEis) true to true
                else if (hasOis) true to false
                else false to hasEis
            }
            StabilizationMode.TRIPOD_STUDIO -> (hasOis && tripodOisEnabled) to false
        }
    }
}
