// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.ui

import android.util.Size
import android.view.HapticFeedbackConstants
import androidx.camera.core.Camera
import androidx.camera.core.CameraSelector
import androidx.camera.core.FocusMeteringAction
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.google.zxing.BarcodeFormat
import com.google.zxing.BinaryBitmap
import com.google.zxing.DecodeHintType
import com.google.zxing.MultiFormatReader
import com.google.zxing.PlanarYUVLuminanceSource
import com.google.zxing.common.GlobalHistogramBinarizer
import com.google.zxing.common.HybridBinarizer
import com.voce.mic.design.VoceColorTokens
import com.voce.mic.design.VocePixelButton
import com.voce.mic.design.VocePixelLogo
import com.voce.mic.design.VocePixelPanel
import java.util.concurrent.Executors

/**
 * Scanner QR rosso 8-bit:
 * - Copia sicura riga per riga del piano Y (rispetta rowStride/pixelStride, zero IllegalArgumentException).
 * - Doppio binarizer ZXing (HybridBinarizer + GlobalHistogramBinarizer fallback).
 * - Mirino pixel rosso, torcia, tap-to-focus, feedback aptico e rilascio pulito CameraX.
 * - Inserimento URI manuale secondario espandibile.
 */
@Composable
fun QrScannerScreen(
    cameraGranted: Boolean,
    onRequestCamera: () -> Unit,
    onQrDecoded: (String) -> Unit,
    onCancel: () -> Unit,
) {
    val context = LocalContext.current
    val view = LocalView.current
    val lifecycleOwner = LocalLifecycleOwner.current

    var manualUri by remember { mutableStateOf("") }
    var showManual by remember { mutableStateOf(false) }
    var decodedOnce by remember { mutableStateOf(false) }
    var torchOn by remember { mutableStateOf(false) }
    var activeCamera by remember { mutableStateOf<Camera?>(null) }
    var statusText by remember { mutableStateOf("Inquadra il QR mostrato su Voce Windows.") }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(VoceColorTokens.Fondo)
            .statusBarsPadding()
            .navigationBarsPadding()
            .padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        // Testata
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            VocePixelLogo()
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = "SCANSIONA QR PC",
                    color = VoceColorTokens.TestoAvorio,
                    fontSize = 18.sp,
                    fontWeight = FontWeight.Bold,
                    fontFamily = FontFamily.Monospace,
                    letterSpacing = 1.sp,
                )
                Text(
                    text = statusText,
                    color = VoceColorTokens.TestoSecondario,
                    fontSize = 12.sp,
                    fontFamily = FontFamily.Monospace,
                )
            }
        }

        if (cameraGranted) {
            val executor = remember { Executors.newSingleThreadExecutor() }
            var cameraProviderRef by remember { mutableStateOf<ProcessCameraProvider?>(null) }
            DisposableEffect(Unit) {
                onDispose {
                    runCatching { cameraProviderRef?.unbindAll() }
                    executor.shutdown()
                }
            }

            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .weight(1f)
                    .background(VoceColorTokens.NeroVideo)
                    .border(2.dp, VoceColorTokens.RossoAttivo),
            ) {
                AndroidView(
                    modifier = Modifier
                        .fillMaxSize()
                        .pointerInput(activeCamera) {
                            detectTapGestures { offset ->
                                val cam = activeCamera ?: return@detectTapGestures
                                val factory = androidx.camera.core.SurfaceOrientedMeteringPointFactory(
                                    size.width.toFloat(),
                                    size.height.toFloat(),
                                )
                                val point = factory.createPoint(offset.x, offset.y)
                                val action = FocusMeteringAction.Builder(point).build()
                                runCatching { cam.cameraControl.startFocusAndMetering(action) }
                            }
                        },
                    factory = { ctx ->
                        val previewView = PreviewView(ctx).apply {
                            scaleType = PreviewView.ScaleType.FILL_CENTER
                        }
                        val future = ProcessCameraProvider.getInstance(ctx)
                        future.addListener({
                            val provider = future.get()
                            cameraProviderRef = provider
                            val preview = Preview.Builder().build().also {
                                it.surfaceProvider = previewView.surfaceProvider
                            }
                            val reader = MultiFormatReader().apply {
                                setHints(
                                    mapOf(
                                        DecodeHintType.POSSIBLE_FORMATS to listOf(BarcodeFormat.QR_CODE),
                                        DecodeHintType.TRY_HARDER to true,
                                    ),
                                )
                            }
                            val analysis = ImageAnalysis.Builder()
                                .setTargetResolution(Size(1280, 720))
                                .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                                .build()

                            analysis.setAnalyzer(executor) { img ->
                                try {
                                    if (!decodedOnce) {
                                        val decoded = decodeQrFromYPlane(img, reader)
                                        if (decoded != null && decoded.startsWith("voce://")) {
                                            decodedOnce = true
                                            ContextCompat.getMainExecutor(ctx).execute {
                                                view.performHapticFeedback(HapticFeedbackConstants.CONFIRM)
                                                statusText = "QR riconosciuto! Connessione in corso..."
                                                onQrDecoded(decoded)
                                            }
                                        }
                                    }
                                } finally {
                                    img.close()
                                }
                            }

                            runCatching {
                                provider.unbindAll()
                                val cam = provider.bindToLifecycle(
                                    lifecycleOwner,
                                    CameraSelector.DEFAULT_BACK_CAMERA,
                                    preview,
                                    analysis,
                                )
                                activeCamera = cam
                            }.onFailure { err ->
                                statusText = "Errore apertura fotocamera: ${err.message}"
                            }
                        }, ContextCompat.getMainExecutor(ctx))
                        previewView
                    },
                )

                // Mirino pixel rosso
                Canvas(modifier = Modifier.fillMaxSize()) {
                    val boxSize = minOf(size.width, size.height) * 0.64f
                    val left = (size.width - boxSize) / 2f
                    val top = (size.height - boxSize) / 2f
                    val right = left + boxSize
                    val bottom = top + boxSize
                    val corner = 28.dp.toPx()
                    val stroke = 4.dp.toPx()
                    val c = VoceColorTokens.RossoAttivo

                    // 4 angoli ortogonali
                    drawLine(c, Offset(left, top), Offset(left + corner, top), stroke)
                    drawLine(c, Offset(left, top), Offset(left, top + corner), stroke)
                    drawLine(c, Offset(right, top), Offset(right - corner, top), stroke)
                    drawLine(c, Offset(right, top), Offset(right, top + corner), stroke)
                    drawLine(c, Offset(left, bottom), Offset(left + corner, bottom), stroke)
                    drawLine(c, Offset(left, bottom), Offset(left, bottom - corner), stroke)
                    drawLine(c, Offset(right, bottom), Offset(right - corner, bottom), stroke)
                    drawLine(c, Offset(right, bottom), Offset(right, bottom - corner), stroke)
                }

                // Info in basso sul viewfinder
                Text(
                    text = "TOCCA PER MESSA A FUOCO · NO AUDIO",
                    color = VoceColorTokens.TestoAvorio,
                    fontSize = 10.sp,
                    fontFamily = FontFamily.Monospace,
                    modifier = Modifier
                        .align(Alignment.BottomCenter)
                        .background(VoceColorTokens.Fondo.copy(alpha = 0.78f))
                        .padding(horizontal = 10.dp, vertical = 4.dp),
                )
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                VocePixelButton(
                    text = if (torchOn) "Torcia OFF" else "Torcia ON",
                    isPrimary = torchOn,
                    onClick = {
                        val next = !torchOn
                        torchOn = next
                        runCatching { activeCamera?.cameraControl?.enableTorch(next) }
                    },
                    modifier = Modifier.weight(1f),
                )
                VocePixelButton(
                    text = "Annulla",
                    isPrimary = false,
                    onClick = onCancel,
                    modifier = Modifier.weight(1f),
                )
            }
        } else {
            VocePixelPanel(modifier = Modifier.fillMaxWidth()) {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text(
                        text = "PERMESSO FOTOCAMERA NECESSARIO",
                        color = VoceColorTokens.Attenzione,
                        fontWeight = FontWeight.Bold,
                        fontFamily = FontFamily.Monospace,
                    )
                    Text(
                        text = "Concedi l'accesso alla fotocamera per scansionare il QR di Voce sul monitor del PC. Nessun audio viene registrato.",
                        color = VoceColorTokens.TestoAvorio,
                        fontSize = 13.sp,
                    )
                    VocePixelButton(
                        text = "Consenti fotocamera",
                        onClick = onRequestCamera,
                        modifier = Modifier.fillMaxWidth(),
                    )
                }
            }
            Spacer(Modifier.weight(1f))
            VocePixelButton(
                text = "Annulla",
                isPrimary = false,
                onClick = onCancel,
                modifier = Modifier.fillMaxWidth(),
            )
        }

        // Connessione manuale secondaria
        TextButton(
            onClick = { showManual = !showManual },
            modifier = Modifier
                .align(Alignment.CenterHorizontally)
                .heightIn(min = 40.dp),
        ) {
            Text(
                text = if (showManual) "NASCONDI CONNESSIONE MANUALE" else "CONNESSIONE MANUALE (URI)",
                color = VoceColorTokens.TestoSecondario,
                fontSize = 11.sp,
                fontFamily = FontFamily.Monospace,
            )
        }

        if (showManual) {
            Column(
                modifier = Modifier.fillMaxWidth(),
                verticalArrangement = Arrangement.spacedBy(8.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                OutlinedTextField(
                    value = manualUri,
                    onValueChange = { manualUri = it },
                    label = { Text("voce://v2?...", color = VoceColorTokens.TestoSecondario) },
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(
                        capitalization = KeyboardCapitalization.None,
                        autoCorrectEnabled = false,
                        keyboardType = KeyboardType.Uri,
                        imeAction = ImeAction.Done,
                    ),
                    colors = OutlinedTextFieldDefaults.colors(
                        focusedTextColor = VoceColorTokens.TestoAvorio,
                        unfocusedTextColor = VoceColorTokens.TestoAvorio,
                        focusedBorderColor = VoceColorTokens.RossoAttivo,
                        unfocusedBorderColor = VoceColorTokens.BordoSecondario,
                    ),
                    modifier = Modifier.fillMaxWidth(),
                )
                VocePixelButton(
                    text = "Usa",
                    enabled = manualUri.isNotBlank(),
                    onClick = { if (manualUri.isNotBlank()) onQrDecoded(manualUri.trim()) },
                    modifier = Modifier.fillMaxWidth().height(52.dp),
                )
            }
        }
    }
}

