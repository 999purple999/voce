// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.camera

/**
 * Configurazione granulare e reale della fotocamera allineata tra Android e Windows.
 */
data class CameraLiveConfig(
    val lensId: String = "0",
    val width: Int = 1920,
    val height: Int = 1080,
    val fps: Int = 60,
    val bitrateMbps: Int = 16,
    val codec: String = "HEVC_8", // HEVC_8, HEVC_10, APV
    val stabilization: String = "OIS Only",
    val fullSensor: Boolean = true,
    val aspectRatio: String = "Full Sensor / Open Gate",
    val zoom: Float = 1.0f,
) {
    val resolutionLabel: String
        get() = when {
            width >= 3840 -> "4K"
            width >= 1920 -> "1080p"
            else -> "720p"
        }

    val summaryShort: String
        get() = "${resolutionLabel}${fps} · ${bitrateMbps}M"
}

/**
 * Configurazione in tempo reale dello streaming schermo (MediaProjection -> HEVC SDR).
 */
data class ScreenLiveConfig(
    val resolution: String = "1080p", // 720p, 1080p, Nativo
    val fps: Int = 60,                // 30, 60
    val bitrateMbps: Int = 10,        // 4..20
    val orientation: String = "Auto", // Auto, Verticale, Orizzontale
) {
    val summaryShort: String
        get() = "${resolution}${fps} · ${bitrateMbps}M"

    val presetId: String
        get() = when {
            resolution.equals("720p", ignoreCase = true) -> "screen_720p60"
            resolution.equals("Nativo", ignoreCase = true) -> "screen_native"
            fps <= 30 -> "screen_1080p30"
            else -> "screen_1080p60"
        }

    val maxEdges: Pair<Int, Int>
        get() = when {
            resolution.equals("720p", ignoreCase = true) -> 1280 to 720
            resolution.equals("Nativo", ignoreCase = true) -> 2560 to 1440
            else -> 1920 to 1080
        }
}

/**
 * Filtro delle combinazioni hardware reali basato su [Camera2CapabilityProbe] / `capacita-video.json`.
 * Impedisce alla UI di esporre 4K60 o OIS su sensori/risoluzioni che non li supportano.
 */
object VideoCapabilityFilter {
    val ALL_STANDARD_RESOLUTIONS: List<Pair<Int, Int>> = listOf(
        1280 to 720,
        1920 to 1080,
        3840 to 2160,
    )

    val ALL_STANDARD_FPS: List<Int> = listOf(24, 30, 60)

    val ALL_STABILIZATION_MODES: List<String> = listOf(
        "OFF",
        "OIS Only",
        "EIS Only",
        "Hybrid",
        "Tripod / Studio",
    )

    fun supportedResolutionsFor(lens: CameraLensCapability): List<Pair<Int, Int>> {
        val available = lens.supportedOutputSizes.toSet()
        val filtered = ALL_STANDARD_RESOLUTIONS.filter { (w, h) -> "${w}x${h}" in available }
        return filtered.ifEmpty { listOf(1280 to 720, 1920 to 1080) }
    }

    fun supportedFpsFor(lens: CameraLensCapability, width: Int, height: Int): List<Int> {
        val minDurNs = when {
            width >= 3840 || height >= 2160 -> lens.minFrameDuration4kNs
            width >= 1920 || height >= 1080 -> lens.minFrameDuration1080pNs
            else -> lens.minFrameDuration1080pNs
        }
        val maxFps = if (minDurNs > 0L) {
            val raw = 1_000_000_000.0 / minDurNs.toDouble()
            // Tolleranza di arrotondamento per durate tipo 16_666_666 ns (60 fps) o 33_333_333 ns (30 fps)
            (raw + 0.5).toInt()
        } else {
            val maxAe = lens.aeFpsRanges.mapNotNull { r ->
                r.removePrefix("[").removeSuffix("]").split(",").getOrNull(1)?.trim()?.toIntOrNull()
            }.maxOrNull() ?: 60
            maxAe
        }
        return ALL_STANDARD_FPS.filter { it <= maxFps }.ifEmpty { listOf(30) }
    }

