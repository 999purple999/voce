// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.ui

import android.app.Application
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.ServiceConnection
import android.os.IBinder
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.voce.mic.camera.Camera2CapabilityProbe
import com.voce.mic.camera.CameraLensCapability
import com.voce.mic.camera.CameraLiveConfig
import com.voce.mic.camera.ScreenLiveConfig
import com.voce.mic.camera.VideoCapabilityFilter
import com.voce.mic.inference.BackendMode
import com.voce.mic.service.LiveMetrics
import com.voce.mic.service.VoceAudioService
import com.voce.mic.transport.DtlsSrtpClient
import com.voce.mic.transport.HotspotConnector
import com.voce.mic.transport.QrPairingPayload
import com.voce.mic.transport.TrustedPcRecord
import com.voce.mic.transport.TrustedPeerStore
import com.voce.mic.transport.UsbDiscoveryState
import com.voce.mic.transport.UsbPairAccept
import com.voce.mic.transport.UsbTetheringDiscovery
import com.voce.mic.transport.WifiLinkInfo
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

enum class VoceUiPhase(val label: String) {
    DISCONNECTED("Disconnesso"),
    PAIRING("Abbinamento"),
    READY("Pronto"),
    LIVE("In diretta"),
    MUTED("Muto"),
    RECONNECTING("Riconnessione"),
    ERROR("Errore"),
}

enum class VoceStudioMode(val label: String) {
    AUDIO("AUDIO"),
    VIDEO("VIDEO"),
    AV("A/V"),
}

enum class VoceVideoSource(val label: String) {
    CAMERA("Camera"),
    SCREEN("Schermo"),
}

enum class VoceMobileTab(val label: String) {
    MONITOR("STUDIO"),
    AUDIO("DISPOSITIVI"),
    SETTINGS("OPZIONI"),
}

enum class AndroidTransportPref(val label: String) {
    AUTO("Automatico"),
    USB_C("USB-C"),
    WIFI("Wi-Fi"),
}

enum class PcDeviceStatus(val label: String) {
    CONNECTED("Connesso"),
    ONLINE("Online"),
    USB_READY("USB pronto"),
    SAVED("Salvato"),
}

data class DiscoveredPcDevice(
    val peerId: String,
    val pcName: String,
    val status: PcDeviceStatus,
    val transportBadge: String,
    val lastSeenMs: Long = 0L,
    val isPreferred: Boolean = false,
    val canAutoConnect: Boolean = false,
)

data class VoceUiState(
    val phase: VoceUiPhase = VoceUiPhase.DISCONNECTED,
    // Sorgenti indipendenti stile OBS (attivabili anche insieme!)
    val cameraEnabled: Boolean = true,
    val screenEnabled: Boolean = false,
    val micEnabled: Boolean = true,
    // Configurazioni granulari allineate all'hardware reale
    val availableLenses: List<CameraLensCapability> = VideoCapabilityFilter.defaultFallbackLenses(),
    val cameraConfig: CameraLiveConfig = CameraLiveConfig(),
    val screenConfig: ScreenLiveConfig = ScreenLiveConfig(),
    // Compatibilità retroattiva
    val studioMode: VoceStudioMode = VoceStudioMode.AV,
    val videoSource: VoceVideoSource = VoceVideoSource.CAMERA,
    val selectedPresetId: String = "studio_hevc_1080p60",
    val selectedScreenPresetId: String = "screen_1080p60",
    val screenConsentState: String = "idle",
    val showMotionTestOverlay: Boolean = false,
    val transportPref: AndroidTransportPref = AndroidTransportPref.AUTO,
    val activeTab: VoceMobileTab = VoceMobileTab.MONITOR,
    val pcName: String = "Nessun PC abbinato",
    val statusDetail: String = "Seleziona un PC rilevato oppure abbina un nuovo PC.",
    val usbState: UsbDiscoveryState = UsbDiscoveryState(),
    val usbSearchSeq: Int = 0,
    val isSearchingUsb: Boolean = false,
    val lastUsbSearchStatus: String = "",
    val pendingUsbPairingCode: String? = null,
    val pendingUsbAccept: UsbPairAccept? = null,
    val approvedUsbFingerprint: String? = null,
    val trustedPcs: List<TrustedPcRecord> = emptyList(),
    val discoveredPcs: List<DiscoveredPcDevice> = emptyList(),
    val blackoutActive: Boolean = false,
    val showScanner: Boolean = false,
    val showDetails: Boolean = false,
    val metrics: LiveMetrics = LiveMetrics(),
    val backendMode: BackendMode = BackendMode.AUTO,
    val modelAsset: String = "models/rnnoise_fp16.tflite",
    val gainDb: Float = 0f,
    val highPassEnabled: Boolean = true,
    val gateEnabled: Boolean = false,
    val compressorEnabled: Boolean = false,
    val compareOriginal: Boolean = false,
    val autoConnectOnLaunch: Boolean = true,
    val autoReconnectOnDrop: Boolean = true,
    val useLowLatencyWifiLock: Boolean = true,
    val usePartialWakeLock: Boolean = true,
    val wifiInfo: WifiLinkInfo? = null,
    val errorBanner: String? = null,
)

class VoceViewModel(application: Application) : AndroidViewModel(application) {
    private val appContext = application.applicationContext
    private val hotspotConnector = HotspotConnector(appContext)
    private val peerStore = TrustedPeerStore(appContext)
    private val prefsStore = VocePreferencesStore(appContext)
    private val localIdentityHex = peerStore.getOrCreateLocalIdentityHex()
    private var reconnectJob: Job? = null
    @Volatile private var userStoppedIntentionally = false
    @Volatile private var pendingScreenEnableWhileLive = false
    private var activePeerId: String = ""
    private val usbDiscovery = UsbTetheringDiscovery(
        phonePeerId = "android-${android.os.Build.MODEL.lowercase().replace(" ", "-")}",
        phoneName = android.os.Build.MODEL,
        phoneFingerprintHex = localIdentityHex,
        onState = { st -> viewModelScope.launch { updateUsbDiscovery(st) } },
        onPairAccept = { accept -> viewModelScope.launch { onUsbPairAccept(accept) } },
    )
    private var rejectedNonce: String? = null
    @Volatile private var usbGeneration = 0L
    private var lastAttempt: String? = null
    private val phonePeerId = "android-${android.os.Build.MODEL.lowercase().replace(" ", "-")}"
    @Volatile private var autoConnectInFlight = false
    @Volatile private var lastAutoConnectAttemptMs = 0L

    private fun updateUsbDiscovery(st: UsbDiscoveryState) {
        val pc = st.discoveredPc
        val old = _uiState.value
        if (st.status == com.voce.mic.transport.AndroidUsbStatus.NO_USB_INTERFACE &&
            activePayload?.ssid == "USB-C" && old.phase in listOf(VoceUiPhase.READY, VoceUiPhase.LIVE, VoceUiPhase.MUTED, VoceUiPhase.PAIRING)) {
            stopStreaming("USB-C scollegato. Ricollega il cavo dati o riattiva il tethering.")
        }
        val prior = old.usbState.discoveredPc
        val same = pc != null && prior != null && pc.pcFingerprintHex == prior.pcFingerprintHex &&
            pc.nonceHex == prior.nonceHex && pc.pcIp == prior.pcIp
        val approved = old.approvedUsbFingerprint.takeIf { same }
        val needCode = pc != null && pc.nonceHex != rejectedNonce && approved == null &&
            peerStore.findByFingerprint(pc.pcFingerprintHex) == null
        val code = if (pc != null && needCode)
            TrustedPeerStore.computeVerificationCode6(pc.pcFingerprintHex, localIdentityHex, pc.nonceHex)
            else null
        _uiState.update { it.copy(usbState = st, pendingUsbPairingCode = code,
            approvedUsbFingerprint = approved, pendingUsbAccept = it.pendingUsbAccept.takeIf { same }) }
    }
    private val _uiState = MutableStateFlow(VoceUiState())
    val uiState: StateFlow<VoceUiState> = _uiState.asStateFlow()

