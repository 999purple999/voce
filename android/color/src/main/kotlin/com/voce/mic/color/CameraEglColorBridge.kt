// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.color

import android.graphics.SurfaceTexture
import android.opengl.GLES30
import android.os.Handler
import android.os.HandlerThread
import android.util.Log
import android.view.Surface
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong

/**
 * Ponte reale Camera2 (SurfaceTexture OES) -> EGL ES 3.0 highp float (HLG10->Rec.709 + LUT 3D 33^3 + Bayer 2x2 dither)
 * -> Surface dell'encoder hardware HEVC Main (8-bit BT.709 SDR).
 * Tutti gli oggetti EGL/GL vengono creati, usati e distrutti esclusivamente sul thread `VoceEglColor`.
 */
class CameraEglColorBridge : AutoCloseable {
    private val tag = "VoceEglColor"
    private var glThread: HandlerThread? = null
    private var glHandler: Handler? = null
    private var renderer: EglLutRenderer? = null
    private var oesTexId = 0
    private var surfaceTexture: SurfaceTexture? = null
    private var inputSurface: Surface? = null
    private val texMatrix = FloatArray(16)
    private val running = AtomicBoolean(false)
    private val framesRendered = AtomicLong(0L)

    @Volatile
    private var pendingLutId: String? = null

    @Volatile
    private var activeLutId: String = "neutra"

    fun framesRenderedCount(): Long = framesRendered.get()

    fun start(
        encoderSurface: Surface,
        width: Int,
        height: Int,
        inputIsHlg: Boolean,
        initialConfig: ColorGradeConfig,
    ): Result<Surface> {
        close()
        val thread = HandlerThread("VoceEglColor").also { it.start() }
        val handler = Handler(thread.looper)
        glThread = thread
        glHandler = handler

        val latch = CountDownLatch(1)
        var outSurface: Surface? = null
        var initError: Throwable? = null

        handler.post {
            try {
                val r = EglLutRenderer(encoderSurface, width, height)
                if (!r.initialize()) {
                    throw IllegalStateException("Inizializzazione EGL ES 3.0 fallita (${width}x${height}).")
                }
                r.inputIsHlg = inputIsHlg
                r.applyDither = true
                r.config = initialConfig
                activeLutId = initialConfig.lutId.lowercase()
                if (activeLutId != "neutra") {
                    r.uploadLut(CubeLut3D.createBuiltInLook(activeLutId, size = 33))
                }
                val tex = r.createExternalOesTexture()
                val st = SurfaceTexture(tex).apply {
                    setDefaultBufferSize(width, height)
                }
                val surf = Surface(st)
                renderer = r
                oesTexId = tex
                surfaceTexture = st
                inputSurface = surf
                running.set(true)

                st.setOnFrameAvailableListener({
                    if (!running.get()) return@setOnFrameAvailableListener
                    try {
                        val nextLut = pendingLutId
                        if (nextLut != null && nextLut != activeLutId) {
                            pendingLutId = null
                            activeLutId = nextLut
                            r.uploadLut(CubeLut3D.createBuiltInLook(nextLut, size = 33))
                            Log.i(tag, "LUT_UPLOADED id=$nextLut size=33")
                        }
                        st.updateTexImage()
                        st.getTransformMatrix(texMatrix)
                        val ptsNs = st.timestamp
                        r.renderFrame(tex, texMatrix, ptsNs)
                        framesRendered.incrementAndGet()
                    } catch (t: Throwable) {
                        Log.w(tag, "Errore render frame EGL: ${t.message}")
                    }
                }, handler)

                outSurface = surf
                Log.i(tag, "BRIDGE_READY ${width}x${height} inputIsHlg=$inputIsHlg lut=$activeLutId dither=true")
            } catch (t: Throwable) {
                initError = t
                Log.e(tag, "BRIDGE_INIT_FAIL: ${t.message}", t)
            } finally {
                latch.countDown()
            }
        }

        val ok = latch.await(3, TimeUnit.SECONDS)
        if (!ok || initError != null || outSurface == null) {
            close()
            return Result.failure(initError ?: IllegalStateException("Timeout inizializzazione CameraEglColorBridge."))
        }
        return Result.success(outSurface!!)
    }

    fun setInputIsHlg(isHlg: Boolean) {
        val h = glHandler ?: return
        h.post {
            renderer?.inputIsHlg = isHlg
            Log.i(tag, "INPUT_HLG_UPDATED inputIsHlg=$isHlg")
        }
    }

    fun updateGrade(newConfig: ColorGradeConfig) {
        renderer?.config = newConfig
        val reqLut = newConfig.lutId.lowercase()
        if (reqLut != activeLutId) {
            pendingLutId = reqLut
        }
    }

    override fun close() {
        running.set(false)
        val handler = glHandler
        val thread = glThread
        glHandler = null
        glThread = null
        if (handler != null && thread != null && thread.isAlive) {
            val latch = CountDownLatch(1)
            handler.post {
                runCatching { surfaceTexture?.setOnFrameAvailableListener(null) }
                runCatching { inputSurface?.release() }
                inputSurface = null
                runCatching { surfaceTexture?.release() }
                surfaceTexture = null
                if (oesTexId != 0) {
                    runCatching { GLES30.glDeleteTextures(1, intArrayOf(oesTexId), 0) }
                    oesTexId = 0
                }
                runCatching { renderer?.close() }
                renderer = null
                latch.countDown()
            }
            latch.await(1, TimeUnit.SECONDS)
            runCatching { thread.quitSafely() }
        }
        framesRendered.set(0L)
    }
}
