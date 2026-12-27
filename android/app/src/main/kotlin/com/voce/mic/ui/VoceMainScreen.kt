// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.ui

import android.app.Activity
import android.provider.Settings
import android.view.SurfaceHolder
import android.view.SurfaceView
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import com.voce.mic.camera.CameraLiveConfig
import com.voce.mic.camera.ScreenLiveConfig
import com.voce.mic.camera.VideoCapabilityFilter
import com.voce.mic.design.BipolarAudioWaveform
import com.voce.mic.design.SeparateDbfsMeter
import com.voce.mic.design.VoceColorTokens
import com.voce.mic.design.VocePixelButton
import com.voce.mic.design.VocePixelLogo
import com.voce.mic.design.VocePixelPanel
import com.voce.mic.inference.BackendMode
import com.voce.mic.transport.UsbTetheringDiscovery
import kotlin.math.roundToInt

/**
 * Interfaccia mobile unificata stile OBS Studio (RC12):
 *  - STUDIO: unica dashboard con Preview, dock SORGENTI indipendenti (Fotocamera, Schermo, Microfono
 *    attivabili anche simultaneamente e a caldo), Mixer audio e selezione dispositivo PC.
 *  - DISPOSITIVI: elenco PC rilevati/salvati (astrazione dispositivo, non reti Wi-Fi raw) + USB-C.
 *  - OPZIONI: tutte le impostazioni Video (allineate all'hardware reale), Schermo Live, Audio/IA
 *    e Dispositivi/Connessione, salvate automaticamente.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun VoceMainScreen(
    state: VoceUiState,
    onPairClick: () -> Unit,
    onStartClick: () -> Unit,
    onStopClick: () -> Unit,
    onMuteToggle: () -> Unit,
    onOpenDetails: () -> Unit,
    onCloseDetails: () -> Unit,
    onClearClip: () -> Unit,
    onBackendModeChange: (BackendMode) -> Unit,
    onModelAssetChange: (String) -> Unit,
    onGainChange: (Float) -> Unit,
    onCompareOriginalChange: (Boolean) -> Unit,
    onWifiLockChange: (Boolean) -> Unit,
    onWakeLockChange: (Boolean) -> Unit,
    onStudioModeChange: (VoceStudioMode) -> Unit = {},
    onVideoSourceChange: (VoceVideoSource) -> Unit = {},
    onScreenPresetChange: (String) -> Unit = {},
    onShowMotionTestOverlayChange: (Boolean) -> Unit = {},
    onVideoPresetChange: (String) -> Unit = {},
    onTransportPrefChange: (AndroidTransportPref) -> Unit = {},
    onTabChange: (VoceMobileTab) -> Unit = {},
    onSearchUsbNow: () -> Unit = {},
    onConfirmUsbPairing: () -> Unit = {},
    onRejectUsbPairing: () -> Unit = {},
    onToggleBlackout: () -> Unit = {},
    onAttachPreviewSurface: (android.view.Surface?) -> Unit = {},
    onForgetPc: (String) -> Unit = {},
    onConnectSavedPc: (String) -> Unit = {},
    onAutoConnectClick: () -> Unit = {},
    onMicEnabledChange: (Boolean) -> Unit = {},
    onCameraEnabledChange: (Boolean) -> Unit = {},
    onScreenEnabledChange: (Boolean) -> Unit = {},
    onCameraConfigChange: (CameraLiveConfig) -> Unit = {},
    onScreenConfigChange: (ScreenLiveConfig) -> Unit = {},
    onDspFlagsChange: (Boolean, Boolean, Boolean) -> Unit = { _, _, _ -> },
    onAutoConnectPrefChange: (Boolean) -> Unit = {},
    onAutoReconnectPrefChange: (Boolean) -> Unit = {},
    onRefreshDevices: () -> Unit = {},
) {
    val context = LocalContext.current
    val activity = context as? Activity
    val reduceMotion = remember(context) {
        runCatching {
            Settings.Global.getFloat(context.contentResolver, Settings.Global.ANIMATOR_DURATION_SCALE, 1f) == 0f
        }.getOrDefault(false)
    }

    DisposableEffect(state.blackoutActive) {
        val lp = activity?.window?.attributes
        val prev = lp?.screenBrightness ?: -1f
        if (state.blackoutActive && lp != null) {
            lp.screenBrightness = 0.01f
            activity.window.attributes = lp
        }
        onDispose {
            if (state.blackoutActive && lp != null) {
                lp.screenBrightness = prev
                activity.window.attributes = lp
            }
        }
    }

    if (state.showMotionTestOverlay) {
        Motion60FpsTestOverlay(onClose = { onShowMotionTestOverlayChange(false) })
        return
    }

    if (state.blackoutActive) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(VoceColorTokens.NeroVideo)
                .pointerInput(Unit) { detectTapGestures(onDoubleTap = { onToggleBlackout() }) },
            contentAlignment = Alignment.Center,
        ) {
            Text(
                text = "PREVIEW OSCURATA · ENCODER ATTIVO\nDoppio tocco per riattivare",
                color = VoceColorTokens.TestoSecondario.copy(alpha = 0.55f),
                fontSize = 12.sp,
                fontFamily = FontFamily.Monospace,
            )
        }
        return
    }

    val isLive = state.phase == VoceUiPhase.LIVE
    val isMuted = state.phase == VoceUiPhase.MUTED
    val isStreaming = isLive || isMuted
    val isConnected = state.phase == VoceUiPhase.READY || isStreaming
    val statusColor = when (state.phase) {
        VoceUiPhase.LIVE, VoceUiPhase.READY -> VoceColorTokens.RossoAttivo
        VoceUiPhase.MUTED, VoceUiPhase.ERROR, VoceUiPhase.PAIRING, VoceUiPhase.RECONNECTING -> VoceColorTokens.Attenzione
        VoceUiPhase.DISCONNECTED -> VoceColorTokens.TestoSecondario
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(VoceColorTokens.Fondo)
            .statusBarsPadding()
            .navigationBarsPadding(),
    ) {
        // Header compatto
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .background(VoceColorTokens.Pannello)
                .border(1.dp, VoceColorTokens.BordoSecondario)
                .padding(horizontal = 16.dp, vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            VocePixelLogo()
            Text(
                text = "VOCE",
                color = VoceColorTokens.TestoAvorio,
                fontSize = 18.sp,
                fontWeight = FontWeight.Bold,
                fontFamily = FontFamily.Monospace,
                letterSpacing = 1.5.sp,
            )
            Box(
                modifier = Modifier
                    .background(VoceColorTokens.Fondo)
                    .border(1.dp, statusColor)
                    .padding(horizontal = 8.dp, vertical = 3.dp),
            ) {
                Text(
                    text = state.phase.label.uppercase(),
                    color = statusColor,
                    fontSize = 10.sp,
                    fontWeight = FontWeight.Bold,
                    fontFamily = FontFamily.Monospace,
                )
            }
            Spacer(Modifier.weight(1f))
            Box(
                modifier = Modifier
                    .heightIn(min = 44.dp)
                    .border(1.dp, VoceColorTokens.BordoSecondario)
                    .background(VoceColorTokens.Fondo)
                    .clickable(onClick = onOpenDetails)
                    .padding(horizontal = 10.dp, vertical = 6.dp),
                contentAlignment = Alignment.Center,
            ) {
                Text("DIAG", color = VoceColorTokens.TestoAvorio, fontSize = 11.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace)
            }
        }

        // Contenuto scorrevole per tab
        Column(
            modifier = Modifier
                .weight(1f)
                .verticalScroll(rememberScrollState())
                .padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            // Nome completo del PC (mai troncato)
            Text(
                text = state.pcName,
                color = VoceColorTokens.TestoAvorio,
                fontSize = 15.sp,
                fontWeight = FontWeight.SemiBold,
            )

            if (state.errorBanner != null) {
                VocePixelPanel(borderColor = VoceColorTokens.Attenzione) {
                    Text(state.errorBanner, color = VoceColorTokens.Attenzione, fontSize = 12.sp)
                }
            }

            when (state.activeTab) {
                VoceMobileTab.MONITOR -> StudioUnifiedTab(
                    state = state,
                    isStreaming = isStreaming,
                    isConnected = isConnected,
                    isMuted = isMuted,
                    reduceMotion = reduceMotion,
                    onMicEnabledChange = onMicEnabledChange,
                    onCameraEnabledChange = onCameraEnabledChange,
                    onScreenEnabledChange = onScreenEnabledChange,
                    onScreenConfigChange = onScreenConfigChange,
                    onGainChange = onGainChange,
                    onMuteToggle = onMuteToggle,
                    onClearClip = onClearClip,
                    onToggleBlackout = onToggleBlackout,
                    onAttachPreviewSurface = onAttachPreviewSurface,
                    onConnectSavedPc = onConnectSavedPc,
                    onPairClick = onPairClick,
                    onStartClick = onStartClick,
                    onStopClick = onStopClick,
                    onOpenOptions = { onTabChange(VoceMobileTab.SETTINGS) },
                    onOpenDevices = { onTabChange(VoceMobileTab.AUDIO) },
                )

                VoceMobileTab.AUDIO -> DevicesTab(
                    state = state,
                    onConnectSavedPc = onConnectSavedPc,
                    onForgetPc = onForgetPc,
                    onPairClick = onPairClick,
                    onRefreshDevices = onRefreshDevices,
                    onSearchUsbNow = onSearchUsbNow,
                    onConfirmUsbPairing = onConfirmUsbPairing,
                    onRejectUsbPairing = onRejectUsbPairing,
                    onOpenUsbSettings = { UsbTetheringDiscovery.openUsbTetheringSettings(context) },
                )

                VoceMobileTab.SETTINGS -> FullOptionsTab(
                    state = state,
                    isStreaming = isStreaming,
                    onCameraConfigChange = onCameraConfigChange,
                    onScreenConfigChange = onScreenConfigChange,
                    onShowMotionTestOverlayChange = onShowMotionTestOverlayChange,
                    onGainChange = onGainChange,
                    onBackendModeChange = onBackendModeChange,
                    onModelAssetChange = onModelAssetChange,
                    onDspFlagsChange = onDspFlagsChange,
                    onCompareOriginalChange = onCompareOriginalChange,
                    onAutoConnectPrefChange = onAutoConnectPrefChange,
                    onAutoReconnectPrefChange = onAutoReconnectPrefChange,
                    onTransportPrefChange = onTransportPrefChange,
                    onWifiLockChange = onWifiLockChange,
                    onWakeLockChange = onWakeLockChange,
                )
            }
        }

        // Bottom Navigation Bar a 3 schede chiare
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .background(VoceColorTokens.Pannello)
                .border(1.dp, VoceColorTokens.BordoSecondario)
                .selectableGroup()
                .padding(horizontal = 8.dp, vertical = 6.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            VoceMobileTab.entries.forEach { tab ->
                val active = state.activeTab == tab
                Box(
                    modifier = Modifier
                        .weight(1f)
                        .heightIn(min = 48.dp)
                        .border(1.dp, if (active) VoceColorTokens.RossoAttivo else VoceColorTokens.BordoSecondario)
                        .background(if (active) VoceColorTokens.RossoAttivo else VoceColorTokens.Fondo)
                        .semantics(mergeDescendants = true) {
                            this.role = Role.Tab
                            this.selected = active
                        }
                        .clickable { onTabChange(tab) },
                    contentAlignment = Alignment.Center,
                ) {
                    Text(
                        text = tab.label,
                        color = if (active) VoceColorTokens.TestoSuRosso else VoceColorTokens.TestoAvorio,
                        fontSize = 11.sp,
                        fontWeight = FontWeight.Bold,
                        fontFamily = FontFamily.Monospace,
                    )
                }
            }
        }
    }

    if (state.showDetails) {
        DiagnosticsBottomSheet(state = state, onDismiss = onCloseDetails)
    }
}

@Composable
private fun StudioUnifiedTab(
    state: VoceUiState,
    isStreaming: Boolean,
    isConnected: Boolean,
    isMuted: Boolean,
    reduceMotion: Boolean,
    onMicEnabledChange: (Boolean) -> Unit,
    onCameraEnabledChange: (Boolean) -> Unit,
    onScreenEnabledChange: (Boolean) -> Unit,
    onScreenConfigChange: (ScreenLiveConfig) -> Unit,
    onGainChange: (Float) -> Unit,
    onMuteToggle: () -> Unit,
    onClearClip: () -> Unit,
    onToggleBlackout: () -> Unit,
    onAttachPreviewSurface: (android.view.Surface?) -> Unit,
    onConnectSavedPc: (String) -> Unit,
    onPairClick: () -> Unit,
    onStartClick: () -> Unit,
    onStopClick: () -> Unit,
    onOpenOptions: () -> Unit,
    onOpenDevices: () -> Unit,
) {
    // 1. Preview live (Camera / Schermo / Dual)
    if (isStreaming && state.cameraEnabled) {
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .height(210.dp)
                .background(VoceColorTokens.NeroVideo)
                .border(2.dp, VoceColorTokens.RossoAttivo),
        ) {
            AndroidView(
                modifier = Modifier.fillMaxSize(),
                factory = { ctx ->
                    SurfaceView(ctx).apply {
                        holder.addCallback(object : SurfaceHolder.Callback {
                            override fun surfaceCreated(holder: SurfaceHolder) = onAttachPreviewSurface(holder.surface)
                            override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) = onAttachPreviewSurface(holder.surface)
                            override fun surfaceDestroyed(holder: SurfaceHolder) = onAttachPreviewSurface(null)
                        })
                    }
                },
            )
            if (state.screenEnabled) {
                Box(
                    modifier = Modifier
                        .align(Alignment.TopStart)
                        .padding(8.dp)
                        .background(VoceColorTokens.RossoAttivo)
                        .padding(horizontal = 8.dp, vertical = 3.dp),
                ) {
                    Text(
                        text = "SCHERMO LIVE ${state.metrics.screenFps.toInt()} fps",
                        color = VoceColorTokens.TestoSuRosso,
                        fontSize = 10.sp,
                        fontWeight = FontWeight.Bold,
                        fontFamily = FontFamily.Monospace,
                    )
                }
            }
            Box(
                modifier = Modifier
                    .align(Alignment.BottomEnd)
                    .padding(8.dp)
                    .background(VoceColorTokens.Fondo.copy(alpha = 0.85f))
                    .border(1.dp, VoceColorTokens.BordoSecondario)
                    .clickable(onClick = onToggleBlackout)
                    .padding(horizontal = 10.dp, vertical = 5.dp),
            ) {
                Text("OSCURA", color = VoceColorTokens.TestoAvorio, fontSize = 10.sp, fontFamily = FontFamily.Monospace)
            }
        }
    } else if (isStreaming && state.screenEnabled) {
        VocePixelPanel(borderColor = VoceColorTokens.RossoAttivo) {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(
                    text = "SCHERMO IN DIRETTA · ${state.metrics.screenWidth}×${state.metrics.screenHeight} · ${state.metrics.screenFps.toInt()} fps · ${"%.1f".format(state.metrics.screenKbps / 1000.0)} Mbps",
                    color = VoceColorTokens.RossoAttivo,
                    fontSize = 11.sp,
                    fontWeight = FontWeight.Bold,
                    fontFamily = FontFamily.Monospace,
                )
                Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    listOf(6 to "6M", 10 to "10M", 16 to "16M").forEach { (bps, lbl) ->
                        val active = state.screenConfig.bitrateMbps == bps
                        FilterChip(
                            selected = active,
                            onClick = { onScreenConfigChange(state.screenConfig.copy(bitrateMbps = bps)) },
                            label = { Text(lbl, fontSize = 11.sp) },
                            colors = FilterChipDefaults.filterChipColors(selectedContainerColor = VoceColorTokens.RossoAttivo, selectedLabelColor = VoceColorTokens.TestoSuRosso),
                        )
                    }
                    listOf(30, 60).forEach { fps ->
                        val active = state.screenConfig.fps == fps
                        FilterChip(
                            selected = active,
                            onClick = { onScreenConfigChange(state.screenConfig.copy(fps = fps)) },
                            label = { Text("${fps}fps", fontSize = 11.sp) },
                            colors = FilterChipDefaults.filterChipColors(selectedContainerColor = VoceColorTokens.RossoAttivo, selectedLabelColor = VoceColorTokens.TestoSuRosso),
                        )
                    }
                }
            }
        }
    }

    // 2. Dock SORGENTI stile OBS (toggle indipendenti, anche simultanei e a caldo!)
    VocePixelPanel {
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                Text("SORGENTI (ATTIVE INSIEME)", color = VoceColorTokens.RossoAttivo, fontSize = 11.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace)
                Text(
                    text = "CONFIGURA →",
                    color = VoceColorTokens.TestoSecondario,
                    fontSize = 10.sp,
                    fontFamily = FontFamily.Monospace,
                    modifier = Modifier.clickable(onClick = onOpenOptions).padding(4.dp),
                )
            }
            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                SourceToggleTile(
                    title = "CAMERA",
                    subtitle = state.cameraConfig.summaryShort,
                    enabled = state.cameraEnabled,
                    onClick = { onCameraEnabledChange(!state.cameraEnabled) },
                    modifier = Modifier.weight(1f),
                )
                SourceToggleTile(
                    title = "SCHERMO",
                    subtitle = state.screenConfig.summaryShort,
                    enabled = state.screenEnabled,
                    onClick = { onScreenEnabledChange(!state.screenEnabled) },
                    modifier = Modifier.weight(1f),
                )
                SourceToggleTile(
                    title = "AUDIO",
                    subtitle = "Opus 500k",
                    enabled = state.micEnabled,
                    onClick = { onMicEnabledChange(!state.micEnabled) },
                    modifier = Modifier.weight(1f),
                )
            }
        }
    }

    // 3. Mixer Audio (solo quando Microfono è abilitato e in diretta: zero finti -96 dBFS!)
    if (isStreaming && state.micEnabled) {
        VocePixelPanel {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        text = "MIXER AUDIO · ${state.metrics.verifiedBackend.label}",
                        color = VoceColorTokens.TestoAvorio,
                        fontSize = 11.sp,
                        fontWeight = FontWeight.Bold,
                        fontFamily = FontFamily.Monospace,
                    )
                    Text(
                        text = if (isMuted) "MUTO" else "ON",
                        color = if (isMuted) VoceColorTokens.Attenzione else VoceColorTokens.Ok,
                        fontSize = 11.sp,
                        fontWeight = FontWeight.Bold,
                        fontFamily = FontFamily.Monospace,
                        modifier = Modifier.clickable(onClick = onMuteToggle).padding(4.dp),
                    )
                }
                BipolarAudioWaveform(
                    minColumns = state.metrics.waveformMin,
                    maxColumns = state.metrics.waveformMax,
                    isLive = !isMuted,
                    modifier = Modifier.fillMaxWidth(),
                )
                SeparateDbfsMeter(
                    rmsDbfs = state.metrics.meter.rmsDbfs,
                    peakDbfs = state.metrics.meter.peakDbfs,
                    clipping = state.metrics.meter.clipping,
                    modifier = Modifier.fillMaxWidth().clickable(onClick = onClearClip),
                )
                Text("Gain: ${"%.1f".format(state.gainDb)} dB", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
                Slider(
                    value = state.gainDb,
                    onValueChange = onGainChange,
                    valueRange = -12f..24f,
                    colors = SliderDefaults.colors(thumbColor = VoceColorTokens.RossoAttivo, activeTrackColor = VoceColorTokens.RossoAttivo),
                )
            }
        }
    }

    // 4. Telemetria compatta in diretta
    if (isStreaming) {
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            TelemetryTile(
                label = "CAMERA",
                value = if (state.cameraEnabled) "${state.metrics.videoFps.toInt()} fps" else "OFF",
                sub = if (state.cameraEnabled) "${"%.1f".format(state.metrics.videoKbps / 1000.0)}M · NACK ${state.metrics.videoRetransmittedPackets}" else "—",
                highlight = if (state.cameraEnabled) VoceColorTokens.RossoAttivo else VoceColorTokens.TestoSecondario,
                modifier = Modifier.weight(1f),
            )
            TelemetryTile(
                label = "SCHERMO",
                value = if (state.screenEnabled) "${state.metrics.screenFps.toInt()} fps" else "OFF",
                sub = if (state.screenEnabled) "${"%.1f".format(state.metrics.screenKbps / 1000.0)}M" else "—",
                highlight = if (state.screenEnabled) VoceColorTokens.RossoAttivo else VoceColorTokens.TestoSecondario,
                modifier = Modifier.weight(1f),
            )
            TelemetryTile(
                label = "OPUS",
                value = if (state.micEnabled) "${state.metrics.opusEffectiveKbps.toInt()}k" else "OFF",
                sub = if (state.micEnabled) "IA ${"%.1f".format(state.metrics.inferP50Ms)}ms" else "—",
                highlight = if (state.micEnabled) VoceColorTokens.Ok else VoceColorTokens.TestoSecondario,
                modifier = Modifier.weight(1f),
            )
        }
    }

    // 5. Azione primaria: Selezione PC (se disconnesso) oppure Avvia/Ferma diretta
    if (!isConnected) {
        val topDevice = state.discoveredPcs.firstOrNull { it.canAutoConnect }
        VocePixelPanel {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(state.statusDetail, color = VoceColorTokens.TestoSecondario, fontSize = 12.sp)
                if (topDevice != null) {
                    VocePixelButton(
                        text = "Connetti a ${topDevice.pcName}",
                        onClick = { onConnectSavedPc(topDevice.peerId) },
                        reducedMotion = reduceMotion,
                        modifier = Modifier.fillMaxWidth(),
                    )
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        VocePixelButton(
                            text = "Dispositivi",
                            isPrimary = false,
                            onClick = onOpenDevices,
                            modifier = Modifier.weight(1f),
                        )
                        VocePixelButton(
                            text = "Abbina QR",
                            isPrimary = false,
                            onClick = onPairClick,
                            modifier = Modifier.weight(1f),
                        )
                    }
                } else {
                    VocePixelButton(
                        text = "Abbina nuovo PC (QR)",
                        onClick = onPairClick,
                        reducedMotion = reduceMotion,
                        modifier = Modifier.fillMaxWidth(),
                    )
                }
            }
        }
    } else if (!isStreaming) {
        VocePixelButton(
            text = "AVVIA DIRETTA",
            enabled = state.cameraEnabled || state.screenEnabled || state.micEnabled,
            onClick = onStartClick,
            reducedMotion = reduceMotion,
            modifier = Modifier.fillMaxWidth(),
        )
    } else {
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            if (state.micEnabled) {
                VocePixelButton(
                    text = if (isMuted) "Riattiva Audio" else "Muto",
                    isPrimary = false,
                    onClick = onMuteToggle,
                    modifier = Modifier.weight(1f),
                )
            }
            VocePixelButton(
                text = "FERMA DIRETTA",
                onClick = onStopClick,
                modifier = Modifier.weight(1f),
            )
        }
    }
}

@Composable
private fun SourceToggleTile(
    title: String,
    subtitle: String,
    enabled: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    Column(
        modifier = modifier
            .heightIn(min = 66.dp)
            .background(if (enabled) VoceColorTokens.RossoAttivo.copy(alpha = 0.16f) else VoceColorTokens.Fondo)
            .border(if (enabled) 2.dp else 1.dp, if (enabled) VoceColorTokens.RossoAttivo else VoceColorTokens.BordoSecondario)
            .clickable(onClick = onClick)
            .padding(8.dp),
        verticalArrangement = Arrangement.spacedBy(3.dp),
    ) {
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
            Text(title, color = if (enabled) VoceColorTokens.TestoAvorio else VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace)
            Text(if (enabled) "ON" else "OFF", color = if (enabled) VoceColorTokens.RossoAttivo else VoceColorTokens.TestoSecondario, fontSize = 9.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace)
        }
        Text(subtitle, color = VoceColorTokens.TestoSecondario, fontSize = 9.sp, fontFamily = FontFamily.Monospace, maxLines = 1)
    }
}

@Composable
private fun DevicesTab(
    state: VoceUiState,
    onConnectSavedPc: (String) -> Unit,
    onForgetPc: (String) -> Unit,
    onPairClick: () -> Unit,
    onRefreshDevices: () -> Unit,
    onSearchUsbNow: () -> Unit,
    onConfirmUsbPairing: () -> Unit,
    onRejectUsbPairing: () -> Unit,
    onOpenUsbSettings: () -> Unit,
) {
    var showUsb by remember { mutableStateOf(false) }

    VocePixelPanel {
        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                Text("PC DISPONIBILI E STORICO", color = VoceColorTokens.RossoAttivo, fontSize = 12.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace)
                Text(
                    text = "AGGIORNA",
                    color = VoceColorTokens.TestoAvorio,
                    fontSize = 11.sp,
                    fontFamily = FontFamily.Monospace,
                    modifier = Modifier.clickable(onClick = onRefreshDevices).padding(4.dp),
                )
            }
            if (state.discoveredPcs.isEmpty()) {
                Text(
                    text = "Nessun PC salvato. Abbina il tuo PC una sola volta con il QR: dalle prossime aperture si connetterà in automatico selezionandolo qui.",
                    color = VoceColorTokens.TestoSecondario,
                    fontSize = 12.sp,
                )
            } else {
                state.discoveredPcs.forEach { dev ->
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .background(VoceColorTokens.Fondo)
                            .border(1.dp, if (dev.status == PcDeviceStatus.CONNECTED) VoceColorTokens.Ok else VoceColorTokens.BordoSecondario)
                            .padding(10.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                            Text(dev.pcName, color = VoceColorTokens.TestoAvorio, fontWeight = FontWeight.Bold, fontSize = 14.sp)
                            Text(
                                text = "${dev.status.label} · ${dev.transportBadge}",
                                color = when (dev.status) {
                                    PcDeviceStatus.CONNECTED -> VoceColorTokens.Ok
                                    PcDeviceStatus.ONLINE, PcDeviceStatus.USB_READY -> VoceColorTokens.Attenzione
                                    PcDeviceStatus.SAVED -> VoceColorTokens.TestoSecondario
                                },
                                fontSize = 11.sp,
                                fontFamily = FontFamily.Monospace,
                            )
                        }
                        if (dev.canAutoConnect && dev.status != PcDeviceStatus.CONNECTED) {
                            Text(
                                text = "CONNETTI",
                                color = VoceColorTokens.Ok,
                                fontSize = 11.sp,
                                fontWeight = FontWeight.Bold,
                                fontFamily = FontFamily.Monospace,
                                modifier = Modifier.clickable { onConnectSavedPc(dev.peerId) }.padding(8.dp),
                            )
                        }
                        Text(
                            text = "RIMUOVI",
                            color = VoceColorTokens.Attenzione,
                            fontSize = 10.sp,
                            fontFamily = FontFamily.Monospace,
                            modifier = Modifier.clickable { onForgetPc(dev.peerId) }.padding(8.dp),
                        )
                    }
                }
            }
            VocePixelButton(text = "Abbina nuovo PC (QR)", onClick = onPairClick, modifier = Modifier.fillMaxWidth())
        }
    }

    // Sezione USB-C avanzata collassabile
    VocePixelPanel {
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(
                modifier = Modifier.fillMaxWidth().clickable { showUsb = !showUsb },
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text("COLLEGAMENTO DI RISERVA USB-C", color = VoceColorTokens.TestoAvorio, fontSize = 11.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace)
                Text(if (showUsb) "▲" else "▼", color = VoceColorTokens.TestoSecondario, fontSize = 12.sp)
            }
            if (showUsb) {
                Text(state.usbState.messageIt, color = VoceColorTokens.TestoSecondario, fontSize = 12.sp)
                val code = state.pendingUsbPairingCode
                if (code != null) {
                    Text("CODICE: $code", color = VoceColorTokens.Ok, fontSize = 16.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace)
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        VocePixelButton(text = "Conferma", onClick = onConfirmUsbPairing, modifier = Modifier.weight(1f))
                        VocePixelButton(text = "Rifiuta", isPrimary = false, onClick = onRejectUsbPairing, modifier = Modifier.weight(1f))
                    }
                }
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    VocePixelButton(text = "Tethering USB", isPrimary = false, onClick = onOpenUsbSettings, modifier = Modifier.weight(1f))
                    VocePixelButton(text = "Cerca USB", isPrimary = false, onClick = onSearchUsbNow, modifier = Modifier.weight(1f))
                }
            }
        }
    }
}

@Composable
private fun FullOptionsTab(
    state: VoceUiState,
    isStreaming: Boolean,
    onCameraConfigChange: (CameraLiveConfig) -> Unit,
    onScreenConfigChange: (ScreenLiveConfig) -> Unit,
    onShowMotionTestOverlayChange: (Boolean) -> Unit,
    onGainChange: (Float) -> Unit,
    onBackendModeChange: (BackendMode) -> Unit,
    onModelAssetChange: (String) -> Unit,
    onDspFlagsChange: (Boolean, Boolean, Boolean) -> Unit,
    onCompareOriginalChange: (Boolean) -> Unit,
    onAutoConnectPrefChange: (Boolean) -> Unit,
    onAutoReconnectPrefChange: (Boolean) -> Unit,
    onTransportPrefChange: (AndroidTransportPref) -> Unit,
    onWifiLockChange: (Boolean) -> Unit,
    onWakeLockChange: (Boolean) -> Unit,
) {
    val activeLens = state.availableLenses.firstOrNull { it.cameraId == state.cameraConfig.lensId } ?: state.availableLenses.firstOrNull()
    val resOptions = activeLens?.let { VideoCapabilityFilter.supportedResolutionsFor(it) } ?: listOf(1280 to 720, 1920 to 1080)
    val fpsOptions = activeLens?.let { VideoCapabilityFilter.supportedFpsFor(it, state.cameraConfig.width, state.cameraConfig.height) } ?: listOf(30, 60)
    val stabOptions = activeLens?.let { VideoCapabilityFilter.supportedStabilizationModesFor(it) } ?: listOf("OFF", "EIS Only", "Tripod / Studio")

    // 1. VIDEO (FOTOCAMERA — allineato alle capacità reali del telefono)
    VocePixelPanel {
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text("1 · VIDEO (FOTOCAMERA)", color = VoceColorTokens.RossoAttivo, fontSize = 12.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace)

            Text("Sensore / Lente", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            Row(modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                state.availableLenses.forEach { lens ->
                    val sel = state.cameraConfig.lensId == lens.cameraId
                    FilterChip(
                        selected = sel,
                        onClick = { onCameraConfigChange(state.cameraConfig.copy(lensId = lens.cameraId)) },
                        label = { Text(VideoCapabilityFilter.lensDisplayLabel(lens), fontSize = 11.sp) },
                        colors = FilterChipDefaults.filterChipColors(selectedContainerColor = VoceColorTokens.RossoAttivo, selectedLabelColor = VoceColorTokens.TestoSuRosso),
                    )
                }
            }

            Text("Risoluzione (filtrata per lente)", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                resOptions.forEach { (w, h) ->
                    val lbl = when { w >= 3840 -> "4K"; w >= 1920 -> "1080p"; else -> "720p" }
                    val sel = state.cameraConfig.width == w && state.cameraConfig.height == h
                    FilterChip(
                        selected = sel,
                        onClick = { onCameraConfigChange(state.cameraConfig.copy(width = w, height = h)) },
                        label = { Text(lbl, fontSize = 12.sp) },
                        colors = FilterChipDefaults.filterChipColors(selectedContainerColor = VoceColorTokens.RossoAttivo, selectedLabelColor = VoceColorTokens.TestoSuRosso),
                    )
                }
            }

            Text("FPS massimi supportati", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                fpsOptions.forEach { fps ->
                    FilterChip(
                        selected = state.cameraConfig.fps == fps,
                        onClick = { onCameraConfigChange(state.cameraConfig.copy(fps = fps)) },
                        label = { Text("$fps fps", fontSize = 12.sp) },
                        colors = FilterChipDefaults.filterChipColors(selectedContainerColor = VoceColorTokens.RossoAttivo, selectedLabelColor = VoceColorTokens.TestoSuRosso),
                    )
                }
            }

            Text("Bitrate Camera: ${state.cameraConfig.bitrateMbps} Mbps", color = VoceColorTokens.TestoAvorio, fontSize = 12.sp, fontFamily = FontFamily.Monospace)
            Slider(
                value = state.cameraConfig.bitrateMbps.toFloat(),
                onValueChange = { onCameraConfigChange(state.cameraConfig.copy(bitrateMbps = it.roundToInt())) },
                valueRange = 4f..45f,
                colors = SliderDefaults.colors(thumbColor = VoceColorTokens.RossoAttivo, activeTrackColor = VoceColorTokens.RossoAttivo),
            )

            Text("Codec Hardware", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf("HEVC_8" to "HEVC 8b HW", "HEVC_10" to "HEVC 10b", "APV" to "APV 4:2:2").forEach { (id, lbl) ->
                    FilterChip(
                        selected = state.cameraConfig.codec == id,
                        onClick = { onCameraConfigChange(state.cameraConfig.copy(codec = id)) },
                        label = { Text(lbl, fontSize = 11.sp) },
                        colors = FilterChipDefaults.filterChipColors(selectedContainerColor = VoceColorTokens.RossoAttivo, selectedLabelColor = VoceColorTokens.TestoSuRosso),
                    )
                }
            }

            Text("Stabilizzazione", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            Row(modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                stabOptions.forEach { mode ->
                    FilterChip(
                        selected = state.cameraConfig.stabilization == mode,
                        onClick = { onCameraConfigChange(state.cameraConfig.copy(stabilization = mode)) },
                        label = { Text(mode, fontSize = 11.sp) },
                        colors = FilterChipDefaults.filterChipColors(selectedContainerColor = VoceColorTokens.RossoAttivo, selectedLabelColor = VoceColorTokens.TestoSuRosso),
                    )
                }
            }

            Text("Zoom: ${"%.1f".format(state.cameraConfig.zoom)}x", color = VoceColorTokens.TestoAvorio, fontSize = 12.sp, fontFamily = FontFamily.Monospace)
            Slider(
                value = state.cameraConfig.zoom,
                onValueChange = { onCameraConfigChange(state.cameraConfig.copy(zoom = it)) },
                valueRange = 0.6f..5.0f,
                colors = SliderDefaults.colors(thumbColor = VoceColorTokens.RossoAttivo, activeTrackColor = VoceColorTokens.RossoAttivo),
            )
            OptionSwitchRow("Full Sensor / Open Gate", state.cameraConfig.fullSensor) {
                onCameraConfigChange(state.cameraConfig.copy(fullSensor = it))
            }
        }
    }

    // 2. SCHERMO (configurabile live senza fermare la sessione!)
    VocePixelPanel {
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                Text("2 · SCHERMO (LIVE)", color = VoceColorTokens.RossoAttivo, fontSize = 12.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace)
                if (isStreaming && state.screenEnabled) {
                    Text("MODIFICA LIVE ATTIVA", color = VoceColorTokens.Ok, fontSize = 9.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace)
                }
            }
            Text("Risoluzione", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf("720p", "1080p", "Nativo").forEach { res ->
                    FilterChip(
                        selected = state.screenConfig.resolution == res,
                        onClick = { onScreenConfigChange(state.screenConfig.copy(resolution = res)) },
                        label = { Text(res, fontSize = 12.sp) },
                        colors = FilterChipDefaults.filterChipColors(selectedContainerColor = VoceColorTokens.RossoAttivo, selectedLabelColor = VoceColorTokens.TestoSuRosso),
                    )
                }
            }
            Text("FPS Schermo", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf(30, 60).forEach { fps ->
                    FilterChip(
                        selected = state.screenConfig.fps == fps,
                        onClick = { onScreenConfigChange(state.screenConfig.copy(fps = fps)) },
                        label = { Text("$fps fps", fontSize = 12.sp) },
                        colors = FilterChipDefaults.filterChipColors(selectedContainerColor = VoceColorTokens.RossoAttivo, selectedLabelColor = VoceColorTokens.TestoSuRosso),
                    )
                }
            }
            Text("Bitrate Schermo: ${state.screenConfig.bitrateMbps} Mbps", color = VoceColorTokens.TestoAvorio, fontSize = 12.sp, fontFamily = FontFamily.Monospace)
            Slider(
                value = state.screenConfig.bitrateMbps.toFloat(),
                onValueChange = { onScreenConfigChange(state.screenConfig.copy(bitrateMbps = it.roundToInt())) },
                valueRange = 4f..20f,
                colors = SliderDefaults.colors(thumbColor = VoceColorTokens.RossoAttivo, activeTrackColor = VoceColorTokens.RossoAttivo),
            )
            Text("Orientamento", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf("Auto", "Verticale", "Orizzontale").forEach { ori ->
                    FilterChip(
                        selected = state.screenConfig.orientation == ori,
                        onClick = { onScreenConfigChange(state.screenConfig.copy(orientation = ori)) },
                        label = { Text(ori, fontSize = 11.sp) },
                        colors = FilterChipDefaults.filterChipColors(selectedContainerColor = VoceColorTokens.RossoAttivo, selectedLabelColor = VoceColorTokens.TestoSuRosso),
                    )
                }
            }
            VocePixelButton(
                text = "Test pattern 60 fps",
                isPrimary = false,
                onClick = { onShowMotionTestOverlayChange(true) },
                modifier = Modifier.fillMaxWidth(),
            )
        }
    }

    // 3. AUDIO & IA
    VocePixelPanel {
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text("3 · AUDIO & IA", color = VoceColorTokens.RossoAttivo, fontSize = 12.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace)
            Text("Gain microfono: ${"%.1f".format(state.gainDb)} dB", color = VoceColorTokens.TestoAvorio, fontSize = 12.sp, fontFamily = FontFamily.Monospace)
            Slider(
                value = state.gainDb,
                onValueChange = onGainChange,
                valueRange = -12f..24f,
                colors = SliderDefaults.colors(thumbColor = VoceColorTokens.RossoAttivo, activeTrackColor = VoceColorTokens.RossoAttivo),
            )
            Text("Backend RNNoise IA", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            Row(modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                BackendMode.entries.forEach { mode ->
                    FilterChip(
                        selected = state.backendMode == mode,
                        onClick = { onBackendModeChange(mode) },
                        label = { Text(mode.label, fontSize = 11.sp) },
                        colors = FilterChipDefaults.filterChipColors(selectedContainerColor = VoceColorTokens.RossoAttivo, selectedLabelColor = VoceColorTokens.TestoSuRosso),
                    )
                }
            }
            Text("Modello LiteRT", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf("models/rnnoise_fp16.tflite" to "FP16", "models/rnnoise_int8.tflite" to "INT8", "models/rnnoise_fp32.tflite" to "FP32").forEach { (path, lbl) ->
                    FilterChip(
                        selected = state.modelAsset == path,
                        onClick = { onModelAssetChange(path) },
                        label = { Text(lbl, fontSize = 11.sp) },
                        colors = FilterChipDefaults.filterChipColors(selectedContainerColor = VoceColorTokens.RossoAttivo, selectedLabelColor = VoceColorTokens.TestoSuRosso),
                    )
                }
            }
            OptionSwitchRow("High-Pass Filter (80 Hz)", state.highPassEnabled) { onDspFlagsChange(it, state.gateEnabled, state.compressorEnabled) }
            OptionSwitchRow("Noise Gate", state.gateEnabled) { onDspFlagsChange(state.highPassEnabled, it, state.compressorEnabled) }
            OptionSwitchRow("Compressore dinamico", state.compressorEnabled) { onDspFlagsChange(state.highPassEnabled, state.gateEnabled, it) }
            OptionSwitchRow("Ascolta originale (bypass IA)", state.compareOriginal, onCompareOriginalChange)
        }
    }

    // 4. DISPOSITIVI & CONNESSIONE
    VocePixelPanel {
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text("4 · DISPOSITIVI & CONNESSIONE", color = VoceColorTokens.RossoAttivo, fontSize = 12.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace)
            OptionSwitchRow("Connessione automatica all'avvio", state.autoConnectOnLaunch, onAutoConnectPrefChange)
            OptionSwitchRow("Riconnessione automatica su caduta", state.autoReconnectOnDrop, onAutoReconnectPrefChange)
            Text("Preferenza trasporto", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                AndroidTransportPref.entries.forEach { pref ->
                    FilterChip(
                        selected = state.transportPref == pref,
                        onClick = { onTransportPrefChange(pref) },
                        label = { Text(pref.label, fontSize = 11.sp) },
                        colors = FilterChipDefaults.filterChipColors(selectedContainerColor = VoceColorTokens.RossoAttivo, selectedLabelColor = VoceColorTokens.TestoSuRosso),
                    )
                }
            }
            OptionSwitchRow("Wi-Fi bassa latenza (WifiLock)", state.useLowLatencyWifiLock, onWifiLockChange)
            OptionSwitchRow("CPU attiva a schermo spento", state.usePartialWakeLock, onWakeLockChange)
            Text(
                text = "Tutte le preferenze vengono salvate localmente e ripristinate automaticamente.",
                color = VoceColorTokens.TestoSecondario,
                fontSize = 11.sp,
            )
        }
    }
}

@Composable
private fun OptionSwitchRow(label: String, checked: Boolean, onCheckedChange: (Boolean) -> Unit) {
    Row(
        modifier = Modifier.fillMaxWidth().heightIn(min = 44.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(label, color = VoceColorTokens.TestoAvorio, fontSize = 13.sp, modifier = Modifier.weight(1f))
        Switch(
            checked = checked,
            onCheckedChange = onCheckedChange,
            colors = SwitchDefaults.colors(checkedThumbColor = VoceColorTokens.RossoAttivo),
        )
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun DiagnosticsBottomSheet(state: VoceUiState, onDismiss: () -> Unit) {
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = VoceColorTokens.Pannello,
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 20.dp, vertical = 12.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Text("DIAGNOSTICA TECNICA", color = VoceColorTokens.RossoAttivo, fontSize = 14.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace)
            val m = state.metrics
            Text("Encoder: ${m.encoderName} (${if (m.encoderHw) "HW" else "SW"}) · ${m.encoderProfile}", color = VoceColorTokens.TestoAvorio, fontSize = 12.sp, fontFamily = FontFamily.Monospace)
            Text("Camera: ${m.cameraFramesProduced} prod · ${m.videoFramesSent} tx · ${m.videoFramesDropped} drop · ${m.cameraColorCurve}", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            Text("Schermo: ${m.screenFramesSent} tx · ${m.screenFramesDropped} drop · ${m.screenWidth}×${m.screenHeight} · ${m.screenConsentState}", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            Text("NACK ritrasmessi: ${m.videoRetransmittedPackets} · IDR rx: ${m.idrRequestsReceived}", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            Text("Audio IA: ${m.verifiedBackend.label} · p50=${"%.2f".format(m.inferP50Ms)}ms p95=${"%.2f".format(m.inferP95Ms)}ms", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            Text("Opus: ${m.opusEffectiveKbps.toInt()} kbps · lookahead ${m.opusLookaheadSamples} camp.", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            Text("Batteria: ${m.batteryPercent}% · ${"%.1f".format(m.batteryTempC)}°C · ${m.thermalLabel}", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            if (state.wifiInfo != null) {
                Text("Link: ${state.wifiInfo.bandLabel} · ${state.wifiInfo.frequencyMhz} MHz · ${state.wifiInfo.standardLabel} · ${state.wifiInfo.linkSpeedMbps} Mbps", color = VoceColorTokens.TestoSecondario, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            }
            Spacer(Modifier.height(16.dp))
        }
    }
}

@Composable
private fun TelemetryTile(
    label: String,
    value: String,
    sub: String,
    highlight: Color,
    modifier: Modifier = Modifier,
) {
    Column(
        modifier = modifier
            .background(VoceColorTokens.Pannello)
            .border(1.dp, VoceColorTokens.BordoSecondario)
            .padding(8.dp),
        verticalArrangement = Arrangement.spacedBy(2.dp),
    ) {
        Text(text = label, color = VoceColorTokens.TestoSecondario, fontSize = 9.sp, fontFamily = FontFamily.Monospace, maxLines = 1)
        Text(text = value, color = highlight, fontSize = 12.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace, maxLines = 1)
        Text(text = sub, color = VoceColorTokens.TestoSecondario, fontSize = 9.sp, fontFamily = FontFamily.Monospace, maxLines = 1)
    }
}

@Composable
private fun Motion60FpsTestOverlay(onClose: () -> Unit) {
    var frameCount by remember { mutableLongStateOf(0L) }
    var elapsedNs by remember { mutableLongStateOf(0L) }
    LaunchedEffect(Unit) {
        val start = withFrameNanos { it }
        while (true) {
            withFrameNanos { now ->
                frameCount++
                elapsedNs = now - start
            }
        }
    }
    val sec = elapsedNs / 1_000_000_000.0
    val measuredFps = if (sec > 0.05) frameCount / sec else 0.0
    val phase = ((frameCount * 14) % 900).toInt()
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(VoceColorTokens.NeroVideo)
            .clickable(onClick = onClose)
            .padding(24.dp),
    ) {
        Column(
            modifier = Modifier.align(Alignment.Center),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Text(
                text = "FRAME #$frameCount",
                color = VoceColorTokens.RossoAttivo,
                fontSize = 36.sp,
                fontWeight = FontWeight.Bold,
                fontFamily = FontFamily.Monospace,
            )
            Text(
                text = "t=${"%.2f".format(sec)} s · ${"%.1f".format(measuredFps)} fps UI",
                color = VoceColorTokens.TestoAvorio,
                fontSize = 18.sp,
                fontFamily = FontFamily.Monospace,
            )
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(48.dp)
                    .background(VoceColorTokens.Pannello)
                    .border(1.dp, VoceColorTokens.BordoSecondario),
            ) {
                Box(
                    modifier = Modifier
                        .offset { IntOffset((phase / 900f * 700f).roundToInt(), 0) }
                        .width(64.dp)
                        .height(48.dp)
                        .background(VoceColorTokens.RossoAttivo),
                )
            }
            Text(
                text = "Tocca ovunque per chiudere il test",
                color = VoceColorTokens.TestoSecondario,
                fontSize = 12.sp,
                fontFamily = FontFamily.Monospace,
            )
        }
    }
}