    private val _screenConsentEvents = kotlinx.coroutines.flow.MutableSharedFlow<Unit>(extraBufferCapacity = 1)
    val screenConsentEvents: kotlinx.coroutines.flow.SharedFlow<Unit> = _screenConsentEvents

    private var activePayload: QrPairingPayload? = null
    private var activeClient: DtlsSrtpClient? = null
    private var candidateClient: DtlsSrtpClient? = null
    private val candidateConnector = HotspotConnector(appContext)
    private var audioService: VoceAudioService? = null
    private var serviceBound = false
    private var metricsJob: Job? = null
    private var keepaliveJob: Job? = null
    private val keepaliveRunning = java.util.concurrent.atomic.AtomicBoolean(false)

    private val serviceConnection = object : ServiceConnection {
        override fun onServiceConnected(name: ComponentName?, service: IBinder?) {
            val svc = (service as VoceAudioService.LocalBinder).getService()
            audioService = svc
            serviceBound = true
            svc.updateKnownLenses(_uiState.value.availableLenses)
            svc.onRemoteSourceToggle = { src, enabled ->
                viewModelScope.launch {
                    when (src) {
                        "audio" -> setMicSourceEnabled(enabled)
                        "camera" -> setCameraSourceEnabled(enabled)
                        "screen" -> setScreenSourceEnabled(enabled)
                    }
                }
            }
            svc.onRemoteScreenConfig = { cfg ->
                viewModelScope.launch {
                    _uiState.update { it.copy(screenConfig = cfg, selectedScreenPresetId = cfg.presetId) }
                    persistPreferences()
                }
            }
            svc.onRemoteCameraConfig = { cfg ->
                viewModelScope.launch {
                    val lens = _uiState.value.availableLenses.firstOrNull { it.cameraId == cfg.lensId }
                    val clamped = VideoCapabilityFilter.clampConfig(cfg, lens)
                    _uiState.update { it.copy(cameraConfig = clamped) }
                    persistPreferences()
                }
            }
            metricsJob?.cancel()
            metricsJob = viewModelScope.launch {
                svc.metrics.collect { m ->
                    _uiState.update { st ->
                        val nextPhase = when {
                            !m.isRunning && m.errorMessage != null -> VoceUiPhase.ERROR
                            m.isRunning && m.isMuted -> VoceUiPhase.MUTED
                            m.isRunning -> VoceUiPhase.LIVE
                            else -> st.phase
                        }
                        st.copy(
                            phase = nextPhase,
                            metrics = m,
                            statusDetail = when {
                                m.errorMessage != null -> m.errorMessage
                                m.isRunning && m.videoError != null -> m.videoError
                                m.isRunning && m.isMuted -> "Microfono silenziato"
                                m.isRunning && m.videoActive -> "${m.videoCodecLabel} · ${m.videoFps.toInt()} fps · ${m.videoFramesSent} frame"
                                m.isRunning -> "Audio in diretta · Opus ${m.opusEffectiveKbps.toInt()} kbps"
                                else -> st.statusDetail
                            },
                            errorBanner = m.errorMessage ?: st.errorBanner,
                        )
                    }
                }
            }
        }

        override fun onServiceDisconnected(name: ComponentName?) {
            audioService = null
            serviceBound = false
            metricsJob?.cancel()
        }
    }

    init {
        bindAudioService()
        val saved = prefsStore.load()
        val savedLenses = VideoCapabilityFilter.defaultFallbackLenses()
        val clampedCam = VideoCapabilityFilter.clampConfig(saved.cameraConfig, savedLenses.firstOrNull { it.cameraId == saved.cameraConfig.lensId })
        val peers = peerStore.getAll()
        _uiState.update {
            it.copy(
                cameraEnabled = saved.cameraEnabled,
                screenEnabled = saved.screenEnabled,
                micEnabled = saved.micEnabled,
                availableLenses = savedLenses,
                cameraConfig = clampedCam,
                screenConfig = saved.screenConfig,
                selectedScreenPresetId = saved.screenConfig.presetId,
                gainDb = saved.gainDb,
                backendMode = saved.backendMode,
                modelAsset = saved.modelAsset,
                highPassEnabled = saved.highPassEnabled,
                gateEnabled = saved.gateEnabled,
                compressorEnabled = saved.compressorEnabled,
                compareOriginal = saved.compareOriginal,
                autoConnectOnLaunch = saved.autoConnectOnLaunch,
                autoReconnectOnDrop = saved.autoReconnectOnDrop,
                transportPref = saved.transportPref,
                useLowLatencyWifiLock = saved.useLowLatencyWifiLock,
                usePartialWakeLock = saved.usePartialWakeLock,
                trustedPcs = peers,
                discoveredPcs = buildDiscoveredDevices(peers, null, emptySet(), ""),
            )
        }
        usbDiscovery.setPaused(saved.transportPref == AndroidTransportPref.WIFI)
        usbDiscovery.start()
        // Probe reale Camera2 in background (aggiorna lenti, 4K30/1080p60 e OIS effettivi)
        viewModelScope.launch(Dispatchers.IO) {
            val probed = runCatching { Camera2CapabilityProbe.probeAll(appContext) }.getOrDefault(emptyList())
            if (probed.isNotEmpty()) {
                audioService?.updateKnownLenses(probed)
                _uiState.update { st ->
                    val lens = probed.firstOrNull { it.cameraId == st.cameraConfig.lensId } ?: probed.first()
                    st.copy(
                        availableLenses = probed,
                        cameraConfig = VideoCapabilityFilter.clampConfig(st.cameraConfig, lens),
                    )
                }
                activeClient?.let { sendDeviceCapabilities(it) }
            }
        }
        viewModelScope.launch {
            kotlinx.coroutines.delay(450L)
            refreshDiscoveredPcDevices()
            if (_uiState.value.autoConnectOnLaunch) {
                autoConnectPairedHotspot(userInitiated = false)
            }
        }
    }

    private fun buildDiscoveredDevices(
        peers: List<TrustedPcRecord>,
        usbPc: com.voce.mic.transport.DiscoveredUsbPc? = _uiState.value.usbState.discoveredPc,
        onlineSsids: Set<String> = emptySet(),
        connectedPcName: String = if (_uiState.value.phase in listOf(VoceUiPhase.READY, VoceUiPhase.LIVE, VoceUiPhase.MUTED)) _uiState.value.pcName else "",
    ): List<DiscoveredPcDevice> {
        val list = peers.map { pc ->
            val isConnected = connectedPcName.isNotBlank() && pc.pcName.equals(connectedPcName, ignoreCase = true)
            val isUsb = usbPc != null && usbPc.pcFingerprintHex.equals(pc.certFingerprintHex, ignoreCase = true)
            val isOnline = pc.hotspotSsid.isNotBlank() && pc.hotspotSsid in onlineSsids
            val status = when {
                isConnected -> PcDeviceStatus.CONNECTED
                isUsb -> PcDeviceStatus.USB_READY
                isOnline -> PcDeviceStatus.ONLINE
                else -> PcDeviceStatus.SAVED
            }
            val badge = when {
                isConnected -> _uiState.value.wifiInfo?.bandLabel ?: if (activePayload?.ssid == "USB-C") "USB-C" else "Connesso"
                isUsb -> "USB-C"
                isOnline -> "Raggiungibile"
                else -> pc.transports.firstOrNull() ?: "Salvato"
            }
            DiscoveredPcDevice(
                peerId = pc.peerId,
                pcName = pc.pcName,
                status = status,
                transportBadge = badge,
                lastSeenMs = pc.lastSeenMs,
                isPreferred = pc.preferred,
                canAutoConnect = (pc.reconnectSecretHex.isNotBlank() && pc.hotspotSsid.isNotBlank()) || isUsb,
            )
        }
        return list.sortedWith(
            compareBy<DiscoveredPcDevice> {
                when (it.status) {
                    PcDeviceStatus.CONNECTED -> 0
                    PcDeviceStatus.ONLINE -> 1
                    PcDeviceStatus.USB_READY -> 2
                    PcDeviceStatus.SAVED -> 3
                }
            }.thenByDescending { it.isPreferred }.thenByDescending { it.lastSeenMs },
        )
    }

