// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voce.Color;

/// <summary>
/// Pipeline colore GPU Direct3D11 in precisione FP16/FP32 (R32G32B32A32_Float) o BGRA8 (R8G8B8A8_UNorm)
/// con interpolazione tetraedrica LUT 3D 65^3 su Texture3D e scambio atomico tra frame (Sezione D/E).
/// Le risorse GPU (texture sorgente/destinazione/staging, SRV/UAV, costanti) sono riusate per risoluzione:
/// il percorso ProcessBgraFrame non alloca memoria gestita per frame e fa un solo readback a 8 bit (4 byte/pixel).
/// </summary>
public sealed class GpuColorPipeline : IDisposable
{
    private const string HlslSource = @"
cbuffer GradeCB : register(b0)
{
    float4 DomainMin;
    float4 DomainMax;
    float LutSize;
    float LutIntensity;
    float ExposureGain;
    float Saturation;
    uint Bypass;
    uint SrcBgra;
    uint DstBgra;
    uint P010Flags; // bit0 = HLG BT.2020 input, bit1 = full range, bit2 = BT.601 matrix
};

Texture2D<float4> SrcTex : register(t0);
Texture3D<float4> LutTex : register(t1);
Texture2D<uint> YTex : register(t3);
Texture2D<uint2> UvTex : register(t4);
RWTexture2D<float4> DstTex : register(u0);

float3 FetchLut(int3 p)
{
    return LutTex.Load(int4(p, 0)).rgb;
}

float3 EvalTetrahedral(float3 rgb)
{
    float3 norm = saturate((rgb - DomainMin.rgb) / max(DomainMax.rgb - DomainMin.rgb, float3(1e-6, 1e-6, 1e-6)));
    int maxIdx = (int)LutSize - 1;
    float3 scaled = norm * (float)maxIdx;
    int3 i0 = clamp((int3)floor(scaled), int3(0,0,0), int3(maxIdx, maxIdx, maxIdx));
    int3 i1 = min(i0 + int3(1,1,1), int3(maxIdx, maxIdx, maxIdx));
    float3 f = scaled - (float3)i0;

    float3 c000 = FetchLut(int3(i0.x, i0.y, i0.z));
    float3 c111 = FetchLut(int3(i1.x, i1.y, i1.z));

    if (f.x >= f.y)
    {
        if (f.y >= f.z)
        {
            float3 c100 = FetchLut(int3(i1.x, i0.y, i0.z));
            float3 c110 = FetchLut(int3(i1.x, i1.y, i0.z));
            return c000 + f.x * (c100 - c000) + f.y * (c110 - c100) + f.z * (c111 - c110);
        }
        else if (f.x >= f.z)
        {
            float3 c100 = FetchLut(int3(i1.x, i0.y, i0.z));
            float3 c101 = FetchLut(int3(i1.x, i0.y, i1.z));
            return c000 + f.x * (c100 - c000) + f.z * (c101 - c100) + f.y * (c111 - c101);
        }
        else
        {
            float3 c001 = FetchLut(int3(i0.x, i0.y, i1.z));
            float3 c101 = FetchLut(int3(i1.x, i0.y, i1.z));
            return c000 + f.z * (c001 - c000) + f.x * (c101 - c001) + f.y * (c111 - c101);
        }
    }
    else
    {
        if (f.z >= f.y)
        {
            float3 c001 = FetchLut(int3(i0.x, i0.y, i1.z));
            float3 c011 = FetchLut(int3(i0.x, i1.y, i1.z));
            return c000 + f.z * (c001 - c000) + f.y * (c011 - c001) + f.x * (c111 - c011);
        }
        else if (f.z >= f.x)
        {
            float3 c010 = FetchLut(int3(i0.x, i1.y, i0.z));
            float3 c011 = FetchLut(int3(i0.x, i1.y, i1.z));
            return c000 + f.y * (c010 - c000) + f.z * (c011 - c010) + f.x * (c111 - c011);
        }
        else
        {
            float3 c010 = FetchLut(int3(i0.x, i1.y, i0.z));
            float3 c110 = FetchLut(int3(i1.x, i1.y, i0.z));
            return c000 + f.y * (c010 - c000) + f.x * (c110 - c010) + f.z * (c111 - c110);
        }
    }
}

float3 ApplyGrade(float3 tech)
{
    tech = saturate(tech * ExposureGain);
    float lum = dot(tech, float3(0.2126, 0.7152, 0.0722));
    tech = saturate(lerp(lum.xxx, tech, Saturation));

    float3 outRgb = tech;
    if (Bypass == 0 && LutIntensity > 0.0)
    {
        float3 graded = EvalTetrahedral(tech);
        outRgb = saturate(lerp(tech, graded, saturate(LutIntensity)));
    }
    return outRgb;
}

float HlgInvOetf(float e)
{
    if (e <= 0.5) return (e * e) / 3.0;
    return (exp((e - 0.55991073) / 0.17883277) + 0.28466892) / 12.0;
}

float ToneMapSoft(float v)
{
    if (v <= 0.0) return 0.0;
    float x = v * 1.6;
    return x / (1.0 + 0.6 * x);
}

float Bt709Oetf(float l)
{
    float v = saturate(l);
    return v < 0.018 ? 4.5 * v : 1.099 * pow(v, 0.45) - 0.099;
}

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    uint w, h;
    DstTex.GetDimensions(w, h);
    if (id.x >= w || id.y >= h) return;

