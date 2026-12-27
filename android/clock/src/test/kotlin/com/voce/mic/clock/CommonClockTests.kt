package com.voce.mic.clock

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class CommonClockTests {

    @Test
    fun rationalClock_5994fps_preservesExactRemainder() {
        val clock = RationalRtpClock(RationalRtpClock.VIDEO_CLOCK_HZ, initialTimestamp = 1000L)
        val t0 = clock.advanceFrame(60_000L, 1_001L)
        val t1 = clock.advanceFrame(60_000L, 1_001L)
        val t2 = clock.advanceFrame(60_000L, 1_001L)
        assertEquals(1000L, t0)
        // 90000 * 1001 / 60000 = 1501.5 -> alterna 1501 e 1502
        assertEquals(1501L, t1 - t0)
        assertEquals(1502L, t2 - t1)
    }

    @Test
    fun rationalClock_60fps_isExactly1500Ticks() {
        val clock = RationalRtpClock(RationalRtpClock.VIDEO_CLOCK_HZ, initialTimestamp = 0L)
        val t0 = clock.advanceFrame(60L, 1L)
        val t1 = clock.advanceFrame(60L, 1L)
        assertEquals(1500L, t1 - t0)
    }

    @Test
    fun audioAnchorRegression_tracksSampleRateDrift() {
        val coord = CommonClockCoordinator(nominalSampleRateHz = 48_000)
        val truePeriodNs = (1_000_000_000.0 / 48_000.0) * 1.0001 // +100 ppm
        for (i in 0 until 8) {
            val frames = i * 4800L // ogni 100 ms
            val ns = 1_000_000_000L + (frames * truePeriodNs).toLong()
            coord.recordAudioAnchor(frames, ns)
        }
        val est = coord.getEstimatedSamplePeriodNs()
        assertTrue("Periodo stimato errato: $est vs $truePeriodNs", kotlin.math.abs(est - truePeriodNs) < 1e-2)
    }

    @Test
    fun videoPtsMap_handlesFrameDropsCorrectly() {
        val coord = CommonClockCoordinator()
        coord.configureCameraTimestampSource(true)
        assertEquals(SyncDomainQuality.REALTIME_COMMON, coord.syncQuality)

        val r1 = coord.recordVideoCaptureResult(1L, 100_000_000L, 10_000_000L, 4_000_000L, 100_000_000L)
        // frame 2 dropped
        val r3 = coord.recordVideoCaptureResult(3L, 133_333_000L, 10_000_000L, 4_000_000L, 133_333_000L)

        assertEquals(107_000_000L, r1.captureMidNs) // 100M + 5M + 2M
        assertNotNull(coord.lookupVideoCaptureByPtsUs(r3.ptsUs))
        assertEquals(3L, coord.lookupVideoCaptureByPtsUs(r3.ptsUs)?.frameNumber)
        assertNull(coord.lookupVideoCaptureByPtsUs(116_666L, toleranceUs = 500L))
    }

    @Test
    fun unknownDomain_marksSyncEstimated() {
        val coord = CommonClockCoordinator()
        coord.configureCameraTimestampSource(false)
        assertEquals(SyncDomainQuality.ESTIMATED, coord.syncQuality)
    }
}