    @Suppress("MissingPermission")
    fun refreshDiscoveredPcDevices() {
        viewModelScope.launch(Dispatchers.IO) {
            val peers = peerStore.getAll()
            val wm = appContext.getSystemService(android.net.wifi.WifiManager::class.java)
            val visibleSsids = runCatching {
                wm?.scanResults?.mapNotNull { it.SSID?.takeIf(String::isNotBlank) }?.toSet().orEmpty()
            }.getOrDefault(emptySet())
            val built = buildDiscoveredDevices(peers, _uiState.value.usbState.discoveredPc, visibleSsids)
            _uiState.update { it.copy(trustedPcs = peers, discoveredPcs = built) }
        }
    }

    private fun persistPreferences() {
        val st = _uiState.value
        prefsStore.save(
            VoceUserPreferences(
                cameraEnabled = st.cameraEnabled,
                screenEnabled = st.screenEnabled,
                micEnabled = st.micEnabled,
                cameraConfig = st.cameraConfig,
                screenConfig = st.screenConfig,
                gainDb = st.gainDb,
                backendMode = st.backendMode,
                modelAsset = st.modelAsset,
                highPassEnabled = st.highPassEnabled,
                gateEnabled = st.gateEnabled,
                compressorEnabled = st.compressorEnabled,
                compareOriginal = st.compareOriginal,
                autoConnectOnLaunch = st.autoConnectOnLaunch,
                autoReconnectOnDrop = st.autoReconnectOnDrop,
                transportPref = st.transportPref,
                useLowLatencyWifiLock = st.useLowLatencyWifiLock,
                usePartialWakeLock = st.usePartialWakeLock,
                lastConnectedPeerId = activePeerId,
            ),
        )
    }

    private fun sendDeviceCapabilities(client: DtlsSrtpClient) {
        val lenses = _uiState.value.availableLenses
        val json = Camera2CapabilityProbe.toSanitizedJson(lenses)
        json.put("type", "device_capabilities")
        client.sendControlJson(json.toString())
    }

    private fun scheduleAutoReconnect() {
        if (userStoppedIntentionally || !_uiState.value.autoReconnectOnDrop) return
        if (reconnectJob?.isActive == true) return
        reconnectJob = viewModelScope.launch {
            val delays = listOf(1500L, 3000L, 5000L, 8000L, 10_000L)
            for (d in delays) {
                if (userStoppedIntentionally) break
                val ph = _uiState.value.phase
                if (ph in listOf(VoceUiPhase.READY, VoceUiPhase.LIVE, VoceUiPhase.MUTED)) break
                _uiState.update { it.copy(phase = VoceUiPhase.RECONNECTING, statusDetail = "Riconnessione automatica in corso...") }
                kotlinx.coroutines.delay(d)
                if (userStoppedIntentionally) break
                autoConnectPairedHotspot(userInitiated = true)
            }
        }
    }

    /**
     * Ricerca e riconnessione automatica senza QR agli hotspot dei PC già abbinati:
     * 1) Probe silenzioso UDP `voce-hs-v1` (0 popup) se il telefono è già associato all'hotspot.
     * 2) Altrimenti associazione Wi-Fi tramite `WifiNetworkSpecifier` con le credenziali cifrate salvate in Keystore
     *    e autenticazione DTLS `auth_trusted` (nessun token QR necessario).
     */
    fun autoConnectPairedHotspot(userInitiated: Boolean = false) {
        val st = _uiState.value
        if (st.transportPref == AndroidTransportPref.USB_C) return
        if (st.phase in listOf(VoceUiPhase.LIVE, VoceUiPhase.MUTED, VoceUiPhase.READY, VoceUiPhase.PAIRING)) return
        if (activeClient?.isConnected() == true || autoConnectInFlight) return

        val paired = peerStore.getAll().filter {
            it.reconnectSecretHex.isNotBlank() && it.certFingerprintHex.length == 64
        }
        if (paired.isEmpty()) return

        val now = System.currentTimeMillis()
        if (!userInitiated && now - lastAutoConnectAttemptMs < 8_000L) return
        lastAutoConnectAttemptMs = now
        autoConnectInFlight = true

        _uiState.update {
            it.copy(
                phase = VoceUiPhase.PAIRING,
                statusDetail = "Ricerca automatica hotspot PC abbinato...",
                errorBanner = null,
            )
        }

        viewModelScope.launch(Dispatchers.IO) {
            try {
                // Step 1: prova silenziosa sulle reti Wi-Fi già attive (ZERO popup!)
                val reachable = hotspotConnector.findAlreadyReachablePairedPc(paired)
                if (reachable != null) {
                    val (pc, net, hit) = reachable
                    authenticateTrustedOnNetwork(pc, net, hit.first, hit.second, wifiInfo = null)
                    return@launch
                }

                // Step 2: scegli un PC con credenziali hotspot salvate (preferendo SSID visibili nello scan)
                val target = hotspotConnector.findVisiblePairedHotspot(paired)
                if (target == null) {
                    _uiState.update {
                        it.copy(
                            phase = VoceUiPhase.DISCONNECTED,
                            statusDetail = "Hotspot PC non trovato. Accendi VOCE sul PC o premi Riconnetti.",
                        )
                    }
                    return@launch
                }

                val sec = runCatching { QrPairingPayload.WifiSecurity.valueOf(target.hotspotSecurity) }
                    .getOrDefault(QrPairingPayload.WifiSecurity.WPA3T)
                val syntheticPayload = QrPairingPayload(
                    ssid = target.hotspotSsid,
                    security = sec,
                    passphrase = target.hotspotPassphrase,
                    ip = target.lastIp.ifBlank { "192.168.137.1" },
                    port = target.lastPort.takeIf { it in 1..65535 } ?: 48720,
                    certFingerprintSha256Hex = target.certFingerprintHex,
                    sessionId = "auto",
                    token = "",
                    expiresAtEpochSec = (System.currentTimeMillis() / 1000L) + 300L,
                    pcName = target.pcName,
                )
                activePayload = syntheticPayload
                _uiState.update {
                    it.copy(
                        pcName = target.pcName,
                        statusDetail = "Connessione automatica all'hotspot ${target.pcName} (${target.hotspotSsid})...",
                    )
                }

                hotspotConnector.connect(
                    payload = syntheticPayload,
                    onAvailable = { network, wifiInfo ->
                        if (activePayload !== syntheticPayload) return@connect
                        viewModelScope.launch(Dispatchers.IO) {
                            try {
                                val gws = hotspotConnector.resolveGatewayIpv4(network)
                                val candidates = (gws + listOfNotNull(target.lastIp.takeIf { it.isNotBlank() })).distinct()
                                val probed = hotspotConnector.probePcOnNetwork(network, candidates, target.certFingerprintHex, timeoutMs = 800)
                                val targetIp = probed?.first ?: gws.firstOrNull() ?: target.lastIp.ifBlank { "192.168.137.1" }
                                val targetPort = probed?.second ?: target.lastPort.takeIf { it in 1..65535 } ?: 48720
                                _uiState.update { it.copy(wifiInfo = wifiInfo) }
                                authenticateTrustedOnNetwork(target, network, targetIp, targetPort, wifiInfo)
                            } finally {
                                autoConnectInFlight = false
                            }
                        }
                    },
                    onUnavailable = { msg ->
                        autoConnectInFlight = false
                        _uiState.update {
                            it.copy(
                                phase = VoceUiPhase.DISCONNECTED,
                                statusDetail = "Hotspot ${target.pcName} non raggiungibile ora ($msg).",
                            )
                        }
                    },
                    onLost = {
                        autoConnectInFlight = false
                        val wasLive = _uiState.value.phase == VoceUiPhase.LIVE || _uiState.value.phase == VoceUiPhase.MUTED
                        if (wasLive) {
                            stopStreaming("Rete hotspot persa.")
                        } else {
                            _uiState.update {
                                it.copy(
                                    phase = VoceUiPhase.DISCONNECTED,
                                    statusDetail = "Rete hotspot persa. Riprova automatica al ritorno.",
                                )
                            }
                        }
                    },
                    onCapabilitiesChanged = { info ->
                        _uiState.update { it.copy(wifiInfo = info) }
                    },
                    onPhaseUpdate = { msg ->
                        _uiState.update { it.copy(statusDetail = msg) }
                    },
                )
            } catch (t: Throwable) {
                autoConnectInFlight = false
                _uiState.update {
                    it.copy(
                        phase = VoceUiPhase.DISCONNECTED,
                        statusDetail = "Auto-connessione non riuscita: ${t.message}",
                    )
                }
            }
        }
    }

