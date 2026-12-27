// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.inference

import kotlin.math.PI
import kotlin.math.cos
import kotlin.math.log10
import kotlin.math.max
import kotlin.math.min
import kotlin.math.sin
import kotlin.math.sqrt

/**
 * Frontend spettrale e sintesi RNNoise (48 kHz, 480 campioni / 10 ms) in Kotlin puro
 * senza codice C/C++ (Postilla 8.01).
 *
 * Implementa fedelmente l'analisi/sintesi di Xiph RNNoise (`src/denoise.c`):
 * - filtro passa-alto biquad
 * - finestra Vorbis da 960 campioni + FFT/IFFT mista radix 64×5×3 (960 punti)
 * - 32 bande di energia e correlazione pitch (`eband20ms`)
 * - DCT delle energie logaritmiche e delle correlazioni pitch + feature pitch
 * - filtro pitch e smoothing dei guadagni (decadimento 0.6 / frame)
 * - sintesi overlap-add a 480 campioni
 */
class RnnoiseFrontendDsp {
    companion object {
        const val FRAME_SIZE = 480
        const val WINDOW_SIZE = 960
        const val FREQ_SIZE = 481
        const val NB_BANDS = 32
        const val NB_FEATURES = 65 // 2 * 32 + 1
        const val PITCH_MIN_PERIOD = 60
        const val PITCH_MAX_PERIOD = 768
        const val PITCH_FRAME_SIZE = 960
        const val PITCH_BUF_SIZE = PITCH_MAX_PERIOD + PITCH_FRAME_SIZE

        // 34 bordi banda ufficiali Xiph RNNoise per frame da 20 ms / 48 kHz (eband20ms)
        val EBAND_20MS = intArrayOf(
            0, 1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 14, 16, 20, 24, 28,
            34, 40, 48, 60, 78, 100, 128, 160, 200, 240, 280, 320, 360, 400, 420, 440, 460, 480,
        )
    }

    // Stato ricorrente DSP
    private val analysisMem = FloatArray(FRAME_SIZE)
    private val synthesisMem = FloatArray(FRAME_SIZE)
    private val pitchBuf = FloatArray(PITCH_BUF_SIZE)
    private val hpMem = DoubleArray(2)
    private val lastG = FloatArray(NB_BANDS)
    private var lastPeriod = 120
    private var lastGain = 0f

    // Frame ritardato di 1 passo (10 ms) come in denoise.c
    private val delayedXr = FloatArray(FREQ_SIZE)
    private val delayedXi = FloatArray(FREQ_SIZE)
    private val delayedPr = FloatArray(FREQ_SIZE)
    private val delayedPi = FloatArray(FREQ_SIZE)
    private val delayedEx = FloatArray(NB_BANDS)
    private val delayedEp = FloatArray(NB_BANDS)
    private val delayedExp = FloatArray(NB_BANDS)

    // Buffer di lavoro preallocati (zero allocazioni nel loop audio)
    private val xHp = FloatArray(FRAME_SIZE)
    private val winX = FloatArray(WINDOW_SIZE)
    private val winP = FloatArray(WINDOW_SIZE)
    private val curXr = FloatArray(FREQ_SIZE)
    private val curXi = FloatArray(FREQ_SIZE)
    private val curPr = FloatArray(FREQ_SIZE)
    private val curPi = FloatArray(FREQ_SIZE)
    private val curEx = FloatArray(NB_BANDS)
    private val curEp = FloatArray(NB_BANDS)
    private val curExp = FloatArray(NB_BANDS)
    private val ly = FloatArray(NB_BANDS)
    private val rf = FloatArray(FREQ_SIZE)
    private val gf = FloatArray(FREQ_SIZE)
    private val rBand = FloatArray(NB_BANDS)
    private val newE = FloatArray(NB_BANDS)
    private val normBand = FloatArray(NB_BANDS)
    private val normFreq = FloatArray(FREQ_SIZE)
    private val bandSum = FloatArray(NB_BANDS + 2)
    private val gainsSmoothed = FloatArray(NB_BANDS)
    private val synthTime = FloatArray(WINDOW_SIZE)

    // Buffer FFT/IFFT 960 punti
    private val fftRe = FloatArray(WINDOW_SIZE)
    private val fftIm = FloatArray(WINDOW_SIZE)
    private val fftTmpRe = FloatArray(WINDOW_SIZE)
    private val fftTmpIm = FloatArray(WINDOW_SIZE)
    private val fft = Fft960()

