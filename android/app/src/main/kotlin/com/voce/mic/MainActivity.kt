// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic

import android.Manifest
import android.app.Activity
import android.content.Context
import android.content.pm.PackageManager
import android.media.projection.MediaProjectionManager
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.core.content.ContextCompat
import androidx.lifecycle.lifecycleScope
import com.voce.mic.ui.QrScannerScreen
import com.voce.mic.ui.VoceMainScreen
import com.voce.mic.ui.VoceStudioMode
import com.voce.mic.ui.VoceVideoSource
import com.voce.mic.ui.VoceViewModel
import com.voce.mic.ui.theme.VoceTheme
import kotlinx.coroutines.launch

class MainActivity : ComponentActivity() {
    private val viewModel: VoceViewModel by viewModels()
    private val cameraGrantedState = mutableStateOf(false)
    private var pendingQrRaw: String? = null

    private val micPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) { granted ->
        if (granted) {
            requestPostNotificationsIfNeededAndStart()
        } else {
            val permanent = !shouldShowRequestPermissionRationale(Manifest.permission.RECORD_AUDIO)
            viewModel.onPermissionDenied("microfono (RECORD_AUDIO)", permanent)
        }
    }

    private val cameraPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) { granted ->
        cameraGrantedState.value = granted
        if (!granted) {
            val permanent = !shouldShowRequestPermissionRationale(Manifest.permission.CAMERA)
            viewModel.onPermissionDenied("fotocamera (CAMERA)", permanent)
        }
    }

    private val networkPermissionsLauncher = registerForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions(),
    ) { results ->
        val raw = pendingQrRaw
        pendingQrRaw = null
        if (raw == null) return@registerForActivityResult
        val isLan = raw.contains("sec=LAN", ignoreCase = true)
        val requiredDenied = results.filter { (perm, granted) ->
            !granted && (perm == Manifest.permission.ACCESS_LOCAL_NETWORK ||
                (!isLan && perm == Manifest.permission.NEARBY_WIFI_DEVICES))
        }.keys
        if (requiredDenied.isNotEmpty()) {
            val labels = requiredDenied.joinToString(", ") { it.substringAfterLast('.') }
            val permanent = requiredDenied.any { !shouldShowRequestPermissionRationale(it) }
            viewModel.onPermissionDenied(labels, permanent)
            return@registerForActivityResult
        }
        viewModel.handleQrRaw(raw)
    }

    private val notificationsPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) {
        continueStartAfterNotifications()
    }

    private val screenCaptureLauncher = registerForActivityResult(
        ActivityResultContracts.StartActivityForResult(),
    ) { result ->
        val data = result.data
        if (result.resultCode == Activity.RESULT_OK && data != null) {
            viewModel.startScreenStreamingFromVisibleActivity(result.resultCode, data)
        } else {
            viewModel.onScreenConsentDenied()
        }
    }

    private val streamPermissionsLauncher = registerForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions(),
    ) { results ->
        val denied = results.filterValues { !it }.keys
        if (denied.isEmpty()) {
            requestPostNotificationsIfNeededAndStart()
        } else {
            val labels = denied.joinToString(", ") { it.substringAfterLast('.') }
            viewModel.onPermissionDenied(labels, permanent = false)
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        cameraGrantedState.value = hasPermission(Manifest.permission.CAMERA)
        lifecycleScope.launch {
            viewModel.screenConsentEvents.collect {
                requestMicAndStart()
            }
        }
        setContent {
            VoceTheme {
                val state by viewModel.uiState.collectAsState()
                if (state.showScanner) {
                    QrScannerScreen(
                        cameraGranted = cameraGrantedState.value,
                        onRequestCamera = { cameraPermissionLauncher.launch(Manifest.permission.CAMERA) },
                        onQrDecoded = { raw -> onQrScanned(raw) },
                        onCancel = { viewModel.closeScanner() },
                    )
                } else {
                    VoceMainScreen(
                        state = state,
                        onPairClick = { openScannerDirectly() },
                        onStartClick = { requestMicAndStart() },
                        onStopClick = { viewModel.stopStreaming(null) },
                        onMuteToggle = { viewModel.toggleMute() },
                        onOpenDetails = { viewModel.setDetailsOpen(true) },
                        onCloseDetails = { viewModel.setDetailsOpen(false) },
                        onClearClip = { viewModel.clearClipHold() },
                        onBackendModeChange = { viewModel.setBackendMode(it) },
                        onModelAssetChange = { viewModel.setModelAsset(it) },
                        onGainChange = { viewModel.setGainDb(it) },
                        onCompareOriginalChange = { viewModel.setCompareOriginal(it) },
                        onWifiLockChange = { viewModel.setWifiLockEnabled(it) },
                        onWakeLockChange = { viewModel.setWakeLockEnabled(it) },
                        onStudioModeChange = { viewModel.setStudioMode(it) },
                        onVideoSourceChange = { viewModel.setVideoSource(it) },
                        onScreenPresetChange = { viewModel.setScreenPreset(it) },
                        onShowMotionTestOverlayChange = { viewModel.setShowMotionTestOverlay(it) },
                        onVideoPresetChange = { viewModel.setVideoPreset(it) },
                        onTransportPrefChange = { viewModel.setTransportPref(it) },
                        onTabChange = { viewModel.setActiveTab(it) },
                        onSearchUsbNow = { viewModel.searchUsbNow() },
                        onConfirmUsbPairing = { viewModel.confirmUsbPairing() },
                        onRejectUsbPairing = { viewModel.rejectUsbPairing() },
                        onToggleBlackout = { viewModel.toggleBlackout() },
                        onAttachPreviewSurface = { viewModel.attachPreviewSurface(it) },
                        onForgetPc = { viewModel.forgetPc(it) },
                        onConnectSavedPc = { viewModel.connectToSavedPc(it) },
                        onAutoConnectClick = { viewModel.autoConnectPairedHotspot(userInitiated = true) },
                        onMicEnabledChange = { viewModel.setMicSourceEnabled(it) },
                        onCameraEnabledChange = { viewModel.setCameraSourceEnabled(it) },
                        onScreenEnabledChange = { viewModel.setScreenSourceEnabled(it) },
                        onCameraConfigChange = { viewModel.updateCameraConfig(it) },
                        onScreenConfigChange = { viewModel.updateScreenConfig(it) },
                        onDspFlagsChange = { h, g, c -> viewModel.setDspFlags(h, g, c) },
                        onAutoConnectPrefChange = { viewModel.setAutoConnectOnLaunch(it) },
                        onAutoReconnectPrefChange = { viewModel.setAutoReconnectOnDrop(it) },
                        onRefreshDevices = { viewModel.refreshDiscoveredPcDevices() },
                    )
                }
            }
        }
    }

    override fun onResume() {
        super.onResume()
        cameraGrantedState.value = hasPermission(Manifest.permission.CAMERA)
        val st = viewModel.uiState.value
        val activeStreaming = st.phase == com.voce.mic.ui.VoceUiPhase.LIVE || st.phase == com.voce.mic.ui.VoceUiPhase.MUTED
        if (!activeStreaming) {
            if (st.phase == com.voce.mic.ui.VoceUiPhase.DISCONNECTED) {
                viewModel.autoConnectPairedHotspot(userInitiated = false)
            }
            return
        }

        val needsMic = st.studioMode == VoceStudioMode.AUDIO || st.studioMode == VoceStudioMode.AV
        val needsCam = (st.studioMode == VoceStudioMode.VIDEO || st.studioMode == VoceStudioMode.AV) &&
            st.videoSource == VoceVideoSource.CAMERA
        if (needsMic && !hasPermission(Manifest.permission.RECORD_AUDIO)) {
            viewModel.onMicPermissionRevoked()
        } else if (needsCam && !hasPermission(Manifest.permission.CAMERA)) {
            viewModel.stopStreaming("Permesso fotocamera revocato: sessione video interrotta e risorse rilasciate.")
        }
    }

    private fun openScannerDirectly() {
        cameraGrantedState.value = hasPermission(Manifest.permission.CAMERA)
        viewModel.openScanner()
        if (!cameraGrantedState.value) {
            cameraPermissionLauncher.launch(Manifest.permission.CAMERA)
        }
    }

    private fun onQrScanned(raw: String) {
        val isLan = raw.contains("sec=LAN", ignoreCase = true)
        val needed = buildList {
            if (!isLan) {
                add(Manifest.permission.NEARBY_WIFI_DEVICES)
            }
            add(Manifest.permission.ACCESS_LOCAL_NETWORK)
        }.filter { !hasPermission(it) }

        if (needed.isEmpty()) {
            viewModel.handleQrRaw(raw)
        } else {
            pendingQrRaw = raw
            networkPermissionsLauncher.launch(needed.toTypedArray())
        }
    }

    private fun requestMicAndStart() {
        val st = viewModel.uiState.value
        val needed = buildList {
            if (st.micEnabled) add(Manifest.permission.RECORD_AUDIO)
            if (st.cameraEnabled) add(Manifest.permission.CAMERA)
        }.filter { !hasPermission(it) }

        if (needed.isEmpty()) {
            requestPostNotificationsIfNeededAndStart()
        } else if (needed.size == 1 && needed[0] == Manifest.permission.RECORD_AUDIO) {
            micPermissionLauncher.launch(Manifest.permission.RECORD_AUDIO)
        } else {
            streamPermissionsLauncher.launch(needed.toTypedArray())
        }
    }

    private fun requestPostNotificationsIfNeededAndStart() {
        if (!hasPermission(Manifest.permission.POST_NOTIFICATIONS)) {
            notificationsPermissionLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
        } else {
            continueStartAfterNotifications()
        }
    }

    private fun continueStartAfterNotifications() {
        val st = viewModel.uiState.value
        if (st.screenEnabled) {
            val mpm = getSystemService(Context.MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
            screenCaptureLauncher.launch(mpm.createScreenCaptureIntent())
        } else {
            viewModel.startStreamingFromVisibleActivity()
        }
    }

    private fun hasPermission(permission: String): Boolean =
        ContextCompat.checkSelfPermission(this, permission) == PackageManager.PERMISSION_GRANTED
}
