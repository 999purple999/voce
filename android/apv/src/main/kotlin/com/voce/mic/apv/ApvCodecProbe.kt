// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.apv

import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.os.Build

data class ApvEncoderCapability(
    val codecName: String,
    val isHardwareAccelerated: Boolean,
    val isVendor: Boolean,
    val supportedProfiles: List<String>,
    val supportedColorFormats: List<Int>,
    val supportsVbr: Boolean,
    val supportsCq: Boolean,
    val supportsSurfaceInput: Boolean,
    val presetSupport: Map<String, Boolean>,
    val performancePoints: List<String>
)

object ApvCodecProbe {
    const val MIME_APV = "video/apv"

    fun probeEncoders(): List<ApvEncoderCapability> {
        val list = MediaCodecList(MediaCodecList.REGULAR_CODECS)
        val out = mutableListOf<ApvEncoderCapability>()

        for (info in list.codecInfos) {
            if (!info.isEncoder) continue
            if (info.supportedTypes.none { it.equals(MIME_APV, ignoreCase = true) }) continue

            val caps = info.getCapabilitiesForType(MIME_APV)
            val videoCaps = caps.videoCapabilities
            val encoderCaps = caps.encoderCapabilities

            val profiles = caps.profileLevels.map { pl ->
                "profile=${pl.profile}/level=${pl.level}"
            }.distinct()

            val presetSupport = BuiltInApvPresets.ALL.associate { preset ->
                val ok = videoCaps?.areSizeAndRateSupported(preset.width, preset.height, preset.nominalFps) ?: false
                preset.id to ok
            }

            val perfPoints = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                videoCaps?.supportedPerformancePoints?.map { it.toString() }.orEmpty()
            } else {
                emptyList()
            }

            out.add(
                ApvEncoderCapability(
                    codecName = info.name,
                    isHardwareAccelerated = info.isHardwareAccelerated,
                    isVendor = info.isVendor,
                    supportedProfiles = profiles,
                    supportedColorFormats = caps.colorFormats.toList(),
                    supportsVbr = encoderCaps?.isBitrateModeSupported(MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_VBR) ?: false,
                    supportsCq = encoderCaps?.isBitrateModeSupported(MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CQ) ?: false,
                    supportsSurfaceInput = caps.colorFormats.contains(MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface),
                    presetSupport = presetSupport,
                    performancePoints = perfPoints
                )
            )
        }
        return out
    }

    fun selectPreferredHardwareEncoder(): ApvEncoderCapability? {
        val encoders = probeEncoders()
        return encoders.firstOrNull { it.isHardwareAccelerated && it.supportsSurfaceInput }
            ?: encoders.firstOrNull { it.supportsSurfaceInput }
    }
}
