// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.service

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Intent
import android.content.pm.ServiceInfo
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraManager
import android.hardware.camera2.params.DynamicRangeProfiles
import android.hardware.display.DisplayManager
import android.net.wifi.WifiManager
import android.os.Binder
import android.os.IBinder
import android.os.PowerManager
import android.os.SystemClock
import android.util.Log
import android.view.Display
import android.view.OrientationEventListener
import android.view.Surface
import android.view.WindowManager
import com.voce.mic.MainActivity
import com.voce.mic.R
import com.voce.mic.apv.ApvSurfaceEncoder
import com.voce.mic.apv.BuiltInApvPresets
import com.voce.mic.apv.DualProfilePresets
import com.voce.mic.apv.EncodedVideoAccessUnit
import com.voce.mic.apv.HevcMain10SurfaceEncoder
import com.voce.mic.apv.ScreenPresets
import com.voce.mic.apv.VideoCodecProfile
import com.voce.mic.apv.VideoColorSource
import com.voce.mic.apv.VideoPreset
import com.voce.mic.audio.AudioCaptureEngine
import com.voce.mic.audio.AudioDspChain
import com.voce.mic.audio.AudioMeterState
import com.voce.mic.audio.AudioProcessingConfig
import com.voce.mic.audio.AudioProcessingPipeline
import com.voce.mic.audio.Opus500Encoder
import com.voce.mic.camera.Camera2SessionController
import com.voce.mic.camera.CameraCommand
import com.voce.mic.camera.CameraControlReducer
import com.voce.mic.camera.CameraControlState
import com.voce.mic.camera.CameraLensCapability
import com.voce.mic.camera.CameraLiveConfig
import com.voce.mic.camera.ScreenLiveConfig
import com.voce.mic.camera.VideoCapabilityFilter
import com.voce.mic.clock.CommonClockCoordinator
import com.voce.mic.color.CameraEglColorBridge
import com.voce.mic.color.ColorGradeConfig
import com.voce.mic.color.CubeLut3D
import com.voce.mic.diagnostics.DeviceTelemetryReader
import com.voce.mic.diagnostics.LatencyStats
import com.voce.mic.inference.BackendMode
import com.voce.mic.inference.BackendReport
import com.voce.mic.inference.BypassNoiseProcessor
import com.voce.mic.inference.LiteRtNoiseProcessor
import com.voce.mic.inference.NoiseProcessor
import com.voce.mic.inference.VerifiedBackend
import com.voce.mic.transport.DtlsSrtpClient
import com.voce.mic.ui.VoceStudioMode
import com.voce.mic.ui.VoceVideoSource
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import org.json.JSONObject
import java.util.Locale
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.locks.ReentrantLock

data class LiveMetrics(
    val meter: AudioMeterState = AudioMeterState.SILENT,
    val verifiedBackend: VerifiedBackend = VerifiedBackend.BYPASS,
    val fallbackReason: String? = null,
    val inferP50Ms: Double = 0.0,
    val inferP95Ms: Double = 0.0,
    val inferP99Ms: Double = 0.0,
    val analysisMs: Double = 0.0,
    val synthesisMs: Double = 0.0,
    val opusEffectiveKbps: Double = 0.0,
    val opusConfiguredKbps: Double = 0.0,
    val opusEncodeMs: Double = 0.0,
    val opusLookaheadSamples: Int = 0,
    val audioChannels: Int = 1,
    val audioActive: Boolean = false,
    val cameraActive: Boolean = false,
    val screenActive: Boolean = false,
    val videoActive: Boolean = false,
    val videoCodecLabel: String = "—",
    val videoFps: Double = 0.0,
    val videoKbps: Double = 0.0,
    val videoFramesSent: Long = 0L,
    val videoFramesDropped: Long = 0L,
    val videoSendErrors: Long = 0L,
    val videoMaxAuBytes: Int = 0,
    val screenFps: Double = 0.0,
    val screenKbps: Double = 0.0,
    val screenFramesSent: Long = 0L,
    val screenFramesDropped: Long = 0L,
    val screenWidth: Int = 0,
    val screenHeight: Int = 0,
    val videoRetransmittedPackets: Long = 0L,
    val idrRequestsReceived: Long = 0L,
    val lastIdrBlockMs: Double = 0.0,
    val activePresetId: String = "studio_hevc_1080p60",
    val activeLensId: String = "0",
    val activeVideoSource: String = "CAMERA",
    val screenConsentState: String = "idle",
    val videoWidth: Int = 0,
    val videoHeight: Int = 0,
    val videoRotationDeg: Int = 0,
    val encoderName: String = "—",
    val encoderHw: Boolean = false,
    val encoderProfile: String = "—",
    val cameraSourceBitDepth: Int = 8,
    val cameraColorCurve: String = "SDR",
    val cameraFramesProduced: Long = 0L,
    val encoderFramesProduced: Long = 0L,
    val videoError: String? = null,
    val pcBufferMs: Double = 0.0,
    val pcLossPct: Double = 0.0,
    val pcJitterMs: Double = 0.0,
    val captureSource: String = "n/d",
    val captureRateHz: Int = 0,
    val droppedFrames: Long = 0L,
    val batteryTempC: Float = 0f,
    val batteryPercent: Int = -1,
    val thermalLabel: String = "Normale",
    val waveformMin: FloatArray = FloatArray(48),
    val waveformMax: FloatArray = FloatArray(48),
    val isMuted: Boolean = false,
    val isRunning: Boolean = false,
    val errorMessage: String? = null,
)

/**
 * Servizio foreground unificato multi-stream (RC12):
 *  - Traccia Audio indipendente (AudioRecord -> LiteRT RNNoise HTP V81 -> DSP -> OPUS PT 111)
 *  - Traccia Camera indipendente (Camera2 -> EGL 10b/LUT/8b -> HW HEVC/APV -> cameraSsrc)
 *  - Traccia Schermo indipendente (MediaProjection -> HW HEVC #2 SDR -> screenSsrc)
 *  - Thread ControlRx dedicato (2 ms poll) per NACK e riconfigurazione live senza blocchi.
 * Tutte e 3 le sorgenti possono funzionare simultaneamente nello stesso FGS e attivarsi/disattivarsi a caldo.
 */
class VoceAudioService : Service() {
    companion object {
        const val ACTION_START = "com.voce.mic.action.START"
        const val ACTION_STOP = "com.voce.mic.action.STOP"
        const val ACTION_TOGGLE_MUTE = "com.voce.mic.action.TOGGLE_MUTE"
        private const val CHANNEL_ID = "voce_live_mic"
        private const val NOTIF_ID = 1001
        private const val TAG = "VoceAudioService"
        private const val NETWORK_TIMEOUT_MS = 15_000L
        private const val METER_INTERVAL_MS = 33L
        private const val WAVEFORM_COLS = 48

        fun computeCameraUprightRotation(
            sensorOrientation: Int,
            isFrontFacing: Boolean,
            deviceOrientationDeg: Int,
        ): Int {
            val normSensor = ((sensorOrientation % 360) + 360) % 360
            val normDev = ((deviceOrientationDeg % 360) + 360) % 360
            return if (isFrontFacing) {
                (normSensor - normDev + 360) % 360
            } else {
                (normSensor + normDev) % 360
            }
        }
    }

    inner class LocalBinder : Binder() {
        fun getService(): VoceAudioService = this@VoceAudioService
    }

    private val binder = LocalBinder()
    private val _metrics = MutableStateFlow(LiveMetrics())
    val metrics: StateFlow<LiveMetrics> = _metrics.asStateFlow()

    private val running = AtomicBoolean(false)
    private val audioEnabled = AtomicBoolean(false)
    private val cameraEnabled = AtomicBoolean(false)
    private val screenEnabled = AtomicBoolean(false)
    private val muted = AtomicBoolean(false)

    private val processingPipeline = AudioProcessingPipeline(sampleRateHz = 48_000)
    @Volatile private var procConfig = AudioProcessingConfig()
    @Volatile private var compareOriginal = false
    private val inferStats = LatencyStats(1024)
    private val clockCoordinator = CommonClockCoordinator()
    private val fgsUpdateLock = ReentrantLock()

    // Sessione e rete
    private var dtlsClient: DtlsSrtpClient? = null
    private var controlRxThread: Thread? = null
    private var wakeLock: PowerManager.WakeLock? = null
    private var wifiLock: WifiManager.WifiLock? = null
    private var powerManager: PowerManager? = null
    private var onSessionEnded: ((String?) -> Unit)? = null
    var onRemoteSourceToggle: ((source: String, enabled: Boolean) -> Unit)? = null
    var onRemoteScreenConfig: ((ScreenLiveConfig) -> Unit)? = null
    var onRemoteCameraConfig: ((CameraLiveConfig) -> Unit)? = null

    // Traccia Audio
    private var captureEngine: AudioCaptureEngine? = null
    private var processor: NoiseProcessor? = null
    private var opusEncoder: Opus500Encoder? = null
    private var inferThread: Thread? = null
    private var audioTxThread: Thread? = null
    private val audioTxQueue = ArrayBlockingQueue<TxFrame>(4)
    private val audioTxPool = ArrayBlockingQueue<TxFrame>(8).apply {
        repeat(8) { add(TxFrame(FloatArray(AudioDspChain.FRAME_SAMPLES), 0L, false)) }
    }
    private data class TxFrame(val samples: FloatArray, var captureNs: Long, var marker: Boolean)
    @Volatile private var lastBackendReport = BackendReport(
        requestedMode = BackendMode.AUTO,
        verifiedBackend = VerifiedBackend.BYPASS,
        modelFile = "",
        isFullyAccelerated = false,
        isNonCpuFullyAccelerated = false,
        fallbackReason = null,
        availableAccelerators = emptySet(),
    )
    private var lastCaptureSource = "n/d"
    private var lastCaptureRate = 0
    private var pendingMarkerAfterUnmute = false
    private var sampleCounter = 0L

