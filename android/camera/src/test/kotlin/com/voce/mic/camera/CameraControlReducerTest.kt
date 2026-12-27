package com.voce.mic.camera

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class CameraControlReducerTest {

    @Test
    fun lensSwitch_turnsOffTorchAutomatically() {
        val s0 = CameraControlState(epoch = 1, activeLensId = "0", torchEnabled = true)
        val res = CameraControlReducer.reduce(
            s0,
            CameraCommand.SetLens("cmd-1", epoch = 1, expiresAtMs = 5000, lensId = "1"),
            nowMs = 1000
        )
        assertTrue(res.accepted)
        assertEquals("1", res.newState.activeLensId)
        assertFalse(res.newState.torchEnabled)
    }

    @Test
    fun manualExposure_clampsToActualFrameDuration() {
        val s0 = CameraControlState(epoch = 2)
        val res = CameraControlReducer.reduce(
            s0,
            CameraCommand.SetManualExposure("cmd-2", epoch = 2, expiresAtMs = 5000, iso = 800, exposureNs = 50_000_000L, targetFps = 60.0),
            nowMs = 1000
        )
        assertTrue(res.accepted)
        assertFalse(res.newState.autoExposure)
        assertEquals(800, res.newState.manualIso)
        // 1/60s ~ 16.666 ms
        assertTrue(res.newState.manualExposureNs <= 16_666_668L)
    }

    @Test
    fun staleEpochAndExpiredCommand_areRejected() {
        val s0 = CameraControlState(epoch = 5)
        val rEpoch = CameraControlReducer.reduce(
            s0,
            CameraCommand.SetZoom("cmd-3", epoch = 4, expiresAtMs = 5000, ratio = 2f),
            nowMs = 1000
        )
        assertFalse(rEpoch.accepted)

        val rExpired = CameraControlReducer.reduce(
            s0,
            CameraCommand.SetZoom("cmd-4", epoch = 5, expiresAtMs = 500, ratio = 2f),
            nowMs = 1000
        )
        assertFalse(rExpired.accepted)
    }

    @Test
    fun tapToFocusMapper_handlesRotationAndMirror() {
        val (x0, y0) = TapToFocusMapper.mapNormalizedToSensor(0.0f, 0.0f, 0, mirror = true, sensorWidth = 1000, sensorHeight = 1000)
        assertEquals(999, x0)
        assertEquals(0, y0)

        val (x90, y90) = TapToFocusMapper.mapNormalizedToSensor(0.2f, 0.1f, 90, mirror = false, sensorWidth = 1000, sensorHeight = 1000)
        assertEquals(100, x90)
        assertEquals(800, y90)
    }
}
