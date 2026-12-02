using System;

namespace TTRec
{
    public enum TranscriberState
    {
        Disabled = 0,
        Idle = 1,
        Running = 2,
        Delayed = 3,
        Stopping = 4,
        Error = 5
    }

    public sealed class TranscriberConfig
    {
        public string EngineId { get; set; }
        public string Language { get; set; }

        public TranscriberConfig()
        {
            EngineId = "None";
            Language = "ja-JP";
        }
    }

    public sealed class TranscriptResult
    {
        public string SessionId { get; set; }
        public string StreamId { get; set; }
        public string SegmentId { get; set; }
        public long StartMs { get; set; }
        public long EndMs { get; set; }
        public string Text { get; set; }
        public bool IsFinal { get; set; }
        public string EngineId { get; set; }
        public string Language { get; set; }
        public float? Confidence { get; set; }
    }

    public sealed class TranscriberStatusEventArgs : EventArgs
    {
        public TranscriberState State { get; private set; }
        public string Message { get; private set; }

        public TranscriberStatusEventArgs(TranscriberState state, string message)
        {
            State = state;
            Message = message;
        }
    }

    public sealed class TranscriptReceivedEventArgs : EventArgs
    {
        public TranscriptResult Result { get; private set; }

        public TranscriptReceivedEventArgs(TranscriptResult result)
        {
            Result = result;
        }
    }

    public sealed class TranscriberErrorEventArgs : EventArgs
    {
        public string Message { get; private set; }
        public Exception Exception { get; private set; }
        public bool IsRecoverable { get; private set; }

        public TranscriberErrorEventArgs(string message, Exception exception, bool isRecoverable)
        {
            Message = message;
            Exception = exception;
            IsRecoverable = isRecoverable;
        }
    }

    public interface ITranscriber : IDisposable
    {
        string EngineId { get; }
        string DisplayName { get; }
        void Initialize(TranscriberConfig config, AudioFormatInfo inputFormat);
        void Start(string sessionId);
        bool SubmitAudio(AudioChunk chunk);
        void Stop(bool drain, int timeoutMs);

        event EventHandler<TranscriptReceivedEventArgs> TranscriptReceived;
        event EventHandler<TranscriberStatusEventArgs> StatusChanged;
        event EventHandler<TranscriberErrorEventArgs> ErrorOccurred;
    }
}
