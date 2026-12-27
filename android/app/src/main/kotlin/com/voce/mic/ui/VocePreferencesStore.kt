// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.ui

import android.content.Context
import android.content.SharedPreferences
import com.voce.mic.camera.CameraLiveConfig
import com.voce.mic.camera.ScreenLiveConfig
import com.voce.mic.inference.BackendMode

/**
 * Snapshot persistente delle preferenze utente Android salvate automaticamente
 * tra una sessione e l'altra.
 */
data class VoceUserPreferences(
    // Sorgenti attive (stile OBS)
    val cameraEnabled: Boolean = true,
    val screenEnabled: Boolean = false,
    val micEnabled: Boolean = true,
    // Video (Camera)
    val cameraConfig: CameraLiveConfig = CameraLiveConfig(),
    // Schermo (Live)
    val screenConfig: ScreenLiveConfig = ScreenLiveConfig(),
    // Audio & IA
    val gainDb: Float = 0f,
    val backendMode: BackendMode = BackendMode.AUTO,
    val modelAsset: String = "models/rnnoise_fp16.tflite",
    val highPassEnabled: Boolean = true,
    val gateEnabled: Boolean = false,
    val compressorEnabled: Boolean = false,
    val compareOriginal: Boolean = false,
    // Dispositivi & Connessione
    val autoConnectOnLaunch: Boolean = true,
    val autoReconnectOnDrop: Boolean = true,
    val transportPref: AndroidTransportPref = AndroidTransportPref.AUTO,
    val useLowLatencyWifiLock: Boolean = true,
    val usePartialWakeLock: Boolean = true,
    val lastConnectedPeerId: String = "",
)

/**
 * Persistenza locale delle preferenze utente su SharedPreferences (con backend
 * in-memory opzionale per unit test JVM).
 */
