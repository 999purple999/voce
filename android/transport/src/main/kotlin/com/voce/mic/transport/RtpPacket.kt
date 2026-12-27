// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.transport

import java.nio.ByteBuffer
import java.nio.ByteOrder

/**
 * Codifica/decodifica RTP v2 (RFC 3550 / RFC 8285 1-byte header extension) per:
 * - PT 111: OPUS 48 kHz (default)
 * - PT 97: APV 4:2:2 10-bit (header privato 32 byte)
 * - PT 98: HEVC Main 10 (RFC 7798 Single NAL / FU)
 * - PT 96: L16 mono 48 kHz (solo diagnostica esplicita)
 */
object RtpPacket {
    const val HEADER_SIZE = 12
    const val EXT_CAPTURE_NS_SIZE = 16 // 4 byte ext hdr (0xBEDE, len=3) + 1 byte (id=1,len=7) + 8 byte captureNs + 3 byte padding
    const val FRAME_SAMPLES = 480
    const val PAYLOAD_SIZE = FRAME_SAMPLES * 2 // 960 byte (solo L16 diagnostico)
    const val PACKET_SIZE = HEADER_SIZE + PAYLOAD_SIZE
    const val PAYLOAD_TYPE_L16 = 96
    const val PAYLOAD_TYPE_APV = 97
    const val PAYLOAD_TYPE_HEVC = 98
    const val PAYLOAD_TYPE_OPUS = 111

    const val RFC8285_ONE_BYTE_PROFILE = 0xBEDE

    data class DecodedHeader(
        val version: Int,
        val marker: Boolean,
        val payloadType: Int,
        val sequenceNumber: Int, // unsigned 16-bit 0..65535
        val timestamp: Long,     // unsigned 32-bit
        val ssrc: Long,          // unsigned 32-bit
        val headerLength: Int = HEADER_SIZE,
        val captureNs: Long = 0L,
    )

    fun writeHeader(
        dst: ByteArray,
        offset: Int,
        sequenceNumber: Int,
        timestamp: Long,
        ssrc: Long,
        marker: Boolean = false,
        payloadType: Int = PAYLOAD_TYPE_OPUS,
    ) {
        dst[offset] = 0x80.toByte() // V=2, P=0, X=0, CC=0
        val b1 = (if (marker) 0x80 else 0x00) or (payloadType and 0x7F)
        dst[offset + 1] = b1.toByte()
        dst[offset + 2] = ((sequenceNumber ushr 8) and 0xFF).toByte()
        dst[offset + 3] = (sequenceNumber and 0xFF).toByte()
        dst[offset + 4] = ((timestamp ushr 24) and 0xFF).toByte()
        dst[offset + 5] = ((timestamp ushr 16) and 0xFF).toByte()
        dst[offset + 6] = ((timestamp ushr 8) and 0xFF).toByte()
        dst[offset + 7] = (timestamp and 0xFF).toByte()
        dst[offset + 8] = ((ssrc ushr 24) and 0xFF).toByte()
        dst[offset + 9] = ((ssrc ushr 16) and 0xFF).toByte()
        dst[offset + 10] = ((ssrc ushr 8) and 0xFF).toByte()
        dst[offset + 11] = (ssrc and 0xFF).toByte()
    }

    /**
     * Scrive header RTP v2 con estensione RFC 8285 1-byte contenente captureNs (8 byte big-endian).
     * Restituisce 28 byte totali (HEADER_SIZE + EXT_CAPTURE_NS_SIZE).
     */
    fun writeHeaderWithCaptureNs(
        sequenceNumber: Int,
        timestamp: Long,
        ssrc: Long,
        captureNs: Long,
        marker: Boolean = false,
        payloadType: Int = PAYLOAD_TYPE_OPUS,
    ): ByteArray {
        val out = ByteArray(HEADER_SIZE + EXT_CAPTURE_NS_SIZE)
        writeHeader(out, 0, sequenceNumber, timestamp, ssrc, marker, payloadType)
        out[0] = 0x90.toByte() // V=2, P=0, X=1, CC=0
        // RFC 8285 1-byte header profile 0xBEDE, length = 3 (3 * 4 = 12 byte)
        out[12] = 0xBE.toByte()
        out[13] = 0xDE.toByte()
        out[14] = 0x00
        out[15] = 0x03
        // Element: ID=1, L=7 (8 byte data)
        out[16] = 0x17
        ByteBuffer.wrap(out, 17, 8).order(ByteOrder.BIG_ENDIAN).putLong(captureNs)
        // Padding 3 byte = 0
        return out
    }