    private fun authenticateTrustedOnNetwork(
        pc: TrustedPcRecord,
        network: android.net.Network?,
        ip: String,
        port: Int,
        wifiInfo: WifiLinkInfo?,
    ) {
        val sec = runCatching { QrPairingPayload.WifiSecurity.valueOf(pc.hotspotSecurity) }
            .getOrDefault(QrPairingPayload.WifiSecurity.WPA3T)
        val connPayload = QrPairingPayload(
            ssid = pc.hotspotSsid,
            security = sec,
            passphrase = pc.hotspotPassphrase,
            ip = ip,
            port = port,
            certFingerprintSha256Hex = pc.certFingerprintHex,
            sessionId = "auto",
            token = "",
            expiresAtEpochSec = (System.currentTimeMillis() / 1000L) + 300L,
            pcName = pc.pcName,
        )
        activePayload = connPayload
        try {
            val client = DtlsSrtpClient(
                payload = connPayload,
                network = network,
                deviceModel = android.os.Build.MODEL,
                wifiFreqMhz = wifiInfo?.frequencyMhz ?: 0,
                wifiStd = wifiInfo?.standardLabel.orEmpty(),
            )
            val ready = try {
                client.connectAndAuthenticateTrusted(
                    peerId = phonePeerId,
                    phoneFpHex = localIdentityHex,
                    reconnectSecretHex = pc.reconnectSecretHex,
                )
            } catch (e: Throwable) {
                client.close()
                throw e
            }
            if (activePayload !== connPayload) {
                client.close()
                return
            }
            activeClient?.close()
            activeClient = client
            peerStore.upsert(
                pc.copy(
                    pcName = ready.pcName,
                    lastIp = ip,
                    lastPort = port,
                    lastSeenMs = System.currentTimeMillis(),
                ),
            )
            autoConnectInFlight = false
            activePeerId = pc.peerId
            userStoppedIntentionally = false
            reconnectJob?.cancel()
            sendDeviceCapabilities(client)
            _uiState.update {
                it.copy(
                    phase = VoceUiPhase.READY,
                    pcName = ready.pcName,
                    trustedPcs = peerStore.getAll(),
                    discoveredPcs = buildDiscoveredDevices(peerStore.getAll(), it.usbState.discoveredPc, emptySet(), ready.pcName),
                    wifiInfo = wifiInfo ?: it.wifiInfo,
                    statusDetail = "Connesso a ${ready.pcName}. Pronto per Avvia.",
                    errorBanner = null,
                )
            }
            persistPreferences()
            startReadyKeepalive(client)
        } catch (t: Throwable) {
            autoConnectInFlight = false
            val msg = t.message.orEmpty()
            if (msg.contains("ERR_PEER_REVOKED", ignoreCase = true)) {
                peerStore.upsert(pc.copy(reconnectSecretHex = ""))
                _uiState.update {
                    it.copy(
                        phase = VoceUiPhase.ERROR,
                        trustedPcs = peerStore.getAll(),
                        statusDetail = "Abbinamento revocato sul PC. Scansiona il QR per riabbinare.",
                        errorBanner = "PC revocato: scansiona il QR una sola volta per riabbinare.",
                    )
                }
            } else {
                _uiState.update {
                    it.copy(
                        phase = VoceUiPhase.DISCONNECTED,
                        statusDetail = "Connessione automatica non riuscita ($msg). Premi Riconnetti o scansiona QR.",
                    )
                }
            }
        }
    }

    fun connectToSavedPc(peerId: String) {
        val pc = peerStore.getAll().firstOrNull { it.peerId.equals(peerId, ignoreCase = true) } ?: return
        peerStore.upsert(pc.copy(preferred = true))
        _uiState.update { it.copy(trustedPcs = peerStore.getAll(), activeTab = VoceMobileTab.MONITOR) }
        autoConnectPairedHotspot(userInitiated = true)
    }

    fun setTransportPref(pref: AndroidTransportPref) {
        _uiState.update { it.copy(transportPref = pref) }
        usbDiscovery.setPaused(pref == AndroidTransportPref.WIFI)
        persistPreferences()
    }

    fun setAutoConnectOnLaunch(enabled: Boolean) {
        _uiState.update { it.copy(autoConnectOnLaunch = enabled) }
        persistPreferences()
    }

    fun setAutoReconnectOnDrop(enabled: Boolean) {
        _uiState.update { it.copy(autoReconnectOnDrop = enabled) }
        persistPreferences()
    }

    fun setMicSourceEnabled(enabled: Boolean) {
        _uiState.update { it.copy(micEnabled = enabled) }
        syncLegacyStudioMode()
        persistPreferences()
        val st = _uiState.value
        if (st.phase == VoceUiPhase.LIVE || st.phase == VoceUiPhase.MUTED) {
            audioService?.setAudioTrackEnabled(enabled, st.backendMode, st.modelAsset)
        }
    }

    fun setCameraSourceEnabled(enabled: Boolean) {
        _uiState.update { it.copy(cameraEnabled = enabled) }
        syncLegacyStudioMode()
        persistPreferences()
        val st = _uiState.value
        if (st.phase == VoceUiPhase.LIVE || st.phase == VoceUiPhase.MUTED) {
            audioService?.setCameraTrackEnabled(enabled, st.cameraConfig)
        }
    }

    fun setScreenSourceEnabled(enabled: Boolean) {
        _uiState.update { it.copy(screenEnabled = enabled) }
        syncLegacyStudioMode()
        persistPreferences()
        val st = _uiState.value
        if (st.phase == VoceUiPhase.LIVE || st.phase == VoceUiPhase.MUTED) {
            if (enabled) {
                pendingScreenEnableWhileLive = true
                _screenConsentEvents.tryEmit(Unit)
            } else {
                pendingScreenEnableWhileLive = false
                audioService?.stopScreenTrackLive()
            }
        }
    }

    private fun syncLegacyStudioMode() {
        _uiState.update { st ->
            val hasVideo = st.cameraEnabled || st.screenEnabled
            val mode = when {
                st.micEnabled && hasVideo -> VoceStudioMode.AV
                hasVideo -> VoceStudioMode.VIDEO
                else -> VoceStudioMode.AUDIO
            }
            val src = if (st.screenEnabled && !st.cameraEnabled) VoceVideoSource.SCREEN else VoceVideoSource.CAMERA
            st.copy(studioMode = mode, videoSource = src)
        }
    }

