// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.camera

import kotlin.math.roundToLong

enum class FocusMode { CONTINUOUS_VIDEO, SINGLE, LOCKED, MANUAL }
enum class WhiteBalanceMode { AUTO, LOCKED, DAYLIGHT, CLOUDY, TUNGSTEN, FLUORESCENT }

data class CameraControlState(
    val epoch: Long = 1L,
    val revision: Long = 0L,
    val activeLensId: String = "0",
    val presetId: String = "studio_60",
    val zoomRatio: Float = 1.0f,
    val mirrorLocalPreview: Boolean = false,
    val mirrorOutput: Boolean = false,
    val rotationDeg: Int = 0,
    val autoExposure: Boolean = true,
    val aeLocked: Boolean = false,
    val exposureCompEv: Int = 0,
    val manualIso: Int = 100,
    val manualExposureNs: Long = 16_666_667L,
    val antiFlickerHz: Int = 50,
    val focusMode: FocusMode = FocusMode.CONTINUOUS_VIDEO,
    val manualFocusDiopters: Float = 0f,
    val awbMode: WhiteBalanceMode = WhiteBalanceMode.AUTO,
    val awbLocked: Boolean = false,
    val oisEnabled: Boolean = false,
    val eisEnabled: Boolean = false,
    val torchEnabled: Boolean = false,
    val torchStrength: Int = 1,
    val blackModeActive: Boolean = false,
    val videoPaused: Boolean = false,
    val lastAppliedCommandId: String? = null
)

sealed interface CameraCommand {
    val commandId: String
    val epoch: Long
    val expiresAtMs: Long

    data class SetLens(override val commandId: String, override val epoch: Long, override val expiresAtMs: Long, val lensId: String) : CameraCommand
    data class SetPreset(override val commandId: String, override val epoch: Long, override val expiresAtMs: Long, val presetId: String) : CameraCommand
    data class SetTorch(override val commandId: String, override val epoch: Long, override val expiresAtMs: Long, val enabled: Boolean, val strength: Int = 1) : CameraCommand
    data class SetZoom(override val commandId: String, override val epoch: Long, override val expiresAtMs: Long, val ratio: Float) : CameraCommand
    data class SetAutoExposure(override val commandId: String, override val epoch: Long, override val expiresAtMs: Long, val enabled: Boolean) : CameraCommand
    data class SetManualExposure(override val commandId: String, override val epoch: Long, override val expiresAtMs: Long, val iso: Int, val exposureNs: Long, val targetFps: Double) : CameraCommand
    data class SetExposureComp(override val commandId: String, override val epoch: Long, override val expiresAtMs: Long, val evSteps: Int) : CameraCommand
    data class SetFocusMode(override val commandId: String, override val epoch: Long, override val expiresAtMs: Long, val mode: FocusMode, val manualDiopters: Float = 0f) : CameraCommand
    data class SetWhiteBalance(override val commandId: String, override val epoch: Long, override val expiresAtMs: Long, val mode: WhiteBalanceMode, val locked: Boolean = false) : CameraCommand
    data class SetStabilization(override val commandId: String, override val epoch: Long, override val expiresAtMs: Long, val ois: Boolean, val eis: Boolean) : CameraCommand
    data class SetBlackMode(override val commandId: String, override val epoch: Long, override val expiresAtMs: Long, val active: Boolean) : CameraCommand
    data class SetVideoPaused(override val commandId: String, override val epoch: Long, override val expiresAtMs: Long, val paused: Boolean) : CameraCommand
    data class SafetyShutdownTorch(override val commandId: String, override val epoch: Long, override val expiresAtMs: Long, val reasonIt: String) : CameraCommand
}

data class CameraReduceResult(
    val newState: CameraControlState,
    val accepted: Boolean,
    val reasonIt: String? = null
)

/**
 * Unico reducer Kotlin per controlli locali Android e comandi remoti PC (Sezione H).
 * Usa valori assoluti, epoca, idempotenza per commandId, scadenza e vincoli di durata frame reale.
 */
object CameraControlReducer {

