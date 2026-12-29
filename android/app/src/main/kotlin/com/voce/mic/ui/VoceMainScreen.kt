// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.ui

import android.app.Activity
import android.provider.Settings
import android.view.SurfaceHolder
import android.view.SurfaceView
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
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
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Devices
import androidx.compose.material.icons.rounded.Settings
import androidx.compose.material.icons.rounded.Videocam
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.OutlinedCard
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Slider
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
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
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import com.voce.mic.camera.CameraLiveConfig
import com.voce.mic.camera.ScreenLiveConfig
import com.voce.mic.camera.VideoCapabilityFilter
import com.voce.mic.design.BipolarAudioWaveform
import com.voce.mic.design.SeparateDbfsMeter
import com.voce.mic.design.VoceButton
import com.voce.mic.design.VoceLogo
import com.voce.mic.design.VocePanel
import com.voce.mic.inference.BackendMode
import com.voce.mic.transport.UsbTetheringDiscovery
import java.util.Locale
import kotlin.math.roundToInt

/**
 * Interfaccia mobile Material 3:
 *  - STUDIO: dashboard con preview, sorgenti indipendenti (Fotocamera, Schermo, Microfono),
 *    mixer audio e selezione dispositivo PC.
 *  - DISPOSITIVI: elenco PC rilevati/salvati + collegamento di riserva USB-C.
 *  - OPZIONI: Video, Schermo Live, Audio/IA e Dispositivi/Connessione.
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
                .background(Color.Black)
                .pointerInput(Unit) { detectTapGestures(onDoubleTap = { onToggleBlackout() }) }
                .semantics { contentDescription = "Anteprima oscurata, encoder attivo" },
            contentAlignment = Alignment.Center,
        ) {
            Column(
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(12.dp),
                modifier = Modifier.padding(24.dp),
            ) {
                Text(
                    text = "Anteprima oscurata · encoder attivo",
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    style = MaterialTheme.typography.bodyMedium,
                )
                TextButton(
                    onClick = onToggleBlackout,
                    modifier = Modifier.heightIn(min = 48.dp),
                ) {
                    Text("Riattiva anteprima")
                }
            }
        }
        return
    }

    val isLive = state.phase == VoceUiPhase.LIVE
    val isMuted = state.phase == VoceUiPhase.MUTED
    val isStreaming = isLive || isMuted
    val isConnected = state.phase == VoceUiPhase.READY || isStreaming
    val phaseColor = when (state.phase) {
        VoceUiPhase.LIVE, VoceUiPhase.READY -> MaterialTheme.colorScheme.primary
        VoceUiPhase.MUTED, VoceUiPhase.ERROR, VoceUiPhase.PAIRING, VoceUiPhase.RECONNECTING -> MaterialTheme.colorScheme.tertiary
        VoceUiPhase.DISCONNECTED -> MaterialTheme.colorScheme.onSurfaceVariant
    }

    Scaffold(
        containerColor = MaterialTheme.colorScheme.background,
        topBar = {
            Surface(color = MaterialTheme.colorScheme.surface, tonalElevation = 2.dp) {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .statusBarsPadding()
                        .heightIn(min = 64.dp)
                        .padding(horizontal = 16.dp, vertical = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    VoceLogo()
                    Text(
                        text = "VOCE",
                        style = MaterialTheme.typography.titleLarge,
                        fontWeight = FontWeight.Bold,
                        letterSpacing = 1.5.sp,
                        modifier = Modifier.semantics { heading() },
                    )
                    Spacer(Modifier.weight(1f))
                    TextButton(
                        onClick = onOpenDetails,
                        modifier = Modifier
                            .heightIn(min = 48.dp)
                            .semantics { contentDescription = "Apri diagnostica tecnica" },
                    ) {
                        Text("DIAG", style = MaterialTheme.typography.labelLarge)
                    }
                }
            }
        },
        bottomBar = {
            NavigationBar(containerColor = MaterialTheme.colorScheme.surface) {
                VoceMobileTab.entries.forEach { tab ->
                    val selected = state.activeTab == tab
                    NavigationBarItem(
                        selected = selected,
                        onClick = { onTabChange(tab) },
                        icon = {
                            Icon(
                                imageVector = when (tab) {
                                    VoceMobileTab.MONITOR -> Icons.Rounded.Videocam
                                    VoceMobileTab.AUDIO -> Icons.Rounded.Devices
                                    VoceMobileTab.SETTINGS -> Icons.Rounded.Settings
                                },
                                contentDescription = null,
                            )
                        },
                        label = { Text(tab.label, style = MaterialTheme.typography.labelMedium) },
                        alwaysShowLabel = true,
                        modifier = Modifier.semantics { role = Role.Tab },
                    )
                }
            }
        },
    ) { innerPadding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(innerPadding)
                .verticalScroll(rememberScrollState())
                .padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Surface(
                    color = MaterialTheme.colorScheme.surfaceVariant,
                    shape = MaterialTheme.shapes.small,
                    border = BorderStroke(1.dp, phaseColor),
                ) {
                    Text(
                        text = state.phase.label.uppercase(),
                        modifier = Modifier.padding(horizontal = 10.dp, vertical = 4.dp),
                        color = phaseColor,
                        style = MaterialTheme.typography.labelMedium,
                    )
                }
                Text(
                    text = state.pcName,
                    style = MaterialTheme.typography.titleMedium,
                    color = MaterialTheme.colorScheme.onBackground,
                )
            }

            if (state.errorBanner != null) {
                Card(
                    modifier = Modifier.fillMaxWidth(),
                    colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.errorContainer),
                ) {
                    Text(
                        text = state.errorBanner,
                        modifier = Modifier.padding(12.dp),
                        color = MaterialTheme.colorScheme.onErrorContainer,
                        style = MaterialTheme.typography.bodyMedium,
                    )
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
    }

    if (state.showDetails) {
        DiagnosticsBottomSheet(state = state, onDismiss = onCloseDetails)
    }
}

@Composable
private fun SectionTitle(text: String) {
    Text(
        text = text,
        style = MaterialTheme.typography.titleMedium,
        color = MaterialTheme.colorScheme.primary,
        modifier = Modifier.semantics { heading() },
    )
}

@Composable
private fun OptionLabel(text: String) {
    Text(
        text = text,
        style = MaterialTheme.typography.labelLarge,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
    )
}

@Composable
private fun VoceChip(
    selected: Boolean,
    onClick: () -> Unit,
    label: String,
    modifier: Modifier = Modifier,
) {
    FilterChip(
        selected = selected,
        onClick = onClick,
        label = { Text(label, style = MaterialTheme.typography.labelMedium) },
        colors = FilterChipDefaults.filterChipColors(
            selectedContainerColor = MaterialTheme.colorScheme.primaryContainer,
            selectedLabelColor = MaterialTheme.colorScheme.onPrimaryContainer,
            containerColor = MaterialTheme.colorScheme.surfaceVariant,
            labelColor = MaterialTheme.colorScheme.onSurfaceVariant,
        ),
        modifier = modifier.heightIn(min = 48.dp),
    )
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
        Surface(
            modifier = Modifier
                .fillMaxWidth()
                .aspectRatio(16f / 9f),
            shape = MaterialTheme.shapes.medium,
            color = Color.Black,
            border = BorderStroke(2.dp, MaterialTheme.colorScheme.primary),
        ) {
            Box(modifier = Modifier.fillMaxSize()) {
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
                    Surface(
                        modifier = Modifier
                            .align(Alignment.TopStart)
                            .padding(8.dp),
                        color = MaterialTheme.colorScheme.primary,
                        shape = MaterialTheme.shapes.small,
                    ) {
                        Text(
                            text = "Schermo live ${state.metrics.screenFps.toInt()} fps",
                            color = MaterialTheme.colorScheme.onPrimary,
                            style = MaterialTheme.typography.labelSmall,
                            modifier = Modifier.padding(horizontal = 8.dp, vertical = 4.dp),
                        )
                    }
                }
                Button(
                    onClick = onToggleBlackout,
                    modifier = Modifier
                        .align(Alignment.BottomEnd)
                        .padding(8.dp)
                        .heightIn(min = 48.dp)
                        .semantics { contentDescription = "Oscura anteprima" },
                    colors = ButtonDefaults.buttonColors(
                        containerColor = Color.Black.copy(alpha = 0.72f),
                        contentColor = Color.White,
                    ),
                ) {
                    Text("Oscura", style = MaterialTheme.typography.labelMedium)
                }
            }
        }
    } else if (isStreaming && state.screenEnabled) {
        VocePanel(borderColor = MaterialTheme.colorScheme.primary) {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(
                    text = String.format(
                        Locale.US,
                        "Schermo in diretta · %d×%d · %d fps · %.1f Mbps",
                        state.metrics.screenWidth,
                        state.metrics.screenHeight,
                        state.metrics.screenFps.toInt(),
                        state.metrics.screenKbps / 1000.0,
                    ),
                    color = MaterialTheme.colorScheme.primary,
                    style = MaterialTheme.typography.titleSmall,
                )
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .horizontalScroll(rememberScrollState()),
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    listOf(6 to "6 Mbps", 10 to "10 Mbps", 16 to "16 Mbps").forEach { (bps, lbl) ->
                        VoceChip(
                            selected = state.screenConfig.bitrateMbps == bps,
                            onClick = { onScreenConfigChange(state.screenConfig.copy(bitrateMbps = bps)) },
                            label = lbl,
                        )
                    }
                    listOf(30, 60).forEach { fps ->
                        VoceChip(
                            selected = state.screenConfig.fps == fps,
                            onClick = { onScreenConfigChange(state.screenConfig.copy(fps = fps)) },
                            label = "${fps} fps",
                        )
                    }
                }
            }
        }
    }

    // 2. Dock sorgenti (toggle indipendenti, anche simultanei e a caldo)
    VocePanel {
        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    text = "Sorgenti",
                    style = MaterialTheme.typography.titleMedium,
                    color = MaterialTheme.colorScheme.primary,
                    modifier = Modifier
                        .weight(1f)
                        .semantics { heading() },
                )
                TextButton(
                    onClick = onOpenOptions,
                    modifier = Modifier
                        .heightIn(min = 48.dp)
                        .semantics { contentDescription = "Configura sorgenti" },
                ) {
                    Text("Configura", style = MaterialTheme.typography.labelLarge)
                }
            }
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                SourceToggleTile(
                    title = "Camera",
                    subtitle = state.cameraConfig.summaryShort,
                    enabled = state.cameraEnabled,
                    onClick = { onCameraEnabledChange(!state.cameraEnabled) },
                    modifier = Modifier.weight(1f),
                )
                SourceToggleTile(
                    title = "Schermo",
                    subtitle = state.screenConfig.summaryShort,
                    enabled = state.screenEnabled,
                    onClick = { onScreenEnabledChange(!state.screenEnabled) },
                    modifier = Modifier.weight(1f),
                )
                SourceToggleTile(
                    title = "Audio",
                    subtitle = "Opus 500 kbps",
                    enabled = state.micEnabled,
                    onClick = { onMicEnabledChange(!state.micEnabled) },
                    modifier = Modifier.weight(1f),
                )
            }
        }
    }

    // 3. Mixer audio (solo quando microfono abilitato e in diretta)
    if (isStreaming && state.micEnabled) {
        VocePanel {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        text = "Mixer audio · ${state.metrics.verifiedBackend.label}",
                        style = MaterialTheme.typography.titleSmall,
                        modifier = Modifier
                            .weight(1f)
                            .semantics { heading() },
                    )
                    TextButton(
                        onClick = onMuteToggle,
                        modifier = Modifier
                            .heightIn(min = 48.dp)
                            .semantics { contentDescription = if (isMuted) "Riattiva audio" else "Metti in muto audio" },
                    ) {
                        Text(
                            text = if (isMuted) "MUTO" else "ON",
                            style = MaterialTheme.typography.labelLarge,
                            color = if (isMuted) MaterialTheme.colorScheme.tertiary else MaterialTheme.colorScheme.primary,
                        )
                    }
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
                    modifier = Modifier
                        .fillMaxWidth()
                        .clickable(onClickLabel = "Azzera indicatore clipping", onClick = onClearClip)
                        .heightIn(min = 48.dp),
                )
                Text(
                    text = String.format(Locale.US, "Gain: %.1f dB", state.gainDb),
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
                Slider(
                    value = state.gainDb,
                    onValueChange = onGainChange,
                    valueRange = -12f..24f,
                    modifier = Modifier.semantics { contentDescription = "Gain microfono" },
                )
            }
        }
    }

    // 4. Telemetria compatta in diretta
    if (isStreaming) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            TelemetryTile(
                label = "Camera",
                value = if (state.cameraEnabled) "${state.metrics.videoFps.toInt()} fps" else "OFF",
                sub = if (state.cameraEnabled) {
                    String.format(Locale.US, "%.1fM · NACK %d", state.metrics.videoKbps / 1000.0, state.metrics.videoRetransmittedPackets)
                } else {
                    "—"
                },
                highlight = if (state.cameraEnabled) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.weight(1f),
            )
            TelemetryTile(
                label = "Schermo",
                value = if (state.screenEnabled) "${state.metrics.screenFps.toInt()} fps" else "OFF",
                sub = if (state.screenEnabled) String.format(Locale.US, "%.1fM", state.metrics.screenKbps / 1000.0) else "—",
                highlight = if (state.screenEnabled) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.weight(1f),
            )
            TelemetryTile(
                label = "Opus",
                value = if (state.micEnabled) "${state.metrics.opusEffectiveKbps.toInt()}k" else "OFF",
                sub = if (state.micEnabled) String.format(Locale.US, "IA %.1f ms", state.metrics.inferP50Ms) else "—",
                highlight = if (state.micEnabled) MaterialTheme.colorScheme.tertiary else MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.weight(1f),
            )
        }
    }

    // 5. Azione primaria: selezione PC (se disconnesso) oppure avvia/ferma diretta
    if (!isConnected) {
        val topDevice = state.discoveredPcs.firstOrNull { it.canAutoConnect }
        VocePanel {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text(
                    text = state.statusDetail,
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
                if (topDevice != null) {
                    VoceButton(
                        text = "Connetti a ${topDevice.pcName}",
                        onClick = { onConnectSavedPc(topDevice.peerId) },
                        reducedMotion = reduceMotion,
                        modifier = Modifier.fillMaxWidth(),
                    )
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        VoceButton(
                            text = "Dispositivi",
                            isPrimary = false,
                            onClick = onOpenDevices,
                            modifier = Modifier.weight(1f),
                        )
                        VoceButton(
                            text = "Abbina QR",
                            isPrimary = false,
                            onClick = onPairClick,
                            modifier = Modifier.weight(1f),
                        )
                    }
                } else {
                    VoceButton(
                        text = "Abbina nuovo PC (QR)",
                        onClick = onPairClick,
                        reducedMotion = reduceMotion,
                        modifier = Modifier.fillMaxWidth(),
                    )
                }
            }
        }
    } else if (!isStreaming) {
        VoceButton(
            text = "Avvia diretta",
            enabled = state.cameraEnabled || state.screenEnabled || state.micEnabled,
            onClick = onStartClick,
            reducedMotion = reduceMotion,
            modifier = Modifier.fillMaxWidth(),
        )
    } else {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            if (state.micEnabled) {
                VoceButton(
                    text = if (isMuted) "Riattiva audio" else "Muto",
                    isPrimary = false,
                    onClick = onMuteToggle,
                    modifier = Modifier.weight(1f),
                )
            }
            VoceButton(
                text = "Ferma diretta",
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
    OutlinedCard(
        modifier = modifier
            .heightIn(min = 88.dp)
            .clickable(onClick = onClick)
            .semantics(mergeDescendants = true) {
                role = Role.Switch
                stateDescription = if (enabled) "Attivo" else "Disattivo"
                contentDescription = "$title, $subtitle"
            },
        shape = MaterialTheme.shapes.medium,
        colors = CardDefaults.outlinedCardColors(
            containerColor = if (enabled) MaterialTheme.colorScheme.primaryContainer else MaterialTheme.colorScheme.surfaceVariant,
        ),
        border = BorderStroke(
            if (enabled) 2.dp else 1.dp,
            if (enabled) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.outlineVariant,
        ),
    ) {
        Column(
            modifier = Modifier.padding(10.dp),
            verticalArrangement = Arrangement.spacedBy(4.dp),
        ) {
            Text(
                text = title,
                style = MaterialTheme.typography.labelLarge,
                color = if (enabled) MaterialTheme.colorScheme.onPrimaryContainer else MaterialTheme.colorScheme.onSurfaceVariant,
            )
            Text(
                text = if (enabled) "ON" else "OFF",
                style = MaterialTheme.typography.labelSmall,
                color = if (enabled) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
            )
            Text(
                text = subtitle,
                style = MaterialTheme.typography.bodySmall,
                color = if (enabled) MaterialTheme.colorScheme.onPrimaryContainer else MaterialTheme.colorScheme.onSurfaceVariant,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
            )
        }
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

    VocePanel {
        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    text = "PC disponibili e storico",
                    style = MaterialTheme.typography.titleMedium,
                    color = MaterialTheme.colorScheme.primary,
                    modifier = Modifier
                        .weight(1f)
                        .semantics { heading() },
                )
                TextButton(
                    onClick = onRefreshDevices,
                    modifier = Modifier
                        .heightIn(min = 48.dp)
                        .semantics { contentDescription = "Aggiorna elenco PC" },
                ) {
                    Text("Aggiorna", style = MaterialTheme.typography.labelLarge)
                }
            }
            if (state.discoveredPcs.isEmpty()) {
                Text(
                    text = "Nessun PC salvato. Abbina il tuo PC una sola volta con il QR: dalle prossime aperture si connetterà in automatico selezionandolo qui.",
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            } else {
                state.discoveredPcs.forEach { dev ->
                    OutlinedCard(
                        modifier = Modifier.fillMaxWidth(),
                        shape = MaterialTheme.shapes.medium,
                        colors = CardDefaults.outlinedCardColors(containerColor = MaterialTheme.colorScheme.surfaceVariant),
                        border = BorderStroke(
                            1.dp,
                            if (dev.status == PcDeviceStatus.CONNECTED) MaterialTheme.colorScheme.tertiary else MaterialTheme.colorScheme.outlineVariant,
                        ),
                    ) {
                        Column(
                            modifier = Modifier
                                .fillMaxWidth()
                                .padding(12.dp),
                            verticalArrangement = Arrangement.spacedBy(4.dp),
                        ) {
                            Text(
                                text = dev.pcName,
                                style = MaterialTheme.typography.titleMedium,
                                color = MaterialTheme.colorScheme.onSurface,
                            )
                            Text(
                                text = "${dev.status.label} · ${dev.transportBadge}",
                                style = MaterialTheme.typography.bodySmall,
                                color = when (dev.status) {
                                    PcDeviceStatus.CONNECTED -> MaterialTheme.colorScheme.tertiary
                                    PcDeviceStatus.ONLINE, PcDeviceStatus.USB_READY -> MaterialTheme.colorScheme.primary
                                    PcDeviceStatus.SAVED -> MaterialTheme.colorScheme.onSurfaceVariant
                                },
                            )
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalArrangement = Arrangement.End,
                                verticalAlignment = Alignment.CenterVertically,
                            ) {
                                if (dev.canAutoConnect && dev.status != PcDeviceStatus.CONNECTED) {
                                    TextButton(
                                        onClick = { onConnectSavedPc(dev.peerId) },
                                        modifier = Modifier
                                            .heightIn(min = 48.dp)
                                            .semantics { contentDescription = "Connetti a ${dev.pcName}" },
                                    ) {
                                        Text("Connetti")
                                    }
                                }
                                TextButton(
                                    onClick = { onForgetPc(dev.peerId) },
                                    modifier = Modifier
                                        .heightIn(min = 48.dp)
                                        .semantics { contentDescription = "Rimuovi ${dev.pcName}" },
                                ) {
                                    Text("Rimuovi", color = MaterialTheme.colorScheme.error)
                                }
                            }
                        }
                    }
                }
            }
            VoceButton(
                text = "Abbina nuovo PC (QR)",
                onClick = onPairClick,
                modifier = Modifier.fillMaxWidth(),
            )
        }
    }

    // Sezione USB-C avanzata collassabile
    VocePanel {
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            TextButton(
                onClick = { showUsb = !showUsb },
                modifier = Modifier
                    .fillMaxWidth()
                    .heightIn(min = 48.dp)
                    .semantics {
                        role = Role.Button
                        stateDescription = if (showUsb) "Espanso" else "Compresso"
                    },
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        text = "Collegamento di riserva USB-C",
                        style = MaterialTheme.typography.titleSmall,
                        color = MaterialTheme.colorScheme.onSurface,
                        modifier = Modifier.weight(1f),
                    )
                    Text(if (showUsb) "▲" else "▼", color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
            if (showUsb) {
                Text(
                    text = state.usbState.messageIt,
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
                val code = state.pendingUsbPairingCode
                if (code != null) {
                    Text(
                        text = "Codice: $code",
                        style = MaterialTheme.typography.titleLarge,
                        color = MaterialTheme.colorScheme.tertiary,
                    )
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        VoceButton(text = "Conferma", onClick = onConfirmUsbPairing, modifier = Modifier.weight(1f))
                        VoceButton(text = "Rifiuta", isPrimary = false, onClick = onRejectUsbPairing, modifier = Modifier.weight(1f))
                    }
                }
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    VoceButton(text = "Tethering USB", isPrimary = false, onClick = onOpenUsbSettings, modifier = Modifier.weight(1f))
                    VoceButton(text = "Cerca USB", isPrimary = false, onClick = onSearchUsbNow, modifier = Modifier.weight(1f))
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

    // 1. Video (fotocamera, allineato alle capacità reali del telefono)
    VocePanel {
        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            SectionTitle("1 · Video (fotocamera)")

            OptionLabel("Sensore / lente")
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                state.availableLenses.forEach { lens ->
                    VoceChip(
                        selected = state.cameraConfig.lensId == lens.cameraId,
                        onClick = { onCameraConfigChange(state.cameraConfig.copy(lensId = lens.cameraId)) },
                        label = VideoCapabilityFilter.lensDisplayLabel(lens),
                    )
                }
            }

            OptionLabel("Risoluzione (filtrata per lente)")
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                resOptions.forEach { (w, h) ->
                    val lbl = when {
                        w >= 3840 -> "4K"
                        w >= 1920 -> "1080p"
                        else -> "720p"
                    }
                    VoceChip(
                        selected = state.cameraConfig.width == w && state.cameraConfig.height == h,
                        onClick = { onCameraConfigChange(state.cameraConfig.copy(width = w, height = h)) },
                        label = lbl,
                    )
                }
            }

            OptionLabel("FPS massimi supportati")
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                fpsOptions.forEach { fps ->
                    VoceChip(
                        selected = state.cameraConfig.fps == fps,
                        onClick = { onCameraConfigChange(state.cameraConfig.copy(fps = fps)) },
                        label = "$fps fps",
                    )
                }
            }

            Text(
                text = "Bitrate camera: ${state.cameraConfig.bitrateMbps} Mbps",
                style = MaterialTheme.typography.bodyMedium,
            )
            Slider(
                value = state.cameraConfig.bitrateMbps.toFloat(),
                onValueChange = { onCameraConfigChange(state.cameraConfig.copy(bitrateMbps = it.roundToInt())) },
                valueRange = 4f..45f,
                modifier = Modifier.semantics { contentDescription = "Bitrate camera" },
            )

            OptionLabel("Codec hardware")
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                listOf("HEVC_8" to "HEVC 8b HW", "HEVC_10" to "HEVC 10b", "APV" to "APV 4:2:2").forEach { (id, lbl) ->
                    VoceChip(
                        selected = state.cameraConfig.codec == id,
                        onClick = { onCameraConfigChange(state.cameraConfig.copy(codec = id)) },
                        label = lbl,
                    )
                }
            }

            OptionLabel("Stabilizzazione")
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                stabOptions.forEach { mode ->
                    VoceChip(
                        selected = state.cameraConfig.stabilization == mode,
                        onClick = { onCameraConfigChange(state.cameraConfig.copy(stabilization = mode)) },
                        label = mode,
                    )
                }
            }

            Text(
                text = String.format(Locale.US, "Zoom: %.1fx", state.cameraConfig.zoom),
                style = MaterialTheme.typography.bodyMedium,
            )
            Slider(
                value = state.cameraConfig.zoom,
                onValueChange = { onCameraConfigChange(state.cameraConfig.copy(zoom = it)) },
                valueRange = 0.6f..5.0f,
                modifier = Modifier.semantics { contentDescription = "Zoom camera" },
            )
            OptionSwitchRow("Full sensor / Open Gate", state.cameraConfig.fullSensor) {
                onCameraConfigChange(state.cameraConfig.copy(fullSensor = it))
            }
        }
    }

    // 2. Schermo (configurabile live senza fermare la sessione)
    VocePanel {
        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    text = "2 · Schermo (live)",
                    style = MaterialTheme.typography.titleMedium,
                    color = MaterialTheme.colorScheme.primary,
                    modifier = Modifier.semantics { heading() },
                )
                if (isStreaming && state.screenEnabled) {
                    Text(
                        text = "Modifica live attiva",
                        style = MaterialTheme.typography.labelMedium,
                        color = MaterialTheme.colorScheme.tertiary,
                    )
                }
            }
            OptionLabel("Risoluzione")
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                listOf("720p", "1080p", "Nativo").forEach { res ->
                    VoceChip(
                        selected = state.screenConfig.resolution == res,
                        onClick = { onScreenConfigChange(state.screenConfig.copy(resolution = res)) },
                        label = res,
                    )
                }
            }
            OptionLabel("FPS schermo")
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                listOf(30, 60).forEach { fps ->
                    VoceChip(
                        selected = state.screenConfig.fps == fps,
                        onClick = { onScreenConfigChange(state.screenConfig.copy(fps = fps)) },
                        label = "$fps fps",
                    )
                }
            }
            Text(
                text = "Bitrate schermo: ${state.screenConfig.bitrateMbps} Mbps",
                style = MaterialTheme.typography.bodyMedium,
            )
            Slider(
                value = state.screenConfig.bitrateMbps.toFloat(),
                onValueChange = { onScreenConfigChange(state.screenConfig.copy(bitrateMbps = it.roundToInt())) },
                valueRange = 4f..20f,
                modifier = Modifier.semantics { contentDescription = "Bitrate schermo" },
            )
            OptionLabel("Orientamento")
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                listOf("Auto", "Verticale", "Orizzontale").forEach { ori ->
                    VoceChip(
                        selected = state.screenConfig.orientation == ori,
                        onClick = { onScreenConfigChange(state.screenConfig.copy(orientation = ori)) },
                        label = ori,
                    )
                }
            }
            VoceButton(
                text = "Test pattern 60 fps",
                isPrimary = false,
                onClick = { onShowMotionTestOverlayChange(true) },
                modifier = Modifier.fillMaxWidth(),
            )
        }
    }

    // 3. Audio e IA
    VocePanel {
        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            SectionTitle("3 · Audio e IA")
            Text(
                text = String.format(Locale.US, "Gain microfono: %.1f dB", state.gainDb),
                style = MaterialTheme.typography.bodyMedium,
            )
            Slider(
                value = state.gainDb,
                onValueChange = onGainChange,
                valueRange = -12f..24f,
                modifier = Modifier.semantics { contentDescription = "Gain microfono" },
            )
            OptionLabel("Backend RNNoise IA")
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                BackendMode.entries.forEach { mode ->
                    VoceChip(
                        selected = state.backendMode == mode,
                        onClick = { onBackendModeChange(mode) },
                        label = mode.label,
                    )
                }
            }
            OptionLabel("Modello LiteRT")
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                listOf(
                    "models/rnnoise_fp16.tflite" to "FP16",
                    "models/rnnoise_int8.tflite" to "INT8",
                    "models/rnnoise_fp32.tflite" to "FP32",
                ).forEach { (path, lbl) ->
                    VoceChip(
                        selected = state.modelAsset == path,
                        onClick = { onModelAssetChange(path) },
                        label = lbl,
                    )
                }
            }
            OptionSwitchRow("High-Pass Filter (80 Hz)", state.highPassEnabled) {
                onDspFlagsChange(it, state.gateEnabled, state.compressorEnabled)
            }
            OptionSwitchRow("Noise Gate", state.gateEnabled) {
                onDspFlagsChange(state.highPassEnabled, it, state.compressorEnabled)
            }
            OptionSwitchRow("Compressore dinamico", state.compressorEnabled) {
                onDspFlagsChange(state.highPassEnabled, state.gateEnabled, it)
            }
            OptionSwitchRow("Ascolta originale (bypass IA)", state.compareOriginal, onCompareOriginalChange)
        }
    }

    // 4. Dispositivi e connessione
    VocePanel {
        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            SectionTitle("4 · Dispositivi e connessione")
            OptionSwitchRow("Connessione automatica all'avvio", state.autoConnectOnLaunch, onAutoConnectPrefChange)
            OptionSwitchRow("Riconnessione automatica su caduta", state.autoReconnectOnDrop, onAutoReconnectPrefChange)
            OptionLabel("Preferenza trasporto")
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                AndroidTransportPref.entries.forEach { pref ->
                    VoceChip(
                        selected = state.transportPref == pref,
                        onClick = { onTransportPrefChange(pref) },
                        label = pref.label,
                    )
                }
            }
            OptionSwitchRow("Wi-Fi bassa latenza (WifiLock)", state.useLowLatencyWifiLock, onWifiLockChange)
            OptionSwitchRow("CPU attiva a schermo spento", state.usePartialWakeLock, onWakeLockChange)
            Text(
                text = "Tutte le preferenze vengono salvate localmente e ripristinate automaticamente.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}

@Composable
private fun OptionSwitchRow(label: String, checked: Boolean, onCheckedChange: (Boolean) -> Unit) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .heightIn(min = 48.dp)
            .toggleable(
                value = checked,
                role = Role.Switch,
                onValueChange = onCheckedChange,
            )
            .padding(vertical = 4.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text = label,
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurface,
            modifier = Modifier.weight(1f),
        )
        Switch(
            checked = checked,
            onCheckedChange = null,
        )
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun DiagnosticsBottomSheet(state: VoceUiState, onDismiss: () -> Unit) {
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = MaterialTheme.colorScheme.surface,
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 20.dp, vertical = 12.dp)
                .navigationBarsPadding(),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Text(
                text = "Diagnostica tecnica",
                style = MaterialTheme.typography.titleMedium,
                color = MaterialTheme.colorScheme.primary,
                modifier = Modifier.semantics { heading() },
            )
            val m = state.metrics
            Text(
                text = "Encoder: ${m.encoderName} (${if (m.encoderHw) "HW" else "SW"}) · ${m.encoderProfile}",
                style = MaterialTheme.typography.bodyMedium,
            )
            Text(
                text = "Camera: ${m.cameraFramesProduced} prod · ${m.videoFramesSent} tx · ${m.videoFramesDropped} drop · ${m.cameraColorCurve}",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            Text(
                text = "Schermo: ${m.screenFramesSent} tx · ${m.screenFramesDropped} drop · ${m.screenWidth}×${m.screenHeight} · ${m.screenConsentState}",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            Text(
                text = "NACK ritrasmessi: ${m.videoRetransmittedPackets} · IDR rx: ${m.idrRequestsReceived}",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            Text(
                text = String.format(
                    Locale.US,
                    "Audio IA: %s · p50=%.2f ms p95=%.2f ms",
                    m.verifiedBackend.label,
                    m.inferP50Ms,
                    m.inferP95Ms,
                ),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            Text(
                text = "Opus: ${m.opusEffectiveKbps.toInt()} kbps · lookahead ${m.opusLookaheadSamples} camp.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            Text(
                text = String.format(
                    Locale.US,
                    "Batteria: %d%% · %.1f °C · %s",
                    m.batteryPercent,
                    m.batteryTempC,
                    m.thermalLabel,
                ),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            if (state.wifiInfo != null) {
                Text(
                    text = "Link: ${state.wifiInfo.bandLabel} · ${state.wifiInfo.frequencyMhz} MHz · ${state.wifiInfo.standardLabel} · ${state.wifiInfo.linkSpeedMbps} Mbps",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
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
    Card(
        modifier = modifier,
        shape = MaterialTheme.shapes.medium,
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceVariant),
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(10.dp),
            verticalArrangement = Arrangement.spacedBy(2.dp),
        ) {
            Text(
                text = label,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                style = MaterialTheme.typography.labelSmall,
            )
            Text(
                text = value,
                color = highlight,
                style = MaterialTheme.typography.titleSmall,
            )
            Text(
                text = sub,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                style = MaterialTheme.typography.bodySmall,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
            )
        }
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
            .background(Color.Black)
            .clickable(onClickLabel = "Chiudi test", onClick = onClose)
            .padding(24.dp),
    ) {
        Column(
            modifier = Modifier.align(Alignment.Center),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Text(
                text = "Frame #$frameCount",
                color = MaterialTheme.colorScheme.primary,
                style = MaterialTheme.typography.headlineLarge,
            )
            Text(
                text = String.format(Locale.US, "t=%.2f s · %.1f fps UI", sec, measuredFps),
                color = Color.White,
                style = MaterialTheme.typography.titleLarge,
            )
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(48.dp)
                    .background(MaterialTheme.colorScheme.surfaceVariant),
            ) {
                Box(
                    modifier = Modifier
                        .offset { IntOffset((phase / 900f * 700f).roundToInt(), 0) }
                        .width(64.dp)
                        .height(48.dp)
                        .background(MaterialTheme.colorScheme.primary),
                )
            }
            Text(
                text = "Tocca ovunque per chiudere il test",
                color = Color.White.copy(alpha = 0.8f),
                style = MaterialTheme.typography.bodyMedium,
            )
        }
    }
}
