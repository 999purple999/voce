package com.voce.mic.transport

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.security.MessageDigest

class CrossPlatformVectorsTest {
    private fun hexToBytes(hex: String): ByteArray =
        ByteArray(hex.length / 2) { i -> hex.substring(i * 2, i * 2 + 2).toInt(16).toByte() }

    private fun bytesToHex(bytes: ByteArray): String =
        bytes.joinToString("") { "%02x".format(it) }

    private fun sha256Hex(bytes: ByteArray): String =
        bytesToHex(MessageDigest.getInstance("SHA-256").digest(bytes))

    @Test
    fun voce480SampleFrame_MatchesSharedVectorsBitForBit() {
        val candidates = listOf(
            File("../../docs/test-vectors/voce_vectors.json"),
            File("../docs/test-vectors/voce_vectors.json"),
            File("C:/Users/franc/Documents/github/voce/docs/test-vectors/voce_vectors.json"),
        )
        val jsonFile = candidates.first { it.exists() }
        val json = jsonFile.readText(Charsets.UTF_8)

        val expectedPayloadHash = Regex(""""payload_be_sha256"\s*:\s*"([0-9a-f]{64})"""").find(json)!!.groupValues[1]
        val expectedRtpHash = Regex(""""rtp_packet_sha256"\s*:\s*"([0-9a-f]{64})"""").find(json)!!.groupValues[1]
        val expectedSrtpHash = Regex(""""expected_srtp_packet_sha256"\s*:\s*"([0-9a-f]{64})"""").find(json)!!.groupValues[1]
        val expectedTagHex = Regex(""""expected_srtp_tag_hex"\s*:\s*"([0-9a-f]{32})"""").find(json)!!.groupValues[1]
        val keyHex = Regex(""""voce_frame_vector"[\s\S]*?"session_key_hex"\s*:\s*"([0-9a-f]{32})"""").find(json)!!.groupValues[1]
        val saltHex = Regex(""""voce_frame_vector"[\s\S]*?"session_salt_hex"\s*:\s*"([0-9a-f]{24})"""").find(json)!!.groupValues[1]

        val samplesBlock = Regex(""""pcm_samples"\s*:\s*\[([^\]]+)]""").find(json)!!.groupValues[1]
        val samples = samplesBlock.split(',').map { it.trim().toInt().toShort() }.toShortArray()
        assertEquals(480, samples.size)

        val payloadBe = ByteArray(960)
        RtpPacket.writePcmBigEndian(samples, payloadBe)
        assertEquals(expectedPayloadHash, sha256Hex(payloadBe))

        val header = ByteArray(12)
        RtpPacket.writeHeader(header, 0, sequenceNumber = 65535, timestamp = 4800L, ssrc = 0x12345678L, marker = true, payloadType = RtpPacket.PAYLOAD_TYPE_L16)
        val rtpPacket = header + payloadBe
        assertEquals(expectedRtpHash, sha256Hex(rtpPacket))

        val cipher = SrtpAesGcmCipher(hexToBytes(keyHex), hexToBytes(saltHex))
        val srtp = cipher.protect(header, payloadBe, roc = 1L)
        assertEquals(988, srtp.size)
        assertEquals(expectedSrtpHash, sha256Hex(srtp))
        assertEquals(expectedTagHex, bytesToHex(srtp.copyOfRange(srtp.size - 16, srtp.size)))

        // Round-trip + rifiuto tag manomesso
        val decrypted = cipher.unprotect(srtp, forcedRoc = 1L)
        assertNotNull(decrypted)
        assertArrayEquals(payloadBe, decrypted)

        val tampered = srtp.copyOf()
        tampered[tampered.size - 1] = (tampered[tampered.size - 1].toInt() xor 0xFF).toByte()
        assertNull(cipher.unprotect(tampered, forcedRoc = 1L))
    }

    @Test
    fun srtpAntiReplayRejectsDuplicatesAndOldPackets() {
        val key = ByteArray(16) { it.toByte() }
        val salt = ByteArray(12) { (it + 1).toByte() }
        val tx = SrtpAesGcmCipher(key, salt)
        val rx = SrtpAesGcmCipher(key, salt)
        val hdr = ByteArray(12)
        val pt = ByteArray(960) { 0x42 }

        RtpPacket.writeHeader(hdr, 0, sequenceNumber = 10, timestamp = 4800L, ssrc = 99L)
        val pkt10 = tx.protect(hdr, pt, roc = 0L)
        assertNotNull(rx.unprotect(pkt10))
        // Duplicato rifiutato
        assertNull(rx.unprotect(pkt10))

        // Pacchetto 200 -> avanza finestra oltre 128 bit
        RtpPacket.writeHeader(hdr, 0, sequenceNumber = 200, timestamp = 96000L, ssrc = 99L)
        val pkt200 = tx.protect(hdr, pt, roc = 0L)
        assertNotNull(rx.unprotect(pkt200))

        // Pacchetto 100 (diff=100 < 128) ancora accettato una volta, poi duplicato rifiutato
        RtpPacket.writeHeader(hdr, 0, sequenceNumber = 100, timestamp = 48000L, ssrc = 99L)
        val pkt100 = tx.protect(hdr, pt, roc = 0L)
        assertNotNull(rx.unprotect(pkt100))
        assertNull(rx.unprotect(pkt100))

        // Pacchetto 20 (diff=180 >= 128) troppo vecchio -> rifiutato
        RtpPacket.writeHeader(hdr, 0, sequenceNumber = 20, timestamp = 9600L, ssrc = 99L)
        val pkt20 = tx.protect(hdr, pt, roc = 0L)
        assertNull(rx.unprotect(pkt20))
    }

    @Test
    fun qrPayloadRedactsSecretsInToString() {
        val p = QrPairingPayload(
            ssid = "Voce-TEST",
            security = QrPairingPayload.WifiSecurity.WPA3,
            passphrase = "SuperSecretPassword123",
            ip = "192.168.137.1",
            port = 48720,
            certFingerprintSha256Hex = "0123456789abcdef".repeat(4),
            sessionId = "session_1234567890",
            token = "abcdef0123456789abcdef0123456789abcdef01",
            expiresAtEpochSec = 4102444800L,
            pcName = "PC-Studio",
        )
        val s = p.toString()
        assertFalse(s.contains("SuperSecretPassword123"))
        assertFalse(s.contains("abcdef0123456789abcdef0123456789"))
        assertTrue(s.contains("pwd=***"))
    }
}