/**
 * Copia sicura del piano Y rispettando rowStride e pixelStride (evita BufferUnderflow e
 * IllegalArgumentException su CameraX YUV_420_888).
 */
private fun decodeQrFromYPlane(img: ImageProxy, reader: MultiFormatReader): String? {
    val plane = img.planes[0]
    val buf = plane.buffer
    val w = img.width
    val h = img.height
    val rowStride = plane.rowStride
    val pixelStride = plane.pixelStride

    val yBytes = ByteArray(w * h)
    val pos = buf.position()
    val lim = buf.limit()
    var dst = 0
    for (row in 0 until h) {
        val rowStart = pos + row * rowStride
        if (pixelStride == 1) {
            val avail = (lim - rowStart).coerceAtLeast(0)
            val toCopy = minOf(w, avail)
            if (toCopy <= 0) break
            buf.position(rowStart)
            buf.get(yBytes, dst, toCopy)
            dst += w
        } else {
            for (col in 0 until w) {
                val idx = rowStart + col * pixelStride
                if (idx >= lim) break
                yBytes[dst++] = buf.get(idx)
            }
        }
    }
    buf.position(pos)

    val src = PlanarYUVLuminanceSource(yBytes, w, h, 0, 0, w, h, false)
    val hybrid = BinaryBitmap(HybridBinarizer(src))
    val res1 = runCatching { reader.decodeWithState(hybrid) }.getOrNull()
    reader.reset()
    if (res1 != null) return res1.text

    val hist = BinaryBitmap(GlobalHistogramBinarizer(src))
    val res2 = runCatching { reader.decodeWithState(hist) }.getOrNull()
    reader.reset()
    return res2?.text
}
