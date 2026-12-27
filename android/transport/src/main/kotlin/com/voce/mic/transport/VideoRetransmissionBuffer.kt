// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.transport

/**
 * Buffer circolare limitato dei pacchetti video SRTP gia' protetti, indicizzato per
 * numero di sequenza RTP (16 bit). Consente al client di rispondere a un NACK del PC
 * ritrasmettendo esattamente il pacchetto originale (stesso header, stesso tag GCM).
 *
 * Thread-safe: il thread encoder scrive, il thread di controllo legge/copia.
 */
class VideoRetransmissionBuffer(
    capacity: Int = DEFAULT_CAPACITY,
    private val maxPacketBytes: Int = DEFAULT_MAX_PACKET_BYTES,
) {
    private val mask: Int
    private val seqs: IntArray
    private val lens: IntArray
    private val slots: Array<ByteArray>
    private val lock = Any()

    init {
        require(capacity > 0 && (capacity and (capacity - 1)) == 0) {
            "capacity deve essere una potenza di due positiva."
        }
        require(maxPacketBytes >= 64) { "maxPacketBytes troppo piccolo." }
        mask = capacity - 1
        seqs = IntArray(capacity) { -1 }
        lens = IntArray(capacity)
        slots = Array(capacity) { ByteArray(maxPacketBytes) }
    }

    fun store(seq: Int, packet: ByteArray, length: Int = packet.size) {
        if (length <= 0 || length > maxPacketBytes || length > packet.size) return
        val maskedSeq = seq and 0xFFFF
        val slot = maskedSeq and mask
        synchronized(lock) {
            System.arraycopy(packet, 0, slots[slot], 0, length)
            lens[slot] = length
            seqs[slot] = maskedSeq
        }
    }

    /**
     * Copia il pacchetto richiesto in [dest] e ritorna la lunghezza, oppure 0 se
     * il numero di sequenza non e' piu' nel buffer o il pacchetto non e' disponibile.
     */
    fun copyTo(seq: Int, dest: ByteArray): Int {
        val maskedSeq = seq and 0xFFFF
        val slot = maskedSeq and mask
        synchronized(lock) {
            if (seqs[slot] != maskedSeq) return 0
            val len = lens[slot]
            if (len <= 0 || len > dest.size) return 0
            System.arraycopy(slots[slot], 0, dest, 0, len)
            return len
        }
    }

    fun clear() {
        synchronized(lock) {
            seqs.fill(-1)
            lens.fill(0)
        }
    }

    companion object {
        const val DEFAULT_CAPACITY = 1024
        const val DEFAULT_MAX_PACKET_BYTES = 1500
    }
}
