package com.voce.mic.transport

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class TrustedPeerCodeTest {
    @Test
    fun verificationCode6_IsDeterministicAndCaseInsensitive() {
        val c1 = TrustedPeerStore.computeVerificationCode6(
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            "0102030405060708090a0b0c0d0e0f10",
        )
        val c2 = TrustedPeerStore.computeVerificationCode6(
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
            "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB",
            "0102030405060708090a0b0c0d0e0f10",
        )
        assertEquals(6, c1.length)
        assertTrue(c1.all { it.isDigit() })
        assertEquals(c1, c2)
    }
}
