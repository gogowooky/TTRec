using System;

namespace TTRec
{
    public sealed class NullTranscriber : ITranscriber
    {
        public string EngineId
        {
            get { return "None"; }
        }

        public string DisplayName
        {
            get { return "なし（録音専用モード）"; }
        }

        public event EventHandler<TranscriptReceivedEventArgs> TranscriptReceived;
        public event EventHandler<TranscriberStatusEventArgs> StatusChanged;
        public event EventHandler<TranscriberErrorEventArgs> ErrorOccurred;

        public void Initialize(TranscriberConfig config, AudioFormatInfo inputFormat)
        {
            RaiseStatus(TranscriberState.Disabled, "認識なし（録音専用）");
        }

        public void Start(string sessionId)
        {
            RaiseStatus(TranscriberState.Disabled, "認識なし（録音専用）");
        }

        public bool SubmitAudio(AudioChunk chunk)
        {
            return true;
        }

        public void Stop(bool drain, int timeoutMs)
        {
            RaiseStatus(TranscriberState.Disabled, "停止（録音専用）");
        }

        public void Dispose()
        {
            // Nothing to release in NullTranscriber.
            // Touch unused events to avoid compiler warnings.
            if (TranscriptReceived != null) { }
            if (ErrorOccurred != null) { }
        }

        private void RaiseStatus(TranscriberState state, string message)
        {
            EventHandler<TranscriberStatusEventArgs> handler = StatusChanged;
            if (handler != null)
            {
                handler(this, new TranscriberStatusEventArgs(state, message));
            }
        }
    }

    public sealed class CallbackTranscriber : ITranscriber
    {
        private readonly string _engineId;
        private readonly string _displayName;
        private readonly Func<AudioChunk, bool> _onSubmit;

        public string EngineId
        {
            get { return _engineId; }
        }

        public string DisplayName
        {
            get { return _displayName; }
        }

        public event EventHandler<TranscriptReceivedEventArgs> TranscriptReceived;
        public event EventHandler<TranscriberStatusEventArgs> StatusChanged;
        public event EventHandler<TranscriberErrorEventArgs> ErrorOccurred;

        public CallbackTranscriber(string engineId, string displayName, Func<AudioChunk, bool> onSubmit)
        {
            _engineId = string.IsNullOrEmpty(engineId) ? "Callback" : engineId;
            _displayName = string.IsNullOrEmpty(displayName) ? "Callback Transcriber" : displayName;
            _onSubmit = onSubmit;
        }

        public void Initialize(TranscriberConfig config, AudioFormatInfo inputFormat)
        {
            RaiseStatus(TranscriberState.Idle, "初期化完了");
        }

        public void Start(string sessionId)
        {
            RaiseStatus(TranscriberState.Running, "認識中");
        }

        public bool SubmitAudio(AudioChunk chunk)
        {
            if (_onSubmit != null)
            {
                return _onSubmit(chunk);
            }
            return true;
        }

        public void Stop(bool drain, int timeoutMs)
        {
            RaiseStatus(TranscriberState.Idle, "停止");
        }

        public void Dispose()
        {
            if (TranscriptReceived != null) { }
            if (ErrorOccurred != null) { }
        }

        private void RaiseStatus(TranscriberState state, string message)
        {
            EventHandler<TranscriberStatusEventArgs> handler = StatusChanged;
            if (handler != null)
            {
                handler(this, new TranscriberStatusEventArgs(state, message));
            }
        }
    }
}
