using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Threading;

namespace TTRec
{
    public sealed class SpeechRecognizerLanguageInfo
    {
        public string CultureCode { get; private set; }
        public string DisplayName { get; private set; }
        public bool IsAvailable { get; private set; }
        public string RecognizerId { get; private set; }

        public SpeechRecognizerLanguageInfo(
            string cultureCode,
            string displayName,
            bool isAvailable,
            string recognizerId)
        {
            CultureCode = cultureCode;
            DisplayName = displayName;
            IsAvailable = isAvailable;
            RecognizerId = recognizerId ?? "";
        }

        public override string ToString()
        {
            if (IsAvailable)
            {
                return DisplayName;
            }
            return DisplayName + " [未導入]";
        }
    }

    internal sealed class SapiLiveAudioStream : Stream
    {
        private readonly object _syncLock = new object();
        private readonly Queue<byte[]> _queue = new Queue<byte[]>();
        private readonly AutoResetEvent _dataOrStateEvent = new AutoResetEvent(false);
        private readonly int _maxBufferedBytes;

        private byte[] _currentChunk;
        private int _currentOffset;
        private int _bufferedBytes;
        private long _totalBytesRead;
        private volatile bool _completeAdding;
        private volatile bool _abortImmediate;

        public SapiLiveAudioStream(int maxBufferedBytes)
        {
            _maxBufferedBytes = maxBufferedBytes > 32000 ? maxBufferedBytes : 640000;
        }

        public override bool CanRead
        {
            get { return true; }
        }

        public override bool CanSeek
        {
            get { return false; }
        }

        public override bool CanWrite
        {
            get { return false; }
        }

        // SAPI SpCustomStreamWrapper queries Length on SetInputToAudioStream initialization
        public override long Length
        {
            get { return long.MaxValue / 4; }
        }

        public override long Position
        {
            get { return Interlocked.Read(ref _totalBytesRead); }
            set { /* Ignored for live stream */ }
        }

        public int BufferedBytes
        {
            get { lock (_syncLock) { return _bufferedBytes; } }
        }

        public bool EnqueuePcm(byte[] data)
        {
            if (_completeAdding || _abortImmediate)
            {
                return false;
            }
            if (data == null || data.Length == 0)
            {
                return true;
            }

            lock (_syncLock)
            {
                if (_bufferedBytes + data.Length > _maxBufferedBytes)
                {
                    return false;
                }

                byte[] copy = new byte[data.Length];
                Buffer.BlockCopy(data, 0, copy, 0, data.Length);
                _queue.Enqueue(copy);
                _bufferedBytes += copy.Length;
            }

            _dataOrStateEvent.Set();
            return true;
        }

        public void CompleteAdding()
        {
            _completeAdding = true;
            _dataOrStateEvent.Set();
        }

        public void AbortImmediate()
        {
            _abortImmediate = true;
            _completeAdding = true;
            _dataOrStateEvent.Set();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (offset < 0 || count < 0 || (offset + count) > buffer.Length)
            {
                throw new ArgumentOutOfRangeException("count");
            }
            if (count == 0) return 0;

            int totalCopied = 0;

            // Fill requested count unless stream is completed or aborted, matching COM ISequentialStream expectations
            while (totalCopied < count)
            {
                if (_abortImmediate)
                {
                    return 0;
                }

                bool waitedNeeded = false;
                lock (_syncLock)
                {
                    while (totalCopied < count)
                    {
                        if (_currentChunk == null || _currentOffset >= _currentChunk.Length)
                        {
                            if (_queue.Count > 0)
                            {
                                _currentChunk = _queue.Dequeue();
                                _currentOffset = 0;
                            }
                            else
                            {
                                _currentChunk = null;
                                break;
                            }
                        }

                        int available = _currentChunk.Length - _currentOffset;
                        int needed = count - totalCopied;
                        int toCopy = available < needed ? available : needed;

                        Buffer.BlockCopy(_currentChunk, _currentOffset, buffer, offset + totalCopied, toCopy);
                        _currentOffset += toCopy;
                        _bufferedBytes -= toCopy;
                        totalCopied += toCopy;
                    }

                    if (totalCopied > 0 && _completeAdding && _currentChunk == null && _queue.Count == 0)
                    {
                        Interlocked.Add(ref _totalBytesRead, totalCopied);
                        return totalCopied;
                    }

                    if (totalCopied == 0 && _completeAdding && _currentChunk == null && _queue.Count == 0)
                    {
                        return 0;
                    }

                    if (totalCopied < count)
                    {
                        waitedNeeded = true;
                    }
                }

                if (waitedNeeded)
                {
                    _dataOrStateEvent.WaitOne(40);
                }
            }

            Interlocked.Add(ref _totalBytesRead, totalCopied);
            return totalCopied;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long pos = Interlocked.Read(ref _totalBytesRead);
            if (origin == SeekOrigin.Current && offset == 0)
            {
                return pos;
            }
            if (origin == SeekOrigin.Begin)
            {
                return offset;
            }
            return pos + offset;
        }

