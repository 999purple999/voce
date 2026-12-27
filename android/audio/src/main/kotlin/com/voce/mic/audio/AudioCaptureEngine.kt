// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.audio

import android.annotation.SuppressLint
import android.content.Context
import android.media.AudioAttributes
import android.media.AudioDeviceCallback
import android.media.AudioDeviceInfo
import android.media.AudioFocusRequest
import android.media.AudioFormat
import android.media.AudioManager
import android.media.AudioRecord
import android.media.AudioRecordingConfiguration
import android.media.AudioTimestamp
import android.media.MediaRecorder
import android.os.Handler
import android.os.Looper
import android.os.Process
import android.os.SystemClock
import com.voce.mic.clock.CommonClockCoordinator
import com.voce.mic.diagnostics.LatencyStats
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.atomic.AtomicBoolean

data class AudioCaptureInfo(
    val sourceName: String,
    val requestedRateHz: Int,
    val actualRateHz: Int,
    val deviceName: String,
)

class CapturedAudioFrame(
    val samples: FloatArray,
    var captureNs: Long = 0L,
    var firstSampleIndex: Long = 0L,
    var sampleRateHz: Int = AudioDspChain.SAMPLE_RATE,
    var discontinuity: Boolean = false,
)

/**
 * Acquisizione microfono dedicata mono PCM 16-bit 48 kHz su thread ad alta priorità audio.
 * - Prova UNPROCESSED se supportato, altrimenti VOICE_RECOGNITION.
 * - Evita doppia elaborazione (nessun NoiseSuppressor/AEC/AGC collegato).
 * - Buffer preallocati e coda limitata (capacità 4 frame = 40 ms).
 * - Muto svuota immediatamente la coda e invia silenzio.
 * - Gestisce cambio microfono, perdita focus (chiamate) e rilascio deterministico.
 */
