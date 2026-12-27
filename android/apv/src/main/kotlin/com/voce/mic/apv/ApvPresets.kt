// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.apv

enum class VideoColorSource(val labelIt: String) {
    /** HLG10 BT.2020 (10 bit). */
    HLG10_BT2020("HLG10 BT.2020"),
    /** Log nativo (solo se esposto pubblicamente dalla lente). */
    NATIVE_LOG("Log nativo"),
    /** SDR Rec.709 (scelta esplicita, mai chiamato Log). */
    SDR_REC709("SDR Rec.709")
}

data class VideoPreset(
    val id: String,
    val nameIt: String,
    val width: Int,
    val height: Int,
    val fpsNum: Int,
    val fpsDen: Int,
    val usageIt: String,
    val defaultLookId: String,
    val targetBitrateBps: Int,
    val requiresBandwidthCheck: Boolean = false,
    val isBuiltIn: Boolean = true,
    val colorSource: VideoColorSource = VideoColorSource.HLG10_BT2020,
    val lockAeOnStart: Boolean = false,
    val lockAwbOnStart: Boolean = false
) {
    val displayResolution: String
        get() = "${width}×${height}"

    val displayShort: String
        get() {
            val res = if (width >= 3840) "2160p" else "${height}p"
            val fps = if (fpsDen == 1) "$fpsNum" else String.format("%.2f", fpsNum.toDouble() / fpsDen)
            return "$res$fps"
        }

    val nominalFps: Double
        get() = fpsNum.toDouble() / fpsDen.toDouble()
}

/**
 * I quattro preset obbligatori della Sezione C.
 * Studio 60 va provato per primo. UHD 60 richiede verifica banda obbligatoria.
 */
object BuiltInApvPresets {
    val STUDIO_60 = VideoPreset(
        id = "studio_60",
        nameIt = "Studio 60",
        width = 1920,
        height = 1080,
        fpsNum = 60,
        fpsDen = 1,
        usageIt = "Diretta, movimenti",
        defaultLookId = "neutra",
        targetBitrateBps = 120_000_000,
        requiresBandwidthCheck = false
    )

    val RITRATTO_30 = VideoPreset(
        id = "ritratto_30",
        nameIt = "Ritratto 30",
        width = 1920,
        height = 1080,
        fpsNum = 30,
        fpsDen = 1,
        usageIt = "Luce scarsa",
        defaultLookId = "pelle",
        targetBitrateBps = 80_000_000,
        requiresBandwidthCheck = false
    )

    val UHD_30 = VideoPreset(
        id = "uhd_30",
        nameIt = "UHD 30",
        width = 3840,
        height = 2160,
        fpsNum = 30,
        fpsDen = 1,
        usageIt = "Inquadratura fissa, dettaglio",
        defaultLookId = "neutra",
        targetBitrateBps = 220_000_000,
        requiresBandwidthCheck = false,
        lockAeOnStart = true,
        lockAwbOnStart = true
    )

    val UHD_60 = VideoPreset(
        id = "uhd_60",
        nameIt = "UHD 60",
        width = 3840,
        height = 2160,
        fpsNum = 60,
        fpsDen = 1,
        usageIt = "Massima qualità in movimento",
        defaultLookId = "neutra",
        targetBitrateBps = 400_000_000,
        requiresBandwidthCheck = true
    )

    val ALL: List<VideoPreset> = listOf(STUDIO_60, RITRATTO_30, UHD_30, UHD_60)

    fun byId(id: String): VideoPreset = ALL.firstOrNull { it.id == id } ?: STUDIO_60
}
