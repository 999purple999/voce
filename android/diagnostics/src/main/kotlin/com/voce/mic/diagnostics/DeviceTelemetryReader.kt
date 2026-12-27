// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.diagnostics

import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.BatteryManager
import android.os.PowerManager

data class DeviceTelemetry(
    val batteryPercent: Int,
    val batteryTempC: Float,
    val isCharging: Boolean,
    val thermalStatus: Int,
    val thermalLabel: String,
    val isScreenInteractive: Boolean,
)

/**
 * Telemetria batteria e stato termico tramite sole API pubbliche Android.
 */
object DeviceTelemetryReader {
    fun read(context: Context): DeviceTelemetry {
        val intent = context.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        val level = intent?.getIntExtra(BatteryManager.EXTRA_LEVEL, -1) ?: -1
        val scale = intent?.getIntExtra(BatteryManager.EXTRA_SCALE, 100) ?: 100
        val pct = if (level >= 0 && scale > 0) (level * 100 / scale) else -1
        val tempTenths = intent?.getIntExtra(BatteryManager.EXTRA_TEMPERATURE, 0) ?: 0
        val status = intent?.getIntExtra(BatteryManager.EXTRA_STATUS, -1) ?: -1
        val charging = status == BatteryManager.BATTERY_STATUS_CHARGING ||
            status == BatteryManager.BATTERY_STATUS_FULL

        val pm = context.getSystemService(PowerManager::class.java)
        val thermal = pm?.currentThermalStatus ?: PowerManager.THERMAL_STATUS_NONE
        val thermalLabel = when (thermal) {
            PowerManager.THERMAL_STATUS_NONE -> "Normale"
            PowerManager.THERMAL_STATUS_LIGHT -> "Tiepido"
            PowerManager.THERMAL_STATUS_MODERATE -> "Moderato"
            PowerManager.THERMAL_STATUS_SEVERE -> "Elevato"
            PowerManager.THERMAL_STATUS_CRITICAL -> "Critico"
            PowerManager.THERMAL_STATUS_EMERGENCY -> "Emergenza"
            PowerManager.THERMAL_STATUS_SHUTDOWN -> "Arresto"
            else -> "Sconosciuto"
        }
        return DeviceTelemetry(
            batteryPercent = pct,
            batteryTempC = tempTenths / 10f,
            isCharging = charging,
            thermalStatus = thermal,
            thermalLabel = thermalLabel,
            isScreenInteractive = pm?.isInteractive ?: true,
        )
    }
}
