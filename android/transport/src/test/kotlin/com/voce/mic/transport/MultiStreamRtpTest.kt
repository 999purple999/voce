package com.voce.mic.transport

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class MultiStreamRtpTest {

    @Test
    fun packetizerSessions_keepParameterSetsIsolatedBetweenCameraAndScreen() {
        val cam = HevcRtpPacketizerSession()
        val scr = HevcRtpPacketizerSession()

        val vps = byteArrayOf(((32 shl 1).toByte()), 1, 0xAA.toByte())
        val sps = byteArrayOf(((33 shl 1).toByte()), 1, 0xBB.toByte())
        val pps = byteArrayOf(((34 shl 1).toByte()), 1, 0xCC.toByte())
        val idr = byteArrayOf(((19 shl 1).toByte()), 1, 0x11, 0x22)

        val camCsd = HevcRtpPacketizer.toAnnexB(listOf(vps, sps, pps))
        assertTrue(cam.packetizeAccessUnit(camCsd).isNotEmpty())
        assertTrue(cam.hasParameterSets())
        assertFalse(scr.hasParameterSets())

        // Reset della sola Camera non deve toccare Screen
        val scrCsd = HevcRtpPacketizer.toAnnexB(listOf(vps, sps, pps))
        assertTrue(scr.packetizeAccessUnit(scrCsd).isNotEmpty())
        cam.resetParameterSets()
        assertFalse(cam.hasParameterSets())
        assertTrue(scr.hasParameterSets())

        // Screen continua a produrre IDR completo
        val scrIdrPkts = scr.packetizeAccessUnit(HevcRtpPacketizer.toAnnexB(listOf(idr)))
        assertEquals(4, scrIdrPkts.size)
        assertTrue(scrIdrPkts.last().second)
    }

    @Test
    fun dtlsSessionReady_hasDistinctDefaultSsrcs() {
        val ready = DtlsSessionReady(pcName = "PC", ssrc = 100L)
        assertEquals(101L, ready.videoSsrc)
        assertEquals(102L, ready.screenSsrc)
    }
}
