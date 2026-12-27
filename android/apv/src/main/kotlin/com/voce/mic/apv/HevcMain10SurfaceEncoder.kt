// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.apv

import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaFormat
import android.os.Bundle
import android.os.Handler
import android.os.HandlerThread
import android.view.Surface
import com.voce.mic.clock.CommonClockCoordinator
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong

enum class VideoCodecProfile(val labelIt: String, val mime: String, val rtpPayloadType: Int) {
    HEVC_MAIN_10("HEVC Main 10", MediaFormat.MIMETYPE_VIDEO_HEVC, 98),
    APV_422_10("APV 4:2:2 10-bit", ApvCodecProbe.MIME_APV, 97)
}

data class EncodedVideoAccessUnit(
    val codec: VideoCodecProfile,
    val frameId: Long,
    val bytes: ByteArray,
    val ptsUs: Long,
    val captureNs: Long,
    val isKeyFrame: Boolean,
    val isHdrHlg10: Boolean,
    val width: Int,
    val height: Int
)

/**
 * Preset dual-profile compressi di default (RC7 — 04-VIDEO-NATIVO-E-COLORE.md).
 * Camera 1080p60: 16 Mbps (fascia 12–20), 4K30: 24 Mbps (18–30), 4K60: 35 Mbps (25–45).
 */
object DualProfilePresets {
    val STUDIO_HEVC_1080P60 = VideoPreset(
        id = "studio_hevc_1080p60",
        nameIt = "Studio HEVC 60",
        width = 1920,
        height = 1080,
        fpsNum = 60,
        fpsDen = 1,
        usageIt = "Full FOV, OIS attiva, HEVC Main 10 16 Mbps, OPUS 500 kbps",
        defaultLookId = "neutra",
        targetBitrateBps = 16_000_000,
        requiresBandwidthCheck = false
    )

    val UHD_HEVC_4K30 = VideoPreset(
        id = "uhd_hevc_4k30",
        nameIt = "UHD HEVC 30",
        width = 3840,
        height = 2160,
        fpsNum = 30,
        fpsDen = 1,
        usageIt = "4K30, OIS attiva, HEVC Main 10 24 Mbps",
        defaultLookId = "neutra",
        targetBitrateBps = 24_000_000,
        requiresBandwidthCheck = false
    )

    val UHD_HEVC_4K60 = VideoPreset(
        id = "uhd_hevc_4k60",
        nameIt = "UHD HEVC 60",
        width = 3840,
        height = 2160,
        fpsNum = 60,
        fpsDen = 1,
        usageIt = "4K60, OIS attiva, HEVC Main 10 35 Mbps, verifica banda",
        defaultLookId = "neutra",
        targetBitrateBps = 35_000_000,
        requiresBandwidthCheck = true
    )

    val ALL_HEVC: List<VideoPreset> = listOf(STUDIO_HEVC_1080P60, UHD_HEVC_4K30, UHD_HEVC_4K60)
    val ALL_DUAL: List<VideoPreset> = ALL_HEVC + BuiltInApvPresets.ALL
}

/**
 * Preset per condivisione schermo intero (MediaProjection -> HEVC SDR Rec.709, nessuna LUT Log).
 */
object ScreenPresets {
    val SCREEN_1080P60 = VideoPreset(
        id = "screen_1080p60",
        nameIt = "Schermo 1080p60",
        width = 1920,
        height = 1080,
        fpsNum = 60,
        fpsDen = 1,
        usageIt = "Schermo intero 1080p60, HEVC SDR Rec.709 10 Mbps",
        defaultLookId = "neutra",
        targetBitrateBps = 10_000_000,
        requiresBandwidthCheck = false,
        colorSource = VideoColorSource.SDR_REC709
    )

    val SCREEN_720P60 = VideoPreset(
        id = "screen_720p60",
        nameIt = "Schermo 720p60",
        width = 1280,
        height = 720,
        fpsNum = 60,
        fpsDen = 1,
        usageIt = "Schermo fluido bassa banda 720p60, HEVC SDR Rec.709 6 Mbps",
        defaultLookId = "neutra",
        targetBitrateBps = 6_000_000,
        requiresBandwidthCheck = false,
        colorSource = VideoColorSource.SDR_REC709
    )

