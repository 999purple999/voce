// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.transport

import android.content.Context
import android.content.Intent
import android.provider.Settings
import android.util.Log
import org.json.JSONObject
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.SocketTimeoutException
import java.util.concurrent.atomic.AtomicBoolean

enum class AndroidUsbStatus {
    NO_USB_INTERFACE,
    INTERFACE_UP_WAITING_PC,
    PC_DISCOVERED,
    PAUSED,
}

data class DiscoveredUsbPc(
    val peerId: String,
    val pcName: String,
    val pcFingerprintHex: String,
    val pcIp: String,
    val dtlsPort: Int,
    val nonceHex: String,
    val localUsbIp: String,
    val interfaceName: String,
)

data class UsbPairAccept(
    val nonceHex: String,
    val sessionId: String,
    val token: String,
    val pcFingerprintHex: String,
    val pcIp: String,
    val dtlsPort: Int,
    val pcName: String,
    val expiresAtEpochSec: Long,
)

data class UsbDiscoveryState(
    val status: AndroidUsbStatus = AndroidUsbStatus.NO_USB_INTERFACE,
    val interfaceName: String = "",
    val localIp: String = "",
    val discoveredPc: DiscoveredUsbPc? = null,
    val messageIt: String = "Collega un cavo dati USB-C e abilita Tethering USB per connetterti senza QR.",
)

/**
 * Rilevazione reale dell'interfaccia downstream di tethering USB Android (rndis* / usb* / ncm*)
 * e risposta al beacon UDP `voce-disc-v1` sulla porta 48721.
 * Non deduce MAI USB dalla sola ricarica o da un IP fisso.
 */