    float4 src = SrcTex.Load(int3(id.xy, 0));
    float3 tech = SrcBgra != 0 ? src.bgr : src.rgb;
    tech = ApplyGrade(saturate(tech));
    float3 encoded = DstBgra != 0 ? tech.bgr : tech;
    DstTex[id.xy] = float4(encoded, 1.0);
}

// Ingresso P010/P016 10 bit MSB-aligned (nessun downshift a 8 bit prima del grading):
// YTex = R16_UINT (w x h), UvTex = R16G16_UINT (w/2 x h/2, U nel canale r, V nel canale g).
[numthreads(8, 8, 1)]
void CSMainP010(uint3 id : SV_DispatchThreadID)
{
    uint w, h;
    DstTex.GetDimensions(w, h);
    if (id.x >= w || id.y >= h) return;

    float yRaw = (float)YTex.Load(int3(id.xy, 0));
    uint2 uvRaw = UvTex.Load(int3(id.x >> 1, id.y >> 1, 0));
    float yc = yRaw * (1.0 / 64.0);
    float u = (float)uvRaw.x * (1.0 / 64.0);
    float v = (float)uvRaw.y * (1.0 / 64.0);

    bool hlg = (P010Flags & 1u) != 0u;
    bool full = (P010Flags & 2u) != 0u;
    bool bt601 = (P010Flags & 4u) != 0u;

    float3 rgb;
    if (hlg)
    {
        float yN = saturate((yc - 64.0) / 876.0);
        float cb = (u - 512.0) / 896.0;
        float cr = (v - 512.0) / 896.0;
        float3 hlgRgb = saturate(float3(
            yN + 1.4746 * cr,
            yN - 0.16455 * cb - 0.57135 * cr,
            yN + 1.8814 * cb));
        float3 lin = float3(HlgInvOetf(hlgRgb.r), HlgInvOetf(hlgRgb.g), HlgInvOetf(hlgRgb.b));
        float r709 = 1.6605 * lin.r - 0.5876 * lin.g - 0.0728 * lin.b;
        float g709 = -0.1246 * lin.r + 1.1329 * lin.g - 0.0083 * lin.b;
        float b709 = -0.0182 * lin.r - 0.1006 * lin.g + 1.1187 * lin.b;
        rgb = float3(
            Bt709Oetf(ToneMapSoft(r709)),
            Bt709Oetf(ToneMapSoft(g709)),
            Bt709Oetf(ToneMapSoft(b709)));
    }
    else
    {
        float yOff = full ? 0.0 : 64.0;
        float ySpan = full ? 1023.0 : 876.0;
        float cSpan = full ? 1023.0 : 896.0;
        float yy = (yc - yOff) / ySpan;
        float cb = (u - 512.0) / cSpan;
        float cr = (v - 512.0) / cSpan;
        float kr = bt601 ? 0.299 : 0.2126;
        float kb = bt601 ? 0.114 : 0.0722;
        float kg = 1.0 - kr - kb;
        float r = yy + 2.0 * (1.0 - kr) * cr;
        float b = yy + 2.0 * (1.0 - kb) * cb;
        float g = (yy - kr * r - kb * b) / kg;
        rgb = saturate(float3(r, g, b));
    }
    float3 outRgb = ApplyGrade(rgb);
    DstTex[id.xy] = float4(outRgb.bgr, 1.0);
}
";

    [StructLayout(LayoutKind.Sequential)]
    private struct GradeConstants
    {
        public Vector4 DomainMin;
        public Vector4 DomainMax;
        public float LutSize;
        public float LutIntensity;
        public float ExposureGain;
        public float Saturation;
        public uint Bypass;
        public uint SrcBgra;
        public uint DstBgra;
        public uint P010Flags;
    }

    /// <summary>
    /// Sorgenti P010/P016 10 bit MSB-aligned per il grading senza downshift preventivo:
    /// Y in texture R16_UINT (w x h), UV intrecciato in R16G16_UINT (w/2 x h/2).
    /// </summary>
    private sealed class P010SourceSet : IDisposable
    {
        public int Width;
        public int Height;
        public ID3D11Texture2D YTex = null!;
        public ID3D11ShaderResourceView YSrv = null!;
        public ID3D11Texture2D UvTex = null!;
        public ID3D11ShaderResourceView UvSrv = null!;

        public void Ensure(ID3D11Device device, int width, int height)
        {
            if (YTex is not null && Width == width && Height == height) return;
            Dispose();
            Width = width;
            Height = height;
            var yDesc = new Texture2DDescription(
                Format.R16_UInt, (uint)width, (uint)height, arraySize: 1, mipLevels: 1,
                bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Dynamic, cpuAccessFlags: CpuAccessFlags.Write);
            YTex = device.CreateTexture2D(yDesc);
            YSrv = device.CreateShaderResourceView(YTex);
            var uvDesc = new Texture2DDescription(
                Format.R16G16_UInt, (uint)(width / 2), (uint)(height / 2), arraySize: 1, mipLevels: 1,
                bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Dynamic, cpuAccessFlags: CpuAccessFlags.Write);
            UvTex = device.CreateTexture2D(uvDesc);
            UvSrv = device.CreateShaderResourceView(UvTex);
        }

        public void Dispose()
        {
            YSrv?.Dispose(); YSrv = null!;
            YTex?.Dispose(); YTex = null!;
            UvSrv?.Dispose(); UvSrv = null!;
            UvTex?.Dispose(); UvTex = null!;
            Width = 0;
            Height = 0;
        }
    }

    /// <summary>
    /// Set di risorse GPU riusabili per una data risoluzione e formato (float RGBA o BGRA8).
    /// La texture sorgente è Dynamic (Map WriteDiscard), la destinazione è Default+UAV, lo staging è Staging+Read.
    /// </summary>
    private sealed class SurfaceSet : IDisposable
    {
        public int Width;
        public int Height;
        public ID3D11Texture2D SrcTex = null!;
        public ID3D11ShaderResourceView SrcSrv = null!;
        public ID3D11Texture2D DstTex = null!;
        public ID3D11UnorderedAccessView DstUav = null!;
        public ID3D11Texture2D StageTex = null!;
        public uint BytesPerPixel;

        public void Ensure(ID3D11Device device, int width, int height, Format format, uint bytesPerPixel)
        {
            if (SrcTex is not null && Width == width && Height == height) return;
            Dispose();
            Width = width;
            Height = height;
            BytesPerPixel = bytesPerPixel;

            var srcDesc = new Texture2DDescription(
                format,
                (uint)width,
                (uint)height,
                arraySize: 1,
                mipLevels: 1,
                bindFlags: BindFlags.ShaderResource,
                usage: ResourceUsage.Dynamic,
                cpuAccessFlags: CpuAccessFlags.Write);
            SrcTex = device.CreateTexture2D(srcDesc);
            SrcSrv = device.CreateShaderResourceView(SrcTex);

            var dstDesc = new Texture2DDescription(
                format,
                (uint)width,
                (uint)height,
                arraySize: 1,
                mipLevels: 1,
                bindFlags: BindFlags.UnorderedAccess,
                usage: ResourceUsage.Default);
            DstTex = device.CreateTexture2D(dstDesc);
            DstUav = device.CreateUnorderedAccessView(DstTex);

            var stageDesc = new Texture2DDescription(
                format,
                (uint)width,
                (uint)height,
                arraySize: 1,
                mipLevels: 1,
                bindFlags: BindFlags.None,
                usage: ResourceUsage.Staging,
                cpuAccessFlags: CpuAccessFlags.Read);
            StageTex = device.CreateTexture2D(stageDesc);
        }

        public void Dispose()
        {
            SrcSrv?.Dispose(); SrcSrv = null!;
            SrcTex?.Dispose(); SrcTex = null!;
            DstUav?.Dispose(); DstUav = null!;
            DstTex?.Dispose(); DstTex = null!;
            StageTex?.Dispose(); StageTex = null!;
            Width = 0;
            Height = 0;
        }
    }

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11ComputeShader _cs;
    private readonly ID3D11ComputeShader _csP010;
    private readonly ID3D11Buffer _cb;
    // Serializza l'uso del context immediato, lo scambio LUT e il Dispose: nessun frame può usare una SRV liberata.
    private readonly object _gate = new();

    private ID3D11Texture3D? _activeLutTex;
    private ID3D11ShaderResourceView? _activeLutSrv;
    private CubeLut3D? _activeLutCpu;
    private readonly SurfaceSet _floatSet = new();
    private readonly SurfaceSet _bgraSet = new();
    private readonly P010SourceSet _p010Set = new();
    private bool _disposed;

    public string AdapterName { get; }

    public GpuColorPipeline(bool allowWarpFallback = true)
    {
        var flags = DeviceCreationFlags.None;
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
        var res = D3D11.D3D11CreateDevice(null, DriverType.Hardware, flags, levels, out ID3D11Device? dev, out ID3D11DeviceContext? ctx);
        if (res.Failure && allowWarpFallback)
        {
            res = D3D11.D3D11CreateDevice(null, DriverType.Warp, flags, levels, out dev, out ctx);
        }
        res.CheckError();
        _device = dev!;
        _context = ctx!;

        using (var dxgiDev = _device.QueryInterface<IDXGIDevice>())
        using (var adapter = dxgiDev.GetAdapter())
        {
            AdapterName = adapter.Description.Description.Trim();
        }

        Compiler.Compile(HlslSource, "CSMain", "ColorPipeline.hlsl", "cs_5_0", out var blob, out var errBlob);
        if (blob == null)
        {
            var err = errBlob?.AsString() ?? "errore sconosciuto";
            errBlob?.Dispose();
            throw new InvalidOperationException($"Compilazione shader HLSL fallita: {err}");
        }
        using (blob)
        using (errBlob)
        {
            _cs = _device.CreateComputeShader(blob.AsBytes());
        }
        Compiler.Compile(HlslSource, "CSMainP010", "ColorPipelineP010.hlsl", "cs_5_0", out var blobP010, out var errBlobP010);
        if (blobP010 == null)
        {
            var err = errBlobP010?.AsString() ?? "errore sconosciuto";
            errBlobP010?.Dispose();
            throw new InvalidOperationException($"Compilazione shader HLSL P010 fallita: {err}");
        }
        using (blobP010)
        using (errBlobP010)
        {
            _csP010 = _device.CreateComputeShader(blobP010.AsBytes());
        }

        _cb = _device.CreateBuffer(
            new BufferDescription((uint)Marshal.SizeOf<GradeConstants>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));
    }

    /// <summary>
    /// Carica una LUT 3D fuori dal frame e scambia il puntatore SRV in modo atomico al confine del frame.
    /// </summary>
    public unsafe void UploadLut(CubeLut3D lut)
    {
        uint sz = (uint)lut.Size;
        var texDesc = new Texture3DDescription(
            Format.R32G32B32A32_Float,
            sz, sz, sz,
            mipLevels: 1,
            bindFlags: BindFlags.ShaderResource,
            usage: ResourceUsage.Immutable);

        ID3D11Texture3D newTex;
        ID3D11ShaderResourceView newSrv;
        fixed (float* ptr = lut.RgbaData)
        {
            uint rowPitch = sz * 16; // 4 float32
            uint slicePitch = rowPitch * sz;
            var initData = new SubresourceData(ptr, rowPitch, slicePitch);
            newTex = _device.CreateTexture3D(texDesc, initData);
            newSrv = _device.CreateShaderResourceView(newTex);
        }

        ID3D11ShaderResourceView? oldSrv;
        ID3D11Texture3D? oldTex;
        lock (_gate)
        {
            if (_disposed)
            {
                newSrv.Dispose();
                newTex.Dispose();
                throw new ObjectDisposedException(nameof(GpuColorPipeline));
            }
            oldSrv = _activeLutSrv;
            oldTex = _activeLutTex;
            _activeLutSrv = newSrv;
            _activeLutTex = newTex;
            _activeLutCpu = lut;
            oldSrv?.Dispose();
            oldTex?.Dispose();
        }
    }

    /// <summary>
    /// Elabora una matrice pixel RGBA float32 attraverso la GPU D3D11 e restituisce RGBA float32.
    /// Usata anche dal test automatizzato CPU-vs-GPU di parità. Le risorse GPU sono riusate; viene allocato
    /// solo l'array di ritorno (richiesto dal contratto pubblico). Per il percorso realtime usare ProcessBgraFrame.
    /// </summary>
    public unsafe float[] ProcessRgbaFloat(float[] srcRgba, int width, int height, ColorGradeParams p)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        int floatCount = width * height * 4;
        if (srcRgba.Length < floatCount) throw new ArgumentException("Dimensione buffer RGBA float insufficiente.", nameof(srcRgba));

        lock (_gate)
        {
            ThrowIfDisposed();
            EnsureLut();
            _floatSet.Ensure(_device, width, height, Format.R32G32B32A32_Float, 16);

            var mappedSrc = _context.Map(_floatSet.SrcTex, 0, MapMode.WriteDiscard);
            try
            {
                uint rowBytes = (uint)(width * 16);
                fixed (float* srcPtr = srcRgba)
                {
                    byte* sp = (byte*)srcPtr;
                    byte* dp = (byte*)mappedSrc.DataPointer;
                    if (mappedSrc.RowPitch == rowBytes)
                    {
                        Buffer.MemoryCopy(sp, dp, (long)rowBytes * height, (long)rowBytes * height);
                    }
                    else
                    {
                        for (int y = 0; y < height; y++)
                            Buffer.MemoryCopy(sp + (long)y * rowBytes, dp + (long)y * mappedSrc.RowPitch, rowBytes, rowBytes);
                    }
                }
            }
            finally { _context.Unmap(_floatSet.SrcTex, 0); }

            Dispatch(_floatSet, width, height, _activeLutCpu!, p, srcBgra: false, dstBgra: false);

            _context.CopyResource(_floatSet.StageTex, _floatSet.DstTex);
            var readMap = _context.Map(_floatSet.StageTex, 0, MapMode.Read);
            try
            {
                float[] result = new float[floatCount];
                fixed (float* dstPtr = result)
                {
                    byte* dp = (byte*)dstPtr;
                    byte* sp = (byte*)readMap.DataPointer;
                    int rowBytes = width * 16;
                    if (readMap.RowPitch == (uint)rowBytes)
                    {
                        Buffer.MemoryCopy(sp, dp, (long)rowBytes * height, (long)rowBytes * height);
                    }
                    else
                    {
                        for (int y = 0; y < height; y++)
                            Buffer.MemoryCopy(sp + (long)y * readMap.RowPitch, dp + (long)y * rowBytes, rowBytes, rowBytes);
                    }
                }
                return result;
            }
            finally { _context.Unmap(_floatSet.StageTex, 0); }
        }
    }

    /// <summary>
    /// Elabora un frame BGRA8 attraverso la pipeline GPU D3D11 riusando TUTTE le risorse GPU e senza allocazioni
    /// gestite per frame: upload BGRA8 in texture Dynamic R8G8B8A8_UNorm (swizzle nel shader), dispatch compute
    /// con LUT tetraedrica, readback staging R8G8B8A8_UNorm (4 byte/pixel) e copia nelle righe di destinazione.
    /// Il context immediato D3D11 è sincrono rispetto a Map(Read): il readback avviene solo dopo CopyResource completato.
    /// </summary>
    public unsafe void ProcessBgraFrame(ReadOnlySpan<byte> srcBgra, Span<byte> dstBgra, int width, int height, ColorGradeParams p)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        int bytes = width * height * 4;
        if (srcBgra.Length < bytes || dstBgra.Length < bytes)
            throw new ArgumentException("Dimensione buffer BGRA insufficiente.");

        lock (_gate)
        {
            ThrowIfDisposed();
            EnsureLut();
            _bgraSet.Ensure(_device, width, height, Format.R8G8B8A8_UNorm, 4);

            uint rowBytes = (uint)(width * 4);
            var mappedSrc = _context.Map(_bgraSet.SrcTex, 0, MapMode.WriteDiscard);
            try
            {
                fixed (byte* srcPtr = srcBgra)
                {
                    byte* sp = srcPtr;
                    byte* dp = (byte*)mappedSrc.DataPointer;
                    if (mappedSrc.RowPitch == rowBytes)
                    {
                        Buffer.MemoryCopy(sp, dp, (long)rowBytes * height, (long)rowBytes * height);
                    }
                    else
                    {
                        for (int y = 0; y < height; y++)
                            Buffer.MemoryCopy(sp + (long)y * rowBytes, dp + (long)y * mappedSrc.RowPitch, rowBytes, rowBytes);
                    }
                }
            }
            finally { _context.Unmap(_bgraSet.SrcTex, 0); }

            Dispatch(_bgraSet, width, height, _activeLutCpu!, p, srcBgra: true, dstBgra: true);

            _context.CopyResource(_bgraSet.StageTex, _bgraSet.DstTex);
            var readMap = _context.Map(_bgraSet.StageTex, 0, MapMode.Read);
            try
            {
                fixed (byte* dstPtr = dstBgra)
                {
                    byte* dp = dstPtr;
                    byte* sp = (byte*)readMap.DataPointer;
                    if (readMap.RowPitch == rowBytes)
                    {
                        Buffer.MemoryCopy(sp, dp, (long)rowBytes * height, (long)rowBytes * height);
                    }
                    else
                    {
                        for (int y = 0; y < height; y++)
                            Buffer.MemoryCopy(sp + (long)y * readMap.RowPitch, dp + (long)y * rowBytes, rowBytes, rowBytes);
                    }
                }
            }
            finally { _context.Unmap(_bgraSet.StageTex, 0); }
        }
    }

    private void EnsureLut()
    {
        if (_activeLutSrv is null || _activeLutCpu is null)
            throw new InvalidOperationException("Nessuna LUT caricata nella pipeline GPU.");
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(GpuColorPipeline));
    }

    /// <summary>
    /// Ingresso P010/P016 10 bit MSB-aligned (nessun downshift a 8 bit prima del grading):
    /// Y + UV interleaved → compute shader (matrice BT.709/BT.601, range limited/full o HLG→Rec.709 con tone mapping)
    /// → esposizione/saturazione → LUT 3D tetraedrica → BGRA8. Tutte le risorse GPU sono riusate; zero allocazioni
    /// gestite per frame (solo il readback staging 8 bit). L'output resta BGRA8 full-range (preview/FrameBus NV12 8 bit).
    /// </summary>
    public unsafe void ProcessP010ToBgraFrame(
        ReadOnlySpan<byte> p010,
        Span<byte> dstBgra,
        int width,
        int height,
        ColorGradeParams p,
        bool inputIsHlg = false,
        bool isFullRange = false,
        bool isBt601 = false)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Dimensioni P010 non valide (richiesti width/height pari e > 0).");
        int srcBytes = width * height * 3;
        int dstBytes = width * height * 4;
        if (p010.Length < srcBytes) throw new ArgumentException("Dimensione buffer P010 insufficiente.", nameof(p010));
        if (dstBgra.Length < dstBytes) throw new ArgumentException("Dimensione buffer BGRA insufficiente.", nameof(dstBgra));

        lock (_gate)
        {
            ThrowIfDisposed();
            EnsureLut();
            _bgraSet.Ensure(_device, width, height, Format.R8G8B8A8_UNorm, 4);
            _p010Set.Ensure(_device, width, height);
            int ySamples = width * height;
            uint rowBytes = (uint)(width * 2);

            var mappedY = _context.Map(_p010Set.YTex, 0, MapMode.WriteDiscard);
            try
            {
                fixed (byte* sp = p010)
                {
                    byte* dp = (byte*)mappedY.DataPointer;
                    for (int y = 0; y < height; y++)
                        Buffer.MemoryCopy(sp + (long)y * rowBytes, dp + (long)y * mappedY.RowPitch, rowBytes, rowBytes);
                }
            }
            finally { _context.Unmap(_p010Set.YTex, 0); }

            var mappedUv = _context.Map(_p010Set.UvTex, 0, MapMode.WriteDiscard);
            try
            {
                fixed (byte* sp = p010)
                {
                    byte* dp = (byte*)mappedUv.DataPointer;
                    byte* uvBase = sp + (long)ySamples * 2;
                    int uvRows = height / 2;
                    for (int cy = 0; cy < uvRows; cy++)
                        Buffer.MemoryCopy(uvBase + (long)cy * rowBytes, dp + (long)cy * mappedUv.RowPitch, rowBytes, rowBytes);
                }
            }
            finally { _context.Unmap(_p010Set.UvTex, 0); }

            uint p010Flags = (inputIsHlg ? 1u : 0u) | (isFullRange ? 2u : 0u) | (isBt601 ? 4u : 0u);
            WriteConstants(_activeLutCpu!, p, srcBgra: false, dstBgra: false, p010Flags);

            _context.CSSetShader(_csP010);
            _context.CSSetConstantBuffer(0, _cb);
            _context.CSSetShaderResource(3, _p010Set.YSrv);
            _context.CSSetShaderResource(1, _activeLutSrv!);
            _context.CSSetShaderResource(4, _p010Set.UvSrv);
            _context.CSSetUnorderedAccessView(0, _bgraSet.DstUav);
            _context.Dispatch((uint)((width + 7) / 8), (uint)((height + 7) / 8), 1);
            _context.CSSetUnorderedAccessView(0, null);
            _context.CSSetShaderResource(3, null);
            _context.CSSetShaderResource(1, null);
            _context.CSSetShaderResource(4, null);

            _context.CopyResource(_bgraSet.StageTex, _bgraSet.DstTex);
            var readMap = _context.Map(_bgraSet.StageTex, 0, MapMode.Read);
            try
            {
                fixed (byte* dp = dstBgra)
                {
                    byte* sp = (byte*)readMap.DataPointer;
                    uint outRowBytes = (uint)(width * 4);
                    for (int y = 0; y < height; y++)
                        Buffer.MemoryCopy(sp + (long)y * readMap.RowPitch, dp + (long)y * outRowBytes, outRowBytes, outRowBytes);
                }
            }
            finally { _context.Unmap(_bgraSet.StageTex, 0); }
        }
    }

    private unsafe void WriteConstants(CubeLut3D lut, ColorGradeParams p, bool srcBgra, bool dstBgra, uint p010Flags)
    {
        var constants = new GradeConstants
        {
            DomainMin = new Vector4(lut.DomainMin, 0f),
            DomainMax = new Vector4(lut.DomainMax, 1f),
            LutSize = lut.Size,
            LutIntensity = p.LutIntensity,
            ExposureGain = MathF.Pow(2.0f, p.ExposureEv),
            Saturation = p.Saturation,
            Bypass = p.Bypass ? 1u : 0u,
            SrcBgra = srcBgra ? 1u : 0u,
            DstBgra = dstBgra ? 1u : 0u,
            P010Flags = p010Flags,
        };
        var mapped = _context.Map(_cb, MapMode.WriteDiscard);
        Marshal.StructureToPtr(constants, mapped.DataPointer, false);
        _context.Unmap(_cb);
    }

    private unsafe void Dispatch(SurfaceSet set, int width, int height, CubeLut3D lut, ColorGradeParams p, bool srcBgra, bool dstBgra)
    {
        WriteConstants(lut, p, srcBgra, dstBgra, p010Flags: 0);

        _context.CSSetShader(_cs);
        _context.CSSetConstantBuffer(0, _cb);
        _context.CSSetShaderResource(0, set.SrcSrv);
        _context.CSSetShaderResource(1, _activeLutSrv!);
        _context.CSSetUnorderedAccessView(0, set.DstUav);
        _context.Dispatch((uint)((width + 7) / 8), (uint)((height + 7) / 8), 1);
        _context.CSSetUnorderedAccessView(0, null);
        _context.CSSetShaderResource(0, null);
        _context.CSSetShaderResource(1, null);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _floatSet.Dispose();
            _bgraSet.Dispose();
            _p010Set.Dispose();
            _activeLutSrv?.Dispose();
            _activeLutTex?.Dispose();
            _activeLutSrv = null;
            _activeLutTex = null;
            _activeLutCpu = null;
            _cb.Dispose();
            _cs.Dispose();
            _csP010.Dispose();
            _context.Dispose();
            _device.Dispose();
        }
    }
}
