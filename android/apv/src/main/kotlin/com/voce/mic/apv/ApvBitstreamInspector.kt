// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.apv

data class ApvFrameHeaderSummary(
    val hasValidSignature: Boolean,
    val isWrappedWithSizePrefix: Boolean,
    val pbuType: Int,
    val profileIdc: Int,
    val levelIdc: Int,
    val bandIdc: Int,
    val chromaFormatIdc: Int,
    val bitDepth: Int,
    val width: Int,
    val height: Int
)

/**
 * Ispeziona l'intestazione di una Raw Bitstream Access Unit APV (RFC 9924, firma 'aPv1')
 * in Kotlin puro per verificare profondità in bit, chroma 4:2:2 e dimensioni effettive.
 */
object ApvBitstreamInspector {
    const val APV_SIGNATURE_BE = 0x61507631 // "aPv1"

    fun readU32Be(bytes: ByteArray, offset: Int): Int {
        return ((bytes[offset].toInt() and 0xFF) shl 24) or
            ((bytes[offset + 1].toInt() and 0xFF) shl 16) or
            ((bytes[offset + 2].toInt() and 0xFF) shl 8) or
            (bytes[offset + 3].toInt() and 0xFF)
    }

    fun readU16Be(bytes: ByteArray, offset: Int): Int {
        return ((bytes[offset].toInt() and 0xFF) shl 8) or
            (bytes[offset + 1].toInt() and 0xFF)
    }

    fun inspectAccessUnit(bytes: ByteArray): ApvFrameHeaderSummary {
        if (bytes.size < 20) {
            return ApvFrameHeaderSummary(false, false, -1, 0, 0, 0, 0, 0, 0, 0)
        }
        var off = 0
        var wrapped = false
        if (readU32Be(bytes, 0) != APV_SIGNATURE_BE) {
            if (bytes.size >= 24 && readU32Be(bytes, 4) == APV_SIGNATURE_BE) {
                off = 4
                wrapped = true
            } else {
                return ApvFrameHeaderSummary(false, false, -1, 0, 0, 0, 0, 0, 0, 0)
            }
        }

        // Saltiamo la firma 'aPv1' (4 byte)
        var pos = off + 4
        while (pos + 8 <= bytes.size) {
            val pbuSize = readU32Be(bytes, pos)
            if (pbuSize < 4 || pos + 4 + pbuSize > bytes.size) break
            val pbuType = bytes[pos + 4].toInt() and 0xFF
            // PBU primario/non primario: header PBU (4 byte) + frame_header
            if (pbuType == 1 || pbuType == 2) {
                val fh = pos + 8
                if (fh + 11 <= bytes.size) {
                    val profileIdc = bytes[fh].toInt() and 0xFF
                    val levelIdc = bytes[fh + 1].toInt() and 0xFF
                    val bandIdc = (bytes[fh + 2].toInt() ushr 5) and 0x07
                    val frameW = readU32Be(bytes, fh + 3) ushr 8 // 24-bit
                    val frameH = readU32Be(bytes, fh + 6) ushr 8 // 24-bit
                    val chromaAndBit = bytes[fh + 9].toInt() and 0xFF
                    val chromaFormatIdc = (chromaAndBit ushr 4) and 0x0F
                    val bitDepthMinus8 = chromaAndBit and 0x0F
                    val bitDepth = bitDepthMinus8 + 8
                    return ApvFrameHeaderSummary(
                        hasValidSignature = true,
                        isWrappedWithSizePrefix = wrapped,
                        pbuType = pbuType,
                        profileIdc = profileIdc,
                        levelIdc = levelIdc,
                        bandIdc = bandIdc,
                        chromaFormatIdc = chromaFormatIdc,
                        bitDepth = bitDepth,
                        width = frameW,
                        height = frameH
                    )
                }
            }
            pos += 4 + pbuSize
        }
        return ApvFrameHeaderSummary(true, wrapped, -1, 0, 0, 0, 0, 0, 0, 0)
    }

    /**
     * Assicura che il bitstream in uscita sia nel formato raw APV con firma 'aPv1'.
     */
    fun stripOptionalSizePrefix(bytes: ByteArray): ByteArray {
        if (bytes.size >= 8 && readU32Be(bytes, 0) != APV_SIGNATURE_BE && readU32Be(bytes, 4) == APV_SIGNATURE_BE) {
            return bytes.copyOfRange(4, bytes.size)
        }
        return bytes
    }
}
