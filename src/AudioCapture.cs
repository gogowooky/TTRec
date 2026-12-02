using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace TTRec
{
    public sealed class AudioChunkCapturedEventArgs : EventArgs
    {
        public AudioChunk Chunk { get; private set; }

        public AudioChunkCapturedEventArgs(AudioChunk chunk)
        {
            Chunk = chunk;
        }
    }

    public sealed class CaptureErrorEventArgs : EventArgs
    {
        public string Message { get; private set; }
        public int HResult { get; private set; }
        public Exception Exception { get; private set; }

        public CaptureErrorEventArgs(string message, int hResult, Exception exception)
        {
            Message = message;
            HResult = hResult;
            Exception = exception;
        }
    }

    public sealed class AudioCapture : IDisposable
    {
        private readonly ManualResetEvent _stopEvent = new ManualResetEvent(false);
        private readonly ManualResetEvent _initDoneEvent = new ManualResetEvent(false);
        private readonly ManualResetEvent _beginStreamEvent = new ManualResetEvent(false);

        private Thread _captureThread;
        private string _requestedDeviceId;
        private string _resolvedDeviceId;
        private string _resolvedDeviceName;
        private string _streamId;
        private AudioFormatInfo _captureFormat;
        private Exception _initException;
        private volatile bool _isCapturing;

        public event EventHandler<AudioChunkCapturedEventArgs> ChunkCaptured;
        public event EventHandler<CaptureErrorEventArgs> ErrorOccurred;

        public AudioFormatInfo CaptureFormat
        {
            get { return _captureFormat; }
        }

        public string ResolvedDeviceId
        {
            get { return _resolvedDeviceId; }
        }

        public string ResolvedDeviceName
        {
            get { return _resolvedDeviceName; }
        }

        public bool IsCapturing
        {
            get { return _isCapturing; }
        }

        public void Start(string deviceId, string streamId)
        {
            Prepare(deviceId, streamId);
            BeginStreaming();
        }

        public void Prepare(string deviceId, string streamId)
        {
            if (_captureThread != null)
            {
                throw new InvalidOperationException("AudioCapture is already running.");
            }

            _requestedDeviceId = deviceId ?? "";
            _streamId = string.IsNullOrEmpty(streamId) ? "loopback" : streamId;
            _initException = null;
            _captureFormat = null;
            _stopEvent.Reset();
            _initDoneEvent.Reset();
            _beginStreamEvent.Reset();

            _captureThread = new Thread(CaptureThreadMain);
            _captureThread.Name = "TTRec.WasapiLoopbackThread";
            _captureThread.IsBackground = true;
            _captureThread.Priority = ThreadPriority.AboveNormal;
            _captureThread.SetApartmentState(ApartmentState.MTA);
            _captureThread.Start();

            if (!_initDoneEvent.WaitOne(8000))
            {
                _stopEvent.Set();
                _beginStreamEvent.Set();
                throw new TimeoutException("WASAPI Loopback の初期化がタイムアウトしました。");
            }

            if (_initException != null)
            {
                CleanupThreadAfterFailure();
                throw new InvalidOperationException(_initException.Message, _initException);
            }
        }

        public void BeginStreaming()
        {
            _beginStreamEvent.Set();
        }

        public void Stop(int timeoutMs)
        {
            _stopEvent.Set();
            _beginStreamEvent.Set();
            Thread t = _captureThread;
            if (t != null)
            {
                if (!t.Join(timeoutMs > 0 ? timeoutMs : 5000))
                {
                    Diagnostics.LogWarning("AudioCapture thread join timed out.");
                }
                _captureThread = null;
            }
            _isCapturing = false;
        }

        public void Dispose()
        {
            try
            {
                Stop(3000);
            }
            catch
            {
            }
            _stopEvent.Close();
            _initDoneEvent.Close();
            _beginStreamEvent.Close();
        }

        private void CleanupThreadAfterFailure()
        {
            Thread t = _captureThread;
            if (t != null)
            {
                t.Join(2000);
                _captureThread = null;
            }
            _isCapturing = false;
        }

        private void CaptureThreadMain()
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            object captureAudioClientObj = null;
            IAudioClient captureAudioClient = null;
            object captureClientObj = null;
            IAudioCaptureClient captureClient = null;
            IntPtr mixFormatPtr = IntPtr.Zero;

            // Auxiliary silent renderer keeps the Windows Audio Engine clock running during silence
            object silentAudioClientObj = null;
            IAudioClient silentAudioClient = null;
            object silentRenderClientObj = null;
            IAudioRenderClient silentRenderClient = null;
            IntPtr silentMixFormatPtr = IntPtr.Zero;
            uint silentBufferFrames = 0;
            bool silentKeepAliveActive = false;

            bool captureStarted = false;
            bool silentStarted = false;

            try
            {
                enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());
                device = DeviceManager.ResolveRenderEndpoint(
                    enumerator,
                    _requestedDeviceId,
                    out _resolvedDeviceId,
                    out _resolvedDeviceName);

                Guid iidAudioClient = WasapiConstants.IID_IAudioClient;
                int hr = device.Activate(
                    ref iidAudioClient,
                    WasapiConstants.CLSCTX_ALL,
                    IntPtr.Zero,
                    out captureAudioClientObj);
                if (hr != WasapiConstants.S_OK || captureAudioClientObj == null)
                {
                    throw new InvalidOperationException(
                        string.Format("IAudioClient の有効化に失敗しました (0x{0:X8})。", hr));
                }
                captureAudioClient = (IAudioClient)captureAudioClientObj;

                hr = captureAudioClient.GetMixFormat(out mixFormatPtr);
                if (hr != WasapiConstants.S_OK || mixFormatPtr == IntPtr.Zero)
                {
                    throw new InvalidOperationException(
                        string.Format("再生デバイスの MixFormat 取得に失敗しました (0x{0:X8})。", hr));
                }

                _captureFormat = ParseMixFormat(mixFormatPtr);

                // 100 ms shared loopback buffer (10,000,000 hns = 1 sec -> 1,000,000 hns = 100 ms)
                long bufferDurationHns = 1000000L;
                hr = captureAudioClient.Initialize(
                    WasapiConstants.AUDCLNT_SHAREMODE_SHARED,
                    WasapiConstants.AUDCLNT_STREAMFLAGS_LOOPBACK,
                    bufferDurationHns,
                    0,
                    mixFormatPtr,
                    IntPtr.Zero);
                if (hr != WasapiConstants.S_OK)
                {
                    throw new InvalidOperationException(
                        string.Format("WASAPI Loopback の初期化に失敗しました (0x{0:X8})。排他モード使用中の可能性があります。", hr));
                }

                Guid iidCaptureClient = WasapiConstants.IID_IAudioCaptureClient;
                hr = captureAudioClient.GetService(ref iidCaptureClient, out captureClientObj);
                if (hr != WasapiConstants.S_OK || captureClientObj == null)
                {
                    throw new InvalidOperationException(
                        string.Format("IAudioCaptureClient の取得に失敗しました (0x{0:X8})。", hr));
                }
                captureClient = (IAudioCaptureClient)captureClientObj;

                // Try starting auxiliary silent render client so silence produces real-time silent packets
                silentKeepAliveActive = TryInitSilentRenderKeepAlive(
                    device,
                    out silentAudioClientObj,
                    out silentAudioClient,
                    out silentRenderClientObj,
                    out silentRenderClient,
                    out silentMixFormatPtr,
                    out silentBufferFrames);

                // Signal format & endpoint readiness before starting the stream
                _initDoneEvent.Set();

                // Wait until downstream recorder is ready (or Stop was called)
                _beginStreamEvent.WaitOne();
                if (_stopEvent.WaitOne(0))
                {
                    return;
                }

                if (silentKeepAliveActive)
                {
                    int hrSilentStart = silentAudioClient.Start();
                    if (hrSilentStart == WasapiConstants.S_OK)
                    {
                        silentStarted = true;
                    }
                    else
                    {
                        silentKeepAliveActive = false;
                        Diagnostics.LogWarning(string.Format("Silent keep-alive Start returned 0x{0:X8}; using timer fallback.", hrSilentStart));
                    }
                }

                hr = captureAudioClient.Start();
                if (hr != WasapiConstants.S_OK)
                {
                    throw new InvalidOperationException(
                        string.Format("WASAPI キャプチャ開始に失敗しました (0x{0:X8})。", hr));
                }
                captureStarted = true;
                _isCapturing = true;

                Diagnostics.LogInfo(string.Format(
                    "Capture started on '{0}' | Format: {1} | SilentKeepAlive: {2}",
                    _resolvedDeviceName,
                    _captureFormat,
                    silentKeepAliveActive));

                RunCaptureLoop(
                    captureClient,
                    silentKeepAliveActive ? silentAudioClient : null,
                    silentKeepAliveActive ? silentRenderClient : null,
                    silentBufferFrames);
            }
            catch (Exception ex)
            {
                if (!_initDoneEvent.WaitOne(0))
                {
                    _initException = ex;
                    _initDoneEvent.Set();
                }
                else
                {
                    Diagnostics.LogError("Unhandled error in WASAPI capture thread", ex);
                    RaiseError("音声取得中にエラーが発生しました: " + ex.Message, 0, ex);
                }
            }
            finally
            {
                _isCapturing = false;

                if (captureStarted && captureAudioClient != null)
                {
                    try { captureAudioClient.Stop(); } catch { }
                }
                if (silentStarted && silentAudioClient != null)
                {
                    try { silentAudioClient.Stop(); } catch { }
                }

                if (silentMixFormatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(silentMixFormatPtr);
                if (mixFormatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFormatPtr);

                if (silentRenderClientObj != null) Marshal.ReleaseComObject(silentRenderClientObj);
                if (silentAudioClientObj != null) Marshal.ReleaseComObject(silentAudioClientObj);
                if (captureClientObj != null) Marshal.ReleaseComObject(captureClientObj);
                if (captureAudioClientObj != null) Marshal.ReleaseComObject(captureAudioClientObj);
                if (device != null) Marshal.ReleaseComObject(device);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        private void RunCaptureLoop(
            IAudioCaptureClient captureClient,
            IAudioClient silentAudioClient,
            IAudioRenderClient silentRenderClient,
            uint silentBufferFrames)
        {
            long totalFramesCaptured = 0;
            long sequenceNumber = 0;
            Stopwatch wallClock = Stopwatch.StartNew();
            int blockAlign = _captureFormat.BlockAlign;
            int sampleRate = _captureFormat.SampleRate;

            while (!_stopEvent.WaitOne(10))
            {
                // Feed silent flags to keep-alive renderer if active
                if (silentAudioClient != null && silentRenderClient != null && silentBufferFrames > 0)
                {
                    uint padding;
                    if (silentAudioClient.GetCurrentPadding(out padding) == WasapiConstants.S_OK)
                    {
                        uint available = silentBufferFrames > padding ? (silentBufferFrames - padding) : 0;
                        if (available > 0)
                        {
                            IntPtr silentDataPtr;
                            if (silentRenderClient.GetBuffer(available, out silentDataPtr) == WasapiConstants.S_OK)
                            {
                                silentRenderClient.ReleaseBuffer(available, WasapiConstants.AUDCLNT_BUFFERFLAGS_SILENT);
                            }
                        }
                    }
                }

                uint nextPacketFrames = 0;
                int hr = captureClient.GetNextPacketSize(out nextPacketFrames);
                if (hr != WasapiConstants.S_OK)
                {
                    HandleCaptureHResultError(hr);
                    return;
                }

                bool gotAnyPacket = false;
                while (nextPacketFrames > 0)
                {
                    IntPtr dataPtr;
                    uint framesToRead;
                    int flags;
                    ulong devicePos;
                    ulong qpcPos;

                    hr = captureClient.GetBuffer(
                        out dataPtr,
                        out framesToRead,
                        out flags,
                        out devicePos,
                        out qpcPos);

                    if (hr != WasapiConstants.S_OK)
                    {
                        HandleCaptureHResultError(hr);
                        return;
                    }

                    if (framesToRead > 0)
                    {
                        gotAnyPacket = true;
                        bool isSilent = (flags & WasapiConstants.AUDCLNT_BUFFERFLAGS_SILENT) != 0;
                        int byteCount = (int)framesToRead * blockAlign;
                        byte[] copy = new byte[byteCount];

                        // Always copy BEFORE ReleaseBuffer
                        if (!isSilent && dataPtr != IntPtr.Zero && byteCount > 0)
                        {
                            Marshal.Copy(dataPtr, copy, 0, byteCount);
                        }

                        captureClient.ReleaseBuffer(framesToRead);

                        long relMs = (totalFramesCaptured * 1000L) / sampleRate;
                        AudioChunk chunk = new AudioChunk(
                            copy,
                            _captureFormat,
                            _streamId,
                            totalFramesCaptured,
                            relMs,
                            sequenceNumber++,
                            isSilent);

                        totalFramesCaptured += framesToRead;
                        EmitChunk(chunk);
                    }
                    else
                    {
                        captureClient.ReleaseBuffer(0);
                    }

                    hr = captureClient.GetNextPacketSize(out nextPacketFrames);
                    if (hr != WasapiConstants.S_OK)
                    {
                        HandleCaptureHResultError(hr);
                        return;
                    }
                }

                // Fallback silence padding when keep-alive renderer is unavailable and endpoint is idle
                if (!gotAnyPacket && silentAudioClient == null)
                {
                    long expectedFrames = (wallClock.ElapsedMilliseconds * (long)sampleRate) / 1000L;
                    long deficitFrames = expectedFrames - totalFramesCaptured;
                    int thresholdFrames = sampleRate / 20; // 50 ms
                    if (deficitFrames >= thresholdFrames)
                    {
                        int padFrames = (int)Math.Min(deficitFrames, (long)(sampleRate / 10)); // cap per step at 100 ms
                        byte[] silentBytes = new byte[padFrames * blockAlign];
                        long relMs = (totalFramesCaptured * 1000L) / sampleRate;
                        AudioChunk silentChunk = new AudioChunk(
                            silentBytes,
                            _captureFormat,
                            _streamId,
                            totalFramesCaptured,
                            relMs,
                            sequenceNumber++,
                            true);
                        totalFramesCaptured += padFrames;
                        EmitChunk(silentChunk);
                    }
                }
            }
        }

        private void HandleCaptureHResultError(int hr)
        {
            if (hr == WasapiConstants.AUDCLNT_E_DEVICE_INVALIDATED)
            {
                Diagnostics.LogWarning("Endpoint device invalidated during capture.");
                RaiseError(
                    "再生デバイスが切断または変更されたため、録音を停止しました（保存済みデータは確定されます）。",
                    hr,
                    null);
            }
            else
            {
                Diagnostics.LogWarning(string.Format("WASAPI capture failed with HRESULT 0x{0:X8}", hr));
                RaiseError(
                    string.Format("WASAPI 音声取得エラーが発生しました (0x{0:X8})。", hr),
                    hr,
                    null);
            }
        }

        private static bool TryInitSilentRenderKeepAlive(
            IMMDevice device,
            out object silentAudioClientObj,
            out IAudioClient silentAudioClient,
            out object silentRenderClientObj,
            out IAudioRenderClient silentRenderClient,
            out IntPtr silentFormatPtr,
            out uint bufferFrames)
        {
            silentAudioClientObj = null;
            silentAudioClient = null;
            silentRenderClientObj = null;
            silentRenderClient = null;
            silentFormatPtr = IntPtr.Zero;
            bufferFrames = 0;

            try
            {
                Guid iidAudioClient = WasapiConstants.IID_IAudioClient;
                int hr = device.Activate(
                    ref iidAudioClient,
                    WasapiConstants.CLSCTX_ALL,
                    IntPtr.Zero,
                    out silentAudioClientObj);
                if (hr != WasapiConstants.S_OK || silentAudioClientObj == null)
                {
                    return false;
                }

                silentAudioClient = (IAudioClient)silentAudioClientObj;
                hr = silentAudioClient.GetMixFormat(out silentFormatPtr);
                if (hr != WasapiConstants.S_OK || silentFormatPtr == IntPtr.Zero)
                {
                    return false;
                }

                hr = silentAudioClient.Initialize(
                    WasapiConstants.AUDCLNT_SHAREMODE_SHARED,
                    0,
                    1000000L,
                    0,
                    silentFormatPtr,
                    IntPtr.Zero);
                if (hr != WasapiConstants.S_OK)
                {
                    return false;
                }

                hr = silentAudioClient.GetBufferSize(out bufferFrames);
                if (hr != WasapiConstants.S_OK || bufferFrames == 0)
                {
                    return false;
                }

                Guid iidRenderClient = WasapiConstants.IID_IAudioRenderClient;
                hr = silentAudioClient.GetService(ref iidRenderClient, out silentRenderClientObj);
                if (hr != WasapiConstants.S_OK || silentRenderClientObj == null)
                {
                    return false;
                }

                silentRenderClient = (IAudioRenderClient)silentRenderClientObj;

                IntPtr initialBufPtr;
                if (silentRenderClient.GetBuffer(bufferFrames, out initialBufPtr) == WasapiConstants.S_OK)
                {
                    silentRenderClient.ReleaseBuffer(bufferFrames, WasapiConstants.AUDCLNT_BUFFERFLAGS_SILENT);
                }

                return true;
            }
            catch (Exception ex)
            {
                Diagnostics.LogWarning("Silent render keep-alive unavailable: " + ex.Message);
                return false;
            }
        }

        private static AudioFormatInfo ParseMixFormat(IntPtr formatPtr)
        {
            WAVEFORMATEX wf = (WAVEFORMATEX)Marshal.PtrToStructure(formatPtr, typeof(WAVEFORMATEX));
            SampleEncoding encoding = SampleEncoding.Unknown;
            int validBits = wf.wBitsPerSample;

            if (wf.wFormatTag == WasapiConstants.WAVE_FORMAT_PCM)
            {
                encoding = SampleEncoding.PcmSigned;
            }
            else if (wf.wFormatTag == WasapiConstants.WAVE_FORMAT_IEEE_FLOAT)
            {
                encoding = SampleEncoding.IeeeFloat;
            }
            else if (wf.wFormatTag == WasapiConstants.WAVE_FORMAT_EXTENSIBLE && wf.cbSize >= 22)
            {
                WAVEFORMATEXTENSIBLE ext = (WAVEFORMATEXTENSIBLE)Marshal.PtrToStructure(
                    formatPtr,
                    typeof(WAVEFORMATEXTENSIBLE));

                if (ext.wValidBitsPerSample > 0)
                {
                    validBits = ext.wValidBitsPerSample;
                }

                if (ext.SubFormat == WasapiConstants.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT)
                {
                    encoding = SampleEncoding.IeeeFloat;
                }
                else if (ext.SubFormat == WasapiConstants.KSDATAFORMAT_SUBTYPE_PCM)
                {
                    encoding = SampleEncoding.PcmSigned;
                }
            }

            if (encoding == SampleEncoding.Unknown)
            {
                throw new NotSupportedException(
                    string.Format("未対応の音声ストリーム形式です (FormatTag=0x{0:X4}, Bits={1})。", wf.wFormatTag, wf.wBitsPerSample));
            }

            return new AudioFormatInfo(
                (int)wf.nSamplesPerSec,
                wf.nChannels,
                wf.wBitsPerSample,
                validBits,
                wf.nBlockAlign,
                (int)wf.nAvgBytesPerSec,
                encoding);
        }

        private void EmitChunk(AudioChunk chunk)
        {
            EventHandler<AudioChunkCapturedEventArgs> handler = ChunkCaptured;
            if (handler != null)
            {
                handler(this, new AudioChunkCapturedEventArgs(chunk));
            }
        }

        private void RaiseError(string message, int hResult, Exception ex)
        {
            EventHandler<CaptureErrorEventArgs> handler = ErrorOccurred;
            if (handler != null)
            {
                handler(this, new CaptureErrorEventArgs(message, hResult, ex));
            }
        }
    }
}
