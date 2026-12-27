package com.voce.mic

import android.Manifest
import android.util.Log
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.voce.mic.apv.ApvBitstreamInspector
import com.voce.mic.apv.ApvCodecProbe
import com.voce.mic.apv.ApvSurfaceEncoder
import com.voce.mic.apv.BuiltInApvPresets
import com.voce.mic.camera.Camera2CapabilityProbe
import com.voce.mic.camera.Camera2SessionController
import com.voce.mic.camera.CameraControlState
import com.voce.mic.clock.CommonClockCoordinator
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import java.io.DataOutputStream
import java.io.File
import java.io.FileOutputStream
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference

/**
 * Prova reale #1 su SM8850 (25102PCBEG):
 * 1. Probe Camera2 (ID logici/fisici, timestamp source, HLG10, manual sensor, Log nativo)
 * 2. Probe MediaCodec video/apv (c2.qti.apv.encoder)
 * 3. Acquisizione reale Camera2 -> Surface persistente -> APV (Studio 60) in file di test breve
 * Salva solo metadati sanitizzati in filesDir/capacita-video.json e proof1_studio60.apv in cacheDir.
 */
@RunWith(AndroidJUnit4::class)
class CameraApvHardwareProofTest {

    @Test
    fun captureCamera2ToApv_proof1_andSaveCapabilityMatrix() {
        val instr = InstrumentationRegistry.getInstrumentation()
        val ctx = instr.targetContext
        instr.uiAutomation.grantRuntimePermission(ctx.packageName, Manifest.permission.CAMERA)
        val lenses = Camera2CapabilityProbe.probeAll(ctx)
        val capJson = Camera2CapabilityProbe.toSanitizedJson(lenses)

        val apvEncoders = ApvCodecProbe.probeEncoders()
        val encArr = JSONArray()
        for (e in apvEncoders) {
            encArr.put(
                JSONObject().apply {
                    put("codecName", e.codecName)
                    put("isHardwareAccelerated", e.isHardwareAccelerated)
                    put("isVendor", e.isVendor)
                    put("supportsVbr", e.supportsVbr)
                    put("supportsCq", e.supportsCq)
                    put("supportsSurfaceInput", e.supportsSurfaceInput)
                    put("profiles", JSONArray(e.supportedProfiles))
                    put("presetSupport", JSONObject(e.presetSupport))
                    put("performancePoints", JSONArray(e.performancePoints))
                }
            )
        }
        capJson.put("apvEncoders", encArr)

        val preferred = ApvCodecProbe.selectPreferredHardwareEncoder()
        assertTrue("Nessun encoder APV hardware trovato", preferred != null)

        val backLens = lenses.firstOrNull { it.facing == "back" && it.isLogical } ?: lenses.first()
        val preset = BuiltInApvPresets.STUDIO_60
        val outApv = File(ctx.cacheDir, "proof1_studio60.apv")
        if (outApv.exists()) outApv.delete()

        val clock = CommonClockCoordinator()
        val encodedFrames = AtomicInteger(0)
        val errorRef = AtomicReference<String?>(null)
        val latch = CountDownLatch(30) // ~0.5 s a 60 fps di prova breve autorizzata
        val sizes = mutableListOf<Int>()
        var firstHeaderSummary: String = "none"

        val dos = DataOutputStream(FileOutputStream(outApv))
        val encoder = ApvSurfaceEncoder(
            clockCoordinator = clock,
            onAccessUnit = { au ->
                val raw = ApvBitstreamInspector.stripOptionalSizePrefix(au.bytes)
                val count = encodedFrames.incrementAndGet()
                if (count == 1) {
                    val hdr = ApvBitstreamInspector.inspectAccessUnit(raw)
                    firstHeaderSummary = "sig=${hdr.hasValidSignature} pbu=${hdr.pbuType} profile=${hdr.profileIdc} ${hdr.width}x${hdr.height} chroma=${hdr.chromaFormatIdc} bitDepth=${hdr.bitDepth}"
                }
                if (count <= 30) {
                    synchronized(dos) {
                        dos.writeInt(raw.size) // au_size big-endian RFC 9924 raw bitstream
                        dos.write(raw)
                    }
                    synchronized(sizes) { sizes.add(raw.size) }
                    latch.countDown()
                }
            },
            onError = { msg ->
                Log.e("VoceProof1", msg)
                errorRef.compareAndSet(null, msg)
                while (latch.count > 0) latch.countDown()
            }
        )

        val startRes = encoder.start(preset)
        assertTrue("Avvio encoder APV fallito: ${startRes.exceptionOrNull()?.message}", startRes.isSuccess)

        val camCtrl = Camera2SessionController(
            context = ctx,
            clockCoordinator = clock,
            onTelemetry = {},
            onError = { msg ->
                Log.e("VoceProof1", msg)
                errorRef.compareAndSet(null, msg)
                while (latch.count > 0) latch.countDown()
            }
        )

        try {
            camCtrl.openAndStart(
                lensId = backLens.cameraId,
                preset = preset,
                encoderSurf = encoder.getOrCreateInputSurface(),
                previewSurf = null,
                state = CameraControlState(activeLensId = backLens.cameraId, presetId = preset.id),
                useHlg10IfSupported = backLens.supportsHlg10
            )
            val completed = latch.await(12, TimeUnit.SECONDS)
            Log.i("VoceProof1", "completed=$completed frames=${encodedFrames.get()} err=${errorRef.get()} header=$firstHeaderSummary fileBytes=${outApv.length()}")
        } finally {
            camCtrl.stop()
            encoder.releaseAll()
            runCatching { dos.flush(); dos.close() }
        }

        val sorted = sizes.sorted()
        val p50 = if (sorted.isNotEmpty()) sorted[sorted.size / 2] else 0
        val p95 = if (sorted.isNotEmpty()) sorted[(sorted.size * 95 / 100).coerceAtMost(sorted.lastIndex)] else 0

        capJson.put(
            "proof1Studio60",
            JSONObject().apply {
                put("lensId", backLens.cameraId)
                put("timestampSource", backLens.timestampSource)
                put("codecName", preferred!!.codecName)
                put("encodedFrames", encodedFrames.get())
                put("auSizeP50Bytes", p50)
                put("auSizeP95Bytes", p95)
                put("firstHeader", firstHeaderSummary)
                put("outputFileBytes", outApv.length())
                put("error", errorRef.get() ?: JSONObject.NULL)
            }
        )

        val jsonFile = File(ctx.filesDir, "capacita-video.json")
        jsonFile.writeText(capJson.toString(2))
        Log.i("VoceProof1", "Saved sanitized capability JSON: ${jsonFile.absolutePath}")

        assertTrue("Errore Prova #1: ${errorRef.get()}", errorRef.get() == null)
        assertTrue("Troppi pochi frame APV codificati: ${encodedFrames.get()}", encodedFrames.get() >= 15)
    }
}
