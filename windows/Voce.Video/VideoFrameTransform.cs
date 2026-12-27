// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

namespace Voce.Video;

/// <summary>
/// Trasformazioni geometriche riusabili a zero allocazioni per frame (unsafe fixed + bande parallele):
/// - RotateBgra32: rotazione esatta 0/90/180/270 per la preview desktop mantenendo le proporzioni.
/// - RotateAndFitNv12ToCanvas: rotazione esatta + aspect-fit con pillarbox/letterbox nero (Y=16, U=128, V=128)
///   nel canvas fisso di Voce Camera (OBS) senza stretching e senza ricompilare la DLL COM.
/// </summary>
public static unsafe class VideoFrameTransform
{
    public static int NormalizeRotation(int deg)
    {
        int r = ((deg % 360) + 360) % 360;
        return r switch
        {
            90 or 180 or 270 => r,
            _ => 0
        };
    }

    public static byte[] RotateBgra32(byte[] src, int srcW, int srcH, int rotDeg, ref byte[] dst, out int outW, out int outH)
    {
        int rot = NormalizeRotation(rotDeg);
        if (rot == 0)
        {
            outW = srcW;
            outH = srcH;
            return src;
        }

        outW = (rot == 90 || rot == 270) ? srcH : srcW;
        outH = (rot == 90 || rot == 270) ? srcW : srcH;
        int need = outW * outH * 4;
        if (dst.Length < need) dst = new byte[need];
        byte[] outBuf = dst;
        int localOutW = outW;
        int bands = srcH < 64 ? 1 : Math.Clamp(Environment.ProcessorCount, 1, 16);

        if (rot == 180)
        {
            Parallel.For(0, bands, band =>
            {
                int yStart = band * srcH / bands;
                int yEnd = (band + 1) * srcH / bands;
                fixed (byte* sb = src)
                fixed (byte* db = outBuf)
                {
                    uint* s = (uint*)sb;
                    uint* d = (uint*)db;
                    for (int y = yStart; y < yEnd; y++)
                    {
                        uint* sRow = s + y * srcW;
                        uint* dRow = d + (srcH - 1 - y) * localOutW;
                        for (int x = 0; x < srcW; x++)
                            dRow[srcW - 1 - x] = sRow[x];
                    }
                }
            });
        }
        else if (rot == 90)
        {
            // Senso orario: (x, y) -> (srcH - 1 - y, x)
            Parallel.For(0, bands, band =>
            {
                int yStart = band * srcH / bands;
                int yEnd = (band + 1) * srcH / bands;
                fixed (byte* sb = src)
                fixed (byte* db = outBuf)
                {
                    uint* s = (uint*)sb;
                    uint* d = (uint*)db;
                    for (int y = yStart; y < yEnd; y++)
                    {
                        uint* sRow = s + y * srcW;
                        int dx = srcH - 1 - y;
                        for (int x = 0; x < srcW; x++)
                            d[x * localOutW + dx] = sRow[x];
                    }
                }
            });
        }
        else // 270
        {
            // Senso orario: (x, y) -> (y, srcW - 1 - x)
            Parallel.For(0, bands, band =>
            {
                int yStart = band * srcH / bands;
                int yEnd = (band + 1) * srcH / bands;
                fixed (byte* sb = src)
                fixed (byte* db = outBuf)
                {
                    uint* s = (uint*)sb;
                    uint* d = (uint*)db;
                    for (int y = yStart; y < yEnd; y++)
                    {
                        uint* sRow = s + y * srcW;
                        int dx = y;
                        for (int x = 0; x < srcW; x++)
                            d[(srcW - 1 - x) * localOutW + dx] = sRow[x];
                    }
                }
            });
        }

        return outBuf;
    }

