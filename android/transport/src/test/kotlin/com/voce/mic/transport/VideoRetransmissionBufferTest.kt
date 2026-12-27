package com.voce.mic.transport

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Test

class VideoRetransmissionBufferTest {
    @Test
    fun storesAndRetrievesExactPacketAcrossSequenceWrap() {
        val buf = VideoRetransmissionBuffer(capacity = 8, maxPacketBytes = 64)
        val a = ByteArray(5) { (it + 1).toByte() }
        val b = ByteArray(7) { (it + 10).toByte() }
        buf.store(65535, a)
        buf.store(0, b)

        val out = ByteArray(64)
        assertEquals(5, buf.copyTo(65535, out))
        assertArrayEquals(a, out.copyOf(5))
        assertEquals(7, buf.copyTo(0, out))
        assertArrayEquals(b, out.copyOf(7))
        assertEquals(0, buf.copyTo(1, out))
    }

    @Test
    fun evictsOldestEntriesAndRejectsInvalidSizes() {
        val buf = VideoRetransmissionBuffer(capacity = 4, maxPacketBytes = 64)
        for (seq in 100..103) buf.store(seq, ByteArray(4) { seq.toByte() })

        val out = ByteArray(32)
        assertEquals(4, buf.copyTo(100, out))
        assertEquals(100.toByte(), out[0])

        // Sovrascrive lo slot di seq 100 (mask 3 -> slot 0)
        buf.store(104, ByteArray(3) { 0x7F })
        assertEquals(0, buf.copyTo(100, out))
        assertEquals(3, buf.copyTo(104, out))

        buf.store(105, ByteArray(40) { 1 }) // troppo grande: ignorato
        assertEquals(0, buf.copyTo(105, out))
        assertEquals(3, buf.copyTo(104, out))

        buf.clear()
        assertEquals(0, buf.copyTo(104, out))
    }
}
