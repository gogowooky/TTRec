using System;

namespace TTRec
{
    public static class AudioConverter
    {
        public static void CalculateLevel(
            byte[] data,
            int byteCount,
            AudioFormatInfo format,
            bool isSilent,
            out float peak,
            out float rms)
        {
            peak = 0.0f;
            rms = 0.0f;

            if (isSilent || data == null || byteCount <= 0 || format == null || format.BlockAlign <= 0)
            {
                return;
            }

            int validBytes = Math.Min(byteCount, data.Length);
            int frameCount = validBytes / format.BlockAlign;
            if (frameCount <= 0)
            {
                return;
            }

            int channels = format.Channels;
            if (channels <= 0) return;

            int bytesPerSample = format.BitsPerSample / 8;
            if (bytesPerSample <= 0) return;

            double sumSquares = 0.0;
            int totalSamples = frameCount * channels;
            float maxAbs = 0.0f;

            int offset = 0;
            for (int f = 0; f < frameCount; f++)
            {
                for (int c = 0; c < channels; c++)
                {
                    float sample = ReadNormalizedSample(data, offset, format);
                    float abs = sample < 0.0f ? -sample : sample;
                    if (abs > 1.0f) abs = 1.0f;
                    if (abs > maxAbs) maxAbs = abs;
                    sumSquares += (double)sample * (double)sample;
                    offset += bytesPerSample;
                }
            }

            peak = maxAbs;
            if (totalSamples > 0)
            {
                double meanSq = sumSquares / (double)totalSamples;
                float r = (float)Math.Sqrt(meanSq);
                if (r > 1.0f) r = 1.0f;
                rms = r;
            }
        }

        public static byte[] ConvertToPcm16PreservingRateAndChannels(
            byte[] data,
            int byteCount,
            AudioFormatInfo srcFormat)
        {
            if (srcFormat == null)
            {
                throw new ArgumentNullException("srcFormat");
            }

            if (data == null || byteCount <= 0)
            {
                return new byte[0];
            }

            int validBytes = Math.Min(byteCount, data.Length);

            // Fast path when already 16-bit signed PCM
            if (srcFormat.Encoding == SampleEncoding.PcmSigned && srcFormat.BitsPerSample == 16)
            {
                byte[] directCopy = new byte[validBytes];
                Buffer.BlockCopy(data, 0, directCopy, 0, validBytes);
                return directCopy;
            }

            int frameCount = validBytes / srcFormat.BlockAlign;
            int channels = srcFormat.Channels;
            int srcBytesPerSample = srcFormat.BitsPerSample / 8;
            byte[] dst = new byte[frameCount * channels * 2];

            int srcOffset = 0;
            int dstOffset = 0;

            for (int f = 0; f < frameCount; f++)
            {
                for (int c = 0; c < channels; c++)
                {
                    float sample = ReadNormalizedSample(data, srcOffset, srcFormat);
                    short pcm16 = FloatToPcm16(sample);
                    dst[dstOffset] = (byte)(pcm16 & 0xFF);
                    dst[dstOffset + 1] = (byte)((pcm16 >> 8) & 0xFF);
                    srcOffset += srcBytesPerSample;
                    dstOffset += 2;
                }
            }

            return dst;
        }

        public static byte[] ConvertToMono16kPcm16(
            byte[] data,
            int byteCount,
            AudioFormatInfo srcFormat)
        {
            return ConvertToMonoPcm16(data, byteCount, srcFormat, 16000);
        }

