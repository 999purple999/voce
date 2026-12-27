package com.voce.mic.camera

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class SensorAndStabilizationTest {

    @Test
    fun openGate_preservesEntireSensorWithoutStretching() {
        val crop = SensorCropMath.computeNormalizedCrop(SensorReadoutMode.FULL_SENSOR_OPEN_GATE, 4000, 3000)
        assertEquals(0f, crop.left, 1e-5f)
        assertEquals(0f, crop.top, 1e-5f)
        assertEquals(1f, crop.width, 1e-5f)
        assertEquals(1f, crop.height, 1e-5f)
    }

    @Test
    fun crop16By9_on4By3Sensor_cropsVerticallyOnly() {
        val crop = SensorCropMath.computeNormalizedCrop(SensorReadoutMode.STANDARD_16_9, 4000, 3000)
        assertEquals(1f, crop.width, 1e-4f)
        // (4/3) / (16/9) = 0.75
        assertEquals(0.75f, crop.height, 1e-4f)
        assertEquals(0.125f, crop.top, 1e-4f)
    }

    @Test
    fun crop21By9_isCinematicLetterboxWithoutStretch() {
        val crop = SensorCropMath.computeNormalizedCrop(SensorReadoutMode.CINEMA_21_9, 4000, 3000)
        assertEquals(1f, crop.width, 1e-4f)
        assertTrue(crop.height < 0.6f)
    }

    @Test
    fun stabilizationModes_enforceHardwareCompatibility() {
        assertEquals(false to false, SensorCropMath.resolveStabilization(StabilizationMode.OFF, hasOis = true, hasEis = true, supportsSimultaneousOisEis = true))
        assertEquals(true to false, SensorCropMath.resolveStabilization(StabilizationMode.OIS_ONLY, hasOis = true, hasEis = true, supportsSimultaneousOisEis = true))
        assertEquals(false to true, SensorCropMath.resolveStabilization(StabilizationMode.EIS_ONLY, hasOis = true, hasEis = true, supportsSimultaneousOisEis = true))
        // Se Hybrid non è supportato simultaneamente, non forza OIS+EIS insieme
        assertEquals(true to false, SensorCropMath.resolveStabilization(StabilizationMode.HYBRID, hasOis = true, hasEis = true, supportsSimultaneousOisEis = false))
        assertEquals(true to true, SensorCropMath.resolveStabilization(StabilizationMode.HYBRID, hasOis = true, hasEis = true, supportsSimultaneousOisEis = true))
        // Tripod disattiva sempre EIS e rende OIS configurabile
        assertEquals(false to false, SensorCropMath.resolveStabilization(StabilizationMode.TRIPOD_STUDIO, hasOis = true, hasEis = true, supportsSimultaneousOisEis = true, tripodOisEnabled = false))
        assertEquals(true to false, SensorCropMath.resolveStabilization(StabilizationMode.TRIPOD_STUDIO, hasOis = true, hasEis = true, supportsSimultaneousOisEis = true, tripodOisEnabled = true))
    }
}
