package com.voce.mic.transport

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class HevcRtpPacketizerTest {
    @Test
    fun idrWithoutParameterSetsIsNotEmittedAfterReset() {
        HevcRtpPacketizer.resetParameterSets()
        assertFalse(HevcRtpPacketizer.hasParameterSets())
        val idrOnly = byteArrayOf(0, 0, 0, 1, 0x26, 0x01, 0x11, 0x22)
        val pkts = HevcRtpPacketizer.packetizeAccessUnit(idrOnly)
        assertTrue(pkts.isEmpty())
    }

    @Test
    fun idrWithVpsSpsPpsIsEmittedAndCached() {
        HevcRtpPacketizer.resetParameterSets()
        val vps = byteArrayOf(0x40, 0x01, 0x01) // type 32
        val sps = byteArrayOf(0x42, 0x01, 0x02) // type 33
        val pps = byteArrayOf(0x44, 0x01, 0x03) // type 34
        val idr = byteArrayOf(0x26, 0x01, 0x04) // type 19
        val annexB = HevcRtpPacketizer.toAnnexB(listOf(vps, sps, pps, idr))
        val pkts = HevcRtpPacketizer.packetizeAccessUnit(annexB)
        assertEquals(4, pkts.size)
        assertTrue(pkts.last().second)
        assertTrue(HevcRtpPacketizer.hasParameterSets())
    }
}