    val SCREEN_1080P30 = VideoPreset(
        id = "screen_1080p30",
        nameIt = "Schermo 1080p30",
        width = 1920,
        height = 1080,
        fpsNum = 30,
        fpsDen = 1,
        usageIt = "Schermo nitido 1080p30, HEVC SDR Rec.709 8 Mbps",
        defaultLookId = "neutra",
        targetBitrateBps = 8_000_000,
        requiresBandwidthCheck = false,
        colorSource = VideoColorSource.SDR_REC709
    )

    val SCREEN_NATIVE = VideoPreset(
        id = "screen_native",
        nameIt = "Schermo Nativo",
        width = 1920,
        height = 1080,
        fpsNum = 60,
        fpsDen = 1,
        usageIt = "Proporzioni display native (tetto 1080p), HEVC SDR Rec.709 14 Mbps",
        defaultLookId = "neutra",
        targetBitrateBps = 14_000_000,
        requiresBandwidthCheck = false,
        colorSource = VideoColorSource.SDR_REC709
    )

    val ALL: List<VideoPreset> = listOf(SCREEN_1080P60, SCREEN_720P60, SCREEN_1080P30, SCREEN_NATIVE)

    fun byId(id: String): VideoPreset =
        ALL.firstOrNull { it.id.equals(id, ignoreCase = true) } ?: SCREEN_1080P60

    /**
     * Scala le dimensioni del display preservando esattamente il rapporto d'aspetto
     * (senza stretching) e allineando larghezza e altezza a multipli di 16 per l'encoder hardware.
     */
    fun computeAlignedScreenSize(
        displayWidth: Int,
        displayHeight: Int,
        maxLongEdge: Int = 1920,
        maxShortEdge: Int = 1080
    ): Pair<Int, Int> {
        val w = displayWidth.coerceAtLeast(320).toDouble()
        val h = displayHeight.coerceAtLeast(240).toDouble()
        val isPortrait = h > w
        val longEdge = if (isPortrait) h else w
        val shortEdge = if (isPortrait) w else h
        val scale = minOf(1.0, maxLongEdge / longEdge, maxShortEdge / shortEdge)
        val rawW = (w * scale)
        val rawH = (h * scale)
        val alignedW = (((rawW.toInt() + 8) / 16) * 16).coerceAtLeast(320)
        val alignedH = (((rawH.toInt() + 8) / 16) * 16).coerceAtLeast(240)
        return alignedW to alignedH
    }
}

/**
 * Encoder hardware HEVC Main 10 (video/hevc, 10 bit, Surface persistente).
 * Nessun ripiego silenzioso su 8-bit o software.
 */