    fun supportedStabilizationModesFor(lens: CameraLensCapability): List<String> =
        if (lens.hasOis) {
            ALL_STABILIZATION_MODES
        } else {
            ALL_STABILIZATION_MODES.filter { it != "OIS Only" && it != "Hybrid" }
        }

    fun clampConfig(config: CameraLiveConfig, lens: CameraLensCapability?): CameraLiveConfig {
        val clampedBitrate = config.bitrateMbps.coerceIn(4, 45)
        val clampedZoom = config.zoom.coerceIn(0.6f, 5.0f)
        if (lens == null) {
            return config.copy(bitrateMbps = clampedBitrate, zoom = clampedZoom)
        }
        val resList = supportedResolutionsFor(lens)
        val (w, h) = resList.firstOrNull { it.first == config.width && it.second == config.height }
            ?: resList.last()
        val fpsList = supportedFpsFor(lens, w, h)
        val fps = if (config.fps in fpsList) config.fps else fpsList.last()
        val stabList = supportedStabilizationModesFor(lens)
        val stab = if (config.stabilization in stabList) config.stabilization else stabList.first()
        return config.copy(
            lensId = lens.cameraId,
            width = w,
            height = h,
            fps = fps,
            bitrateMbps = clampedBitrate,
            stabilization = stab,
            zoom = clampedZoom,
        )
    }

    fun lensDisplayLabel(lens: CameraLensCapability): String {
        val focal = lens.focalLengthsMm.firstOrNull()?.let { "%.1fmm".format(java.util.Locale.US, it) } ?: ""
        val role = when {
            lens.facing == "front" -> "Frontale"
            lens.cameraId == "0" -> "Principale"
            lens.cameraId == "2" -> "Wide"
            lens.cameraId == "3" -> "Ultrawide"
            lens.cameraId == "4" -> "Tele"
            else -> if (lens.isLogical) "Logica" else "Fisica"
        }
        val oisTag = if (lens.hasOis) " · OIS" else ""
        val focalTag = if (focal.isNotEmpty()) " $focal" else ""
        return "${lens.cameraId} · $role$focalTag$oisTag"
    }