    // Tabelle precalcolate: finestra Vorbis (half_window) e DCT-II 32x32
    private val halfWindow = FloatArray(FRAME_SIZE) { i ->
        val x = sin(0.5 * PI * (i + 0.5) / FRAME_SIZE)
        sin(0.5 * PI * x * x).toFloat()
    }
    private val dctTable = Array(NB_BANDS) { i ->
        FloatArray(NB_BANDS) { j ->
            cos((i + 0.5) * j * PI / NB_BANDS).toFloat()
        }
    }
    private val dctScale = sqrt(2.0 / 22.0).toFloat()

    // Coefficienti biquad passa-alto RNNoise
    private val bHp0 = -2.0
    private val bHp1 = 1.0
    private val aHp0 = -1.99599
    private val aHp1 = 0.99600

    fun reset() {
        analysisMem.fill(0f)
        synthesisMem.fill(0f)
        pitchBuf.fill(0f)
        hpMem.fill(0.0)
        lastG.fill(0f)
        lastPeriod = 120
        lastGain = 0f
        delayedXr.fill(0f)
        delayedXi.fill(0f)
        delayedPr.fill(0f)
        delayedPi.fill(0f)
        delayedEx.fill(0f)
        delayedEp.fill(0f)
        delayedExp.fill(0f)
    }

    /**
     * Estrae il vettore di 65 feature dal frame PCM normalizzato [-1, +1] (480 campioni).
     * Nota: RNNoise originale lavora in scala int16 [-32768, +32767], quindi moltiplichiamo
     * internamente per 32768f per mantenere la stessa distribuzione attesa dal modello!
     *
     * @return true se il frame è silenzio (E < 0.04 in scala RNNoise), false altrimenti.
     */
    fun extractFeatures(in480Normalized: FloatArray, outFeatures65: FloatArray): Boolean {
        // Biquad passa-alto in scala RNNoise (±32768)
        for (i in 0 until FRAME_SIZE) {
            val xi = in480Normalized[i] * 32768.0
            val yi = xi + hpMem[0]
            hpMem[0] = hpMem[1] + (bHp0 * xi - aHp0 * yi)
            hpMem[1] = bHp1 * xi - aHp1 * yi
            xHp[i] = yi.toFloat()
        }

        // Frame analysis con finestra Vorbis
        System.arraycopy(analysisMem, 0, winX, 0, FRAME_SIZE)
        System.arraycopy(xHp, 0, winX, FRAME_SIZE, FRAME_SIZE)
        System.arraycopy(xHp, 0, analysisMem, 0, FRAME_SIZE)
        applyWindow(winX)
        forwardRealFft(winX, curXr, curXi)
        computeBandEnergy(curEx, curXr, curXi)

        // Aggiornamento pitch buffer e ricerca periodo (decimata 2× per velocità)
        System.arraycopy(pitchBuf, FRAME_SIZE, pitchBuf, 0, PITCH_BUF_SIZE - FRAME_SIZE)
        System.arraycopy(xHp, 0, pitchBuf, PITCH_BUF_SIZE - FRAME_SIZE, FRAME_SIZE)
        val pitchIndex = searchPitch()
        lastPeriod = pitchIndex

        val pStart = (PITCH_BUF_SIZE - WINDOW_SIZE - pitchIndex).coerceIn(0, PITCH_BUF_SIZE - WINDOW_SIZE)
        System.arraycopy(pitchBuf, pStart, winP, 0, WINDOW_SIZE)
        applyWindow(winP)
        forwardRealFft(winP, curPr, curPi)
        computeBandEnergy(curEp, curPr, curPi)
        computeBandCorr(curExp, curXr, curXi, curPr, curPi)

        for (i in 0 until NB_BANDS) {
            curExp[i] = curExp[i] / sqrt(0.001f + curEx[i] * curEp[i])
        }
        dct(curExp, outFeatures65, NB_BANDS)
        outFeatures65[2 * NB_BANDS] = 0.01f * (pitchIndex - 300)

        var logMax = -2f
        var follow = -2f
        var energy = 0f
        for (i in 0 until NB_BANDS) {
            var v = log10(1e-2f + curEx[i])
            v = max(logMax - 7f, max(follow - 1.5f, v))
            logMax = max(logMax, v)
            follow = max(follow - 1.5f, v)
            ly[i] = v
            energy += curEx[i]
        }

        if (energy < 0.04f) {
            outFeatures65.fill(0f)
            return true
        }

        dct(ly, outFeatures65, 0)
        outFeatures65[0] -= 12f
        outFeatures65[1] -= 4f
        return false
    }

