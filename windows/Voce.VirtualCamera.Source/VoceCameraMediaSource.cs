// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Voce.VirtualCamera;

namespace Voce.VirtualCamera.Source;

/// <summary>
/// Server COM in-process per Windows 11 Media Foundation Frame Server ("Voce Camera").
/// CLSID stabile: {A7E3C9B2-4F18-4D7A-9C21-5E8B3D0F1A62}.
/// Legge i frame live da SharedCameraFrameBus (prima Global\, poi Local\);
/// se Offline/Paused/SignalLost emette frame scuro neutro o pattern numerato (zero residui).
/// </summary>
[ComVisible(true)]
[Guid("A7E3C9B2-4F18-4D7A-9C21-5E8B3D0F1A62")]
[ClassInterface(ClassInterfaceType.None)]
[SupportedOSPlatform("windows")]
public sealed class VoceCameraActivate : IMFActivate
{
    private readonly IMFAttributes _attributes;
    private VoceCameraMediaSource? _activeSource;

    public VoceCameraActivate()
    {
        MfNative.EnsureStarted();
        int hr = MfNative.MFCreateAttributes(out _attributes, 8);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        Guid kFriendly = MfGuids.MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME;
        _attributes.SetString(ref kFriendly, "Voce Camera");
    }

    public int ActivateObject(ref Guid riid, out nint ppv)
    {
        ppv = 0;
        try
        {
            if (_activeSource == null || _activeSource.IsShutdown)
            {
                _activeSource = new VoceCameraMediaSource(_attributes);
            }
            nint unk = Marshal.GetIUnknownForObject(_activeSource);
            try
            {
                return Marshal.QueryInterface(unk, in riid, out ppv);
            }
            finally
            {
                Marshal.Release(unk);
            }
        }
        catch (Exception ex)
        {
            return ex.HResult;
        }
    }

    public int ShutdownObject()
    {
        _activeSource?.Shutdown();
        _activeSource = null;
        return 0;
    }

    public int DetachObject()
    {
        _activeSource = null;
        return 0;
    }

    #region IMFAttributes delegation
    public int GetItem(ref Guid guidKey, nint pValue) => _attributes.GetItem(ref guidKey, pValue);
    public int GetItemType(ref Guid guidKey, out int pType) => _attributes.GetItemType(ref guidKey, out pType);
    public int CompareItem(ref Guid guidKey, nint Value, out bool pbResult) => _attributes.CompareItem(ref guidKey, Value, out pbResult);
    public int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult) => _attributes.Compare(pTheirs, MatchType, out pbResult);
    public int GetUINT32(ref Guid guidKey, out uint punValue) => _attributes.GetUINT32(ref guidKey, out punValue);
    public int GetUINT64(ref Guid guidKey, out ulong punValue) => _attributes.GetUINT64(ref guidKey, out punValue);
    public int GetDouble(ref Guid guidKey, out double pfValue) => _attributes.GetDouble(ref guidKey, out pfValue);
    public int GetGUID(ref Guid guidKey, out Guid pguidValue) => _attributes.GetGUID(ref guidKey, out pguidValue);
    public int GetStringLength(ref Guid guidKey, out uint pcchLength) => _attributes.GetStringLength(ref guidKey, out pcchLength);
    public int GetString(ref Guid guidKey, nint pwszValue, uint cchBufSize, out uint pcchLength) => _attributes.GetString(ref guidKey, pwszValue, cchBufSize, out pcchLength);
    public int GetAllocatedString(ref Guid guidKey, out nint ppwszValue, out uint pcchLength) => _attributes.GetAllocatedString(ref guidKey, out ppwszValue, out pcchLength);
    public int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize) => _attributes.GetBlobSize(ref guidKey, out pcbBlobSize);
    public int GetBlob(ref Guid guidKey, byte[] pBuf, uint cbBufSize, out uint pcbBlobSize) => _attributes.GetBlob(ref guidKey, pBuf, cbBufSize, out pcbBlobSize);
    public int GetAllocatedBlob(ref Guid guidKey, out nint ppBuf, out uint pcbSize) => _attributes.GetAllocatedBlob(ref guidKey, out ppBuf, out pcbSize);
    public int GetUnknown(ref Guid guidKey, ref Guid riid, out nint ppv) => _attributes.GetUnknown(ref guidKey, ref riid, out ppv);
    public int SetItem(ref Guid guidKey, nint Value) => _attributes.SetItem(ref guidKey, Value);
    public int DeleteItem(ref Guid guidKey) => _attributes.DeleteItem(ref guidKey);
    public int DeleteAllItems() => _attributes.DeleteAllItems();
    public int SetUINT32(ref Guid guidKey, uint unValue) => _attributes.SetUINT32(ref guidKey, unValue);
    public int SetUINT64(ref Guid guidKey, ulong unValue) => _attributes.SetUINT64(ref guidKey, unValue);
    public int SetDouble(ref Guid guidKey, double fValue) => _attributes.SetDouble(ref guidKey, fValue);
    public int SetGUID(ref Guid guidKey, ref Guid guidValue) => _attributes.SetGUID(ref guidKey, ref guidValue);
    public int SetString(ref Guid guidKey, string wszValue) => _attributes.SetString(ref guidKey, wszValue);
    public int SetBlob(ref Guid guidKey, byte[] pBuf, uint cbBufSize) => _attributes.SetBlob(ref guidKey, pBuf, cbBufSize);
    public int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object? pUnknown) => _attributes.SetUnknown(ref guidKey, pUnknown);
    public int LockStore() => _attributes.LockStore();
    public int UnlockStore() => _attributes.UnlockStore();
    public int GetCount(out uint pcItems) => _attributes.GetCount(out pcItems);
    public int GetItemByIndex(uint unIndex, out Guid pguidKey, nint pValue) => _attributes.GetItemByIndex(unIndex, out pguidKey, pValue);
    public int CopyAllItems(IMFAttributes pDest) => _attributes.CopyAllItems(pDest);
    #endregion
}

[ClassInterface(ClassInterfaceType.None)]
public sealed class VoceCameraMediaSource : IMFMediaSource2, IMFGetService, IKsControl
{
    private const int MF_E_SHUTDOWN = unchecked((int)0xC00D3E85);
    private const int MF_E_UNSUPPORTED_SERVICE = unchecked((int)0xC00D36B8);
    // Costanti verificate direttamente in Windows SDK 10.0.26100.0 mfobjects.h
    public const uint ME_SOURCE_STARTED = 201;
    public const uint ME_STREAM_STARTED = 202;
    public const uint ME_NEW_STREAM = 205;
    public const uint ME_UPDATED_STREAM = 206;
    public const uint ME_SOURCE_STOPPED = 207;
    public const uint ME_STREAM_STOPPED = 208;
    public const uint ME_SOURCE_PAUSED = 209;
    public const uint ME_STREAM_PAUSED = 210;
    public const uint ME_MEDIA_SAMPLE = 213;

    private readonly object _lock = new();
    private readonly IMFMediaEventQueue _eventQueue;
    private readonly IMFAttributes _sourceAttributes;
    private readonly IMFPresentationDescriptor _presentationDescriptor;
    private readonly VoceCameraMediaStream _stream;
    private bool _shutdown;
    private bool _started;

    public bool IsShutdown { get { lock (_lock) return _shutdown; } }

    public VoceCameraMediaSource(IMFAttributes? attributes, SharedCameraFrameBus? frameBus = null, int width = 1920, int height = 1080, int fpsNum = 60, int fpsDen = 1)
    {
        int hr = MfNative.MFCreateEventQueue(out _eventQueue);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);

        hr = MfNative.MFCreateAttributes(out _sourceAttributes, 4);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        Guid kSrcType = MfGuids.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE;
        Guid vVidCap = MfGuids.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID;
        _sourceAttributes.SetGUID(ref kSrcType, ref vVidCap);

        _stream = new VoceCameraMediaStream(this, width: width, height: height, fpsNum: fpsNum, fpsDen: fpsDen, frameBus: frameBus);

