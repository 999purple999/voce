package com.voce.mic

import com.voce.mic.ui.AndroidTransportPref
import com.voce.mic.ui.VoceMobileTab
import com.voce.mic.ui.VoceStudioMode
import com.voce.mic.ui.VoceUiState
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class ControlContractTest {
    @Test
    fun transportModesAndTabsHaveStableDistinctLabels() {
        assertEquals(listOf("AUDIO", "VIDEO", "A/V"), VoceStudioMode.entries.map { it.label })
        assertEquals(listOf("Automatico", "USB-C", "Wi-Fi"), AndroidTransportPref.entries.map { it.label })
        assertEquals(listOf("STUDIO", "DISPOSITIVI", "OPZIONI"), VoceMobileTab.entries.map { it.label })
    }

    @Test
    fun defaultUiStateHasNoFakeLiveMetricsOrPendingCode() {
        val st = VoceUiState()
        assertEquals(AndroidTransportPref.AUTO, st.transportPref)
        assertEquals(0, st.usbSearchSeq)
        assertTrue(!st.isSearchingUsb)
        assertEquals(null, st.pendingUsbPairingCode)
        assertEquals(null, st.approvedUsbFingerprint)
    }

    @Test
    fun cameraUprightRotationCoversAllFourOrientationsRearAndFront() {
        // Posteriore (sensorOrientation = 90)
        assertEquals(90, com.voce.mic.service.VoceAudioService.computeCameraUprightRotation(90, false, 0))
        assertEquals(180, com.voce.mic.service.VoceAudioService.computeCameraUprightRotation(90, false, 90))
        assertEquals(270, com.voce.mic.service.VoceAudioService.computeCameraUprightRotation(90, false, 180))
        assertEquals(0, com.voce.mic.service.VoceAudioService.computeCameraUprightRotation(90, false, 270))

        // Anteriore (sensorOrientation = 270)
        assertEquals(270, com.voce.mic.service.VoceAudioService.computeCameraUprightRotation(270, true, 0))
        assertEquals(180, com.voce.mic.service.VoceAudioService.computeCameraUprightRotation(270, true, 90))
        assertEquals(90, com.voce.mic.service.VoceAudioService.computeCameraUprightRotation(270, true, 180))
        assertEquals(0, com.voce.mic.service.VoceAudioService.computeCameraUprightRotation(270, true, 270))
    }
}
