// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.color

import java.io.BufferedReader
import java.io.InputStream
import java.io.InputStreamReader
import kotlin.math.floor
import kotlin.math.max
import kotlin.math.min

data class ColorGradeConfig(
    val lutId: String = "neutra",
    val intensity: Float = 1f,
    val exposureEv: Float = 0f,
    val saturation: Float = 1f,
    val bypass: Boolean = true,
)

/**
 * Parser e modello dati LUT 3D Iridas `.cube` (compatibile con OpenColorIO FileFormatIridasCube.cpp).
 * Supporta dimensioni 17³, 33³ e 65³ con DOMAIN_MIN / DOMAIN_MAX e ordinamento R-fast, G-mid, B-slow.
 */
class CubeLut3D(
    val title: String,
    val size: Int,
    val domainMin: FloatArray,
    val domainMax: FloatArray,
    val rgbData: FloatArray,
) {
    init {
        require(size in setOf(17, 33, 65)) { "Dimensione LUT 3D non supportata: $size (ammessi 17, 33, 65)." }
        require(rgbData.size == size * size * size * 3) { "Numero di campioni RGB non coerente con size=$size." }
    }

    fun evaluateCpu(rIn: Float, gIn: Float, bIn: Float): FloatArray {
        val rn = ((rIn - domainMin[0]) / max(domainMax[0] - domainMin[0], 1e-6f)).coerceIn(0f, 1f)
        val gn = ((gIn - domainMin[1]) / max(domainMax[1] - domainMin[1], 1e-6f)).coerceIn(0f, 1f)
        val bn = ((bIn - domainMin[2]) / max(domainMax[2] - domainMin[2], 1e-6f)).coerceIn(0f, 1f)
        val maxIdx = size - 1
        val rx = rn * maxIdx
        val gy = gn * maxIdx
        val bz = bn * maxIdx
        val r0 = floor(rx).toInt().coerceIn(0, maxIdx)
        val g0 = floor(gy).toInt().coerceIn(0, maxIdx)
        val b0 = floor(bz).toInt().coerceIn(0, maxIdx)
        val r1 = min(r0 + 1, maxIdx)
        val g1 = min(g0 + 1, maxIdx)
        val b1 = min(b0 + 1, maxIdx)
        val fr = rx - r0
        val fg = gy - g0
        val fb = bz - b0

        val out = FloatArray(3)
        for (c in 0..2) {
            val c000 = sample(r0, g0, b0, c)
            val c100 = sample(r1, g0, b0, c)
            val c010 = sample(r0, g1, b0, c)
            val c110 = sample(r1, g1, b0, c)
            val c001 = sample(r0, g0, b1, c)
            val c101 = sample(r1, g0, b1, c)
            val c011 = sample(r0, g1, b1, c)
            val c111 = sample(r1, g1, b1, c)

            val c00 = c000 + (c100 - c000) * fr
            val c10 = c010 + (c110 - c010) * fr
            val c01 = c001 + (c101 - c001) * fr
            val c11 = c011 + (c111 - c011) * fr
            val c0 = c00 + (c10 - c00) * fg
            val c1 = c01 + (c11 - c01) * fg
            out[c] = (c0 + (c1 - c0) * fb).coerceIn(0f, 1f)
        }
        return out
    }

    private fun sample(r: Int, g: Int, b: Int, c: Int): Float =
        rgbData[((b * size + g) * size + r) * 3 + c]

    companion object {
        val BUILT_IN_LOOKS: List<String> = listOf(
            "neutra",
            "pelle",
            "ambra",
            "notte",
            "argento",
            "porcellana",
            "bosco",
            "palco",
        )

        /**
         * Genera deterministicamente una LUT 3D (default 33³) allineata ai parametri di
         * `windows/Assets/Luts/catalog.json` per applicazione pre-encoder su GPU Android.
         */
        fun createBuiltInLook(lookId: String, size: Int = 33): CubeLut3D {
            val id = lookId.lowercase()
            if (id == "neutra" || id !in BUILT_IN_LOOKS) {
                return createIdentity(size, title = "Neutra")
            }
            val data = FloatArray(size * size * size * 3)
            val denom = max(1, size - 1).toFloat()
            fun sCurve(v: Float, strength: Float): Float {
                val c = v.coerceIn(0f, 1f)
                val s = c * c * (3f - 2f * c)
                return (c + (s - c) * strength).coerceIn(0f, 1f)
            }
            var i = 0
            for (b in 0 until size) {
                val bIn = b / denom
                for (g in 0 until size) {
                    val gIn = g / denom
                    for (r in 0 until size) {
                        val rIn = r / denom
                        var rv = rIn
                        var gv = gIn
                        var bv = bIn
                        when (id) {
                            "pelle" -> {
                                rv = sCurve(rv, 0.16f)
                                gv = sCurve(gv, 0.16f)
                                bv = sCurve(bv, 0.16f)
                                val lum = 0.2126f * rv + 0.7152f * gv + 0.0722f * bv
                                if (rv > gv && rv > bv) {
                                    rv = lum + (rv - lum) * 0.90f
                                }
                            }
                            "ambra" -> {
                                rv = sCurve(rv, 0.12f)
                                gv = sCurve(gv, 0.12f)
                                bv = sCurve(bv, 0.12f)
                                val hi = ((0.2126f * rv + 0.7152f * gv + 0.0722f * bv) - 0.35f).coerceIn(0f, 1f) / 0.65f
                                rv += 0.045f * hi
                                gv += 0.020f * hi
                                bv -= 0.035f * hi
                            }
                            "notte" -> {
                                rv = sCurve(rv, 0.22f)
                                gv = sCurve(gv, 0.22f)
                                bv = sCurve(bv, 0.22f)
                                val lum = 0.2126f * rv + 0.7152f * gv + 0.0722f * bv
                                val sh = (1f - lum).coerceIn(0f, 1f)
                                val skinMask = if (rv > gv && rv > bv) 0.15f else 1f
                                bv += 0.042f * sh * skinMask
                                rv -= 0.015f * sh * skinMask
                            }
                            "argento" -> {
                                val lum = sCurve(0.2126f * rv + 0.7152f * gv + 0.0722f * bv, 0.20f)
                                rv = lum
                                gv = lum
                                bv = lum
                            }
                            "porcellana" -> {
                                rv = Math.pow(rv.toDouble(), 0.90).toFloat()
                                gv = Math.pow(gv.toDouble(), 0.90).toFloat()
                                bv = Math.pow(bv.toDouble(), 0.90).toFloat()
                                val lum = 0.2126f * rv + 0.7152f * gv + 0.0722f * bv
                                rv = lum + (rv - lum) * 0.82f
                                gv = lum + (gv - lum) * 0.82f
                                bv = lum + (bv - lum) * 0.82f
                            }
                            "bosco" -> {
                                rv = sCurve(rv, 0.18f)
                                gv = sCurve(gv, 0.18f)
                                bv = sCurve(bv, 0.18f)
                                if (gv > rv && gv > bv) {
                                    gv = (gv * 1.04f).coerceIn(0f, 1f)
                                    bv = (bv * 0.97f).coerceIn(0f, 1f)
                                }
                            }
                            "palco" -> {
                                rv = sCurve(rv, 0.30f)
                                gv = sCurve(gv, 0.30f)
                                bv = sCurve(bv, 0.30f)
                                val lum = 0.2126f * rv + 0.7152f * gv + 0.0722f * bv
                                rv = lum + (rv - lum) * 1.12f
                                gv = lum + (gv - lum) * 1.12f
                                bv = lum + (bv - lum) * 1.12f
                                fun knee(x: Float): Float = if (x <= 0.85f) x else 0.85f + (x - 0.85f) * 0.5f
                                rv = knee(rv)
                                gv = knee(gv)
                                bv = knee(bv)
                            }
                        }
                        data[i++] = rv.coerceIn(0f, 1f)
                        data[i++] = gv.coerceIn(0f, 1f)
                        data[i++] = bv.coerceIn(0f, 1f)
                    }
                }
            }
            return CubeLut3D(id.replaceFirstChar { it.uppercase() }, size, floatArrayOf(0f, 0f, 0f), floatArrayOf(1f, 1f, 1f), data)
        }

        fun createIdentity(size: Int = 17, title: String = "Identità"): CubeLut3D {
            val data = FloatArray(size * size * size * 3)
            val denom = max(1, size - 1).toFloat()
            var i = 0
            for (b in 0 until size) {
                for (g in 0 until size) {
                    for (r in 0 until size) {
                        data[i++] = r / denom
                        data[i++] = g / denom
                        data[i++] = b / denom
                    }
                }
            }
            return CubeLut3D(title, size, floatArrayOf(0f, 0f, 0f), floatArrayOf(1f, 1f, 1f), data)
        }

        fun parse(input: InputStream): CubeLut3D {
            val reader = BufferedReader(InputStreamReader(input, Charsets.UTF_8))
            var title = "LUT senza titolo"
            var size = 0
            val dMin = floatArrayOf(0f, 0f, 0f)
            val dMax = floatArrayOf(1f, 1f, 1f)
            val values = ArrayList<Float>(17 * 17 * 17 * 3)

            reader.forEachLine { raw ->
                val line = raw.trim()
                if (line.isEmpty() || line.startsWith("#")) return@forEachLine
                when {
                    line.startsWith("TITLE", ignoreCase = true) -> {
                        title = line.substring(5).trim().trim('"').ifEmpty { title }
                    }
                    line.startsWith("LUT_1D_SIZE", ignoreCase = true) -> {
                        throw IllegalArgumentException("LUT 1D non supportata nella pipeline 3D.")
                    }
                    line.startsWith("LUT_3D_SIZE", ignoreCase = true) -> {
                        val parts = line.split(Regex("\\s+"))
                        require(parts.size == 2) { "LUT_3D_SIZE non valido." }
                        size = parts[1].toInt()
                    }
                    line.startsWith("DOMAIN_MIN", ignoreCase = true) -> {
                        val parts = line.split(Regex("\\s+"))
                        require(parts.size == 4) { "DOMAIN_MIN non valido." }
                        dMin[0] = parts[1].toFloat()
                        dMin[1] = parts[2].toFloat()
                        dMin[2] = parts[3].toFloat()
                    }
                    line.startsWith("DOMAIN_MAX", ignoreCase = true) -> {
                        val parts = line.split(Regex("\\s+"))
                        require(parts.size == 4) { "DOMAIN_MAX non valido." }
                        dMax[0] = parts[1].toFloat()
                        dMax[1] = parts[2].toFloat()
                        dMax[2] = parts[3].toFloat()
                    }
                    else -> {
                        val parts = line.split(Regex("\\s+"))
                        if (parts.size >= 3) {
                            values.add(parts[0].toFloat())
                            values.add(parts[1].toFloat())
                            values.add(parts[2].toFloat())
                        }
                    }
                }
            }
            require(size > 0) { "LUT_3D_SIZE mancante nel file .cube." }
            val expected = size * size * size * 3
            require(values.size == expected) { "Attesi $expected valori RGB, trovati ${values.size}." }
            return CubeLut3D(title, size, dMin, dMax, values.toFloatArray())
        }
    }
}
