// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.transport

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.net.wifi.WifiInfo
import android.net.wifi.WifiManager
import android.net.wifi.WifiNetworkSpecifier
import android.net.wifi.WifiNetworkSuggestion
import android.util.Log
import org.json.JSONObject
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress

data class WifiLinkInfo(
    val ssid: String,
    val frequencyMhz: Int,
    val bandLabel: String,
    val standardLabel: String,
    val linkSpeedMbps: Int,
    val rssiDbm: Int,
)

/**
 * Connette il telefono all'hotspot del PC usando WifiNetworkSpecifier + ConnectivityManager.requestNetwork.
 * - Mantiene la callback attiva fino a [release].
 * - Espone [bindSocket] per collegare il socket UDP prima della connessione DTLS.
 * - Distingue banda, frequenza negoziata (MHz) e standard Wi-Fi effettivo da WifiInfo
 *   (senza dedurre mai 802.11ax dalla sola frequenza).
 */
class HotspotConnector(context: Context) {
    private val tag = "VoceHotspot"
    private val cm = context.getSystemService(ConnectivityManager::class.java)
    private val wifiManager = context.applicationContext.getSystemService(WifiManager::class.java)
    private var activeCallback: ConnectivityManager.NetworkCallback? = null
    @Volatile
    var activeNetwork: Network? = null
        private set

    companion object {
        const val HOTSPOT_DISCOVERY_PORT = 48722
        const val HOTSPOT_BEACON_VERSION = "voce-hs-v1"
    }

    /**
     * Registra un suggerimento Wi-Fi persistente per permettere al sistema di riassociarsi
     * automaticamente all'hotspot stabile del PC abbinato senza popup QR.
     * Non scrive mai credenziali nei log.
     */
    fun registerPersistentHotspotSuggestion(
        ssid: String,
        security: QrPairingPayload.WifiSecurity,
        passphrase: String,
    ) {
        if (security == QrPairingPayload.WifiSecurity.LAN || ssid.isBlank() || passphrase.length < 8) return
        val wm = wifiManager ?: return
        runCatching {
            val list = ArrayList<WifiNetworkSuggestion>()
            if (security == QrPairingPayload.WifiSecurity.WPA3 || security == QrPairingPayload.WifiSecurity.WPA3T) {
                list.add(
                    WifiNetworkSuggestion.Builder()
                        .setSsid(ssid)
                        .setWpa3Passphrase(passphrase)
                        .setIsAppInteractionRequired(false)
                        .setPriority(100)
                        .build(),
                )
            }
            if (security == QrPairingPayload.WifiSecurity.WPA2 || security == QrPairingPayload.WifiSecurity.WPA3T) {
                list.add(
                    WifiNetworkSuggestion.Builder()
                        .setSsid(ssid)
                        .setWpa2Passphrase(passphrase)
                        .setIsAppInteractionRequired(false)
                        .setPriority(99)
                        .build(),
                )
            }
            if (list.isNotEmpty()) {
                val status = wm.addNetworkSuggestions(list)
                Log.i(tag, "SUGGESTION_ADD ssid=$ssid sec=$security status=$status")
            }
        }.onFailure {
            Log.w(tag, "SUGGESTION_ADD_FAIL ssid=$ssid err=${it.javaClass.simpleName}")
        }
    }

    fun removePersistentHotspotSuggestion(ssid: String) {
        if (ssid.isBlank()) return
        val wm = wifiManager ?: return
        runCatching {
            val toRemove = listOf(
                WifiNetworkSuggestion.Builder().setSsid(ssid).build(),
            )
            wm.removeNetworkSuggestions(toRemove)
            Log.i(tag, "SUGGESTION_REMOVE ssid=$ssid")
        }
    }

    /**
     * Risolve gli IPv4 candidati del gateway/host su una rete Wi-Fi (dhcpServerAddress + route gateway).
     */
    fun resolveGatewayIpv4(network: Network?): List<String> {
        val out = LinkedHashSet<String>()
        val lp = if (network != null) cm?.getLinkProperties(network) else cm?.activeNetwork?.let { cm?.getLinkProperties(it) }
        if (lp != null) {
            val dhcp = lp.dhcpServerAddress
            if (dhcp is Inet4Address && !dhcp.isLoopbackAddress) {
                dhcp.hostAddress?.let(out::add)
            }
            for (route in lp.routes) {
                val gw = route.gateway
                if (gw is Inet4Address && !gw.isLoopbackAddress && !gw.isAnyLocalAddress) {
                    gw.hostAddress?.let(out::add)
                }
            }
        }
        return out.toList()
    }