    /**
     * Applica i guadagni per banda al frame ritardato, esegue pitch filtering,
     * smoothing e sintesi overlap-add in scala normalizzata [-1, +1].
     */
    fun applyGainsAndSynthesize(
        gains32: FloatArray,
        isSilence: Boolean,
        out480Normalized: FloatArray,
    ) {
        if (!isSilence) {
            // Pitch filter + energia normalizzata
            for (i in 0 until NB_BANDS) {
                val gi = gains32[i].coerceIn(0f, 1f)
                gainsSmoothed[i] = gi
                val expi = delayedExp[i]
                var ri = if (expi > gi) {
                    1f
                } else {
                    val e2 = expi * expi
                    val g2 = gi * gi
                    sqrt(min(1f, max(0f, e2 * (1f - g2) / (0.001f + g2 * (1f - e2)))))
                }
                ri *= sqrt(delayedEx[i] / (1e-8f + delayedEp[i]))
                rBand[i] = ri
            }
            interpBandGain(rf, rBand)
            for (i in 0 until FREQ_SIZE) {
                delayedXr[i] += rf[i] * delayedPr[i]
                delayedXi[i] += rf[i] * delayedPi[i]
            }
            computeBandEnergy(newE, delayedXr, delayedXi)
            for (i in 0 until NB_BANDS) {
                normBand[i] = sqrt(delayedEx[i] / (1e-8f + newE[i]))
            }
            interpBandGain(normFreq, normBand)
            for (i in 0 until FREQ_SIZE) {
                delayedXr[i] *= normFreq[i]
                delayedXi[i] *= normFreq[i]
            }

            // Decay smoothing 0.6 per frame (RT60 ~135 ms)
            for (i in 0 until NB_BANDS) {
                var g = max(gainsSmoothed[i], 0.6f * lastG[i])
                lastG[i] = min(1f, g * (delayedEx[i] + 1e-3f) / (curEx[i] + 1e-3f))
                gainsSmoothed[i] = g
            }
            interpBandGain(gf, gainsSmoothed)
            for (i in 0 until FREQ_SIZE) {
                delayedXr[i] *= gf[i]
                delayedXi[i] *= gf[i]
            }
        }

        // Sintesi overlap-add
        inverseRealFft(delayedXr, delayedXi, synthTime)
        applyWindow(synthTime)
        val invScale = 1f / 32768f
        for (i in 0 until FRAME_SIZE) {
            out480Normalized[i] = ((synthTime[i] + synthesisMem[i]) * invScale).coerceIn(-1f, 1f)
        }
        System.arraycopy(synthTime, FRAME_SIZE, synthesisMem, 0, FRAME_SIZE)

        // Aggiornamento stato ritardato
        System.arraycopy(curXr, 0, delayedXr, 0, FREQ_SIZE)
        System.arraycopy(curXi, 0, delayedXi, 0, FREQ_SIZE)
        System.arraycopy(curPr, 0, delayedPr, 0, FREQ_SIZE)
        System.arraycopy(curPi, 0, delayedPi, 0, FREQ_SIZE)
        System.arraycopy(curEx, 0, delayedEx, 0, NB_BANDS)
        System.arraycopy(curEp, 0, delayedEp, 0, NB_BANDS)
        System.arraycopy(curExp, 0, delayedExp, 0, NB_BANDS)
    }

    private fun applyWindow(x: FloatArray) {
        for (i in 0 until FRAME_SIZE) {
            val w = halfWindow[i]
            x[i] *= w
            x[WINDOW_SIZE - 1 - i] *= w
        }
    }

    private fun forwardRealFft(timeIn: FloatArray, outRe: FloatArray, outIm: FloatArray) {
        for (i in 0 until WINDOW_SIZE) {
            fftRe[i] = timeIn[i]
            fftIm[i] = 0f
        }
        fft.transform(fftRe, fftIm, fftTmpRe, fftTmpIm, inverse = false)
        // Normalizzazione esatta Xiph kiss_fft.c: st->scale = 1.f / nfft
        val scale = 1f / WINDOW_SIZE
        for (i in 0 until FREQ_SIZE) {
            outRe[i] = fftRe[i] * scale
            outIm[i] = fftIm[i] * scale
        }
    }

