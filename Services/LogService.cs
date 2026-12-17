using System.Collections.Concurrent;
using System.Diagnostics;

namespace Delay_Cam.Services
{
    public static class LogService
    {
        private static readonly ConcurrentQueue<string> _logs = new();
        private const int MaxLogs = 100;
        private static string? _logFilePath;

        public static event EventHandler<string>? LogAdded;

        static LogService()
        {
            try
            {
                var documentsPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                var logFolder = Path.Combine(documentsPath, "DelayCam_Logs");
                Directory.CreateDirectory(logFolder);
                _logFilePath = Path.Combine(logFolder, $"log_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
            }
            catch { }
        }

        public static void Log(string tag, string message)
        {
            var timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
            var logMessage = $"[{timestamp}] [{tag}] {message}";

            // Ajouter à la queue
            _logs.Enqueue(logMessage);
            while (_logs.Count > MaxLogs)
            {
                _logs.TryDequeue(out _);
            }

            // Écrire dans le fichier
            try
            {
                if (_logFilePath != null)
                {
                    File.AppendAllText(_logFilePath, logMessage + Environment.NewLine);
                }
            }
            catch { }

            // Debug output
            Debug.WriteLine(logMessage);

            // Notifier les abonnés
            LogAdded?.Invoke(null, logMessage);
        }

        public static void Info(string tag, string message) => Log(tag, $"ℹ️ {message}");
        public static void Warning(string tag, string message) => Log(tag, $"⚠️ {message}");
        public static void Error(string tag, string message) => Log(tag, $"❌ {message}");
        public static void Success(string tag, string message) => Log(tag, $"✅ {message}");

        public static string GetAllLogs()
        {
            return string.Join(Environment.NewLine, _logs);
        }

        public static string? GetLogFilePath() => _logFilePath;
    }
}
