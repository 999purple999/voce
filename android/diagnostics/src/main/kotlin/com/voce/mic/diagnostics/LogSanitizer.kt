// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.diagnostics

/**
 * Rimuove password, token monouso, impronte complete e campi sensibili dai log
 * e dai report di diagnostica prima della visualizzazione o esportazione.
 */
object LogSanitizer {
    private val secretPatterns = listOf(
        Regex("""(pwd|passphrase|password|tok|token|secret)=([^&\s;]+)""", RegexOption.IGNORE_CASE),
        Regex("""("(?:pwd|passphrase|password|tok|token|secret)"\s*:\s*")([^"]*)(")""", RegexOption.IGNORE_CASE),
        Regex("""\b(?:\d{1,3}\.){3}\d{1,3}:\d{2,5}\b"""),
    )

    fun sanitize(raw: String): String {
        var out = raw
        out = secretPatterns[0].replace(out) { "${it.groupValues[1]}=***" }
        out = secretPatterns[1].replace(out) { "${it.groupValues[1]}***${it.groupValues[3]}" }
        return out
    }

    fun maskToken(token: String): String =
        if (token.length <= 4) "****" else "${token.take(2)}***${token.takeLast(2)}"

    fun shortFingerprint(hex: String): String =
        if (hex.length <= 12) hex else "${hex.take(8)}…${hex.takeLast(4)}"
}