        nint sdPtr = Marshal.GetComInterfaceForObject(_stream.StreamDescriptor, typeof(IMFStreamDescriptor));
        try
        {
            var descs = new nint[] { sdPtr };
            hr = MfNative.MFCreatePresentationDescriptor(1, descs, out _presentationDescriptor);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            _presentationDescriptor.SelectStream(0);
        }
        finally
        {
            Marshal.Release(sdPtr);
        }
    }

    public VoceCameraMediaStream Stream => _stream;

    public int GetSourceAttributes(out IMFAttributes? ppAttributes)
    {
        ppAttributes = _sourceAttributes;
        return 0;
    }

    public int GetStreamAttributes(uint dwStreamIdentifier, out IMFAttributes? ppAttributes)
    {
        if (dwStreamIdentifier == 0)
        {
            ppAttributes = _stream.StreamAttributes;
            return 0;
        }
        ppAttributes = null;
        return unchecked((int)0xC00D36B3); // MF_E_INVALIDSTREAMNUMBER
    }

    public int SetD3DManager(object? pManager)
    {
        VcamDiagLog.Write($"SetD3DManager hasManager={pManager != null}");
        return 0;
    }

    public int SetMediaType(uint dwStreamID, IMFMediaType pMediaType)
    {
        if (dwStreamID != 0)
            return unchecked((int)0xC00D36B3); // MF_E_INVALIDSTREAMNUMBER
        if (pMediaType == null)
            return unchecked((int)0x80070057); // E_INVALIDARG
        lock (_lock)
        {
            if (_shutdown) return MF_E_SHUTDOWN;
            try
            {
                var attrs = (IMFAttributes)pMediaType;
                Guid kSize = MfGuids.MF_MT_FRAME_SIZE;
                Guid kRate = MfGuids.MF_MT_FRAME_RATE;
                if (attrs.GetUINT64(ref kSize, out ulong packedSize) >= 0)
                {
                    int w = (int)(packedSize >> 32);
                    int h = (int)(packedSize & 0xFFFFFFFF);
                    int fpsNum = _stream.FpsNum;
                    int fpsDen = _stream.FpsDen;
                    if (attrs.GetUINT64(ref kRate, out ulong packedRate) >= 0)
                    {
                        int rn = (int)(packedRate >> 32);
                        int rd = (int)(packedRate & 0xFFFFFFFF);
                        if (rn > 0 && rd > 0) { fpsNum = rn; fpsDen = rd; }
                    }
                    if (w > 0 && h > 0)
                    {
                        if (_stream.StreamDescriptor.GetMediaTypeHandler(out var mth) >= 0 && mth != null)
                        {
                            mth.SetCurrentMediaType(pMediaType);
                        }
                        _stream.ConfigureNegotiatedFormat(w, h, fpsNum, fpsDen);
                        VcamDiagLog.Write($"SetMediaType stream={dwStreamID} {w}x{h}@{fpsNum}/{fpsDen}");
                        return 0;
                    }
                }
                VcamDiagLog.Write($"SetMediaType stream={dwStreamID} missing frame size");
                return unchecked((int)0xC00D36B2); // MF_E_INVALIDMEDIATYPE
            }
            catch (Exception ex)
            {
                VcamDiagLog.Write($"SetMediaType ex=0x{ex.HResult:X8}");
                return ex.HResult;
            }
        }
    }

    public int GetService(ref Guid guidService, ref Guid riid, out nint ppvObject)
    {
        ppvObject = 0;
        return MF_E_UNSUPPORTED_SERVICE;
    }

    public int KsProperty(nint property, uint propertyLength, nint propertyData, uint dataLength, out uint bytesReturned)
    {
        bytesReturned = 0;
        return unchecked((int)0x80070490); // E_PROP_ID_UNSUPPORTED / ERROR_NOT_FOUND
    }

    public int KsMethod(nint method, uint methodLength, nint methodData, uint dataLength, out uint bytesReturned)
    {
        bytesReturned = 0;
        return unchecked((int)0x80004001); // E_NOTIMPL
    }

    public int KsEvent(nint evt, uint eventLength, nint eventData, uint dataLength, out uint bytesReturned)
    {
        bytesReturned = 0;
        return unchecked((int)0x80004001); // E_NOTIMPL
    }

    public int GetEvent(uint dwFlags, out IMFMediaEvent? ppEvent)
    {
        lock (_lock)
        {
            if (_shutdown) { ppEvent = null; return MF_E_SHUTDOWN; }
        }
        return _eventQueue.GetEvent(dwFlags, out ppEvent);
    }

    public int BeginGetEvent(IMFAsyncCallback pCallback, object? punkState)
    {
        lock (_lock)
        {
            if (_shutdown) return MF_E_SHUTDOWN;
        }
        return _eventQueue.BeginGetEvent(pCallback, punkState);
    }

    public int EndGetEvent(IMFAsyncResult pResult, out IMFMediaEvent? ppEvent)
    {
        lock (_lock)
        {
            if (_shutdown) { ppEvent = null; return MF_E_SHUTDOWN; }
        }
        return _eventQueue.EndGetEvent(pResult, out ppEvent);
    }

    public int QueueEvent(uint met, ref Guid guidExtendedType, int hrStatus, nint pvValue)
    {
        lock (_lock)
        {
            if (_shutdown) return MF_E_SHUTDOWN;
        }
        return _eventQueue.QueueEventParamVar(met, ref guidExtendedType, hrStatus, pvValue);
    }

    public int GetCharacteristics(out uint pdwCharacteristics)
    {
        // MFMEDIASOURCE_IS_LIVE = 0x1
        pdwCharacteristics = 0x1;
        return 0;
    }

    public int CreatePresentationDescriptor(out IMFPresentationDescriptor? ppPresentationDescriptor)
    {
        lock (_lock)
        {
            if (_shutdown) { ppPresentationDescriptor = null; return MF_E_SHUTDOWN; }
            return _presentationDescriptor.Clone(out ppPresentationDescriptor);
        }
    }

    public unsafe int Start(IMFPresentationDescriptor pPresentationDescriptor, nint pguidTimeFormat, nint pvarStartPosition)
    {
        lock (_lock)
        {
            if (_shutdown) return MF_E_SHUTDOWN;
            TryApplyNegotiatedFormat(pPresentationDescriptor);

            byte* emptyVar = stackalloc byte[24];
            if (pvarStartPosition == 0)
            {
                for (int i = 0; i < 24; i++) emptyVar[i] = 0;
                pvarStartPosition = (nint)emptyVar;
            }

            Guid empty = Guid.Empty;
            nint streamUnk = Marshal.GetIUnknownForObject(_stream);
            try
            {
                uint streamEvt = _started ? ME_UPDATED_STREAM : ME_NEW_STREAM;
                _started = true;
                _eventQueue.QueueEventParamUnk(streamEvt, ref empty, 0, streamUnk);
            }
            finally
            {
                Marshal.Release(streamUnk);
            }
            _stream.Start(pvarStartPosition);
            _eventQueue.QueueEventParamVar(ME_SOURCE_STARTED, ref empty, 0, pvarStartPosition);
            return 0;
        }
    }

    private void TryApplyNegotiatedFormat(IMFPresentationDescriptor? pd)
    {
        if (pd == null) return;
        try
        {
            int hr = pd.GetStreamDescriptorByIndex(0, out bool selected, out var sd);
            if (hr < 0 || sd == null || !selected) return;
            hr = sd.GetMediaTypeHandler(out var mth);
            if (hr < 0 || mth == null) return;
            hr = mth.GetCurrentMediaType(out var curMt);
            if (hr < 0 || curMt == null) return;
            var attrs = (IMFAttributes)curMt;
            Guid kSize = MfGuids.MF_MT_FRAME_SIZE;
            Guid kRate = MfGuids.MF_MT_FRAME_RATE;
            if (attrs.GetUINT64(ref kSize, out ulong packedSize) >= 0)
            {
                int w = (int)(packedSize >> 32);
                int h = (int)(packedSize & 0xFFFFFFFF);
                int fpsNum = _stream.FpsNum;
                int fpsDen = _stream.FpsDen;
                if (attrs.GetUINT64(ref kRate, out ulong packedRate) >= 0)
                {
                    int rn = (int)(packedRate >> 32);
                    int rd = (int)(packedRate & 0xFFFFFFFF);
                    if (rn > 0 && rd > 0) { fpsNum = rn; fpsDen = rd; }
                }
                if (w > 0 && h > 0)
                {
                    _stream.ConfigureNegotiatedFormat(w, h, fpsNum, fpsDen);
                }
            }
        }
        catch { }
    }

    public int Stop()
    {
        lock (_lock)
        {
            if (_shutdown) return MF_E_SHUTDOWN;
            _stream.Stop();
            Guid empty = Guid.Empty;
            _eventQueue.QueueEventParamVar(ME_SOURCE_STOPPED, ref empty, 0, 0);
            return 0;
        }
    }

    public int Pause()
    {
        lock (_lock)
        {
            if (_shutdown) return MF_E_SHUTDOWN;
            _stream.Pause();
            Guid empty = Guid.Empty;
            _eventQueue.QueueEventParamVar(ME_SOURCE_PAUSED, ref empty, 0, 0);
            return 0;
        }
    }

    public int Shutdown()
    {
        lock (_lock)
        {
            if (_shutdown) return 0;
            _shutdown = true;
            _stream.Shutdown();
            _eventQueue.Shutdown();
            return 0;
        }
    }
}

[ClassInterface(ClassInterfaceType.None)]
public sealed class VoceCameraMediaStream : IMFMediaStream2, IKsControl
{
    private const int MF_E_SHUTDOWN = unchecked((int)0xC00D3E85);
    private const uint ME_STREAM_STARTED = VoceCameraMediaSource.ME_STREAM_STARTED;
    private const uint ME_STREAM_STOPPED = VoceCameraMediaSource.ME_STREAM_STOPPED;
    private const uint ME_STREAM_PAUSED = VoceCameraMediaSource.ME_STREAM_PAUSED;
    private const uint ME_MEDIA_SAMPLE = VoceCameraMediaSource.ME_MEDIA_SAMPLE;

    public const double StaleProducerThresholdMs = 500.0;
    private readonly object _lock = new();
    private readonly VoceCameraMediaSource _source;
    private readonly IMFMediaEventQueue _eventQueue;
    private readonly IMFAttributes _streamAttributes;
    private readonly IMFMediaType _mediaType;
    private readonly IMFMediaType _mediaType1080p30;
    private readonly IMFMediaType _uhdMediaType;
    private readonly IMFMediaType _uhd60MediaType;
    private int _streamState; // MF_STREAM_STATE_STOPPED = 0, PAUSED = 1, RUNNING = 2
    private int _width;
    private int _height;
    private int _fpsNum;
    private int _fpsDen;
    private long _frameDuration100Ns;
    private byte[] _frameScratch;
    private readonly byte[] _readScratch;
    private readonly SharedCameraFrameBus? _bus;
    private readonly bool _ownsBus;
    private ulong _fallbackSeq;
    private long _lastOutputPts100Ns;
    private long _lastSourcePts100Ns = -1;
    private long _sourcePtsBase;
    private long _sinkPtsBase;
    private uint _lastEpoch;
    private ulong _lastFrameId;
    private bool _hasAnchor;
    private bool _shutdown;
    private bool _running;
    private long _lastMfSampleTime100Ns;
    private long _lastDeliveredQpcTicks;
    private long _consumerReadCount;
    private long _consumerUniqueFrames;
    private long _consumerFallbackFrames;
    private long _consumerFpsWindowStart = System.Diagnostics.Stopwatch.GetTimestamp();
    private long _consumerFpsWindowFrames;
    private double _consumerMeasuredFps;
    private bool _lastFrameUpscaled;

    public int Width => _width;
    public int Height => _height;
    public int FpsNum => _fpsNum;
    public int FpsDen => _fpsDen;
    public long DuplicateFramesCount { get; private set; }
    public bool LastFrameDiscontinuity { get; private set; }
    public FrameBusReadStatus LastReadStatus { get; private set; } = FrameBusReadStatus.Empty;
    public IMFStreamDescriptor StreamDescriptor { get; }
    public IMFAttributes StreamAttributes => _streamAttributes;

