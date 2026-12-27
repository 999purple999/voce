package com.voce.mic

import com.voce.mic.camera.CameraLiveConfig
import com.voce.mic.camera.ScreenLiveConfig
import com.voce.mic.camera.VideoCapabilityFilter
import com.voce.mic.inference.BackendMode
import com.voce.mic.ui.AndroidTransportPref
import com.voce.mic.ui.VocePreferencesStore
import com.voce.mic.ui.VoceUserPreferences
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class Rc12CapabilitiesAndPrefsTest {

    @Test
    fun videoCapabilityFilter_enforcesRealPhoneLimits() {
        val lenses = VideoCapabilityFilter.defaultFallbackLenses()
        val rear0 = lenses.first { it.cameraId == "0" }
        // Rear 0: 4K max 30 fps
        val clamped4k = VideoCapabilityFilter.clampConfig(
            CameraLiveConfig(lensId = "0", width = 3840, height = 2160, fps = 60, bitrateMbps = 99),
            rear0,
        )
        assertEquals(3840, clamped4k.width)
        assertEquals(30, clamped4k.fps)
        assertEquals(45, clamped4k.bitrateMbps)

        // Front 1: no 4K, max 1080p30, no OIS
        val front1 = lenses.first { it.cameraId == "1" }
        val clampedFront = VideoCapabilityFilter.clampConfig(
            CameraLiveConfig(lensId = "1", width = 3840, height = 2160, fps = 60, stabilization = "OIS Only"),
            front1,
        )
        assertEquals(1920, clampedFront.width)
        assertEquals(1080, clampedFront.height)
        assertEquals(30, clampedFront.fps)
        assertFalse(clampedFront.stabilization == "OIS Only")

        // Ultrawide 3: no OIS
        val ultra3 = lenses.first { it.cameraId == "3" }
        assertFalse(VideoCapabilityFilter.supportedStabilizationModesFor(ultra3).contains("OIS Only"))
        assertFalse(VideoCapabilityFilter.supportedStabilizationModesFor(ultra3).contains("Hybrid"))
    }

    @Test
    fun preferencesStore_persistsAndRestoresAllSettings() {
        val store = VocePreferencesStore.createInMemory()
        val expected = VoceUserPreferences(
            cameraEnabled = true,
            screenEnabled = true,
            micEnabled = false,
            cameraConfig = CameraLiveConfig(lensId = "4", width = 1920, height = 1080, fps = 60, bitrateMbps = 22, codec = "HEVC_10", stabilization = "Tripod / Studio", zoom = 2.0f),
            screenConfig = ScreenLiveConfig(resolution = "720p", fps = 30, bitrateMbps = 8, orientation = "Orizzontale"),
            gainDb = 6.5f,
            backendMode = BackendMode.CPU,
            modelAsset = "models/rnnoise_int8.tflite",
            highPassEnabled = false,
            gateEnabled = true,
            compressorEnabled = true,
            compareOriginal = true,
            autoConnectOnLaunch = false,
            autoReconnectOnDrop = true,
            transportPref = AndroidTransportPref.WIFI,
            useLowLatencyWifiLock = false,
            usePartialWakeLock = true,
            lastConnectedPeerId = "pc-studio",
        )
        store.save(expected)
        val restored = store.load()
        assertEquals(expected, restored)
        assertTrue(restored.screenEnabled)
        assertFalse(restored.micEnabled)
    }
}
