using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Omen8F06Hub.Models;

namespace Omen8F06Hub.Services
{
    public class LogEntry
    {
        public DateTime Time { get; set; }
        public string Level { get; set; }
        public string Category { get; set; }
        public string Message { get; set; }
        public string RawContext { get; set; }

        public string FormatLine()
        {
            if (string.IsNullOrEmpty(RawContext))
                return string.Format("[{0:HH:mm:ss.fff}] [{1,-5}] [{2}] {3}", Time, Level, Category, Message);
            return string.Format("[{0:HH:mm:ss.fff}] [{1,-5}] [{2}] {3} | 详情: {4}", Time, Level, Category, Message, RawContext);
        }
    }

    public static class AppLogger
    {
        private const int MaxRingEntries = 600;
        private static readonly object _lock = new object();
        private static readonly List<LogEntry> _ring = new List<LogEntry>();
        private static string _logFilePath;

        public static event Action<LogEntry> EntryAdded;

        public static void Initialize()
        {
            lock (_lock)
            {
                try
                {
                    string logDir = Path.Combine(ConfigStore.DataDir, "logs");
                    if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);
                    _logFilePath = Path.Combine(logDir, string.Format("omen8f06_{0:yyyyMMdd}.log", DateTime.Now));
                }
                catch
                {
                    _logFilePath = null;
                }
            }
        }

        public static string LogFilePath
        {
            get { return _logFilePath ?? ""; }
        }

        public static void Info(string category, string message, string rawContext = null)
        {
            Write("INFO", category, message, rawContext);
        }

        public static void Audit(string category, string message, string rawContext = null)
        {
            Write("AUDIT", category, message, rawContext);
        }

        public static void Warn(string category, string message, string rawContext = null)
        {
            Write("WARN", category, message, rawContext);
        }

        public static void Error(string category, string message, string rawContext = null)
        {
            Write("ERROR", category, message, rawContext);
        }

        private static void Write(string level, string category, string message, string rawContext)
        {
            LogEntry entry = new LogEntry
            {
                Time = DateTime.Now,
                Level = level,
                Category = category ?? "CORE",
                Message = message ?? "",
                RawContext = rawContext
            };

            lock (_lock)
            {
                _ring.Add(entry);
                if (_ring.Count > MaxRingEntries) _ring.RemoveAt(0);
                if (!string.IsNullOrEmpty(_logFilePath))
                {
                    try
                    {
                        File.AppendAllText(_logFilePath, entry.FormatLine() + Environment.NewLine, new UTF8Encoding(false));
                    }
                    catch { }
                }
            }

            Action<LogEntry> handler = EntryAdded;
            if (handler != null)
            {
                try { handler(entry); } catch { }
            }
        }

        public static LogEntry[] Snapshot()
        {
            lock (_lock)
            {
                return _ring.ToArray();
            }
        }

        public static string ExportText()
        {
            LogEntry[] entries = Snapshot();
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < entries.Length; i++)
            {
                sb.AppendLine(entries[i].FormatLine());
            }
            return sb.ToString();
        }
    }
}