    /**
     * Profilo hardware reale verificato sul dispositivo di riferimento 25102PCBEG (myron_eea, API 37).
     * Usato esclusivamente come fallback iniziale prima che Camera2CapabilityProbe termini.
     */
    fun defaultFallbackLenses(): List<CameraLensCapability> = listOf(
        CameraLensCapability(
            cameraId = "0", isLogical = true, physicalIds = listOf("2", "3", "4"),
            facing = "back", sensorOrientationDeg = 90, focalLengthsMm = listOf(6.62f),
            timestampSource = "REALTIME", hasFlash = true, supportsManualSensor = true,
            supportsHlg10 = true, nativeLogAvailable = false,
            supportedOutputSizes = listOf("1280x720", "1920x1080", "3840x2160"),
            aeFpsRanges = listOf("[15,15]", "[24,24]", "[30,30]", "[60,60]"),
            minFrameDuration1080pNs = 16_666_666L, minFrameDuration4kNs = 33_333_333L,
            isoRange = "64-4079", exposureTimeRangeNs = null, minFocusDistanceDiopters = 10f,
            hasOis = true, hasVideoStabilization = true, hasOisStatisticsData = true,
            activeArraySize = "4096x3072", pixelArraySize = "4096x3072", preCorrectionArraySize = null,
            physicalSizeMm = null, maxResolutionArraySize = null, supportsUltraHighRes = false,
            horizontalFovDeg = 0f, verticalFovDeg = 0f,
        ),
        CameraLensCapability(
            cameraId = "2", isLogical = false, physicalIds = emptyList(),
            facing = "back", sensorOrientationDeg = 90, focalLengthsMm = listOf(6.62f),
            timestampSource = "REALTIME", hasFlash = true, supportsManualSensor = true,
            supportsHlg10 = true, nativeLogAvailable = false,
            supportedOutputSizes = listOf("1280x720", "1920x1080", "3840x2160"),
            aeFpsRanges = listOf("[15,15]", "[24,24]", "[30,30]", "[60,60]"),
            minFrameDuration1080pNs = 16_666_666L, minFrameDuration4kNs = 33_333_333L,
            isoRange = "64-4079", exposureTimeRangeNs = null, minFocusDistanceDiopters = 10f,
            hasOis = true, hasVideoStabilization = true, hasOisStatisticsData = true,
            activeArraySize = "4096x3072", pixelArraySize = "4096x3072", preCorrectionArraySize = null,
            physicalSizeMm = null, maxResolutionArraySize = null, supportsUltraHighRes = false,
            horizontalFovDeg = 0f, verticalFovDeg = 0f,
        ),
        CameraLensCapability(
            cameraId = "3", isLogical = false, physicalIds = emptyList(),
            facing = "back", sensorOrientationDeg = 90, focalLengthsMm = listOf(2.61f),
            timestampSource = "REALTIME", hasFlash = false, supportsManualSensor = true,
            supportsHlg10 = true, nativeLogAvailable = false,
            supportedOutputSizes = listOf("1280x720", "1920x1080", "3840x2160"),
            aeFpsRanges = listOf("[15,15]", "[24,24]", "[30,30]", "[60,60]"),
            minFrameDuration1080pNs = 16_666_666L, minFrameDuration4kNs = 33_333_333L,
            isoRange = "50-800", exposureTimeRangeNs = null, minFocusDistanceDiopters = 0f,
            hasOis = false, hasVideoStabilization = true, hasOisStatisticsData = false,
            activeArraySize = null, pixelArraySize = null, preCorrectionArraySize = null,
            physicalSizeMm = null, maxResolutionArraySize = null, supportsUltraHighRes = false,
            horizontalFovDeg = 0f, verticalFovDeg = 0f,
        ),
        CameraLensCapability(
            cameraId = "4", isLogical = false, physicalIds = emptyList(),
            facing = "back", sensorOrientationDeg = 90, focalLengthsMm = listOf(17.27f),
            timestampSource = "REALTIME", hasFlash = false, supportsManualSensor = true,
            supportsHlg10 = true, nativeLogAvailable = false,
            supportedOutputSizes = listOf("1280x720", "1920x1080", "3840x2160"),
            aeFpsRanges = listOf("[15,15]", "[24,24]", "[30,30]", "[60,60]"),
            minFrameDuration1080pNs = 16_666_666L, minFrameDuration4kNs = 33_333_333L,
            isoRange = "25-4000", exposureTimeRangeNs = null, minFocusDistanceDiopters = 0f,
            hasOis = true, hasVideoStabilization = true, hasOisStatisticsData = true,
            activeArraySize = null, pixelArraySize = null, preCorrectionArraySize = null,
            physicalSizeMm = null, maxResolutionArraySize = null, supportsUltraHighRes = false,
            horizontalFovDeg = 0f, verticalFovDeg = 0f,
        ),
        CameraLensCapability(
            cameraId = "1", isLogical = true, physicalIds = emptyList(),
            facing = "front", sensorOrientationDeg = 270, focalLengthsMm = listOf(2.46f),
            timestampSource = "REALTIME", hasFlash = false, supportsManualSensor = true,
            supportsHlg10 = true, nativeLogAvailable = false,
            supportedOutputSizes = listOf("1280x720", "1920x1080"),
            aeFpsRanges = listOf("[15,15]", "[24,24]", "[30,30]"),
            minFrameDuration1080pNs = 33_333_333L, minFrameDuration4kNs = 0L,
            isoRange = null, exposureTimeRangeNs = null, minFocusDistanceDiopters = 0f,
            hasOis = false, hasVideoStabilization = true, hasOisStatisticsData = false,
            activeArraySize = null, pixelArraySize = null, preCorrectionArraySize = null,
            physicalSizeMm = null, maxResolutionArraySize = null, supportsUltraHighRes = false,
            horizontalFovDeg = 0f, verticalFovDeg = 0f,
        ),
    )
}