    fun updateCameraConfig(config: CameraLiveConfig) {
        val lens = _uiState.value.availableLenses.firstOrNull { it.cameraId == config.lensId }
        val clamped = VideoCapabilityFilter.clampConfig(config, lens)
        _uiState.update { it.copy(cameraConfig = clamped) }
        persistPreferences()
        audioService?.applyCameraConfigLive(clamped)
    }

    fun updateScreenConfig(config: ScreenLiveConfig) {
        val norm = config.copy(
            fps = if (config.fps <= 30) 30 else 60,
            bitrateMbps = config.bitrateMbps.coerceIn(4, 20),
        )
        _uiState.update { it.copy(screenConfig = norm, selectedScreenPresetId = norm.presetId) }
        persistPreferences()
        audioService?.applyScreenConfigLive(norm)
    }

    fun setDspFlags(highPass: Boolean, gate: Boolean, compressor: Boolean) {
        _uiState.update { it.copy(highPassEnabled = highPass, gateEnabled = gate, compressorEnabled = compressor) }
        audioService?.setDspFlags(highPass, gate, compressor)
        persistPreferences()
    }

    private var usbSearchJob: Job? = null

    fun searchUsbNow() {
        if (_uiState.value.transportPref == AndroidTransportPref.WIFI) {
            _uiState.update { it.copy(lastUsbSearchStatus = "Ricerca USB sospesa in modalità Wi-Fi.") }
            return
        }
        if (_uiState.value.isSearchingUsb) return
        val seq = _uiState.value.usbSearchSeq + 1
        _uiState.update {
            it.copy(
                usbSearchSeq = seq,
                isSearchingUsb = true,
                lastUsbSearchStatus = "Ricerca USB-C in corso (#$seq)...",
            )
        }
        rejectedNonce = null
        lastAttempt = null
        usbDiscovery.searchNow()
        usbSearchJob?.cancel()
        usbSearchJob = viewModelScope.launch {
            kotlinx.coroutines.delay(2500L)
            _uiState.update { cur ->
                if (cur.usbSearchSeq != seq) return@update cur
                val stamp = java.text.SimpleDateFormat("HH:mm:ss", java.util.Locale.ITALY).format(java.util.Date())
                val msg = when (cur.usbState.status) {
                    com.voce.mic.transport.AndroidUsbStatus.PC_DISCOVERED -> "PC trovato alle $stamp"
                    com.voce.mic.transport.AndroidUsbStatus.INTERFACE_UP_WAITING_PC -> "Rete USB attiva, nessun PC VOCE alle $stamp"
                    else -> "Nessuna interfaccia tethering USB attiva ($stamp)"
                }
                cur.copy(isSearchingUsb = false, lastUsbSearchStatus = msg)
            }
        }
    }

    private fun onUsbPairAccept(accept: UsbPairAccept) {
        if (_uiState.value.transportPref == AndroidTransportPref.WIFI) return
        if (activeClient?.isConnected() == true || _uiState.value.phase == VoceUiPhase.PAIRING) return
        val cur = _uiState.value
        val pc = cur.usbState.discoveredPc ?: return
        if (pc.pcFingerprintHex != accept.pcFingerprintHex || pc.pcIp != accept.pcIp ||
            pc.nonceHex != accept.nonceHex || accept.nonceHex == rejectedNonce ||
            accept.expiresAtEpochSec <= System.currentTimeMillis() / 1000 ||
            accept.sessionId == lastAttempt || accept.dtlsPort !in 1..65535) return
        val known = peerStore.findByFingerprint(accept.pcFingerprintHex)
        if (known != null || cur.approvedUsbFingerprint == accept.pcFingerprintHex) {
            connectOverUsb(accept)
        } else {
            // Security gate: richiedi conferma esplicita del codice a 6 cifre per PC sconosciuti
            _uiState.update {
                it.copy(
                    pendingUsbAccept = accept,
                    pcName = accept.pcName,
                    statusDetail = "Confronta il codice a 6 cifre con ${accept.pcName} e conferma l'abbinamento USB-C.",
                )
            }
        }
    }

    fun confirmUsbPairing() {
        val accept = _uiState.value.pendingUsbAccept
        val pc = _uiState.value.usbState.discoveredPc
        if (pc == null || _uiState.value.pendingUsbPairingCode == null) return
        val fp = pc.pcFingerprintHex
        // Non persistere in TrustedPeerStore prima del completamento DTLS autenticato!
        _uiState.update {
            it.copy(
                approvedUsbFingerprint = fp.lowercase(),
                pendingUsbPairingCode = null,
                pendingUsbAccept = null,
                statusDetail = "Codice confermato. In attesa dell'handshake DTLS-SRTP...",
            )
        }
        if (accept != null) {
            connectOverUsb(accept)
        }
    }

    fun rejectUsbPairing() {
        rejectedNonce = _uiState.value.usbState.discoveredPc?.nonceHex
        _uiState.update {
            it.copy(
                approvedUsbFingerprint = null,
                pendingUsbPairingCode = null,
                pendingUsbAccept = null,
                statusDetail = "Abbinamento USB-C rifiutato.",
            )
        }
    }

    private fun connectOverUsb(accept: UsbPairAccept) {
        if (_uiState.value.transportPref == AndroidTransportPref.WIFI) return
        if (activeClient?.isConnected() == true || _uiState.value.phase == VoceUiPhase.PAIRING) return
        if (accept.expiresAtEpochSec <= System.currentTimeMillis() / 1000) return
        lastAttempt = accept.sessionId
        val ticket = ++usbGeneration
        val payload = QrPairingPayload(
            ssid = "USB-C",
            security = QrPairingPayload.WifiSecurity.LAN,
            passphrase = "",
            ip = accept.pcIp,
            port = accept.dtlsPort,
            certFingerprintSha256Hex = accept.pcFingerprintHex,
            sessionId = accept.sessionId,
            token = accept.token,
            expiresAtEpochSec = accept.expiresAtEpochSec,
            pcName = accept.pcName,
        )
        activePayload = payload
        _uiState.update {
            it.copy(
                phase = VoceUiPhase.PAIRING,
                pcName = accept.pcName,
                pendingUsbPairingCode = null,
                pendingUsbAccept = null,
                statusDetail = "Connessione DTLS-SRTP via USB-C a ${accept.pcName}...",
                errorBanner = null,
            )
        }
        viewModelScope.launch(Dispatchers.IO) {
            try {
                val client = DtlsSrtpClient(
                    payload = payload,
                    network = null,
                    deviceModel = android.os.Build.MODEL,
                )
                val ready = try { client.connectAndAuthenticate() } catch (failure: Throwable) { client.close(); throw failure }
                if (ticket != usbGeneration) { client.close(); return@launch }
                activeClient = client
                peerStore.upsert(
                    TrustedPcRecord(
                        peerId = "pc-${ready.pcName.lowercase().replace(" ", "-")}",
                        pcName = ready.pcName,
                        certFingerprintHex = accept.pcFingerprintHex,
                        lastSeenMs = System.currentTimeMillis(),
                        transports = listOf("USB-C"),
                        preferred = true,
                    ),
                )
                _uiState.update {
                    it.copy(
                        phase = VoceUiPhase.READY,
                        pcName = ready.pcName,
                        trustedPcs = peerStore.getAll(),
                        pendingUsbPairingCode = null,
                        approvedUsbFingerprint = null,
                        pendingUsbAccept = null,
                        statusDetail = "Collegato via USB-C (DTLS-SRTP attivo). Pronto per Avvia.",
                        errorBanner = null,
                    )
                }
                startReadyKeepalive(client)
            } catch (t: Throwable) {
                if (ticket != usbGeneration) return@launch
                _uiState.update {
                    it.copy(
                        phase = VoceUiPhase.ERROR,
                        statusDetail = "Errore DTLS-SRTP USB-C: ${t.message}",
                        approvedUsbFingerprint = null,
                        errorBanner = if (t.message?.contains("bad_certificate") == true)
                            "Certificato PC diverso. Rinnova il codice su VOCE Studio e confrontalo di nuovo."
                            else "USB-C: connessione fallita. Premi Cerca / rinnova sul PC.",
                    )
                }
            }
        }
    }

