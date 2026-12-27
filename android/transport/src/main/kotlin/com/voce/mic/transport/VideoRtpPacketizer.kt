// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.transport

import java.nio.ByteBuffer
import java.nio.ByteOrder

/**
 * Fragmenter video RTP interoperabile (Sezione F.2).
 * Header privato big-endian da 32 byte:
 *   version: u8 (=1), flags: u8 (bit0=keyframe, bit1=endOfFrame, bit2=hdrHlg10, bit3=paused),
 *   epoch: u32, frameId: u64, captureNs: u64, totalBytes: u32, offset: u32, length: u16.
 * PT 97 = APV 4:2:2 10-bit; PT 98 = HEVC Main 10; clock 90 kHz.
 */
object VideoRtpPacketizer {
    const val HEADER_BYTES = 32
    const val VERSION: Byte = 1
    const val FLAG_KEYFRAME = 0x01
    const val FLAG_END_OF_FRAME = 0x02
    const val FLAG_HDR_HLG10 = 0x04
    const val FLAG_PAUSED = 0x08

    const val PT_OPUS_AUDIO = 111
    const val PT_APV_VIDEO = 97
    const val PT_HEVC_VIDEO = 98

    /** Limite payload video per datagramma UDP <= 1200 byte (compreso RTP 12 + header 32 + SRTP tag 16). */
    const val MAX_FRAGMENT_PAYLOAD_BYTES = 1120

    fun fragmentAccessUnit(
        epoch: Int,
        frameId: Long,
        captureNs: Long,
        auBytes: ByteArray,
        isKeyFrame: Boolean,
        isHdrHlg10: Boolean,
        maxFragmentBytes: Int = MAX_FRAGMENT_PAYLOAD_BYTES
    ): List<ByteArray> {
        val total = auBytes.size
        if (total == 0) return emptyList()
        val maxFrag = maxFragmentBytes.coerceIn(64, MAX_FRAGMENT_PAYLOAD_BYTES)
        val packets = ArrayList<ByteArray>((total + maxFrag - 1) / maxFrag)
        var offset = 0
        while (offset < total) {
            val len = minOf(maxFrag, total - offset)
            val isLast = (offset + len) == total
            var flags = 0
            if (isKeyFrame) flags = flags or FLAG_KEYFRAME
            if (isLast) flags = flags or FLAG_END_OF_FRAME
            if (isHdrHlg10) flags = flags or FLAG_HDR_HLG10

            val buf = ByteBuffer.allocate(HEADER_BYTES + len).order(ByteOrder.BIG_ENDIAN)
            buf.put(VERSION)
            buf.put(flags.toByte())
            buf.putInt(epoch)
            buf.putLong(frameId)
            buf.putLong(captureNs)
            buf.putInt(total)
            buf.putInt(offset)
            buf.putShort(len.toShort())
            buf.put(auBytes, offset, len)
            packets.add(buf.array())
            offset += len
        }
        return packets
    }
}
