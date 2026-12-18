using System.Collections.Concurrent;
using System.Diagnostics;

#if ANDROID
using AndroidLog = Android.Util.Log;
#endif

namespace Delay_Cam.Services
{
    public enum LogLevel
    {
        Trace = 0,
        Debug = 1,
        Info = 2,
        Warn = 3,
        Error = 4,
        Critical = 5
    }

    /// <summary>
    /// Journalisation applicative conçue pour le diagnostic terrain.
    ///
    /// - Écriture **asynchrone** (file + thread dédié, flush toutes les 200 ms) :
    ///   aucun I/O fichier sur les threads caméra / GL / UI.
    /// - Triple sortie : fichier de session + `logcat` (tag <c>DelayCam</c>) + Debug.
    /// - Chaque ligne porte l'horodatage, le temps écoulé depuis le démarrage, la
    ///   gravité, la catégorie et le **thread** (indispensable pour un pipeline
    ///   multi-thread : caméra, GL, UI).
    /// - Anneau mémoire des N dernières lignes pour consultation / copie depuis l'app.
    /// - <see cref="Flush"/> bloquant utilisable depuis les gestionnaires de crash.
    /// </summary>
    public static class AppLog
    {
        private const int RingCapacity = 3000;

        /// <summary>Motif de recherche logcat : <c>adb logcat -s DelayCam:*</c></summary>
        public const string LogcatTag = "DelayCam";

        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static readonly ConcurrentQueue<string> Pending = new();
        private static readonly Queue<string> Ring = new(RingCapacity);
        private static readonly object RingLock = new();
        private static readonly object FlushLock = new();

        private static readonly LogLevel MinimumLevel =
#if DEBUG
            LogLevel.Debug;
#else
            LogLevel.Info;
#endif

        /// <summary>
        /// Vrai si les traces <c>Debug</c> sont écrites (faux en Release). Permet de
        /// **ne pas formater** les chaînes de diagnostic dans les boucles chaudes
        /// (heartbeat, statistiques par seconde) : en production elles coûteraient des
        /// allocations pour un message aussitôt jeté.
        /// </summary>
        public static bool IsDebugEnabled => MinimumLevel <= LogLevel.Debug;

        private static string? _directory;
        private static string? _sessionFile;
        private static Thread? _writer;
        private static volatile bool _running;
        private static int _initialized;

        public static string DirectoryPath => _directory ?? "(non initialisé)";

        public static string? SessionFile => _sessionFile;

        public static void Initialize(string prefix = "delaycam")
        {
            if (Interlocked.Exchange(ref _initialized, 1) == 1) return;

            try
            {
                _directory = ResolveDirectory();
                Directory.CreateDirectory(_directory);
                DeleteOldSessions(_directory);

                _sessionFile = Path.Combine(_directory, $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss}.log");

                _running = true;
                _writer = new Thread(WriterLoop)
                {
                    IsBackground = true,
                    Name = "AppLogWriter"
                };
                _writer.Start();

                Info("AppLog", $"Session de journalisation : {_sessionFile}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"AppLog init impossible : {ex}");
            }
        }

        public static void Trace(string category, string message) => Write(LogLevel.Trace, category, message);
        public static void Debug(string category, string message) => Write(LogLevel.Debug, category, message);
        public static void Info(string category, string message) => Write(LogLevel.Info, category, message);
        public static void Warn(string category, string message) => Write(LogLevel.Warn, category, message);

        public static void Error(string category, string message, Exception? exception = null) =>
            Write(LogLevel.Error, category, message, exception);

        public static void Critical(string category, string message, Exception? exception = null) =>
            Write(LogLevel.Critical, category, message, exception);

        public static void Write(LogLevel level, string category, string message, Exception? exception = null)
        {
            if (level < MinimumLevel) return;
            if (_initialized == 0) Initialize();

            string? threadName = Thread.CurrentThread.Name;
            if (string.IsNullOrEmpty(threadName)) threadName = $"thr{Environment.CurrentManagedThreadId}";

            string line =
                $"{DateTime.Now:HH:mm:ss.fff} [+{Clock.ElapsedMilliseconds,7} ms] " +
                $"{level.ToString().ToUpperInvariant(),-8} [{category}] ({threadName}) {message}";

            if (exception != null)
            {
                line += Environment.NewLine + "    " + exception.ToString().Replace("\n", "\n    ");
            }

            AddToRing(line);
            Pending.Enqueue(line);

            System.Diagnostics.Debug.WriteLine(line);

#if ANDROID
            try
            {
                switch (level)
                {
                    case LogLevel.Error:
                    case LogLevel.Critical:
                        AndroidLog.Error(LogcatTag, line);
                        break;
                    case LogLevel.Warn:
                        AndroidLog.Warn(LogcatTag, line);
                        break;
                    default:
                        AndroidLog.Info(LogcatTag, line);
                        break;
                }
            }
            catch { }
#endif
        }

        /// <summary>N dernières lignes (affichage / copie depuis l'application).</summary>
        public static string GetRecentText(int maxLines = 300)
        {
            lock (RingLock)
            {
                var lines = Ring.Count <= maxLines
                    ? Ring.ToArray()
                    : Ring.Skip(Ring.Count - maxLines).ToArray();

                return string.Join(Environment.NewLine, lines);
            }
        }

        /// <summary>Vide la file vers le fichier de façon synchrone (crash, partage).</summary>
        public static void Flush()
        {
            if (_sessionFile == null) return;

            lock (FlushLock)
            {
                try
                {
                    using var stream = new FileStream(
                        _sessionFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                    using var writer = new StreamWriter(stream);

                    while (Pending.TryDequeue(out var line))
                    {
                        writer.WriteLine(line);
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"AppLog flush impossible : {ex.Message}");
                }
            }
        }

        public static void InstallCrashHandlers()
        {
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                Critical("Crash", "Exception non gérée (AppDomain)", e.ExceptionObject as Exception);
                Flush();
            };

            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                Error("Crash", "Exception de tâche non observée", e.Exception);
                e.SetObserved();
            };

#if ANDROID
            global::Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += (_, e) =>
            {
                Critical("Crash", "Exception non gérée (thread Android)", e.Exception);
                Flush();
            };
#endif
        }

