using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace TTRec
{
    public enum RecordingSessionState
    {
        Idle = 0,
        Recording = 1,
        Stopping = 2,
        Error = 3
    }

    public delegate ITranscriber TranscriberFactoryDelegate();

    public sealed class TranscriberRegistration
    {
        public string EngineId { get; private set; }
        public string DisplayName { get; private set; }
        public TranscriberFactoryDelegate Factory { get; private set; }

        public TranscriberRegistration(string engineId, string displayName, TranscriberFactoryDelegate factory)
        {
            EngineId = engineId;
            DisplayName = displayName;
            Factory = factory;
        }

        public override string ToString()
        {
            return DisplayName;
        }
    }

    public sealed class SessionSnapshot
    {
        public RecordingSessionState RecordingState { get; set; }
        public string RecordingStatusText { get; set; }
        public TranscriberState TranscriberState { get; set; }
        public string TranscriberStatusText { get; set; }
        public TimeSpan Elapsed { get; set; }
        public float PeakLevel { get; set; }
        public float RmsLevel { get; set; }
        public long WavBytesWritten { get; set; }
        public string ActiveWavPath { get; set; }
        public string ActiveTxtPath { get; set; }
        public string ActiveDeviceName { get; set; }
        public long DroppedRecognitionChunks { get; set; }
    }

    public sealed class SessionMessageEventArgs : EventArgs
    {
        public string Message { get; private set; }
        public bool IsError { get; private set; }

        public SessionMessageEventArgs(string message, bool isError)
        {
            Message = message;
            IsError = isError;
        }
    }

    public sealed class SessionController : IDisposable
    {
        private const int MaxRecognitionQueueItems = 500;

        private readonly object _stateLock = new object();
        private readonly object _recogQueueLock = new object();
        private readonly Queue<AudioChunk> _recogQueue = new Queue<AudioChunk>();
        private readonly AutoResetEvent _recogItemEvent = new AutoResetEvent(false);
        private readonly List<TranscriberRegistration> _transcriberFactories = new List<TranscriberRegistration>();

        private AudioCapture _capture;
        private AudioRecorder _recorder;
        private ITranscriber _transcriber;
        private TranscriptStore _transcriptStore;
        private Thread _recogWorkerThread;
        private Stopwatch _sessionStopwatch;

        private RecordingSessionState _recordingState;
        private string _recordingStatusText;
        private TranscriberState _transcriberState;
        private string _transcriberStatusText;

        private volatile bool _recogStopRequested;
        private string _sessionId;
        private string _activeWavPath;
        private string _activeTxtPath;
        private string _activeDeviceName;
        private float _latestPeak;
        private float _latestRms;
        private long _droppedRecogChunks;

        public event EventHandler StateChanged;
        public event EventHandler<TranscriptReceivedEventArgs> TranscriptUpdated;
        public event EventHandler<SessionMessageEventArgs> NotificationRaised;

        public RecordingSessionState RecordingState
        {
            get { lock (_stateLock) { return _recordingState; } }
        }

        public bool IsRecording
        {
            get { lock (_stateLock) { return _recordingState == RecordingSessionState.Recording; } }
        }

        public SessionController()
        {
            _recordingState = RecordingSessionState.Idle;
            _recordingStatusText = "待機中";
            _transcriberState = TranscriberState.Disabled;
            _transcriberStatusText = "待機中（録音専用）";
            _activeWavPath = "";
            _activeTxtPath = "";
            _activeDeviceName = "";

            // Register built-in local Windows Speech engine and recording-only mode
            RegisterTranscriber("WindowsSpeech", "Windows 標準音声認識 (System.Speech)", delegate { return new WindowsSpeechTranscriber(); });
            RegisterTranscriber("None", "なし（録音専用）", delegate { return new NullTranscriber(); });
        }

        public void RegisterTranscriber(string engineId, string displayName, TranscriberFactoryDelegate factory)
        {
            if (string.IsNullOrEmpty(engineId) || factory == null) return;

            for (int i = 0; i < _transcriberFactories.Count; i++)
            {
                if (string.Equals(_transcriberFactories[i].EngineId, engineId, StringComparison.OrdinalIgnoreCase))
                {
                    _transcriberFactories[i] = new TranscriberRegistration(engineId, displayName, factory);
                    return;
                }
            }
            _transcriberFactories.Add(new TranscriberRegistration(engineId, displayName, factory));
        }

        public List<TranscriberRegistration> GetRegisteredTranscribers()
        {
            return new List<TranscriberRegistration>(_transcriberFactories);
        }

        public void StartSession(
            string outputDirectory,
            string deviceId,
            string engineId,
            string language)
        {
            lock (_stateLock)
            {
                if (_recordingState == RecordingSessionState.Recording ||
                    _recordingState == RecordingSessionState.Stopping)
                {
                    throw new InvalidOperationException("すでに録音セッションが実行中です。");
                }
            }

            if (string.IsNullOrEmpty(outputDirectory))
            {
                throw new ArgumentException("保存先フォルダーを指定してください。");
            }

            if (!Directory.Exists(outputDirectory))
            {
                Directory.CreateDirectory(outputDirectory);
            }

            string baseName = AllocateUniqueSessionBaseName(outputDirectory, DateTime.Now);
            string wavPath = Path.Combine(outputDirectory, baseName + ".wav");
            bool enableTranscriptFile = !string.IsNullOrEmpty(engineId) &&
                                        !string.Equals(engineId, "None", StringComparison.OrdinalIgnoreCase);
            string txtPath = enableTranscriptFile ? Path.Combine(outputDirectory, baseName + ".txt") : "";

            _sessionId = baseName;
            _droppedRecogChunks = 0;
            _latestPeak = 0.0f;
            _latestRms = 0.0f;

            AudioCapture capture = new AudioCapture();
            AudioRecorder recorder = new AudioRecorder();
            ITranscriber transcriber = CreateTranscriberInstance(engineId);
            TranscriptStore store = enableTranscriptFile ? new TranscriptStore() : null;

            try
            {
                // Wire events
                capture.ChunkCaptured += OnCaptureChunk;
                capture.ErrorOccurred += OnCaptureError;
                recorder.ErrorOccurred += OnRecorderError;
                recorder.SizeLimitReached += OnRecorderSizeLimitReached;

                transcriber.StatusChanged += OnTranscriberStatusChanged;
                transcriber.TranscriptReceived += OnTranscriberResult;
                transcriber.ErrorOccurred += OnTranscriberError;

                // Step 1: Start capture first so we know exact endpoint format
                // Wait: set references before capture starts emitting chunks!
                _capture = capture;
                _recorder = recorder;
                _transcriber = transcriber;
                _transcriptStore = store;

                lock (_recogQueueLock)
                {
                    _recogQueue.Clear();
                }

                // To avoid missing the very first chunks before recorder opens,
                // AudioCapture emits chunks after _initDoneEvent, but let's open recorder
                // as soon as Start returns, or buffer? Wait: CaptureThreadMain sets _initDoneEvent
                // right after captureAudioClient.Start(). To ensure zero dropped initial packets,
                // let's open recorder immediately right after Start, or queue chunks temporarily!
                // Even better: AudioRecorder starts right after capture.Start(), and any chunk arriving
                // during those <1ms can be held or let's check:
                // 1. Prepare capture endpoint & obtain exact mix format
                capture.Prepare(deviceId, "loopback");
                _activeDeviceName = capture.ResolvedDeviceName ?? "";

                // 2. Open WAV recorder before audio packets start flowing
                recorder.Start(wavPath, capture.CaptureFormat);

                // 3. Initialize & start transcriber independently (failure must NOT abort recording!)
                AudioFormatInfo recogFormat = AudioFormatInfo.CreatePcm16(16000, 1);
                TranscriberConfig tConfig = new TranscriberConfig();
                tConfig.EngineId = engineId ?? "None";
                tConfig.Language = string.IsNullOrEmpty(language) ? "ja-JP" : language;

                bool transcriberReady = false;
                try
                {
                    transcriber.Initialize(tConfig, recogFormat);
                    transcriber.Start(_sessionId);
                    transcriberReady = true;
                }
                catch (Exception tex)
                {
                    Diagnostics.LogError("Transcriber initialization failed; continuing recording only", tex);
                    txtPath = "";
                    if (store != null)
                    {
                        store.Dispose();
                        store = null;
                        _transcriptStore = null;
                    }
                    transcriber.StatusChanged -= OnTranscriberStatusChanged;
                    transcriber.TranscriptReceived -= OnTranscriberResult;
                    transcriber.ErrorOccurred -= OnTranscriberError;
                    try { transcriber.Dispose(); } catch { }
                    transcriber = null;
                    _transcriber = null;

                    SetTranscriberStatus(TranscriberState.Error, "認識初期化失敗（録音は継続中）: " + tex.Message);
                    RaiseNotification("認識エンジンの開始に失敗しましたが、音声の録音は継続しています:\r\n" + tex.Message, false);
                }

                if (transcriberReady && store != null)
                {
                    store.Open(txtPath);
                }

                _recogStopRequested = false;
                _recogWorkerThread = new Thread(RecognitionWorkerLoop);
                _recogWorkerThread.Name = "TTRec.RecognitionWorker";
                _recogWorkerThread.IsBackground = true;
                _recogWorkerThread.Start();

                // 4. Begin WASAPI audio streaming now that recorder & workers are ready
                _sessionStopwatch = Stopwatch.StartNew();
                capture.BeginStreaming();

                lock (_stateLock)
                {
                    _activeWavPath = wavPath;
                    _activeTxtPath = txtPath;
                    _recordingState = RecordingSessionState.Recording;
                    _recordingStatusText = "録音中";
                }

                Diagnostics.LogInfo(string.Format("Session '{0}' started. WAV='{1}'", _sessionId, Path.GetFileName(wavPath)));
                RaiseStateChanged();
            }
            catch
            {
                SafeCleanupComponents();
                lock (_stateLock)
                {
                    _recordingState = RecordingSessionState.Error;
                    _recordingStatusText = "開始失敗";
                }
                RaiseStateChanged();
                throw;
            }
        }

        public void StopSession()
        {
            lock (_stateLock)
            {
                if (_recordingState != RecordingSessionState.Recording)
                {
                    return;
                }
                _recordingState = RecordingSessionState.Stopping;
                _recordingStatusText = "停止・保存処理中...";
            }
            RaiseStateChanged();

            if (_sessionStopwatch != null)
            {
                _sessionStopwatch.Stop();
            }

            // 1. Stop audio capture
            if (_capture != null)
            {
                try { _capture.Stop(4000); } catch (Exception ex) { Diagnostics.LogWarning("Capture stop warning: " + ex.Message); }
            }

            // 2. Finalize WAV file first (top priority)
            if (_recorder != null)
            {
                try { _recorder.StopAndFinalize(5000); } catch (Exception ex) { Diagnostics.LogError("Recorder finalize error", ex); }
            }

            // 3. Drain recognition worker within bounded timeout
            _recogStopRequested = true;
            _recogItemEvent.Set();
            if (_recogWorkerThread != null)
            {
                _recogWorkerThread.Join(3000);
                _recogWorkerThread = null;
            }

            if (_transcriber != null)
            {
                try { _transcriber.Stop(true, 3000); } catch (Exception ex) { Diagnostics.LogWarning("Transcriber stop warning: " + ex.Message); }
            }

            SafeCleanupComponents();

            lock (_stateLock)
            {
                _latestPeak = 0.0f;
                _latestRms = 0.0f;
                _recordingState = RecordingSessionState.Idle;
                _recordingStatusText = "停止（保存完了）";
                if (_transcriberState != TranscriberState.Error && _transcriberState != TranscriberState.Disabled)
                {
                    _transcriberState = TranscriberState.Idle;
                    _transcriberStatusText = "停止";
                }
            }

            Diagnostics.LogInfo(string.Format("Session '{0}' stopped cleanly.", _sessionId));
            RaiseStateChanged();
        }

        public SessionSnapshot GetSnapshot()
        {
            SessionSnapshot snap = new SessionSnapshot();
            lock (_stateLock)
            {
                snap.RecordingState = _recordingState;
                snap.RecordingStatusText = _recordingStatusText;
                snap.TranscriberState = _transcriberState;
                snap.TranscriberStatusText = _transcriberStatusText;
                snap.Elapsed = _sessionStopwatch != null ? _sessionStopwatch.Elapsed : TimeSpan.Zero;
                snap.PeakLevel = _latestPeak;
                snap.RmsLevel = _latestRms;
                snap.ActiveWavPath = _activeWavPath;
                snap.ActiveTxtPath = _activeTxtPath;
                snap.ActiveDeviceName = _activeDeviceName;
                snap.DroppedRecognitionChunks = Interlocked.Read(ref _droppedRecogChunks);

                // Smooth decay so meter drops naturally between packets
                _latestPeak *= 0.82f;
                _latestRms *= 0.82f;
            }

            AudioRecorder rec = _recorder;
            snap.WavBytesWritten = rec != null ? rec.DataBytesWritten : 0L;
            return snap;
        }

        public void Dispose()
        {
            try
            {
                StopSession();
            }
            catch
            {
            }
            SafeCleanupComponents();
            _recogItemEvent.Close();
        }

        private void OnCaptureChunk(object sender, AudioChunkCapturedEventArgs e)
        {
            AudioChunk chunk = e.Chunk;
            if (chunk == null) return;

            // 1. Recording path (highest priority, isolated from transcription)
            AudioRecorder rec = _recorder;
            if (rec != null)
            {
                rec.Enqueue(chunk);
            }

            // 2. Meter level update (lightweight math, no UI calls)
            float peak;
            float rms;
            AudioConverter.CalculateLevel(
                chunk.Data,
                chunk.Data != null ? chunk.Data.Length : 0,
                chunk.Format,
                chunk.IsSilent,
                out peak,
                out rms);

            lock (_stateLock)
            {
                if (peak > _latestPeak) _latestPeak = peak;
                if (rms > _latestRms) _latestRms = rms;
            }

            // 3. Independent recognition queue (never blocks recording)
            ITranscriber trans = _transcriber;
            if (trans != null && !string.Equals(trans.EngineId, "None", StringComparison.OrdinalIgnoreCase))
            {
                bool dropped = false;
                lock (_recogQueueLock)
                {
                    if (_recogQueue.Count >= MaxRecognitionQueueItems)
                    {
                        _recogQueue.Dequeue();
                        dropped = true;
                    }
                    _recogQueue.Enqueue(chunk);
                }

                if (dropped)
                {
                    long totalDropped = Interlocked.Increment(ref _droppedRecogChunks);
                    SetTranscriberStatus(
                        TranscriberState.Delayed,
                        string.Format("認識遅延・一部欠落あり ({0} チャンク)", totalDropped));
                }

                _recogItemEvent.Set();
            }
        }

        private void RecognitionWorkerLoop()
        {
            AudioFormatInfo mono16kFormat = AudioFormatInfo.CreatePcm16(16000, 1);

            while (true)
            {
                AudioChunk rawChunk = null;
                lock (_recogQueueLock)
                {
                    if (_recogQueue.Count > 0)
                    {
                        rawChunk = _recogQueue.Dequeue();
                    }
                }

                if (rawChunk == null)
                {
                    if (_recogStopRequested)
                    {
                        break;
                    }
                    _recogItemEvent.WaitOne(50);
                    continue;
                }

                ITranscriber trans = _transcriber;
                if (trans == null || string.Equals(trans.EngineId, "None", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    byte[] pcm16k;
                    if (rawChunk.IsSilent)
                    {
                        int srcFrames = (rawChunk.Data != null && rawChunk.Format.BlockAlign > 0)
                            ? (rawChunk.Data.Length / rawChunk.Format.BlockAlign)
                            : 0;
                        int dstFrames = (int)((long)srcFrames * 16000L / (long)rawChunk.Format.SampleRate);
                        pcm16k = new byte[Math.Max(0, dstFrames * 2)];
                    }
                    else
                    {
                        pcm16k = AudioConverter.ConvertToMono16kPcm16(
                            rawChunk.Data,
                            rawChunk.Data != null ? rawChunk.Data.Length : 0,
                            rawChunk.Format);
                    }

                    long samplePos16k = (rawChunk.RelativeMs * 16L);
                    AudioChunk converted = new AudioChunk(
                        pcm16k,
                        mono16kFormat,
                        rawChunk.StreamId,
                        samplePos16k,
                        rawChunk.RelativeMs,
                        rawChunk.SequenceNumber,
                        rawChunk.IsSilent);

                    if (!trans.SubmitAudio(converted))
                    {
                        long totalDropped = Interlocked.Increment(ref _droppedRecogChunks);
                        SetTranscriberStatus(
                            TranscriberState.Delayed,
                            string.Format("認識受付飽和 ({0} チャンク欠落)", totalDropped));
                    }
                }
                catch (Exception ex)
                {
                    Diagnostics.LogError("Recognition worker chunk error (recording unaffected)", ex);
                    SetTranscriberStatus(TranscriberState.Error, "認識処理エラー（録音継続中）: " + ex.Message);
                }
            }
        }

        private void OnCaptureError(object sender, CaptureErrorEventArgs e)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                StopSession();
                lock (_stateLock)
                {
                    _recordingState = RecordingSessionState.Error;
                    _recordingStatusText = "異常停止（保存済み分を確定）";
                }
                RaiseStateChanged();
                RaiseNotification(e.Message, true);
            });
        }

        private void OnRecorderError(object sender, RecorderErrorEventArgs e)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                StopSession();
                lock (_stateLock)
                {
                    _recordingState = RecordingSessionState.Error;
                    _recordingStatusText = "保存エラー停止";
                }
                RaiseStateChanged();
                RaiseNotification(e.Message, true);
            });
        }

        private void OnRecorderSizeLimitReached(object sender, EventArgs e)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                StopSession();
                RaiseNotification("標準WAVファイルのサイズ上限（約3.9GB）に到達したため、安全に保存して録音を停止しました。", false);
            });
        }

        private void OnTranscriberStatusChanged(object sender, TranscriberStatusEventArgs e)
        {
            SetTranscriberStatus(e.State, e.Message);
        }

        private void OnTranscriberResult(object sender, TranscriptReceivedEventArgs e)
        {
            if (e == null || e.Result == null) return;

            if (e.Result.IsFinal && _transcriptStore != null)
            {
                try
                {
                    _transcriptStore.AppendFinalResult(e.Result);
                }
                catch (Exception ex)
                {
                    Diagnostics.LogError("Failed writing TXT transcript", ex);
                }
            }

            EventHandler<TranscriptReceivedEventArgs> handler = TranscriptUpdated;
            if (handler != null)
            {
                handler(this, e);
            }
        }

        private void OnTranscriberError(object sender, TranscriberErrorEventArgs e)
        {
            SetTranscriberStatus(TranscriberState.Error, "認識エラー（録音継続中）: " + e.Message);
        }

        private void SetTranscriberStatus(TranscriberState state, string text)
        {
            lock (_stateLock)
            {
                _transcriberState = state;
                _transcriberStatusText = text ?? "";
            }
            RaiseStateChanged();
        }

        private ITranscriber CreateTranscriberInstance(string engineId)
        {
            string target = string.IsNullOrEmpty(engineId) ? "None" : engineId;
            for (int i = 0; i < _transcriberFactories.Count; i++)
            {
                if (string.Equals(_transcriberFactories[i].EngineId, target, StringComparison.OrdinalIgnoreCase))
                {
                    return _transcriberFactories[i].Factory();
                }
            }
            return new NullTranscriber();
        }

        private static string AllocateUniqueSessionBaseName(string directory, DateTime timestamp)
        {
            string basePrefix = timestamp.ToString("yyyyMMdd_HHmmss");
            string candidate = basePrefix;
            int suffix = 1;

            while (File.Exists(Path.Combine(directory, candidate + ".wav")) ||
                   File.Exists(Path.Combine(directory, candidate + ".txt")) ||
                   File.Exists(Path.Combine(directory, candidate + ".jsonl")))
            {
                candidate = string.Format("{0}_{1:00}", basePrefix, suffix);
                suffix++;
            }
            return candidate;
        }

        private void SafeCleanupComponents()
        {
            if (_capture != null)
            {
                _capture.ChunkCaptured -= OnCaptureChunk;
                _capture.ErrorOccurred -= OnCaptureError;
                try { _capture.Dispose(); } catch { }
                _capture = null;
            }

            if (_recorder != null)
            {
                _recorder.ErrorOccurred -= OnRecorderError;
                _recorder.SizeLimitReached -= OnRecorderSizeLimitReached;
                try { _recorder.Dispose(); } catch { }
                _recorder = null;
            }

            if (_transcriber != null)
            {
                _transcriber.StatusChanged -= OnTranscriberStatusChanged;
                _transcriber.TranscriptReceived -= OnTranscriberResult;
                _transcriber.ErrorOccurred -= OnTranscriberError;
                try { _transcriber.Dispose(); } catch { }
                _transcriber = null;
            }

            if (_transcriptStore != null)
            {
                try { _transcriptStore.Dispose(); } catch { }
                _transcriptStore = null;
            }
        }

        private void RaiseStateChanged()
        {
            EventHandler handler = StateChanged;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        private void RaiseNotification(string message, bool isError)
        {
            EventHandler<SessionMessageEventArgs> handler = NotificationRaised;
            if (handler != null)
            {
                handler(this, new SessionMessageEventArgs(message, isError));
            }
        }
    }
}