    fun parseHeader(src: ByteArray, offset: Int = 0): DecodedHeader? {
        if (src.size - offset < HEADER_SIZE) return null
        val b0 = src[offset].toInt() and 0xFF
        val version = (b0 ushr 6) and 0x03
        if (version != 2) return null
        val hasExt = (b0 and 0x10) != 0
        val cc = b0 and 0x0F
        val b1 = src[offset + 1].toInt() and 0xFF
        val marker = (b1 and 0x80) != 0
        val pt = b1 and 0x7F
        val seq = ((src[offset + 2].toInt() and 0xFF) shl 8) or (src[offset + 3].toInt() and 0xFF)
        val ts = ((src[offset + 4].toLong() and 0xFF) shl 24) or
            ((src[offset + 5].toLong() and 0xFF) shl 16) or
            ((src[offset + 6].toLong() and 0xFF) shl 8) or
            (src[offset + 7].toLong() and 0xFF)
        val ssrc = ((src[offset + 8].toLong() and 0xFF) shl 24) or
            ((src[offset + 9].toLong() and 0xFF) shl 16) or
            ((src[offset + 10].toLong() and 0xFF) shl 8) or
            (src[offset + 11].toLong() and 0xFF)

        var hdrLen = HEADER_SIZE + cc * 4
        var capNs = 0L
        if (hasExt && src.size - offset >= hdrLen + 4) {
            val profile = ((src[offset + hdrLen].toInt() and 0xFF) shl 8) or (src[offset + hdrLen + 1].toInt() and 0xFF)
            val extWords = ((src[offset + hdrLen + 2].toInt() and 0xFF) shl 8) or (src[offset + hdrLen + 3].toInt() and 0xFF)
            val extBytes = extWords * 4
            if (src.size - offset >= hdrLen + 4 + extBytes) {
                if (profile == RFC8285_ONE_BYTE_PROFILE && extBytes >= 9) {
                    var p = offset + hdrLen + 4
                    val end = p + extBytes
                    while (p < end) {
                        val b = src[p].toInt() and 0xFF
                        if (b == 0) { p++; continue }
                        val id = (b ushr 4) and 0x0F
                        val len = (b and 0x0F) + 1
                        if (id == 15 || p + 1 + len > end) break
                        if (id == 1 && len == 8) {
                            capNs = ByteBuffer.wrap(src, p + 1, 8).order(ByteOrder.BIG_ENDIAN).long
                        }
                        p += 1 + len
                    }
                }
                hdrLen += 4 + extBytes
            }
        }
        return DecodedHeader(version, marker, pt, seq, ts, ssrc, hdrLen, capNs)
    }

    fun writePcmBigEndian(pcmSamples: ShortArray, dst: ByteArray, dstOffset: Int = 0, count: Int = pcmSamples.size) {
        var o = dstOffset
        for (i in 0 until count) {
            val s = pcmSamples[i].toInt()
            dst[o++] = ((s ushr 8) and 0xFF).toByte()
            dst[o++] = (s and 0xFF).toByte()
        }
    }

    fun readPcmBigEndian(src: ByteArray, srcOffset: Int, dst: ShortArray, count: Int = dst.size) {
        var o = srcOffset
        for (i in 0 until count) {
            val hi = src[o++].toInt() and 0xFF
            val lo = src[o++].toInt() and 0xFF
            dst[i] = ((hi shl 8) or lo).toShort()
        }
    }

    fun floatToPcm16(src: FloatArray, dst: ShortArray, count: Int = FRAME_SAMPLES) {
        for (i in 0 until count) {
            val clamped = src[i].coerceIn(-1f, 1f)
            val scaled = (clamped * 32767f).toInt().coerceIn(-32768, 32767)
            dst[i] = scaled.toShort()
        }
    }
}