        /// <summary>Contexte d'exécution : indispensable pour interpréter un rapport de bug.</summary>
        public static void LogEnvironment(string appName)
        {
            try
            {
                Info("Env", $"{appName} {AppInfo.Current.VersionString} (build {AppInfo.Current.BuildString})");
                Info("Env", $"Appareil : {DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model} / " +
                           $"{DeviceInfo.Current.Platform} {DeviceInfo.Current.VersionString}");
#if ANDROID
                string api = global::Android.OS.Build.VERSION.SdkInt.ToString();
                string release = global::Android.OS.Build.VERSION.Release ?? "?";
                string abis = string.Join(",", global::Android.OS.Build.SupportedAbis ?? []);
                Info("Env", $"Android API {api} ({release}), ABI={abis}");
#endif
                Info("Env", $"Écran : {DeviceDisplay.Current.MainDisplayInfo.Width}x" +
                           $"{DeviceDisplay.Current.MainDisplayInfo.Height} " +
                           $"densité {DeviceDisplay.Current.MainDisplayInfo.Density:0.##}");
                Info("Env", $"Runtime .NET {Environment.Version}, " +
                           $"64 bits={Environment.Is64BitProcess}, cœurs={Environment.ProcessorCount}");
            }
            catch (Exception ex)
            {
                Warn("Env", $"Contexte indisponible : {ex.Message}");
            }
        }

        private static string ResolveDirectory()
        {
#if ANDROID
            try
            {
                // /storage/emulated/0/Android/data/<app>/files/DelayCam/Logs
                // Accessible via USB/MTP ou un gestionnaire de fichiers, sans permission.
                var external = global::Android.App.Application.Context.GetExternalFilesDir(null);
                if (external != null)
                {
                    return Path.Combine(external.AbsolutePath, "DelayCam", "Logs");
                }
            }
            catch { }
#endif
            return Path.Combine(FileSystem.AppDataDirectory, "DelayCam", "Logs");
        }

        private static void DeleteOldSessions(string directory)
        {
            try
            {
                var oldFiles = new DirectoryInfo(directory)
                    .GetFiles("*.log")
                    .OrderByDescending(file => file.LastWriteTimeUtc)
                    .Skip(20);

                foreach (var file in oldFiles)
                {
                    try { file.Delete(); } catch { }
                }
            }
            catch { }
        }

        private static void AddToRing(string line)
        {
            lock (RingLock)
            {
                if (Ring.Count >= RingCapacity) Ring.Dequeue();
                Ring.Enqueue(line);
            }
        }

        private static void WriterLoop()
        {
            StreamWriter? writer = null;

            try
            {
                writer = new StreamWriter(_sessionFile!, append: true) { AutoFlush = false };

                while (_running || !Pending.IsEmpty)
                {
                    bool wrote = false;

                    while (Pending.TryDequeue(out var line))
                    {
                        writer.WriteLine(line);
                        wrote = true;
                    }

                    if (wrote) writer.Flush();

                    Thread.Sleep(200);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"AppLog writer arrêté : {ex.Message}");
            }
            finally
            {
                try
                {
                    writer?.Flush();
                    writer?.Dispose();
                }
                catch { }
            }
        }
    }
}
