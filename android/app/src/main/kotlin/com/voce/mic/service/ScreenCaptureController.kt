// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.service

import android.content.Context
import android.content.Intent
import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.projection.MediaProjection
import android.media.projection.MediaProjectionManager
import android.os.Handler
import android.os.HandlerThread
import android.util.Log
import android.view.Surface

/**
 * Controller per condivisione schermo intero Android via MediaProjection -> VirtualDisplay -> Surface encoder.
 * Rispetta l'ordine obbligatorio Android 14+/17:
 *  1. Il servizio foreground è GIÀ avviato con FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION.
 *  2. MediaProjection.registerCallback() viene chiamato PRIMA di createVirtualDisplay().
 *  3. Rilascio ordinato di VirtualDisplay, callback e MediaProjection su stop o revoca.
 */
class ScreenCaptureController(
    context: Context,
    private val onResized: (width: Int, height: Int) -> Unit,
    private val onStopped: (reasonIt: String) -> Unit,
    private val onVisibilityChanged: (visible: Boolean) -> Unit = {},
) {
    private val appContext = context.applicationContext
    private val projectionManager =
        appContext.getSystemService(Context.MEDIA_PROJECTION_SERVICE) as MediaProjectionManager

    private var mediaProjection: MediaProjection? = null
    private var virtualDisplay: VirtualDisplay? = null
    private var callbackThread: HandlerThread? = null
    private var callbackHandler: Handler? = null
    private var callback: MediaProjection.Callback? = null

    @Volatile
    var isActive: Boolean = false
        private set

    fun start(
        resultCode: Int,
        data: Intent,
        encoderSurface: Surface,
        width: Int,
        height: Int,
        densityDpi: Int,
    ): Result<Unit> {
        stop()
        return try {
            val mp = projectionManager.getMediaProjection(resultCode, data)
                ?: return Result.failure(IllegalStateException("MediaProjection non disponibile (consenso scaduto o revocato)."))

            val thread = HandlerThread("VoceMediaProjectionCb").also { it.start() }
            val handler = Handler(thread.looper)
            callbackThread = thread
            callbackHandler = handler

            val cb = object : MediaProjection.Callback() {
                override fun onStop() {
                    if (!isActive) return
                    Log.i(TAG, "MediaProjection.Callback.onStop() ricevuto")
                    releaseInternal(stopProjection = false)
                    onStopped("Condivisione schermo interrotta dal sistema o dall'utente.")
                }

                override fun onCapturedContentResize(newWidth: Int, newHeight: Int) {
                    if (!isActive) return
                    Log.i(TAG, "MediaProjection resize: ${newWidth}x${newHeight}")
                    onResized(newWidth, newHeight)
                }

                override fun onCapturedContentVisibilityChanged(isVisible: Boolean) {
                    onVisibilityChanged(isVisible)
                }
            }
            // Obbligatorio registrare la callback PRIMA di createVirtualDisplay()
            mp.registerCallback(cb, handler)
            mediaProjection = mp
            callback = cb

            val vd = mp.createVirtualDisplay(
                "VOCE-Screen",
                width.coerceAtLeast(320),
                height.coerceAtLeast(240),
                densityDpi.coerceAtLeast(120),
                DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR,
                encoderSurface,
                null,
                handler,
            ) ?: run {
                releaseInternal(stopProjection = true)
                return Result.failure(IllegalStateException("Impossibile creare VirtualDisplay."))
            }

            virtualDisplay = vd
            isActive = true
            Result.success(Unit)
        } catch (t: Throwable) {
            releaseInternal(stopProjection = true)
            Result.failure(t)
        }
    }

    fun updateSurfaceAndSize(encoderSurface: Surface, width: Int, height: Int, densityDpi: Int) {
        val vd = virtualDisplay ?: return
        runCatching {
            vd.resize(width.coerceAtLeast(320), height.coerceAtLeast(240), densityDpi.coerceAtLeast(120))
            vd.surface = encoderSurface
        }.onFailure { Log.w(TAG, "Errore resize VirtualDisplay: ${it.message}") }
    }

    fun stop() {
        releaseInternal(stopProjection = true)
    }

    private fun releaseInternal(stopProjection: Boolean) {
        isActive = false
        runCatching { virtualDisplay?.release() }
        virtualDisplay = null

        val mp = mediaProjection
        val cb = callback
        if (mp != null && cb != null) {
            runCatching { mp.unregisterCallback(cb) }
        }
        if (stopProjection && mp != null) {
            runCatching { mp.stop() }
        }
        mediaProjection = null
        callback = null

        callbackThread?.quitSafely()
        callbackThread = null
        callbackHandler = null
    }

    companion object {
        private const val TAG = "ScreenCaptureController"
    }
}