    fun forgetPc(peerId: String) {
        peerStore.getAll().firstOrNull { it.peerId.equals(peerId, ignoreCase = true) }?.let { rec ->
            if (rec.hotspotSsid.isNotBlank()) {
                hotspotConnector.removePersistentHotspotSuggestion(rec.hotspotSsid)
            }
        }
        peerStore.remove(peerId)
        _uiState.update { it.copy(trustedPcs = peerStore.getAll()) }
    }

    fun toggleBlackout() {
        val next = !_uiState.value.blackoutActive
        audioService?.setBlackout(next)
        _uiState.update { it.copy(blackoutActive = next) }
    }

    fun attachPreviewSurface(surface: android.view.Surface?) {
        audioService?.attachPreviewSurface(surface)
    }

    private fun bindAudioService() {
        val intent = Intent(appContext, VoceAudioService::class.java)
        appContext.bindService(intent, serviceConnection, Context.BIND_AUTO_CREATE)
    }

    fun openScanner() {
        if (_uiState.value.transportPref == AndroidTransportPref.USB_C) {
            _uiState.update {
                it.copy(
                    statusDetail = "Modalità esclusiva USB-C attiva. Premi 'Passa a Wi-Fi' per usare il QR.",
                    errorBanner = null,
                )
            }
            return
        }
        _uiState.update { it.copy(showScanner = true, errorBanner = null) }
    }

    fun closeScanner() {
        _uiState.update { it.copy(showScanner = false) }
    }

    fun setDetailsOpen(open: Boolean) {
        _uiState.update { it.copy(showDetails = open) }
    }

    fun setStudioMode(mode: VoceStudioMode) {
        _uiState.update { it.copy(studioMode = mode) }
    }

    fun setVideoSource(source: VoceVideoSource) {
        _uiState.update { it.copy(videoSource = source) }
    }

    fun setScreenPreset(presetId: String) {
        _uiState.update { it.copy(selectedScreenPresetId = presetId) }
    }

    fun setShowMotionTestOverlay(show: Boolean) {
        _uiState.update { it.copy(showMotionTestOverlay = show) }
    }

    fun onScreenConsentDenied() {
        activeClient?.sendControlJson("""{"type":"screen_consent_state","state":"denied","detail":"Consenso condivisione schermo rifiutato dall'utente."}""")
        _uiState.update {
            it.copy(
                screenConsentState = "denied",
                statusDetail = "Consenso condivisione schermo rifiutato. Nessuna cattura avviata.",
                errorBanner = null,
            )
        }
    }

    fun setVideoPreset(presetId: String) {
        _uiState.update { it.copy(selectedPresetId = presetId) }
    }

    fun setActiveTab(tab: VoceMobileTab) {
        _uiState.update { it.copy(activeTab = tab) }
    }

    fun onPermissionWarning(message: String) {
        _uiState.update { it.copy(statusDetail = message) }
    }

    fun setBackendMode(mode: BackendMode) {
        _uiState.update { it.copy(backendMode = mode) }
        persistPreferences()
    }

    fun setModelAsset(assetPath: String) {
        _uiState.update { it.copy(modelAsset = assetPath) }
        persistPreferences()
    }

    fun setGainDb(db: Float) {
        val clamped = db.coerceIn(-12f, 24f)
        _uiState.update { it.copy(gainDb = clamped) }
        audioService?.setGainDb(clamped)
        persistPreferences()
    }

    fun setCompareOriginal(original: Boolean) {
        _uiState.update { it.copy(compareOriginal = original) }
        audioService?.setCompareOriginal(original)
        persistPreferences()
    }

    fun setWifiLockEnabled(enabled: Boolean) {
        _uiState.update { it.copy(useLowLatencyWifiLock = enabled) }
        persistPreferences()
    }

    fun setWakeLockEnabled(enabled: Boolean) {
        _uiState.update { it.copy(usePartialWakeLock = enabled) }
        persistPreferences()
    }

    fun clearClipHold() {
        audioService?.clearClipHold()
    }

    fun handleQrRaw(raw: String) {
        when (val res = QrPairingPayload.parse(raw)) {
            is QrPairingPayload.ParseResult.Error -> {
                _uiState.update {
                    it.copy(
                        showScanner = false,
                        phase = VoceUiPhase.ERROR,
                        statusDetail = res.message,
                        errorBanner = "${res.code}: ${res.message}",
                    )
                }
            }
            is QrPairingPayload.ParseResult.Ok -> {
                val payload = res.payload
                usbGeneration++
                activePayload = payload
                if (payload.security != QrPairingPayload.WifiSecurity.LAN) setTransportPref(AndroidTransportPref.WIFI)
                _uiState.update {
                    it.copy(
                        showScanner = false,
                        phase = VoceUiPhase.PAIRING,
                        pcName = payload.pcName,
                        statusDetail = "Connessione all'hotspot ${payload.ssid} (${payload.security})...",
                        errorBanner = null,
                    )
                }
                connectToHotspotAndAuthenticate(payload)
            }
        }
    }

    private fun connectToHotspotAndAuthenticate(payload: QrPairingPayload) {
        activeClient?.close()
        activeClient = null
        hotspotConnector.connect(
            payload = payload,
            onAvailable = { network, wifiInfo ->
                if (activePayload !== payload) return@connect
                _uiState.update {
                    it.copy(
                        wifiInfo = wifiInfo,
                        statusDetail = "Rete locale attiva. Verifica DTLS-SRTP in corso...",
                    )
                }
                viewModelScope.launch(Dispatchers.IO) {
                    try {
                        val client = DtlsSrtpClient(
                            payload = payload,
                            network = network,
                            deviceModel = android.os.Build.MODEL,
                            wifiFreqMhz = wifiInfo?.frequencyMhz ?: 0,
                            wifiStd = wifiInfo?.standardLabel.orEmpty(),
                        )
                        val ready = client.connectAndAuthenticate(
                            peerId = phonePeerId,
                            phoneFpHex = localIdentityHex,
                        )
                        if (activePayload !== payload) { client.close(); return@launch }
                        activeClient = client
                        if (payload.security != QrPairingPayload.WifiSecurity.LAN && !ready.reconnectSecret.isNullOrBlank()) {
                            peerStore.upsert(
                                TrustedPcRecord(
                                    peerId = "pc-${ready.pcName.lowercase().replace(" ", "-")}",
                                    pcName = ready.pcName,
                                    certFingerprintHex = payload.certFingerprintSha256Hex,
                                    lastSeenMs = System.currentTimeMillis(),
                                    transports = listOf("Hotspot"),
                                    preferred = true,
                                    hotspotSsid = payload.ssid,
                                    hotspotSecurity = payload.security.name,
                                    hotspotPassphrase = payload.passphrase,
                                    lastIp = payload.ip,
                                    lastPort = payload.port,
                                    reconnectSecretHex = ready.reconnectSecret.orEmpty(),
                                ),
                            )
                            hotspotConnector.registerPersistentHotspotSuggestion(
                                payload.ssid,
                                payload.security,
                                payload.passphrase,
                            )
                        }
                        _uiState.update {
                            it.copy(
                                phase = VoceUiPhase.READY,
                                pcName = ready.pcName,
                                trustedPcs = peerStore.getAll(),
                                statusDetail = "Abbinamento completato e salvato. Alle prossime aperture si connetterà in automatico senza QR.",
                                errorBanner = null,
                            )
                        }
                        startReadyKeepalive(client)
                    } catch (t: Throwable) {
                        _uiState.update {
                            it.copy(
                                phase = VoceUiPhase.ERROR,
                                statusDetail = "Errore DTLS-SRTP: ${t.message}",
                                errorBanner = t.message ?: "Errore autenticazione DTLS.",
                            )
                        }
                    }
                }
            },
            onUnavailable = { msg ->
                _uiState.update {
                    it.copy(
                        phase = VoceUiPhase.DISCONNECTED,
                        statusDetail = msg,
                        errorBanner = msg,
                    )
                }
            },
            onLost = {
                val wasLive = _uiState.value.phase == VoceUiPhase.LIVE || _uiState.value.phase == VoceUiPhase.MUTED
                if (wasLive) {
                    stopStreaming("Rete hotspot persa.")
                } else {
                    _uiState.update {
                        it.copy(
                            phase = VoceUiPhase.RECONNECTING,
                            statusDetail = "Rete hotspot persa. Rigenera o riscansiona il QR per riconnetterti.",
                        )
                    }
                }
            },
            onCapabilitiesChanged = { info ->
                _uiState.update { it.copy(wifiInfo = info) }
            },
            onPhaseUpdate = { phaseMsg ->
                _uiState.update { it.copy(statusDetail = phaseMsg) }
            },
        )
    }

