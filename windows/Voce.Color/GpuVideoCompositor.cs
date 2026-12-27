// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voce.Color;

/// <summary>
/// Compositore video NV12 accelerato GPU Direct3D11 (HLSL Compute Shader, DriverType.Hardware).
/// - CSRotateScaleNv12: rotazione 0/90/180/270 + scaling bilineare aspect-fit + letterbox BT.709 (Y=16, UV=128).
/// - CSCompositePipNv12: Picture-in-Picture bilineare + bordo 2 px in basso a destra su NV12.
/// Tutte le texture, SRV, UAV e staging sono riusate per risoluzione: zero allocazioni gestite per frame.
/// </summary>
public sealed class GpuVideoCompositor : IDisposable
{
    private const string HlslSource = @"
cbuffer TransformCB : register(b0)
{
    int SrcW;
    int SrcH;
    int DstW;
    int DstH;
    int OffX;
    int OffY;
    int FitW;
    int FitH;
    int RotDeg;
    int BorderPx;
    int Pad0;
    int Pad1;
};

Texture2D<unorm float> SrcY : register(t0);
Texture2D<unorm float2> SrcUv : register(t1);
Texture2D<unorm float> BaseY : register(t2);
Texture2D<unorm float2> BaseUv : register(t3);

RWTexture2D<unorm float> DstY : register(u0);
RWTexture2D<unorm float2> DstUv : register(u1);

float2 MapToSrcNormalized(float fx, float fy, int fitW, int fitH, int rotDeg)
{
    float u = (fx + 0.5) / max((float)fitW, 1.0);
    float v = (fy + 0.5) / max((float)fitH, 1.0);
    if (rotDeg == 90)  return float2(v, 1.0 - u);
    if (rotDeg == 180) return float2(1.0 - u, 1.0 - v);
    if (rotDeg == 270) return float2(1.0 - v, u);
    return float2(u, v);
}

float SampleBilinearY(float2 uv)
{
    float px = clamp(uv.x * (float)SrcW - 0.5, 0.0, (float)(SrcW - 1));
    float py = clamp(uv.y * (float)SrcH - 0.5, 0.0, (float)(SrcH - 1));
    int x0 = (int)floor(px);
    int y0 = (int)floor(py);
    int x1 = min(x0 + 1, SrcW - 1);
    int y1 = min(y0 + 1, SrcH - 1);
    float fx = px - (float)x0;
    float fy = py - (float)y0;
    float a = SrcY.Load(int3(x0, y0, 0));
    float b = SrcY.Load(int3(x1, y0, 0));
    float c = SrcY.Load(int3(x0, y1, 0));
    float d = SrcY.Load(int3(x1, y1, 0));
    return lerp(lerp(a, b, fx), lerp(c, d, fx), fy);
}

float2 SampleBilinearUv(float2 uv)
{
    int uw = max(1, SrcW >> 1);
    int uh = max(1, SrcH >> 1);
    float px = clamp(uv.x * (float)uw - 0.5, 0.0, (float)(uw - 1));
    float py = clamp(uv.y * (float)uh - 0.5, 0.0, (float)(uh - 1));
    int x0 = (int)floor(px);
    int y0 = (int)floor(py);
    int x1 = min(x0 + 1, uw - 1);
    int y1 = min(y0 + 1, uh - 1);
    float fx = px - (float)x0;
    float fy = py - (float)y0;
    float2 a = SrcUv.Load(int3(x0, y0, 0));
    float2 b = SrcUv.Load(int3(x1, y0, 0));
    float2 c = SrcUv.Load(int3(x0, y1, 0));
    float2 d = SrcUv.Load(int3(x1, y1, 0));
    return lerp(lerp(a, b, fx), lerp(c, d, fx), fy);
}

[numthreads(8, 8, 1)]
void CSRotateScaleNv12Y(uint3 id : SV_DispatchThreadID)
{
    int x = (int)id.x;
    int y = (int)id.y;
    if (x >= DstW || y >= DstH) return;
    if (x < OffX || x >= OffX + FitW || y < OffY || y >= OffY + FitH)
    {
        DstY[id.xy] = 16.0 / 255.0;
        return;
    }
    float2 uv = MapToSrcNormalized((float)(x - OffX), (float)(y - OffY), FitW, FitH, RotDeg);
    DstY[id.xy] = SampleBilinearY(uv);
}

[numthreads(8, 8, 1)]
void CSRotateScaleNv12Uv(uint3 id : SV_DispatchThreadID)
{
    int cx = (int)id.x;
    int cy = (int)id.y;
    int duw = DstW >> 1;
    int duh = DstH >> 1;
    if (cx >= duw || cy >= duh) return;
    int x = cx * 2;
    int y = cy * 2;
    if (x < OffX || x >= OffX + FitW || y < OffY || y >= OffY + FitH)
    {
        DstUv[id.xy] = float2(128.0 / 255.0, 128.0 / 255.0);
        return;
    }
    float2 uv = MapToSrcNormalized((float)(x - OffX), (float)(y - OffY), FitW, FitH, RotDeg);
    DstUv[id.xy] = SampleBilinearUv(uv);
}

[numthreads(8, 8, 1)]
void CSCompositePipNv12Y(uint3 id : SV_DispatchThreadID)
{
    int x = (int)id.x;
    int y = (int)id.y;
    if (x >= DstW || y >= DstH) return;
    bool inPip = (x >= OffX && x < OffX + FitW && y >= OffY && y < OffY + FitH);
    bool inBorder = (x >= OffX - BorderPx && x < OffX + FitW + BorderPx &&
                     y >= OffY - BorderPx && y < OffY + FitH + BorderPx);
    if (inPip)
    {
        float2 uv = float2(((float)(x - OffX) + 0.5) / max((float)FitW, 1.0),
                           ((float)(y - OffY) + 0.5) / max((float)FitH, 1.0));
        DstY[id.xy] = SampleBilinearY(uv);
    }
    else if (inBorder)
    {
        DstY[id.xy] = 28.0 / 255.0;
    }
    else
    {
        DstY[id.xy] = BaseY.Load(int3(id.xy, 0));
    }
}

[numthreads(8, 8, 1)]
void CSCompositePipNv12Uv(uint3 id : SV_DispatchThreadID)
{
    int cx = (int)id.x;
    int cy = (int)id.y;
    int duw = DstW >> 1;
    int duh = DstH >> 1;
    if (cx >= duw || cy >= duh) return;
    int x = cx * 2;
    int y = cy * 2;
    bool inPip = (x >= OffX && x < OffX + FitW && y >= OffY && y < OffY + FitH);
    bool inBorder = (x >= OffX - BorderPx && x < OffX + FitW + BorderPx &&
                     y >= OffY - BorderPx && y < OffY + FitH + BorderPx);
    if (inPip)
    {
        float2 uv = float2(((float)(x - OffX) + 0.5) / max((float)FitW, 1.0),
                           ((float)(y - OffY) + 0.5) / max((float)FitH, 1.0));
        DstUv[id.xy] = SampleBilinearUv(uv);
    }
    else if (inBorder)
    {
        DstUv[id.xy] = float2(128.0 / 255.0, 128.0 / 255.0);
    }
    else
    {
        DstUv[id.xy] = BaseUv.Load(int3(id.xy, 0));
    }
}
";