    public static byte[] RotateAndFitNv12ToCanvas(
        byte[] srcNv12,
        int srcW,
        int srcH,
        int rotDeg,
        ref byte[] dstNv12,
        int canvasW,
        int canvasH)
    {
        int rot = NormalizeRotation(rotDeg);
        if (rot == 0 && srcW == canvasW && srcH == canvasH)
            return srcNv12;

        int ySize = canvasW * canvasH;
        int total = ySize + ySize / 2;
        if (dstNv12.Length < total) dstNv12 = new byte[total];
        byte[] outBuf = dstNv12;

        // Sfondo nero opaco BT.709 limited-range (Y=16, UV=128)
        Array.Fill(outBuf, (byte)16, 0, ySize);
        Array.Fill(outBuf, (byte)128, ySize, ySize / 2);

        int srcUvOff = srcW * srcH;
        int dstUvOff = ySize;
        int bands = srcH < 64 ? 1 : Math.Clamp(Environment.ProcessorCount, 1, 16);

        if (rot == 180 && srcW == canvasW && srcH == canvasH)
        {
            Parallel.For(0, bands, band =>
            {
                int yStart = band * srcH / bands;
                int yEnd = (band + 1) * srcH / bands;
                fixed (byte* sb = srcNv12)
                fixed (byte* db = outBuf)
                {
                    for (int y = yStart; y < yEnd; y++)
                    {
                        byte* sRow = sb + y * srcW;
                        byte* dRow = db + (srcH - 1 - y) * canvasW;
                        for (int x = 0; x < srcW; x++)
                            dRow[srcW - 1 - x] = sRow[x];
                    }
                }
            });
            int uvH = srcH / 2;
            Parallel.For(0, bands, band =>
            {
                int cyStart = band * uvH / bands;
                int cyEnd = (band + 1) * uvH / bands;
                fixed (byte* sb = srcNv12)
                fixed (byte* db = outBuf)
                {
                    for (int cy = cyStart; cy < cyEnd; cy++)
                    {
                        ushort* sRow = (ushort*)(sb + srcUvOff + cy * srcW);
                        ushort* dRow = (ushort*)(db + dstUvOff + (uvH - 1 - cy) * canvasW);
                        int pairs = srcW / 2;
                        for (int cx = 0; cx < pairs; cx++)
                            dRow[pairs - 1 - cx] = sRow[cx];
                    }
                }
            });
            return outBuf;
        }

        int rotW = (rot == 90 || rot == 270) ? srcH : srcW;
        int rotH = (rot == 90 || rot == 270) ? srcW : srcH;

        double scale = Math.Min((double)canvasW / rotW, (double)canvasH / rotH);
        int fitW = Math.Max(2, ((int)Math.Round(rotW * scale)) & ~1);
        int fitH = Math.Max(2, ((int)Math.Round(rotH * scale)) & ~1);
        int offX = ((canvasW - fitW) / 2) & ~1;
        int offY = ((canvasH - fitH) / 2) & ~1;

        int fitBands = fitH < 64 ? 1 : Math.Clamp(Environment.ProcessorCount, 1, 16);
        Parallel.For(0, fitBands, band =>
        {
            int fyStart = band * fitH / fitBands;
            int fyEnd = (band + 1) * fitH / fitBands;
            fixed (byte* sb = srcNv12)
            fixed (byte* db = outBuf)
            {
                for (int fy = fyStart; fy < fyEnd; fy++)
                {
                    int ry = (int)((long)fy * rotH / fitH);
                    byte* dRow = db + (offY + fy) * canvasW + offX;
                    for (int fx = 0; fx < fitW; fx++)
                    {
                        int rx = (int)((long)fx * rotW / fitW);
                        int sx, sy;
                        switch (rot)
                        {
                            case 90:
                                sx = ry;
                                sy = srcH - 1 - rx;
                                break;
                            case 180:
                                sx = srcW - 1 - rx;
                                sy = srcH - 1 - ry;
                                break;
                            case 270:
                                sx = srcW - 1 - ry;
                                sy = rx;
                                break;
                            default:
                                sx = rx;
                                sy = ry;
                                break;
                        }
                        dRow[fx] = sb[sy * srcW + sx];
                    }
                }
            }
        });

        int fitUvH = fitH / 2;
        int fitUvW = fitW / 2;
        int rotUvW = rotW / 2;
        int rotUvH = rotH / 2;
        int srcUvH = srcH / 2;
        int uvBands = fitUvH < 32 ? 1 : Math.Clamp(Environment.ProcessorCount, 1, 16);
        Parallel.For(0, uvBands, band =>
        {
            int fcyStart = band * fitUvH / uvBands;
            int fcyEnd = (band + 1) * fitUvH / uvBands;
            fixed (byte* sb = srcNv12)
            fixed (byte* db = outBuf)
            {
                for (int fcy = fcyStart; fcy < fcyEnd; fcy++)
                {
                    int rcy = (int)((long)fcy * rotUvH / fitUvH);
                    ushort* dRow = (ushort*)(db + dstUvOff + ((offY / 2) + fcy) * canvasW + offX);
                    for (int fcx = 0; fcx < fitUvW; fcx++)
                    {
                        int rcx = (int)((long)fcx * rotUvW / fitUvW);
                        int rx = rcx * 2;
                        int ry = rcy * 2;
                        int sx, sy;
                        switch (rot)
                        {
                            case 90:
                                sx = ry;
                                sy = srcH - 2 - rx;
                                break;
                            case 180:
                                sx = srcW - 2 - rx;
                                sy = srcH - 2 - ry;
                                break;
                            case 270:
                                sx = srcW - 2 - ry;
                                sy = rx;
                                break;
                            default:
                                sx = rx;
                                sy = ry;
                                break;
                        }
                        int scx = Math.Clamp(sx, 0, srcW - 2) & ~1;
                        int scy = Math.Clamp(sy >> 1, 0, srcUvH - 1);
                        dRow[fcx] = *(ushort*)(sb + srcUvOff + scy * srcW + scx);
                    }
                }
            }
        });

        return outBuf;
    }

