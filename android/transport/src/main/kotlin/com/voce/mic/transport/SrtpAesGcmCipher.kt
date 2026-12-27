// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.transport

import org.bouncycastle.crypto.engines.AESEngine
import org.bouncycastle.crypto.params.KeyParameter
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * Cifratura e decifratura SRTP `AEAD_AES_128_GCM` (RFC 7714) accelerata hardware
 * tramite JCA `AES/GCM/NoPadding` (BoringSSL ARMv8 Crypto su Android / AES-NI su JVM),
 * con finestra anti-replay a 128 bit e gestione wraparound ROC 16-bit.
 */
class SrtpAesGcmCipher(
    private val sessionKey: ByteArray,
    private val sessionSalt: ByteArray,
) {
    init {
        require(sessionKey.size == KEY_LEN) { "sessionKey deve essere 16 byte." }
        require(sessionSalt.size == SALT_LEN) { "sessionSalt deve essere 12 byte." }
    }

    private val secretKey = SecretKeySpec(sessionKey.copyOf(), "AES")
    private val tlsCipher = ThreadLocal.withInitial { Cipher.getInstance("AES/GCM/NoPadding") }
    private val replayLock = Any()

    // Stato anti-replay ricezione (128 bit)
    private var rxInitialized = false
    private var highestIndex = 0L // (ROC << 16) | seq
    private var replayLow = 0L
    private var replayHigh = 0L

    fun computeIv(ssrc: Long, roc: Long, seq: Int): ByteArray {
        val iv = ByteArray(SALT_LEN)
        iv[0] = 0
        iv[1] = 0
        iv[2] = ((ssrc ushr 24) and 0xFF).toByte()
        iv[3] = ((ssrc ushr 16) and 0xFF).toByte()
        iv[4] = ((ssrc ushr 8) and 0xFF).toByte()
        iv[5] = (ssrc and 0xFF).toByte()
        iv[6] = ((roc ushr 24) and 0xFF).toByte()
        iv[7] = ((roc ushr 16) and 0xFF).toByte()
        iv[8] = ((roc ushr 8) and 0xFF).toByte()
        iv[9] = (roc and 0xFF).toByte()
        iv[10] = ((seq ushr 8) and 0xFF).toByte()
        iv[11] = (seq and 0xFF).toByte()
        for (i in 0 until SALT_LEN) {
            iv[i] = (iv[i].toInt() xor sessionSalt[i].toInt()).toByte()
        }
        return iv
    }

    fun protect(rtpHeader12: ByteArray, plaintext: ByteArray, roc: Long): ByteArray {
        val hdr = RtpPacket.parseHeader(rtpHeader12)
            ?: throw IllegalArgumentException("Header RTP non valido.")
        val iv = computeIv(hdr.ssrc, roc, hdr.sequenceNumber)
        val cipher = tlsCipher.get()!!
        cipher.init(Cipher.ENCRYPT_MODE, secretKey, GCMParameterSpec(TAG_BITS, iv))
        cipher.updateAAD(rtpHeader12)
        val ctTag = cipher.doFinal(plaintext)
        val out = ByteArray(rtpHeader12.size + ctTag.size)
        System.arraycopy(rtpHeader12, 0, out, 0, rtpHeader12.size)
        System.arraycopy(ctTag, 0, out, rtpHeader12.size, ctTag.size)
        return out
    }

    /**
     * Decifra e autentica un pacchetto SRTP. Ritorna null se il tag GCM non è valido
     * oppure se il pacchetto è un duplicato / fuori dalla finestra anti-replay a 128 bit.
     */
    fun unprotect(srtpPacket: ByteArray, forcedRoc: Long? = null): ByteArray? {
        if (srtpPacket.size < RtpPacket.HEADER_SIZE + TAG_LEN) return null
        val parsed = RtpPacket.parseHeader(srtpPacket) ?: return null
        val hdrLen = parsed.headerLength
        if (srtpPacket.size < hdrLen + TAG_LEN) return null

        val candidateRoc: Long
        val index: Long
        synchronized(replayLock) {
            candidateRoc = forcedRoc ?: estimateRoc(parsed.sequenceNumber)
            index = (candidateRoc shl 16) or (parsed.sequenceNumber.toLong() and 0xFFFFL)
            if (forcedRoc == null && isReplay(index)) return null
        }

        val iv = computeIv(parsed.ssrc, candidateRoc, parsed.sequenceNumber)
        return try {
            val cipher = tlsCipher.get()!!
            cipher.init(Cipher.DECRYPT_MODE, secretKey, GCMParameterSpec(TAG_BITS, iv))
            cipher.updateAAD(srtpPacket, 0, hdrLen)
            val plain = cipher.doFinal(srtpPacket, hdrLen, srtpPacket.size - hdrLen)
            if (forcedRoc == null) {
                synchronized(replayLock) { acceptReplay(index) }
            }
            plain
        } catch (_: Throwable) {
            null
        }
    }

    fun clearKeys() {
        sessionKey.fill(0)
        sessionSalt.fill(0)
    }

    private fun estimateRoc(seq: Int): Long {
        if (!rxInitialized) return 0L
        val lastRoc = highestIndex ushr 16
        val lastSeq = (highestIndex and 0xFFFFL).toInt()
        return when {
            seq < lastSeq && (lastSeq - seq) > 32768 -> lastRoc + 1L
            seq > lastSeq && (seq - lastSeq) > 32768 && lastRoc > 0L -> lastRoc - 1L
            else -> lastRoc
        }
    }

    private fun isReplay(index: Long): Boolean {
        if (!rxInitialized) return false
        val diff = highestIndex - index
        if (diff < 0L) return false
        if (diff >= 128L) return true
        val bit = diff.toInt()
        return if (bit < 64) {
            ((replayLow ushr bit) and 1L) != 0L
        } else {
            ((replayHigh ushr (bit - 64)) and 1L) != 0L
        }
    }

    private fun acceptReplay(index: Long) {
        if (!rxInitialized) {
            rxInitialized = true
            highestIndex = index
            replayLow = 1L
            replayHigh = 0L
            return
        }
        val diff = index - highestIndex
        if (diff > 0L) {
            val shift = diff.toInt()
            when {
                diff >= 128L -> {
                    replayLow = 1L
                    replayHigh = 0L
                }
                shift >= 64 -> {
                    replayHigh = replayLow shl (shift - 64)
                    replayLow = 1L
                }
                else -> {
                    replayHigh = (replayHigh shl shift) or (replayLow ushr (64 - shift))
                    replayLow = (replayLow shl shift) or 1L
                }
            }
            highestIndex = index
        } else {
            val back = (-diff).toInt()
            if (back in 0..63) {
                replayLow = replayLow or (1L shl back)
            } else if (back in 64..127) {
                replayHigh = replayHigh or (1L shl (back - 64))
            }
        }
    }

    companion object {
        const val KEY_LEN = 16
        const val SALT_LEN = 12
        const val TAG_LEN = 16
        const val TAG_BITS = 128

        /**
         * Derivazione chiavi di sessione SRTP AEAD_AES_128_GCM (RFC 3711 §4.3.1 / RFC 7714 §12).
         * masterKey: 16 byte, masterSalt: 12 byte.
         */
        fun deriveSessionKeys(masterKey: ByteArray, masterSalt: ByteArray): Pair<ByteArray, ByteArray> {
            val sessionKey = kdfAes128(masterKey, masterSalt, label = 0x00.toByte(), outLen = KEY_LEN)
            val sessionSalt = kdfAes128(masterKey, masterSalt, label = 0x02.toByte(), outLen = SALT_LEN)
            return sessionKey to sessionSalt
        }

        private fun kdfAes128(masterKey: ByteArray, masterSalt: ByteArray, label: Byte, outLen: Int): ByteArray {
            // x = (masterSalt pad 14 byte) XOR (label at byte 7)
            val x = ByteArray(16)
            for (i in 0 until minOf(masterSalt.size, 14)) {
                x[i] = masterSalt[i]
            }
            x[7] = (x[7].toInt() xor label.toInt()).toByte()
            val aes = AESEngine.newInstance()
            aes.init(true, KeyParameter(masterKey))
            val out = ByteArray(outLen)
            val block = ByteArray(16)
            var produced = 0
            var counter = 0
            while (produced < outLen) {
                x[14] = ((counter ushr 8) and 0xFF).toByte()
                x[15] = (counter and 0xFF).toByte()
                aes.processBlock(x, 0, block, 0)
                val copy = minOf(16, outLen - produced)
                System.arraycopy(block, 0, out, produced, copy)
                produced += copy
                counter++
            }
            return out
        }
    }
}
