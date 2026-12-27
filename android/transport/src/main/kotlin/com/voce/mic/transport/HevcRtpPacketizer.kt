// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.transport

import java.io.ByteArrayOutputStream

/**
 * Sessione isolata del packetizer HEVC conforme a RFC 7798 (Single NAL Unit + FU type 49).
 * Permette a più flussi HEVC paralleli (es. Camera e Schermo) di mantenere VPS/SPS/PPS
 * indipendenti senza interferire tra loro.
 */
class HevcRtpPacketizerSession {
    private var cachedVps: ByteArray? = null
    private var cachedSps: ByteArray? = null
    private var cachedPps: ByteArray? = null

    @Synchronized
    fun resetParameterSets() {
        cachedVps = null
        cachedSps = null
        cachedPps = null
    }

    @Synchronized
    fun hasParameterSets(): Boolean = cachedVps != null && cachedSps != null && cachedPps != null

    @Synchronized
    fun packetizeAccessUnit(
        annexB: ByteArray,
        maxPayloadBytes: Int = HevcRtpPacketizer.MAX_RTP_PAYLOAD_BYTES,
    ): List<Pair<ByteArray, Boolean>> {
        val rawNals = HevcRtpPacketizer.splitAnnexBNals(annexB)
        if (rawNals.isEmpty()) return emptyList()

        val nalsToSend = ArrayList<ByteArray>(rawNals.size + 3)
        var hasIdr = false
        var hasVps = false
        var hasSps = false
        var hasPps = false

        for (nal in rawNals) {
            if (nal.size < 2) continue
            val nalType = (nal[0].toInt() ushr 1) and 0x3F
            when (nalType) {
                HevcRtpPacketizer.NAL_TYPE_VPS -> { cachedVps = nal; hasVps = true }
                HevcRtpPacketizer.NAL_TYPE_SPS -> { cachedSps = nal; hasSps = true }
                HevcRtpPacketizer.NAL_TYPE_PPS -> { cachedPps = nal; hasPps = true }
                HevcRtpPacketizer.NAL_TYPE_IDR_W_RADL, HevcRtpPacketizer.NAL_TYPE_IDR_N_LP -> hasIdr = true
            }
        }

        if (hasIdr) {
            val vps = if (hasVps) null else cachedVps
            val sps = if (hasSps) null else cachedSps
            val pps = if (hasPps) null else cachedPps
            // Non emettere mai un IDR mutilato privo di VPS/SPS/PPS (attendi CSD completo)
            val completeParamSets = (hasVps || vps != null) && (hasSps || sps != null) && (hasPps || pps != null)
            if (!completeParamSets) return emptyList()
            if (vps != null) nalsToSend.add(vps)
            if (sps != null) nalsToSend.add(sps)
            if (pps != null) nalsToSend.add(pps)
        }
        nalsToSend.addAll(rawNals)

        val maxFrag = maxPayloadBytes.coerceIn(64, HevcRtpPacketizer.MAX_RTP_PAYLOAD_BYTES)
        val out = ArrayList<Pair<ByteArray, Boolean>>()

        for (nal in nalsToSend) {
            if (nal.size < 2) continue
            if (nal.size <= maxFrag) {
                out.add(nal to false)
            } else {
                // RFC 7798 §4.4.3 Fragmentation Unit (FU, type 49)
                val nalType = (nal[0].toInt() ushr 1) and 0x3F
                val h0 = ((nal[0].toInt() and 0x81) or (HevcRtpPacketizer.NAL_TYPE_FU shl 1)).toByte()
                val h1 = nal[1]
                val fragBodyMax = maxFrag - 3 // 2 byte PayloadHdr + 1 byte FU header
                var off = 2 // salta header NAL originale (2 byte)
                while (off < nal.size) {
                    val isFirst = (off == 2)
                    val len = minOf(fragBodyMax, nal.size - off)
                    val isLastFrag = (off + len) == nal.size
                    var fuHdr = nalType
                    if (isFirst) fuHdr = fuHdr or 0x80 // S bit
                    if (isLastFrag) fuHdr = fuHdr or 0x40 // E bit

                    val pkt = ByteArray(3 + len)
                    pkt[0] = h0
                    pkt[1] = h1
                    pkt[2] = fuHdr.toByte()
                    System.arraycopy(nal, off, pkt, 3, len)
                    out.add(pkt to false)
                    off += len
                }
            }
        }

        if (out.isNotEmpty()) {
            val lastIdx = out.lastIndex
            out[lastIdx] = out[lastIdx].first to true
        }
        return out
    }
}

/**
 * Packetizer HEVC conforme a RFC 7798 (Single NAL Unit + Fragmentation Units FU type 49).
 * Mantiene una sessione predefinita per retrocompatibilità; i flussi paralleli usano
 * [HevcRtpPacketizerSession] separate.
 */
object HevcRtpPacketizer {
    const val PT_HEVC_VIDEO = 98
    const val NAL_TYPE_VPS = 32
    const val NAL_TYPE_SPS = 33
    const val NAL_TYPE_PPS = 34
    const val NAL_TYPE_IDR_W_RADL = 19
    const val NAL_TYPE_IDR_N_LP = 20
    const val NAL_TYPE_FU = 49

    /** Limite payload RTP HEVC per stare entro MTU 1200 byte con header RTP + ext + SRTP tag. */
    const val MAX_RTP_PAYLOAD_BYTES = 1130

    private val defaultSession = HevcRtpPacketizerSession()

    fun resetParameterSets() = defaultSession.resetParameterSets()

    fun hasParameterSets(): Boolean = defaultSession.hasParameterSets()

    fun packetizeAccessUnit(
        annexB: ByteArray,
        maxPayloadBytes: Int = MAX_RTP_PAYLOAD_BYTES,
    ): List<Pair<ByteArray, Boolean>> = defaultSession.packetizeAccessUnit(annexB, maxPayloadBytes)

    /** Estrae le NAL unit da un bitstream Annex-B (senza start code). */
    fun splitAnnexBNals(annexB: ByteArray): List<ByteArray> {
        val nals = ArrayList<ByteArray>()
        var i = 0
        var nalStart = -1
        while (i < annexB.size) {
            val scLen = startCodeLength(annexB, i)
            if (scLen > 0) {
                if (nalStart >= 0 && i > nalStart) {
                    nals.add(annexB.copyOfRange(nalStart, i))
                }
                i += scLen
                nalStart = i
            } else {
                i++
            }
        }
        if (nalStart >= 0 && nalStart < annexB.size) {
            nals.add(annexB.copyOfRange(nalStart, annexB.size))
        }
        return nals
    }

    private fun startCodeLength(data: ByteArray, offset: Int): Int {
        if (offset + 3 < data.size &&
            data[offset].toInt() == 0 && data[offset + 1].toInt() == 0 &&
            data[offset + 2].toInt() == 0 && data[offset + 3].toInt() == 1
        ) return 4
        if (offset + 2 < data.size &&
            data[offset].toInt() == 0 && data[offset + 1].toInt() == 0 &&
            data[offset + 2].toInt() == 1
        ) return 3
        return 0
    }

    /** Utility per convertire NAL unit in Annex-B (usato nei test incrociati). */
    fun toAnnexB(nals: List<ByteArray>): ByteArray {
        val baos = ByteArrayOutputStream()
        for (n in nals) {
            baos.write(byteArrayOf(0, 0, 0, 1))
            baos.write(n)
        }
        return baos.toByteArray()
    }
}