class AudioCaptureEngine(
    private val context: Context,
    private val onInfo: (AudioCaptureInfo) -> Unit = {},
    private val onError: (String) -> Unit = {},
    private val clockCoordinator: CommonClockCoordinator? = null,
) {
    private val audioManager = context.getSystemService(AudioManager::class.java)
    private val running = AtomicBoolean(false)
    private val muted = AtomicBoolean(false)
    private val interruptedByCall = AtomicBoolean(false)
    private val restartRequested = AtomicBoolean(false)

    // Pool preallocato di frame float da 480 campioni (zero allocazioni nel loop audio)
    private val frameQueue = ArrayBlockingQueue<CapturedAudioFrame>(QUEUE_CAPACITY)
    private val freePool = ArrayBlockingQueue<CapturedAudioFrame>(QUEUE_CAPACITY + 4).apply {
        repeat(QUEUE_CAPACITY + 4) { add(CapturedAudioFrame(FloatArray(AudioDspChain.FRAME_SAMPLES))) }
    }

    val captureLatency = LatencyStats(1024)
    @Volatile
    var underrunCount: Long = 0L
        private set
    @Volatile
    var droppedFrameCount: Long = 0L
        private set

    private var captureThread: Thread? = null
    @Volatile
    private var activeRecord: AudioRecord? = null
    private val callbackHandler = Handler(Looper.getMainLooper())

    private val deviceCallback = object : AudioDeviceCallback() {
        override fun onAudioDevicesAdded(addedDevices: Array<out AudioDeviceInfo>) {
            if (running.get() && addedDevices.any { it.isSource }) {
                restartRequested.set(true)
            }
        }

        override fun onAudioDevicesRemoved(removedDevices: Array<out AudioDeviceInfo>) {
            if (running.get() && removedDevices.any { it.isSource }) {
                restartRequested.set(true)
            }
        }
    }

    private val recordingCallback = object : AudioManager.AudioRecordingCallback() {
        override fun onRecordingConfigChanged(configs: List<AudioRecordingConfiguration>) {
            val mySession = activeRecord?.audioSessionId ?: return
            val mine = configs.firstOrNull { it.clientAudioSessionId == mySession }
            val silenced = mine?.isClientSilenced == true
            if (silenced != interruptedByCall.get()) {
                interruptedByCall.set(silenced)
                if (silenced) clearQueue()
            }
        }
    }

    private val focusListener = AudioManager.OnAudioFocusChangeListener { change ->
        when (change) {
            AudioManager.AUDIOFOCUS_LOSS,
            AudioManager.AUDIOFOCUS_LOSS_TRANSIENT -> {
                interruptedByCall.set(true)
                clearQueue()
            }
            AudioManager.AUDIOFOCUS_GAIN -> {
                interruptedByCall.set(false)
            }
        }
    }

    private val focusRequest: AudioFocusRequest = AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN_TRANSIENT_EXCLUSIVE)
        .setAudioAttributes(
            AudioAttributes.Builder()
                .setUsage(AudioAttributes.USAGE_VOICE_COMMUNICATION)
                .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH)
                .build()
        )
        .setOnAudioFocusChangeListener(focusListener, callbackHandler)
        .build()

    fun isMuted(): Boolean = muted.get()
    fun isInterrupted(): Boolean = interruptedByCall.get()

    fun setMuted(value: Boolean) {
        muted.set(value)
        if (value) clearQueue()
    }

    fun clearQueue() {
        while (true) {
            val f = frameQueue.poll() ?: break
            freePool.offer(f)
        }
    }

    fun pollFrame(timeoutMs: Long = 20): FloatArray? =
        frameQueue.poll(timeoutMs, java.util.concurrent.TimeUnit.MILLISECONDS)?.samples

    fun recycleFrame(frame: FloatArray) {
        freePool.offer(CapturedAudioFrame(frame))
    }

    fun pollCapturedFrame(timeoutMs: Long = 20): CapturedAudioFrame? =
        frameQueue.poll(timeoutMs, java.util.concurrent.TimeUnit.MILLISECONDS)

    fun recycleCapturedFrame(frame: CapturedAudioFrame) {
        freePool.offer(frame)
    }

    @SuppressLint("MissingPermission")
    fun start() {
        if (!running.compareAndSet(false, true)) return
        underrunCount = 0L
        droppedFrameCount = 0L
        captureLatency.reset()
        interruptedByCall.set(false)
        restartRequested.set(false)
        clearQueue()

        audioManager?.registerAudioDeviceCallback(deviceCallback, callbackHandler)
        audioManager?.registerAudioRecordingCallback(recordingCallback, callbackHandler)
        audioManager?.requestAudioFocus(focusRequest)

        captureThread = Thread({ captureLoop() }, "Voce-AudioCapture").also {
            it.isDaemon = true
            it.start()
        }
    }

    fun stop() {
        if (!running.compareAndSet(true, false)) return
        try {
            activeRecord?.stop()
        } catch (_: Throwable) {
        }
        try {
            captureThread?.join(500)
        } catch (_: InterruptedException) {
            Thread.currentThread().interrupt()
        }
        captureThread = null
        releaseRecord()
        clearQueue()
        try {
            audioManager?.unregisterAudioDeviceCallback(deviceCallback)
            audioManager?.unregisterAudioRecordingCallback(recordingCallback)
            audioManager?.abandonAudioFocusRequest(focusRequest)
        } catch (_: Throwable) {
        }
    }

    @SuppressLint("MissingPermission")
    private fun createRecord(): Pair<AudioRecord, AudioCaptureInfo>? {
        val supportsUnprocessed = audioManager?.getProperty(AudioManager.PROPERTY_SUPPORT_AUDIO_SOURCE_UNPROCESSED) == "true"
        val sources = if (supportsUnprocessed) {
            listOf(
                MediaRecorder.AudioSource.UNPROCESSED to "UNPROCESSED",
                MediaRecorder.AudioSource.VOICE_RECOGNITION to "VOICE_RECOGNITION",
            )
        } else {
            listOf(MediaRecorder.AudioSource.VOICE_RECOGNITION to "VOICE_RECOGNITION")
        }

        val minBuf = AudioRecord.getMinBufferSize(
            AudioDspChain.SAMPLE_RATE,
            AudioFormat.CHANNEL_IN_MONO,
            AudioFormat.ENCODING_PCM_16BIT,
        )
        val bufferSize = maxOf(minBuf, AudioDspChain.FRAME_SAMPLES * 2 * 4)

        for ((source, label) in sources) {
            try {
                val rec = AudioRecord.Builder()
                    .setAudioSource(source)
                    .setAudioFormat(
                        AudioFormat.Builder()
                            .setSampleRate(AudioDspChain.SAMPLE_RATE)
                            .setChannelMask(AudioFormat.CHANNEL_IN_MONO)
                            .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                            .build()
                    )
                    .setBufferSizeInBytes(bufferSize)
                    .build()
                if (rec.state == AudioRecord.STATE_INITIALIZED) {
                    val info = AudioCaptureInfo(
                        sourceName = label,
                        requestedRateHz = AudioDspChain.SAMPLE_RATE,
                        actualRateHz = rec.sampleRate,
                        deviceName = rec.routedDevice?.productName?.toString() ?: "Microfono predefinito",
                    )
                    return rec to info
                }
                rec.release()
            } catch (_: Throwable) {
            }
        }
        return null
    }

    private fun releaseRecord() {
        val r = activeRecord
        activeRecord = null
        if (r != null) {
            try {
                if (r.recordingState == AudioRecord.RECORDSTATE_RECORDING) r.stop()
            } catch (_: Throwable) {
            }
            try {
                r.release()
            } catch (_: Throwable) {
            }
        }
    }

    private fun captureLoop() {
        Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_AUDIO)
        val pcmShort = ShortArray(AudioDspChain.FRAME_SAMPLES)
        val rawFloat = FloatArray(AudioDspChain.FRAME_SAMPLES)
        val resampled = FloatArray(AudioDspChain.FRAME_SAMPLES * 2)
        val accum = FloatArray(AudioDspChain.FRAME_SAMPLES)
        val audioTs = AudioTimestamp()
        var accumLen = 0
        var accumStartCaptureNs = 0L
        var accumStartSampleIndex = 0L
        var totalSamplesRead = 0L
        var lastAnchorFramePos = -1L
        var lastAnchorNs = 0L

        while (running.get()) {
            val pair = createRecord()
            if (pair == null) {
                onError("Impossibile inizializzare il microfono (AudioRecord).")
                running.set(false)
                return
            }
            val (rec, info) = pair
            activeRecord = rec
            onInfo(info)
            clockCoordinator?.resetAudioAnchors()
            val resampler = PcmResampler(info.actualRateHz, AudioDspChain.SAMPLE_RATE)
            restartRequested.set(false)
            accumLen = 0
            accumStartCaptureNs = 0L
            accumStartSampleIndex = 0L
            totalSamplesRead = 0L
            lastAnchorFramePos = -1L

            try {
                rec.startRecording()
            } catch (t: Throwable) {
                releaseRecord()
                onError("Errore avvio cattura audio: ${t.message}")
                running.set(false)
                return
            }

            while (running.get() && !restartRequested.get()) {
                val t0 = System.nanoTime()
                val read = rec.read(pcmShort, 0, pcmShort.size, AudioRecord.READ_BLOCKING)
                if (read < 0) {
                    if (running.get()) {
                        restartRequested.set(true)
                    }
                    break
                }
                if (read == 0) continue

                if (rec.getTimestamp(audioTs, AudioTimestamp.TIMEBASE_BOOTTIME) == AudioRecord.SUCCESS) {
                    lastAnchorFramePos = audioTs.framePosition
                    lastAnchorNs = audioTs.nanoTime
                    clockCoordinator?.recordAudioAnchor(audioTs.framePosition, audioTs.nanoTime)
                }
                val chunkStartSample = totalSamplesRead
                totalSamplesRead += read
                val fallbackBootNs = if (lastAnchorFramePos >= 0L) {
                    lastAnchorNs + ((chunkStartSample - lastAnchorFramePos) * 1_000_000_000L) / info.actualRateHz
                } else {
                    SystemClock.elapsedRealtimeNanos() - (read * 1_000_000_000L) / info.actualRateHz
                }
                val baseCaptureNs = clockCoordinator?.computeAudioTimestampNs(chunkStartSample, fallbackBootNs)
                    ?: fallbackBootNs

                // Anche in Muto / interruzione passiamo dallo stesso accumulatore per mantenere cadenza e timestamp corretti
                val silent = muted.get() || interruptedByCall.get()
                if (silent) {
                    rawFloat.fill(0f, 0, read)
                } else {
                    for (i in 0 until read) {
                        rawFloat[i] = pcmShort[i] / 32768f
                    }
                }

                val outCount = if (resampler.isPassThrough) {
                    read
                } else {
                    resampler.process(rawFloat, read, resampled)
                }
                val src = if (resampler.isPassThrough) rawFloat else resampled

                var offset = 0
                while (offset < outCount) {
                    if (accumLen == 0) {
                        // Timestamp del PRIMO campione del blocco (anche se attraversa due letture)
                        accumStartCaptureNs = baseCaptureNs + (offset * 1_000_000_000L) / AudioDspChain.SAMPLE_RATE
                        accumStartSampleIndex = chunkStartSample + offset
                    }
                    val toCopy = minOf(outCount - offset, AudioDspChain.FRAME_SAMPLES - accumLen)
                    System.arraycopy(src, offset, accum, accumLen, toCopy)
                    accumLen += toCopy
                    offset += toCopy
                    if (accumLen == AudioDspChain.FRAME_SAMPLES) {
                        val frame = freePool.poll() ?: CapturedAudioFrame(FloatArray(AudioDspChain.FRAME_SAMPLES))
                        System.arraycopy(accum, 0, frame.samples, 0, AudioDspChain.FRAME_SAMPLES)
                        frame.captureNs = accumStartCaptureNs
                        frame.firstSampleIndex = accumStartSampleIndex
                        frame.sampleRateHz = AudioDspChain.SAMPLE_RATE
                        frame.discontinuity = false
                        enqueueFrame(frame)
                        accumLen = 0
                        captureLatency.recordMs((System.nanoTime() - t0) / 1_000_000.0)
                    }
                }
            }

            releaseRecord()
        }
    }

    private fun enqueueFrame(frame: CapturedAudioFrame) {
        if (!frameQueue.offer(frame)) {
            // Coda piena: scarta il frame più vecchio per mantenere bassa latenza
            val oldest = frameQueue.poll()
            if (oldest != null) freePool.offer(oldest)
            droppedFrameCount++
            frameQueue.offer(frame)
        }
    }

    companion object {
        const val QUEUE_CAPACITY = 4
    }
}
