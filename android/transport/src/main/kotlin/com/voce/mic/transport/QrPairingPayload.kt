// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.transport

import android.net.Uri
import com.voce.mic.diagnostics.LogSanitizer

data class QrPairingPayload(
    val ssid: String,
    val security: WifiSecurity,
    val passphrase: String,
    val ip: String,
    val port: Int,
    val certFingerprintSha256Hex: String,
    val sessionId: String,
    val token: String,
    val expiresAtEpochSec: Long,
    val pcName: String,
) {
    enum class WifiSecurity { WPA3T, WPA3, WPA2, LAN }

    fun isExpired(nowEpochSec: Long = System.currentTimeMillis() / 1000L): Boolean =
        nowEpochSec > expiresAtEpochSec

    /** Non espone mai password né token monouso nei log. */
    override fun toString(): String =
        "QrPairingPayload(ssid=$ssid, sec=$security, pwd=***, ip=$ip, port=$port, " +
            "fp=${LogSanitizer.shortFingerprint(certFingerprintSha256Hex)}, sid=$sessionId, " +
            "tok=${LogSanitizer.maskToken(token)}, exp=$expiresAtEpochSec, pc=$pcName)"

    sealed class ParseResult {
        data class Ok(val payload: QrPairingPayload) : ParseResult()
        data class Error(val code: String, val message: String) : ParseResult()
    }

    companion object {
        const val ERR_QR_INVALID = "ERR_QR_INVALID"
        const val ERR_QR_EXPIRED = "ERR_QR_EXPIRED"

        fun parse(raw: String, nowEpochSec: Long = System.currentTimeMillis() / 1000L): ParseResult {
            val trimmed = raw.trim()
            val uri = try {
                Uri.parse(trimmed)
            } catch (_: Throwable) {
                return ParseResult.Error(ERR_QR_INVALID, "Formato QR non valido.")
            }
            if (uri.scheme != "voce" || uri.host != "v2") {
                return ParseResult.Error(ERR_QR_INVALID, "QR non compatibile (atteso voce://v2).")
            }

            val ssid = uri.getQueryParameter("ssid").orEmpty()
            val secStr = uri.getQueryParameter("sec").orEmpty().uppercase()
            val pwd = uri.getQueryParameter("pwd").orEmpty()
            val ip = uri.getQueryParameter("ip").orEmpty()
            val portStr = uri.getQueryParameter("port").orEmpty()
            val fp = uri.getQueryParameter("fp").orEmpty().lowercase()
            val sid = uri.getQueryParameter("sid").orEmpty()
            val tok = uri.getQueryParameter("tok").orEmpty()
            val expStr = uri.getQueryParameter("exp").orEmpty()
            val pc = uri.getQueryParameter("pc")?.take(64)?.ifBlank { "PC Windows" } ?: "PC Windows"

            val sec = when (secStr) {
                "WPA3T" -> WifiSecurity.WPA3T
                "WPA3" -> WifiSecurity.WPA3
                "WPA2" -> WifiSecurity.WPA2
                "LAN" -> WifiSecurity.LAN
                else -> return ParseResult.Error(ERR_QR_INVALID, "Sicurezza Wi-Fi non supportata ($secStr).")
            }
            if (sec != WifiSecurity.LAN) {
                if (ssid.toByteArray(Charsets.UTF_8).size !in 1..32) {
                    return ParseResult.Error(ERR_QR_INVALID, "SSID non valido.")
                }
                if (pwd.length !in 8..63) {
                    return ParseResult.Error(ERR_QR_INVALID, "Passphrase hotspot non valida.")
                }
            }
            if (!isPrivateIpv4(ip)) {
                return ParseResult.Error(ERR_QR_INVALID, "L'indirizzo IP del PC non è privato ($ip).")
            }
            val port = portStr.toIntOrNull()
            if (port == null || port !in 1024..65535) {
                return ParseResult.Error(ERR_QR_INVALID, "Porta UDP non valida.")
            }
            if (!fp.matches(Regex("^[0-9a-f]{64}$"))) {
                return ParseResult.Error(ERR_QR_INVALID, "Impronta DTLS SHA-256 non valida.")
            }
            if (!sid.matches(Regex("^[A-Za-z0-9_-]{16,64}$"))) {
                return ParseResult.Error(ERR_QR_INVALID, "Identificatore sessione non valido.")
            }
            if (tok.length !in 32..128) {
                return ParseResult.Error(ERR_QR_INVALID, "Token monouso non valido.")
            }
            val exp = expStr.toLongOrNull()
                ?: return ParseResult.Error(ERR_QR_INVALID, "Scadenza QR mancante o non valida.")
            if (nowEpochSec > exp) {
                return ParseResult.Error(ERR_QR_EXPIRED, "QR scaduto. Rigeneralo sul PC.")
            }

            return ParseResult.Ok(
                QrPairingPayload(
                    ssid = ssid,
                    security = sec,
                    passphrase = pwd,
                    ip = ip,
                    port = port,
                    certFingerprintSha256Hex = fp,
                    sessionId = sid,
                    token = tok,
                    expiresAtEpochSec = exp,
                    pcName = pc,
                )
            )
        }

        fun isPrivateIpv4(ip: String): Boolean {
            val parts = ip.split('.')
            if (parts.size != 4) return false
            val octets = parts.map { it.toIntOrNull() ?: return false }
            if (octets.any { it !in 0..255 }) return false
            return octets[0] == 10 ||
                (octets[0] == 172 && octets[1] in 16..31) ||
                (octets[0] == 192 && octets[1] == 168) ||
                (octets[0] == 169 && octets[1] == 254) ||
                octets[0] == 127
        }
    }
}