        public static byte[] ConvertToMonoPcm16(
            byte[] data,
            int byteCount,
            AudioFormatInfo srcFormat,
            int targetSampleRate)
        {
            if (srcFormat == null) throw new ArgumentNullException("srcFormat");
            if (targetSampleRate <= 0) throw new ArgumentOutOfRangeException("targetSampleRate");

            if (data == null || byteCount <= 0 || srcFormat.BlockAlign <= 0)
            {
                return new byte[0];
            }

            int validBytes = Math.Min(byteCount, data.Length);
            int srcFrames = validBytes / srcFormat.BlockAlign;
            if (srcFrames <= 0)
            {
                return new byte[0];
            }

            int channels = srcFormat.Channels;
            int bytesPerSample = srcFormat.BitsPerSample / 8;

            // Step 1: Downmix to mono float
            float[] mono = new float[srcFrames];
            float invChannels = 1.0f / (float)channels;
            int offset = 0;
            for (int f = 0; f < srcFrames; f++)
            {
                float sum = 0.0f;
                for (int c = 0; c < channels; c++)
                {
                    sum += ReadNormalizedSample(data, offset, srcFormat);
                    offset += bytesPerSample;
                }
                mono[f] = sum * invChannels;
            }

            // Step 2: Resample to targetSampleRate
            if (srcFormat.SampleRate == targetSampleRate)
            {
                byte[] sameRateOut = new byte[srcFrames * 2];
                int outPos = 0;
                for (int i = 0; i < srcFrames; i++)
                {
                    short s = FloatToPcm16(mono[i]);
                    sameRateOut[outPos] = (byte)(s & 0xFF);
                    sameRateOut[outPos + 1] = (byte)((s >> 8) & 0xFF);
                    outPos += 2;
                }
                return sameRateOut;
            }

            int dstFrames = (int)((long)srcFrames * (long)targetSampleRate / (long)srcFormat.SampleRate);
            if (dstFrames <= 0)
            {
                return new byte[0];
            }

            byte[] dst = new byte[dstFrames * 2];
            double ratio = (double)srcFormat.SampleRate / (double)targetSampleRate;
            int dstPos = 0;

            for (int i = 0; i < dstFrames; i++)
            {
                double srcStart = i * ratio;
                double srcEnd = (i + 1) * ratio;

                int idxStart = (int)srcStart;
                int idxEnd = (int)srcEnd;

                float sampleValue;
                if (ratio >= 1.0 && idxEnd > idxStart)
                {
                    // Box-averaging anti-alias downsample (e.g. 48kHz -> 16kHz averages 3 samples)
                    if (idxEnd > srcFrames) idxEnd = srcFrames;
                    float acc = 0.0f;
                    int count = 0;
                    for (int k = idxStart; k < idxEnd; k++)
                    {
                        acc += mono[k];
                        count++;
                    }
                    sampleValue = count > 0 ? (acc / (float)count) : mono[Math.Min(idxStart, srcFrames - 1)];
                }
                else
                {
                    // Linear interpolation
                    int idx0 = Math.Min(idxStart, srcFrames - 1);
                    int idx1 = Math.Min(idx0 + 1, srcFrames - 1);
                    float frac = (float)(srcStart - idx0);
                    sampleValue = mono[idx0] + (mono[idx1] - mono[idx0]) * frac;
                }

                short pcm = FloatToPcm16(sampleValue);
                dst[dstPos] = (byte)(pcm & 0xFF);
                dst[dstPos + 1] = (byte)((pcm >> 8) & 0xFF);
                dstPos += 2;
            }

            return dst;
        }

        private static float ReadNormalizedSample(byte[] data, int offset, AudioFormatInfo format)
        {
            if (format.Encoding == SampleEncoding.IeeeFloat)
            {
                if (format.BitsPerSample == 32)
                {
                    float v = BitConverter.ToSingle(data, offset);
                    if (float.IsNaN(v) || float.IsInfinity(v)) return 0.0f;
                    return v;
                }
                if (format.BitsPerSample == 64)
                {
                    double d = BitConverter.ToDouble(data, offset);
                    if (double.IsNaN(d) || double.IsInfinity(d)) return 0.0f;
                    return (float)d;
                }
            }
            else if (format.Encoding == SampleEncoding.PcmSigned)
            {
                if (format.BitsPerSample == 16)
                {
                    short s = (short)(data[offset] | (data[offset + 1] << 8));
                    return (float)s / 32768.0f;
                }
                if (format.BitsPerSample == 24)
                {
                    int s24 = (data[offset] << 8) | (data[offset + 1] << 16) | (data[offset + 2] << 24);
                    s24 >>= 8;
                    return (float)s24 / 8388608.0f;
                }
                if (format.BitsPerSample == 32)
                {
                    int s32 = BitConverter.ToInt32(data, offset);
                    return (float)((double)s32 / 2147483648.0);
                }
                if (format.BitsPerSample == 8)
                {
                    int u8 = data[offset] - 128;
                    return (float)u8 / 128.0f;
                }
            }
            return 0.0f;
        }

        private static short FloatToPcm16(float sample)
        {
            if (sample >= 1.0f) return short.MaxValue;
            if (sample <= -1.0f) return short.MinValue;
            int scaled = (int)Math.Round((double)sample * 32767.0);
            if (scaled > short.MaxValue) return short.MaxValue;
            if (scaled < short.MinValue) return short.MinValue;
            return (short)scaled;
        }
    }
}
