// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.transport

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import org.json.JSONArray
import org.json.JSONObject
import java.nio.ByteBuffer
import java.security.KeyStore
import java.security.MessageDigest
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

data class TrustedPcRecord(
    val peerId: String,
    val pcName: String,
    val certFingerprintHex: String,
    val lastSeenMs: Long,
    val transports: List<String>,
    val preferred: Boolean = false,
    val hotspotSsid: String = "",
    val hotspotSecurity: String = "WPA3T",
    val hotspotPassphrase: String = "",
    val lastIp: String = "",
    val lastPort: Int = 48720,
    val reconnectSecretHex: String = "",
)

/**
 * Archivio sicuro dei PC abbinati su Android cifrato con Android Keystore (AES-256-GCM).
 * Implementa la formula canonica voce-pair-v1 a 6 cifre identica bit-per-bit a Windows C#.
 */
class TrustedPeerStore(context: Context) {
    private val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    companion object {
        private const val PREFS_NAME = "voce_trusted_peers"
        private const val KEY_ALIAS = "voce_peer_store_aes"
        private const val DATA_KEY = "peers_enc_v1"
        private const val LOCAL_ID_KEY = "local_identity_hex_v1"

        fun computeVerificationCode6(pcFpHex: String, phoneFpHex: String, nonceHex: String): String {
            val input = "voce-pair-v1|${pcFpHex.trim().lowercase()}|${phoneFpHex.trim().lowercase()}|${nonceHex.trim().lowercase()}"
            val digest = MessageDigest.getInstance("SHA-256").digest(input.toByteArray(Charsets.UTF_8))
            val uint32 = ByteBuffer.wrap(digest, 0, 4).int.toLong() and 0xFFFFFFFFL
            return "%06d".format(java.util.Locale.US, uint32 % 1_000_000L)
        }
    }

    fun getOrCreateLocalIdentityHex(): String {
        val existing = prefs.getString(LOCAL_ID_KEY, null)
        if (!existing.isNullOrBlank() && existing.length == 64) return existing
        val bytes = ByteArray(32)
        java.security.SecureRandom().nextBytes(bytes)
        val hex = bytes.joinToString("") { "%02x".format(it) }
        prefs.edit().putString(LOCAL_ID_KEY, hex).apply()
        return hex
    }

    fun findByFingerprint(fpHex: String): TrustedPcRecord? {
        val norm = fpHex.trim().lowercase()
        return getAll().firstOrNull { it.certFingerprintHex.equals(norm, ignoreCase = true) }
    }

    fun getAll(): List<TrustedPcRecord> {
        val raw = prefs.getString(DATA_KEY, null) ?: return emptyList()
        return runCatching {
            val jsonStr = decrypt(raw)
            val arr = JSONArray(jsonStr)
            buildList {
                for (i in 0 until arr.length()) {
                    val o = arr.getJSONObject(i)
                    val trArr = o.optJSONArray("transports")
                    val trList = buildList {
                        if (trArr != null) {
                            for (j in 0 until trArr.length()) add(trArr.getString(j))
                        }
                    }
                    add(
                        TrustedPcRecord(
                            peerId = o.getString("peerId"),
                            pcName = o.optString("pcName", "PC"),
                            certFingerprintHex = o.getString("fp").lowercase(),
                            lastSeenMs = o.optLong("lastSeenMs", 0L),
                            transports = trList,
                            preferred = o.optBoolean("preferred", false),
                            hotspotSsid = o.optString("hotspotSsid", ""),
                            hotspotSecurity = o.optString("hotspotSecurity", "WPA3T"),
                            hotspotPassphrase = o.optString("hotspotPassphrase", ""),
                            lastIp = o.optString("lastIp", ""),
                            lastPort = o.optInt("lastPort", 48720),
                            reconnectSecretHex = o.optString("reconnectSecretHex", ""),
                        ),
                    )
                }
            }.sortedWith(compareByDescending<TrustedPcRecord> { it.preferred }.thenByDescending { it.lastSeenMs })
        }.getOrDefault(emptyList())
    }

    fun upsert(record: TrustedPcRecord) {
        val list = getAll().filterNot { it.peerId.equals(record.peerId, ignoreCase = true) }.toMutableList()
        list.add(record.copy(certFingerprintHex = record.certFingerprintHex.trim().lowercase()))
        save(list)
    }

    fun remove(peerId: String) {
        val next = getAll().filterNot { it.peerId.equals(peerId, ignoreCase = true) }
        save(next)
    }

    private fun save(records: List<TrustedPcRecord>) {
        val arr = JSONArray()
        for (r in records) {
            val o = JSONObject()
                .put("peerId", r.peerId)
                .put("pcName", r.pcName)
                .put("fp", r.certFingerprintHex.lowercase())
                .put("lastSeenMs", r.lastSeenMs)
                .put("transports", JSONArray(r.transports))
                .put("preferred", r.preferred)
                .put("hotspotSsid", r.hotspotSsid)
                .put("hotspotSecurity", r.hotspotSecurity)
                .put("hotspotPassphrase", r.hotspotPassphrase)
                .put("lastIp", r.lastIp)
                .put("lastPort", r.lastPort)
                .put("reconnectSecretHex", r.reconnectSecretHex)
            arr.put(o)
        }
        val enc = encrypt(arr.toString())
        prefs.edit().putString(DATA_KEY, enc).apply()
    }

    private fun getOrCreateKey(): SecretKey {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (ks.getKey(KEY_ALIAS, null) as? SecretKey)?.let { return it }
        val gen = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        gen.init(
            KeyGenParameterSpec.Builder(
                KEY_ALIAS,
                KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT,
            )
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build(),
        )
        return gen.generateKey()
    }

    private fun encrypt(plain: String): String {
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, getOrCreateKey())
        val iv = cipher.iv
        val ct = cipher.doFinal(plain.toByteArray(Charsets.UTF_8))
        return Base64.encodeToString(iv + ct, Base64.NO_WRAP)
    }

    private fun decrypt(encoded: String): String {
        val bytes = Base64.decode(encoded, Base64.NO_WRAP)
        val iv = bytes.copyOfRange(0, 12)
        val ct = bytes.copyOfRange(12, bytes.size)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, getOrCreateKey(), GCMParameterSpec(128, iv))
        return String(cipher.doFinal(ct), Charsets.UTF_8)
    }
}