    /**
     * Invia un probe UDP leggero `voce-hs-v1` (porta 48722) verso gli IP candidati per individuare
     * l'hotspot del PC abbinato e verificarne l'impronta SHA-256 prima di avviare DTLS.
     */
    fun probePcOnNetwork(
        network: Network?,
        candidateIps: List<String>,
        expectedFpHex: String,
        timeoutMs: Int = 500,
    ): Pair<String, Int>? {
        val normExpected = expectedFpHex.trim().lowercase()
        val probeBytes = """{"v":"$HOTSPOT_BEACON_VERSION","role":"probe"}""".toByteArray(Charsets.UTF_8)
        for (ip in candidateIps.distinct()) {
            if (ip.isBlank()) continue
            try {
                DatagramSocket().use { sock ->
                    sock.soTimeout = timeoutMs
                    if (network != null) network.bindSocket(sock)
                    val addr = InetAddress.getByName(ip)
                    sock.send(DatagramPacket(probeBytes, probeBytes.size, InetSocketAddress(addr, HOTSPOT_DISCOVERY_PORT)))
                    val buf = ByteArray(512)
                    val pkt = DatagramPacket(buf, buf.size)
                    sock.receive(pkt)
                    val text = String(pkt.data, pkt.offset, pkt.length, Charsets.UTF_8)
                    val json = JSONObject(text)
                    if (json.optString("v") == HOTSPOT_BEACON_VERSION &&
                        json.optString("role") == "pc" &&
                        json.optString("fp").lowercase() == normExpected
                    ) {
                        val port = json.optInt("dtlsPort", 48720)
                        Log.i(tag, "AUTO_PROBE_HIT ip=$ip port=$port")
                        return ip to port
                    }
                }
            } catch (_: Throwable) {
                // Non raggiungibile su questo IP, prova il successivo.
            }
        }
        return null
    }

    /**
     * Controlla silenziosamente (ZERO popup) se il telefono è già su una rete Wi-Fi da cui
     * uno dei PC salvati risponde al probe `voce-hs-v1`.
     */
    fun findAlreadyReachablePairedPc(savedPcs: List<TrustedPcRecord>): Triple<TrustedPcRecord, Network?, Pair<String, Int>>? {
        val eligible = savedPcs.filter { it.reconnectSecretHex.isNotBlank() && it.certFingerprintHex.length == 64 }
        if (eligible.isEmpty()) return null
        val nets = runCatching {
            cm?.allNetworks?.filter { net ->
                cm.getNetworkCapabilities(net)?.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) == true
            }.orEmpty()
        }.getOrDefault(emptyList())