    fun reduce(
        state: CameraControlState,
        cmd: CameraCommand,
        nowMs: Long,
        hasFlashOnActiveLens: Boolean = true,
        supportsManualSensor: Boolean = true,
        minIso: Int = 50,
        maxIso: Int = 3200
    ): CameraReduceResult {
        if (cmd.epoch != state.epoch) {
            return CameraReduceResult(state, accepted = false, reasonIt = "Epoca comando obsoleta (${cmd.epoch} != ${state.epoch}).")
        }
        if (cmd.expiresAtMs in 1 until nowMs) {
            return CameraReduceResult(state, accepted = false, reasonIt = "Comando scaduto.")
        }
        if (cmd.commandId == state.lastAppliedCommandId) {
            return CameraReduceResult(state, accepted = true, reasonIt = "Già applicato (idempotente).")
        }

        val next = when (cmd) {
            is CameraCommand.SetLens -> state.copy(
                activeLensId = cmd.lensId,
                // Regola Sezione H: cambio lente spegne sempre la torcia
                torchEnabled = false,
                revision = state.revision + 1,
                lastAppliedCommandId = cmd.commandId
            )

            is CameraCommand.SetPreset -> state.copy(
                presetId = cmd.presetId,
                revision = state.revision + 1,
                lastAppliedCommandId = cmd.commandId
            )

            is CameraCommand.SetTorch -> {
                if (cmd.enabled && !hasFlashOnActiveLens) {
                    return CameraReduceResult(state, accepted = false, reasonIt = "Torcia non disponibile su questa ottica.")
                }
                state.copy(
                    torchEnabled = cmd.enabled,
                    torchStrength = cmd.strength.coerceIn(1, 5),
                    revision = state.revision + 1,
                    lastAppliedCommandId = cmd.commandId
                )
            }

            is CameraCommand.SetZoom -> state.copy(
                zoomRatio = cmd.ratio.coerceIn(0.5f, 10.0f),
                revision = state.revision + 1,
                lastAppliedCommandId = cmd.commandId
            )

            is CameraCommand.SetAutoExposure -> state.copy(
                autoExposure = cmd.enabled,
                revision = state.revision + 1,
                lastAppliedCommandId = cmd.commandId
            )

            is CameraCommand.SetManualExposure -> {
                if (!supportsManualSensor) {
                    return CameraReduceResult(state, accepted = false, reasonIt = "Esposizione manuale non supportata.")
                }
                // Vincola il tempo di esposizione alla durata reale del frame
                val maxFrameNs = (1_000_000_000.0 / cmd.targetFps.coerceAtLeast(1.0)).roundToLong()
                state.copy(
                    autoExposure = false,
                    manualIso = cmd.iso.coerceIn(minIso, maxIso),
                    manualExposureNs = cmd.exposureNs.coerceIn(100_000L, maxFrameNs),
                    revision = state.revision + 1,
                    lastAppliedCommandId = cmd.commandId
                )
            }

            is CameraCommand.SetExposureComp -> state.copy(
                exposureCompEv = cmd.evSteps.coerceIn(-12, 12),
                revision = state.revision + 1,
                lastAppliedCommandId = cmd.commandId
            )

            is CameraCommand.SetFocusMode -> state.copy(
                focusMode = cmd.mode,
                manualFocusDiopters = cmd.manualDiopters.coerceIn(0f, 15f),
                revision = state.revision + 1,
                lastAppliedCommandId = cmd.commandId
            )

            is CameraCommand.SetWhiteBalance -> state.copy(
                awbMode = cmd.mode,
                awbLocked = cmd.locked,
                revision = state.revision + 1,
                lastAppliedCommandId = cmd.commandId
            )

            is CameraCommand.SetStabilization -> state.copy(
                oisEnabled = cmd.ois,
                eisEnabled = cmd.eis,
                revision = state.revision + 1,
                lastAppliedCommandId = cmd.commandId
            )

            is CameraCommand.SetBlackMode -> state.copy(
                blackModeActive = cmd.active,
                revision = state.revision + 1,
                lastAppliedCommandId = cmd.commandId
            )

            is CameraCommand.SetVideoPaused -> state.copy(
                videoPaused = cmd.paused,
                torchEnabled = if (cmd.paused) false else state.torchEnabled,
                revision = state.revision + 1,
                lastAppliedCommandId = cmd.commandId
            )

            is CameraCommand.SafetyShutdownTorch -> state.copy(
                torchEnabled = false,
                revision = state.revision + 1,
                lastAppliedCommandId = cmd.commandId
            )
        }
        return CameraReduceResult(next, accepted = true)
    }
}

/**
 * Trasforma le coordinate normalizzate di tap-to-focus [0..1] tenendo conto di specchio, rotazione e crop.
 */
object TapToFocusMapper {
    fun mapNormalizedToSensor(
        normX: Float,
        normY: Float,
        rotationDeg: Int,
        mirror: Boolean,
        sensorWidth: Int,
        sensorHeight: Int
    ): Pair<Int, Int> {
        var x = normX.coerceIn(0f, 1f)
        var y = normY.coerceIn(0f, 1f)
        if (mirror) x = 1f - x
        val (rx, ry) = when (((rotationDeg % 360) + 360) % 360) {
            90 -> y to (1f - x)
            180 -> (1f - x) to (1f - y)
            270 -> (1f - y) to x
            else -> x to y
        }
        return Pair(
            (rx * sensorWidth).toInt().coerceIn(0, (sensorWidth - 1).coerceAtLeast(0)),
            (ry * sensorHeight).toInt().coerceIn(0, (sensorHeight - 1).coerceAtLeast(0))
        )
    }
}