    public unsafe int SetStreamState(int value)
    {
        lock (_lock)
        {
            if (_shutdown) return MF_E_SHUTDOWN;
            int prev = _streamState;
            _streamState = value;
            _running = value == 2; // MF_STREAM_STATE_RUNNING
            if (value != prev)
            {
                Guid empty = Guid.Empty;
                if (value == 2)
                {
                    byte* emptyVar = stackalloc byte[24];
                    for (int i = 0; i < 24; i++) emptyVar[i] = 0;
                    _eventQueue.QueueEventParamVar(ME_STREAM_STARTED, ref empty, 0, (nint)emptyVar);
                }
                else if (value == 1)
                {
                    _eventQueue.QueueEventParamVar(ME_STREAM_PAUSED, ref empty, 0, 0);
                }
                else if (value == 0)
                {
                    _eventQueue.QueueEventParamVar(ME_STREAM_STOPPED, ref empty, 0, 0);
                }
                VcamDiagLog.Write($"SetStreamState {prev}->{value}");
            }
            return 0;
        }
    }

    public int GetStreamState(out int value)
    {
        lock (_lock)
        {
            if (_shutdown) { value = 0; return MF_E_SHUTDOWN; }
            value = _running ? 2 : _streamState;
            return 0;
        }
    }

    public int KsProperty(nint property, uint propertyLength, nint propertyData, uint dataLength, out uint bytesReturned)
    {
        bytesReturned = 0;
        return unchecked((int)0x80070490);
    }

    public int KsMethod(nint method, uint methodLength, nint methodData, uint dataLength, out uint bytesReturned)
    {
        bytesReturned = 0;
        return unchecked((int)0x80004001);
    }

    public int KsEvent(nint evt, uint eventLength, nint eventData, uint dataLength, out uint bytesReturned)
    {
        bytesReturned = 0;
        return unchecked((int)0x80004001);
    }

    public VoceCameraMediaStream(VoceCameraMediaSource source, int width, int height, int fpsNum, int fpsDen, SharedCameraFrameBus? frameBus = null)
    {
        _source = source;
        _width = width;
        _height = height;
        _fpsNum = fpsNum;
        _fpsDen = fpsDen;
        _frameDuration100Ns = 10_000_000L * Math.Max(1, fpsDen) / Math.Max(1, fpsNum);
        _frameScratch = new byte[width * height * 3 / 2];
        _readScratch = new byte[SharedCameraFrameBus.MaxPayloadBytes];

        if (frameBus != null)
        {
            _bus = frameBus;
            _ownsBus = false;
        }
        else
        {
            try
            {
                _bus = new SharedCameraFrameBus(SharedCameraFrameBus.DefaultSharedBusFilePath);
                _ownsBus = true;
            }
            catch
            {
                _bus = null;
                _ownsBus = false;
            }
        }

        int hr = MfNative.MFCreateEventQueue(out _eventQueue);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);

        hr = MfNative.MFCreateAttributes(out _streamAttributes, 8);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        Guid kCat = MfGuids.MF_DEVICESTREAM_STREAM_CATEGORY;
        Guid vCat = MfGuids.PINNAME_VIDEO_CAPTURE;
        Guid kSid = MfGuids.MF_DEVICESTREAM_STREAM_ID;
        Guid kShared = MfGuids.MF_DEVICESTREAM_FRAMESERVER_SHARED;
        Guid kFsTypes = MfGuids.MF_DEVICESTREAM_ATTRIBUTE_FRAMESOURCE_TYPES;
        Guid kMaxBuf = MfGuids.MF_DEVICESTREAM_MAX_FRAME_BUFFERS;
        _streamAttributes.SetGUID(ref kCat, ref vCat);
        _streamAttributes.SetUINT32(ref kSid, 0);
        _streamAttributes.SetUINT32(ref kShared, 1);
        _streamAttributes.SetUINT32(ref kFsTypes, 1); // MFFrameSourceTypes_Color
        _streamAttributes.SetUINT32(ref kMaxBuf, 4);

        _mediaType = CreateNv12MediaType(width, height, fpsNum, fpsDen);
        _mediaType1080p30 = CreateNv12MediaType(1920, 1080, 30, 1);
        _uhdMediaType = CreateNv12MediaType(3840, 2160, 30, 1);
        _uhd60MediaType = CreateNv12MediaType(3840, 2160, 60, 1);

