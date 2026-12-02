using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TTRec
{
    public sealed class TranscriptStore : IDisposable
    {
        private readonly object _syncRoot = new object();
        private readonly HashSet<string> _savedSegmentIds = new HashSet<string>(StringComparer.Ordinal);
        private StreamWriter _txtWriter;
        private string _txtFilePath;

        public string TxtFilePath
        {
            get { return _txtFilePath; }
        }

        public void Open(string txtFilePath)
        {
            lock (_syncRoot)
            {
                CloseInternal();
                _savedSegmentIds.Clear();
                _txtFilePath = txtFilePath;

                string dir = Path.GetDirectoryName(txtFilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                _txtWriter = new StreamWriter(
                    new FileStream(txtFilePath, FileMode.Create, FileAccess.Write, FileShare.Read),
                    new UTF8Encoding(false));
                _txtWriter.AutoFlush = true;
            }
        }

        public bool AppendFinalResult(TranscriptResult result)
        {
            if (result == null || !result.IsFinal || string.IsNullOrEmpty(result.Text))
            {
                return false;
            }

            lock (_syncRoot)
            {
                if (_txtWriter == null)
                {
                    return false;
                }

                if (!string.IsNullOrEmpty(result.SegmentId))
                {
                    if (_savedSegmentIds.Contains(result.SegmentId))
                    {
                        return false;
                    }
                    _savedSegmentIds.Add(result.SegmentId);
                }

                string timestamp = FormatTimeMs(result.StartMs);
                _txtWriter.WriteLine(string.Format("{0}  {1}", timestamp, result.Text.Trim()));
                return true;
            }
        }

        public static string FormatTimeMs(long ms)
        {
            if (ms < 0) ms = 0;
            TimeSpan ts = TimeSpan.FromMilliseconds(ms);
            return string.Format(
                "{0:00}:{1:00}:{2:00}",
                (int)ts.TotalHours,
                ts.Minutes,
                ts.Seconds);
        }

        public void Dispose()
        {
            lock (_syncRoot)
            {
                CloseInternal();
            }
        }

        private void CloseInternal()
        {
            if (_txtWriter != null)
            {
                try
                {
                    _txtWriter.Flush();
                    _txtWriter.Dispose();
                }
                catch
                {
                }
                _txtWriter = null;
            }
        }
    }
}
