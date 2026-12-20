using System.Collections.Concurrent;
using System.Diagnostics;
using Delay_Cam.Services.Logging;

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
        private const int RingCapacity = 4000;

        /// <summary>Nombre de dossiers de session conservés dans le dossier <c>Logs</c>.</summary>
        private const int KeepSessions = 15;

        /// <summary>Anciens fichiers plats (avant le découpage par domaine) conservés.</summary>
        private const int KeepLegacyFiles = 10;

        /// <summary>Motif de recherche logcat : <c>adb logcat -s DelayCam:*</c></summary>
        public const string LogcatTag = "DelayCam";

        private static readonly Stopwatch Clock = Stopwatch.StartNew();

        /// <summary>
        /// File d'écriture : chaque entrée porte son **domaine**, donc son fichier cible.
        /// <see cref="LogDomain.App"/> reçoit toutes les lignes, les autres domaines
        /// reçoivent leur sous-ensemble (cloisonnement).
        /// </summary>
        private static readonly ConcurrentQueue<(LogDomain Domain, string Line)> Pending = new();

        private static readonly Queue<string> Ring = new(RingCapacity);
        private static readonly object RingLock = new();
        private static readonly object FlushLock = new();

        /// <summary>Fichiers ouverts, par domaine (ouverts au premier usage).</summary>
        private static readonly Dictionary<LogDomain, StreamWriter> Writers = new();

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
        private static string? _sessionDirectory;
        private static string? _appFile;
        private static Thread? _writer;
        private static volatile bool _running;
        private static int _initialized;

        /// <summary>Racine des journaux (<c>…/files/DelayCam/Logs</c>).</summary>
        public static string DirectoryPath => _directory ?? "(non initialisé)";

        /// <summary>Dossier de la session courante (contient un fichier par domaine).</summary>
        public static string SessionDirectory => _sessionDirectory ?? "(non initialisé)";

        /// <summary>Chronologie complète de la session (<c>application.log</c>).</summary>
        public static string? SessionFile => _appFile;

        /// <summary>
        /// Chemin du fichier d'un domaine (ex. <c>camera.log</c>) : il n'existe qu'à partir
        /// de la première ligne écrite dans ce domaine.
        /// </summary>
        public static string GetFile(LogDomain domain) =>
            Path.Combine(_sessionDirectory ?? DirectoryPath, LogDomains.FileName(domain));

        public static void Initialize(string prefix = "delaycam")
        {
            if (Interlocked.Exchange(ref _initialized, 1) == 1) return;

            try
            {
                _directory = ResolveDirectory();
                Directory.CreateDirectory(_directory);
                DeleteOldSessions(_directory);

                _sessionDirectory = Path.Combine(_directory, $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss}");
                Directory.CreateDirectory(_sessionDirectory);

                _appFile = GetFile(LogDomain.App);

                _running = true;
                _writer = new Thread(WriterLoop)
                {
                    IsBackground = true,
                    Name = "AppLogWriter"
                };
                _writer.Start();

                Info("AppLog", $"Session de journalisation : {_sessionDirectory}");
                Info("AppLog",
                    $"Niveau minimum : {MinimumLevel} " +
                    (IsDebugEnabled
                        ? "(build Debug : traces détaillées activées)"
                        : "(build Release : seul l'utile est écrit, les traces Debug sont filtrées)"));
                Info("AppLog",
                    "Fichiers : " + string.Join(", ", new[]
                    {
                        LogDomains.FileName(LogDomain.App),
                        LogDomains.FileName(LogDomain.Camera),
                        LogDomains.FileName(LogDomain.Preview),
                        LogDomains.FileName(LogDomain.Recording),
                        LogDomains.FileName(LogDomain.Storage),
                        LogDomains.FileName(LogDomain.Ui)
                    }) + " (un fichier n'apparaît qu'à sa première ligne)");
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

        public static void Write(
            LogLevel level,
            string category,
            string message,
            Exception? exception = null,
            LogDomain? domain = null)
        {
            if (level < MinimumLevel) return;
            if (_initialized == 0) Initialize();

            // Domaine explicite (LogHub) ou déduit de la catégorie historique.
            var target = domain ?? LogDomains.FromCategory(category);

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

            // application.log reçoit TOUT (chronologie) ; le fichier du domaine reçoit
            // son sous-ensemble (cloisonnement).
            Pending.Enqueue((LogDomain.App, line));
            if (target != LogDomain.App)
            {
                Pending.Enqueue((target, line));
            }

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

        /// <summary>Vide la file vers les fichiers de façon synchrone (crash, partage).</summary>
        public static void Flush()
        {
            if (_sessionDirectory == null) return;

            lock (FlushLock)
            {
                DrainPending();
                FlushWriters();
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
                var root = new DirectoryInfo(directory);

                // Nouvelle disposition : un dossier par session (un fichier par domaine).
                foreach (var old in root.GetDirectories()
                             .OrderByDescending(dir => dir.Name)
                             .Skip(KeepSessions))
                {
                    try { old.Delete(recursive: true); } catch { }
                }

                // Ancienne disposition : un fichier plat par session.
                foreach (var file in root.GetFiles("*.log")
                             .OrderByDescending(file => file.LastWriteTimeUtc)
                             .Skip(KeepLegacyFiles))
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
            try
            {
                while (_running || !Pending.IsEmpty)
                {
                    lock (FlushLock)
                    {
                        DrainPending();
                        FlushWriters();
                    }

                    Thread.Sleep(200);
                }

                // Vidage final : plus rien ne doit rester en mémoire.
                lock (FlushLock)
                {
                    DrainPending();
                    FlushWriters();
                    CloseWriters();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"AppLog writer arrêté : {ex.Message}");
            }
        }

        /// <summary>
        /// Écrit tout ce qui est en file dans les fichiers concernés.
        /// **L'appelant doit tenir <see cref="FlushLock"/>** (le writer et Flush partagent
        /// les mêmes flux).
        /// </summary>
        private static void DrainPending()
        {
            while (Pending.TryDequeue(out var entry))
            {
                var writer = EnsureWriter(entry.Domain);
                if (writer == null) continue;

                try
                {
                    writer.WriteLine(entry.Line);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"AppLog écriture impossible ({entry.Domain}) : {ex.Message}");
                }
            }
        }

        /// <summary>Ouvre (à la demande) le fichier d'un domaine. Appelant : sous verrou.</summary>
        private static StreamWriter? EnsureWriter(LogDomain domain)
        {
            if (Writers.TryGetValue(domain, out var existing)) return existing;
            if (_sessionDirectory == null) return null;

            try
            {
                var path = Path.Combine(_sessionDirectory, LogDomains.FileName(domain));
                var writer = new StreamWriter(
                    new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                {
                    AutoFlush = false
                };

                Writers[domain] = writer;
                return writer;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"AppLog ouverture impossible ({domain}) : {ex.Message}");
                return null;
            }
        }

        /// <summary>Appelant : sous verrou.</summary>
        private static void FlushWriters()
        {
            foreach (var writer in Writers.Values)
            {
                try { writer.Flush(); } catch { }
            }
        }

        /// <summary>Appelant : sous verrou.</summary>
        private static void CloseWriters()
        {
            foreach (var writer in Writers.Values)
            {
                try
                {
                    writer.Flush();
                    writer.Dispose();
                }
                catch { }
            }

            Writers.Clear();
        }
    }
}
