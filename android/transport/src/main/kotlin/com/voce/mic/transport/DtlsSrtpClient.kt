// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.transport

import android.net.Network
import android.util.Log
import org.bouncycastle.tls.AlertDescription
import org.bouncycastle.tls.Certificate
import org.bouncycastle.tls.DTLSClientProtocol
import org.bouncycastle.tls.DTLSTransport
import org.bouncycastle.tls.DatagramTransport
import org.bouncycastle.tls.DefaultTlsClient
import org.bouncycastle.tls.ExporterLabel
import org.bouncycastle.tls.ProtocolVersion
import org.bouncycastle.tls.SRTPProtectionProfile
import org.bouncycastle.tls.TlsAuthentication
import org.bouncycastle.tls.TlsFatalAlert
import org.bouncycastle.tls.TlsSRTPUtils
import org.bouncycastle.tls.TlsServerCertificate
import org.bouncycastle.tls.TlsSession
import org.bouncycastle.tls.UseSRTPData
import org.bouncycastle.tls.crypto.impl.bc.BcTlsCrypto
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.SocketTimeoutException
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Hashtable
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.locks.LockSupport
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock

data class DtlsSessionReady(
    val pcName: String,
    val ssrc: Long,
    val videoSsrc: Long = ssrc + 1L,
    val screenSsrc: Long = ssrc + 2L,
    val reconnectSecret: String? = null,
)

data class HeartbeatAck(
    val bufMs: Double,
    val lossPct: Double,
    val jitterMs: Double,
)

/**
 * Client UDP DTLS 1.2 + SRTP (RFC 5764 / RFC 7714 AEAD_AES_128_GCM).
 * - Un solo socket UDP con demux RFC 7983 (20..63 -> DTLS, 128..191 -> SRTP).
 * - Verifica pin SHA-256 del certificato server del PC prima del completamento handshake.
 * - Autentica il telefono con il segreto monouso `tok` dentro DTLS prima di inviare audio.
 * - Nessun fallback in chiaro.
 */