    [StructLayout(LayoutKind.Sequential)]
    private struct TransformConstants
    {
        public int SrcW, SrcH, DstW, DstH;
        public int OffX, OffY, FitW, FitH;
        public int RotDeg, BorderPx, Pad0, Pad1;
    }

    private sealed class Nv12InputSet : IDisposable
    {
        public int Width, Height;
        public ID3D11Texture2D YTex = null!, UvTex = null!;
        public ID3D11ShaderResourceView YSrv = null!, UvSrv = null!;

        public void Ensure(ID3D11Device device, int w, int h)
        {
            if (YTex is not null && Width == w && Height == h) return;
            Dispose();
            Width = w; Height = h;
            YTex = device.CreateTexture2D(new Texture2DDescription(
                Format.R8_UNorm, (uint)w, (uint)h, 1, 1, BindFlags.ShaderResource, ResourceUsage.Dynamic, CpuAccessFlags.Write));
            YSrv = device.CreateShaderResourceView(YTex);
            UvTex = device.CreateTexture2D(new Texture2DDescription(
                Format.R8G8_UNorm, (uint)(w / 2), (uint)(h / 2), 1, 1, BindFlags.ShaderResource, ResourceUsage.Dynamic, CpuAccessFlags.Write));
            UvSrv = device.CreateShaderResourceView(UvTex);
        }

        public void Dispose()
        {
            YSrv?.Dispose(); YSrv = null!;
            YTex?.Dispose(); YTex = null!;
            UvSrv?.Dispose(); UvSrv = null!;
            UvTex?.Dispose(); UvTex = null!;
            Width = 0; Height = 0;
        }
    }