    // Traccia Camera
    private var cameraController: Camera2SessionController? = null
    private var cameraHevcEncoder: HevcMain10SurfaceEncoder? = null
    private var apvEncoder: ApvSurfaceEncoder? = null
    private var cameraEglBridge: CameraEglColorBridge? = null
    private var cameraTxThread: Thread? = null
    private val cameraTxLock = Any()
    private val cameraTxQueue = ArrayBlockingQueue<EncodedVideoAccessUnit>(10)
    @Volatile private var cameraAwaitKey = false
    @Volatile private var cameraLastOverflowIdrNs = 0L
    @Volatile private var activeCameraConfig = CameraLiveConfig()
    @Volatile private var cachedLenses: List<CameraLensCapability> = VideoCapabilityFilter.defaultFallbackLenses()
    @Volatile private var colorGradedOnPhone = false
    @Volatile private var cameraSensorOrientation = 90
    @Volatile private var cameraIsFrontFacing = false
    @Volatile private var cameraState = CameraControlState(oisEnabled = true, eisEnabled = false)
    @Volatile private var attachedPreviewSurface: Surface? = null
    @Volatile private var activeColorConfig = ColorGradeConfig()
    @Volatile private var cameraWidth = 0
    @Volatile private var cameraHeight = 0
    @Volatile private var cameraRotationDeg = 0
    @Volatile private var cameraSourceBitDepth = 8
    @Volatile private var cameraColorCurve = "SDR"
    @Volatile private var cameraFramesProduced = 0L
    @Volatile private var cameraEncoderFramesProduced = 0L
    @Volatile private var cameraFramesSent = 0L
    @Volatile private var cameraFramesDropped = 0L
    @Volatile private var cameraSendErrors = 0L
    @Volatile private var cameraMaxAuBytes = 0
    @Volatile private var cameraFps = 0.0
    @Volatile private var cameraKbps = 0.0
    @Volatile private var cameraTargetBitrateBps = 16_000_000
    @Volatile private var cameraActiveBitrateBps = 16_000_000
    @Volatile private var currentUseApv = false
    private var cameraStreamId = 1
    private var cameraEpoch = 1
    private var orientationListener: OrientationEventListener? = null

    // Traccia Schermo (seconda istanza encoder HW indipendente!)
    private var screenController: ScreenCaptureController? = null
    private var screenHevcEncoder: HevcMain10SurfaceEncoder? = null
    private var screenTxThread: Thread? = null
    private val screenTxLock = Any()
    private val screenTxQueue = ArrayBlockingQueue<EncodedVideoAccessUnit>(10)
    @Volatile private var screenAwaitKey = false
    @Volatile private var screenLastOverflowIdrNs = 0L
    @Volatile private var activeScreenConfig = ScreenLiveConfig()
    @Volatile private var screenConsentState = "idle"
    @Volatile private var screenWidth = 0
    @Volatile private var screenHeight = 0
    @Volatile private var screenRotationDeg = 0
    @Volatile private var screenFramesSent = 0L
    @Volatile private var screenFramesDropped = 0L
    @Volatile private var screenSendErrors = 0L
    @Volatile private var screenFps = 0.0
    @Volatile private var screenKbps = 0.0
    @Volatile private var screenTargetBitrateBps = 10_000_000
    @Volatile private var screenActiveBitrateBps = 10_000_000
    private var screenStreamId = 100
    private var screenEpoch = 1

    // Telemetria generale
    @Volatile private var idrRequestsReceived = 0L
    @Volatile private var lastIdrRequestAtNs = 0L
    @Volatile private var lastIdrBlockMs = 0.0
    @Volatile private var currentVideoError: String? = null
    @Volatile private var lastVideoStatsLogMs = 0L
    private var lastPcName = "PC"
    private var lastWifiFreqMhz = 0
    private var lastWifiStd = ""

    override fun onCreate() {
        super.onCreate()
        powerManager = getSystemService(PowerManager::class.java)
        createNotificationChannel()
    }