class DtlsSrtpClient(
    private val payload: QrPairingPayload,
    private val network: Network?,
    private val deviceModel: String,
    private val wifiFreqMhz: Int = 0,
    private val wifiStd: String = "",
) : AutoCloseable {
    private val tag = "VoceDtlsClient"
    private val connected = AtomicBoolean(false)
    private val closed = AtomicBoolean(false)

    private var socket: DatagramSocket? = null
    private var dtlsTransport: DTLSTransport? = null
    private var rxThread: Thread? = null
    private val dtlsRxQueue = LinkedBlockingQueue<ByteArray>(256)
    private val dtlsSendLock = Any()
    // Fair lock: le ritrasmissioni NACK non devono affamare il thread encoder video.
    private val udpSendLock = ReentrantLock(true)
    private var srtpOut: SrtpAesGcmCipher? = null
    private var srtpCameraOut: SrtpAesGcmCipher? = null
    private var srtpScreenOut: SrtpAesGcmCipher? = null

    private var ssrc: Long = 0L
    private var cameraSsrc: Long = 1L
    private var screenSsrc: Long = 2L
    private var seq = 0
    private var timestamp = 0L
    private var roc = 0L
    private var cameraSeq = 0
    private var cameraRoc = 0L
    private var screenSeq = 0
    private var screenRoc = 0L
    private var lastRxMs = 0L

    @Volatile
    var onControlMessage: ((String) -> Unit)? = null

    private val rtpHeader = ByteArray(RtpPacket.HEADER_SIZE)
    private val pcm16 = ShortArray(RtpPacket.FRAME_SAMPLES)
    private val payloadBe = ByteArray(RtpPacket.PAYLOAD_SIZE)
    private val controlRxBuf = ByteArray(2048)
    private val audioDatagram = DatagramPacket(ByteArray(0), 0)
    private val cameraDatagram = DatagramPacket(ByteArray(0), 0)
    private val screenDatagram = DatagramPacket(ByteArray(0), 0)
    private val cameraPacketizer = HevcRtpPacketizerSession()
    private val screenPacketizer = HevcRtpPacketizerSession()

    @Volatile
    var lastAck: HeartbeatAck = HeartbeatAck(0.0, 0.0, 0.0)
        private set

    fun isConnected(): Boolean = connected.get() && !closed.get()
    fun msSinceLastAck(): Long = if (lastRxMs == 0L) 0L else System.currentTimeMillis() - lastRxMs

    @Volatile
    private var cameraPacketsSentCount = 0L
    @Volatile
    private var screenPacketsSentCount = 0L
    val videoPacketsSentTotal: Long get() = cameraPacketsSentCount
    val screenPacketsSentTotal: Long get() = screenPacketsSentCount

    @Volatile
    private var videoPacketsRetransmittedCount = 0L
    val videoPacketsRetransmittedTotal: Long get() = videoPacketsRetransmittedCount

    private val audioRetxBuffer = VideoRetransmissionBuffer(capacity = 64, maxPacketBytes = 1500)
    private val cameraRetxBuffer = VideoRetransmissionBuffer()
    private val screenRetxBuffer = VideoRetransmissionBuffer()
    private val retxCopy = ByteArray(VideoRetransmissionBuffer.DEFAULT_MAX_PACKET_BYTES)
    private val retxDatagram = DatagramPacket(ByteArray(0), 0)
    private val nackRangeRegex = Regex("""\[(\d+)\s*,\s*(\d+)\]""")

    /**
     * Esegue binding socket, handshake DTLS 1.2 con verifica pin SHA-256,
     * export chiavi SRTP RFC 5764/7714 e autenticazione `auth` -> `ready`.
     */
    fun connectAndAuthenticate(peerId: String = "", phoneFpHex: String = ""): DtlsSessionReady {
        val authJson = """{"type":"auth","sid":"${payload.sessionId}","tok":"${payload.token}",""" +
            """"peerId":"${escapeJson(peerId)}","phoneFp":"${escapeJson(phoneFpHex)}",""" +
            """"device":"${escapeJson(deviceModel)}","wifiFreqMhz":$wifiFreqMhz,"wifiStd":"${escapeJson(wifiStd)}"}""" + "\n"
        return connectAndAuthenticateInternal(authJson)
    }

    /**
     * Riconnessione automatica senza QR per PC già abbinato: usa lo stesso handshake DTLS 1.2
     * con pin SHA-256 del certificato PC e invia `auth_trusted` con segreto cifrato salvato in Keystore.
     */
    fun connectAndAuthenticateTrusted(
        peerId: String,
        phoneFpHex: String,
        reconnectSecretHex: String,
    ): DtlsSessionReady {
        val authJson = """{"type":"auth_trusted","peerId":"${escapeJson(peerId)}","phoneFp":"${escapeJson(phoneFpHex)}",""" +
            """"reconnectSecret":"${escapeJson(reconnectSecretHex)}",""" +
            """"device":"${escapeJson(deviceModel)}","wifiFreqMhz":$wifiFreqMhz,"wifiStd":"${escapeJson(wifiStd)}"}""" + "\n"
        return connectAndAuthenticateInternal(authJson)
    }

    private fun connectAndAuthenticateInternal(authJson: String): DtlsSessionReady {
        val sock = DatagramSocket()
        sock.soTimeout = 100
        sock.trafficClass = 0xB8 // DSCP EF (low latency voice)
        runCatching { sock.sendBufferSize = 8 * 1024 * 1024 }
        runCatching { sock.receiveBufferSize = 1024 * 1024 }
        if (network != null) {
            network.bindSocket(sock)
        }
        val remoteAddr = InetSocketAddress(InetAddress.getByName(payload.ip), payload.port)
        sock.connect(remoteAddr)
        socket = sock

        // Thread ricezione con demux RFC 7983
        rxThread = Thread({
            val buf = ByteArray(2048)
            val pkt = DatagramPacket(buf, buf.size)
            while (!closed.get()) {
                try {
                    sock.receive(pkt)
                    val len = pkt.length
                    if (len <= 0) continue
                    val first = buf[0].toInt() and 0xFF
                    if (first in 20..63) {
                        dtlsRxQueue.offer(buf.copyOf(len))
                    }
                } catch (_: SocketTimeoutException) {
                } catch (t: Throwable) {
                    if (!closed.get()) Log.w(tag, "Errore RX UDP: ${t.message}")
                    break
                }
            }
        }, "Voce-UdpRx").also {
            it.isDaemon = true
            it.start()
        }

        val transport = UdpMuxDatagramTransport(sock, dtlsRxQueue)
        val crypto = BcTlsCrypto(SecureRandom())
        val expectedFp = payload.certFingerprintSha256Hex.lowercase()
        var exportedEkm: ByteArray? = null

        val tlsClient = object : DefaultTlsClient(crypto) {
            override fun getSupportedVersions(): Array<ProtocolVersion> =
                ProtocolVersion.DTLSv12.only()

            override fun getClientExtensions(): Hashtable<Int, ByteArray> {
                @Suppress("UNCHECKED_CAST")
                val exts = (super.getClientExtensions() ?: Hashtable<Any, Any>()) as Hashtable<Int, ByteArray>
                val srtpData = UseSRTPData(
                    intArrayOf(SRTPProtectionProfile.SRTP_AEAD_AES_128_GCM),
                    ByteArray(0),
                )
                TlsSRTPUtils.addUseSRTPExtension(exts, srtpData)
                return exts
            }

            override fun processServerExtensions(serverExtensions: Hashtable<*, *>?) {
                @Suppress("UNCHECKED_CAST")
                val raw = serverExtensions as? Hashtable<Any, Any>
                super.processServerExtensions(raw)
                @Suppress("UNCHECKED_CAST")
                val srtp = TlsSRTPUtils.getUseSRTPExtension(serverExtensions as? Hashtable<Int, ByteArray>)
                    ?: throw TlsFatalAlert(AlertDescription.missing_extension)
                if (srtp.protectionProfiles.isEmpty() ||
                    srtp.protectionProfiles[0] != SRTPProtectionProfile.SRTP_AEAD_AES_128_GCM
                ) {
                    throw TlsFatalAlert(AlertDescription.illegal_parameter)
                }
            }

            override fun getAuthentication(): TlsAuthentication = object : TlsAuthentication {
                override fun notifyServerCertificate(serverCertificate: TlsServerCertificate) {
                    val cert: Certificate = serverCertificate.certificate
                    if (cert.isEmpty) {
                        throw TlsFatalAlert(AlertDescription.bad_certificate)
                    }
                    val der = cert.getCertificateAt(0).encoded
                    val actualFp = sha256Hex(der)
                    if (!MessageDigest.isEqual(
                            actualFp.toByteArray(Charsets.US_ASCII),
                            expectedFp.toByteArray(Charsets.US_ASCII),
                        )
                    ) {
                        Log.e(tag, "ERR_FINGERPRINT_MISMATCH: impronta certificato PC non corrisponde al QR.")
                        throw TlsFatalAlert(AlertDescription.bad_certificate)
                    }
                }

                override fun getClientCredentials(
                    certificateRequest: org.bouncycastle.tls.CertificateRequest?,
                ) = null
            }

            override fun notifyHandshakeComplete() {
                super.notifyHandshakeComplete()
                exportedEkm = context.exportKeyingMaterial(ExporterLabel.dtls_srtp, null, 56)
            }
        }

        val protocol = DTLSClientProtocol()
        val dtls = protocol.connect(tlsClient, transport)
        dtlsTransport = dtls

        val ekm = exportedEkm ?: throw IllegalStateException("Export chiavi SRTP non riuscito.")
        // clientKey(16) || serverKey(16) || clientSalt(12) || serverSalt(12)
        val clientMasterKey = ekm.copyOfRange(0, 16)
        val clientMasterSalt = ekm.copyOfRange(32, 44)
        val (kE, kS) = SrtpAesGcmCipher.deriveSessionKeys(clientMasterKey, clientMasterSalt)
        clientMasterKey.fill(0)
        clientMasterSalt.fill(0)
        ekm.fill(0)
        srtpOut = SrtpAesGcmCipher(kE, kS)
        srtpCameraOut = SrtpAesGcmCipher(kE, kS)
        srtpScreenOut = SrtpAesGcmCipher(kE, kS)

        // Autenticazione nel canale DTLS cifrato
        val authBytes = authJson.toByteArray(Charsets.UTF_8)
        dtls.send(authBytes, 0, authBytes.size)

        // Attendi risposta {"type":"ready","pcName":"...","ssrc":...,"reconnectSecret":"..."}
        val rxBuf = ByteArray(2048)
        val deadline = System.currentTimeMillis() + 5000L
        var ready: DtlsSessionReady? = null
        while (System.currentTimeMillis() < deadline && ready == null) {
            val n = dtls.receive(rxBuf, 0, rxBuf.size, 500)
            if (n > 0) {
                val msg = String(rxBuf, 0, n, Charsets.UTF_8).trim()
                if (msg.contains("\"type\":\"ready\"")) {
                    val pcName = extractJsonString(msg, "pcName") ?: payload.pcName
                    val parsedSsrc = extractJsonLong(msg, "ssrc") ?: 1L
                    val parsedVideoSsrc = extractJsonLong(msg, "videoSsrc") ?: (parsedSsrc + 1L)
                    val parsedScreenSsrc = extractJsonLong(msg, "screenSsrc") ?: (parsedVideoSsrc + 1L)
                    val parsedSecret = extractJsonString(msg, "reconnectSecret")
                    ssrc = parsedSsrc
                    cameraSsrc = parsedVideoSsrc
                    screenSsrc = parsedScreenSsrc
                    ready = DtlsSessionReady(pcName, parsedSsrc, parsedVideoSsrc, parsedScreenSsrc, parsedSecret)
                } else if (msg.contains("\"type\":\"error\"")) {
                    val errCode = extractJsonString(msg, "code") ?: "ERR_AUTH"
                    val errMsg = extractJsonString(msg, "message") ?: "Autenticazione rifiutata."
                    throw IllegalStateException("$errCode: $errMsg")
                }
            }
        }
        val finalReady = ready ?: throw IllegalStateException("Timeout in attesa di conferma dal PC.")
        lastRxMs = System.currentTimeMillis()
        connected.set(true)
        return finalReady
    }

    /**
     * Invia un frame OPUS (PT 111) con estensione RFC 8285 captureNs autenticata in SRTP.
     */
    fun sendOpusFrame(opusPayload: ByteArray, captureNs: Long, marker: Boolean = false) {
        val cipher = srtpOut ?: return
        val sock = socket ?: return
        if (!isConnected()) return

        val hdr = RtpPacket.writeHeaderWithCaptureNs(
            sequenceNumber = seq,
            timestamp = timestamp,
            ssrc = ssrc,
            captureNs = captureNs,
            marker = marker,
            payloadType = RtpPacket.PAYLOAD_TYPE_OPUS,
        )
        val curAudioSeq = seq
        val srtpPacket = cipher.protect(hdr, opusPayload, roc)
        udpSendLock.withLock {
            audioDatagram.setData(srtpPacket, 0, srtpPacket.size)
            sock.send(audioDatagram)
        }
        audioRetxBuffer.store(curAudioSeq, srtpPacket)
        seq = (seq + 1) and 0xFFFF
        if (seq == 0) roc++
        timestamp = (timestamp + RtpPacket.FRAME_SAMPLES) and 0xFFFFFFFFL
    }

    fun resetVideoStreamState(isScreen: Boolean) {
        if (isScreen) {
            screenPacketizer.resetParameterSets()
            screenRetxBuffer.clear()
        } else {
            cameraPacketizer.resetParameterSets()
            cameraRetxBuffer.clear()
        }
    }

    /**
     * Invia un Access Unit HEVC conforme a RFC 7798 (PT 98, Single NAL / FU) sul canale
     * indipendente Camera o Schermo (SSRC, seq, ROC, packetizer e retxBuffer isolati).
     */
    fun sendHevcAccessUnit(
        annexB: ByteArray,
        captureNs: Long,
        rtpTs90k: Long,
        isScreen: Boolean = false,
    ): Boolean {
        val cipher = (if (isScreen) srtpScreenOut else srtpCameraOut) ?: return false
        val sock = socket ?: return false
        if (!isConnected()) return false

        val packetizer = if (isScreen) screenPacketizer else cameraPacketizer
        val packets = packetizer.packetizeAccessUnit(annexB)
        if (packets.isEmpty()) return false

        val retx = if (isScreen) screenRetxBuffer else cameraRetxBuffer
        val dgram = if (isScreen) screenDatagram else cameraDatagram
        val streamSsrc = if (isScreen) screenSsrc else cameraSsrc

        // Pacing uniforme fuori da udpSendLock: evita di bloccare Audio e l'altro stream video
        val startNs = System.nanoTime()
        val spreadNs = if (packets.size <= 16) 0L else minOf(8_000_000L, packets.size * 50_000L)
        val stride = if (packets.size <= 48) 4 else 8
        var sent = 0
        for ((payloadBytes, isLast) in packets) {
            if (spreadNs > 0L && sent > 0 && sent % stride == 0) {
                val remaining = startNs + spreadNs * sent / packets.size - System.nanoTime()
                if (remaining > 0) LockSupport.parkNanos(remaining)
            }
            sent++
            val curSeq = if (isScreen) screenSeq else cameraSeq
            val curRoc = if (isScreen) screenRoc else cameraRoc
            val hdr = RtpPacket.writeHeaderWithCaptureNs(
                sequenceNumber = curSeq,
                timestamp = rtpTs90k and 0xFFFFFFFFL,
                ssrc = streamSsrc,
                captureNs = captureNs,
                marker = isLast,
                payloadType = HevcRtpPacketizer.PT_HEVC_VIDEO,
            )
            val srtpPacket = cipher.protect(hdr, payloadBytes, curRoc)
            try {
                udpSendLock.withLock {
                    dgram.setData(srtpPacket, 0, srtpPacket.size)
                    sock.send(dgram)
                }
            } catch (io: IOException) {
                Log.w(tag, "sendHevcAccessUnit(${if (isScreen) "screen" else "camera"}) interrotta al pacchetto $sent/${packets.size}: ${io.message}")
                return false
            }
            retx.store(curSeq, srtpPacket)
            if (isScreen) {
                screenPacketsSentCount++
                screenSeq = (screenSeq + 1) and 0xFFFF
                if (screenSeq == 0) screenRoc++
            } else {
                cameraPacketsSentCount++
                cameraSeq = (cameraSeq + 1) and 0xFFFF
                if (cameraSeq == 0) cameraRoc++
            }
        }
        return true
    }

    /**
     * Invia un Access Unit APV con header privato 32 byte (PT 97) sul canale Camera.
     */
    fun sendApvAccessUnit(epoch: Int, frameId: Long, captureNs: Long, auBytes: ByteArray, isKeyFrame: Boolean, isHdrHlg10: Boolean, rtpTs90k: Long) {
        val cipher = srtpCameraOut ?: return
        val sock = socket ?: return
        if (!isConnected()) return

        val packets = VideoRtpPacketizer.fragmentAccessUnit(epoch, frameId, captureNs, auBytes, isKeyFrame, isHdrHlg10)
        for ((idx, payloadBytes) in packets.withIndex()) {
            val isLast = idx == packets.lastIndex
            val curSeq = cameraSeq
            val hdr = RtpPacket.writeHeaderWithCaptureNs(
                sequenceNumber = curSeq,
                timestamp = rtpTs90k and 0xFFFFFFFFL,
                ssrc = cameraSsrc,
                captureNs = captureNs,
                marker = isLast,
                payloadType = VideoRtpPacketizer.PT_APV_VIDEO,
            )
            val srtpPacket = cipher.protect(hdr, payloadBytes, cameraRoc)
            udpSendLock.withLock {
                cameraDatagram.setData(srtpPacket, 0, srtpPacket.size)
                sock.send(cameraDatagram)
            }
            cameraRetxBuffer.store(curSeq, srtpPacket)
            cameraPacketsSentCount++
            cameraSeq = (cameraSeq + 1) and 0xFFFF
            if (cameraSeq == 0) cameraRoc++
        }
    }

    /**
     * Risponde a un NACK del PC ritrasmettendo i pacchetti SRTP originali
     * (stesso header/tag) dal buffer Audio, Camera o Schermo richiesto.
     */
    private fun handleNackMessage(msg: String) {
        val sock = socket ?: return
        if (!isConnected()) return
        val isAudio = msg.contains("\"stream\":\"audio\"", ignoreCase = true) ||
            msg.contains("\"stream\": \"audio\"", ignoreCase = true)
        val isScreen = msg.contains("\"stream\":\"screen\"", ignoreCase = true) ||
            msg.contains("\"stream\": \"screen\"", ignoreCase = true)
        val retx = when {
            isAudio -> audioRetxBuffer
            isScreen -> screenRetxBuffer
            else -> cameraRetxBuffer
        }
        val streamLabel = when {
            isAudio -> "audio"
            isScreen -> "screen"
            else -> "camera"
        }
        var requested = 0
        var resent = 0
        var burstCount = 0
        for (m in nackRangeRegex.findAll(msg)) {
            val start = m.groupValues[1].toIntOrNull() ?: continue
            val end = m.groupValues[2].toIntOrNull() ?: continue
            val count = ((end - start) and 0xFFFF) + 1
            if (count > VideoRetransmissionBuffer.DEFAULT_CAPACITY) continue
            requested += count
            var seq = start and 0xFFFF
            repeat(count) {
                val len = retx.copyTo(seq, retxCopy)
                if (len > 0) {
                    try {
                        udpSendLock.withLock {
                            retxDatagram.setData(retxCopy, 0, len)
                            sock.send(retxDatagram)
                        }
                        videoPacketsRetransmittedCount++
                        resent++
                        burstCount++
                        if (!isAudio && burstCount >= 8) {
                            burstCount = 0
                            LockSupport.parkNanos(80_000L)
                        }
                    } catch (io: IOException) {
                        Log.w(tag, "NACK ritrasmissione interrotta: ${io.message}")
                        return
                    }
                }
                seq = (seq + 1) and 0xFFFF
            }
        }
        if (requested > 0) Log.d(tag, "NACK($streamLabel) richiesti=$requested ritrasmessi=$resent")
    }

    fun sendControlJson(json: String): Boolean {
        val dtls = dtlsTransport ?: return false
        if (!isConnected()) return false
        val raw = if (json.endsWith("\n")) json else "$json\n"
        val bytes = raw.toByteArray(Charsets.UTF_8)
        return runCatching {
            synchronized(dtlsSendLock) { dtls.send(bytes, 0, bytes.size) }
        }.isSuccess
    }

    fun sendAudioFrame(samples480: FloatArray, marker: Boolean = false) {
        val cipher = srtpOut ?: return
        val sock = socket ?: return
        if (!isConnected()) return

        RtpPacket.floatToPcm16(samples480, pcm16, RtpPacket.FRAME_SAMPLES)
        RtpPacket.writePcmBigEndian(pcm16, payloadBe, 0, RtpPacket.FRAME_SAMPLES)
        RtpPacket.writeHeader(rtpHeader, 0, seq, timestamp, ssrc, marker = marker, payloadType = RtpPacket.PAYLOAD_TYPE_L16)
        val srtpPacket = cipher.protect(rtpHeader, payloadBe, roc)

        udpSendLock.withLock {
            sock.send(DatagramPacket(srtpPacket, srtpPacket.size))
        }

        seq = (seq + 1) and 0xFFFF
        if (seq == 0) roc++
        timestamp = (timestamp + RtpPacket.FRAME_SAMPLES) and 0xFFFFFFFFL
    }

    fun sendHeartbeat(muted: Boolean, backend: String, inferMs: Double, wifiFreqMhz: Int, wifiStd: String) {
        val dtls = dtlsTransport ?: return
        if (!isConnected()) return
        val json = """{"type":"hb","t":${System.currentTimeMillis()},"muted":$muted,""" +
            """"backend":"${escapeJson(backend)}","inferMs":${"%.2f".format(java.util.Locale.US, inferMs)},""" +
            """"wifiFreqMhz":$wifiFreqMhz,"wifiStd":"${escapeJson(wifiStd)}"}""" + "\n"
        val bytes = json.toByteArray(Charsets.UTF_8)
        runCatching {
            synchronized(dtlsSendLock) { dtls.send(bytes, 0, bytes.size) }
        }
    }

    fun pollControlMessages() {
        val dtls = dtlsTransport ?: return
        if (!isConnected()) return
        val buf = controlRxBuf
        while (true) {
            val n = try {
                dtls.receive(buf, 0, buf.size, 1)
            } catch (_: Throwable) {
                break
            }
            if (n <= 0) break
            val raw = String(buf, 0, n, Charsets.UTF_8).trim()
            for (msg in raw.split('\n')) {
                val line = msg.trim()
                if (line.isEmpty()) continue
                if (line.contains("\"type\":\"hb_ack\"")) {
                    lastRxMs = System.currentTimeMillis()
                    lastAck = HeartbeatAck(
                        bufMs = extractJsonDouble(line, "bufMs") ?: 0.0,
                        lossPct = extractJsonDouble(line, "lossPct") ?: 0.0,
                        jitterMs = extractJsonDouble(line, "jitterMs") ?: 0.0,
                    )
                } else if (line.contains("\"type\":\"stop\"")) {
                    connected.set(false)
                    return
                } else if (line.contains("\"type\":\"nack\"")) {
                    lastRxMs = System.currentTimeMillis()
                    runCatching { handleNackMessage(line) }
                } else {
                    lastRxMs = System.currentTimeMillis()
                    onControlMessage?.invoke(line)
                }
            }
        }
    }

    override fun close() {
        if (!closed.compareAndSet(false, true)) return
        connected.set(false)
        runCatching {
            val stopMsg = "{\"type\":\"stop\",\"reason\":\"user_stop\"}\n".toByteArray(Charsets.UTF_8)
            synchronized(dtlsSendLock) { dtlsTransport?.send(stopMsg, 0, stopMsg.size) }
        }
        runCatching { dtlsTransport?.close() }
        dtlsTransport = null
        runCatching { srtpOut?.clearKeys() }
        srtpOut = null
        runCatching { srtpCameraOut?.clearKeys() }
        srtpCameraOut = null
        runCatching { srtpScreenOut?.clearKeys() }
        srtpScreenOut = null
        audioRetxBuffer.clear()
        cameraRetxBuffer.clear()
        screenRetxBuffer.clear()
        cameraPacketizer.resetParameterSets()
        screenPacketizer.resetParameterSets()
        runCatching { socket?.close() }
        socket = null
        runCatching { rxThread?.join(200) }
        rxThread = null
    }

    private fun sha256Hex(data: ByteArray): String =
        MessageDigest.getInstance("SHA-256").digest(data).joinToString("") { "%02x".format(it) }

    private fun escapeJson(s: String): String =
        s.replace("\\", "\\\\").replace("\"", "\\\"").replace("\n", " ")

    private fun extractJsonString(json: String, key: String): String? =
        Regex(""""$key"\s*:\s*"([^"]*)"""").find(json)?.groupValues?.get(1)

    private fun extractJsonLong(json: String, key: String): Long? =
        Regex(""""$key"\s*:\s*(\d+)""").find(json)?.groupValues?.get(1)?.toLongOrNull()

    private fun extractJsonDouble(json: String, key: String): Double? =
        Regex(""""$key"\s*:\s*([0-9]+(?:\.[0-9]+)?)""").find(json)?.groupValues?.get(1)?.toDoubleOrNull()

    private class UdpMuxDatagramTransport(
        private val socket: DatagramSocket,
        private val rxQueue: LinkedBlockingQueue<ByteArray>,
    ) : DatagramTransport {
        override fun getReceiveLimit(): Int = 1450
        override fun getSendLimit(): Int = 1400

        override fun receive(buf: ByteArray, off: Int, len: Int, waitMillis: Int): Int {
            val data = rxQueue.poll(waitMillis.toLong().coerceAtLeast(1L), TimeUnit.MILLISECONDS)
                ?: throw SocketTimeoutException()
            val copy = minOf(len, data.size)
            System.arraycopy(data, 0, buf, off, copy)
            return copy
        }

        override fun send(buf: ByteArray, off: Int, len: Int) {
            if (socket.isClosed) throw IOException("Socket chiuso")
            socket.send(DatagramPacket(buf, off, len))
        }

        override fun close() {
            // Chiusura gestita dal proprietario
        }
    }
}
