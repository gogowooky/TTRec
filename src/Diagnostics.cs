using System;
using System.IO;
using System.Text;

namespace TTRec
{
    public static class Diagnostics
    {
        private static readonly object SyncRoot = new object();
        private static string _logFilePath;

        public static string LogFilePath
        {
            get { return _logFilePath; }
        }

        public static void Initialize(string logDirectory)
        {
            lock (SyncRoot)
            {
                try
                {
                    if (string.IsNullOrEmpty(logDirectory))
                    {
                        return;
                    }
                    if (!Directory.Exists(logDirectory))
                    {
                        Directory.CreateDirectory(logDirectory);
                    }
                    string datePart = DateTime.Now.ToString("yyyyMMdd");
                    _logFilePath = Path.Combine(logDirectory, string.Format("ttrec_diag_{0}.log", datePart));
                }
                catch
                {
                    _logFilePath = null;
                }
            }
        }

        public static void LogInfo(string message)
        {
            Write("INFO", message);
        }

        public static void LogWarning(string message)
        {
            Write("WARN", message);
        }

        public static void LogError(string message, Exception ex)
        {
            if (ex != null)
            {
                Write("ERROR", string.Format("{0} | {1}: {2}", message, ex.GetType().Name, ex.Message));
            }
            else
            {
                Write("ERROR", message);
            }
        }

        private static void Write(string level, string message)
        {
            // Privacy rule: never log spoken text, audio bytes, or secret keys.
            lock (SyncRoot)
            {
                if (string.IsNullOrEmpty(_logFilePath))
                {
                    return;
                }
                try
                {
                    string line = string.Format(
                        "{0} [{1}] {2}{3}",
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                        level,
                        message ?? "",
                        Environment.NewLine);
                    File.AppendAllText(_logFilePath, line, new UTF8Encoding(false));
                }
                catch
                {
                }
            }
        }
    }
}
