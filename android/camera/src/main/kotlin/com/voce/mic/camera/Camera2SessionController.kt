// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.camera

import android.annotation.SuppressLint
import android.content.Context
import android.hardware.camera2.CameraCaptureSession
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraDevice
import android.hardware.camera2.CameraManager
import android.hardware.camera2.CaptureRequest
import android.hardware.camera2.CaptureResult
import android.hardware.camera2.TotalCaptureResult
import android.hardware.camera2.params.DynamicRangeProfiles
import android.hardware.camera2.params.OutputConfiguration
import android.hardware.camera2.params.SessionConfiguration
import android.os.Handler
import android.os.HandlerThread
import android.os.SystemClock
import android.util.Range
import android.view.Surface
import com.voce.mic.apv.VideoPreset
import com.voce.mic.clock.CommonClockCoordinator
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicLong

data class LiveCameraTelemetry(
    val framesCaptured: Long,
    val lastSensorTimestampNs: Long,
    val lastExposureNs: Long,
    val lastIso: Int,
    val measuredFps: Double,
    val actualTorchOn: Boolean
)

/**
 * Controller Camera2 indipendente in Kotlin (ispirato alla separazione superfici di scrcpy CameraCapture,
 * senza dipendenze da ADB/shell). Supporta modalita Nero (rimuove solo preview) e Pausa video.
 */
