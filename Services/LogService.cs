namespace Delay_Cam.Services
{
    using Delay_Cam.Services.Logging;

    /// <summary>
    /// Façade historique utilisée par les vues. Toute la mécanique (asynchrone,
    /// fichier, logcat, anneau mémoire, capture de crash) vit dans
    /// <see cref="AppLog"/>. Le cloisonnement par domaine est décrit dans
    /// <see cref="LogHub"/>.
    /// </summary>
    public static class LogService
    {
        public static string LogDirectory => AppLog.DirectoryPath;

        /// <summary>Dossier de la session courante (un fichier par domaine).</summary>
        public static string SessionDirectory => AppLog.SessionDirectory;

        public static string? GetLogFilePath() => AppLog.SessionFile;

        /// <summary>Journal caméra dédié : objectif, réglages, erreurs du HAL.</summary>
        public static string CameraLogFile => AppLog.GetFile(LogDomain.Camera);

        public static string GetAllLogs() => AppLog.GetRecentText(400);

        public static void Log(string tag, string message) => AppLog.Info(tag, message);

        public static void Info(string tag, string message) => AppLog.Info(tag, message);

        public static void Warning(string tag, string message) => AppLog.Warn(tag, message);

        public static void Error(string tag, string message) => AppLog.Error(tag, message);

        public static void Success(string tag, string message) => AppLog.Info(tag, message);
    }
}