        public override void Flush()
        {
        }

        public override void SetLength(long value)
        {
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                AbortImmediate();
                _dataOrStateEvent.Close();
            }
            base.Dispose(disposing);
        }
    }

    public sealed class WindowsSpeechTranscriber : ITranscriber
    {
        // Buffer up to ~20 seconds of 16kHz 16-bit mono PCM (640 KB)
        private const int MaxStreamBufferBytes = 640000;

        private readonly ManualResetEvent _completedEvent = new ManualResetEvent(false);

        private SpeechRecognitionEngine _engine;
        private SapiLiveAudioStream _audioStream;
        private AudioFormatInfo _inputFormat;
        private string _sessionId;
        private string _language;
        private string _activeSegmentId;
        private int _segmentCounter;
        private long _totalSubmittedBytes;
        private volatile bool _running;
        private volatile bool _stopping;

        public string EngineId
        {
            get { return "WindowsSpeech"; }
        }

        public string DisplayName
        {
            get { return "Windows 標準音声認識 (System.Speech)"; }
        }

        public event EventHandler<TranscriptReceivedEventArgs> TranscriptReceived;
        public event EventHandler<TranscriberStatusEventArgs> StatusChanged;
        public event EventHandler<TranscriberErrorEventArgs> ErrorOccurred;

        public static List<SpeechRecognizerLanguageInfo> DetectLanguages()
        {
            List<SpeechRecognizerLanguageInfo> list = new List<SpeechRecognizerLanguageInfo>();
            Dictionary<string, RecognizerInfo> installedByCulture = new Dictionary<string, RecognizerInfo>(StringComparer.OrdinalIgnoreCase);

            try
            {
                foreach (RecognizerInfo ri in SpeechRecognitionEngine.InstalledRecognizers())
                {
                    if (ri != null && ri.Culture != null && !installedByCulture.ContainsKey(ri.Culture.Name))
                    {
                        installedByCulture[ri.Culture.Name] = ri;
                    }
                }
            }
            catch (Exception ex)
            {
                Diagnostics.LogWarning("InstalledRecognizers enumeration failed: " + ex.Message);
            }

            // Priority languages per specification F07: ja-JP first, then en-US, plus any other installed cultures
            AddLanguageEntry(list, installedByCulture, "ja-JP", "日本語 (ja-JP)");
            AddLanguageEntry(list, installedByCulture, "en-US", "英語 (en-US)");

            foreach (KeyValuePair<string, RecognizerInfo> kv in installedByCulture)
            {
                if (!string.Equals(kv.Key, "ja-JP", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(kv.Key, "en-US", StringComparison.OrdinalIgnoreCase))
                {
                    string label = string.Format("{0} ({1})", kv.Value.Culture.DisplayName, kv.Key);
                    AddLanguageEntry(list, installedByCulture, kv.Key, label);
                }
            }

            return list;
        }

        private static void AddLanguageEntry(
            List<SpeechRecognizerLanguageInfo> target,
            Dictionary<string, RecognizerInfo> installedMap,
            string cultureCode,
            string label)
        {
            RecognizerInfo ri;
            if (!installedMap.TryGetValue(cultureCode, out ri))
            {
                target.Add(new SpeechRecognizerLanguageInfo(cultureCode, label, false, ""));
                return;
            }

            bool usable = CanInstantiateRecognizer(ri);
            target.Add(new SpeechRecognizerLanguageInfo(cultureCode, label, usable, ri.Id));
        }

        public static bool CanInstantiateRecognizer(RecognizerInfo ri)
        {
            if (ri == null) return false;
            try
            {
                using (SpeechRecognitionEngine testEngine = new SpeechRecognitionEngine(ri))
                {
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public void Initialize(TranscriberConfig config, AudioFormatInfo inputFormat)
        {
            if (inputFormat == null) throw new ArgumentNullException("inputFormat");
            if (inputFormat.Channels != 1 || inputFormat.BitsPerSample != 16 || inputFormat.Encoding != SampleEncoding.PcmSigned)
            {
                throw new ArgumentException("WindowsSpeechTranscriber requires 16-bit mono signed PCM input.");
            }

            DisposeEngineInternal();

            _inputFormat = inputFormat;
            _language = (config != null && !string.IsNullOrEmpty(config.Language)) ? config.Language : "ja-JP";
            _segmentCounter = 1;
            _activeSegmentId = FormatSegmentId(_segmentCounter);
            _totalSubmittedBytes = 0;
            _stopping = false;
            _running = false;
            _completedEvent.Reset();

            RecognizerInfo matchedInfo = FindMatchingRecognizer(_language);
            if (matchedInfo == null)
            {
                throw new InvalidOperationException(
                    string.Format("言語 '{0}' に対応する Windows 音声認識器が見つかりません。", _language));
            }

            try
            {
                _engine = new SpeechRecognitionEngine(matchedInfo);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    string.Format(
                        "言語 '{0}' の Windows 音声認識機能が導入されていないため初期化できません（Windows設定の言語オプションから音声認識を追加すると利用できます）。",
                        _language),
                    ex);
            }

            try
            {
                DictationGrammar grammar = new DictationGrammar();
                grammar.Name = "DefaultDictation";
                _engine.LoadGrammar(grammar);

                // Ensure continuous stream recognition does not stop on long silence intervals
                _engine.InitialSilenceTimeout = TimeSpan.Zero;
                _engine.BabbleTimeout = TimeSpan.Zero;

                _audioStream = new SapiLiveAudioStream(MaxStreamBufferBytes);
                SpeechAudioFormatInfo sapiFormat = new SpeechAudioFormatInfo(
                    inputFormat.SampleRate,
                    AudioBitsPerSample.Sixteen,
                    AudioChannel.Mono);

                _engine.SetInputToAudioStream(_audioStream, sapiFormat);

                _engine.SpeechHypothesized += OnSpeechHypothesized;
                _engine.SpeechRecognized += OnSpeechRecognized;
                _engine.RecognizeCompleted += OnRecognizeCompleted;
                _engine.AudioStateChanged += OnAudioStateChanged;

                _language = matchedInfo.Culture.Name;
                RaiseStatus(TranscriberState.Idle, string.Format("準備完了 ({0})", _language));
            }
            catch (Exception ex)
            {
                DisposeEngineInternal();
                throw new InvalidOperationException("音声認識エンジンの構成に失敗しました: " + ex.Message, ex);
            }
        }

        public void Start(string sessionId)
        {
            if (_engine == null || _audioStream == null)
            {
                throw new InvalidOperationException("WindowsSpeechTranscriber is not initialized.");
            }

            _sessionId = sessionId ?? "";
            _stopping = false;
            _completedEvent.Reset();

            _engine.RecognizeAsync(RecognizeMode.Multiple);
            _running = true;

            Diagnostics.LogInfo(string.Format("WindowsSpeech started for session '{0}' ({1})", _sessionId, _language));
            RaiseStatus(TranscriberState.Running, string.Format("認識待機・実行中 ({0})", _language));
        }

        public bool SubmitAudio(AudioChunk chunk)
        {
            if (!_running || _stopping || _audioStream == null || chunk == null)
            {
                return false;
            }

            byte[] data = chunk.Data;
            if (data == null || data.Length == 0)
            {
                return true;
            }

            bool accepted = _audioStream.EnqueuePcm(data);
            if (accepted)
            {
                Interlocked.Add(ref _totalSubmittedBytes, data.Length);

                // Warn if recognition lags by more than ~6 seconds (192 KB at 16kHz 16-bit mono)
                int buffered = _audioStream.BufferedBytes;
                if (buffered > 192000)
                {
                    double lagSec = (double)buffered / (double)_inputFormat.AvgBytesPerSec;
                    RaiseStatus(
                        TranscriberState.Delayed,
                        string.Format("認識遅延あり (バッファ残 約{0:0.0}秒)", lagSec));
                }
            }
            return accepted;
        }

        public void Stop(bool drain, int timeoutMs)
        {
            if (_engine == null)
            {
                return;
            }

            _stopping = true;
            RaiseStatus(TranscriberState.Stopping, "認識の残処理を実行中...");

            int waitBudget = timeoutMs > 0 ? timeoutMs : 3000;

            try
            {
                if (_audioStream != null)
                {
                    if (drain && _running)
                    {
                        // Append 450 ms of trailing silence so SAPI finalizes any utterance at the end
                        int padBytes = (_inputFormat.SampleRate * 2 * 450) / 1000;
                        _audioStream.EnqueuePcm(new byte[padBytes]);
                        _audioStream.CompleteAdding();
                    }
                    else
                    {
                        _audioStream.AbortImmediate();
                    }
                }

                if (_running)
                {
                    if (!_completedEvent.WaitOne(waitBudget))
                    {
                        Diagnostics.LogWarning("WindowsSpeech drain timed out; cancelling async recognition.");
                        if (_audioStream != null)
                        {
                            _audioStream.AbortImmediate();
                        }
                        try
                        {
                            _engine.RecognizeAsyncCancel();
                        }
                        catch
                        {
                        }
                        _completedEvent.WaitOne(500);
                    }
                }
            }
            catch (Exception ex)
            {
                Diagnostics.LogWarning("WindowsSpeech stop warning: " + ex.Message);
            }
            finally
            {
                _running = false;
                RaiseStatus(TranscriberState.Idle, "停止");
            }
        }

        public void Dispose()
        {
            try
            {
                Stop(false, 1000);
            }
            catch
            {
            }
            DisposeEngineInternal();
            _completedEvent.Close();
        }

        private void OnAudioStateChanged(object sender, AudioStateChangedEventArgs e)
        {
            if (_stopping || !_running) return;

            if (e.AudioState == AudioState.Speech)
            {
                RaiseStatus(TranscriberState.Running, string.Format("音声認識中 ({0})", _language));
            }
            else if (e.AudioState == AudioState.Silence)
            {
                RaiseStatus(TranscriberState.Running, string.Format("認識待機中 ({0})", _language));
            }
        }

        private void OnSpeechHypothesized(object sender, SpeechHypothesizedEventArgs e)
        {
            if (e == null || e.Result == null || string.IsNullOrEmpty(e.Result.Text))
            {
                return;
            }

            long startMs;
            long endMs;
            ExtractTimingMs(e.Result, out startMs, out endMs);

            TranscriptResult res = new TranscriptResult();
            res.SessionId = _sessionId;
            res.StreamId = "loopback";
            res.SegmentId = _activeSegmentId;
            res.StartMs = startMs;
            res.EndMs = endMs;
            res.Text = e.Result.Text;
            res.IsFinal = false;
            res.EngineId = EngineId;
            res.Language = _language;
            res.Confidence = e.Result.Confidence;

            RaiseTranscript(res);
        }

        private void OnSpeechRecognized(object sender, SpeechRecognizedEventArgs e)
        {
            if (e == null || e.Result == null || string.IsNullOrEmpty(e.Result.Text))
            {
                return;
            }

            string finalizedSegmentId = _activeSegmentId;
            _segmentCounter++;
            _activeSegmentId = FormatSegmentId(_segmentCounter);

            long startMs;
            long endMs;
            ExtractTimingMs(e.Result, out startMs, out endMs);

            TranscriptResult res = new TranscriptResult();
            res.SessionId = _sessionId;
            res.StreamId = "loopback";
            res.SegmentId = finalizedSegmentId;
            res.StartMs = startMs;
            res.EndMs = endMs;
            res.Text = e.Result.Text;
            res.IsFinal = true;
            res.EngineId = EngineId;
            res.Language = _language;
            res.Confidence = e.Result.Confidence;

            RaiseTranscript(res);
        }

        private void OnRecognizeCompleted(object sender, RecognizeCompletedEventArgs e)
        {
            _running = false;
            _completedEvent.Set();

            if (e != null && e.Error != null && !_stopping)
            {
                Diagnostics.LogError("SpeechRecognitionEngine completed with error", e.Error);
                RaiseStatus(TranscriberState.Error, "認識エラー（録音継続中）: " + e.Error.Message);
                RaiseError("Windows 音声認識でエラーが発生しました: " + e.Error.Message, e.Error, false);
            }
        }

        private void ExtractTimingMs(RecognitionResult recResult, out long startMs, out long endMs)
        {
            if (recResult != null && recResult.Audio != null)
            {
                startMs = (long)recResult.Audio.AudioPosition.TotalMilliseconds;
                endMs = startMs + (long)recResult.Audio.Duration.TotalMilliseconds;
                return;
            }

            long readBytes = _audioStream != null ? _audioStream.Position : Interlocked.Read(ref _totalSubmittedBytes);
            long approxEndMs = (_inputFormat != null && _inputFormat.AvgBytesPerSec > 0)
                ? (readBytes * 1000L) / _inputFormat.AvgBytesPerSec
                : 0L;
            startMs = Math.Max(0L, approxEndMs - 1000L);
            endMs = approxEndMs;
        }

        private static RecognizerInfo FindMatchingRecognizer(string requestedCulture)
        {
            string target = string.IsNullOrEmpty(requestedCulture) ? "ja-JP" : requestedCulture;
            RecognizerInfo fallbackTwoLetter = null;

            string twoLetter = target;
            int dashIdx = target.IndexOf('-');
            if (dashIdx > 0)
            {
                twoLetter = target.Substring(0, dashIdx);
            }

            foreach (RecognizerInfo ri in SpeechRecognitionEngine.InstalledRecognizers())
            {
                if (ri == null || ri.Culture == null) continue;
                if (string.Equals(ri.Culture.Name, target, StringComparison.OrdinalIgnoreCase))
                {
                    return ri;
                }
                if (fallbackTwoLetter == null &&
                    string.Equals(ri.Culture.TwoLetterISOLanguageName, twoLetter, StringComparison.OrdinalIgnoreCase))
                {
                    fallbackTwoLetter = ri;
                }
            }

            return fallbackTwoLetter;
        }

        private static string FormatSegmentId(int index)
        {
            return string.Format("seg_{0:0000}", index);
        }

        private void DisposeEngineInternal()
        {
            if (_engine != null)
            {
                _engine.SpeechHypothesized -= OnSpeechHypothesized;
                _engine.SpeechRecognized -= OnSpeechRecognized;
                _engine.RecognizeCompleted -= OnRecognizeCompleted;
                _engine.AudioStateChanged -= OnAudioStateChanged;
                try { _engine.Dispose(); } catch { }
                _engine = null;
            }

            if (_audioStream != null)
            {
                try { _audioStream.Dispose(); } catch { }
                _audioStream = null;
            }
        }

        private void RaiseTranscript(TranscriptResult result)
        {
            EventHandler<TranscriptReceivedEventArgs> handler = TranscriptReceived;
            if (handler != null)
            {
                handler(this, new TranscriptReceivedEventArgs(result));
            }
        }

        private void RaiseStatus(TranscriberState state, string message)
        {
            EventHandler<TranscriberStatusEventArgs> handler = StatusChanged;
            if (handler != null)
            {
                handler(this, new TranscriberStatusEventArgs(state, message));
            }
        }

        private void RaiseError(string message, Exception ex, bool recoverable)
        {
            EventHandler<TranscriberErrorEventArgs> handler = ErrorOccurred;
            if (handler != null)
            {
                handler(this, new TranscriberErrorEventArgs(message, ex, recoverable));
            }
        }
    }
}