class Camera2SessionController(
    private val context: Context,
    private val clockCoordinator: CommonClockCoordinator,
    private val onTelemetry: (LiveCameraTelemetry) -> Unit,
    private val onError: (String) -> Unit
) {
    private val manager = context.getSystemService(Context.CAMERA_SERVICE) as CameraManager
    private var cameraThread: HandlerThread? = null
    private var cameraHandler: Handler? = null
    private var cameraDevice: CameraDevice? = null
    private var captureSession: CameraCaptureSession? = null
    private var encoderSurface: Surface? = null
    private var previewSurface: Surface? = null
    private var activePreset: VideoPreset? = null
    private var activeState: CameraControlState = CameraControlState()

    private val framesCount = AtomicLong(0L)
    private var lastFpsWindowNs = 0L
    private var lastFpsWindowFrames = 0L
    @Volatile
    private var currentMeasuredFps = 0.0

    @SuppressLint("MissingPermission")
    fun openAndStart(
        lensId: String,
        preset: VideoPreset,
        encoderSurf: Surface,
        previewSurf: Surface?,
        state: CameraControlState,
        useHlg10IfSupported: Boolean = true,
        onDynamicRangeResolved: (Boolean) -> Unit = {},
        onOpened: () -> Unit = {}
    ) {
        stop()
        val chars = manager.getCameraCharacteristics(lensId)
        val isRealtime = chars.get(CameraCharacteristics.SENSOR_INFO_TIMESTAMP_SOURCE) ==
            CameraCharacteristics.SENSOR_INFO_TIMESTAMP_SOURCE_REALTIME
        clockCoordinator.configureCameraTimestampSource(isRealtime)

        val thread = HandlerThread("VoceCamera2").also { it.start() }
        val handler = Handler(thread.looper)
        cameraThread = thread
        cameraHandler = handler
        encoderSurface = encoderSurf
        previewSurface = previewSurf
        activePreset = preset
        activeState = state
        framesCount.set(0L)
        lastFpsWindowNs = SystemClock.elapsedRealtimeNanos()
        lastFpsWindowFrames = 0L

        val drProfiles = chars.get(CameraCharacteristics.REQUEST_AVAILABLE_DYNAMIC_RANGE_PROFILES)
        val hlg10Profile = if (useHlg10IfSupported && drProfiles?.supportedProfiles?.contains(DynamicRangeProfiles.HLG10) == true) {
            DynamicRangeProfiles.HLG10
        } else {
            DynamicRangeProfiles.STANDARD
        }

        manager.openCamera(lensId, object : CameraDevice.StateCallback() {
            override fun onOpened(camera: CameraDevice) {
                cameraDevice = camera
                createSession(camera, encoderSurf, previewSurf, hlg10Profile, allowStandardFallback = true, onDynamicRangeResolved, onOpened)
            }

            override fun onDisconnected(camera: CameraDevice) {
                camera.close()
                if (cameraDevice == camera) cameraDevice = null
                onError("Fotocamera scollegata dal sistema.")
            }

            override fun onError(camera: CameraDevice, error: Int) {
                camera.close()
                if (cameraDevice == camera) cameraDevice = null
                onError("Errore apertura fotocamera (codice $error).")
            }
        }, handler)
    }

    private fun createSession(
        camera: CameraDevice,
        encoderSurf: Surface,
        previewSurf: Surface?,
        dynamicRangeProfile: Long,
        allowStandardFallback: Boolean,
        onDynamicRangeResolved: (Boolean) -> Unit,
        onOpened: () -> Unit
    ) {
        val configs = mutableListOf<OutputConfiguration>()
        val encCfg = OutputConfiguration(encoderSurf).apply {
            this.dynamicRangeProfile = dynamicRangeProfile
        }
        configs.add(encCfg)
        if (previewSurf != null && previewSurf.isValid) {
            val prevCfg = OutputConfiguration(previewSurf).apply {
                this.dynamicRangeProfile = dynamicRangeProfile
            }
            configs.add(prevCfg)
        }

        val sessionConfig = SessionConfiguration(
            SessionConfiguration.SESSION_REGULAR,
            configs,
            Executors.newSingleThreadExecutor(),
            object : CameraCaptureSession.StateCallback() {
                override fun onConfigured(session: CameraCaptureSession) {
                    val isHlg = dynamicRangeProfile == DynamicRangeProfiles.HLG10
                    android.util.Log.i("VoceCamera2", "SESSION_CONFIGURED lens=${camera.id} hlg10=$isHlg")
                    onDynamicRangeResolved(isHlg)
                    captureSession = session
                    updateRepeatingRequest(includePreview = previewSurf != null && !activeState.blackModeActive)
                    onOpened()
                }

                override fun onConfigureFailed(session: CameraCaptureSession) {
                    if (allowStandardFallback && dynamicRangeProfile == DynamicRangeProfiles.HLG10) {
                        android.util.Log.w("VoceCamera2", "HLG10 session configure failed on lens=${camera.id}, fallback esplicito a STANDARD 8-bit")
                        createSession(camera, encoderSurf, previewSurf, DynamicRangeProfiles.STANDARD, allowStandardFallback = false, onDynamicRangeResolved, onOpened)
                    } else {
                        onError("Configurazione sessione Camera2 fallita per ${activePreset?.nameIt ?: "preset"}.")
                    }
                }
            }
        )
        camera.createCaptureSession(sessionConfig)
    }

    /**
     * Aggiorna il repeating request: usato per modalita Nero (includePreview=false senza fermare APV!),
     * torcia, zoom, esposizione, fuoco e bilanciamento del bianco.
     */
    fun applyState(newState: CameraControlState): Boolean {
        activeState = newState
        if (cameraDevice == null || captureSession == null || encoderSurface?.isValid != true) {
            return false
        }
        if (newState.videoPaused) {
            return runCatching { captureSession?.stopRepeating() }.isSuccess
        }
        return runCatching {
            updateRepeatingRequest(includePreview = previewSurface != null && previewSurface?.isValid == true && !newState.blackModeActive)
        }.isSuccess
    }

    private fun updateRepeatingRequest(includePreview: Boolean) {
        val camera = cameraDevice ?: return
        val session = captureSession ?: return
        val encSurf = encoderSurface ?: return
        if (!encSurf.isValid) return
        val preset = activePreset ?: return

        val builder = camera.createCaptureRequest(CameraDevice.TEMPLATE_RECORD).apply {
            addTarget(encSurf)
            if (includePreview) {
                previewSurface?.takeIf { it.isValid }?.let { addTarget(it) }
            }
            val fps = preset.fpsNum / preset.fpsDen
            val availRanges = runCatching {
                manager.getCameraCharacteristics(camera.id)
                    .get(CameraCharacteristics.CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES)
            }.getOrNull()
            val chosenRange = when {
                availRanges == null || availRanges.isEmpty() -> Range(fps, fps)
                availRanges.any { it.lower == fps && it.upper == fps } -> Range(fps, fps)
                else -> availRanges.filter { it.upper == fps }.maxByOrNull { it.lower } ?: Range(fps, fps)
            }
            if (framesCount.get() == 0L) {
                android.util.Log.i(
                    "VoceCamera2",
                    "FPS_RANGE chosen=$chosenRange available=${availRanges?.joinToString(",") ?: "n/a"}",
                )
            }
            set(CaptureRequest.CONTROL_AE_TARGET_FPS_RANGE, chosenRange)

            if (activeState.autoExposure) {
                set(CaptureRequest.CONTROL_AE_MODE, CaptureRequest.CONTROL_AE_MODE_ON)
                set(CaptureRequest.CONTROL_AE_LOCK, activeState.aeLocked)
                set(CaptureRequest.CONTROL_AE_EXPOSURE_COMPENSATION, activeState.exposureCompEv)
            } else {
                set(CaptureRequest.CONTROL_AE_MODE, CaptureRequest.CONTROL_AE_MODE_OFF)
                set(CaptureRequest.SENSOR_SENSITIVITY, activeState.manualIso)
                set(CaptureRequest.SENSOR_EXPOSURE_TIME, activeState.manualExposureNs)
            }

            set(
                CaptureRequest.FLASH_MODE,
                if (activeState.torchEnabled) CaptureRequest.FLASH_MODE_TORCH else CaptureRequest.FLASH_MODE_OFF
            )

            set(CaptureRequest.CONTROL_ZOOM_RATIO, activeState.zoomRatio)
            set(
                CaptureRequest.CONTROL_AF_MODE,
                when (activeState.focusMode) {
                    FocusMode.CONTINUOUS_VIDEO -> CaptureRequest.CONTROL_AF_MODE_CONTINUOUS_VIDEO
                    FocusMode.SINGLE -> CaptureRequest.CONTROL_AF_MODE_AUTO
                    FocusMode.LOCKED, FocusMode.MANUAL -> CaptureRequest.CONTROL_AF_MODE_OFF
                }
            )
            if (activeState.focusMode == FocusMode.MANUAL) {
                set(CaptureRequest.LENS_FOCUS_DISTANCE, activeState.manualFocusDiopters)
            }

            set(
                CaptureRequest.CONTROL_VIDEO_STABILIZATION_MODE,
                if (activeState.eisEnabled) CaptureRequest.CONTROL_VIDEO_STABILIZATION_MODE_ON else CaptureRequest.CONTROL_VIDEO_STABILIZATION_MODE_OFF
            )
            set(
                CaptureRequest.LENS_OPTICAL_STABILIZATION_MODE,
                if (activeState.oisEnabled) CaptureRequest.LENS_OPTICAL_STABILIZATION_MODE_ON else CaptureRequest.LENS_OPTICAL_STABILIZATION_MODE_OFF
            )
        }

        session.setRepeatingRequest(builder.build(), object : CameraCaptureSession.CaptureCallback() {
            override fun onCaptureCompleted(
                session: CameraCaptureSession,
                request: CaptureRequest,
                result: TotalCaptureResult
            ) {
                val sensorTs = result.get(CaptureResult.SENSOR_TIMESTAMP) ?: return
                val expNs = result.get(CaptureResult.SENSOR_EXPOSURE_TIME) ?: 0L
                val skewNs = result.get(CaptureResult.SENSOR_ROLLING_SHUTTER_SKEW) ?: 0L
                val iso = result.get(CaptureResult.SENSOR_SENSITIVITY) ?: 0
                val torchActual = result.get(CaptureResult.FLASH_MODE) == CaptureResult.FLASH_MODE_TORCH

                clockCoordinator.recordVideoCaptureResult(
                    frameNumber = result.frameNumber,
                    sensorStartNs = sensorTs,
                    exposureNs = expNs,
                    rollingShutterSkewNs = skewNs,
                    elapsedRealtimeFallbackNs = SystemClock.elapsedRealtimeNanos()
                )

                val total = framesCount.incrementAndGet()
                if (total == 1L || total % 120L == 0L) {
                    val frameDurNs = result.get(CaptureResult.SENSOR_FRAME_DURATION) ?: 0L
                    val actualRange = result.get(CaptureResult.CONTROL_AE_TARGET_FPS_RANGE)
                    android.util.Log.i(
                        "VoceCamera2",
                        "CAPTURE_DIAG frame=$total fps=%.1f frameDurMs=%.2f expMs=%.2f range=$actualRange".format(
                            java.util.Locale.US,
                            currentMeasuredFps,
                            frameDurNs / 1_000_000.0,
                            expNs / 1_000_000.0,
                        ),
                    )
                }
                val now = SystemClock.elapsedRealtimeNanos()
                val dt = now - lastFpsWindowNs
                if (dt >= 500_000_000L) {
                    currentMeasuredFps = ((total - lastFpsWindowFrames) * 1_000_000_000.0) / dt.toDouble()
                    lastFpsWindowNs = now
                    lastFpsWindowFrames = total
                }

                onTelemetry(
                    LiveCameraTelemetry(
                        framesCaptured = total,
                        lastSensorTimestampNs = sensorTs,
                        lastExposureNs = expNs,
                        lastIso = iso,
                        measuredFps = currentMeasuredFps,
                        actualTorchOn = torchActual
                    )
                )
            }
        }, cameraHandler)
    }

    fun stop() {
        runCatching { captureSession?.stopRepeating() }
        runCatching { captureSession?.abortCaptures() }
        runCatching { captureSession?.close() }
        captureSession = null
        runCatching { cameraDevice?.close() }
        cameraDevice = null
        cameraThread?.quitSafely()
        cameraThread = null
        cameraHandler = null
        encoderSurface = null
        previewSurface = null
        clockCoordinator.clearVideoMap()
    }
}