    /**
     * Avvia il servizio in foreground microfono dall'Activity visibile (dopo RECORD_AUDIO concesso).
     */
    fun startStreamingFromVisibleActivity() {
        startStreamingInternal(mediaProjectionResultCode = 0, mediaProjectionData = null)
    }

    fun startScreenStreamingFromVisibleActivity(resultCode: Int, data: Intent) {
        if (pendingScreenEnableWhileLive && (_uiState.value.phase == VoceUiPhase.LIVE || _uiState.value.phase == VoceUiPhase.MUTED)) {
            pendingScreenEnableWhileLive = false
            audioService?.startScreenTrackLive(resultCode, data, _uiState.value.screenConfig)
            return
        }
        pendingScreenEnableWhileLive = false
        startStreamingInternal(mediaProjectionResultCode = resultCode, mediaProjectionData = data)
    }

    private fun startStreamingInternal(mediaProjectionResultCode: Int, mediaProjectionData: Intent?) {
        val client = activeClient
        if (client == null || !client.isConnected()) {
            _uiState.update {
                it.copy(
                    phase = VoceUiPhase.ERROR,
                    statusDetail = "Collegamento non attivo. Seleziona prima un PC.",
                    errorBanner = "Collegamento DTLS non attivo.",
                )
            }
            return
        }
        val svc = audioService
        if (svc == null) {
            _uiState.update {
                it.copy(phase = VoceUiPhase.ERROR, errorBanner = "Servizio media non ancora collegato.")
            }
            return
        }

        val st = _uiState.value
        val wantAudio = st.micEnabled
        val wantCam = st.cameraEnabled
        val wantScreen = st.screenEnabled && mediaProjectionData != null && mediaProjectionResultCode != 0
        if (!wantAudio && !wantCam && !wantScreen) {
            _uiState.update { it.copy(errorBanner = "Attiva almeno una sorgente (Fotocamera, Schermo o Microfono).") }
            return
        }

        userStoppedIntentionally = false
        val startIntent = Intent(appContext, VoceAudioService::class.java).setAction(VoceAudioService.ACTION_START)
        appContext.startForegroundService(startIntent)

        keepaliveRunning.set(false)
        keepaliveJob?.cancel()
        keepaliveJob = null
        svc.updateKnownLenses(st.availableLenses)
        svc.setGainDb(st.gainDb)
        svc.setDspFlags(st.highPassEnabled, st.gateEnabled, st.compressorEnabled)
        svc.setCompareOriginal(st.compareOriginal)
        svc.startLiveSession(
            client = client,
            pcName = st.pcName,
            backendMode = st.backendMode,
            modelAsset = st.modelAsset,
            enableLowLatencyWifiLock = st.useLowLatencyWifiLock,
            enablePartialWakeLock = st.usePartialWakeLock,
            wifiFreqMhz = st.wifiInfo?.frequencyMhz ?: 0,
            wifiStd = st.wifiInfo?.standardLabel.orEmpty(),
            enableAudio = wantAudio,
            enableCamera = wantCam,
            enableScreen = wantScreen,
            cameraConfig = st.cameraConfig,
            screenConfig = st.screenConfig,
            mediaProjectionResultCode = mediaProjectionResultCode,
            mediaProjectionData = mediaProjectionData,
            onEnded = { reason ->
                activeClient = null
                hotspotConnector.release()
                _uiState.update {
                    it.copy(
                        phase = if (reason != null) VoceUiPhase.ERROR else VoceUiPhase.DISCONNECTED,
                        screenConsentState = "idle",
                        statusDetail = reason ?: "Diretta terminata. Risorse rilasciate.",
                        errorBanner = reason,
                    )
                }
                if (reason != null) scheduleAutoReconnect()
            },
        )
        _uiState.update {
            it.copy(
                phase = VoceUiPhase.PAIRING,
                screenConsentState = if (wantScreen) "preparing" else "idle",
                statusDetail = "Avvio sorgenti in corso...",
                errorBanner = null,
            )
        }
    }