        for (net in nets) {
            val gws = resolveGatewayIpv4(net)
            for (pc in eligible) {
                val candidates = (gws + listOfNotNull(pc.lastIp.takeIf { it.isNotBlank() })).distinct()
                val hit = probePcOnNetwork(net, candidates, pc.certFingerprintHex, timeoutMs = 450)
                if (hit != null) {
                    return Triple(pc, net, hit)
                }
            }
        }
        return null
    }

    /**
     * Cerca tra i PC salvati quello il cui hotspot è visibile in `scanResults` (se disponibile);
     * in alternativa restituisce il PC abbinato preferito/più recente dotato di credenziali hotspot.
     */
    @Suppress("MissingPermission")
    fun findVisiblePairedHotspot(savedPcs: List<TrustedPcRecord>): TrustedPcRecord? {
        val eligible = savedPcs.filter {
            it.reconnectSecretHex.isNotBlank() &&
                it.hotspotSsid.isNotBlank() &&
                it.hotspotPassphrase.length >= 8
        }
        if (eligible.isEmpty()) return null
        val visibleSsids = runCatching {
            wifiManager?.scanResults?.mapNotNull { it.SSID?.takeIf(String::isNotBlank) }?.toSet().orEmpty()
        }.getOrDefault(emptySet())
        if (visibleSsids.isNotEmpty()) {
            eligible.firstOrNull { it.hotspotSsid in visibleSsids }?.let { return it }
        }
        return eligible.firstOrNull()
    }

    fun connect(
        payload: QrPairingPayload,
        onAvailable: (Network?, WifiLinkInfo?) -> Unit,
        onUnavailable: (String) -> Unit,
        onLost: () -> Unit,
        onCapabilitiesChanged: (WifiLinkInfo) -> Unit = {},
        onPhaseUpdate: (String) -> Unit = {},
    ) {
        release()
        if (payload.security == QrPairingPayload.WifiSecurity.LAN) {
            onPhaseUpdate("PHASE_WIFI_REQ: LAN locale")
            val active = cm?.activeNetwork
            val caps = active?.let { cm?.getNetworkCapabilities(it) }
            val isWifi = caps?.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) == true
            if (active == null || !isWifi) {
                Log.w(tag, "PHASE_WIFI_FAIL: Modalità LAN rifiutata, nessuna rete Wi-Fi attiva.")
                onUnavailable("Connetti il telefono alla stessa rete Wi-Fi del PC prima di usare la modalità LAN.")
                return
            }
            val info = extractWifiInfo(payload.ssid.ifEmpty { "Rete LAN" }, caps)
            activeNetwork = active
            Log.i(tag, "PHASE_WIFI_AVAIL: LAN locale freq=${info?.frequencyMhz ?: -1} MHz")
            onAvailable(active, info)
            return
        }
        val initialUseWpa2 = payload.security == QrPairingPayload.WifiSecurity.WPA2
        requestHotspotInternal(
            payload = payload,
            useWpa2 = initialUseWpa2,
            allowWpa2Retry = payload.security == QrPairingPayload.WifiSecurity.WPA3T ||
                payload.security == QrPairingPayload.WifiSecurity.WPA3,
            onAvailable = onAvailable,
            onUnavailable = onUnavailable,
            onLost = onLost,
            onCapabilitiesChanged = onCapabilitiesChanged,
            onPhaseUpdate = onPhaseUpdate,
        )
    }

    private fun requestHotspotInternal(
        payload: QrPairingPayload,
        useWpa2: Boolean,
        allowWpa2Retry: Boolean,
        onAvailable: (Network?, WifiLinkInfo?) -> Unit,
        onUnavailable: (String) -> Unit,
        onLost: () -> Unit,
        onCapabilitiesChanged: (WifiLinkInfo) -> Unit,
        onPhaseUpdate: (String) -> Unit,
    ) {
        val secMode = if (useWpa2) "WPA2" else "WPA3"
        Log.i(tag, "PHASE_WIFI_REQ: ssid=${payload.ssid} secQr=${payload.security} attempt=$secMode allowRetry=$allowWpa2Retry")
        onPhaseUpdate("Richiesta associazione Wi-Fi ($secMode)...")

        val specifierBuilder = WifiNetworkSpecifier.Builder()
            .setSsid(payload.ssid)
        if (useWpa2) {
            specifierBuilder.setWpa2Passphrase(payload.passphrase)
        } else {
            specifierBuilder.setWpa3Passphrase(payload.passphrase)
        }
        val request = NetworkRequest.Builder()
            .addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
            .removeCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
            .setNetworkSpecifier(specifierBuilder.build())
            .build()

        val callback = object : ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: Network) {
                if (this !== activeCallback) return
                activeNetwork = network
                val caps = cm?.getNetworkCapabilities(network)
                val info = caps?.let { extractWifiInfo(payload.ssid, it) }
                // Attesa breve DHCP IPv4 per distinguere problemi DHCP da problemi DTLS
                var hasIpv4 = false
                val deadline = System.currentTimeMillis() + 2500L
                while (System.currentTimeMillis() < deadline) {
                    val lp = cm?.getLinkProperties(network)
                    if (lp?.linkAddresses?.any { it.address is java.net.Inet4Address } == true) {
                        hasIpv4 = true
                        break
                    }
                    try { Thread.sleep(100L) } catch (_: InterruptedException) { break }
                }
                Log.i(
                    tag,
                    "PHASE_WIFI_AVAIL: attempt=$secMode freq=${info?.frequencyMhz ?: -1} MHz std=${info?.standardLabel ?: "n/d"} dhcpIpv4=$hasIpv4",
                )
                if (!hasIpv4) {
                    onPhaseUpdate("PHASE_DHCP_FAIL: Wi-Fi associato ma nessun IPv4 DHCP ricevuto entro 2,5 s.")
                } else {
                    onPhaseUpdate("PHASE_DHCP_OK: Wi-Fi $secMode attivo (${info?.bandLabel ?: "—"}). Avvio DTLS...")
                }
                onAvailable(network, info)
            }

            override fun onCapabilitiesChanged(network: Network, networkCapabilities: NetworkCapabilities) {
                if (this !== activeCallback) return
                extractWifiInfo(payload.ssid, networkCapabilities)?.let(onCapabilitiesChanged)
            }

            override fun onUnavailable() {
                if (this !== activeCallback) return
                activeNetwork = null
                if (!useWpa2 && allowWpa2Retry) {
                    Log.w(tag, "PHASE_WIFI_RETRY: WPA3 non negoziato (onUnavailable), riprovo automaticamente con WPA2...")
                    onPhaseUpdate("WPA3 non negoziato: tentativo automatico WPA2...")
                    release()
                    requestHotspotInternal(
                        payload = payload,
                        useWpa2 = true,
                        allowWpa2Retry = false,
                        onAvailable = onAvailable,
                        onUnavailable = onUnavailable,
                        onLost = onLost,
                        onCapabilitiesChanged = onCapabilitiesChanged,
                        onPhaseUpdate = onPhaseUpdate,
                    )
                    return
                }
                Log.w(tag, "PHASE_WIFI_UNAVAILABLE: Connessione hotspot rifiutata o fallita (attempt=$secMode).")
                onUnavailable("Associazione Wi-Fi ($secMode) rifiutata o fallita. Controlla il dialogo di conferma Android e la banda hotspot.")
            }

            override fun onLost(network: Network) {
                if (this !== activeCallback) return
                if (activeNetwork == network) activeNetwork = null
                Log.w(tag, "PHASE_WIFI_LOST: Rete hotspot persa.")
                onLost()
            }
        }
        activeCallback = callback
        try {
            checkNotNull(cm).requestNetwork(request, callback, 30_000)
        } catch (_: SecurityException) {
            release()
            onUnavailable("Autorizza Dispositivi nelle vicinanze e Rete locale nelle impostazioni di VOCE.")
        } catch (_: RuntimeException) {
            release()
            onUnavailable("Richiesta Wi-Fi non disponibile. Controlla il Wi-Fi e riprova.")
        }
    }

    fun bindSocket(socket: DatagramSocket) {
        val net = activeNetwork
            ?: throw IllegalStateException("Rete hotspot non ancora disponibile.")
        net.bindSocket(socket)
    }

    fun release() {
        val cb = activeCallback
        activeCallback = null
        activeNetwork = null
        if (cb != null) {
            runCatching { cm?.unregisterNetworkCallback(cb) }
        }
    }

    private fun extractWifiInfo(ssid: String, caps: NetworkCapabilities): WifiLinkInfo? {
        val wifiInfo = caps.transportInfo as? WifiInfo ?: return null
        val freq = wifiInfo.frequency
        val band = when {
            freq in 5925..7125 -> "6 GHz"
            freq in 4900..5900 -> "5 GHz"
            freq in 2400..2500 -> "2,4 GHz"
            else -> "n/d"
        }
        val std = when (wifiInfo.wifiStandard) {
            4 -> "802.11n (Wi-Fi 4)"
            5 -> "802.11ac (Wi-Fi 5)"
            6 -> "802.11ax (Wi-Fi 6)"
            7 -> "802.11ad"
            8 -> "802.11be (Wi-Fi 7)"
            1 -> "802.11a/b/g"
            else -> "Sconosciuto (${wifiInfo.wifiStandard})"
        }
        return WifiLinkInfo(
            ssid = ssid,
            frequencyMhz = freq,
            bandLabel = band,
            standardLabel = std,
            linkSpeedMbps = wifiInfo.linkSpeed,
            rssiDbm = wifiInfo.rssi,
        )
    }
}