    /// <summary>
    /// Compone un Picture-in-Picture NV12 (Schermo principale + Camera in basso a destra al 25%)
    /// zero-alloc su buffer riusabile, con coordinate pari per allineamento UV 4:2:0.
    /// </summary>
    public static byte[] CompositePipNv12(
        byte[] mainNv12,
        int mainW,
        int mainH,
        byte[] pipNv12,
        int pipW,
        int pipH,
        ref byte[] dstNv12,
        double pipScale = 0.25,
        int marginPx = 24)
    {
        int ySize = mainW * mainH;
        int total = ySize + ySize / 2;
        if (mainNv12.Length < total || pipNv12.Length < pipW * pipH * 3 / 2)
            return mainNv12;

        if (dstNv12.Length < total) dstNv12 = new byte[total];
        Buffer.BlockCopy(mainNv12, 0, dstNv12, 0, total);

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
        int pipUvOff = pipW * pipH;
        int dstUvOff = ySize;

        fixed (byte* dst = dstNv12)
        fixed (byte* src = pipNv12)
        {
            // Bordo scuro 2 px attorno al PiP
            int bx0 = Math.Max(0, offX - 2);
            int by0 = Math.Max(0, offY - 2);
            int bx1 = Math.Min(mainW, offX + targetW + 2);
            int by1 = Math.Min(mainH, offY + targetH + 2);
            for (int y = by0; y < by1; y++)
            {
                if (y < offY || y >= offY + targetH)
                {
                    for (int x = bx0; x < bx1; x++) dst[y * mainW + x] = 28;
                }
                else
                {
                    for (int x = bx0; x < offX; x++) dst[y * mainW + x] = 28;
                    for (int x = offX + targetW; x < bx1; x++) dst[y * mainW + x] = 28;
                }
            }

            // Piano Y (nearest-neighbor veloce)
            for (int ty = 0; ty < targetH; ty++)
            {
                int sy = (int)((long)ty * pipH / targetH);
                byte* sRow = src + sy * pipW;
                byte* dRow = dst + (offY + ty) * mainW + offX;
                for (int tx = 0; tx < targetW; tx++)
                {
                    int sx = (int)((long)tx * pipW / targetW);
                    dRow[tx] = sRow[sx];
                }
            }

            // Piano UV interleaved (coppie 2x2)
            int tUvH = targetH / 2;
            int tUvW = targetW / 2;
            int pUvH = pipH / 2;
            int pUvW = pipW / 2;
            for (int tcy = 0; tcy < tUvH; tcy++)
            {
                int scy = Math.Min(pUvH - 1, (int)((long)tcy * pUvH / tUvH));
                ushort* sRow = (ushort*)(src + pipUvOff + scy * pipW);
                ushort* dRow = (ushort*)(dst + dstUvOff + ((offY / 2) + tcy) * mainW + offX);
                for (int tcx = 0; tcx < tUvW; tcx++)
                {
                    int scx = Math.Min(pUvW - 1, (int)((long)tcx * pUvW / tUvW));
                    dRow[tcx] = sRow[scx];
                }
            }
        }

        return dstNv12;
    }
}
