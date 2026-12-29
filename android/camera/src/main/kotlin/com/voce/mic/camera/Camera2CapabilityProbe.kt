// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.camera

import android.content.Context
import android.graphics.ImageFormat
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraManager
import android.hardware.camera2.params.DynamicRangeProfiles
import android.os.Build
import android.util.Range
import android.util.Size
import org.json.JSONArray
import org.json.JSONObject

data class CameraLensCapability(
    val cameraId: String,
    val isLogical: Boolean,
    val physicalIds: List<String>,
    val facing: String,
    val sensorOrientationDeg: Int,
    val focalLengthsMm: List<Float>,
    val timestampSource: String,
    val hasFlash: Boolean,
    val supportsManualSensor: Boolean,
    val supportsHlg10: Boolean,
    val nativeLogAvailable: Boolean,
    val supportedOutputSizes: List<String>,
    val aeFpsRanges: List<String>,
    val minFrameDuration1080pNs: Long,
    val minFrameDuration4kNs: Long,
    val isoRange: String?,
    val exposureTimeRangeNs: String?,
    val minFocusDistanceDiopters: Float,
    val hasOis: Boolean,
    val hasVideoStabilization: Boolean,
    val hasOisStatisticsData: Boolean,
    val activeArraySize: String?,
    val pixelArraySize: String?,
    val preCorrectionArraySize: String?,
    val physicalSizeMm: String?,
    val maxResolutionArraySize: String?,
    val supportsUltraHighRes: Boolean,
    val horizontalFovDeg: Float,
    val verticalFovDeg: Float
)

/**
 * Probe completa delle capacità Camera2 (ID logici e fisici, timestamp source, profili HDR/HLG10,
 * esposizione manuale, ottiche) serializzabile come report di capability del dispositivo.
 */
object Camera2CapabilityProbe {

    fun probeAll(context: Context): List<CameraLensCapability> {
        val manager = context.getSystemService(Context.CAMERA_SERVICE) as CameraManager
        val result = mutableListOf<CameraLensCapability>()

        for (id in manager.cameraIdList) {
            val chars = runCatching { manager.getCameraCharacteristics(id) }.getOrNull() ?: continue
            result.add(extractLens(id, chars, isLogical = true))

            for (physId in chars.physicalCameraIds) {
                val pChars = runCatching { manager.getCameraCharacteristics(physId) }.getOrNull() ?: continue
                if (result.none { it.cameraId == physId }) {
                    result.add(extractLens(physId, pChars, isLogical = false))
                }
            }
        }
        return result
    }

    private fun extractLens(id: String, chars: CameraCharacteristics, isLogical: Boolean): CameraLensCapability {
        val facing = when (chars.get(CameraCharacteristics.LENS_FACING)) {
            CameraCharacteristics.LENS_FACING_FRONT -> "front"
            CameraCharacteristics.LENS_FACING_BACK -> "back"
            CameraCharacteristics.LENS_FACING_EXTERNAL -> "external"
            else -> "unknown"
        }
        val orientation = chars.get(CameraCharacteristics.SENSOR_ORIENTATION) ?: 0
        val focals = chars.get(CameraCharacteristics.LENS_INFO_AVAILABLE_FOCAL_LENGTHS)?.toList().orEmpty()

        val tsSource = when (chars.get(CameraCharacteristics.SENSOR_INFO_TIMESTAMP_SOURCE)) {
            CameraCharacteristics.SENSOR_INFO_TIMESTAMP_SOURCE_REALTIME -> "REALTIME"
            CameraCharacteristics.SENSOR_INFO_TIMESTAMP_SOURCE_UNKNOWN -> "UNKNOWN"
            else -> "UNKNOWN"
        }

        val hasFlash = chars.get(CameraCharacteristics.FLASH_INFO_AVAILABLE) == true
        val caps = chars.get(CameraCharacteristics.REQUEST_AVAILABLE_CAPABILITIES)?.toSet().orEmpty()
        val supportsManual = caps.contains(CameraCharacteristics.REQUEST_AVAILABLE_CAPABILITIES_MANUAL_SENSOR)

        val drProfiles = chars.get(CameraCharacteristics.REQUEST_AVAILABLE_DYNAMIC_RANGE_PROFILES)
        val supportsHlg10 = drProfiles?.supportedProfiles?.contains(DynamicRangeProfiles.HLG10) == true

        val map = chars.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP)
        val sizes = map?.getOutputSizes(ImageFormat.PRIVATE).orEmpty()
        val sizeLabels = sizes.filter { (it.width == 1920 && it.height == 1080) || (it.width == 3840 && it.height == 2160) || (it.width == 1280 && it.height == 720) }
            .map { "${it.width}x${it.height}" }
            .distinct()

