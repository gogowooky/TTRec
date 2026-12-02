using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace TTRec
{
    public sealed class RecorderErrorEventArgs : EventArgs
    {
        public string Message { get; private set; }
        public Exception Exception { get; private set; }

        public RecorderErrorEventArgs(string message, Exception exception)
        {
            Message = message;
            Exception = exception;
        }
    }

    public sealed class AudioRecorder : IDisposable
    {
        // Safe margin below the 4 GiB unsigned 32-bit RIFF WAVE chunk limit
        public const long DefaultMaxWavDataBytes = 3900000000L;
        private const int DefaultMaxQueueItems = 1500;
        private const int HeaderFlushIntervalMs = 1500;

        private readonly object _queueLock = new object();
        private readonly Queue<AudioChunk> _queue = new Queue<AudioChunk>();
        private readonly AutoResetEvent _itemAvailableEvent = new AutoResetEvent(false);

        private FileStream _fileStream;
        private BinaryWriter _writer;
        private Thread _workerThread;
        private AudioFormatInfo _inputFormat;
        private AudioFormatInfo _outputWavFormat;
        private string _wavFilePath;

        private volatile bool _accepting;
        private volatile bool _stopRequested;
        private volatile bool _limitTriggered;
        private volatile bool _faulted;

        private long _dataBytesWritten;
        private long _maxWavDataBytes;
        private int _maxQueueItems;

        public event EventHandler<RecorderErrorEventArgs> ErrorOccurred;
        public event EventHandler SizeLimitReached;

        public string WavFilePath
        {
            get { return _wavFilePath; }
        }

        public long DataBytesWritten
        {
            get { return Interlocked.Read(ref _dataBytesWritten); }
        }

        public AudioFormatInfo OutputWavFormat
        {
            get { return _outputWavFormat; }
        }

        public AudioRecorder()
            : this(DefaultMaxWavDataBytes, DefaultMaxQueueItems)
        {
        }

        public AudioRecorder(long maxWavDataBytes, int maxQueueItems)
        {
            _maxWavDataBytes = maxWavDataBytes > 65536 ? maxWavDataBytes : DefaultMaxWavDataBytes;
            _maxQueueItems = maxQueueItems > 16 ? maxQueueItems : DefaultMaxQueueItems;
        }

        public void Start(string wavFilePath, AudioFormatInfo inputFormat)
        {
            if (string.IsNullOrEmpty(wavFilePath)) throw new ArgumentNullException("wavFilePath");
            if (inputFormat == null) throw new ArgumentNullException("inputFormat");
            if (_workerThread != null) throw new InvalidOperationException("AudioRecorder is already running.");

            string directory = Path.GetDirectoryName(wavFilePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            _wavFilePath = wavFilePath;
            _inputFormat = inputFormat;
            _outputWavFormat = AudioFormatInfo.CreatePcm16(inputFormat.SampleRate, inputFormat.Channels);
            _dataBytesWritten = 0;
            _stopRequested = false;
            _limitTriggered = false;
            _faulted = false;

            lock (_queueLock)
            {
                _queue.Clear();
            }

            _fileStream = new FileStream(wavFilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
            _writer = new BinaryWriter(_fileStream, Encoding.ASCII);
            WriteWavHeader(_writer, _outputWavFormat, 0);
            _writer.Flush();

            _accepting = true;
            _workerThread = new Thread(WorkerLoop);
            _workerThread.Name = "TTRec.AudioRecorderWorker";
            _workerThread.IsBackground = true;
            _workerThread.Start();
        }

        public bool Enqueue(AudioChunk chunk)
        {
            if (!_accepting || _faulted || chunk == null)
            {
                return false;
            }

            bool overflow = false;
            lock (_queueLock)
            {
                if (_queue.Count >= _maxQueueItems)
                {
                    overflow = true;
                }
                else
                {
                    _queue.Enqueue(chunk);
                }
            }

            if (overflow)
            {
                _faulted = true;
                _accepting = false;
                RaiseError(
                    "録音キューが飽和しました。ディスク書き込みが追いついていないため録音を保護停止します。",
                    null);
                return false;
            }

            _itemAvailableEvent.Set();
            return true;
        }

        public void StopAndFinalize(int timeoutMs)
        {
            _accepting = false;
            _stopRequested = true;
            _itemAvailableEvent.Set();

            Thread worker = _workerThread;
            if (worker != null)
            {
                if (!worker.Join(timeoutMs > 0 ? timeoutMs : 5000))
                {
                    Diagnostics.LogWarning("AudioRecorder worker thread join timed out.");
                }
                _workerThread = null;
            }

            CloseAndFinalizeHeader();
        }

        public void Dispose()
        {
            try
            {
                StopAndFinalize(3000);
            }
            catch
            {
            }
            _itemAvailableEvent.Close();
        }

        private void WorkerLoop()
        {
            int lastFlushTick = Environment.TickCount;

            while (true)
            {
                AudioChunk chunk = null;
                lock (_queueLock)
                {
                    if (_queue.Count > 0)
                    {
                        chunk = _queue.Dequeue();
                    }
                }

                if (chunk == null)
                {
                    if (_stopRequested || _faulted)
                    {
                        break;
                    }
                    _itemAvailableEvent.WaitOne(50);
                    continue;
                }

                if (_faulted || _limitTriggered)
                {
                    continue;
                }

                try
                {
                    byte[] pcm16Bytes;
                    if (chunk.IsSilent)
                    {
                        int frames = 0;
                        if (chunk.Format != null && chunk.Format.BlockAlign > 0 && chunk.Data != null)
                        {
                            frames = chunk.Data.Length / chunk.Format.BlockAlign;
                        }
                        pcm16Bytes = new byte[frames * _outputWavFormat.BlockAlign];
                    }
                    else
                    {
                        pcm16Bytes = AudioConverter.ConvertToPcm16PreservingRateAndChannels(
                            chunk.Data,
                            chunk.Data != null ? chunk.Data.Length : 0,
                            chunk.Format ?? _inputFormat);
                    }

                    if (pcm16Bytes.Length == 0)
                    {
                        continue;
                    }

                    long currentWritten = Interlocked.Read(ref _dataBytesWritten);
                    if (currentWritten + pcm16Bytes.Length > _maxWavDataBytes)
                    {
                        int remainingAllowed = (int)Math.Max(0L, _maxWavDataBytes - currentWritten);
                        remainingAllowed -= (remainingAllowed % _outputWavFormat.BlockAlign);
                        if (remainingAllowed > 0)
                        {
                            _fileStream.Write(pcm16Bytes, 0, remainingAllowed);
                            Interlocked.Add(ref _dataBytesWritten, remainingAllowed);
                        }

                        UpdateWavHeaderInPlace();
                        _limitTriggered = true;
                        _accepting = false;
                        RaiseSizeLimitReached();
                        continue;
                    }

                    _fileStream.Write(pcm16Bytes, 0, pcm16Bytes.Length);
                    Interlocked.Add(ref _dataBytesWritten, pcm16Bytes.Length);

                    int nowTick = Environment.TickCount;
                    if ( unchecked(nowTick - lastFlushTick) >= HeaderFlushIntervalMs )
                    {
                        UpdateWavHeaderInPlace();
                        lastFlushTick = nowTick;
                    }
                }
                catch (Exception ex)
                {
                    _faulted = true;
                    _accepting = false;
                    Diagnostics.LogError("Error writing WAV data", ex);
                    TrySafeHeaderFlush();
                    RaiseError("WAVファイル書き込み中にエラーが発生しました: " + ex.Message, ex);
                }
            }

            TrySafeHeaderFlush();
        }

        private void UpdateWavHeaderInPlace()
        {
            if (_fileStream == null || !_fileStream.CanWrite || !_fileStream.CanSeek)
            {
                return;
            }

            long dataLen = Interlocked.Read(ref _dataBytesWritten);
            if (dataLen < 0) dataLen = 0;
            uint dataChunkSize = dataLen > uint.MaxValue - 36 ? (uint.MaxValue - 36) : (uint)dataLen;
            uint riffChunkSize = dataChunkSize + 36u;

            long endPos = _fileStream.Position;
            _fileStream.Seek(4, SeekOrigin.Begin);
            _writer.Write(riffChunkSize);
            _fileStream.Seek(40, SeekOrigin.Begin);
            _writer.Write(dataChunkSize);
            _fileStream.Seek(endPos, SeekOrigin.Begin);
            _fileStream.Flush();
        }

        private void TrySafeHeaderFlush()
        {
            try
            {
                UpdateWavHeaderInPlace();
            }
            catch
            {
            }
        }

        private void CloseAndFinalizeHeader()
        {
            if (_fileStream != null)
            {
                try
                {
                    UpdateWavHeaderInPlace();
                    _fileStream.Flush(true);
                }
                catch (Exception ex)
                {
                    Diagnostics.LogWarning("Final WAV header flush warning: " + ex.Message);
                }

                try
                {
                    if (_writer != null) _writer.Close();
                }
                catch
                {
                }

                try
                {
                    _fileStream.Dispose();
                }
                catch
                {
                }

                _writer = null;
                _fileStream = null;
            }
        }

        private static void WriteWavHeader(BinaryWriter writer, AudioFormatInfo format, uint dataByteLength)
        {
            uint riffSize = 36u + dataByteLength;

            // RIFF chunk
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(riffSize);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));

            // fmt subchunk (16 bytes PCM)
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write((uint)16);
            writer.Write((ushort)WasapiConstants.WAVE_FORMAT_PCM);
            writer.Write((ushort)format.Channels);
            writer.Write((uint)format.SampleRate);
            writer.Write((uint)format.AvgBytesPerSec);
            writer.Write((ushort)format.BlockAlign);
            writer.Write((ushort)format.BitsPerSample);

            // data subchunk
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(dataByteLength);
        }

        private void RaiseError(string message, Exception ex)
        {
            EventHandler<RecorderErrorEventArgs> handler = ErrorOccurred;
            if (handler != null)
            {
                handler(this, new RecorderErrorEventArgs(message, ex));
            }
        }

        private void RaiseSizeLimitReached()
        {
            EventHandler handler = SizeLimitReached;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }
    }
}