class VocePreferencesStore private constructor(
    private val prefs: SharedPreferences?,
    private val memory: MutableMap<String, Any>?,
) {
    constructor(context: Context) : this(
        context.applicationContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE),
        null,
    )

    companion object {
        private const val PREFS_NAME = "voce_user_prefs"

        fun createInMemory(): VocePreferencesStore = VocePreferencesStore(null, mutableMapOf())
    }

    fun load(): VoceUserPreferences {
        val backendName = getString("backendMode", BackendMode.AUTO.name)
        val backend = runCatching { BackendMode.valueOf(backendName) }.getOrDefault(BackendMode.AUTO)
        val trName = getString("transportPref", AndroidTransportPref.AUTO.name)
        val tr = runCatching { AndroidTransportPref.valueOf(trName) }.getOrDefault(AndroidTransportPref.AUTO)

        return VoceUserPreferences(
            cameraEnabled = getBoolean("cameraEnabled", true),
            screenEnabled = getBoolean("screenEnabled", false),
            micEnabled = getBoolean("micEnabled", true),
            cameraConfig = CameraLiveConfig(
                lensId = getString("cam_lensId", "0"),
                width = getInt("cam_width", 1920),
                height = getInt("cam_height", 1080),
                fps = getInt("cam_fps", 60),
                bitrateMbps = getInt("cam_bitrateMbps", 16).coerceIn(4, 45),
                codec = getString("cam_codec", "HEVC_8"),
                stabilization = getString("cam_stab", "OIS Only"),
                fullSensor = getBoolean("cam_fullSensor", true),
                aspectRatio = getString("cam_aspect", "Full Sensor / Open Gate"),
                zoom = getFloat("cam_zoom", 1.0f).coerceIn(0.6f, 5.0f),
            ),
            screenConfig = ScreenLiveConfig(
                resolution = getString("scr_resolution", "1080p"),
                fps = getInt("scr_fps", 60).let { if (it <= 30) 30 else 60 },
                bitrateMbps = getInt("scr_bitrateMbps", 10).coerceIn(4, 20),
                orientation = getString("scr_orientation", "Auto"),
            ),
            gainDb = getFloat("gainDb", 0f).coerceIn(-12f, 24f),
            backendMode = backend,
            modelAsset = getString("modelAsset", "models/rnnoise_fp16.tflite"),
            highPassEnabled = getBoolean("highPassEnabled", true),
            gateEnabled = getBoolean("gateEnabled", false),
            compressorEnabled = getBoolean("compressorEnabled", false),
            compareOriginal = getBoolean("compareOriginal", false),
            autoConnectOnLaunch = getBoolean("autoConnectOnLaunch", true),
            autoReconnectOnDrop = getBoolean("autoReconnectOnDrop", true),
            transportPref = tr,
            useLowLatencyWifiLock = getBoolean("useLowLatencyWifiLock", true),
            usePartialWakeLock = getBoolean("usePartialWakeLock", true),
            lastConnectedPeerId = getString("lastConnectedPeerId", ""),
        )
    }

    fun save(p: VoceUserPreferences) {
        if (prefs != null) {
            prefs.edit()
                .putBoolean("cameraEnabled", p.cameraEnabled)
                .putBoolean("screenEnabled", p.screenEnabled)
                .putBoolean("micEnabled", p.micEnabled)
                .putString("cam_lensId", p.cameraConfig.lensId)
                .putInt("cam_width", p.cameraConfig.width)
                .putInt("cam_height", p.cameraConfig.height)
                .putInt("cam_fps", p.cameraConfig.fps)
                .putInt("cam_bitrateMbps", p.cameraConfig.bitrateMbps)
                .putString("cam_codec", p.cameraConfig.codec)
                .putString("cam_stab", p.cameraConfig.stabilization)
                .putBoolean("cam_fullSensor", p.cameraConfig.fullSensor)
                .putString("cam_aspect", p.cameraConfig.aspectRatio)
                .putFloat("cam_zoom", p.cameraConfig.zoom)
                .putString("scr_resolution", p.screenConfig.resolution)
                .putInt("scr_fps", p.screenConfig.fps)
                .putInt("scr_bitrateMbps", p.screenConfig.bitrateMbps)
                .putString("scr_orientation", p.screenConfig.orientation)
                .putFloat("gainDb", p.gainDb)
                .putString("backendMode", p.backendMode.name)
                .putString("modelAsset", p.modelAsset)
                .putBoolean("highPassEnabled", p.highPassEnabled)
                .putBoolean("gateEnabled", p.gateEnabled)
                .putBoolean("compressorEnabled", p.compressorEnabled)
                .putBoolean("compareOriginal", p.compareOriginal)
                .putBoolean("autoConnectOnLaunch", p.autoConnectOnLaunch)
                .putBoolean("autoReconnectOnDrop", p.autoReconnectOnDrop)
                .putString("transportPref", p.transportPref.name)
                .putBoolean("useLowLatencyWifiLock", p.useLowLatencyWifiLock)
                .putBoolean("usePartialWakeLock", p.usePartialWakeLock)
                .putString("lastConnectedPeerId", p.lastConnectedPeerId)
                .apply()
        } else if (memory != null) {
            memory["cameraEnabled"] = p.cameraEnabled
            memory["screenEnabled"] = p.screenEnabled
            memory["micEnabled"] = p.micEnabled
            memory["cam_lensId"] = p.cameraConfig.lensId
            memory["cam_width"] = p.cameraConfig.width
            memory["cam_height"] = p.cameraConfig.height
            memory["cam_fps"] = p.cameraConfig.fps
            memory["cam_bitrateMbps"] = p.cameraConfig.bitrateMbps
            memory["cam_codec"] = p.cameraConfig.codec
            memory["cam_stab"] = p.cameraConfig.stabilization
            memory["cam_fullSensor"] = p.cameraConfig.fullSensor
            memory["cam_aspect"] = p.cameraConfig.aspectRatio
            memory["cam_zoom"] = p.cameraConfig.zoom
            memory["scr_resolution"] = p.screenConfig.resolution
            memory["scr_fps"] = p.screenConfig.fps
            memory["scr_bitrateMbps"] = p.screenConfig.bitrateMbps
            memory["scr_orientation"] = p.screenConfig.orientation
            memory["gainDb"] = p.gainDb
            memory["backendMode"] = p.backendMode.name
            memory["modelAsset"] = p.modelAsset
            memory["highPassEnabled"] = p.highPassEnabled
            memory["gateEnabled"] = p.gateEnabled
            memory["compressorEnabled"] = p.compressorEnabled
            memory["compareOriginal"] = p.compareOriginal
            memory["autoConnectOnLaunch"] = p.autoConnectOnLaunch
            memory["autoReconnectOnDrop"] = p.autoReconnectOnDrop
            memory["transportPref"] = p.transportPref.name
            memory["useLowLatencyWifiLock"] = p.useLowLatencyWifiLock
            memory["usePartialWakeLock"] = p.usePartialWakeLock
            memory["lastConnectedPeerId"] = p.lastConnectedPeerId
        }
    }

    private fun getBoolean(key: String, def: Boolean): Boolean =
        prefs?.getBoolean(key, def) ?: (memory?.get(key) as? Boolean) ?: def

    private fun getInt(key: String, def: Int): Int =
        prefs?.getInt(key, def) ?: (memory?.get(key) as? Int) ?: def

    private fun getFloat(key: String, def: Float): Float =
        prefs?.getFloat(key, def) ?: (memory?.get(key) as? Float) ?: def

    private fun getString(key: String, def: String): String =
        prefs?.getString(key, def) ?: (memory?.get(key) as? String) ?: def
}
