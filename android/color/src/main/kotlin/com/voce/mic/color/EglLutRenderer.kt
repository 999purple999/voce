// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

package com.voce.mic.color

import android.opengl.EGL14
import android.opengl.EGLConfig
import android.opengl.EGLContext
import android.opengl.EGLDisplay
import android.opengl.EGLExt
import android.opengl.EGLSurface
import android.opengl.GLES30
import android.opengl.Matrix
import android.view.Surface
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.FloatBuffer
import kotlin.math.pow

/**
 * Renderer OpenGL ES 3.0 con LUT 3D (GL_TEXTURE_3D) in precisione highp float per grading pre-encoder:
 * - Conversione opzionale HLG BT.2020 -> Rec.709 prima della LUT.
 * - Rispetto esplicito del dominio LUT (uDomainMin / uDomainMax).
 * - Dithering ordinato Bayer 2x2 (±0.5/255) prima della quantizzazione a 8 bit per ridurre il banding.
 * - Uniform location memorizzate in cache all'inizializzazione (zero overhead per frame).
 */
class EglLutRenderer(
    private val outputSurface: Surface,
    private val width: Int,
    private val height: Int,
) : AutoCloseable {
    private var eglDisplay: EGLDisplay = EGL14.EGL_NO_DISPLAY
    private var eglContext: EGLContext = EGL14.EGL_NO_CONTEXT
    private var eglSurface: EGLSurface = EGL14.EGL_NO_SURFACE
    private var program = 0
    private var lutTexId = 0
    private var initialized = false

    private var uExpLoc = -1
    private var uSatLoc = -1
    private var uIntLoc = -1
    private var uBypassLoc = -1
    private var uInputHlgLoc = -1
    private var uApplyDitherLoc = -1
    private var uDomainMinLoc = -1
    private var uDomainMaxLoc = -1
    private var uSrcTexLoc = -1
    private var uLutTexLoc = -1
    private var uTexMatrixLoc = -1
    private val identityMatrix = FloatArray(16).apply { Matrix.setIdentityM(this, 0) }

    @Volatile
    var domainMin: FloatArray = floatArrayOf(0f, 0f, 0f)

    @Volatile
    var domainMax: FloatArray = floatArrayOf(1f, 1f, 1f)

    @Volatile
    var inputIsHlg: Boolean = false

    @Volatile
    var applyDither: Boolean = true

    @Volatile
    var config: ColorGradeConfig = ColorGradeConfig()

    private val quadVertices: FloatBuffer = ByteBuffer.allocateDirect(4 * 4 * 4)
        .order(ByteOrder.nativeOrder())
        .asFloatBuffer()
        .apply {
            put(
                floatArrayOf(
                    -1f, -1f, 0f, 0f,
                    1f, -1f, 1f, 0f,
                    -1f, 1f, 0f, 1f,
                    1f, 1f, 1f, 1f,
                ),
            )
            position(0)
        }

    fun initialize(): Boolean {
        if (initialized) return true
        val display = EGL14.eglGetDisplay(EGL14.EGL_DEFAULT_DISPLAY)
        if (display == EGL14.EGL_NO_DISPLAY) return false
        val version = IntArray(2)
        if (!EGL14.eglInitialize(display, version, 0, version, 1)) return false

        val attribsRecordable = intArrayOf(
            EGL14.EGL_RED_SIZE, 8,
            EGL14.EGL_GREEN_SIZE, 8,
            EGL14.EGL_BLUE_SIZE, 8,
            EGL14.EGL_ALPHA_SIZE, 8,
            EGL14.EGL_RENDERABLE_TYPE, 0x0040, // EGL_OPENGL_ES3_BIT_KHR
            EGL14.EGL_SURFACE_TYPE, EGL14.EGL_WINDOW_BIT,
            0x3142, 1, // EGL_RECORDABLE_ANDROID
            EGL14.EGL_NONE,
        )
        val attribsFallback = intArrayOf(
            EGL14.EGL_RED_SIZE, 8,
            EGL14.EGL_GREEN_SIZE, 8,
            EGL14.EGL_BLUE_SIZE, 8,
            EGL14.EGL_ALPHA_SIZE, 8,
            EGL14.EGL_RENDERABLE_TYPE, 0x0040, // EGL_OPENGL_ES3_BIT_KHR
            EGL14.EGL_SURFACE_TYPE, EGL14.EGL_WINDOW_BIT,
            EGL14.EGL_NONE,
        )
        val configs = arrayOfNulls<EGLConfig>(1)
        val numConfigs = IntArray(1)
        if (!EGL14.eglChooseConfig(display, attribsRecordable, 0, configs, 0, 1, numConfigs, 0) || numConfigs[0] == null) {
            if (!EGL14.eglChooseConfig(display, attribsFallback, 0, configs, 0, 1, numConfigs, 0) || numConfigs[0] == null) {
                return false
            }
        }
        val ctxAttribs = intArrayOf(EGL14.EGL_CONTEXT_CLIENT_VERSION, 3, EGL14.EGL_NONE)
        val context = EGL14.eglCreateContext(display, configs[0], EGL14.EGL_NO_CONTEXT, ctxAttribs, 0)
        if (context == EGL14.EGL_NO_CONTEXT) return false

        val surfAttribs = intArrayOf(EGL14.EGL_NONE)
        val surface = EGL14.eglCreateWindowSurface(display, configs[0], outputSurface, surfAttribs, 0)
        if (surface == EGL14.EGL_NO_SURFACE) return false

        if (!EGL14.eglMakeCurrent(display, surface, surface, context)) return false
        eglDisplay = display
        eglContext = context
        eglSurface = surface

        program = buildProgram(VERTEX_SHADER, FRAGMENT_SHADER)
        if (program == 0) return false

        uExpLoc = GLES30.glGetUniformLocation(program, "uExposureGain")
        uSatLoc = GLES30.glGetUniformLocation(program, "uSaturation")
        uIntLoc = GLES30.glGetUniformLocation(program, "uLutIntensity")
        uBypassLoc = GLES30.glGetUniformLocation(program, "uBypass")
        uInputHlgLoc = GLES30.glGetUniformLocation(program, "uInputIsHlg")
        uApplyDitherLoc = GLES30.glGetUniformLocation(program, "uApplyDither")
        uDomainMinLoc = GLES30.glGetUniformLocation(program, "uDomainMin")
        uDomainMaxLoc = GLES30.glGetUniformLocation(program, "uDomainMax")
        uSrcTexLoc = GLES30.glGetUniformLocation(program, "uSrcTex")
        uLutTexLoc = GLES30.glGetUniformLocation(program, "uLutTex")
        uTexMatrixLoc = GLES30.glGetUniformLocation(program, "uTexMatrix")

        uploadLut(CubeLut3D.createIdentity(17))
        initialized = true
        return true
    }

    fun createExternalOesTexture(): Int {
        val ids = IntArray(1)
        GLES30.glGenTextures(1, ids, 0)
        val texId = ids[0]
        GLES30.glBindTexture(0x8D65, texId) // GL_TEXTURE_EXTERNAL_OES
        GLES30.glTexParameteri(0x8D65, GLES30.GL_TEXTURE_MIN_FILTER, GLES30.GL_LINEAR)
        GLES30.glTexParameteri(0x8D65, GLES30.GL_TEXTURE_MAG_FILTER, GLES30.GL_LINEAR)
        GLES30.glTexParameteri(0x8D65, GLES30.GL_TEXTURE_WRAP_S, GLES30.GL_CLAMP_TO_EDGE)
        GLES30.glTexParameteri(0x8D65, GLES30.GL_TEXTURE_WRAP_T, GLES30.GL_CLAMP_TO_EDGE)
        return texId
    }

    fun uploadLut(lut: CubeLut3D) {
        domainMin = lut.domainMin.copyOf(3)
        domainMax = lut.domainMax.copyOf(3)
        if (lutTexId == 0) {
            val ids = IntArray(1)
            GLES30.glGenTextures(1, ids, 0)
            lutTexId = ids[0]
        }
        GLES30.glBindTexture(GLES30.GL_TEXTURE_3D, lutTexId)
        GLES30.glTexParameteri(GLES30.GL_TEXTURE_3D, GLES30.GL_TEXTURE_MIN_FILTER, GLES30.GL_LINEAR)
        GLES30.glTexParameteri(GLES30.GL_TEXTURE_3D, GLES30.GL_TEXTURE_MAG_FILTER, GLES30.GL_LINEAR)
        GLES30.glTexParameteri(GLES30.GL_TEXTURE_3D, GLES30.GL_TEXTURE_WRAP_S, GLES30.GL_CLAMP_TO_EDGE)
        GLES30.glTexParameteri(GLES30.GL_TEXTURE_3D, GLES30.GL_TEXTURE_WRAP_T, GLES30.GL_CLAMP_TO_EDGE)
        GLES30.glTexParameteri(GLES30.GL_TEXTURE_3D, GLES30.GL_TEXTURE_WRAP_R, GLES30.GL_CLAMP_TO_EDGE)

        val buf = ByteBuffer.allocateDirect(lut.rgbData.size * 4)
            .order(ByteOrder.nativeOrder())
            .asFloatBuffer()
            .apply {
                put(lut.rgbData)
                position(0)
            }
        GLES30.glTexImage3D(
            GLES30.GL_TEXTURE_3D,
            0,
            GLES30.GL_RGB16F,
            lut.size,
            lut.size,
            lut.size,
            0,
            GLES30.GL_RGB,
            GLES30.GL_FLOAT,
            buf,
        )
    }

    fun renderFrame(oesTextureId: Int, texMatrix: FloatArray? = null, presentationTimeNs: Long = 0L) {
        if (!initialized) return
        val cfg = config
        GLES30.glViewport(0, 0, width, height)
        GLES30.glUseProgram(program)

        GLES30.glUniformMatrix4fv(uTexMatrixLoc, 1, false, texMatrix ?: identityMatrix, 0)
        GLES30.glUniform1f(uExpLoc, 2f.pow(cfg.exposureEv))
        GLES30.glUniform1f(uSatLoc, cfg.saturation)
        GLES30.glUniform1f(uIntLoc, cfg.intensity.coerceIn(0f, 1f))
        GLES30.glUniform1i(uBypassLoc, if (cfg.bypass) 1 else 0)
        GLES30.glUniform1i(uInputHlgLoc, if (inputIsHlg) 1 else 0)
        GLES30.glUniform1i(uApplyDitherLoc, if (applyDither) 1 else 0)
        GLES30.glUniform3f(uDomainMinLoc, domainMin[0], domainMin[1], domainMin[2])
        GLES30.glUniform3f(uDomainMaxLoc, domainMax[0], domainMax[1], domainMax[2])

        GLES30.glActiveTexture(GLES30.GL_TEXTURE0)
        GLES30.glBindTexture(0x8D65, oesTextureId) // GL_TEXTURE_EXTERNAL_OES
        GLES30.glUniform1i(uSrcTexLoc, 0)

        GLES30.glActiveTexture(GLES30.GL_TEXTURE1)
        GLES30.glBindTexture(GLES30.GL_TEXTURE_3D, lutTexId)
        GLES30.glUniform1i(uLutTexLoc, 1)

        quadVertices.position(0)
        GLES30.glEnableVertexAttribArray(0)
        GLES30.glVertexAttribPointer(0, 2, GLES30.GL_FLOAT, false, 16, quadVertices)
        quadVertices.position(2)
        GLES30.glEnableVertexAttribArray(1)
        GLES30.glVertexAttribPointer(1, 2, GLES30.GL_FLOAT, false, 16, quadVertices)

        GLES30.glDrawArrays(GLES30.GL_TRIANGLE_STRIP, 0, 4)
        if (presentationTimeNs > 0L) {
            EGLExt.eglPresentationTimeANDROID(eglDisplay, eglSurface, presentationTimeNs)
        }
        EGL14.eglSwapBuffers(eglDisplay, eglSurface)
    }

    override fun close() {
        if (lutTexId != 0) {
            GLES30.glDeleteTextures(1, intArrayOf(lutTexId), 0)
            lutTexId = 0
        }
        if (program != 0) {
            GLES30.glDeleteProgram(program)
            program = 0
        }
        if (eglDisplay != EGL14.EGL_NO_DISPLAY) {
            EGL14.eglMakeCurrent(eglDisplay, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_CONTEXT)
            if (eglSurface != EGL14.EGL_NO_SURFACE) EGL14.eglDestroySurface(eglDisplay, eglSurface)
            if (eglContext != EGL14.EGL_NO_CONTEXT) EGL14.eglDestroyContext(eglDisplay, eglContext)
            EGL14.eglTerminate(eglDisplay)
        }
        eglDisplay = EGL14.EGL_NO_DISPLAY
        eglContext = EGL14.EGL_NO_CONTEXT
        eglSurface = EGL14.EGL_NO_SURFACE
        initialized = false
    }

    private fun buildProgram(vsSrc: String, fsSrc: String): Int {
        val vs = compileShader(GLES30.GL_VERTEX_SHADER, vsSrc)
        val fs = compileShader(GLES30.GL_FRAGMENT_SHADER, fsSrc)
        if (vs == 0 || fs == 0) return 0
        val prog = GLES30.glCreateProgram()
        GLES30.glAttachShader(prog, vs)
        GLES30.glAttachShader(prog, fs)
        GLES30.glLinkProgram(prog)
        val status = IntArray(1)
        GLES30.glGetProgramiv(prog, GLES30.GL_LINK_STATUS, status, 0)
        GLES30.glDeleteShader(vs)
        GLES30.glDeleteShader(fs)
        return if (status[0] == GLES30.GL_TRUE) prog else 0
    }

    private fun compileShader(type: Int, src: String): Int {
        val s = GLES30.glCreateShader(type)
        GLES30.glShaderSource(s, src)
        GLES30.glCompileShader(s)
        val status = IntArray(1)
        GLES30.glGetShaderiv(s, GLES30.GL_COMPILE_STATUS, status, 0)
        return if (status[0] == GLES30.GL_TRUE) s else 0
    }

    companion object {
        private const val VERTEX_SHADER = """#version 300 es
layout(location = 0) in vec2 aPos;
layout(location = 1) in vec2 aUv;
uniform mat4 uTexMatrix;
out vec2 vUv;
void main() {
    vUv = (uTexMatrix * vec4(aUv, 0.0, 1.0)).xy;
    gl_Position = vec4(aPos, 0.0, 1.0);
}
"""
        private const val FRAGMENT_SHADER = """#version 300 es
#extension GL_OES_EGL_image_external_essl3 : require
precision highp float;
in vec2 vUv;
out vec4 fragColor;
uniform samplerExternalOES uSrcTex;
uniform highp sampler3D uLutTex;
uniform float uExposureGain;
uniform float uSaturation;
uniform float uLutIntensity;
uniform int uBypass;
uniform int uInputIsHlg;
uniform int uApplyDither;
uniform vec3 uDomainMin;
uniform vec3 uDomainMax;

float hlgInvOetf(float e) {
    return (e <= 0.5) ? (e * e) / 3.0 : (exp((e - 0.55991073) / 0.17883277) + 0.28466892) / 12.0;
}

float toneMapSoft(float v) {
    if (v <= 0.0) return 0.0;
    float x = v * 1.6;
    return x / (1.0 + 0.6 * x);
}

float bt709Oetf(float l) {
    float v = clamp(l, 0.0, 1.0);
    return (v < 0.018) ? 4.5 * v : 1.099 * pow(v, 0.45) - 0.099;
}

void main() {
    vec3 rgb = clamp(texture(uSrcTex, vUv).rgb, 0.0, 1.0);
    if (uInputIsHlg != 0) {
        vec3 lin = vec3(hlgInvOetf(rgb.r), hlgInvOetf(rgb.g), hlgInvOetf(rgb.b));
        float r709 = 1.6605 * lin.r - 0.5876 * lin.g - 0.0728 * lin.b;
        float g709 = -0.1246 * lin.r + 1.1329 * lin.g - 0.0083 * lin.b;
        float b709 = -0.0182 * lin.r - 0.1006 * lin.g + 1.1187 * lin.b;
        rgb = vec3(bt709Oetf(toneMapSoft(r709)), bt709Oetf(toneMapSoft(g709)), bt709Oetf(toneMapSoft(b709)));
    }
    if (uBypass == 0) {
        rgb = clamp(rgb * uExposureGain, 0.0, 1.0);
        float lum = dot(rgb, vec3(0.2126, 0.7152, 0.0722));
        rgb = clamp(mix(vec3(lum), rgb, uSaturation), 0.0, 1.0);
        vec3 lutUv = clamp((rgb - uDomainMin) / max(uDomainMax - uDomainMin, vec3(1e-6)), 0.0, 1.0);
        vec3 graded = texture(uLutTex, lutUv).rgb;
        rgb = clamp(mix(rgb, graded, uLutIntensity), 0.0, 1.0);
    }
    if (uApplyDither != 0) {
        ivec2 p = ivec2(gl_FragCoord.xy) & ivec2(1, 1);
        float bayer = (p.x == 0 && p.y == 0) ? -0.375 :
                      (p.x == 1 && p.y == 0) ? 0.125 :
                      (p.x == 0 && p.y == 1) ? 0.375 : -0.125;
        rgb = clamp(rgb + bayer / 255.0, 0.0, 1.0);
    }
    fragColor = vec4(rgb, 1.0);
}
"""
    }
}
