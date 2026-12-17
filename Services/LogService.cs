namespace Delay_Cam.Services
{
    /// <summary>
    /// Façade historique utilisée par les vues. Toute la mécanique (asynchrone,
    /// fichier, logcat, anneau mémoire, capture de crash) vit dans
    /// <see cref="AppLog"/>.
    /// </summary>
    public static class LogService
    {
        public static string LogDirectory => AppLog.DirectoryPath;

        public static string? GetLogFilePath() => AppLog.SessionFile;

        public static string GetAllLogs() => AppLog.GetRecentText(400);

        public static void Log(string tag, string message) => AppLog.Info(tag, message);

        public static void Info(string tag, string message) => AppLog.Info(tag, message);

        public static void Warning(string tag, string message) => AppLog.Warn(tag, message);

        public static void Error(string tag, string message) => AppLog.Error(tag, message);

        public static void Success(string tag, string message) => AppLog.Info(tag, message);
    }
}
