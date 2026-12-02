using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace TTRec
{
    public sealed class TranscriptStore : IDisposable
    {
        private readonly object _syncRoot = new object();
        private readonly HashSet<string> _savedSegmentIds = new HashSet<string>(StringComparer.Ordinal);
        private StreamWriter _txtWriter;
        private StreamWriter _jsonlWriter;
        private string _txtFilePath;
        private string _jsonlFilePath;
        private int _finalCount;
        private int _hypothesisCount;
        private string _allFinalText;

        public string TxtFilePath
        {
            get { return _txtFilePath; }
        }

        public string JsonlFilePath
        {
            get { return _jsonlFilePath; }
        }

        public int FinalCount
        {
            get { lock (_syncRoot) { return _finalCount; } }
        }

        public int HypothesisCount
        {
            get { lock (_syncRoot) { return _hypothesisCount; } }
        }

        public string AllFinalText
        {
            get { lock (_syncRoot) { return _allFinalText ?? ""; } }
        }

        public void Open(string txtFilePath)
        {
            string jsonlPath = "";
            if (!string.IsNullOrEmpty(txtFilePath))
            {
                string dir = Path.GetDirectoryName(txtFilePath) ?? "";
                string baseName = Path.GetFileNameWithoutExtension(txtFilePath);
                jsonlPath = Path.Combine(dir, baseName + ".jsonl");
            }
            Open(txtFilePath, jsonlPath);
        }

        public void Open(string txtFilePath, string jsonlFilePath)
        {
            lock (_syncRoot)
            {
                CloseInternal();
                _savedSegmentIds.Clear();
                _finalCount = 0;
                _hypothesisCount = 0;
                _allFinalText = "";
                _txtFilePath = txtFilePath ?? "";
                _jsonlFilePath = jsonlFilePath ?? "";

                if (!string.IsNullOrEmpty(_txtFilePath))
                {
                    EnsureParentDirectory(_txtFilePath);
                    _txtWriter = new StreamWriter(
                        new FileStream(_txtFilePath, FileMode.Create, FileAccess.Write, FileShare.Read),
                        new UTF8Encoding(false));
                    _txtWriter.AutoFlush = true;
                }

                if (!string.IsNullOrEmpty(_jsonlFilePath))
                {
                    EnsureParentDirectory(_jsonlFilePath);
                    _jsonlWriter = new StreamWriter(
                        new FileStream(_jsonlFilePath, FileMode.Create, FileAccess.Write, FileShare.Read),
                        new UTF8Encoding(false));
                    _jsonlWriter.AutoFlush = true;
                }
            }
        }

        public void HandleTranscriptEvent(object sender, TranscriptReceivedEventArgs e)
        {
            if (e == null || e.Result == null) return;
            if (e.Result.IsFinal)
            {
                AppendFinalResult(e.Result);
            }
            else
            {
                lock (_syncRoot)
                {
                    _hypothesisCount++;
                }
            }
        }

        public bool AppendFinalResult(TranscriptResult result)
        {
            if (result == null || !result.IsFinal || string.IsNullOrEmpty(result.Text))
            {
                return false;
            }

            string trimmedText = result.Text.Trim();
            if (trimmedText.Length == 0)
            {
                return false;
            }

            lock (_syncRoot)
            {
                if (!string.IsNullOrEmpty(result.SegmentId))
                {
                    if (_savedSegmentIds.Contains(result.SegmentId))
                    {
                        return false;
                    }
                    _savedSegmentIds.Add(result.SegmentId);
                }

                _finalCount++;
                _allFinalText = string.IsNullOrEmpty(_allFinalText)
                    ? trimmedText
                    : (_allFinalText + " " + trimmedText);

                if (_txtWriter != null)
                {
                    string timestamp = FormatTimeMs(result.StartMs);
                    _txtWriter.WriteLine(string.Format("{0}  {1}", timestamp, trimmedText));
                }

                if (_jsonlWriter != null)
                {
                    _jsonlWriter.WriteLine(FormatJsonLine(result, trimmedText));
                }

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

        private static string FormatJsonLine(TranscriptResult r, string cleanText)
        {
            StringBuilder sb = new StringBuilder(256);
            sb.Append("{");
            sb.AppendFormat("\"sessionId\":\"{0}\",", EscapeJson(r.SessionId ?? ""));
            sb.AppendFormat("\"streamId\":\"{0}\",", EscapeJson(r.StreamId ?? ""));
            sb.AppendFormat("\"segmentId\":\"{0}\",", EscapeJson(r.SegmentId ?? ""));
            sb.AppendFormat(CultureInfo.InvariantCulture, "\"startMs\":{0},", r.StartMs);
            sb.AppendFormat(CultureInfo.InvariantCulture, "\"endMs\":{0},", r.EndMs);
            sb.AppendFormat("\"text\":\"{0}\",", EscapeJson(cleanText));
            sb.Append("\"isFinal\":true,");
            sb.AppendFormat("\"engineId\":\"{0}\",", EscapeJson(r.EngineId ?? ""));
            sb.AppendFormat("\"language\":\"{0}\",", EscapeJson(r.Language ?? ""));
            if (r.Confidence.HasValue)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"confidence\":{0:0.0000}", r.Confidence.Value);
            }
            else
            {
                sb.Append("\"confidence\":null");
            }
            sb.Append("}");
            return sb.ToString();
        }

        private static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.AppendFormat("\\u{0:x4}", (int)c);
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            return sb.ToString();
        }

        private static void EnsureParentDirectory(string filePath)
        {
            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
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

            if (_jsonlWriter != null)
            {
                try
                {
                    _jsonlWriter.Flush();
                    _jsonlWriter.Dispose();
                }
                catch
                {
                }
                _jsonlWriter = null;
            }
        }
    }
}