    override fun onBind(intent: Intent?): IBinder = binder

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_TOGGLE_MUTE -> setMuted(!muted.get())
            ACTION_STOP -> {
                stopSession(null)
                stopSelf()
            }
            ACTION_START -> Unit
        }
        return START_NOT_STICKY
    }

    fun updateKnownLenses(lenses: List<CameraLensCapability>) {
        if (lenses.isNotEmpty()) cachedLenses = lenses
    }

    /**
     * Avvia una sessione multi-stream con qualsiasi combinazione di Audio, Camera e Schermo attivi
     * simultaneamente. Le firma preserva default retrocompatibili per chiamanti precedenti.
     */
    fun startLiveSession(
        client: DtlsSrtpClient,
        pcName: String,
        backendMode: BackendMode,
        modelAsset: String,
        enableLowLatencyWifiLock: Boolean,
        enablePartialWakeLock: Boolean,
        wifiFreqMhz: Int,
        wifiStd: String,
        enableAudio: Boolean = true,
        enableCamera: Boolean = false,
        enableScreen: Boolean = false,
        cameraConfig: CameraLiveConfig = CameraLiveConfig(),
        screenConfig: ScreenLiveConfig = ScreenLiveConfig(),
        useApvVideo: Boolean = false,
        mediaProjectionResultCode: Int = 0,
        mediaProjectionData: Intent? = null,
        onEnded: (String?) -> Unit,
    ) {
        stopSession(null)
        lastPcName = pcName
        lastWifiFreqMhz = wifiFreqMhz
        lastWifiStd = wifiStd
        currentUseApv = useApvVideo || cameraConfig.codec.equals("APV", ignoreCase = true)
        activeCameraConfig = clampCameraConfig(cameraConfig)
        activeScreenConfig = screenConfig
        onSessionEnded = onEnded
        dtlsClient = client
        muted.set(false)
        pendingMarkerAfterUnmute = true
        sampleCounter = 0L
        resetAllCounters()

        client.onControlMessage = { raw -> handleControlMessage(client, raw) }

        val wantScreen = enableScreen && mediaProjectionData != null && mediaProjectionResultCode != 0
        if (enableScreen && !wantScreen) {
            currentVideoError = "Consenso MediaProjection non presente."
            screenConsentState = "denied"
        }

        running.set(true)
        promoteForegroundService(
            audio = enableAudio,
            camera = enableCamera,
            screen = wantScreen,
        )
        acquireLocks(enableLowLatencyWifiLock, enablePartialWakeLock)

        var audioOk = false
        if (enableAudio) {
            audioOk = startAudioTrackInternal(backendMode, modelAsset)
        }

        var camOk = false
        if (enableCamera) {
            camOk = startCameraTrackInternal(activeCameraConfig, currentUseApv, client)
        }

        var scrOk = false
        if (wantScreen) {
            scrOk = startScreenTrackInternal(mediaProjectionResultCode, mediaProjectionData!!, activeScreenConfig, client)
        }

        if (!audioOk && !camOk && !scrOk) {
            stopSession(currentVideoError ?: "Nessuna sorgente multimediale avviata.")
            return
        }

        promoteForegroundService(audio = audioOk, camera = camOk, screen = scrOk)
        pushMetricsSnapshot(client)

        controlRxThread = Thread({ controlLoop(client) }, "Voce-ControlRx").also {
            it.isDaemon = true
            it.start()
        }
    }

    /** Compatibilità con vecchi chiamanti basati su VoceStudioMode. */
    fun startLiveSession(
        client: DtlsSrtpClient,
        pcName: String,
        backendMode: BackendMode,
        modelAsset: String,
        enableLowLatencyWifiLock: Boolean,
        enablePartialWakeLock: Boolean,
        wifiFreqMhz: Int,
        wifiStd: String,
        studioMode: VoceStudioMode,
        useApvVideo: Boolean = false,
        initialPresetId: String = "studio_hevc_1080p60",
        videoSource: VoceVideoSource = VoceVideoSource.CAMERA,
        mediaProjectionResultCode: Int = 0,
        mediaProjectionData: Intent? = null,
        onEnded: (String?) -> Unit,
    ) {
        val wantAudio = studioMode == VoceStudioMode.AUDIO || studioMode == VoceStudioMode.AV
        val wantVideo = studioMode == VoceStudioMode.VIDEO || studioMode == VoceStudioMode.AV
        val wantScreen = wantVideo && videoSource == VoceVideoSource.SCREEN
        val wantCam = wantVideo && videoSource == VoceVideoSource.CAMERA
        val camCfg = if (initialPresetId.contains("4k30", true)) {
            CameraLiveConfig(width = 3840, height = 2160, fps = 30, bitrateMbps = 24)
        } else if (initialPresetId.contains("4k60", true)) {
            CameraLiveConfig(width = 3840, height = 2160, fps = 60, bitrateMbps = 35)
        } else {
            CameraLiveConfig()
        }
        val scrCfg = when {
            initialPresetId.contains("720", true) -> ScreenLiveConfig("720p", 60, 6)
            initialPresetId.contains("30", true) -> ScreenLiveConfig("1080p", 30, 8)
            else -> ScreenLiveConfig("1080p", 60, 10)
        }
        startLiveSession(
            client = client,
            pcName = pcName,
            backendMode = backendMode,
            modelAsset = modelAsset,
            enableLowLatencyWifiLock = enableLowLatencyWifiLock,
            enablePartialWakeLock = enablePartialWakeLock,
            wifiFreqMhz = wifiFreqMhz,
            wifiStd = wifiStd,
            enableAudio = wantAudio,
            enableCamera = wantCam,
            enableScreen = wantScreen,
            cameraConfig = camCfg,
            screenConfig = scrCfg,
            useApvVideo = useApvVideo,
            mediaProjectionResultCode = mediaProjectionResultCode,
            mediaProjectionData = mediaProjectionData,
            onEnded = onEnded,
        )
    }

    // ------------------------------------------------------------------
    // Toggle / riconfigurazione LIVE per singola sorgente
    // ------------------------------------------------------------------

    fun setAudioTrackEnabled(enabled: Boolean, backendMode: BackendMode, modelAsset: String): Boolean {
        if (!running.get()) return false
        val client = dtlsClient ?: return false
        return if (enabled) {
            if (audioEnabled.get()) return true
            promoteForegroundService(audio = true, camera = cameraEnabled.get(), screen = screenEnabled.get())
            val ok = startAudioTrackInternal(backendMode, modelAsset)
            if (!ok) {
                promoteForegroundService(audio = false, camera = cameraEnabled.get(), screen = screenEnabled.get())
            } else {
                sendCameraNegotiate(client)
            }
            pushMetricsSnapshot(client)
            ok
        } else {
            stopAudioTrackInternal()
            promoteForegroundService(audio = false, camera = cameraEnabled.get(), screen = screenEnabled.get())
            pushMetricsSnapshot(client)
            true
        }
    }

    fun setCameraTrackEnabled(enabled: Boolean, config: CameraLiveConfig = activeCameraConfig): Boolean {
        if (!running.get()) return false
        val client = dtlsClient ?: return false
        return if (enabled) {
            val clamped = clampCameraConfig(config)
            if (cameraEnabled.get()) return applyCameraConfigLive(clamped)
            promoteForegroundService(audio = audioEnabled.get(), camera = true, screen = screenEnabled.get())
            val ok = startCameraTrackInternal(clamped, clamped.codec.equals("APV", ignoreCase = true), client)
            if (!ok) {
                promoteForegroundService(audio = audioEnabled.get(), camera = false, screen = screenEnabled.get())
            }
            pushMetricsSnapshot(client)
            ok
        } else {
            stopCameraTrackInternal()
            promoteForegroundService(audio = audioEnabled.get(), camera = false, screen = screenEnabled.get())
            client.sendControlJson(
                """{"type":"session_negotiate","streamRole":"camera","videoSource":"NONE","videoCodec":"NONE",""" +
                    """"cameraActive":false,"screenActive":${screenEnabled.get()},""" +
                    """"audioCodec":"${if (audioEnabled.get()) "OPUS" else "NONE"}","audioChannels":${opusEncoder?.channels ?: 1}}""",
            )
            pushMetricsSnapshot(client)
            true
        }
    }

    fun startScreenTrackLive(resultCode: Int, data: Intent, config: ScreenLiveConfig = activeScreenConfig): Boolean {
        if (!running.get()) return false
        val client = dtlsClient ?: return false
        activeScreenConfig = config
        stopScreenTrackInternal()
        promoteForegroundService(audio = audioEnabled.get(), camera = cameraEnabled.get(), screen = true)
        val ok = startScreenTrackInternal(resultCode, data, config, client)
        if (!ok) {
            promoteForegroundService(audio = audioEnabled.get(), camera = cameraEnabled.get(), screen = false)
        }
        pushMetricsSnapshot(client)
        return ok
    }

    fun stopScreenTrackLive() {
        val client = dtlsClient
        stopScreenTrackInternal()
        screenConsentState = "stopped"
        client?.sendControlJson("""{"type":"screen_consent_state","state":"stopped","detail":"Condivisione schermo arrestata."}""")
        if (running.get()) {
            promoteForegroundService(audio = audioEnabled.get(), camera = cameraEnabled.get(), screen = false)
            if (client != null) pushMetricsSnapshot(client)
        }
    }

    fun applyCameraConfigLive(newConfig: CameraLiveConfig): Boolean {
        val clamped = clampCameraConfig(newConfig)
        val prev = activeCameraConfig
        activeCameraConfig = clamped
        val useApv = clamped.codec.equals("APV", ignoreCase = true)
        if (!running.get() || !cameraEnabled.get()) return true
        val client = dtlsClient ?: return false

        val needsRestart = prev.lensId != clamped.lensId ||
            prev.width != clamped.width ||
            prev.height != clamped.height ||
            prev.fps != clamped.fps ||
            prev.codec != clamped.codec ||
            prev.fullSensor != clamped.fullSensor

        return if (!needsRestart) {
            cameraTargetBitrateBps = clamped.bitrateMbps * 1_000_000
            cameraActiveBitrateBps = cameraTargetBitrateBps
            cameraHevcEncoder?.updateBitrate(cameraActiveBitrateBps)
            val (ois, eis) = stabToFlags(clamped.stabilization, clamped.lensId)
            cameraState = cameraState.copy(oisEnabled = ois, eisEnabled = eis, zoomRatio = clamped.zoom)
            cameraController?.applyState(cameraState)
            Log.i(TAG, "CAMERA_CONFIG_LIVE bitrate=${clamped.bitrateMbps}M stab=${clamped.stabilization} zoom=${clamped.zoom}")
            pushMetricsSnapshot(client)
            true
        } else {
            currentUseApv = useApv
            stopCameraTrackInternal()
            val ok = startCameraTrackInternal(clamped, useApv, client)
            pushMetricsSnapshot(client)
            ok
        }
    }

    /**
     * Modifica in tempo reale risoluzione, FPS, bitrate o orientamento dello streaming Schermo
     * SENZA interrompere la sessione né le tracce Camera e Audio!
     */
    fun applyScreenConfigLive(newConfig: ScreenLiveConfig): Boolean {
        val prev = activeScreenConfig
        activeScreenConfig = newConfig
        if (!running.get() || !screenEnabled.get()) return true
        val client = dtlsClient ?: return false
        val enc = screenHevcEncoder ?: return false

        val onlyBitrateChanged = prev.resolution == newConfig.resolution &&
            prev.fps == newConfig.fps &&
            prev.orientation == newConfig.orientation

        if (onlyBitrateChanged) {
            screenTargetBitrateBps = newConfig.bitrateMbps * 1_000_000
            screenActiveBitrateBps = screenTargetBitrateBps
            enc.updateBitrate(screenActiveBitrateBps)
            Log.i(TAG, "SCREEN_CONFIG_LIVE bitrate=${newConfig.bitrateMbps}M (0 frame persi)")
            pushMetricsSnapshot(client)
            return true
        }

        // Cambio risoluzione/FPS/orientamento a caldo sul solo encoder Schermo
        val (encW, encH, rotDeg, dpi) = computeScreenGeometry(newConfig)
        val preset = buildScreenPreset(newConfig, encW, encH)
        screenEpoch++
        screenStreamId++
        screenWidth = encW
        screenHeight = encH
        screenRotationDeg = rotDeg
        screenTargetBitrateBps = newConfig.bitrateMbps * 1_000_000
        screenActiveBitrateBps = screenTargetBitrateBps
        client.resetVideoStreamState(isScreen = true)
        val res = enc.start(preset, preferSdr8Bit = true, overrideWidth = encW, overrideHeight = encH, isScreenMode = true)
        if (res.isSuccess) {
            val nextSurf = enc.getOrCreateInputSurface()
            screenController?.updateSurfaceAndSize(nextSurf, encW, encH, dpi)
            synchronized(screenTxLock) {
                screenTxQueue.clear()
                screenAwaitKey = true
            }
            sendScreenNegotiate(client, encW, encH, rotDeg, newConfig.fps)
            Log.i(TAG, "SCREEN_CONFIG_LIVE_RECONFIG ${encW}x${encH}@${newConfig.fps}fps ${newConfig.bitrateMbps}M")
            pushMetricsSnapshot(client)
            return true
        }
        Log.e(TAG, "SCREEN_CONFIG_LIVE_FAIL: ${res.exceptionOrNull()?.message}")
        return false
    }

    // ------------------------------------------------------------------
    // Pipeline Audio
    // ------------------------------------------------------------------

    private fun startAudioTrackInternal(backendMode: BackendMode, modelAsset: String): Boolean {
        val proc = try {
            if (backendMode == BackendMode.BYPASS) {
                BypassNoiseProcessor().also { it.prepare() }
            } else {
                LiteRtNoiseProcessor(this, backendMode, modelAsset).also { it.prepare() }
            }
        } catch (t: Throwable) {
            Log.e(TAG, "Errore preparazione IA: ${t.message}", t)
            currentVideoError = t.message ?: "Errore modello IA."
            return false
        }
        val enc = try {
            Opus500Encoder(
                sampleRateHz = 48_000,
                channels = 2,
                targetBitrateBps = 500_000,
                frameDurationMs = 10,
            )
        } catch (t: Throwable) {
            runCatching { proc.close() }
            currentVideoError = "Errore inizializzazione OPUS: ${t.message}"
            Log.e(TAG, currentVideoError!!, t)
            return false
        }
        processor = proc
        lastBackendReport = proc.report
        opusEncoder = enc
        inferStats.reset()
        processingPipeline.waveformRing.clear()

        val cap = AudioCaptureEngine(
            context = this,
            onInfo = { info ->
                lastCaptureSource = info.sourceName
                lastCaptureRate = info.actualRateHz
            },
            onError = { err ->
                Log.e(TAG, err)
                currentVideoError = err
                stopAudioTrackInternal()
            },
            clockCoordinator = clockCoordinator,
        )
        captureEngine = cap
        cap.start()
        audioEnabled.set(true)

        val report = proc.report
        inferThread = Thread({ inferenceLoop(cap, proc, report, enc) }, "Voce-Inference").also {
            it.isDaemon = true
            it.start()
        }
        val client = dtlsClient
        if (client != null) {
            audioTxThread = Thread({ audioNetworkLoop(client, enc) }, "Voce-AudioTx").also {
                it.isDaemon = true
                it.start()
            }
        }
        Log.i(TAG, "AUDIO_TRACK_ON configured=${enc.actualConfiguredBitrateBps / 1000}kbps lookahead=${enc.lookaheadSamples}")
        return true
    }

    private fun stopAudioTrackInternal() {
        if (!audioEnabled.getAndSet(false) && captureEngine == null && processor == null) return
        runCatching { captureEngine?.stop() }
        captureEngine = null
        val current = Thread.currentThread()
        if (inferThread !== current) runCatching { inferThread?.join(350) }
        if (audioTxThread !== current) runCatching { audioTxThread?.join(350) }
        inferThread = null
        audioTxThread = null
        clearAudioTxQueue()
        runCatching { processor?.close() }
        processor = null
        opusEncoder = null
        Log.i(TAG, "AUDIO_TRACK_OFF")
    }

    private fun inferenceLoop(
        cap: AudioCaptureEngine,
        proc: NoiseProcessor,
        report: BackendReport,
        enc: Opus500Encoder,
    ) {
        val procOut = FloatArray(AudioDspChain.FRAME_SAMPLES)
        val dspBuf = FloatArray(AudioDspChain.FRAME_SAMPLES)
        val waveMin = FloatArray(WAVEFORM_COLS)
        val waveMax = FloatArray(WAVEFORM_COLS)
        var lastMeterPushMs = 0L
        var lastTelReadMs = 0L
        var cachedTemp = 0f
        var cachedPct = -1
        var cachedThermal = "Normale"

        while (running.get() && audioEnabled.get()) {
            val captured = cap.pollCapturedFrame(25) ?: continue
            val rawFrame = captured.samples
            val captureNs = captured.captureNs
            val res = try {
                proc.process(rawFrame, procOut)
            } catch (t: Throwable) {
                Log.e(TAG, "Errore inferenza: ${t.message}", t)
                System.arraycopy(rawFrame, 0, procOut, 0, AudioDspChain.FRAME_SAMPLES)
                com.voce.mic.inference.ProcessFrameResult(0f, 0.0, 0.0, 0.0, 0.0, report.verifiedBackend)
            }
            inferStats.recordMs(res.totalMs)

            val srcForDsp = if (compareOriginal) rawFrame else procOut
            System.arraycopy(srcForDsp, 0, dspBuf, 0, AudioDspChain.FRAME_SAMPLES)
            val isSilent = muted.get() || cap.isInterrupted()
            val cfg = if (isSilent) procConfig.copy(muted = true) else procConfig
            val telAudio = processingPipeline.processInPlace(dspBuf, AudioDspChain.FRAME_SAMPLES, cfg)
            cap.recycleCapturedFrame(captured)

            val rmsLin = Math.pow(10.0, telAudio.rmsDbfs / 20.0).toFloat().coerceIn(0f, 1f)
            val peakLin = Math.pow(10.0, telAudio.peakDbfs / 20.0).toFloat().coerceIn(0f, 1f)
            val meter = if (isSilent) AudioMeterState.SILENT else AudioMeterState(
                rmsLinear = rmsLin,
                peakLinear = peakLin,
                rmsDbfs = telAudio.rmsDbfs,
                peakDbfs = telAudio.peakDbfs,
                clipping = telAudio.clipping,
            )

            val tx = audioTxPool.poll() ?: TxFrame(FloatArray(AudioDspChain.FRAME_SAMPLES), 0L, false)
            System.arraycopy(dspBuf, 0, tx.samples, 0, AudioDspChain.FRAME_SAMPLES)
            tx.captureNs = captureNs
            tx.marker = pendingMarkerAfterUnmute
            if (pendingMarkerAfterUnmute) pendingMarkerAfterUnmute = false
            if (!audioTxQueue.offer(tx)) {
                val dropped = audioTxQueue.poll()
                if (dropped != null) audioTxPool.offer(dropped)
                audioTxQueue.offer(tx)
            }

            val now = System.currentTimeMillis()
            val screenOn = powerManager?.isInteractive ?: true
            if (screenOn && now - lastMeterPushMs >= METER_INTERVAL_MS) {
                lastMeterPushMs = now
                if (now - lastTelReadMs >= 3000L) {
                    lastTelReadMs = now
                    val tel = DeviceTelemetryReader.read(this)
                    cachedTemp = tel.batteryTempC
                    cachedPct = tel.batteryPercent
                    cachedThermal = tel.thermalLabel
                }
                processingPipeline.waveformRing.snapshotColumns(WAVEFORM_COLS, waveMin, waveMax)
                val p = inferStats.snapshot()
                val ack = dtlsClient?.lastAck
                _metrics.update { prev ->
                    prev.copy(
                        meter = meter,
                        verifiedBackend = report.verifiedBackend,
                        fallbackReason = report.fallbackReason,
                        inferP50Ms = p.p50Ms,
                        inferP95Ms = p.p95Ms,
                        inferP99Ms = p.p99Ms,
                        analysisMs = res.analysisMs,
                        synthesisMs = res.synthesisMs,
                        opusConfiguredKbps = enc.actualConfiguredBitrateBps / 1000.0,
                        opusLookaheadSamples = enc.lookaheadSamples,
                        audioChannels = enc.channels,
                        audioActive = true,
                        pcBufferMs = ack?.bufMs ?: 0.0,
                        pcLossPct = ack?.lossPct ?: 0.0,
                        pcJitterMs = ack?.jitterMs ?: 0.0,
                        captureSource = lastCaptureSource,
                        captureRateHz = lastCaptureRate,
                        droppedFrames = cap.droppedFrameCount,
                        batteryTempC = cachedTemp,
                        batteryPercent = cachedPct,
                        thermalLabel = cachedThermal,
                        waveformMin = waveMin.copyOf(),
                        waveformMax = waveMax.copyOf(),
                        isMuted = muted.get(),
                        isRunning = true,
                    )
                }
            }
        }
    }

    private fun audioNetworkLoop(client: DtlsSrtpClient, enc: Opus500Encoder) {
        var kbpsWindowBytes = 0L
        var kbpsWindowStartMs = System.currentTimeMillis()
        val dualMono = FloatArray(AudioDspChain.FRAME_SAMPLES * 2)

        while (running.get() && audioEnabled.get()) {
            val frame = audioTxQueue.poll(20, TimeUnit.MILLISECONDS) ?: continue
            for (i in 0 until AudioDspChain.FRAME_SAMPLES) {
                dualMono[2 * i] = frame.samples[i]
                dualMono[2 * i + 1] = frame.samples[i]
            }
            val opus = enc.encodeFloatFrame(dualMono, frame.captureNs, sampleCounter)
            sampleCounter += AudioDspChain.FRAME_SAMPLES
            kbpsWindowBytes += opus.length
            runCatching { client.sendOpusFrame(opus.packetBytes, opus.captureNs, frame.marker) }
                .onFailure { Log.w(TAG, "Errore invio OPUS SRTP: ${it.message}") }
            audioTxPool.offer(frame)

            val nowK = System.currentTimeMillis()
            val elapsed = nowK - kbpsWindowStartMs
            if (elapsed >= 500L) {
                val smoothedKbps = (kbpsWindowBytes * 8.0) / elapsed
                kbpsWindowBytes = 0L
                kbpsWindowStartMs = nowK
                _metrics.update {
                    it.copy(opusEffectiveKbps = smoothedKbps, opusEncodeMs = opus.encodeLatencyMs)
                }
            }
        }
    }

    // ------------------------------------------------------------------
    // Pipeline Camera (istanza HW dedicata + EGL LUT 10b->8b)
    // ------------------------------------------------------------------

    private fun startCameraTrackInternal(config: CameraLiveConfig, useApv: Boolean, client: DtlsSrtpClient): Boolean {
        return try {
            client.resetVideoStreamState(isScreen = false)
            cameraStreamId++
            cameraEpoch++
            val preset = buildCameraPreset(config, useApv)
            val encoderSurface = if (useApv) {
                val enc = ApvSurfaceEncoder(
                    clockCoordinator = clockCoordinator,
                    onAccessUnit = { apvAu ->
                        offerCameraAccessUnit(
                            EncodedVideoAccessUnit(
                                codec = VideoCodecProfile.APV_422_10,
                                frameId = apvAu.frameId,
                                bytes = apvAu.bytes,
                                ptsUs = apvAu.ptsUs,
                                captureNs = apvAu.captureNs,
                                isKeyFrame = apvAu.isKeyFrame,
                                isHdrHlg10 = apvAu.isHdrHlg10,
                                width = apvAu.width,
                                height = apvAu.height,
                            ),
                        )
                    },
                    onError = { err ->
                        currentVideoError = err
                        Log.e(TAG, "APV encoder error: $err")
                    },
                )
                apvEncoder = enc
                val surf = enc.getOrCreateInputSurface()
                val res = enc.start(preset)
                if (res.isFailure) throw res.exceptionOrNull()!!
                surf
            } else {
                val enc = HevcMain10SurfaceEncoder(
                    clockCoordinator = clockCoordinator,
                    onAccessUnit = { au -> offerCameraAccessUnit(au) },
                    onError = { err ->
                        currentVideoError = err
                        Log.e(TAG, "HEVC camera encoder error: $err")
                    },
                )
                cameraHevcEncoder = enc
                val surf = enc.getOrCreateInputSurface()
                cameraTargetBitrateBps = preset.targetBitrateBps
                cameraActiveBitrateBps = preset.targetBitrateBps
                cameraWidth = preset.width
                cameraHeight = preset.height
                val preferSdr8Bit = !config.codec.equals("HEVC_10", ignoreCase = true)
                val res = enc.start(preset, preferSdr8Bit = preferSdr8Bit)
                if (res.isFailure) throw res.exceptionOrNull()!!
                surf
            }

            val camMgr = getSystemService(CameraManager::class.java)
            val lensChars = runCatching { camMgr.getCameraCharacteristics(config.lensId) }.getOrNull()
            val supportsHlg10 = lensChars?.get(CameraCharacteristics.REQUEST_AVAILABLE_DYNAMIC_RANGE_PROFILES)
                ?.supportedProfiles?.contains(DynamicRangeProfiles.HLG10) == true
            cameraSensorOrientation = lensChars?.get(CameraCharacteristics.SENSOR_ORIENTATION) ?: 90
            cameraIsFrontFacing = lensChars?.get(CameraCharacteristics.LENS_FACING) == CameraCharacteristics.LENS_FACING_FRONT
            val displayRotDeg = when (currentDisplayRotation()) {
                Surface.ROTATION_90 -> 270
                Surface.ROTATION_180 -> 180
                Surface.ROTATION_270 -> 90
                else -> 0
            }
            cameraRotationDeg = computeCameraUprightRotation(cameraSensorOrientation, cameraIsFrontFacing, displayRotDeg)
            cameraSourceBitDepth = if (supportsHlg10) 10 else 8
            cameraColorCurve = if (supportsHlg10) "HLG10" else "SDR"
            colorGradedOnPhone = false

            val useEgl = !useApv && !config.codec.equals("HEVC_10", ignoreCase = true)
            val cameraTargetSurface = if (useEgl) {
                val bridge = CameraEglColorBridge()
                val bridgeRes = bridge.start(
                    encoderSurface = encoderSurface,
                    width = preset.width,
                    height = preset.height,
                    inputIsHlg = supportsHlg10,
                    initialConfig = activeColorConfig,
                )
                if (bridgeRes.isSuccess) {
                    cameraEglBridge = bridge
                    colorGradedOnPhone = true
                    cameraColorCurve = if (supportsHlg10) "HLG10→LUT10b→8b" else "SDR→LUT→8b"
                    bridgeRes.getOrThrow()
                } else {
                    encoderSurface
                }
            } else {
                encoderSurface
            }

            val (ois, eis) = stabToFlags(config.stabilization, config.lensId)
            cameraState = CameraControlState(
                epoch = cameraEpoch.toLong(),
                activeLensId = config.lensId,
                presetId = preset.id,
                oisEnabled = ois,
                eisEnabled = eis,
                zoomRatio = config.zoom,
            )
            cameraFramesProduced = 0L
            cameraEncoderFramesProduced = 0L

            val cam = Camera2SessionController(
                context = this,
                clockCoordinator = clockCoordinator,
                onTelemetry = { tel ->
                    cameraFps = tel.measuredFps
                    cameraFramesProduced = tel.framesCaptured
                },
                onError = { err ->
                    currentVideoError = err
                    Log.e(TAG, "Camera2 error: $err")
                },
            )
            cameraController = cam
            cam.openAndStart(
                lensId = config.lensId,
                preset = preset,
                encoderSurf = cameraTargetSurface,
                previewSurf = attachedPreviewSurface?.takeIf { it.isValid && !cameraState.blackModeActive },
                state = cameraState,
                useHlg10IfSupported = supportsHlg10,
                onDynamicRangeResolved = { resolvedHlg10 ->
                    if (!resolvedHlg10 && supportsHlg10) {
                        cameraSourceBitDepth = 8
                        cameraColorCurve = if (colorGradedOnPhone) "SDR→LUT→8b" else "SDR"
                        cameraEglBridge?.setInputIsHlg(false)
                    }
                },
            )
            cameraEnabled.set(true)
            startCameraOrientationListener()
            cameraTxThread = Thread({ cameraNetworkLoop(client) }, "Voce-CameraTx").also {
                it.isDaemon = true
                it.start()
            }
            sendCameraNegotiate(client)
            Log.i(TAG, "CAMERA_TRACK_ON lens=${config.lensId} ${preset.width}x${preset.height}@${preset.fpsNum} ${config.bitrateMbps}M codec=${config.codec}")
            true
        } catch (t: Throwable) {
            currentVideoError = "Camera non disponibile: ${t.message}"
            Log.e(TAG, currentVideoError!!, t)
            stopCameraTrackInternal()
            false
        }
    }

    private fun stopCameraTrackInternal() {
        cameraEnabled.set(false)
        stopCameraOrientationListener()
        val current = Thread.currentThread()
        if (cameraTxThread !== current) runCatching { cameraTxThread?.join(300) }
        cameraTxThread = null
        synchronized(cameraTxLock) {
            cameraTxQueue.clear()
            cameraAwaitKey = false
        }
        runCatching { cameraController?.stop() }
        cameraController = null
        runCatching { cameraEglBridge?.close() }
        cameraEglBridge = null
        colorGradedOnPhone = false
        runCatching { cameraHevcEncoder?.releaseAll() }
        cameraHevcEncoder = null
        runCatching { apvEncoder?.releaseAll() }
        apvEncoder = null
    }

    private fun offerCameraAccessUnit(au: EncodedVideoAccessUnit) {
        if (!running.get() || !cameraEnabled.get()) return
        cameraEncoderFramesProduced++
        synchronized(cameraTxLock) {
            if (au.bytes.size > cameraMaxAuBytes) cameraMaxAuBytes = au.bytes.size
            if (cameraAwaitKey && !currentUseApv && !au.isKeyFrame) {
                cameraFramesDropped++
                return
            }
            if (au.isKeyFrame) {
                if (lastIdrRequestAtNs > 0L) {
                    lastIdrBlockMs = (System.nanoTime() - lastIdrRequestAtNs) / 1_000_000.0
                    lastIdrRequestAtNs = 0L
                }
                cameraAwaitKey = false
            }
            if (cameraTxQueue.offer(au)) return
            cameraFramesDropped += cameraTxQueue.size
            cameraTxQueue.clear()
            cameraAwaitKey = false
            if (currentUseApv || au.isKeyFrame) {
                cameraTxQueue.offer(au)
            } else {
                cameraFramesDropped++
                val nowNs = System.nanoTime()
                if (nowNs - cameraLastOverflowIdrNs >= 1_200_000_000L) {
                    cameraLastOverflowIdrNs = nowNs
                    cameraAwaitKey = true
                    cameraHevcEncoder?.requestKeyFrame()
                }
            }
        }
    }

    private fun cameraNetworkLoop(client: DtlsSrtpClient) {
        var bytesWindow = 0L
        var windowStartMs = System.currentTimeMillis()
        var lastDropSnapshot = cameraFramesDropped + cameraSendErrors
        var cleanWindows = 0
        var lastAdaptMs = 0L
        while (running.get() && cameraEnabled.get()) {
            val au = cameraTxQueue.poll(25, TimeUnit.MILLISECONDS) ?: continue
            val rtpTs90k = (au.captureNs * 90L) / 1_000_000L
            runCatching {
                if (currentUseApv) {
                    client.sendApvAccessUnit(cameraEpoch, au.frameId, au.captureNs, au.bytes, au.isKeyFrame, au.isHdrHlg10, rtpTs90k)
                    cameraFramesSent++
                    bytesWindow += au.bytes.size
                } else {
                    if (client.sendHevcAccessUnit(au.bytes, au.captureNs, rtpTs90k, isScreen = false)) {
                        cameraFramesSent++
                        bytesWindow += au.bytes.size
                    } else {
                        cameraSendErrors++
                        synchronized(cameraTxLock) { cameraAwaitKey = true }
                        cameraHevcEncoder?.requestKeyFrame()
                    }
                }
            }.onFailure {
                cameraSendErrors++
                synchronized(cameraTxLock) { cameraAwaitKey = true }
                cameraHevcEncoder?.requestKeyFrame()
            }

            val now = System.currentTimeMillis()
            val dt = now - windowStartMs
            if (dt >= 500L) {
                cameraKbps = (bytesWindow * 8.0) / dt
                bytesWindow = 0L
                windowStartMs = now
                if (!currentUseApv && now - lastAdaptMs >= 2000L) {
                    val curDrops = cameraFramesDropped + cameraSendErrors
                    if (curDrops > lastDropSnapshot) {
                        cleanWindows = 0
                        val reduced = (cameraActiveBitrateBps * 0.75).toInt().coerceAtLeast(4_000_000)
                        if (reduced < cameraActiveBitrateBps) {
                            cameraActiveBitrateBps = reduced
                            cameraHevcEncoder?.updateBitrate(reduced)
                        }
                    } else {
                        cleanWindows++
                        if (cleanWindows >= 5 && cameraActiveBitrateBps < cameraTargetBitrateBps) {
                            cleanWindows = 0
                            cameraActiveBitrateBps = (cameraActiveBitrateBps * 1.15).toInt().coerceAtMost(cameraTargetBitrateBps)
                            cameraHevcEncoder?.updateBitrate(cameraActiveBitrateBps)
                        }
                    }
                    lastDropSnapshot = curDrops
                    lastAdaptMs = now
                }
                pushMetricsSnapshot(client)
            }
        }
    }

    // ------------------------------------------------------------------
    // Pipeline Schermo (secondo encoder HW parallelo + NACK isolato)
    // ------------------------------------------------------------------

    private fun startScreenTrackInternal(resultCode: Int, data: Intent, config: ScreenLiveConfig, client: DtlsSrtpClient): Boolean {
        return try {
            client.resetVideoStreamState(isScreen = true)
            screenStreamId++
            screenEpoch++
            val (encW, encH, rotDeg, dpi) = computeScreenGeometry(config)
            val preset = buildScreenPreset(config, encW, encH)
            screenWidth = encW
            screenHeight = encH
            screenRotationDeg = rotDeg
            screenTargetBitrateBps = config.bitrateMbps * 1_000_000
            screenActiveBitrateBps = screenTargetBitrateBps

            val enc = HevcMain10SurfaceEncoder(
                clockCoordinator = clockCoordinator,
                onAccessUnit = { au -> offerScreenAccessUnit(au) },
                onError = { err ->
                    currentVideoError = err
                    Log.e(TAG, "HEVC screen encoder error: $err")
                },
            )
            screenHevcEncoder = enc
            val surf = enc.getOrCreateInputSurface()
            val encRes = enc.start(preset, preferSdr8Bit = true, overrideWidth = encW, overrideHeight = encH, isScreenMode = true)
            if (encRes.isFailure) throw encRes.exceptionOrNull()!!

            val sc = ScreenCaptureController(
                context = this,
                onResized = { newW, newH ->
                    if (!running.get() || !screenEnabled.get()) return@ScreenCaptureController
                    val (maxLong, maxShort) = activeScreenConfig.maxEdges
                    val (alW, alH) = ScreenPresets.computeAlignedScreenSize(newW, newH, maxLong, maxShort)
                    if (alW == screenWidth && alH == screenHeight) return@ScreenCaptureController
                    val (_, _, rDpi) = readDisplayMetrics()
                    val newRot = rDpi ushr 16
                    val newDpi = rDpi and 0xFFFF
                    screenEpoch++
                    screenStreamId++
                    screenWidth = alW
                    screenHeight = alH
                    screenRotationDeg = newRot
                    client.resetVideoStreamState(isScreen = true)
                    val p = buildScreenPreset(activeScreenConfig, alW, alH)
                    if (enc.start(p, preferSdr8Bit = true, overrideWidth = alW, overrideHeight = alH, isScreenMode = true).isSuccess) {
                        val nextSurf = enc.getOrCreateInputSurface()
                        screenController?.updateSurfaceAndSize(nextSurf, alW, alH, newDpi)
                        synchronized(screenTxLock) {
                            screenTxQueue.clear()
                            screenAwaitKey = true
                        }
                        sendScreenNegotiate(client, alW, alH, newRot, activeScreenConfig.fps)
                    }
                },
                onStopped = { reason ->
                    screenConsentState = "revoked"
                    currentVideoError = reason
                    client.sendControlJson("""{"type":"screen_consent_state","state":"revoked","detail":"$reason"}""")
                    stopScreenTrackInternal()
                    pushMetricsSnapshot(client)
                },
            )
            screenController = sc
            val scRes = sc.start(resultCode, data, surf, encW, encH, dpi)
            if (scRes.isFailure) throw scRes.exceptionOrNull()!!

            screenEnabled.set(true)
            screenConsentState = "live"
            screenTxThread = Thread({ screenNetworkLoop(client) }, "Voce-ScreenTx").also {
                it.isDaemon = true
                it.start()
            }
            sendScreenNegotiate(client, encW, encH, rotDeg, config.fps)
            client.sendControlJson(
                """{"type":"screen_consent_state","state":"live","detail":"Schermo attivo (${encW}x${encH}@${config.fps}fps SDR)",""" +
                    """"width":$encW,"height":$encH,"fps":${config.fps},"rotationDeg":$rotDeg}""",
            )
            Log.i(TAG, "SCREEN_TRACK_ON ${encW}x${encH}@${config.fps}fps ${config.bitrateMbps}M")
            true
        } catch (t: Throwable) {
            currentVideoError = "Schermo non avviato: ${t.message}"
            screenConsentState = "denied"
            Log.e(TAG, currentVideoError!!, t)
            client.sendControlJson("""{"type":"screen_consent_state","state":"denied","detail":"${t.message?.replace("\"", "'") ?: "errore"}"}""")
            stopScreenTrackInternal()
            false
        }
    }

    private fun stopScreenTrackInternal() {
        screenEnabled.set(false)
        val current = Thread.currentThread()
        if (screenTxThread !== current) runCatching { screenTxThread?.join(300) }
        screenTxThread = null
        synchronized(screenTxLock) {
            screenTxQueue.clear()
            screenAwaitKey = false
        }
        runCatching { screenController?.stop() }
        screenController = null
        runCatching { screenHevcEncoder?.releaseAll() }
        screenHevcEncoder = null
        screenFps = 0.0
        screenKbps = 0.0
    }

    private fun offerScreenAccessUnit(au: EncodedVideoAccessUnit) {
        if (!running.get() || !screenEnabled.get()) return
        synchronized(screenTxLock) {
            if (screenAwaitKey && !au.isKeyFrame) {
                screenFramesDropped++
                return
            }
            if (au.isKeyFrame) screenAwaitKey = false
            if (screenTxQueue.offer(au)) return
            screenFramesDropped += screenTxQueue.size
            screenTxQueue.clear()
            if (au.isKeyFrame) {
                screenTxQueue.offer(au)
            } else {
                screenFramesDropped++
                val nowNs = System.nanoTime()
                if (nowNs - screenLastOverflowIdrNs >= 1_200_000_000L) {
                    screenLastOverflowIdrNs = nowNs
                    screenAwaitKey = true
                    screenHevcEncoder?.requestKeyFrame()
                }
            }
        }
    }

    private fun screenNetworkLoop(client: DtlsSrtpClient) {
        var bytesWindow = 0L
        var framesWindow = 0L
        var windowStartMs = System.currentTimeMillis()
        while (running.get() && screenEnabled.get()) {
            val au = screenTxQueue.poll(25, TimeUnit.MILLISECONDS) ?: continue
            val rtpTs90k = (au.captureNs * 90L) / 1_000_000L
            runCatching {
                if (client.sendHevcAccessUnit(au.bytes, au.captureNs, rtpTs90k, isScreen = true)) {
                    screenFramesSent++
                    framesWindow++
                    bytesWindow += au.bytes.size
                } else {
                    screenSendErrors++
                    synchronized(screenTxLock) { screenAwaitKey = true }
                    screenHevcEncoder?.requestKeyFrame()
                }
            }.onFailure {
                screenSendErrors++
                synchronized(screenTxLock) { screenAwaitKey = true }
                screenHevcEncoder?.requestKeyFrame()
            }

            val now = System.currentTimeMillis()
            val dt = now - windowStartMs
            if (dt >= 500L) {
                screenKbps = (bytesWindow * 8.0) / dt
                screenFps = (framesWindow * 1000.0) / dt
                bytesWindow = 0L
                framesWindow = 0L
                windowStartMs = now
                pushMetricsSnapshot(client)
            }
        }
    }

    // ------------------------------------------------------------------
    // Thread dedicato Controllo RX + Heartbeat (latenza < 3 ms per NACK)
    // ------------------------------------------------------------------

    private fun controlLoop(client: DtlsSrtpClient) {
        var lastHbMs = 0L
        while (running.get()) {
            client.pollControlMessages()
            val now = System.currentTimeMillis()
            if (now - lastHbMs >= 1000L) {
                lastHbMs = now
                client.sendHeartbeat(
                    muted = muted.get(),
                    backend = if (audioEnabled.get()) lastBackendReport.verifiedBackend.label else "Video",
                    inferMs = if (audioEnabled.get()) inferStats.snapshot().p50Ms else 0.0,
                    wifiFreqMhz = lastWifiFreqMhz,
                    wifiStd = lastWifiStd,
                )
            }
            if (!client.isConnected() || client.msSinceLastAck() > NETWORK_TIMEOUT_MS) {
                Log.w(TAG, "Connessione PC persa o timeout 15 s: arresto cattura.")
                stopSession("Connessione con il PC persa (timeout 15 s).")
                return
            }
            try {
                Thread.sleep(2L)
            } catch (_: InterruptedException) {
                break
            }
        }
    }

    private fun handleControlMessage(client: DtlsSrtpClient, raw: String) {
        val obj = runCatching { JSONObject(raw) }.getOrNull() ?: return
        when (obj.optString("type")) {
            "wifi_offer" -> {
                val tid = obj.optString("tid", "")
                val sid = obj.optString("sid", "")
                if (tid.isNotEmpty()) {
                    client.sendControlJson("""{"type":"wifi_offer_reject","tid":"$tid","sid":"$sid","reason":"streaming_active"}""")
                }
            }
            "request_idr" -> {
                idrRequestsReceived++
                lastIdrRequestAtNs = System.nanoTime()
                when (obj.optString("stream", "all").lowercase(Locale.ROOT)) {
                    "screen" -> screenHevcEncoder?.requestKeyFrame()
                    "camera" -> cameraHevcEncoder?.requestKeyFrame()
                    else -> {
                        cameraHevcEncoder?.requestKeyFrame()
                        screenHevcEncoder?.requestKeyFrame()
                    }
                }
            }
            "clock_sync_req" -> {
                val t1 = obj.optLong("t1", 0L)
                val t2 = SystemClock.elapsedRealtimeNanos()
                val t3 = SystemClock.elapsedRealtimeNanos()
                client.sendControlJson("""{"type":"clock_sync_resp","t1":$t1,"t2":$t2,"t3":$t3}""")
            }
            "source_toggle" -> {
                val src = obj.optString("source", "").lowercase(Locale.ROOT)
                val enabled = obj.optBoolean("enabled", false)
                if (src in setOf("audio", "camera", "screen")) {
                    onRemoteSourceToggle?.invoke(src, enabled)
                }
            }
            "screen_config" -> {
                val payload = obj.optJSONObject("payload") ?: obj
                val cur = activeScreenConfig
                val cfg = ScreenLiveConfig(
                    resolution = if (payload.has("resolution")) payload.optString("resolution", cur.resolution) else cur.resolution,
                    fps = if (payload.has("fps")) payload.optInt("fps", cur.fps).let { if (it <= 30) 30 else 60 } else cur.fps,
                    bitrateMbps = if (payload.has("bitrateMbps")) payload.optInt("bitrateMbps", cur.bitrateMbps).coerceIn(4, 20) else cur.bitrateMbps,
                    orientation = if (payload.has("orientation")) payload.optString("orientation", cur.orientation) else cur.orientation,
                )
                onRemoteScreenConfig?.invoke(cfg)
                val ok = applyScreenConfigLive(cfg)
                client.sendControlJson("""{"type":"screen_config_ack","applied":$ok,"resolution":"${cfg.resolution}","fps":${cfg.fps},"bitrateMbps":${cfg.bitrateMbps}}""")
            }
            "camera_config" -> {
                val payload = obj.optJSONObject("payload") ?: obj
                val cur = activeCameraConfig
                val cfg = CameraLiveConfig(
                    lensId = if (payload.has("lensId")) payload.optString("lensId", cur.lensId) else cur.lensId,
                    width = if (payload.has("width")) payload.optInt("width", cur.width) else cur.width,
                    height = if (payload.has("height")) payload.optInt("height", cur.height) else cur.height,
                    fps = if (payload.has("fps")) payload.optInt("fps", cur.fps) else cur.fps,
                    bitrateMbps = if (payload.has("bitrateMbps")) payload.optInt("bitrateMbps", cur.bitrateMbps) else cur.bitrateMbps,
                    codec = if (payload.has("codec")) payload.optString("codec", cur.codec) else cur.codec,
                    stabilization = if (payload.has("stabilization")) payload.optString("stabilization", cur.stabilization) else cur.stabilization,
                    fullSensor = if (payload.has("fullSensor")) payload.optBoolean("fullSensor", cur.fullSensor) else cur.fullSensor,
                    aspectRatio = if (payload.has("aspectRatio")) payload.optString("aspectRatio", cur.aspectRatio) else cur.aspectRatio,
                    zoom = if (payload.has("zoom")) payload.optDouble("zoom", cur.zoom.toDouble()).toFloat() else cur.zoom,
                )
                onRemoteCameraConfig?.invoke(cfg)
                val ok = applyCameraConfigLive(cfg)
                client.sendControlJson("""{"type":"camera_cmd_ack","id":"cfg","prop":"camera_config","accepted":true,"applied":$ok}""")
            }
            "audio_config" -> {
                val payload = obj.optJSONObject("payload") ?: obj
                if (payload.has("muted")) setMuted(payload.optBoolean("muted"))
                if (payload.has("gainDb")) setGainDb(payload.optDouble("gainDb", 0.0).toFloat())
                if (payload.has("gateEnabled")) procConfig = procConfig.copy(gateEnabled = payload.optBoolean("gateEnabled"))
                if (payload.has("highPassEnabled")) procConfig = procConfig.copy(highPassEnabled = payload.optBoolean("highPassEnabled"))
                if (payload.has("compressorEnabled")) procConfig = procConfig.copy(compressorEnabled = payload.optBoolean("compressorEnabled"))
            }
            "camera_cmd" -> {
                val id = obj.optString("id", "cmd")
                val prop = obj.optString("prop", "")
                if (prop.isEmpty()) return
                if (prop == "mute") {
                    setMuted(obj.optBoolean("value", false))
                    client.sendControlJson("""{"type":"camera_cmd_ack","id":"$id","prop":"mute","accepted":true,"applied":true}""")
                    return
                }
                val ctrl = cameraController
                if (ctrl == null) {
                    client.sendControlJson("""{"type":"camera_cmd_ack","id":"$id","prop":"$prop","accepted":false,"applied":false,"errorCode":"CAMERA_INACTIVE"}""")
                    return
                }
                val nowMs = System.currentTimeMillis()
                val expMs = obj.optLong("expMs", nowMs + 3000L)
                val epoch = obj.optLong("epoch", cameraState.epoch)
                val cmd: CameraCommand? = when (prop) {
                    "torch" -> CameraCommand.SetTorch(id, epoch, expMs, obj.optBoolean("value", false))
                    "videoPaused" -> CameraCommand.SetVideoPaused(id, epoch, expMs, obj.optBoolean("value", false))
                    "blackMode" -> CameraCommand.SetBlackMode(id, epoch, expMs, obj.optBoolean("value", false))
                    "zoom" -> CameraCommand.SetZoom(id, epoch, expMs, obj.optDouble("value", 1.0).toFloat())
                    "resetFov" -> CameraCommand.SetZoom(id, epoch, expMs, 1.0f)
                    "stabilization" -> {
                        val v = obj.optString("value", "OIS Only")
                        val (ois, eis) = stabToFlags(v, activeCameraConfig.lensId)
                        CameraCommand.SetStabilization(id, epoch, expMs, ois, eis)
                    }
                    "lens" -> {
                        val reqLens = obj.optString("value", activeCameraConfig.lensId)
                        val applied = applyCameraConfigLive(activeCameraConfig.copy(lensId = reqLens))
                        client.sendControlJson("""{"type":"camera_cmd_ack","id":"$id","prop":"lens","accepted":true,"applied":$applied,"lens":"${activeCameraConfig.lensId}"}""")
                        return
                    }
                    "preset" -> {
                        val reqPreset = obj.optString("value", "")
                        val nextCfg = when {
                            reqPreset.contains("4k30", true) -> activeCameraConfig.copy(width = 3840, height = 2160, fps = 30, bitrateMbps = 24)
                            reqPreset.contains("4k60", true) -> activeCameraConfig.copy(width = 3840, height = 2160, fps = 60, bitrateMbps = 35)
                            reqPreset.contains("uhd_30", true) -> activeCameraConfig.copy(width = 3840, height = 2160, fps = 30, codec = "APV")
                            reqPreset.contains("studio_60", true) -> activeCameraConfig.copy(width = 1920, height = 1080, fps = 60, codec = "APV")
                            else -> activeCameraConfig.copy(width = 1920, height = 1080, fps = 60, bitrateMbps = 16)
                        }
                        val applied = applyCameraConfigLive(nextCfg)
                        client.sendControlJson("""{"type":"camera_cmd_ack","id":"$id","prop":"preset","accepted":true,"applied":$applied}""")
                        return
                    }
                    else -> null
                }
                if (cmd == null) {
                    client.sendControlJson("""{"type":"camera_cmd_ack","id":"$id","prop":"$prop","accepted":false,"applied":false,"errorCode":"UNSUPPORTED"}""")
                    return
                }
                val res = CameraControlReducer.reduce(cameraState, cmd, nowMs)
                var applied = false
                if (res.accepted) {
                    cameraState = res.newState
                    applied = ctrl.applyState(cameraState)
                }
                client.sendControlJson("""{"type":"camera_cmd_ack","id":"$id","prop":"$prop","accepted":${res.accepted},"applied":$applied}""")
            }
            "color_config" -> {
                val payload = obj.optJSONObject("payload") ?: obj
                val cur = activeColorConfig
                val lutId = if (payload.has("lutId")) payload.optString("lutId", cur.lutId) else cur.lutId
                val intensity = if (payload.has("intensity")) payload.optDouble("intensity", cur.intensity.toDouble()).toFloat().coerceIn(0f, 1f) else cur.intensity
                val exposureEv = if (payload.has("exposureEv")) payload.optDouble("exposureEv", cur.exposureEv.toDouble()).toFloat().coerceIn(-3f, 3f) else cur.exposureEv
                val saturation = if (payload.has("saturation")) payload.optDouble("saturation", cur.saturation.toDouble()).toFloat().coerceIn(0f, 2f) else cur.saturation
                val bypass = if (payload.has("bypass")) payload.optBoolean("bypass", cur.bypass) else cur.bypass
                activeColorConfig = cur.copy(lutId = lutId, intensity = intensity, exposureEv = exposureEv, saturation = saturation, bypass = bypass)
                val supported = lutId in CubeLut3D.BUILT_IN_LOOKS
                val bridge = cameraEglBridge
                val applied = bridge != null && supported
                if (applied) bridge!!.updateGrade(activeColorConfig)
                client.sendControlJson("""{"type":"color_cmd_ack","lutId":"$lutId","accepted":$supported,"applied":$applied,"onPhone":$colorGradedOnPhone}""")
            }
            "screen_stop_req" -> stopScreenTrackLive()
            "stop" -> stopSession("Sessione terminata dal PC.")
        }
    }

    // ------------------------------------------------------------------
    // Helpers di negoziazione, geometria, metriche e lifecycle
    // ------------------------------------------------------------------

    private fun sendCameraNegotiate(client: DtlsSrtpClient) {
        val cfg = activeCameraConfig
        val encName = cameraHevcEncoder?.activeCodecName ?: apvEncoder?.let { "c2.qti.apv.encoder" } ?: "—"
        val encHw = cameraHevcEncoder?.activeIsHardwareAccelerated ?: (apvEncoder != null)
        val rpProfile = if (currentUseApv) "apv_422_10" else if (colorGradedOnPhone || cameraSourceBitDepth < 10) "hevc_main" else "hevc_main10"
        val rpBitDepth = if (currentUseApv) 10 else if (colorGradedOnPhone) 8 else cameraSourceBitDepth
        val colorMatrix = if (!colorGradedOnPhone && cameraColorCurve == "HLG10") "bt2020" else "bt709"
        val colorTransfer = if (!colorGradedOnPhone && cameraColorCurve == "HLG10") "hlg" else "sdr"
        val encProf = cameraHevcEncoder?.activeProfileLabel ?: rpProfile
        client.sendControlJson(
            """{"type":"session_negotiate","streamRole":"camera","cameraActive":${cameraEnabled.get()},"screenActive":${screenEnabled.get()},""" +
                """"audioCodec":"${if (audioEnabled.get()) "OPUS" else "NONE"}","audioChannels":${opusEncoder?.channels ?: 1},""" +
                """"opusLookaheadSamples":${opusEncoder?.lookaheadSamples ?: 0},""" +
                """"videoCodec":"${if (currentUseApv) "APV" else "HEVC"}","videoSource":"CAMERA","streamId":$cameraStreamId,""" +
                """"generation":$cameraEpoch,"width":${cameraWidth.takeIf { it > 0 } ?: cfg.width},"height":${cameraHeight.takeIf { it > 0 } ?: cfg.height},""" +
                """"rotationDeg":$cameraRotationDeg,"fpsNum":${cfg.fps},"fpsDen":1,""" +
                """"colorRange":"limited","colorMatrix":"$colorMatrix","colorTransfer":"$colorTransfer",""" +
                """"videoProfile":"$rpProfile","bitDepth":$rpBitDepth,"preset":"${cfg.resolutionLabel}_${cfg.fps}",""" +
                """"audioSource":"${if (audioEnabled.get()) "mic" else "none"}","timestampDomain":"monotonic-shared",""" +
                """"colorGradedOnPhone":$colorGradedOnPhone,"cameraSourceBitDepth":$cameraSourceBitDepth,""" +
                """"cameraColorCurve":"$cameraColorCurve","encoderName":"$encName","encoderHw":$encHw,"encoderProfile":"$encProf"}""",
        )
    }

    private fun sendScreenNegotiate(client: DtlsSrtpClient, w: Int, h: Int, rotDeg: Int, fps: Int) {
        client.sendControlJson(
            """{"type":"session_negotiate","streamRole":"screen","cameraActive":${cameraEnabled.get()},"screenActive":${screenEnabled.get()},""" +
                """"audioCodec":"${if (audioEnabled.get()) "OPUS" else "NONE"}","audioChannels":${opusEncoder?.channels ?: 1},""" +
                """"opusLookaheadSamples":${opusEncoder?.lookaheadSamples ?: 0},""" +
                """"videoCodec":"HEVC","videoSource":"SCREEN","streamId":$screenStreamId,"generation":$screenEpoch,""" +
                """"width":$w,"height":$h,"rotationDeg":$rotDeg,"fpsNum":$fps,"fpsDen":1,""" +
                """"colorRange":"limited","colorMatrix":"bt709","colorTransfer":"sdr",""" +
                """"videoProfile":"hevc_main","bitDepth":8,"preset":"${activeScreenConfig.presetId}",""" +
                """"audioSource":"${if (audioEnabled.get()) "mic" else "none"}","timestampDomain":"monotonic-shared"}""",
        )
    }

    private fun pushMetricsSnapshot(client: DtlsSrtpClient) {
        val camOn = cameraEnabled.get()
        val scrOn = screenEnabled.get()
        val audOn = audioEnabled.get()
        val encName = cameraHevcEncoder?.activeCodecName ?: screenHevcEncoder?.activeCodecName ?: apvEncoder?.let { "c2.qti.apv.encoder" } ?: "—"
        val encHw = cameraHevcEncoder?.activeIsHardwareAccelerated ?: screenHevcEncoder?.activeIsHardwareAccelerated ?: (apvEncoder != null)
        val encProf = cameraHevcEncoder?.activeProfileLabel ?: screenHevcEncoder?.activeProfileLabel ?: "—"

        val now = System.currentTimeMillis()
        if (now - lastVideoStatsLogMs >= 2000L) {
            lastVideoStatsLogMs = now
            Log.i(
                TAG,
                "MULTI_STATS aud=%b cam=%b(%.1ffps %.0fkbps tx=%d drop=%d) scr=%b(%.1ffps %.0fkbps tx=%d drop=%d) retx=%d enc=%s hw=%b".format(
                    Locale.US,
                    audOn,
                    camOn, cameraFps, cameraKbps, cameraFramesSent, cameraFramesDropped,
                    scrOn, screenFps, screenKbps, screenFramesSent, screenFramesDropped,
                    client.videoPacketsRetransmittedTotal,
                    encName, encHw,
                ),
            )
        }
        client.sendControlJson(
            """{"type":"video_telemetry","camFrames":$cameraFramesProduced,"encFrames":$cameraEncoderFramesProduced,""" +
                """"txFrames":$cameraFramesSent,"txPackets":${client.videoPacketsSentTotal},""" +
                """"screenTxFrames":$screenFramesSent,"screenTxPackets":${client.screenPacketsSentTotal},""" +
                """"retxPackets":${client.videoPacketsRetransmittedTotal},""" +
                """"eglFrames":${cameraEglBridge?.framesRenderedCount() ?: 0L},""" +
                """"encoderName":"$encName","encoderHw":$encHw,"encoderProfile":"$encProf"}""",
        )
        val codecLbl = when {
            camOn && scrOn -> "CAM + SCHERMO"
            scrOn -> "HEVC SDR (Schermo)"
            camOn && currentUseApv -> "APV 4:2:2 10b"
            camOn -> if (activeCameraConfig.codec == "HEVC_10") "HEVC Main 10" else "HEVC Main 8b HW"
            else -> "—"
        }
        _metrics.update { prev ->
            prev.copy(
                audioActive = audOn,
                cameraActive = camOn,
                screenActive = scrOn,
                videoActive = camOn || scrOn,
                videoCodecLabel = codecLbl,
                videoFps = cameraFps,
                videoKbps = cameraKbps,
                videoFramesSent = cameraFramesSent,
                videoFramesDropped = cameraFramesDropped,
                videoSendErrors = cameraSendErrors,
                videoMaxAuBytes = cameraMaxAuBytes,
                screenFps = screenFps,
                screenKbps = screenKbps,
                screenFramesSent = screenFramesSent,
                screenFramesDropped = screenFramesDropped,
                screenWidth = screenWidth,
                screenHeight = screenHeight,
                videoRetransmittedPackets = client.videoPacketsRetransmittedTotal,
                idrRequestsReceived = idrRequestsReceived,
                lastIdrBlockMs = lastIdrBlockMs,
                activeLensId = activeCameraConfig.lensId,
                activeVideoSource = when {
                    camOn && scrOn -> "DUAL"
                    scrOn -> "SCREEN"
                    camOn -> "CAMERA"
                    else -> "NONE"
                },
                screenConsentState = screenConsentState,
                videoWidth = if (camOn) cameraWidth else screenWidth,
                videoHeight = if (camOn) cameraHeight else screenHeight,
                videoRotationDeg = if (camOn) cameraRotationDeg else screenRotationDeg,
                encoderName = encName,
                encoderHw = encHw,
                encoderProfile = encProf,
                cameraSourceBitDepth = cameraSourceBitDepth,
                cameraColorCurve = cameraColorCurve,
                cameraFramesProduced = cameraFramesProduced,
                encoderFramesProduced = cameraEncoderFramesProduced,
                videoError = currentVideoError,
                isRunning = running.get(),
                isMuted = muted.get(),
            )
        }
    }

    private fun clampCameraConfig(config: CameraLiveConfig): CameraLiveConfig {
        val lens = cachedLenses.firstOrNull { it.cameraId == config.lensId } ?: cachedLenses.firstOrNull()
        return VideoCapabilityFilter.clampConfig(config, lens)
    }

    private fun stabToFlags(mode: String, lensId: String): Pair<Boolean, Boolean> {
        val lens = cachedLenses.firstOrNull { it.cameraId == lensId }
        val hasOis = lens?.hasOis ?: (lensId != "3" && lensId != "1")
        return when (mode) {
            "OFF", "Tripod / Studio" -> false to false
            "EIS Only" -> false to true
            "Hybrid" -> hasOis to true
            else -> hasOis to false
        }
    }

    private fun buildCameraPreset(cfg: CameraLiveConfig, useApv: Boolean): VideoPreset {
        if (useApv) {
            return BuiltInApvPresets.ALL.firstOrNull { it.width == cfg.width && it.fpsNum == cfg.fps }
                ?: BuiltInApvPresets.STUDIO_60
        }
        val color = if (cfg.codec.equals("HEVC_10", ignoreCase = true)) {
            VideoColorSource.HLG10_BT2020
        } else {
            VideoColorSource.SDR_REC709
        }
        return VideoPreset(
            id = "cam_${cfg.resolutionLabel}_${cfg.fps}",
            nameIt = "Camera ${cfg.summaryShort}",
            width = cfg.width,
            height = cfg.height,
            fpsNum = cfg.fps,
            fpsDen = 1,
            usageIt = cfg.summaryShort,
            defaultLookId = "neutra",
            targetBitrateBps = cfg.bitrateMbps * 1_000_000,
            requiresBandwidthCheck = cfg.width >= 3840,
            colorSource = color,
        )
    }

    private fun buildScreenPreset(cfg: ScreenLiveConfig, encW: Int, encH: Int): VideoPreset =
        VideoPreset(
            id = cfg.presetId,
            nameIt = "Schermo ${cfg.summaryShort}",
            width = encW,
            height = encH,
            fpsNum = cfg.fps,
            fpsDen = 1,
            usageIt = cfg.summaryShort,
            defaultLookId = "neutra",
            targetBitrateBps = cfg.bitrateMbps * 1_000_000,
            requiresBandwidthCheck = false,
            colorSource = VideoColorSource.SDR_REC709,
        )

    private data class ScreenGeometry(val width: Int, val height: Int, val rotationDeg: Int, val dpi: Int)

    private fun computeScreenGeometry(cfg: ScreenLiveConfig): ScreenGeometry {
        val (dispW, dispH, rotAndDpi) = readDisplayMetrics()
        val rotDeg = rotAndDpi ushr 16
        val dpi = rotAndDpi and 0xFFFF
        val (baseW, baseH) = when (cfg.orientation) {
            "Verticale" -> minOf(dispW, dispH) to maxOf(dispW, dispH)
            "Orizzontale" -> maxOf(dispW, dispH) to minOf(dispW, dispH)
            else -> dispW to dispH
        }
        val (maxLong, maxShort) = cfg.maxEdges
        val (encW, encH) = ScreenPresets.computeAlignedScreenSize(baseW, baseH, maxLong, maxShort)
        return ScreenGeometry(encW, encH, rotDeg, dpi)
    }

    private fun currentDisplayRotation(): Int = runCatching {
        getSystemService(DisplayManager::class.java)
            ?.getDisplay(Display.DEFAULT_DISPLAY)
            ?.rotation ?: Surface.ROTATION_0
    }.getOrDefault(Surface.ROTATION_0)

    private fun readDisplayMetrics(): Triple<Int, Int, Int> {
        val wm = getSystemService(WindowManager::class.java)
        val bounds = wm.currentWindowMetrics.bounds
        val dpi = resources.displayMetrics.densityDpi
        val rot = when (currentDisplayRotation()) {
            Surface.ROTATION_90 -> 90
            Surface.ROTATION_180 -> 180
            Surface.ROTATION_270 -> 270
            else -> 0
        }
        return Triple(bounds.width(), bounds.height(), rot.shl(16) or dpi)
    }

    private fun startCameraOrientationListener() {
        stopCameraOrientationListener()
        val listener = object : OrientationEventListener(this) {
            override fun onOrientationChanged(orientation: Int) {
                if (orientation == ORIENTATION_UNKNOWN || !cameraEnabled.get()) return
                val snappedDev = when {
                    orientation in 340..359 || orientation in 0..20 -> 0
                    orientation in 70..110 -> 90
                    orientation in 160..200 -> 180
                    orientation in 250..290 -> 270
                    else -> return
                }
                val upright = computeCameraUprightRotation(cameraSensorOrientation, cameraIsFrontFacing, snappedDev)
                if (upright != cameraRotationDeg) {
                    cameraRotationDeg = upright
                    dtlsClient?.sendControlJson("""{"type":"video_rotation","rotationDeg":$upright,"source":"CAMERA"}""")
                }
            }
        }
        if (listener.canDetectOrientation()) {
            listener.enable()
            orientationListener = listener
        }
    }

    private fun stopCameraOrientationListener() {
        runCatching { orientationListener?.disable() }
        orientationListener = null
    }

    private fun promoteForegroundService(audio: Boolean, camera: Boolean, screen: Boolean) {
        fgsUpdateLock.lock()
        try {
            var type = 0
            if (audio) type = type or ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE
            if (camera) type = type or ServiceInfo.FOREGROUND_SERVICE_TYPE_CAMERA
            if (screen) type = type or ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION
            if (type == 0) type = ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE

            val active = buildList {
                if (camera) add("Cam")
                if (screen) add("Schermo")
                if (audio) add("Audio")
            }.joinToString("+").ifEmpty { "Pronto" }
            startForeground(NOTIF_ID, buildNotification("In diretta ($active) • $lastPcName"), type)
        } finally {
            fgsUpdateLock.unlock()
        }
    }

    private fun resetAllCounters() {
        cameraFramesSent = 0L
        cameraFramesDropped = 0L
        cameraSendErrors = 0L
        cameraMaxAuBytes = 0
        cameraFramesProduced = 0L
        cameraEncoderFramesProduced = 0L
        cameraFps = 0.0
        cameraKbps = 0.0
        screenFramesSent = 0L
        screenFramesDropped = 0L
        screenSendErrors = 0L
        screenFps = 0.0
        screenKbps = 0.0
        screenConsentState = "idle"
        idrRequestsReceived = 0L
        lastIdrRequestAtNs = 0L
        lastIdrBlockMs = 0.0
        currentVideoError = null
    }

    fun attachPreviewSurface(surface: Surface?) {
        attachedPreviewSurface = surface
        cameraController?.let { ctrl ->
            if (!cameraState.blackModeActive) ctrl.applyState(cameraState)
        }
    }

    fun setBlackout(enabled: Boolean) {
        cameraState = cameraState.copy(blackModeActive = enabled)
        cameraController?.applyState(cameraState)
    }

    fun setMuted(value: Boolean) {
        val prev = muted.getAndSet(value)
        captureEngine?.setMuted(value)
        procConfig = procConfig.copy(muted = value)
        if (value) {
            clearAudioTxQueue()
            processingPipeline.waveformRing.clear()
        } else if (prev) {
            pendingMarkerAfterUnmute = true
        }
        _metrics.update { it.copy(isMuted = value) }
    }

    fun setGainDb(gainDb: Float) {
        procConfig = procConfig.copy(gainDb = gainDb.coerceIn(-12f, 24f))
    }

    fun setDspFlags(highPass: Boolean, gate: Boolean, compressor: Boolean) {
        procConfig = procConfig.copy(highPassEnabled = highPass, gateEnabled = gate, compressorEnabled = compressor)
    }

    fun setCompareOriginal(original: Boolean) {
        compareOriginal = original
    }

    fun clearClipHold() {
        _metrics.update { it.copy(meter = it.meter.copy(clipping = false)) }
    }

    fun stopSession(errorReason: String?) {
        val wasRunning = running.getAndSet(false)
        stopAudioTrackInternal()
        stopCameraTrackInternal()
        stopScreenTrackInternal()

        val current = Thread.currentThread()
        if (controlRxThread !== current) runCatching { controlRxThread?.join(350) }
        controlRxThread = null

        dtlsClient?.onControlMessage = null
        runCatching { dtlsClient?.close() }
        dtlsClient = null

        releaseLocks()
        _metrics.update {
            it.copy(
                isRunning = false,
                audioActive = false,
                cameraActive = false,
                screenActive = false,
                videoActive = false,
                meter = AudioMeterState.SILENT,
                waveformMin = FloatArray(WAVEFORM_COLS),
                waveformMax = FloatArray(WAVEFORM_COLS),
                errorMessage = errorReason,
            )
        }
        stopForeground(STOP_FOREGROUND_REMOVE)
        if (wasRunning || errorReason != null) {
            val cb = onSessionEnded
            onSessionEnded = null
            cb?.invoke(errorReason)
        }
    }

    private fun clearAudioTxQueue() {
        while (true) {
            val f = audioTxQueue.poll() ?: break
            audioTxPool.offer(f)
        }
    }

    private fun acquireLocks(useWifiLock: Boolean, useWakeLock: Boolean) {
        if (useWakeLock) {
            val pm = getSystemService(PowerManager::class.java)
            wakeLock = pm?.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "voce:audio_session")?.apply {
                setReferenceCounted(false)
                acquire(60 * 60 * 1000L)
            }
        }
        if (useWifiLock) {
            val wm = getSystemService(WifiManager::class.java)
            @Suppress("DEPRECATION")
            wifiLock = wm?.createWifiLock(WifiManager.WIFI_MODE_FULL_LOW_LATENCY, "voce:wifi_ll")?.apply {
                setReferenceCounted(false)
                acquire()
            }
        }
    }

    private fun releaseLocks() {
        runCatching { if (wakeLock?.isHeld == true) wakeLock?.release() }
        wakeLock = null
        runCatching { if (wifiLock?.isHeld == true) wifiLock?.release() }
        wifiLock = null
    }

    private fun createNotificationChannel() {
        val mgr = getSystemService(NotificationManager::class.java)
        val ch = NotificationChannel(
            CHANNEL_ID,
            getString(R.string.notif_channel_name),
            NotificationManager.IMPORTANCE_LOW,
        ).apply {
            description = getString(R.string.notif_channel_desc)
            setShowBadge(false)
        }
        mgr?.createNotificationChannel(ch)
    }

    private fun buildNotification(text: String): Notification {
        val openIntent = PendingIntent.getActivity(
            this, 0,
            Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        val muteIntent = PendingIntent.getService(
            this, 1,
            Intent(this, VoceAudioService::class.java).setAction(ACTION_TOGGLE_MUTE),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        val stopIntent = PendingIntent.getService(
            this, 2,
            Intent(this, VoceAudioService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        val muteLabel = if (muted.get()) "Riattiva" else "Muto"
        return Notification.Builder(this, CHANNEL_ID)
            .setSmallIcon(android.R.drawable.ic_btn_speak_now)
            .setContentTitle("VOCE Studio")
            .setContentText(text)
            .setContentIntent(openIntent)
            .setOngoing(true)
            .addAction(Notification.Action.Builder(null, muteLabel, muteIntent).build())
            .addAction(Notification.Action.Builder(null, "Termina", stopIntent).build())
            .build()
    }

    override fun onDestroy() {
        stopSession(null)
        super.onDestroy()
    }
}