    private sealed class Nv12OutputSet : IDisposable
    {
        public int Width, Height;
        public ID3D11Texture2D YTex = null!, UvTex = null!;
        public ID3D11UnorderedAccessView YUav = null!, UvUav = null!;
        public ID3D11Texture2D YStage = null!, UvStage = null!;

        public void Ensure(ID3D11Device device, int w, int h)
        {
            if (YTex is not null && Width == w && Height == h) return;
            Dispose();
            Width = w; Height = h;
            YTex = device.CreateTexture2D(new Texture2DDescription(
                Format.R8_UNorm, (uint)w, (uint)h, 1, 1, BindFlags.UnorderedAccess, ResourceUsage.Default));
            YUav = device.CreateUnorderedAccessView(YTex);
            YStage = device.CreateTexture2D(new Texture2DDescription(
                Format.R8_UNorm, (uint)w, (uint)h, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));

            UvTex = device.CreateTexture2D(new Texture2DDescription(
                Format.R8G8_UNorm, (uint)(w / 2), (uint)(h / 2), 1, 1, BindFlags.UnorderedAccess, ResourceUsage.Default));
            UvUav = device.CreateUnorderedAccessView(UvTex);
            UvStage = device.CreateTexture2D(new Texture2DDescription(
                Format.R8G8_UNorm, (uint)(w / 2), (uint)(h / 2), 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        }

        public void Dispose()
        {
            YUav?.Dispose(); YUav = null!;
            YTex?.Dispose(); YTex = null!;
            YStage?.Dispose(); YStage = null!;
            UvUav?.Dispose(); UvUav = null!;
            UvTex?.Dispose(); UvTex = null!;
            UvStage?.Dispose(); UvStage = null!;
            Width = 0; Height = 0;
        }
    }

    private readonly object _gate = new();
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11Buffer _cb;
    private readonly ID3D11ComputeShader _csRotY, _csRotUv, _csPipY, _csPipUv;
    private readonly Nv12InputSet _srcSet = new();
    private readonly Nv12InputSet _baseSet = new();
    private readonly Nv12OutputSet _dstSet = new();
    private bool _disposed;

    public string AdapterName { get; }
    public bool IsHardwareAccelerated { get; }

    public GpuVideoCompositor(bool allowWarpFallback = false)
    {
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
        var res = D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.None, levels, out ID3D11Device? dev, out ID3D11DeviceContext? ctx);
        IsHardwareAccelerated = res.Success;
        if (res.Failure && allowWarpFallback)
        {
            res = D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.None, levels, out dev, out ctx);
        }
        res.CheckError();
        _device = dev!;
        _context = ctx!;
        using (var dxgiDev = _device.QueryInterface<IDXGIDevice>())
        using (var adapter = dxgiDev.GetAdapter())
            AdapterName = adapter.Description.Description.Trim();

