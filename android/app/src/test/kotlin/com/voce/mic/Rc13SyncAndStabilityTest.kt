package com.voce.mic

import com.voce.mic.apv.HevcMain10SurfaceEncoder
import com.voce.mic.clock.CommonClockCoordinator
import com.voce.mic.clock.SyncDomainQuality
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.abs

class Rc13SyncAndStabilityTest {

    @Test
    fun commonClockCoordinator_convergesAudioAnchorAndCameraRealtimeDomain() {
        val coord = CommonClockCoordinator(nominalSampleRateHz = 48_000)
        coord.configureCameraTimestampSource(isRealtime = true)
        assertEquals(SyncDomainQuality.REALTIME_COMMON, coord.syncQuality)

        val t0 = 5_000_000_000L
        val step = 4800L // 100 ms
        for (i in 0..5) {
            coord.recordAudioAnchor(
                framePosition = i * step,
                nanoTime = t0 + i * 100_000_000L,
            )
        }
        val expected = t0 + 1_000_000_000L
        val computed = coord.computeAudioTimestampNs(sampleIndex = 48_000L, fallbackBootTimeNs = 0L)
        assertTrue("Deriva audio troppo alta: ${computed - expected} ns", abs(computed - expected) < 500_000L)
    }

    @Test
    fun normalizeMonotonicToBootTimeNs_mapsScreenPtsToCommonBootTime() {
        val bootNow = 20_000_000_000L
        val monoNow = 12_000_000_000L // +8s di differenza boottime-monotonic
        val ptsUs = 11_990_000L       // -10 ms rispetto a monoNow
        val normalized = HevcMain10SurfaceEncoder.normalizeMonotonicToBootTimeNs(ptsUs, bootNow, monoNow)
        assertEquals(19_990_000_000L, normalized)

        // PTS fuori scala deve ripiegare in sicurezza su bootNow
        val fallback = HevcMain10SurfaceEncoder.normalizeMonotonicToBootTimeNs(5_000_000L, bootNow, monoNow)
        assertEquals(bootNow, fallback)
    }
}