    /**
     * Mantiene attiva la sessione DTLS in stato READY (heartbeat 1 Hz + clock_sync_resp)
     * così l'utente può attendere anche 10+ minuti senza timeout prima di avviare la diretta (P0-008).
     */
    private fun startReadyKeepalive(client: DtlsSrtpClient) {
        keepaliveRunning.set(false)
        keepaliveJob?.cancel()
        keepaliveRunning.set(true)
        client.onControlMessage = { raw ->
            val obj = runCatching { org.json.JSONObject(raw) }.getOrNull()
            if (obj?.optString("type") == "wifi_offer") {
                val tid = obj.optString("tid", "")
                val offerSid = obj.optString("sid", "")
                val rawOffer = obj.optString("uri", "")
                val offer = (QrPairingPayload.parse(rawOffer) as? QrPairingPayload.ParseResult.Ok)?.payload
                viewModelScope.launch {
                    if (tid.isBlank()) return@launch
                    val previous = activePayload
                    if (activeClient !== client || previous?.ssid != "USB-C") return@launch
                    if (_uiState.value.phase == VoceUiPhase.LIVE || _uiState.value.phase == VoceUiPhase.MUTED) {
                        client.sendControlJson("""{"type":"wifi_offer_reject","tid":"$tid","sid":"$offerSid","reason":"streaming_active"}""")
                        return@launch
                    }
                    if (_uiState.value.phase != VoceUiPhase.READY) {
                        client.sendControlJson("""{"type":"wifi_offer_reject","tid":"$tid","sid":"$offerSid","reason":"not_ready"}""")
                        return@launch
                    }
                    if (_uiState.value.transportPref == AndroidTransportPref.USB_C) {
                        client.sendControlJson("""{"type":"wifi_offer_reject","tid":"$tid","sid":"$offerSid","reason":"usb_only_mode"}""")
                        return@launch
                    }
                    if (offer == null || offer.security == QrPairingPayload.WifiSecurity.LAN ||
                        !previous.certFingerprintSha256Hex.equals(offer.certFingerprintSha256Hex, true) ||
                        offerSid.isBlank() || (previous.sessionId.isNotEmpty() && offerSid != previous.sessionId)) {
                        client.sendControlJson("""{"type":"wifi_offer_reject","tid":"$tid","sid":"$offerSid","reason":"invalid_offer"}""")
                        return@launch
                    }

                    // Conferma ricezione dell'invito mantenendo ATTIVO il collegamento USB finche DTLS hotspot non riesce
                    client.sendControlJson("""{"type":"wifi_offer_ack","tid":"$tid","sid":"$offerSid"}""")
                    _uiState.update {
                        it.copy(statusDetail = "Passaggio a hotspot Wi-Fi (${offer.ssid}) in corso... USB resta attivo finche pronto.")
                    }
                    candidateClient?.close()
                    candidateClient = null
                    candidateConnector.connect(
                        payload = offer,
                        onAvailable = { network, wifiInfo ->
                            viewModelScope.launch(Dispatchers.IO) {
                                try {
                                    val newClient = DtlsSrtpClient(
                                        payload = offer,
                                        network = network,
                                        deviceModel = android.os.Build.MODEL,
                                        wifiFreqMhz = wifiInfo?.frequencyMhz ?: 0,
                                        wifiStd = wifiInfo?.standardLabel.orEmpty(),
                                    )
                                    val ready = try {
                                        newClient.connectAndAuthenticate()
                                    } catch (e: Throwable) {
                                        newClient.close()
                                        throw e
                                    }
                                    viewModelScope.launch {
                                        if (activeClient !== client) {
                                            newClient.close()
                                            return@launch
                                        }
                                        // Promuovi il nuovo percorso hotspot SOLO dopo DTLS autenticato
                                        keepaliveRunning.set(false)
                                        keepaliveJob?.cancel()
                                        usbGeneration++
                                        activeClient = newClient
                                        activePayload = offer
                                        candidateClient = null
                                        client.close()
                                        setTransportPref(AndroidTransportPref.WIFI)
                                        _uiState.update {
                                            it.copy(
                                                phase = VoceUiPhase.READY,
                                                pcName = ready.pcName,
                                                wifiInfo = wifiInfo,
                                                statusDetail = "Passato a hotspot Wi-Fi (${wifiInfo?.bandLabel ?: offer.ssid}).",
                                                errorBanner = null,
                                            )
                                        }
                                        startReadyKeepalive(newClient)
                                    }
                                } catch (t: Throwable) {
                                    candidateConnector.release()
                                    client.sendControlJson("""{"type":"wifi_migrate_failed","tid":"$tid","sid":"$offerSid","reason":"dtls_failed"}""")
                                    _uiState.update {
                                        it.copy(statusDetail = "Migrazione Wi-Fi fallita (${t.message}). Collegamento USB mantenuto.")
                                    }
                                }
                            }
                        },
                        onUnavailable = { msg ->
                            candidateConnector.release()
                            client.sendControlJson("""{"type":"wifi_migrate_failed","tid":"$tid","sid":"$offerSid","reason":"wifi_unavailable"}""")
                            _uiState.update {
                                it.copy(statusDetail = "Hotspot non raggiunto ($msg). Collegamento USB mantenuto.")
                            }
                        },
                        onLost = {
                            if (activePayload === offer) {
                                stopStreaming("Rete hotspot persa.")
                            }
                        },
                        onCapabilitiesChanged = { info ->
                            if (activePayload === offer) {
                                _uiState.update { it.copy(wifiInfo = info) }
                            }
                        },
                    )
                }
            }
            if (obj?.optString("type") == "screen_start_req") {
                val preset = obj.optString("preset", "screen_1080p60")
                val includeAudio = obj.optBoolean("includeAudio", false)
                viewModelScope.launch {
                    if (_uiState.value.phase != VoceUiPhase.READY) return@launch
                    _uiState.update {
                        it.copy(
                            studioMode = if (includeAudio) VoceStudioMode.AV else VoceStudioMode.VIDEO,
                            videoSource = VoceVideoSource.SCREEN,
                            selectedScreenPresetId = preset,
                            screenConsentState = "awaiting_consent",
                            statusDetail = "Il PC ha richiesto la condivisione schermo: conferma su Android.",
                        )
                    }
                    client.sendControlJson("""{"type":"screen_consent_state","state":"awaiting_consent","detail":"In attesa della conferma dell'utente su Android."}""")
                    _screenConsentEvents.tryEmit(Unit)
                }
            }
            if (obj?.optString("type") == "clock_sync_req") {
                val t1 = obj.optLong("t1", 0L)
                val t2 = android.os.SystemClock.elapsedRealtimeNanos()
                val t3 = android.os.SystemClock.elapsedRealtimeNanos()
                client.sendControlJson("""{"type":"clock_sync_resp","t1":$t1,"t2":$t2,"t3":$t3}""")
            }
        }
        keepaliveJob = viewModelScope.launch(Dispatchers.IO) {
            var tick = 0
            while (keepaliveRunning.get() && client.isConnected()) {
                if (tick % 10 == 0) {
                    client.sendHeartbeat(
                        muted = false,
                        backend = "Pronto",
                        inferMs = 0.0,
                        wifiFreqMhz = _uiState.value.wifiInfo?.frequencyMhz ?: 0,
                        wifiStd = _uiState.value.wifiInfo?.standardLabel.orEmpty(),
                    )
                }
                client.pollControlMessages()
                if (client.msSinceLastAck() > 6500) break
                tick++
                kotlinx.coroutines.delay(100L)
            }
            viewModelScope.launch {
                if (keepaliveRunning.get() && activeClient === client && _uiState.value.phase == VoceUiPhase.READY)
                    stopStreaming("Collegamento interrotto. In attesa del PC.")
            }
        }
    }

    fun toggleMute() {
        val svc = audioService ?: return
        val next = !(_uiState.value.phase == VoceUiPhase.MUTED)
        svc.setMuted(next)
        _uiState.update {
            it.copy(
                phase = if (next) VoceUiPhase.MUTED else VoceUiPhase.LIVE,
                statusDetail = if (next) "Microfono silenziato (invio silenzio)." else "Audio cifrato in diretta (UDP DTLS-SRTP).",
            )
        }
    }

    fun stopStreaming(reason: String? = null) {
        if (reason == null) userStoppedIntentionally = true
        reconnectJob?.cancel()
        reconnectJob = null
        pendingScreenEnableWhileLive = false
        usbGeneration++
        keepaliveRunning.set(false)
        keepaliveJob?.cancel()
        keepaliveJob = null
        candidateClient?.close()
        candidateClient = null
        candidateConnector.release()
        audioService?.stopSession(reason)
        activeClient?.close()
        activeClient = null
        activePayload = null
        hotspotConnector.release()
        _uiState.update {
            it.copy(
                phase = if (reason != null) VoceUiPhase.ERROR else VoceUiPhase.DISCONNECTED,
                statusDetail = reason ?: "Trasmissione terminata. Microfono, camera e rete rilasciati.",
                errorBanner = reason,
                wifiInfo = null,
            )
        }
    }

    fun onPermissionDenied(permissionLabel: String, permanent: Boolean) {
        val msg = if (permanent) {
            "Permesso $permissionLabel negato in modo permanente. Abilitalo nelle Impostazioni app."
        } else {
            "Permesso $permissionLabel necessario per questa funzione."
        }
        _uiState.update {
            it.copy(phase = VoceUiPhase.ERROR, statusDetail = msg, errorBanner = msg)
        }
    }

    fun onMicPermissionRevoked() {
        stopStreaming("Permesso microfono revocato: cattura interrotta e risorse rilasciate.")
    }

    override fun onCleared() {
        usbDiscovery.stop()
        stopStreaming(null)
        metricsJob?.cancel()
        if (serviceBound) {
            runCatching { appContext.unbindService(serviceConnection) }
            serviceBound = false
        }
        super.onCleared()
    }
}