        _csRotY = CompileCs("CSRotateScaleNv12Y");
        _csRotUv = CompileCs("CSRotateScaleNv12Uv");
        _csPipY = CompileCs("CSCompositePipNv12Y");
        _csPipUv = CompileCs("CSCompositePipNv12Uv");
        _cb = _device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<TransformConstants>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));
    }

    private ID3D11ComputeShader CompileCs(string entryPoint)
    {
        Compiler.Compile(HlslSource, entryPoint, "VideoCompositor.hlsl", "cs_5_0", out var blob, out var errBlob);
        if (blob is null)
        {
            string err = errBlob?.AsString() ?? "errore sconosciuto";
            errBlob?.Dispose();
            throw new InvalidOperationException($"Compilazione shader {entryPoint} fallita: {err}");
        }
        using (blob)
        using (errBlob)
            return _device.CreateComputeShader(blob.AsBytes());
    }

    public bool TryRotateAndFitNv12(byte[] srcNv12, int srcW, int srcH, int rotDeg, int canvasW, int canvasH, ref byte[] dstNv12)
    {
        if (srcW < 2 || srcH < 2 || canvasW < 2 || canvasH < 2) return false;
        int rot = ((rotDeg % 360) + 360) % 360;
        if (rot is not (90 or 180 or 270)) rot = 0;
        int srcNeed = srcW * srcH * 3 / 2;
        int dstNeed = canvasW * canvasH * 3 / 2;
        if (srcNv12.Length < srcNeed) return false;
        if (rot == 0 && srcW == canvasW && srcH == canvasH)
        {
            if (dstNv12.Length < dstNeed) dstNv12 = new byte[dstNeed];
            Buffer.BlockCopy(srcNv12, 0, dstNv12, 0, dstNeed);
            return true;
        }
        if (dstNv12.Length < dstNeed) dstNv12 = new byte[dstNeed];

        int rotW = (rot == 90 || rot == 270) ? srcH : srcW;
        int rotH = (rot == 90 || rot == 270) ? srcW : srcH;
        double scale = Math.Min((double)canvasW / rotW, (double)canvasH / rotH);
        int fitW = Math.Max(2, ((int)Math.Round(rotW * scale)) & ~1);
        int fitH = Math.Max(2, ((int)Math.Round(rotH * scale)) & ~1);
        int offX = ((canvasW - fitW) / 2) & ~1;
        int offY = ((canvasH - fitH) / 2) & ~1;

        lock (_gate)
        {
            if (_disposed) return false;
            _srcSet.Ensure(_device, srcW, srcH);
            _dstSet.Ensure(_device, canvasW, canvasH);
            UploadNv12(_srcSet, srcNv12, srcW, srcH);
            WriteConstants(new TransformConstants
            {
                SrcW = srcW, SrcH = srcH, DstW = canvasW, DstH = canvasH,
                OffX = offX, OffY = offY, FitW = fitW, FitH = fitH, RotDeg = rot
            });

            _context.CSSetConstantBuffer(0, _cb);
            _context.CSSetShaderResource(0, _srcSet.YSrv);
            _context.CSSetUnorderedAccessView(0, _dstSet.YUav);
            _context.CSSetShader(_csRotY);
            _context.Dispatch((uint)((canvasW + 7) / 8), (uint)((canvasH + 7) / 8), 1);

            _context.CSSetShaderResource(1, _srcSet.UvSrv);
            _context.CSSetUnorderedAccessView(1, _dstSet.UvUav);
            _context.CSSetShader(_csRotUv);
            _context.Dispatch((uint)(((canvasW / 2) + 7) / 8), (uint)(((canvasH / 2) + 7) / 8), 1);

            _context.CSSetUnorderedAccessView(0, null);
            _context.CSSetUnorderedAccessView(1, null);
            _context.CSSetShaderResource(0, null);
            _context.CSSetShaderResource(1, null);

            ReadbackNv12(_dstSet, dstNv12, canvasW, canvasH);
            return true;
        }
    }

    public bool TryCompositePipNv12(
        byte[] mainNv12, int mainW, int mainH,
        byte[] pipNv12, int pipW, int pipH,
        ref byte[] dstNv12,
        double pipScale = 0.25,
        int marginPx = 24)
    {
        if (mainW < 2 || mainH < 2 || pipW < 2 || pipH < 2) return false;
        int mainNeed = mainW * mainH * 3 / 2;
        int pipNeed = pipW * pipH * 3 / 2;
        if (mainNv12.Length < mainNeed || pipNv12.Length < pipNeed) return false;
        if (dstNv12.Length < mainNeed) dstNv12 = new byte[mainNeed];

        int targetW = Math.Max(64, ((int)Math.Round(mainW * Math.Clamp(pipScale, 0.12, 0.45))) & ~1);
        int targetH = Math.Max(36, ((int)Math.Round(targetW * (double)pipH / Math.Max(1, pipW))) & ~1);
        int maxH = (mainH / 2) & ~1;
        if (targetH > maxH)
        {
            targetH = maxH;
            targetW = Math.Max(64, ((int)Math.Round(targetH * (double)pipW / Math.Max(1, pipH))) & ~1);
        }
        int m = Math.Max(0, marginPx) & ~1;
        int offX = Math.Max(0, mainW - targetW - m) & ~1;
        int offY = Math.Max(0, mainH - targetH - m) & ~1;

        lock (_gate)
        {
            if (_disposed) return false;
            _baseSet.Ensure(_device, mainW, mainH);
            _srcSet.Ensure(_device, pipW, pipH);
            _dstSet.Ensure(_device, mainW, mainH);
            UploadNv12(_baseSet, mainNv12, mainW, mainH);
            UploadNv12(_srcSet, pipNv12, pipW, pipH);
            WriteConstants(new TransformConstants
            {
                SrcW = pipW, SrcH = pipH, DstW = mainW, DstH = mainH,
                OffX = offX, OffY = offY, FitW = targetW, FitH = targetH, BorderPx = 2
            });

            _context.CSSetConstantBuffer(0, _cb);
            _context.CSSetShaderResource(0, _srcSet.YSrv);
            _context.CSSetShaderResource(2, _baseSet.YSrv);
            _context.CSSetUnorderedAccessView(0, _dstSet.YUav);
            _context.CSSetShader(_csPipY);
            _context.Dispatch((uint)((mainW + 7) / 8), (uint)((mainH + 7) / 8), 1);

            _context.CSSetShaderResource(1, _srcSet.UvSrv);
            _context.CSSetShaderResource(3, _baseSet.UvSrv);
            _context.CSSetUnorderedAccessView(1, _dstSet.UvUav);
            _context.CSSetShader(_csPipUv);
            _context.Dispatch((uint)(((mainW / 2) + 7) / 8), (uint)(((mainH / 2) + 7) / 8), 1);

            _context.CSSetUnorderedAccessView(0, null);
            _context.CSSetUnorderedAccessView(1, null);
            _context.CSSetShaderResource(0, null);
            _context.CSSetShaderResource(1, null);
            _context.CSSetShaderResource(2, null);
            _context.CSSetShaderResource(3, null);

            ReadbackNv12(_dstSet, dstNv12, mainW, mainH);
            return true;
        }
    }

    private unsafe void UploadNv12(Nv12InputSet set, byte[] nv12, int w, int h)
    {
        int ySize = w * h;
        var mapY = _context.Map(set.YTex, 0, MapMode.WriteDiscard);
        try
        {
            fixed (byte* sp = nv12)
            {
                byte* dp = (byte*)mapY.DataPointer;
                if (mapY.RowPitch == (uint)w) Buffer.MemoryCopy(sp, dp, ySize, ySize);
                else for (int y = 0; y < h; y++) Buffer.MemoryCopy(sp + y * w, dp + y * mapY.RowPitch, w, w);
            }
        }
        finally { _context.Unmap(set.YTex, 0); }

        int uvH = h / 2;
        var mapUv = _context.Map(set.UvTex, 0, MapMode.WriteDiscard);
        try
        {
            fixed (byte* sp = nv12)
            {
                byte* uvSrc = sp + ySize;
                byte* dp = (byte*)mapUv.DataPointer;
                if (mapUv.RowPitch == (uint)w) Buffer.MemoryCopy(uvSrc, dp, ySize / 2, ySize / 2);
                else for (int cy = 0; cy < uvH; cy++) Buffer.MemoryCopy(uvSrc + cy * w, dp + cy * mapUv.RowPitch, w, w);
            }
        }
        finally { _context.Unmap(set.UvTex, 0); }
    }

    private unsafe void ReadbackNv12(Nv12OutputSet set, byte[] dst, int w, int h)
    {
        int ySize = w * h;
        _context.CopyResource(set.YStage, set.YTex);
        _context.CopyResource(set.UvStage, set.UvTex);

        var rY = _context.Map(set.YStage, 0, MapMode.Read);
        try
        {
            fixed (byte* dp = dst)
            {
                byte* sp = (byte*)rY.DataPointer;
                if (rY.RowPitch == (uint)w) Buffer.MemoryCopy(sp, dp, ySize, ySize);
                else for (int y = 0; y < h; y++) Buffer.MemoryCopy(sp + y * rY.RowPitch, dp + y * w, w, w);
            }
        }
        finally { _context.Unmap(set.YStage, 0); }

        int uvH = h / 2;
        var rUv = _context.Map(set.UvStage, 0, MapMode.Read);
        try
        {
            fixed (byte* dp = dst)
            {
                byte* uvDst = dp + ySize;
                byte* sp = (byte*)rUv.DataPointer;
                if (rUv.RowPitch == (uint)w) Buffer.MemoryCopy(sp, uvDst, ySize / 2, ySize / 2);
                else for (int cy = 0; cy < uvH; cy++) Buffer.MemoryCopy(sp + cy * rUv.RowPitch, uvDst + cy * w, w, w);
            }
        }
        finally { _context.Unmap(set.UvStage, 0); }
    }

    private unsafe void WriteConstants(TransformConstants c)
    {
        var map = _context.Map(_cb, MapMode.WriteDiscard);
        try { Marshal.StructureToPtr(c, map.DataPointer, false); }
        finally { _context.Unmap(_cb); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _srcSet.Dispose();
            _baseSet.Dispose();
            _dstSet.Dispose();
            _cb.Dispose();
            _csRotY.Dispose();
            _csRotUv.Dispose();
            _csPipY.Dispose();
            _csPipUv.Dispose();
            _context.Dispose();
            _device.Dispose();
        }
    }
}