    private fun inverseRealFft(inRe: FloatArray, inIm: FloatArray, timeOut: FloatArray) {
        fftRe[0] = inRe[0]
        fftIm[0] = 0f
        for (i in 1 until FREQ_SIZE - 1) {
            fftRe[i] = inRe[i]
            fftIm[i] = inIm[i]
            fftRe[WINDOW_SIZE - i] = inRe[i]
            fftIm[WINDOW_SIZE - i] = -inIm[i]
        }
        fftRe[FREQ_SIZE - 1] = inRe[FREQ_SIZE - 1]
        fftIm[FREQ_SIZE - 1] = 0f
        fft.transform(fftRe, fftIm, fftTmpRe, fftTmpIm, inverse = true)
        // IFFT non normalizzata: annulla il fattore 1/WINDOW_SIZE del forward FFT
        for (i in 0 until WINDOW_SIZE) {
            timeOut[i] = fftRe[i]
        }
    }

    private fun computeBandEnergy(bandE: FloatArray, xr: FloatArray, xi: FloatArray) {
        bandSum.fill(0f)
        for (i in 0..NB_BANDS) {
            val start = EBAND_20MS[i]
            val bandSize = EBAND_20MS[i + 1] - start
            for (j in 0 until bandSize) {
                val frac = j.toFloat() / bandSize
                val k = start + j
                val tmp = xr[k] * xr[k] + xi[k] * xi[k]
                bandSum[i] += (1f - frac) * tmp
                bandSum[i + 1] += frac * tmp
            }
        }
        bandSum[1] = (bandSum[0] + bandSum[1]) * (2f / 3f)
        bandSum[NB_BANDS] = (bandSum[NB_BANDS] + bandSum[NB_BANDS + 1]) * (2f / 3f)
        for (i in 0 until NB_BANDS) {
            bandE[i] = bandSum[i + 1]
        }
    }

    private fun computeBandCorr(
        bandC: FloatArray,
        xr: FloatArray,
        xi: FloatArray,
        pr: FloatArray,
        pi: FloatArray,
    ) {
        bandSum.fill(0f)
        for (i in 0..NB_BANDS) {
            val start = EBAND_20MS[i]
            val bandSize = EBAND_20MS[i + 1] - start
            for (j in 0 until bandSize) {
                val frac = j.toFloat() / bandSize
                val k = start + j
                val tmp = xr[k] * pr[k] + xi[k] * pi[k]
                bandSum[i] += (1f - frac) * tmp
                bandSum[i + 1] += frac * tmp
            }
        }
        bandSum[1] = (bandSum[0] + bandSum[1]) * (2f / 3f)
        bandSum[NB_BANDS] = (bandSum[NB_BANDS] + bandSum[NB_BANDS + 1]) * (2f / 3f)
        for (i in 0 until NB_BANDS) {
            bandC[i] = bandSum[i + 1]
        }
    }

    private fun interpBandGain(gFreq: FloatArray, bandE: FloatArray) {
        gFreq.fill(0f)
        for (i in 0 until NB_BANDS - 1) {
            val start = EBAND_20MS[i + 1]
            val bandSize = EBAND_20MS[i + 2] - start
            val e0 = bandE[i]
            val e1 = bandE[i + 1]
            for (j in 0 until bandSize) {
                val frac = j.toFloat() / bandSize
                gFreq[start + j] = (1f - frac) * e0 + frac * e1
            }
        }
        for (k in 0 until EBAND_20MS[1]) {
            gFreq[k] = bandE[0]
        }
        for (k in EBAND_20MS[NB_BANDS] until FREQ_SIZE) {
            gFreq[k] = bandE[NB_BANDS - 1]
        }
    }

    private fun dct(input: FloatArray, out: FloatArray, outOffset: Int) {
        for (j in 0 until NB_BANDS) {
            var sum = 0f
            for (i in 0 until NB_BANDS) {
                sum += input[i] * dctTable[i][j]
            }
            // Costante esatta Xiph denoise.c: sqrt(2.0 / 22.0)
            out[outOffset + j] = sum * dctScale
        }
    }