class UsbTetheringDiscovery(
    private val phonePeerId: String,
    private val phoneName: String,
    private val phoneFingerprintHex: String,
    private val onState: (UsbDiscoveryState) -> Unit,
    private val onPairAccept: ((UsbPairAccept) -> Unit)? = null,
) {
    companion object {
        const val DISCOVERY_PORT = 48721
        const val BEACON_VERSION = "voce-disc-v1"
        private const val TAG = "VoceUsbDisc"

        fun openUsbTetheringSettings(context: Context) {
            val candidates = listOf(
                Intent().setClassName("com.android.settings", "com.android.settings.TetherSettings"),
                Intent(Settings.ACTION_WIRELESS_SETTINGS),
                Intent(Settings.ACTION_SETTINGS),
            )
            for (intent in candidates) {
                intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                val ok = runCatching { context.startActivity(intent) }.isSuccess
                if (ok) return
            }
        }

        fun findDownstreamUsbInterface(): Pair<String, String>? {
            return runCatching {
                val list = NetworkInterface.getNetworkInterfaces() ?: return null
                for (ni in list) {
                    if (!ni.isUp || ni.isLoopback) continue
                    val name = ni.name.lowercase()
                    val isUsb = name.startsWith("rndis") || name.startsWith("usb") || name.startsWith("ncm")
                    if (!isUsb) continue
                    for (addr in ni.inetAddresses) {
                        if (addr is Inet4Address && !addr.isLoopbackAddress && addr.isSiteLocalAddress) {
                            return ni.name to (addr.hostAddress ?: continue)
                        }
                    }
                }
                null
            }.getOrNull()
        }
    }

    private val running = AtomicBoolean(false)
    private val paused = AtomicBoolean(false)
    private var worker: Thread? = null
    @Volatile
    private var activeSocket: DatagramSocket? = null

    fun start() {
        if (!running.compareAndSet(false, true)) return
        worker = Thread({ loop() }, "Voce-UsbDiscovery").apply {
            isDaemon = true
            start()
        }
    }

    fun setPaused(value: Boolean) {
        paused.set(value)
        if (value) {
            onState(UsbDiscoveryState(AndroidUsbStatus.PAUSED, messageIt = "Ricerca USB in pausa."))
        }
    }

    fun searchNow() {
        runCatching { activeSocket?.close() }
    }

    fun stop() {
        if (!running.compareAndSet(true, false)) return
        runCatching { activeSocket?.close() }
        runCatching { worker?.join(300) }
        worker = null
        activeSocket = null
    }

    private fun loop() {
        while (running.get()) {
            if (paused.get()) {
                try { Thread.sleep(500) } catch (_: InterruptedException) { break }
                continue
            }

            val usb = findDownstreamUsbInterface()
            if (usb == null) {
                onState(
                    UsbDiscoveryState(
                        status = AndroidUsbStatus.NO_USB_INTERFACE,
                        messageIt = "Nessuna rete USB-C rilevata. Usa un cavo dati e abilita Tethering USB nelle impostazioni.",
                    ),
                )
                try { Thread.sleep(1500) } catch (_: InterruptedException) { break }
                continue
            }

            val (ifName, localIp) = usb
            onState(
                UsbDiscoveryState(
                    status = AndroidUsbStatus.INTERFACE_UP_WAITING_PC,
                    interfaceName = ifName,
                    localIp = localIp,
                    messageIt = "Rete USB attiva ($ifName · $localIp). In attesa di VOCE Studio sul PC...",
                ),
            )

            try {
                DatagramSocket(null).use { sock ->
                    activeSocket = sock
                    sock.reuseAddress = true
                    sock.soTimeout = 2000
                    sock.bind(InetSocketAddress(localIp, DISCOVERY_PORT))
                    val rxBuf = ByteArray(2048)
                    val pkt = DatagramPacket(rxBuf, rxBuf.size)
                    while (running.get() && !paused.get()) {
                        try {
                            pkt.length = rxBuf.size
                            sock.receive(pkt)
                            val text = String(pkt.data, pkt.offset, pkt.length, Charsets.UTF_8)
                            val remoteIp = pkt.address.hostAddress ?: ""
                            val accept = parsePairAccept(text, remoteIp)
                            if (accept != null) {
                                onPairAccept?.invoke(accept)
                                continue
                            }
                            val pc = parsePcBeacon(text, remoteIp, localIp, ifName) ?: continue
                            // Rispondi unicast con beacon phone
                            val reply = JSONObject()
                                .put("v", BEACON_VERSION)
                                .put("role", "phone")
                                .put("peerId", phonePeerId)
                                .put("name", phoneName)
                                .put("fp", phoneFingerprintHex)
                                .put("dtlsPort", pc.dtlsPort)
                                .put("nonce", pc.nonceHex)
                                .put("ts", System.currentTimeMillis() / 1000L)
                                .toString()
                                .toByteArray(Charsets.UTF_8)
                            sock.send(DatagramPacket(reply, reply.size, pkt.address, pkt.port))
                            onState(
                                UsbDiscoveryState(
                                    status = AndroidUsbStatus.PC_DISCOVERED,
                                    interfaceName = ifName,
                                    localIp = localIp,
                                    discoveredPc = pc,
                                    messageIt = "Trovato ${pc.pcName} via USB-C (${pc.pcIp}).",
                                ),
                            )
                        } catch (_: SocketTimeoutException) {
                            // Ricontrolla se l'interfaccia USB è ancora presente
                            if (findDownstreamUsbInterface()?.second != localIp) break
                        }
                    }
                }
            } catch (t: Throwable) {
                if (running.get()) Log.d(TAG, "USB discovery reset: ${t.message}")
                try { Thread.sleep(1000) } catch (_: InterruptedException) { break }
            } finally {
                activeSocket = null
            }
        }
    }

    private fun parsePairAccept(json: String, remoteIp: String): UsbPairAccept? {
        return runCatching {
            val o = JSONObject(json)
            if (o.optString("v") != BEACON_VERSION) return null
            if (o.optString("role") != "pair_accept") return null
            val sid = o.optString("sid", "")
            val tok = o.optString("tok", "")
            val fp = o.optString("fp", "").lowercase()
            if (sid.length < 16 || tok.length < 32 || fp.length != 64) return null
            val nonce = o.optString("nonce")
            if (!nonce.matches(Regex("[0-9a-f]{32}"))) return null
            UsbPairAccept(
                nonceHex = nonce,
                sessionId = sid,
                token = tok,
                pcFingerprintHex = fp,
                pcIp = remoteIp,
                dtlsPort = o.optInt("dtlsPort", 48720),
                pcName = o.optString("name", "PC Windows"),
                expiresAtEpochSec = o.optLong("exp", (System.currentTimeMillis() / 1000L) + 60L),
            )
        }.getOrNull()
    }

    private fun parsePcBeacon(json: String, remoteIp: String, localIp: String, ifName: String): DiscoveredUsbPc? {
        return runCatching {
            val o = JSONObject(json)
            if (o.optString("v") != BEACON_VERSION) return null
            if (o.optString("role") != "pc") return null
            val peerId = o.optString("peerId", "")
            val fp = o.optString("fp", "").lowercase()
            if (peerId.isEmpty() || !fp.matches(Regex("[0-9a-f]{64}")) || !o.optString("nonce").matches(Regex("[0-9a-f]{32}"))) return null
            DiscoveredUsbPc(
                peerId = peerId,
                pcName = o.optString("name", "PC"),
                pcFingerprintHex = fp,
                pcIp = remoteIp,
                dtlsPort = o.optInt("dtlsPort", 48720),
                nonceHex = o.optString("nonce", ""),
                localUsbIp = localIp,
                interfaceName = ifName,
            )
        }.getOrNull()
    }
}