class HevcMain10SurfaceEncoder(
    private val clockCoordinator: CommonClockCoordinator,
    private val onAccessUnit: (EncodedVideoAccessUnit) -> Unit,
    private val onError: (String) -> Unit
) {
    private var codec: MediaCodec? = null
    private var persistentSurface: Surface? = null
    private var handlerThread: HandlerThread? = null
    private var handler: Handler? = null
    private val frameCounter = AtomicLong(0L)
    private val running = AtomicBoolean(false)

    @Volatile
    var activeCodecName: String = ""
        private set

    @Volatile
    var activeIsHardwareAccelerated: Boolean = false
        private set

    @Volatile
    var activeProfileLabel: String = "—"
        private set

    @Volatile
    var negotiatedFormatSummary: String = "—"
        private set

    @Volatile
    var fallbackReason: String? = null
        private set

    fun findHardwareHevcMain10Encoder(): MediaCodecInfo? {
        val list = MediaCodecList(MediaCodecList.REGULAR_CODECS)
        return list.codecInfos.filter { info ->
            if (!info.isEncoder || !info.isHardwareAccelerated || info.isSoftwareOnly) return@filter false
            if (info.supportedTypes.none { it.equals(MediaFormat.MIMETYPE_VIDEO_HEVC, ignoreCase = true) }) return@filter false
            val caps = info.getCapabilitiesForType(MediaFormat.MIMETYPE_VIDEO_HEVC)
            val hasSurface = caps.colorFormats.contains(MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface)
            val hasMain10 = caps.profileLevels.any {
                it.profile == MediaCodecInfo.CodecProfileLevel.HEVCProfileMain10 ||
                    it.profile == MediaCodecInfo.CodecProfileLevel.HEVCProfileMain10HDR10
            }
            hasSurface && hasMain10
        }.sortedByDescending { it.name.contains("c2.qti.hevc", ignoreCase = true) }.firstOrNull()
    }

    fun findHardwareHevcSdrEncoder(): MediaCodecInfo? {
        val list = MediaCodecList(MediaCodecList.REGULAR_CODECS)
        return list.codecInfos.filter { info ->
            if (!info.isEncoder || !info.isHardwareAccelerated || info.isSoftwareOnly) return@filter false
            if (info.supportedTypes.none { it.equals(MediaFormat.MIMETYPE_VIDEO_HEVC, ignoreCase = true) }) return@filter false
            val caps = info.getCapabilitiesForType(MediaFormat.MIMETYPE_VIDEO_HEVC)
            val hasSurface = caps.colorFormats.contains(MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface)
            val hasMain = caps.profileLevels.any {
                it.profile == MediaCodecInfo.CodecProfileLevel.HEVCProfileMain
            }
            hasSurface && hasMain
        }.sortedByDescending { it.name.contains("c2.qti.hevc", ignoreCase = true) }.firstOrNull()
            ?: findHardwareHevcMain10Encoder()
    }

    companion object {
        /**
         * Converte un timestamp in dominio CLOCK_MONOTONIC (es. MediaProjection) al dominio
         * comune CLOCK_BOOTTIME (SystemClock.elapsedRealtimeNanos) condiviso con Audio e Camera2.
         */
        fun normalizeMonotonicToBootTimeNs(
            ptsUs: Long,
            bootNowNs: Long,
            monoNowNs: Long,
            maxDeviationNs: Long = 500_000_000L,
        ): Long {
            val bootMinusMono = bootNowNs - monoNowNs
            val candidate = ptsUs * 1_000L + bootMinusMono
            return if (kotlin.math.abs(candidate - bootNowNs) <= maxDeviationNs) candidate else bootNowNs
        }
    }

    fun getOrCreateInputSurface(): Surface {
        persistentSurface?.let { if (it.isValid) return it }
        val surf = MediaCodec.createPersistentInputSurface()
        persistentSurface = surf
        return surf
    }

    fun start(
        preset: VideoPreset,
        preferSdr8Bit: Boolean = false,
        overrideWidth: Int = preset.width,
        overrideHeight: Int = preset.height,
        isScreenMode: Boolean = false
    ): Result<String> {
        stopEncoderOnly()
        val info = if (preferSdr8Bit) findHardwareHevcSdrEncoder() else findHardwareHevcMain10Encoder()
        if (info == null) {
            val label = if (preferSdr8Bit) "HEVC SDR" else "HEVC Main 10"
            return Result.failure(IllegalStateException("Nessun encoder hardware $label con Surface trovato."))
        }

        return try {
            val thread = HandlerThread("VoceHevcMain10").also { it.start() }
            val h = Handler(thread.looper)
            handlerThread = thread
            handler = h

            val isHlg = !preferSdr8Bit && preset.colorSource == VideoColorSource.HLG10_BT2020
            val outW = overrideWidth.coerceAtLeast(320)
            val outH = overrideHeight.coerceAtLeast(240)
            val format = MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_HEVC, outW, outH).apply {
                setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface)
                setInteger(
                    MediaFormat.KEY_PROFILE,
                    when {
                        preferSdr8Bit -> MediaCodecInfo.CodecProfileLevel.HEVCProfileMain
                        isHlg -> MediaCodecInfo.CodecProfileLevel.HEVCProfileMain10HDR10
                        else -> MediaCodecInfo.CodecProfileLevel.HEVCProfileMain10
                    }
                )
                setInteger(MediaFormat.KEY_BIT_RATE, preset.targetBitrateBps)
                setInteger(MediaFormat.KEY_BITRATE_MODE, MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_VBR)
                setInteger(MediaFormat.KEY_FRAME_RATE, preset.fpsNum / preset.fpsDen)
                setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 2)
                setInteger(MediaFormat.KEY_PRIORITY, 0) // realtime
                setInteger(MediaFormat.KEY_OPERATING_RATE, preset.fpsNum / preset.fpsDen)
                runCatching { setInteger(MediaFormat.KEY_MAX_B_FRAMES, 0) }
                runCatching { setInteger(MediaFormat.KEY_LATENCY, 1) }
                if (isScreenMode) {
                    // Mantiene vivo lo stream su schermate statiche (10 fps repeat a costo quasi zero)
                    runCatching { setLong(MediaFormat.KEY_REPEAT_PREVIOUS_FRAME_AFTER, 100_000L) }
                }
                setInteger(MediaFormat.KEY_COLOR_STANDARD, if (isHlg) MediaFormat.COLOR_STANDARD_BT2020 else MediaFormat.COLOR_STANDARD_BT709)
                setInteger(MediaFormat.KEY_COLOR_TRANSFER, if (isHlg) MediaFormat.COLOR_TRANSFER_HLG else MediaFormat.COLOR_TRANSFER_SDR_VIDEO)
                setInteger(MediaFormat.KEY_COLOR_RANGE, MediaFormat.COLOR_RANGE_LIMITED)
            }

            val mc = MediaCodec.createByCodecName(info.name)
            val surface = getOrCreateInputSurface()
            var cachedCsd0: ByteArray? = null
            mc.setCallback(object : MediaCodec.Callback() {
                override fun onInputBufferAvailable(codec: MediaCodec, index: Int) = Unit

                override fun onOutputBufferAvailable(codec: MediaCodec, index: Int, bufInfo: MediaCodec.BufferInfo) {
                    if (!running.get()) {
                        runCatching { codec.releaseOutputBuffer(index, false) }
                        return
                    }
                    try {
                        val buf = codec.getOutputBuffer(index)
                        if (buf != null && bufInfo.size > 0) {
                            buf.position(bufInfo.offset)
                            buf.limit(bufInfo.offset + bufInfo.size)
                            val raw = ByteArray(bufInfo.size)
                            buf.get(raw)
                            val isConfig = (bufInfo.flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG) != 0
                            if (isConfig) {
                                cachedCsd0 = raw
                                return
                            }
                            val isKey = (bufInfo.flags and MediaCodec.BUFFER_FLAG_KEY_FRAME) != 0
                            val csd = cachedCsd0
                            val out = if (isKey && csd != null) csd + raw else raw
                            val capture = if (isScreenMode) null else clockCoordinator.lookupVideoCaptureByPtsUs(bufInfo.presentationTimeUs)
                            val captureNs = when {
                                capture != null -> capture.captureMidNs
                                isScreenMode -> normalizeMonotonicToBootTimeNs(
                                    bufInfo.presentationTimeUs,
                                    android.os.SystemClock.elapsedRealtimeNanos(),
                                    System.nanoTime(),
                                )
                                else -> (bufInfo.presentationTimeUs * 1_000L)
                            }
                            onAccessUnit(
                                EncodedVideoAccessUnit(
                                    codec = VideoCodecProfile.HEVC_MAIN_10,
                                    frameId = frameCounter.incrementAndGet(),
                                    bytes = out,
                                    ptsUs = bufInfo.presentationTimeUs,
                                    captureNs = captureNs,
                                    isKeyFrame = isKey,
                                    isHdrHlg10 = isHlg,
                                    width = outW,
                                    height = outH
                                )
                            )
                        }
                    } catch (t: Throwable) {
                        onError("Errore output HEVC Main 10: ${t.message}")
                    } finally {
                        runCatching { codec.releaseOutputBuffer(index, false) }
                    }
                }

                override fun onError(codec: MediaCodec, e: MediaCodec.CodecException) {
                    onError("Errore encoder HEVC (${info.name}): ${e.diagnosticInfo}")
                }

                override fun onOutputFormatChanged(codec: MediaCodec, format: MediaFormat) {
                    val csdBuf = format.getByteBuffer("csd-0")
                    if (csdBuf != null && csdBuf.remaining() > 0) {
                        val copy = ByteArray(csdBuf.remaining())
                        val pos = csdBuf.position()
                        csdBuf.get(copy)
                        csdBuf.position(pos)
                        cachedCsd0 = copy
                    }
                    val fw = if (format.containsKey(MediaFormat.KEY_WIDTH)) format.getInteger(MediaFormat.KEY_WIDTH) else outW
                    val fh = if (format.containsKey(MediaFormat.KEY_HEIGHT)) format.getInteger(MediaFormat.KEY_HEIGHT) else outH
                    val fRate = if (format.containsKey(MediaFormat.KEY_FRAME_RATE)) format.getInteger(MediaFormat.KEY_FRAME_RATE) else (preset.fpsNum / preset.fpsDen)
                    negotiatedFormatSummary = "${fw}x${fh}@${fRate}fps $activeProfileLabel"
                    android.util.Log.i("VoceHevcEncoder", "FORMAT_CHANGED name=${info.name} hw=${info.isHardwareAccelerated} negotiated=$negotiatedFormatSummary")
                }
            }, h)

            mc.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
            mc.setInputSurface(surface)
            mc.start()
            codec = mc
            activeCodecName = info.name
            activeIsHardwareAccelerated = info.isHardwareAccelerated
            activeProfileLabel = when {
                preferSdr8Bit -> "HEVC Main (8-bit)"
                isHlg -> "HEVC Main10 HDR10 (10-bit)"
                else -> "HEVC Main10 (10-bit)"
            }
            fallbackReason = if (!info.isHardwareAccelerated) "Encoder hardware non disponibile: fallback software" else null
            negotiatedFormatSummary = "${outW}x${outH}@${preset.fpsNum / preset.fpsDen}fps ${preset.targetBitrateBps / 1_000_000}Mbps ${if (isHlg) "BT2020/HLG" else "BT709/SDR"}"
            android.util.Log.i(
                "VoceHevcEncoder",
                "ACTIVE name=${info.name} hw=${info.isHardwareAccelerated} profile=$activeProfileLabel format=$negotiatedFormatSummary",
            )
            running.set(true)
            Result.success(info.name)
        } catch (t: Throwable) {
            stopEncoderOnly()
            Result.failure(IllegalStateException("Configurazione encoder HEVC Main 10 fallita: ${t.message}", t))
        }
    }

    fun requestKeyFrame() {
        val mc = codec ?: return
        if (!running.get()) return
        val params = Bundle().apply {
            putInt(MediaCodec.PARAMETER_KEY_REQUEST_SYNC_FRAME, 0)
        }
        runCatching { mc.setParameters(params) }
    }

    fun updateBitrate(targetBps: Int) {
        val mc = codec ?: return
        if (!running.get()) return
        val clamped = targetBps.coerceAtLeast(2_000_000)
        val params = Bundle().apply {
            putInt(MediaCodec.PARAMETER_KEY_VIDEO_BITRATE, clamped)
        }
        runCatching { mc.setParameters(params) }
    }

    fun stopEncoderOnly() {
        running.set(false)
        codec?.let { mc ->
            runCatching { mc.stop() }
            runCatching { mc.release() }
        }
        codec = null
        handlerThread?.quitSafely()
        handlerThread = null
        handler = null
    }

    fun releaseAll() {
        stopEncoderOnly()
        persistentSurface?.let { runCatching { it.release() } }
        persistentSurface = null
        frameCounter.set(0L)
    }
}
