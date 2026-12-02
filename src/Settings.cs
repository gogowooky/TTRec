using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TTRec
{
    public sealed class AppSettings
    {
        public string OutputDirectory { get; set; }
        public string SelectedDeviceId { get; set; }
        public string SelectedEngineId { get; set; }
        public string SelectedLanguage { get; set; }

        public AppSettings()
        {
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(docs))
            {
                docs = AppDomain.CurrentDomain.BaseDirectory;
            }
            OutputDirectory = Path.Combine(Path.Combine(docs, "TTRec"), "Recordings");
            SelectedDeviceId = "";
            SelectedEngineId = "WindowsSpeech";
            SelectedLanguage = "ja-JP";
        }

        public static AppSettings Load(string filePath)
        {
            AppSettings settings = new AppSettings();
            try
            {
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                {
                    return settings;
                }

                string[] lines = File.ReadAllLines(filePath, Encoding.UTF8);
                Dictionary<string, string> map = ParseFlatJsonLines(lines);

                string val;
                if (map.TryGetValue("OutputDirectory", out val) && !string.IsNullOrEmpty(val))
                {
                    settings.OutputDirectory = val;
                }
                if (map.TryGetValue("SelectedDeviceId", out val) && val != null)
                {
                    settings.SelectedDeviceId = val;
                }
                if (map.TryGetValue("SelectedEngineId", out val) && !string.IsNullOrEmpty(val))
                {
                    settings.SelectedEngineId = val;
                }
                if (map.TryGetValue("SelectedLanguage", out val) && !string.IsNullOrEmpty(val))
                {
                    settings.SelectedLanguage = val;
                }
            }
            catch (Exception ex)
            {
                Diagnostics.LogWarning("Failed to load settings, using defaults: " + ex.Message);
            }
            return settings;
        }

        public void Save(string filePath)
        {
            try
            {
                if (string.IsNullOrEmpty(filePath))
                {
                    return;
                }

                string dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                StringBuilder sb = new StringBuilder();
                sb.AppendLine("{");
                sb.AppendFormat("  \"OutputDirectory\": \"{0}\",", EscapeJson(OutputDirectory ?? "")).AppendLine();
                sb.AppendFormat("  \"SelectedDeviceId\": \"{0}\",", EscapeJson(SelectedDeviceId ?? "")).AppendLine();
                sb.AppendFormat("  \"SelectedEngineId\": \"{0}\",", EscapeJson(SelectedEngineId ?? "None")).AppendLine();
                sb.AppendFormat("  \"SelectedLanguage\": \"{0}\"", EscapeJson(SelectedLanguage ?? "ja-JP")).AppendLine();
                sb.AppendLine("}");

                File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Diagnostics.LogWarning("Failed to save settings: " + ex.Message);
            }
        }

        private static Dictionary<string, string> ParseFlatJsonLines(string[] lines)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (lines == null) return result;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line == "{" || line == "}") continue;
                if (line.EndsWith(",", StringComparison.Ordinal))
                {
                    line = line.Substring(0, line.Length - 1).Trim();
                }

                int colonIndex = line.IndexOf(':');
                if (colonIndex <= 0) continue;

                string rawKey = line.Substring(0, colonIndex).Trim();
                string rawVal = line.Substring(colonIndex + 1).Trim();

                string key = UnquoteJson(rawKey);
                string val = UnquoteJson(rawVal);
                if (!string.IsNullOrEmpty(key))
                {
                    result[key] = val;
                }
            }
            return result;
        }

        private static string UnquoteJson(string s)
        {
            if (s == null) return "";
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
            {
                s = s.Substring(1, s.Length - 2);
            }
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char next = s[i + 1];
                    if (next == '\\' || next == '"' || next == '/')
                    {
                        sb.Append(next);
                        i++;
                        continue;
                    }
                    if (next == 'n') { sb.Append('\n'); i++; continue; }
                    if (next == 'r') { sb.Append('\r'); i++; continue; }
                    if (next == 't') { sb.Append('\t'); i++; continue; }
                }
                sb.Append(c);
            }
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
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }
    }
}
