// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.apv

import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaFormat
import android.os.Handler
import android.os.HandlerThread
import android.view.Surface
import com.voce.mic.clock.CommonClockCoordinator
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong

data class ApvAccessUnit(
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
 * Encoder hardware APV con Surface persistente (zero copie CPU per frame).
 * Esclusivamente codec video/apv: nessun ripiego silenzioso su H.264/HEVC/AV1.
 */
class ApvSurfaceEncoder(
    private val clockCoordinator: CommonClockCoordinator,
    private val onAccessUnit: (ApvAccessUnit) -> Unit,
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
    var activePreset: VideoPreset? = null
        private set

    fun getOrCreateInputSurface(): Surface {
        persistentSurface?.let { if (it.isValid) return it }
        val surf = MediaCodec.createPersistentInputSurface()
        persistentSurface = surf
        return surf
    }

    fun start(preset: VideoPreset, preferredBitrateMode: Int = MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_VBR): Result<String> {
        stopEncoderOnly()
        val cap = ApvCodecProbe.selectPreferredHardwareEncoder()
            ?: return Result.failure(IllegalStateException("Nessun encoder APV hardware compatibile con Surface trovato su questo dispositivo."))

        return try {
            val thread = HandlerThread("VoceApvEncoder").also { it.start() }
            val h = Handler(thread.looper)
            handlerThread = thread
            handler = h

            val format = MediaFormat.createVideoFormat(ApvCodecProbe.MIME_APV, preset.width, preset.height).apply {
                setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface)
                setInteger(MediaFormat.KEY_BIT_RATE, preset.targetBitrateBps)
                setInteger(MediaFormat.KEY_FRAME_RATE, preset.fpsNum / preset.fpsDen)
                setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 0) // APV è intra-frame
                val bitrateMode = when {
                    preferredBitrateMode == MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CQ && cap.supportsCq ->
                        MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CQ
                    cap.supportsVbr -> MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_VBR
                    else -> MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_VBR
                }
                setInteger(MediaFormat.KEY_BITRATE_MODE, bitrateMode)

                when (preset.colorSource) {
                    VideoColorSource.HLG10_BT2020 -> {
                        setInteger(MediaFormat.KEY_COLOR_STANDARD, MediaFormat.COLOR_STANDARD_BT2020)
                        setInteger(MediaFormat.KEY_COLOR_TRANSFER, MediaFormat.COLOR_TRANSFER_HLG)
                        setInteger(MediaFormat.KEY_COLOR_RANGE, MediaFormat.COLOR_RANGE_LIMITED)
                    }
                    VideoColorSource.SDR_REC709, VideoColorSource.NATIVE_LOG -> {
                        setInteger(MediaFormat.KEY_COLOR_STANDARD, MediaFormat.COLOR_STANDARD_BT709)
                        setInteger(MediaFormat.KEY_COLOR_TRANSFER, MediaFormat.COLOR_TRANSFER_SDR_VIDEO)
                        setInteger(MediaFormat.KEY_COLOR_RANGE, MediaFormat.COLOR_RANGE_LIMITED)
                    }
                }
            }

            val mc = MediaCodec.createByCodecName(cap.codecName)
            val surface = getOrCreateInputSurface()
            mc.setCallback(object : MediaCodec.Callback() {
                override fun onInputBufferAvailable(codec: MediaCodec, index: Int) = Unit

                override fun onOutputBufferAvailable(codec: MediaCodec, index: Int, info: MediaCodec.BufferInfo) {
                    if (!running.get()) {
                        runCatching { codec.releaseOutputBuffer(index, false) }
                        return
                    }
                    try {
                        val buf = codec.getOutputBuffer(index)
                        if (buf != null && info.size > 0) {
                            val isConfig = (info.flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG) != 0
                            if (!isConfig) {
                                buf.position(info.offset)
                                buf.limit(info.offset + info.size)
                                val out = ByteArray(info.size)
                                buf.get(out)
                                val capture = clockCoordinator.lookupVideoCaptureByPtsUs(info.presentationTimeUs)
                                val captureNs = capture?.captureMidNs ?: (info.presentationTimeUs * 1_000L)
                                val fid = frameCounter.incrementAndGet()
                                onAccessUnit(
                                    ApvAccessUnit(
                                        frameId = fid,
                                        bytes = out,
                                        ptsUs = info.presentationTimeUs,
                                        captureNs = captureNs,
                                        isKeyFrame = true,
                                        isHdrHlg10 = preset.colorSource == VideoColorSource.HLG10_BT2020,
                                        width = preset.width,
                                        height = preset.height
                                    )
                                )
                            }
                        }
                    } catch (t: Throwable) {
                        onError("Errore lettura output APV: ${t.message}")
                    } finally {
                        runCatching { codec.releaseOutputBuffer(index, false) }
                    }
                }

                override fun onError(codec: MediaCodec, e: MediaCodec.CodecException) {
                    onError("Errore encoder APV (${cap.codecName}): ${e.diagnosticInfo}")
                }

                override fun onOutputFormatChanged(codec: MediaCodec, format: MediaFormat) = Unit
            }, h)

            mc.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
            mc.setInputSurface(surface)
            mc.start()

            codec = mc
            activeCodecName = cap.codecName
            activePreset = preset
            running.set(true)
            Result.success(cap.codecName)
        } catch (t: Throwable) {
            stopEncoderOnly()
            Result.failure(IllegalStateException("Configurazione encoder APV fallita: ${t.message}", t))
        }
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