        val min1080 = runCatching { map?.getOutputMinFrameDuration(ImageFormat.PRIVATE, Size(1920, 1080)) ?: 0L }.getOrDefault(0L)
        val min4k = runCatching { map?.getOutputMinFrameDuration(ImageFormat.PRIVATE, Size(3840, 2160)) ?: 0L }.getOrDefault(0L)

        val fpsRanges = chars.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES)
            ?.map { "[${it.lower},${it.upper}]" }
            .orEmpty()

        val isoRange: Range<Int>? = chars.get(CameraCharacteristics.SENSOR_INFO_SENSITIVITY_RANGE)
        val expRange: Range<Long>? = chars.get(CameraCharacteristics.SENSOR_INFO_EXPOSURE_TIME_RANGE)
        val minFocus = chars.get(CameraCharacteristics.LENS_INFO_MINIMUM_FOCUS_DISTANCE) ?: 0f

        val oisModes = chars.get(CameraCharacteristics.LENS_INFO_AVAILABLE_OPTICAL_STABILIZATION)
            ?.any { it == CameraCharacteristics.LENS_OPTICAL_STABILIZATION_MODE_ON } ?: false
        val eisModes = chars.get(CameraCharacteristics.CONTROL_AVAILABLE_VIDEO_STABILIZATION_MODES)
            ?.any { it == CameraCharacteristics.CONTROL_VIDEO_STABILIZATION_MODE_ON } ?: false
        val oisStatsModes = chars.get(CameraCharacteristics.STATISTICS_INFO_AVAILABLE_OIS_DATA_MODES)
            ?.any { it == CameraCharacteristics.STATISTICS_OIS_DATA_MODE_ON } ?: false

        val activeRect = chars.get(CameraCharacteristics.SENSOR_INFO_ACTIVE_ARRAY_SIZE)
        val pixelSize = chars.get(CameraCharacteristics.SENSOR_INFO_PIXEL_ARRAY_SIZE)
        val preCorrRect = chars.get(CameraCharacteristics.SENSOR_INFO_PRE_CORRECTION_ACTIVE_ARRAY_SIZE)
        val physSize = chars.get(CameraCharacteristics.SENSOR_INFO_PHYSICAL_SIZE)
        val maxResRect = chars.get(CameraCharacteristics.SENSOR_INFO_ACTIVE_ARRAY_SIZE_MAXIMUM_RESOLUTION)
        val ultraHighRes = caps.contains(CameraCharacteristics.REQUEST_AVAILABLE_CAPABILITIES_ULTRA_HIGH_RESOLUTION_SENSOR)

        val focal0 = focals.firstOrNull() ?: 0f
        val hFov = if (physSize != null && focal0 > 0f) {
            Math.toDegrees(2.0 * kotlin.math.atan((physSize.width / (2.0 * focal0)))).toFloat()
        } else 0f
        val vFov = if (physSize != null && focal0 > 0f) {
            Math.toDegrees(2.0 * kotlin.math.atan((physSize.height / (2.0 * focal0)))).toFloat()
        } else 0f

        return CameraLensCapability(
            cameraId = id,
            isLogical = isLogical,
            physicalIds = chars.physicalCameraIds.toList(),
            facing = facing,
            sensorOrientationDeg = orientation,
            focalLengthsMm = focals,
            timestampSource = tsSource,
            hasFlash = hasFlash,
            supportsManualSensor = supportsManual,
            supportsHlg10 = supportsHlg10,
            // Nessuna API pubblica Android standard espone Xiaomi Log nativo: segnala esplicitamente false.
            nativeLogAvailable = false,
            supportedOutputSizes = sizeLabels,
            aeFpsRanges = fpsRanges,
            minFrameDuration1080pNs = min1080,
            minFrameDuration4kNs = min4k,
            isoRange = isoRange?.let { "${it.lower}-${it.upper}" },
            exposureTimeRangeNs = expRange?.let { "${it.lower}-${it.upper}" },
            minFocusDistanceDiopters = minFocus,
            hasOis = oisModes,
            hasVideoStabilization = eisModes,
            hasOisStatisticsData = oisStatsModes,
            activeArraySize = activeRect?.let { "${it.width()}x${it.height()}" },
            pixelArraySize = pixelSize?.let { "${it.width}x${it.height}" },
            preCorrectionArraySize = preCorrRect?.let { "${it.width()}x${it.height()}" },
            physicalSizeMm = physSize?.let { "${it.width}x${it.height}" },
            maxResolutionArraySize = maxResRect?.let { "${it.width()}x${it.height()}" },
            supportsUltraHighRes = ultraHighRes,
            horizontalFovDeg = hFov,
            verticalFovDeg = vFov
        )
    }

    fun toSanitizedJson(lenses: List<CameraLensCapability>): JSONObject {
        val root = JSONObject()
        root.put("model", Build.MODEL)
        root.put("device", Build.DEVICE)
        root.put("sdkInt", Build.VERSION.SDK_INT)
        root.put("buildIncremental", Build.VERSION.INCREMENTAL)
        root.put("nativeLogStatus", "unavailable_public_api")

        val arr = JSONArray()
        for (l in lenses) {
            arr.put(
                JSONObject().apply {
                    put("cameraId", l.cameraId)
                    put("isLogical", l.isLogical)
                    put("physicalIds", JSONArray(l.physicalIds))
                    put("facing", l.facing)
                    put("sensorOrientationDeg", l.sensorOrientationDeg)
                    put("focalLengthsMm", JSONArray(l.focalLengthsMm))
                    put("timestampSource", l.timestampSource)
                    put("hasFlash", l.hasFlash)
                    put("supportsManualSensor", l.supportsManualSensor)
                    put("supportsHlg10", l.supportsHlg10)
                    put("nativeLogAvailable", l.nativeLogAvailable)
                    put("supportedOutputSizes", JSONArray(l.supportedOutputSizes))
                    put("aeFpsRanges", JSONArray(l.aeFpsRanges))
                    put("minFrameDuration1080pNs", l.minFrameDuration1080pNs)
                    put("minFrameDuration4kNs", l.minFrameDuration4kNs)
                    put("isoRange", l.isoRange ?: JSONObject.NULL)
                    put("exposureTimeRangeNs", l.exposureTimeRangeNs ?: JSONObject.NULL)
                    put("minFocusDistanceDiopters", l.minFocusDistanceDiopters.toDouble())
                    put("hasOis", l.hasOis)
                    put("hasVideoStabilization", l.hasVideoStabilization)
                    put("hasOisStatisticsData", l.hasOisStatisticsData)
                    put("activeArraySize", l.activeArraySize ?: JSONObject.NULL)
                    put("pixelArraySize", l.pixelArraySize ?: JSONObject.NULL)
                    put("preCorrectionArraySize", l.preCorrectionArraySize ?: JSONObject.NULL)
                    put("physicalSizeMm", l.physicalSizeMm ?: JSONObject.NULL)
                    put("maxResolutionArraySize", l.maxResolutionArraySize ?: JSONObject.NULL)
                    put("supportsUltraHighRes", l.supportsUltraHighRes)
                    put("horizontalFovDeg", l.horizontalFovDeg.toDouble())
                    put("verticalFovDeg", l.verticalFovDeg.toDouble())
                }
            )
        }
        root.put("lenses", arr)
        return root
    }
}