    /**
     * Ricerca pitch veloce (passo 4 su finestra ridotta, raffinamento ±4) senza allocazioni.
     */
    private fun searchPitch(): Int {
        val base = PITCH_BUF_SIZE - 480
        var bestLag = lastPeriod.coerceIn(PITCH_MIN_PERIOD, PITCH_MAX_PERIOD)
        var bestScore = -1f
        var eRef = 0f
        var i = 0
        while (i < 480) {
            val v = pitchBuf[base + i]
            eRef += v * v
            i += 2
        }
        if (eRef < 1f) return bestLag

        var lag = PITCH_MIN_PERIOD
        while (lag <= PITCH_MAX_PERIOD) {
            var corr = 0f
            var eLag = 1f
            var j = 0
            while (j < 480) {
                val a = pitchBuf[base + j]
                val b = pitchBuf[base + j - lag]
                corr += a * b
                eLag += b * b
                j += 4
            }
            val score = corr / sqrt(eLag)
            if (score > bestScore) {
                bestScore = score
                bestLag = lag
            }
            lag += 4
        }

        // Raffinamento fine ±4 intorno al massimo
        val lo = max(PITCH_MIN_PERIOD, bestLag - 4)
        val hi = min(PITCH_MAX_PERIOD, bestLag + 4)
        for (cand in lo..hi) {
            var corr = 0f
            var eLag = 1f
            var j = 0
            while (j < 480) {
                val a = pitchBuf[base + j]
                val b = pitchBuf[base + j - cand]
                corr += a * b
                eLag += b * b
                j += 2
            }
            val score = corr / sqrt(eLag)
            if (score > bestScore) {
                bestScore = score
                bestLag = cand
            }
        }
        lastGain = (bestScore / sqrt(eRef)).coerceIn(0f, 1f)
        return bestLag
    }
}

/**
 * FFT complessa esatta a 960 punti (960 = 64 × 5 × 3) con tabelle precalcolate
 * e zero allocazioni a runtime.
 */
internal class Fft960 {
    private val n = 960
    private val cosTable = FloatArray(n)
    private val sinTable = FloatArray(n)

    init {
        for (k in 0 until n) {
            val angle = -2.0 * PI * k / n
            cosTable[k] = cos(angle).toFloat()
            sinTable[k] = sin(angle).toFloat()
        }
    }

    fun transform(
        re: FloatArray,
        im: FloatArray,
        tmpRe: FloatArray,
        tmpIm: FloatArray,
        inverse: Boolean,
    ) {
        val sign = if (inverse) -1f else 1f
        // Passo 1: 15 FFT radix-2 da 64 punti con stride 15
        for (q in 0 until 15) {
            for (k in 0 until 64) {
                val br = bitReverse6(k)
                val idx = br * 15 + q
                tmpRe[q * 64 + k] = re[idx]
                tmpIm[q * 64 + k] = im[idx]
            }
            fft64InPlace(tmpRe, tmpIm, q * 64, sign)
        }

        // Passo 2: 64 DFT da 15 punti (3 × 5) con twiddle verso (p, q)
        for (k64 in 0 until 64) {
            // Twiddle su indice (k64, q) + DFT-15 -> 3 DFT-5 + 5 DFT-3
            for (r in 0 until 15) {
                var sumR = 0f
                var sumI = 0f
                for (q in 0 until 15) {
                    val srcIdx = q * 64 + k64
                    val twIdx = (q * (k64 + r * 64)) % n
                    val wr = cosTable[twIdx]
                    val wi = sinTable[twIdx] * sign
                    val ar = tmpRe[srcIdx]
                    val ai = tmpIm[srcIdx]
                    sumR += ar * wr - ai * wi
                    sumI += ar * wi + ai * wr
                }
                val dstIdx = k64 + r * 64
                re[dstIdx] = sumR
                im[dstIdx] = sumI
            }
        }
    }

    private fun fft64InPlace(re: FloatArray, im: FloatArray, offset: Int, sign: Float) {
        var size = 2
        while (size <= 64) {
            val half = size shr 1
            val step = n / size
            var start = 0
            while (start < 64) {
                var k = 0
                for (j in 0 until half) {
                    val wr = cosTable[k]
                    val wi = sinTable[k] * sign
                    val i1 = offset + start + j
                    val i2 = i1 + half
                    val tr = re[i2] * wr - im[i2] * wi
                    val ti = re[i2] * wi + im[i2] * wr
                    re[i2] = re[i1] - tr
                    im[i2] = im[i1] - ti
                    re[i1] += tr
                    im[i1] += ti
                    k += step
                }
                start += size
            }
            size = size shl 1
        }
    }

    private fun bitReverse6(v: Int): Int {
        var x = v
        var r = 0
        repeat(6) {
            r = (r shl 1) or (x and 1)
            x = x shr 1
        }
        return r
    }
}
