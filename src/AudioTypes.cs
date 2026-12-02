using System;

namespace TTRec
{
    public enum SampleEncoding
    {
        Unknown = 0,
        PcmSigned = 1,
        IeeeFloat = 2
    }

    public sealed class AudioFormatInfo
    {
        public int SampleRate { get; private set; }
        public int Channels { get; private set; }
        public int BitsPerSample { get; private set; }
        public int ValidBitsPerSample { get; private set; }
        public int BlockAlign { get; private set; }
        public int AvgBytesPerSec { get; private set; }
        public SampleEncoding Encoding { get; private set; }

        public AudioFormatInfo(
            int sampleRate,
            int channels,
            int bitsPerSample,
            int validBitsPerSample,
            int blockAlign,
            int avgBytesPerSec,
            SampleEncoding encoding)
        {
            SampleRate = sampleRate;
            Channels = channels;
            BitsPerSample = bitsPerSample;
            ValidBitsPerSample = validBitsPerSample;
            BlockAlign = blockAlign;
            AvgBytesPerSec = avgBytesPerSec;
            Encoding = encoding;
        }

        public static AudioFormatInfo CreatePcm16(int sampleRate, int channels)
        {
            int blockAlign = channels * 2;
            int avgBytes = sampleRate * blockAlign;
            return new AudioFormatInfo(sampleRate, channels, 16, 16, blockAlign, avgBytes, SampleEncoding.PcmSigned);
        }

        public override string ToString()
        {
            return string.Format(
                "{0} Hz / {1} ch / {2}-bit ({3})",
                SampleRate,
                Channels,
                BitsPerSample,
                Encoding);
        }
    }

    public sealed class AudioChunk
    {
        public byte[] Data { get; private set; }
        public AudioFormatInfo Format { get; private set; }
        public string StreamId { get; private set; }
        public long SamplePosition { get; private set; }
        public long RelativeMs { get; private set; }
        public long SequenceNumber { get; private set; }
        public bool IsSilent { get; private set; }

        public AudioChunk(
            byte[] data,
            AudioFormatInfo format,
            string streamId,
            long samplePosition,
            long relativeMs,
            long sequenceNumber,
            bool isSilent)
        {
            Data = data;
            Format = format;
            StreamId = streamId;
            SamplePosition = samplePosition;
            RelativeMs = relativeMs;
            SequenceNumber = sequenceNumber;
            IsSilent = isSilent;
        }
    }

    public sealed class AudioDeviceInfo
    {
        public string Id { get; private set; }
        public string FriendlyName { get; private set; }
        public bool IsDefault { get; private set; }
        public bool IsDefaultSelectionEntry { get; private set; }

        public AudioDeviceInfo(string id, string friendlyName, bool isDefault, bool isDefaultSelectionEntry)
        {
            Id = id;
            FriendlyName = friendlyName;
            IsDefault = isDefault;
            IsDefaultSelectionEntry = isDefaultSelectionEntry;
        }

        public override string ToString()
        {
            if (IsDefaultSelectionEntry)
            {
                return string.Format("既定の出力デバイス ({0})", FriendlyName);
            }
            if (IsDefault)
            {
                return string.Format("{0} [現在既定]", FriendlyName);
            }
            return FriendlyName;
        }
    }
}