        nint mtPtr0 = Marshal.GetComInterfaceForObject(_mediaType, typeof(IMFMediaType));
        nint mtPtr1 = Marshal.GetComInterfaceForObject(_mediaType1080p30, typeof(IMFMediaType));
        nint mtPtr2 = Marshal.GetComInterfaceForObject(_uhdMediaType, typeof(IMFMediaType));
        nint mtPtr3 = Marshal.GetComInterfaceForObject(_uhd60MediaType, typeof(IMFMediaType));
        try
        {
            var types = new nint[] { mtPtr0, mtPtr1, mtPtr2, mtPtr3 };
            hr = MfNative.MFCreateStreamDescriptor(0, (uint)types.Length, types, out var sd);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            StreamDescriptor = sd;

            // Imposta esplicitamente il media type corrente richiesto da Windows Camera Frame Server
            if (sd.GetMediaTypeHandler(out var mth) >= 0 && mth != null)
            {
                mth.SetCurrentMediaType(_mediaType);
            }
            var sdAttrs = (IMFAttributes)sd;
            sdAttrs.SetGUID(ref kCat, ref vCat);
            sdAttrs.SetUINT32(ref kSid, 0);
            sdAttrs.SetUINT32(ref kShared, 1);
            sdAttrs.SetUINT32(ref kFsTypes, 1);
            sdAttrs.SetUINT32(ref kMaxBuf, 4);
        }
        finally
        {
            Marshal.Release(mtPtr0);
            Marshal.Release(mtPtr1);
            Marshal.Release(mtPtr2);
            Marshal.Release(mtPtr3);
        }
    }

    public void ConfigureNegotiatedFormat(int width, int height, int fpsNum, int fpsDen)
    {
        lock (_lock)
        {
            if (width <= 0 || height <= 0 || fpsNum <= 0 || fpsDen <= 0) return;
            _width = width;
            _height = height;
            _fpsNum = fpsNum;
            _fpsDen = fpsDen;
            _frameDuration100Ns = 10_000_000L * Math.Max(1, fpsDen) / Math.Max(1, fpsNum);
            int needed = width * height * 3 / 2;
            if (_frameScratch.Length < needed) _frameScratch = new byte[needed];
            else if (_frameScratch.Length != needed) _frameScratch = new byte[needed];
        }
    }

    private static IMFMediaType CreateNv12MediaType(int width, int height, int fpsNum, int fpsDen)
    {
        int hr = MfNative.MFCreateMediaType(out var mt);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        Guid major = MfGuids.MFMediaType_Video;
        Guid subtype = MfGuids.MFVideoFormat_NV12;
        Guid keyMajor = MfGuids.MF_MT_MAJOR_TYPE;
        Guid keySub = MfGuids.MF_MT_SUBTYPE;
        Guid keySize = MfGuids.MF_MT_FRAME_SIZE;
        Guid keyRate = MfGuids.MF_MT_FRAME_RATE;
        Guid keyRateMin = MfGuids.MF_MT_FRAME_RATE_RANGE_MIN;
        Guid keyRateMax = MfGuids.MF_MT_FRAME_RATE_RANGE_MAX;
        Guid keyPar = MfGuids.MF_MT_PIXEL_ASPECT_RATIO;
        Guid keyInterlace = MfGuids.MF_MT_INTERLACE_MODE;
        Guid keyAllSamples = MfGuids.MF_MT_ALL_SAMPLES_INDEPENDENT;
        Guid keyFixed = MfGuids.MF_MT_FIXED_SIZE_SAMPLES;
        Guid keySampleSize = MfGuids.MF_MT_SAMPLE_SIZE;
        Guid keyStride = MfGuids.MF_MT_DEFAULT_STRIDE;
        Guid keyMatrix = MfGuids.MF_MT_YUV_MATRIX;
        Guid keyPrimaries = MfGuids.MF_MT_VIDEO_PRIMARIES;
        Guid keyTransfer = MfGuids.MF_MT_TRANSFER_FUNCTION;
        Guid keyRange = MfGuids.MF_MT_VIDEO_NOMINAL_RANGE;
        Guid keyCompressed = MfGuids.MF_MT_COMPRESSED;
        Guid keyAvgBitrate = MfGuids.MF_MT_AVG_BITRATE;

        ulong packedRate = ((ulong)(uint)fpsNum << 32) | (uint)fpsDen;
        uint sampleSize = (uint)(width * height * 3 / 2);
        uint avgBitrate = (uint)Math.Min(uint.MaxValue, (long)width * height * 12L * fpsNum / Math.Max(1, fpsDen));

        var mtAttrs = (IMFAttributes)mt;
        mtAttrs.SetGUID(ref keyMajor, ref major);
        mtAttrs.SetGUID(ref keySub, ref subtype);
        mtAttrs.SetUINT64(ref keySize, ((ulong)(uint)width << 32) | (uint)height);
        mtAttrs.SetUINT64(ref keyRate, packedRate);
        mtAttrs.SetUINT64(ref keyRateMin, packedRate);
        mtAttrs.SetUINT64(ref keyRateMax, packedRate);
        mtAttrs.SetUINT64(ref keyPar, (1UL << 32) | 1UL);
        mtAttrs.SetUINT32(ref keyInterlace, 2); // MFVideoInterlace_Progressive
        mtAttrs.SetUINT32(ref keyAllSamples, 1);
        mtAttrs.SetUINT32(ref keyFixed, 1);
        mtAttrs.SetUINT32(ref keySampleSize, sampleSize);
        mtAttrs.SetUINT32(ref keyStride, (uint)width);
        mtAttrs.SetUINT32(ref keyCompressed, 0);
        mtAttrs.SetUINT32(ref keyAvgBitrate, avgBitrate);
        mtAttrs.SetUINT32(ref keyMatrix, 1);    // MFVideoTransferMatrix_BT709
        mtAttrs.SetUINT32(ref keyPrimaries, 2); // MFVideoPrimaries_BT709
        mtAttrs.SetUINT32(ref keyTransfer, 5);  // MFVideoTransFunc_709
        mtAttrs.SetUINT32(ref keyRange, 2);     // MFNominalRange_16_235
        return mt;
    }

    public int GetEvent(uint dwFlags, out IMFMediaEvent? ppEvent)
    {
        lock (_lock)
        {
            if (_shutdown) { ppEvent = null; return MF_E_SHUTDOWN; }
        }
        return _eventQueue.GetEvent(dwFlags, out ppEvent);
    }

    public int BeginGetEvent(IMFAsyncCallback pCallback, object? punkState)
    {
        lock (_lock) { if (_shutdown) return MF_E_SHUTDOWN; }
        return _eventQueue.BeginGetEvent(pCallback, punkState);
    }

    public int EndGetEvent(IMFAsyncResult pResult, out IMFMediaEvent? ppEvent)
    {
        lock (_lock) { if (_shutdown) { ppEvent = null; return MF_E_SHUTDOWN; } }
        return _eventQueue.EndGetEvent(pResult, out ppEvent);
    }

    public int QueueEvent(uint met, ref Guid guidExtendedType, int hrStatus, nint pvValue)
    {
        lock (_lock) { if (_shutdown) return MF_E_SHUTDOWN; }
        return _eventQueue.QueueEventParamVar(met, ref guidExtendedType, hrStatus, pvValue);
    }

    public int GetMediaSource(out IMFMediaSource? ppMediaSource)
    {
        lock (_lock)
        {
            if (_shutdown) { ppMediaSource = null; return MF_E_SHUTDOWN; }
            ppMediaSource = _source;
            return 0;
        }
    }

    public int GetStreamDescriptor(out IMFStreamDescriptor? ppStreamDescriptor)
    {
        lock (_lock)
        {
            if (_shutdown) { ppStreamDescriptor = null; return MF_E_SHUTDOWN; }
            ppStreamDescriptor = StreamDescriptor;
            return 0;
        }
    }

    /// <summary>
    /// Legge il prossimo frame live da SharedCameraFrameBus separando clock sorgente,
    /// tempo di arrivo locale (QPC) e timestamp Media Foundation di uscita.
    /// - Rileva producer fermo oltre StaleProducerThresholdMs (500 ms) emettendo stato neutro.
    /// - Ridimensiona automaticamente NV12 (es. 3840x2160 -> 1920x1080) senza scartare il contenuto.
    /// - Riancora PTS senza regressioni su nuova epoch o salto indietro del clock sorgente.
    /// - Avanza sempre PTS su frame duplicati incrementando DuplicateFramesCount.
    /// </summary>
    public bool TryPullNextNv12Frame(out byte[] nv12Data, out int dataLength, out long pts100Ns, out bool isLive)
    {
        isLive = false;
        LastFrameDiscontinuity = false;

        if (_bus != null)
        {
            var status = _bus.TryReadFrameDetailed(out var hdr, _readScratch, out int read);
            LastReadStatus = status;

            if (status == FrameBusReadStatus.Ok &&
                hdr.Format == VirtualCameraPixelFormat.Nv12Rec709 &&
                hdr.Width > 0 && hdr.Height > 0)
            {
                bool isStale = hdr.PublishedQpcTicks > 0 &&
                               System.Diagnostics.Stopwatch.GetElapsedTime(hdr.PublishedQpcTicks).TotalMilliseconds > StaleProducerThresholdMs;
                if (!isStale)
                {
                    int srcStride = hdr.Stride >= hdr.Width ? (int)hdr.Stride : (int)hdr.Width;
                    int minNeeded = srcStride * (int)hdr.Height * 3 / 2;
                    if (read >= minNeeded)
                    {
                        _lastFrameUpscaled = hdr.Width < (uint)_width || hdr.Height < (uint)_height;
                        if (hdr.Width == (uint)_width && hdr.Height == (uint)_height && srcStride == _width)
                        {
                            Buffer.BlockCopy(_readScratch, 0, _frameScratch, 0, _frameScratch.Length);
                        }
                        else
                        {
                            ScaleNv12(_readScratch, (int)hdr.Width, (int)hdr.Height, srcStride, _frameScratch, _width, _height);
                        }

                        long nextPts;
                        if (!_hasAnchor)
                        {
                            _hasAnchor = true;
                            _lastEpoch = hdr.Epoch;
                            _lastFrameId = hdr.FrameId;
                            _sourcePtsBase = hdr.Pts100Ns;
                            _sinkPtsBase = hdr.Pts100Ns > 0 ? hdr.Pts100Ns : _frameDuration100Ns;
                            _lastSourcePts100Ns = hdr.Pts100Ns;
                            nextPts = _sinkPtsBase;
                        }
                        else if (hdr.Epoch != _lastEpoch || hdr.Pts100Ns < _lastSourcePts100Ns)
                        {
                            // Discontinuità di epoch o clock sorgente: riancora senza regressione
                            _lastEpoch = hdr.Epoch;
                            _lastFrameId = hdr.FrameId;
                            _sourcePtsBase = hdr.Pts100Ns;
                            _sinkPtsBase = _lastOutputPts100Ns + _frameDuration100Ns;
                            _lastSourcePts100Ns = hdr.Pts100Ns;
                            LastFrameDiscontinuity = true;
                            nextPts = _sinkPtsBase;
                        }
                        else if (hdr.FrameId == _lastFrameId && hdr.Pts100Ns == _lastSourcePts100Ns)
                        {
                            // Frame ripetuto: avanza comunque il timestamp di presentazione del sink
                            DuplicateFramesCount++;
                            nextPts = _lastOutputPts100Ns + _frameDuration100Ns;
                        }
                        else
                        {
                            _lastFrameId = hdr.FrameId;
                            _lastSourcePts100Ns = hdr.Pts100Ns;
                            long candidate = _sinkPtsBase + (hdr.Pts100Ns - _sourcePtsBase);
                            nextPts = candidate > _lastOutputPts100Ns ? candidate : (_lastOutputPts100Ns + _frameDuration100Ns);
                        }

                        _lastOutputPts100Ns = nextPts;
                        nv12Data = _frameScratch;
                        dataLength = _frameScratch.Length;
                        pts100Ns = nextPts;
                        isLive = true;
                        return true;
                    }
                }
                else
                {
                    LastReadStatus = FrameBusReadStatus.Timeout;
                }
            }
        }
        else
        {
            LastReadStatus = FrameBusReadStatus.Empty;
        }

        _lastFrameUpscaled = false;
        // Nessun fotogramma residuo congelato: emetti pattern neutro numerato / offline con PTS monotono
        var pattern = SharedCameraFrameBus.GenerateNumberedNv12Pattern(_width, _height, ++_fallbackSeq);
        Buffer.BlockCopy(pattern, 0, _frameScratch, 0, Math.Min(pattern.Length, _frameScratch.Length));
        nv12Data = _frameScratch;
        dataLength = _frameScratch.Length;
        pts100Ns = _lastOutputPts100Ns + _frameDuration100Ns;
        _lastOutputPts100Ns = pts100Ns;
        return true;
    }

    /// <summary>
    /// Ridimensionamento NV12 con filtro box 2x2 per downscale esatto 2:1 (es. 3840x2160 -> 1920x1080)
    /// e campionamento bilineare/nearest per altre dimensioni, preservando Y e UV e i bordi.
    /// </summary>
    public static void ScaleNv12(byte[] src, int srcW, int srcH, int srcStride, byte[] dst, int dstW, int dstH)
    {
        int srcUvOff = srcStride * srcH;
        int dstUvOff = dstW * dstH;

        if (srcW == dstW * 2 && srcH == dstH * 2)
        {
            // Fast 2x2 box downscale (es. 4K -> 1080p)
            for (int y = 0; y < dstH; y++)
            {
                int sy0 = (y * 2) * srcStride;
                int sy1 = sy0 + srcStride;
                int dy = y * dstW;
                for (int x = 0; x < dstW; x++)
                {
                    int sx = x * 2;
                    int sum = src[sy0 + sx] + src[sy0 + sx + 1] + src[sy1 + sx] + src[sy1 + sx + 1];
                    dst[dy + x] = (byte)((sum + 2) >> 2);
                }
            }
            int dstUvH = dstH / 2;
            for (int y = 0; y < dstUvH; y++)
            {
                int suv0 = srcUvOff + (y * 2) * srcStride;
                int suv1 = suv0 + srcStride;
                int duv = dstUvOff + y * dstW;
                for (int x = 0; x < dstW; x += 2)
                {
                    int sx = x * 2;
                    int uSum = src[suv0 + sx] + src[suv0 + sx + 2] + src[suv1 + sx] + src[suv1 + sx + 2];
                    int vSum = src[suv0 + sx + 1] + src[suv0 + sx + 3] + src[suv1 + sx + 1] + src[suv1 + sx + 3];
                    dst[duv + x] = (byte)((uSum + 2) >> 2);
                    dst[duv + x + 1] = (byte)((vSum + 2) >> 2);
                }
            }
            return;
        }

        // General scale (nearest-neighbor veloce con coordinate clamped)
        for (int y = 0; y < dstH; y++)
        {
            int sy = Math.Min(srcH - 1, (int)((long)y * srcH / dstH));
            int sRow = sy * srcStride;
            int dRow = y * dstW;
            for (int x = 0; x < dstW; x++)
            {
                int sx = Math.Min(srcW - 1, (int)((long)x * srcW / dstW));
                dst[dRow + x] = src[sRow + sx];
            }
        }
        int uvH = dstH / 2;
        int srcUvH = Math.Max(1, srcH / 2);
        for (int y = 0; y < uvH; y++)
        {
            int sy = Math.Min(srcUvH - 1, (int)((long)y * srcUvH / uvH));
            int sRow = srcUvOff + sy * srcStride;
            int dRow = dstUvOff + y * dstW;
            for (int x = 0; x < dstW; x += 2)
            {
                int sx = Math.Min(srcW - 2, ((int)((long)x * srcW / dstW)) & ~1);
                dst[dRow + x] = src[sRow + sx];
                dst[dRow + x + 1] = src[sRow + sx + 1];
            }
        }
    }

    public unsafe int RequestSample(object? pToken)
    {
        // Pacing ad alta risoluzione: consegna con 0 ms di attesa se sul bus c'e gia un nuovo FrameId/Epoch.
        if (_lastDeliveredQpcTicks > 0 && _running && !_shutdown)
        {
            long target100Ns = _frameDuration100Ns;
            while (_running && !_shutdown)
            {
                if (_bus != null &&
                    _bus.TryPeekLatestHeader(out var peek) == FrameBusReadStatus.Ok &&
                    (peek.Epoch != _lastEpoch || peek.FrameId != _lastFrameId))
                {
                    break;
                }
                double elapsedMs = System.Diagnostics.Stopwatch.GetElapsedTime(_lastDeliveredQpcTicks).TotalMilliseconds;
                double remainingMs = (target100Ns / 10_000.0) - elapsedMs;
                if (remainingMs <= 0.25) break;
                HighResSleepMs(Math.Min(2.0, remainingMs));
            }
        }

        lock (_lock)
        {
            if (_shutdown) return MF_E_SHUTDOWN;
            if (!_running) return 0;

            long prevDup = DuplicateFramesCount;
            TryPullNextNv12Frame(out byte[] data, out int len, out long pts100Ns, out bool isLive);
            bool wasDup = DuplicateFramesCount > prevDup;
            _lastDeliveredQpcTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            _consumerReadCount++;
            if (isLive)
            {
                if (!wasDup) _consumerUniqueFrames++;
            }
            else
            {
                _consumerFallbackFrames++;
            }
            _consumerFpsWindowFrames++;
            double fpsSec = System.Diagnostics.Stopwatch.GetElapsedTime(_consumerFpsWindowStart).TotalSeconds;
            if (fpsSec >= 0.5)
            {
                _consumerMeasuredFps = _consumerFpsWindowFrames / fpsSec;
                _consumerFpsWindowFrames = 0;
                _consumerFpsWindowStart = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            _bus?.UpdateConsumerTelemetry(new ConsumerTelemetryBlock
            {
                ReadCount = _consumerReadCount,
                UniqueFrames = _consumerUniqueFrames,
                DuplicateFrames = DuplicateFramesCount,
                FallbackFrames = _consumerFallbackFrames,
                LastReadQpcTicks = _lastDeliveredQpcTicks,
                Width = (uint)_width,
                Height = (uint)_height,
                Upscaled = _lastFrameUpscaled ? 1u : 0u,
                Fps = _consumerMeasuredFps,
                ConsumerPid = Environment.ProcessId,
                LastEpoch = _lastEpoch,
                LastFrameId = _lastFrameId
            });
            int hr = MfNative.MFCreate2DMediaBuffer((uint)_width, (uint)_height, 0x3231564Eu /* 'NV12' */, false, out var buffer);
            bool used2d = hr >= 0 && buffer != null;
            if (!used2d)
            {
                VcamDiagLog.Write($"MFCreate2DMediaBuffer fallback hr=0x{hr:X8} {_width}x{_height}");
                hr = MfNative.MFCreateMemoryBuffer((uint)len, out buffer);
                if (hr < 0 || buffer == null) return hr < 0 ? hr : unchecked((int)0x80004005);
            }
            var nonNullBuffer = buffer!;
            try
            {
                int copyHr;
                if (nonNullBuffer is IMF2DBuffer buf2d)
                {
                    fixed (byte* pSrc = data)
                    {
                        copyHr = buf2d.ContiguousCopyFrom((nint)pSrc, (uint)len);
                    }
                    if (copyHr < 0)
                    {
                        copyHr = buf2d.Lock2D(out nint scan0, out int pitch);
                        if (copyHr >= 0)
                        {
                            try
                            {
                                int rowWidth = _width;
                                int yRows = _height;
                                int uvRows = _height / 2;
                                int srcOff = 0;
                                for (int y = 0; y < yRows; y++)
                                {
                                    Marshal.Copy(data, srcOff, scan0 + (nint)y * pitch, rowWidth);
                                    srcOff += rowWidth;
                                }
                                nint uvBase = scan0 + (nint)yRows * pitch;
                                for (int y = 0; y < uvRows; y++)
                                {
                                    Marshal.Copy(data, srcOff, uvBase + (nint)y * pitch, rowWidth);
                                    srcOff += rowWidth;
                                }
                            }
                            finally
                            {
                                buf2d.Unlock2D();
                            }
                        }
                    }
                    if (copyHr < 0)
                    {
                        VcamDiagLog.Write($"IMF2DBuffer copy fail hr=0x{copyHr:X8}");
                        return copyHr;
                    }
                }
                else
                {
                    hr = nonNullBuffer.Lock(out nint dstPtr, out uint maxLen, out _);
                    if (hr < 0) return hr;
                    try
                    {
                        Marshal.Copy(data, 0, dstPtr, Math.Min(len, (int)maxLen));
                    }
                    finally
                    {
                        nonNullBuffer.Unlock();
                    }
                }
                nonNullBuffer.SetCurrentLength((uint)len);

                hr = MfNative.MFCreateSample(out var sample);
                if (hr < 0) return hr;
                try
                {
                    long mfPts = MfNative.MFGetSystemTime();
                    if (mfPts <= _lastMfSampleTime100Ns)
                        mfPts = _lastMfSampleTime100Ns + 1;
                    _lastMfSampleTime100Ns = mfPts;

                    sample.AddBuffer(nonNullBuffer);
                    sample.SetSampleTime(mfPts);
                    sample.SetSampleDuration(_frameDuration100Ns);
                    var sampleAttrs = (IMFAttributes)sample;
                    Guid keyClean = MfGuids.MFSampleExtension_CleanPoint;
                    sampleAttrs.SetUINT32(ref keyClean, 1);
                    if (LastFrameDiscontinuity)
                    {
                        Guid keyDisc = MfGuids.MFSampleExtension_Discontinuity;
                        sampleAttrs.SetUINT32(ref keyDisc, 1);
                    }
                    if (pToken != null)
                    {
                        Guid keyTok = MfGuids.MFSampleExtension_Token;
                        sampleAttrs.SetUnknown(ref keyTok, pToken);
                    }

                    nint sampleUnk = Marshal.GetIUnknownForObject(sample);
                    try
                    {
                        Guid empty = Guid.Empty;
                        int qhr = _eventQueue.QueueEventParamUnk(ME_MEDIA_SAMPLE, ref empty, 0, sampleUnk);
                        if (_consumerReadCount <= 5 || qhr < 0)
                        {
                            VcamDiagLog.Write($"RequestSample #{_consumerReadCount} 2d={used2d} {_width}x{_height} len={len} mfPts={mfPts} relPts={pts100Ns} live={isLive} qhr=0x{qhr:X8}");
                        }
                        return qhr;
                    }
                    finally
                    {
                        Marshal.Release(sampleUnk);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(sample);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(nonNullBuffer);
            }
        }
    }

    private static void HighResSleepMs(double ms)
    {
        long dueTime100Ns = -(long)Math.Max(1.0, ms * 10_000.0);
        nint hTimer = MfNative.CreateWaitableTimerExW(0, null, 0x00000002 /* CREATE_WAITABLE_TIMER_HIGH_RESOLUTION */, 0x1F0003 /* TIMER_ALL_ACCESS */);
        if (hTimer != 0)
        {
            try
            {
                if (MfNative.SetWaitableTimer(hTimer, in dueTime100Ns, 0, 0, 0, false))
                {
                    _ = MfNative.WaitForSingleObject(hTimer, 10);
                    return;
                }
            }
            finally
            {
                _ = MfNative.CloseHandle(hTimer);
            }
        }
        Thread.Sleep(1);
    }

    internal void Start(nint pvarStartPosition = 0)
    {
        lock (_lock)
        {
            if (_shutdown) return;
            _running = true;
            _streamState = 2;
            Guid empty = Guid.Empty;
            _eventQueue.QueueEventParamVar(ME_STREAM_STARTED, ref empty, 0, pvarStartPosition);
        }
    }

    internal void Pause()
    {
        lock (_lock)
        {
            if (_shutdown) return;
            _running = false;
            _streamState = 1;
            Guid empty = Guid.Empty;
            _eventQueue.QueueEventParamVar(ME_STREAM_PAUSED, ref empty, 0, 0);
        }
    }

    internal void Stop()
    {
        lock (_lock)
        {
            if (_shutdown) return;
            _running = false;
            _streamState = 0;
            Guid empty = Guid.Empty;
            _eventQueue.QueueEventParamVar(ME_STREAM_STOPPED, ref empty, 0, 0);
        }
    }

    internal void Shutdown()
    {
        lock (_lock)
        {
            if (_shutdown) return;
            _shutdown = true;
            _running = false;
            _eventQueue.Shutdown();
            if (_ownsBus) _bus?.Dispose();
        }
    }
}

internal static class MfGuids
{
    public static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00AA00389B71");
    public static readonly Guid MFVideoFormat_NV12 = new("3231564E-0000-0010-8000-00AA00389B71");
    public static readonly Guid MF_MT_MAJOR_TYPE = new("48EBA18E-F8C9-4687-BF11-0A74C9F96A8F");
    public static readonly Guid MF_MT_SUBTYPE = new("F7E34C9A-42E8-4714-B74B-CB29D72C35E5");
    public static readonly Guid MF_MT_FRAME_SIZE = new("1652C33D-D6B2-4012-B834-72030849A37D");
    public static readonly Guid MF_MT_FRAME_RATE = new("C459A2E8-3D2C-4E44-B132-FEE5156C7BB0");
    public static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("C6376A1E-8D0A-4027-BE45-6D9A0AD39BB6");
    public static readonly Guid MF_MT_INTERLACE_MODE = new("E2724BB8-E676-4806-B4B2-A8D6EFB44CCD");
    public static readonly Guid MF_MT_ALL_SAMPLES_INDEPENDENT = new("C9173739-5E56-461C-B713-46FB995CB95F");
    public static readonly Guid MFSampleExtension_Token = new("8294DA66-F328-4805-B551-00DEB4C57A61");
    public static readonly Guid MFSampleExtension_CleanPoint = new("9CDF01D8-A0F0-43BA-B077-EAA06CBD728A");
    public static readonly Guid MFSampleExtension_Discontinuity = new("9CDF01D9-A0F0-43BA-B077-EAA06CBD728A");
    public static readonly Guid MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME = new("60D0E559-52F8-4FA2-BBCE-ACDB34A8EC01");
    public static readonly Guid MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE = new("C60AC5FE-252A-478F-A0EF-BC8FA5F7CAD3");
    public static readonly Guid MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID = new("8AC3587A-4AE7-42D8-99E0-0A6013EEF90F");
    public static readonly Guid MF_DEVICESTREAM_STREAM_CATEGORY = new("2939E7B8-A62E-4579-B674-D4073DFABBBA");
    public static readonly Guid PINNAME_VIDEO_CAPTURE = new("FB6C4281-0353-11D1-905F-0000C0CC16BA");
    // Verificato in mfidl.h:17970 (era FF91 per typo)
    public static readonly Guid MF_DEVICESTREAM_STREAM_ID = new("11BD5120-D124-446B-88E6-17060257FFF9");
    public static readonly Guid MF_DEVICESTREAM_FRAMESERVER_SHARED = new("1CB378E9-B279-41D4-AF97-34A243E68320");
    public static readonly Guid MF_DEVICESTREAM_ATTRIBUTE_FRAMESOURCE_TYPES = new("17145FD1-1B2B-423C-8001-2B6833ED3588");
    public static readonly Guid MF_DEVICESTREAM_MAX_FRAME_BUFFERS = new("1684CEBE-3175-4985-882C-0EFD3E8AC11E");
    public static readonly Guid MF_MT_DEFAULT_STRIDE = new("644B4E48-1E02-4516-B0EB-C01CA9D49AC6");
    public static readonly Guid MF_MT_FIXED_SIZE_SAMPLES = new("B8EBEFAF-B718-4E04-B0A9-116775E3321B");
    public static readonly Guid MF_MT_SAMPLE_SIZE = new("DAD3AB78-1990-408B-BCE2-EBA673DACC10");
    public static readonly Guid MF_MT_FRAME_RATE_RANGE_MIN = new("D2E7558C-DC1F-403F-9A72-D28BB1EB3B5E");
    public static readonly Guid MF_MT_FRAME_RATE_RANGE_MAX = new("E3371D41-B4CF-4A05-BD4E-20B88BB2C4D6");
    public static readonly Guid MF_MT_YUV_MATRIX = new("3E23D450-2C75-4D25-A00E-B91670D12327");
    public static readonly Guid MF_MT_VIDEO_PRIMARIES = new("DBFBE4D7-0740-4EE0-8192-850AB0E21935");
    public static readonly Guid MF_MT_TRANSFER_FUNCTION = new("5FB0FCE9-BE5C-4935-A811-EC838F8EED93");
    public static readonly Guid MF_MT_VIDEO_NOMINAL_RANGE = new("C21B8EE5-B956-4071-8DAF-325EDF5CAB11");
    public static readonly Guid MF_MT_AVG_BITRATE = new("20332624-FB0D-4D9E-BD0D-CBF6786C102E");
    public static readonly Guid MF_MT_COMPRESSED = new("3AFD0CEE-18F2-4BA5-A110-8BEA502E1F92");
}

internal static class VcamDiagLog
{
    private const string LogPath = @"C:\ProgramData\VOCE Studio\Bus\vcam_diag.log";
    private const int MaxLinesPerProcess = 60;
    private static int _linesWritten;
    private static readonly object Gate = new();

    public static void Write(string message)
    {
        if (Interlocked.Increment(ref _linesWritten) > MaxLinesPerProcess) return;
        try
        {
            lock (Gate)
            {
                string? dir = Path.GetDirectoryName(LogPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(LogPath, $"{DateTime.UtcNow:HH:mm:ss.fff} pid={Environment.ProcessId} {message}{Environment.NewLine}");
            }
        }
        catch { }
    }
}

internal static class MfNative
{
    private const uint MF_VERSION = 0x00020070;
    private static int _started;

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(uint version, uint dwFlags);

    public static void EnsureStarted()
    {
        if (Interlocked.CompareExchange(ref _started, 1, 0) == 0)
        {
            _ = MFStartup(MF_VERSION, 1); // MFSTARTUP_LITE
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern nint CreateWaitableTimerExW(nint lpTimerAttributes, string? lpTimerName, uint dwFlags, uint dwDesiredAccess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWaitableTimer(nint hTimer, in long lpDueTime, int lPeriod, nint pfnCompletionRoutine, nint lpArgToCompletionRoutine, [MarshalAs(UnmanagedType.Bool)] bool fResume);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(nint hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(nint hObject);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateAttributes(out IMFAttributes ppMFAttributes, uint cInitialSize);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateEventQueue(out IMFMediaEventQueue ppMediaEventQueue);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateMediaType(out IMFMediaType ppMFType);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateSample(out IMFSample ppIMFSample);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateMemoryBuffer(uint cbMaxLength, out IMFMediaBuffer ppBuffer);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreate2DMediaBuffer(
        uint dwWidth,
        uint dwHeight,
        uint dwFourCC,
        [MarshalAs(UnmanagedType.Bool)] bool fBottomUp,
        out IMFMediaBuffer ppBuffer);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern long MFGetSystemTime();

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateStreamDescriptor(
        uint dwStreamIdentifier,
        uint cMediaTypes,
        nint[] apMediaTypes,
        out IMFStreamDescriptor ppDescriptor);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreatePresentationDescriptor(
        uint cStreamDescriptors,
        nint[] apStreamDescriptors,
        out IMFPresentationDescriptor ppPresentationDescriptor);
}

#region Minimal Media Foundation COM Interfaces (exact SDK vtable order)

[ComImport, Guid("2CD2D921-C447-44A7-A13C-4ADABFC247E3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFAttributes
{
    [PreserveSig] int GetItem(ref Guid guidKey, nint pValue);
    [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
    [PreserveSig] int CompareItem(ref Guid guidKey, nint Value, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
    [PreserveSig] int Compare(IMFAttributes pTheirs, int MatchType, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
    [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
    [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
    [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
    [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
    [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
    [PreserveSig] int GetString(ref Guid guidKey, nint pwszValue, uint cchBufSize, out uint pcchLength);
    [PreserveSig] int GetAllocatedString(ref Guid guidKey, out nint ppwszValue, out uint pcchLength);
    [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
    [PreserveSig] int GetBlob(ref Guid guidKey, [Out] byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
    [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out nint ppBuf, out uint pcbSize);
    [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out nint ppv);
    [PreserveSig] int SetItem(ref Guid guidKey, nint Value);
    [PreserveSig] int DeleteItem(ref Guid guidKey);
    [PreserveSig] int DeleteAllItems();
    [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
    [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
    [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
    [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
    [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
    [PreserveSig] int SetBlob(ref Guid guidKey, [In] byte[] pBuf, uint cbBufSize);
    [PreserveSig] int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object? pUnknown);
    [PreserveSig] int LockStore();
    [PreserveSig] int UnlockStore();
    [PreserveSig] int GetCount(out uint pcItems);
    [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, nint pValue);
    [PreserveSig] int CopyAllItems(IMFAttributes pDest);
}

[ComImport, Guid("7FEE9E9A-4A89-47A6-899C-B6A53A70FB67"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFActivate : IMFAttributes
{
    [PreserveSig] new int GetItem(ref Guid guidKey, nint pValue);
    [PreserveSig] new int GetItemType(ref Guid guidKey, out int pType);
    [PreserveSig] new int CompareItem(ref Guid guidKey, nint Value, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
    [PreserveSig] new int Compare(IMFAttributes pTheirs, int MatchType, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
    [PreserveSig] new int GetUINT32(ref Guid guidKey, out uint punValue);
    [PreserveSig] new int GetUINT64(ref Guid guidKey, out ulong punValue);
    [PreserveSig] new int GetDouble(ref Guid guidKey, out double pfValue);
    [PreserveSig] new int GetGUID(ref Guid guidKey, out Guid pguidValue);
    [PreserveSig] new int GetStringLength(ref Guid guidKey, out uint pcchLength);
    [PreserveSig] new int GetString(ref Guid guidKey, nint pwszValue, uint cchBufSize, out uint pcchLength);
    [PreserveSig] new int GetAllocatedString(ref Guid guidKey, out nint ppwszValue, out uint pcchLength);
    [PreserveSig] new int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
    [PreserveSig] new int GetBlob(ref Guid guidKey, [Out] byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
    [PreserveSig] new int GetAllocatedBlob(ref Guid guidKey, out nint ppBuf, out uint pcbSize);
    [PreserveSig] new int GetUnknown(ref Guid guidKey, ref Guid riid, out nint ppv);
    [PreserveSig] new int SetItem(ref Guid guidKey, nint Value);
    [PreserveSig] new int DeleteItem(ref Guid guidKey);
    [PreserveSig] new int DeleteAllItems();
    [PreserveSig] new int SetUINT32(ref Guid guidKey, uint unValue);
    [PreserveSig] new int SetUINT64(ref Guid guidKey, ulong unValue);
    [PreserveSig] new int SetDouble(ref Guid guidKey, double fValue);
    [PreserveSig] new int SetGUID(ref Guid guidKey, ref Guid guidValue);
    [PreserveSig] new int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
    [PreserveSig] new int SetBlob(ref Guid guidKey, [In] byte[] pBuf, uint cbBufSize);
    [PreserveSig] new int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object? pUnknown);
    [PreserveSig] new int LockStore();
    [PreserveSig] new int UnlockStore();
    [PreserveSig] new int GetCount(out uint pcItems);
    [PreserveSig] new int GetItemByIndex(uint unIndex, out Guid pguidKey, nint pValue);
    [PreserveSig] new int CopyAllItems(IMFAttributes pDest);

    [PreserveSig] int ActivateObject(ref Guid riid, out nint ppv);
    [PreserveSig] int ShutdownObject();
    [PreserveSig] int DetachObject();
}

[ComImport, Guid("2CD0BD52-BCD5-4B89-B62C-EADC0C031E7D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFMediaEventGenerator
{
    [PreserveSig] int GetEvent(uint dwFlags, out IMFMediaEvent? ppEvent);
    [PreserveSig] int BeginGetEvent(IMFAsyncCallback pCallback, [MarshalAs(UnmanagedType.IUnknown)] object? punkState);
    [PreserveSig] int EndGetEvent(IMFAsyncResult pResult, out IMFMediaEvent? ppEvent);
    [PreserveSig] int QueueEvent(uint met, ref Guid guidExtendedType, int hrStatus, nint pvValue);
}

[ComImport, Guid("279A808D-AEC7-40C8-9C6B-A6B492C78A66"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFMediaSource : IMFMediaEventGenerator
{
    [PreserveSig] new int GetEvent(uint dwFlags, out IMFMediaEvent? ppEvent);
    [PreserveSig] new int BeginGetEvent(IMFAsyncCallback pCallback, [MarshalAs(UnmanagedType.IUnknown)] object? punkState);
    [PreserveSig] new int EndGetEvent(IMFAsyncResult pResult, out IMFMediaEvent? ppEvent);
    [PreserveSig] new int QueueEvent(uint met, ref Guid guidExtendedType, int hrStatus, nint pvValue);

    [PreserveSig] int GetCharacteristics(out uint pdwCharacteristics);
    [PreserveSig] int CreatePresentationDescriptor(out IMFPresentationDescriptor? ppPresentationDescriptor);
    [PreserveSig] int Start(IMFPresentationDescriptor pPresentationDescriptor, nint pguidTimeFormat, nint pvarStartPosition);
    [PreserveSig] int Stop();
    [PreserveSig] int Pause();
    [PreserveSig] int Shutdown();
}

[ComImport, Guid("3C9B2EB9-86D5-4514-A394-F56664F9F0D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFMediaSourceEx : IMFMediaSource
{
    [PreserveSig] new int GetEvent(uint dwFlags, out IMFMediaEvent? ppEvent);
    [PreserveSig] new int BeginGetEvent(IMFAsyncCallback pCallback, [MarshalAs(UnmanagedType.IUnknown)] object? punkState);
    [PreserveSig] new int EndGetEvent(IMFAsyncResult pResult, out IMFMediaEvent? ppEvent);
    [PreserveSig] new int QueueEvent(uint met, ref Guid guidExtendedType, int hrStatus, nint pvValue);

    [PreserveSig] new int GetCharacteristics(out uint pdwCharacteristics);
    [PreserveSig] new int CreatePresentationDescriptor(out IMFPresentationDescriptor? ppPresentationDescriptor);
    [PreserveSig] new int Start(IMFPresentationDescriptor pPresentationDescriptor, nint pguidTimeFormat, nint pvarStartPosition);
    [PreserveSig] new int Stop();
    [PreserveSig] new int Pause();
    [PreserveSig] new int Shutdown();

    [PreserveSig] int GetSourceAttributes(out IMFAttributes? ppAttributes);
    [PreserveSig] int GetStreamAttributes(uint dwStreamIdentifier, out IMFAttributes? ppAttributes);
    [PreserveSig] int SetD3DManager([MarshalAs(UnmanagedType.IUnknown)] object? pManager);
}

[ComImport, Guid("FBB03414-D13B-4786-8319-5AC51FC0A136"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFMediaSource2 : IMFMediaSourceEx
{
    [PreserveSig] new int GetEvent(uint dwFlags, out IMFMediaEvent? ppEvent);
    [PreserveSig] new int BeginGetEvent(IMFAsyncCallback pCallback, [MarshalAs(UnmanagedType.IUnknown)] object? punkState);
    [PreserveSig] new int EndGetEvent(IMFAsyncResult pResult, out IMFMediaEvent? ppEvent);
    [PreserveSig] new int QueueEvent(uint met, ref Guid guidExtendedType, int hrStatus, nint pvValue);

    [PreserveSig] new int GetCharacteristics(out uint pdwCharacteristics);
    [PreserveSig] new int CreatePresentationDescriptor(out IMFPresentationDescriptor? ppPresentationDescriptor);
    [PreserveSig] new int Start(IMFPresentationDescriptor pPresentationDescriptor, nint pguidTimeFormat, nint pvarStartPosition);
    [PreserveSig] new int Stop();
    [PreserveSig] new int Pause();
    [PreserveSig] new int Shutdown();

    [PreserveSig] new int GetSourceAttributes(out IMFAttributes? ppAttributes);
    [PreserveSig] new int GetStreamAttributes(uint dwStreamIdentifier, out IMFAttributes? ppAttributes);
    [PreserveSig] new int SetD3DManager([MarshalAs(UnmanagedType.IUnknown)] object? pManager);

    [PreserveSig] int SetMediaType(uint dwStreamID, IMFMediaType pMediaType);
}

[ComImport, Guid("FA993888-4383-415A-A930-DD472A8CF6F7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFGetService
{
    [PreserveSig] int GetService(ref Guid guidService, ref Guid riid, out nint ppvObject);
}

[ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IKsControl
{
    [PreserveSig] int KsProperty(nint property, uint propertyLength, nint propertyData, uint dataLength, out uint bytesReturned);
    [PreserveSig] int KsMethod(nint method, uint methodLength, nint methodData, uint dataLength, out uint bytesReturned);
    [PreserveSig] int KsEvent(nint evt, uint eventLength, nint eventData, uint dataLength, out uint bytesReturned);
}

[ComImport, Guid("D182108F-4EC6-443F-AA42-A71106EC825F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFMediaStream : IMFMediaEventGenerator
{
    [PreserveSig] new int GetEvent(uint dwFlags, out IMFMediaEvent? ppEvent);
    [PreserveSig] new int BeginGetEvent(IMFAsyncCallback pCallback, [MarshalAs(UnmanagedType.IUnknown)] object? punkState);
    [PreserveSig] new int EndGetEvent(IMFAsyncResult pResult, out IMFMediaEvent? ppEvent);
    [PreserveSig] new int QueueEvent(uint met, ref Guid guidExtendedType, int hrStatus, nint pvValue);

    [PreserveSig] int GetMediaSource(out IMFMediaSource? ppMediaSource);
    [PreserveSig] int GetStreamDescriptor(out IMFStreamDescriptor? ppStreamDescriptor);
    [PreserveSig] int RequestSample([MarshalAs(UnmanagedType.IUnknown)] object? pToken);
}

[ComImport, Guid("C5BC37D6-75C7-46A1-A132-81B5F723C20F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFMediaStream2 : IMFMediaStream
{
    [PreserveSig] new int GetEvent(uint dwFlags, out IMFMediaEvent? ppEvent);
    [PreserveSig] new int BeginGetEvent(IMFAsyncCallback pCallback, [MarshalAs(UnmanagedType.IUnknown)] object? punkState);
    [PreserveSig] new int EndGetEvent(IMFAsyncResult pResult, out IMFMediaEvent? ppEvent);
    [PreserveSig] new int QueueEvent(uint met, ref Guid guidExtendedType, int hrStatus, nint pvValue);

    [PreserveSig] new int GetMediaSource(out IMFMediaSource? ppMediaSource);
    [PreserveSig] new int GetStreamDescriptor(out IMFStreamDescriptor? ppStreamDescriptor);
    [PreserveSig] new int RequestSample([MarshalAs(UnmanagedType.IUnknown)] object? pToken);

    [PreserveSig] int SetStreamState(int value);
    [PreserveSig] int GetStreamState(out int value);
}

[ComImport, Guid("DF598932-F10C-4E39-BBA2-C308F101DAA3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFMediaEvent { }

[ComImport, Guid("A27003CF-2354-4F2A-8D6A-AB7CFF15437E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFAsyncCallback { }

[ComImport, Guid("AC6B7889-0740-4D51-8619-905994A55CC6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFAsyncResult { }

[ComImport, Guid("36F846FC-2256-48B6-B58E-E2B638316581"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFMediaEventQueue
{
    [PreserveSig] int GetEvent(uint dwFlags, out IMFMediaEvent? ppEvent);
    [PreserveSig] int BeginGetEvent(IMFAsyncCallback pCallback, [MarshalAs(UnmanagedType.IUnknown)] object? punkState);
    [PreserveSig] int EndGetEvent(IMFAsyncResult pResult, out IMFMediaEvent? ppEvent);
    [PreserveSig] int QueueEvent(IMFMediaEvent pEvent);
    [PreserveSig] int QueueEventParamVar(uint met, ref Guid guidExtendedType, int hrStatus, nint pvValue);
    [PreserveSig] int QueueEventParamUnk(uint met, ref Guid guidExtendedType, int hrStatus, nint pUnk);
    [PreserveSig] int Shutdown();
}

[ComImport, Guid("03CB2711-24D7-4DB6-A17F-F3A7A479A536"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFPresentationDescriptor : IMFAttributes
{
    [PreserveSig] new int GetItem(ref Guid guidKey, nint pValue);
    [PreserveSig] new int GetItemType(ref Guid guidKey, out int pType);
    [PreserveSig] new int CompareItem(ref Guid guidKey, nint Value, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
    [PreserveSig] new int Compare(IMFAttributes pTheirs, int MatchType, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
    [PreserveSig] new int GetUINT32(ref Guid guidKey, out uint punValue);
    [PreserveSig] new int GetUINT64(ref Guid guidKey, out ulong punValue);
    [PreserveSig] new int GetDouble(ref Guid guidKey, out double pfValue);
    [PreserveSig] new int GetGUID(ref Guid guidKey, out Guid pguidValue);
    [PreserveSig] new int GetStringLength(ref Guid guidKey, out uint pcchLength);
    [PreserveSig] new int GetString(ref Guid guidKey, nint pwszValue, uint cchBufSize, out uint pcchLength);
    [PreserveSig] new int GetAllocatedString(ref Guid guidKey, out nint ppwszValue, out uint pcchLength);
    [PreserveSig] new int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
    [PreserveSig] new int GetBlob(ref Guid guidKey, [Out] byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
    [PreserveSig] new int GetAllocatedBlob(ref Guid guidKey, out nint ppBuf, out uint pcbSize);
    [PreserveSig] new int GetUnknown(ref Guid guidKey, ref Guid riid, out nint ppv);
    [PreserveSig] new int SetItem(ref Guid guidKey, nint Value);
    [PreserveSig] new int DeleteItem(ref Guid guidKey);
    [PreserveSig] new int DeleteAllItems();
    [PreserveSig] new int SetUINT32(ref Guid guidKey, uint unValue);
    [PreserveSig] new int SetUINT64(ref Guid guidKey, ulong unValue);
    [PreserveSig] new int SetDouble(ref Guid guidKey, double fValue);
    [PreserveSig] new int SetGUID(ref Guid guidKey, ref Guid guidValue);
    [PreserveSig] new int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
    [PreserveSig] new int SetBlob(ref Guid guidKey, [In] byte[] pBuf, uint cbBufSize);
    [PreserveSig] new int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object? pUnknown);
    [PreserveSig] new int LockStore();
    [PreserveSig] new int UnlockStore();
    [PreserveSig] new int GetCount(out uint pcItems);
    [PreserveSig] new int GetItemByIndex(uint unIndex, out Guid pguidKey, nint pValue);
    [PreserveSig] new int CopyAllItems(IMFAttributes pDest);

    [PreserveSig] int GetStreamDescriptorCount(out uint pdwDescriptorCount);
    [PreserveSig] int GetStreamDescriptorByIndex(uint dwIndex, [MarshalAs(UnmanagedType.Bool)] out bool pfSelected, out IMFStreamDescriptor? ppDescriptor);
    [PreserveSig] int SelectStream(uint dwDescriptorIndex);
    [PreserveSig] int DeselectStream(uint dwDescriptorIndex);
    [PreserveSig] int Clone(out IMFPresentationDescriptor? ppPresentationDescriptor);
}

[ComImport, Guid("E93DCF6C-4B07-4E1E-8123-AA16ED6EADF5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFMediaTypeHandler
{
    [PreserveSig] int IsMediaTypeSupported(IMFMediaType pMediaType, out IMFMediaType? ppMediaType);
    [PreserveSig] int GetMediaTypeCount(out uint pdwTypeCount);
    [PreserveSig] int GetMediaTypeByIndex(uint dwIndex, out IMFMediaType? ppType);
    [PreserveSig] int SetCurrentMediaType(IMFMediaType pMediaType);
    [PreserveSig] int GetCurrentMediaType(out IMFMediaType? ppMediaType);
    [PreserveSig] int GetMajorType(out Guid pguidMajorType);
}

[ComImport, Guid("56C03D9C-9DBB-45F5-AB4B-D80F47C05938"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFStreamDescriptor : IMFAttributes
{
    [PreserveSig] new int GetItem(ref Guid guidKey, nint pValue);
    [PreserveSig] new int GetItemType(ref Guid guidKey, out int pType);
    [PreserveSig] new int CompareItem(ref Guid guidKey, nint Value, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
    [PreserveSig] new int Compare(IMFAttributes pTheirs, int MatchType, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
    [PreserveSig] new int GetUINT32(ref Guid guidKey, out uint punValue);
    [PreserveSig] new int GetUINT64(ref Guid guidKey, out ulong punValue);
    [PreserveSig] new int GetDouble(ref Guid guidKey, out double pfValue);
    [PreserveSig] new int GetGUID(ref Guid guidKey, out Guid pguidValue);
    [PreserveSig] new int GetStringLength(ref Guid guidKey, out uint pcchLength);
    [PreserveSig] new int GetString(ref Guid guidKey, nint pwszValue, uint cchBufSize, out uint pcchLength);
    [PreserveSig] new int GetAllocatedString(ref Guid guidKey, out nint ppwszValue, out uint pcchLength);
    [PreserveSig] new int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
    [PreserveSig] new int GetBlob(ref Guid guidKey, [Out] byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
    [PreserveSig] new int GetAllocatedBlob(ref Guid guidKey, out nint ppBuf, out uint pcbSize);
    [PreserveSig] new int GetUnknown(ref Guid guidKey, ref Guid riid, out nint ppv);
    [PreserveSig] new int SetItem(ref Guid guidKey, nint Value);
    [PreserveSig] new int DeleteItem(ref Guid guidKey);
    [PreserveSig] new int DeleteAllItems();
    [PreserveSig] new int SetUINT32(ref Guid guidKey, uint unValue);
    [PreserveSig] new int SetUINT64(ref Guid guidKey, ulong unValue);
    [PreserveSig] new int SetDouble(ref Guid guidKey, double fValue);
    [PreserveSig] new int SetGUID(ref Guid guidKey, ref Guid guidValue);
    [PreserveSig] new int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
    [PreserveSig] new int SetBlob(ref Guid guidKey, [In] byte[] pBuf, uint cbBufSize);
    [PreserveSig] new int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object? pUnknown);
    [PreserveSig] new int LockStore();
    [PreserveSig] new int UnlockStore();
    [PreserveSig] new int GetCount(out uint pcItems);
    [PreserveSig] new int GetItemByIndex(uint unIndex, out Guid pguidKey, nint pValue);
    [PreserveSig] new int CopyAllItems(IMFAttributes pDest);

    [PreserveSig] int GetStreamIdentifier(out uint pdwStreamIdentifier);
    [PreserveSig] int GetMediaTypeHandler(out IMFMediaTypeHandler? ppMediaTypeHandler);
}

[ComImport, Guid("44AE0FA8-EA31-4109-8D2E-4CAE4997C555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFMediaType : IMFAttributes { }

[ComImport, Guid("C40A00F2-B93A-4D80-AE8C-5A1C634F58E4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFSample : IMFAttributes
{
    [PreserveSig] new int GetItem(ref Guid guidKey, nint pValue);
    [PreserveSig] new int GetItemType(ref Guid guidKey, out int pType);
    [PreserveSig] new int CompareItem(ref Guid guidKey, nint Value, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
    [PreserveSig] new int Compare(IMFAttributes pTheirs, int MatchType, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
    [PreserveSig] new int GetUINT32(ref Guid guidKey, out uint punValue);
    [PreserveSig] new int GetUINT64(ref Guid guidKey, out ulong punValue);
    [PreserveSig] new int GetDouble(ref Guid guidKey, out double pfValue);
    [PreserveSig] new int GetGUID(ref Guid guidKey, out Guid pguidValue);
    [PreserveSig] new int GetStringLength(ref Guid guidKey, out uint pcchLength);
    [PreserveSig] new int GetString(ref Guid guidKey, nint pwszValue, uint cchBufSize, out uint pcchLength);
    [PreserveSig] new int GetAllocatedString(ref Guid guidKey, out nint ppwszValue, out uint pcchLength);
    [PreserveSig] new int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
    [PreserveSig] new int GetBlob(ref Guid guidKey, [Out] byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
    [PreserveSig] new int GetAllocatedBlob(ref Guid guidKey, out nint ppBuf, out uint pcbSize);
    [PreserveSig] new int GetUnknown(ref Guid guidKey, ref Guid riid, out nint ppv);
    [PreserveSig] new int SetItem(ref Guid guidKey, nint Value);
    [PreserveSig] new int DeleteItem(ref Guid guidKey);
    [PreserveSig] new int DeleteAllItems();
    [PreserveSig] new int SetUINT32(ref Guid guidKey, uint unValue);
    [PreserveSig] new int SetUINT64(ref Guid guidKey, ulong unValue);
    [PreserveSig] new int SetDouble(ref Guid guidKey, double fValue);
    [PreserveSig] new int SetGUID(ref Guid guidKey, ref Guid guidValue);
    [PreserveSig] new int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
    [PreserveSig] new int SetBlob(ref Guid guidKey, [In] byte[] pBuf, uint cbBufSize);
    [PreserveSig] new int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object? pUnknown);
    [PreserveSig] new int LockStore();
    [PreserveSig] new int UnlockStore();
    [PreserveSig] new int GetCount(out uint pcItems);
    [PreserveSig] new int GetItemByIndex(uint unIndex, out Guid pguidKey, nint pValue);
    [PreserveSig] new int CopyAllItems(IMFAttributes pDest);

    [PreserveSig] int GetSampleFlags(out uint pdwSampleFlags);
    [PreserveSig] int SetSampleFlags(uint dwSampleFlags);
    [PreserveSig] int GetSampleTime(out long phnsSampleTime);
    [PreserveSig] int SetSampleTime(long hnsSampleTime);
    [PreserveSig] int GetSampleDuration(out long phnsSampleDuration);
    [PreserveSig] int SetSampleDuration(long hnsSampleDuration);
    [PreserveSig] int GetBufferCount(out uint pdwBufferCount);
    [PreserveSig] int GetBufferByIndex(uint dwIndex, out IMFMediaBuffer ppBuffer);
    [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer ppBuffer);
    [PreserveSig] int AddBuffer(IMFMediaBuffer pBuffer);
    [PreserveSig] int RemoveBufferByIndex(uint dwIndex);
    [PreserveSig] int RemoveAllBuffers();
    [PreserveSig] int GetTotalLength(out uint pcbTotalLength);
    [PreserveSig] int CopyToBuffer(IMFMediaBuffer pBuffer);
}

[ComImport, Guid("045FA593-8799-42B8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFMediaBuffer
{
    [PreserveSig] int Lock(out nint ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
    [PreserveSig] int Unlock();
    [PreserveSig] int GetCurrentLength(out uint pcbCurrentLength);
    [PreserveSig] int SetCurrentLength(uint cbCurrentLength);
    [PreserveSig] int GetMaxLength(out uint pcbMaxLength);
}

[ComImport, Guid("7DC9D5F9-9ED9-44EC-9BBF-0600BB589FBB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMF2DBuffer
{
    [PreserveSig] int Lock2D(out nint pbScanline0, out int plPitch);
    [PreserveSig] int Unlock2D();
    [PreserveSig] int GetScanline0AndPitch(out nint pbScanline0, out int plPitch);
    [PreserveSig] int IsContiguousFormat([MarshalAs(UnmanagedType.Bool)] out bool pfIsContiguous);
    [PreserveSig] int GetContiguousLength(out uint pcbLength);
    [PreserveSig] int ContiguousCopyTo(nint pbDestBuffer, uint cbDestBuffer);
    [PreserveSig] int ContiguousCopyFrom(nint pbSrcBuffer, uint cbSrcBuffer);
}

#endregion
