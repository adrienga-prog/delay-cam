using Android.Hardware.Camera2;
using Android.Media;
using Delay_Cam.Services;
using AndroidBuild = Android.OS.Build;
using AndroidImage = Android.Media.Image;
using AndroidSurface = Android.Views.Surface;

namespace Delay_Cam.Platforms.Android.Camera
{
    /// <summary>
    /// Pipeline caméra Camera2 → ImageReader (YUV_420_888).
    ///
    /// Une frame capturée alimente deux consommateurs, sans jamais passer par le
    /// thread UI et sans conversion JPEG :
    ///  1. buffer de délai (frames 640×360 I420, poolées) lu par le rendu OpenGL ;
    ///  2. encodeur H.264 (frames 1280×720 I420 pleine résolution) si un
    ///     enregistrement est en cours.
    /// </summary>
    internal sealed class CameraEngine : Java.Lang.Object
    {
        private readonly global::Android.Content.Context _context;
        private readonly DelayFrameRing _ring;
        private readonly byte[] _previewScratch = new byte[DelayCamSettings.PreviewFrameBytes];
        private readonly byte[] _rowScratch = new byte[8192];

        private global::Android.OS.HandlerThread? _cameraThread;
        private global::Android.OS.Handler? _cameraHandler;
        private CameraManager? _cameraManager;
        private CameraDevice? _device;
        private CameraCaptureSession? _session;
        private ImageReader? _imageReader;
        private AndroidSurface? _surface;
        private volatile VideoEncoder? _encoder;
        private volatile bool _running;
        private volatile bool _stopping;
        private int _requestedFps = 30;
        private long _delayNs = 5 * 1_000_000_000L;
        private long _lastStoredNs;
        private bool _previewStarted;
        private long _framesReceived;
        private long _lastRateCheckNs;
        private int _copyFailureLogs;
        private (int Lower, int Upper)? _aeFpsRange;
        private System.Threading.Timer? _heartbeatTimer;
        private CameraCharacteristics? _characteristics;
        private volatile bool _shouldBeRunning;
        private long _startedAtNs;
        private long _lastFrameAtNs;
        private int _reopenAttempts;
        private volatile bool _reopenScheduled;
        private volatile bool _appInBackground;

        public CameraEngine(global::Android.Content.Context context)
        {
            _context = context;
            _ring = new DelayFrameRing(DelayCamSettings.RingCapacity, DelayCamSettings.PreviewFrameBytes);
            Stats = new PipelineStats(DelayCamSettings.RingCapacity);
        }

        /// <summary>Compteurs partagés avec le rendu OpenGL (heartbeat de diagnostic).</summary>
        public PipelineStats Stats { get; }

        public event EventHandler<string>? StatusChanged;
        public event EventHandler? PreviewReady;

        public DelayFrameRing Ring => _ring;

        public int SensorOrientation { get; private set; } = 90;

        public bool IsFrontFacing { get; private set; } = true;

        /// <summary>Cadence de capture réellement demandée (bornée à ce qu'une session normale accepte).</summary>
        public int CaptureFps => _requestedFps;

        public long DelayNs => Interlocked.Read(ref _delayNs);

        public bool IsRunning => _running;

        public bool IsRecording => _encoder?.IsRunning == true;

        public void SetDelaySeconds(double seconds)
        {
            long ns = (long)(Math.Clamp(seconds, 0d, 120d) * 1_000_000_000d);
            Interlocked.Exchange(ref _delayNs, ns);
        }

        public void SetCaptureFps(int fps)
        {
            // Une session Camera2 « normale » n'accepte pas 120/240 fps : la capture
            // haut débit exige une ConstrainedHighSpeedCaptureSession (non gérée ici).
            // On borne donc la demande, et l'éventuel ralenti dépend du rapport
            // capture/lecture à l'encodage.
            _requestedFps = Math.Clamp(fps, 15, 60);

            if (_requestedFps != fps)
            {
                Raise($"Capture limitée à {_requestedFps} fps par la session caméra");
            }

            if (_running && _session != null && _device != null && _surface != null)
            {
                StartRepeating();
            }
        }

        private void Raise(string message) => StatusChanged?.Invoke(this, message);

        /// <summary>Permet aux composants (rendu GL) de remonter une erreur dans l'UI et le journal.</summary>
        public void ReportStatus(string message)
        {
            AppLog.Warn("Camera", message);
            Raise(message);
        }

        public void Start()
        {
            _shouldBeRunning = true;
            AppLog.Info("Camera", "Start() demandé (l'aperçu devra rester actif, y compris après une mise en arrière-plan)");
            StartCore();
        }

        /// <summary>
        /// Android révoque l'accès à la caméra d'une application en arrière-plan :
        /// on libère explicitement le matériel, et on le rouvrira au retour.
        /// </summary>
        public void SuspendForBackground()
        {
            _appInBackground = true;

            if (!_shouldBeRunning)
            {
                AppLog.Debug("Lifecycle", "Mise en arrière-plan : aucune caméra à libérer");
                return;
            }

            AppLog.Info("Lifecycle", "Mise en arrière-plan : libération de la caméra (rouverte au retour)");
            StopCore("mise en arrière-plan");
        }

        /// <summary>Retour au premier plan : rouvre la caméra si l'aperçu était demandé.</summary>
        public void ResumeFromBackground()
        {
            _appInBackground = false;

            if (!_shouldBeRunning)
            {
                AppLog.Debug("Lifecycle", "Retour au premier plan : aperçu non demandé");
                return;
            }

            if (_running)
            {
                AppLog.Info("Lifecycle", "Retour au premier plan : la caméra tourne déjà");
                return;
            }

            AppLog.Info("Lifecycle", "Retour au premier plan : réouverture de la caméra");
            _reopenAttempts = 0;
            StartCore();
        }

        private void StartCore()
        {
            if (_running) return;

            try
            {
                _cameraThread = new global::Android.OS.HandlerThread("DelayCamCapture");
                _cameraThread.Start();
                _cameraHandler = new global::Android.OS.Handler(_cameraThread.Looper!);

                _cameraManager = _context.GetSystemService(global::Android.Content.Context.CameraService) as CameraManager;
                if (_cameraManager == null)
                {
                    Raise("Service caméra indisponible");
                    StopCore("service caméra indisponible");
                    return;
                }

                if (!SelectCamera(out var cameraId, out _))
                {
                    StopCore("aucune caméra utilisable");
                    return;
                }

                if (_characteristics != null)
                {
                    LogCapabilities(_characteristics);
                    ResolveFpsRange(_characteristics);
                }

                _imageReader = ImageReader.NewInstance(
                    DelayCamSettings.CaptureWidth,
                    DelayCamSettings.CaptureHeight,
                    global::Android.Graphics.ImageFormatType.Yuv420888,
                    4);
                _imageReader.SetOnImageAvailableListener(new FrameListener(this), _cameraHandler);
                _surface = _imageReader.Surface;

                AppLog.Info("Camera",
                    $"ImageReader {DelayCamSettings.CaptureWidth}x{DelayCamSettings.CaptureHeight} YUV_420_888 " +
                    $"(maxImages=4), surface={(_surface != null ? "OK" : "NULL")}");

                _lastStoredNs = 0;
                _previewStarted = false;
                _copyFailureLogs = 0;
                _ring.Clear();
                Stats.SetRingCount(0);

                StartHeartbeat();

                _running = true;
                _startedAtNs = global::Android.OS.SystemClock.ElapsedRealtimeNanos();
                Interlocked.Exchange(ref _lastFrameAtNs, 0);
                _cameraManager.OpenCamera(cameraId, new DeviceCallback(this), _cameraHandler);

                Raise($"Caméra {(IsFrontFacing ? "frontale" : "arrière")} en cours d'ouverture ({_requestedFps} fps)");
            }
            catch (Exception ex)
            {
                AppLog.Error("Camera", "Exception au démarrage de la caméra", ex);
                Raise($"Erreur démarrage caméra : {ex.Message}");

                // Ne pas perdre l'intention de l'utilisateur : on retentera.
                StopCore("exception au démarrage");
                RecoverFromLoss("exception au démarrage");
            }
        }

        private void StartHeartbeat()
        {
            _heartbeatTimer?.Dispose();
            _heartbeatTimer = new System.Threading.Timer(
                _ => HeartbeatTick(),
                null,
                dueTime: 3000,
                period: 2000);
        }

        /// <summary>Battement de diagnostic + chien de garde anti-flux muet.</summary>
        private void HeartbeatTick()
        {
            AppLog.Debug("Heartbeat", Stats.SnapshotAndDescribe());

            if (!_running || !_shouldBeRunning || _stopping) return;

            long last = Interlocked.Read(ref _lastFrameAtNs);
            long reference = last != 0 ? last : _startedAtNs;
            if (reference == 0) return;

            long silentMs = (global::Android.OS.SystemClock.ElapsedRealtimeNanos() - reference) / 1_000_000;
            if (silentMs < 3000) return;

            AppLog.Error("Camera",
                $"Aucune frame depuis {silentMs} ms alors que la caméra est censée tourner → récupération");
            RecoverFromLoss($"flux muet ({silentMs} ms)");
        }

        /// <summary>
        /// Perte inattendue du matériel (déconnexion système, flux muet, erreur) :
        /// on arrête proprement puis on retente l'ouverture, sans perdre l'intention
        /// de l'utilisateur (contrairement à Stop()).
        /// </summary>
        private void RecoverFromLoss(string reason)
        {
            if (!_shouldBeRunning)
            {
                AppLog.Info("Camera", $"Perte caméra ({reason}) : pas de réouverture (aperçu non demandé)");
                return;
            }

            if (_appInBackground)
            {
                AppLog.Info("Camera",
                    $"Perte caméra ({reason}) pendant que l'application est en arrière-plan : " +
                    "réouverture différée au retour au premier plan");
                return;
            }

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!_shouldBeRunning || _appInBackground) return;

                StopCore(reason);
                ScheduleReopen(reason);
            });
        }

        private void ScheduleReopen(string reason)
        {
            if (!_shouldBeRunning || _reopenScheduled) return;

            if (_appInBackground)
            {
                AppLog.Info("Camera", $"Réouverture différée : application en arrière-plan ({reason})");
                return;
            }

            int attempt = ++_reopenAttempts;
            if (attempt > 5)
            {
                AppLog.Error("Camera", $"Réouverture abandonnée après {attempt - 1} tentatives ({reason})");
                Raise("Caméra indisponible — relancez l'application");
                return;
            }

            int delayMs = attempt switch
            {
                1 => 400,
                2 => 1200,
                3 => 2500,
                _ => 4000
            };

            _reopenScheduled = true;
            AppLog.Info("Camera",
                $"Réouverture dans {delayMs} ms (tentative {attempt}/5, cause : {reason})");

            _ = Task.Delay(delayMs).ContinueWith(_ => MainThread.BeginInvokeOnMainThread(() =>
            {
                _reopenScheduled = false;

                if (!_shouldBeRunning || _running) return;

                AppLog.Info("Camera", $"Tentative de réouverture {attempt}/5");
                StartCore();
            }));
        }

        private void StopHeartbeat()
        {
            _heartbeatTimer?.Dispose();
            _heartbeatTimer = null;
        }

        /// <summary>
        /// Journalise ce que le matériel accepte réellement : sans ces informations,
        /// un écran noir est indiagnosticable (taille d'image, plage de FPS, orientation).
        /// </summary>
        private void LogCapabilities(CameraCharacteristics characteristics)
        {
            try
            {
                AppLog.Info("Camera",
                    $"Matériel : {AndroidBuild.Manufacturer} {AndroidBuild.Model}, " +
                    $"Android API {AndroidBuild.VERSION.SdkInt}");

                var map = characteristics.Get(CameraCharacteristics.ScalerStreamConfigurationMap)
                    as global::Android.Hardware.Camera2.Params.StreamConfigurationMap;

                var yuvSizes = map?.GetOutputSizes((int)global::Android.Graphics.ImageFormatType.Yuv420888);
                if (yuvSizes == null)
                {
                    AppLog.Warn("Camera", "Tailles de sortie YUV indisponibles");
                    return;
                }

                string list = string.Join(", ", yuvSizes.Take(12).Select(size => $"{size.Width}x{size.Height}"));
                bool supported = yuvSizes.Any(size =>
                    size.Width == DelayCamSettings.CaptureWidth &&
                    size.Height == DelayCamSettings.CaptureHeight);

                AppLog.Info("Camera", $"Tailles YUV_420_888 : {list}{(yuvSizes.Length > 12 ? " …" : string.Empty)}");
                AppLog.Write(
                    supported ? LogLevel.Info : LogLevel.Error,
                    "Camera",
                    supported
                        ? $"{DelayCamSettings.CaptureWidth}x{DelayCamSettings.CaptureHeight} supporté pour YUV_420_888"
                        : $"{DelayCamSettings.CaptureWidth}x{DelayCamSettings.CaptureHeight} NON supporté : " +
                          "la session risque d'échouer (écran noir)");
            }
            catch (Exception ex)
            {
                AppLog.Warn("Camera", $"Lecture des capacités impossible : {ex.Message}");
            }
        }

        /// <summary>
        /// Choisit une plage AE réellement supportée. Forcer une plage absente
        /// (ex. [30,30] ou [240,240]) peut faire échouer la session ou figer le flux.
        /// </summary>
        private void ResolveFpsRange(CameraCharacteristics characteristics)
        {
            _aeFpsRange = null;

            try
            {
                var raw = characteristics.Get(CameraCharacteristics.ControlAeAvailableTargetFpsRanges);
                if (raw == null || raw.Handle == IntPtr.Zero)
                {
                    AppLog.Warn("Camera", "Plages AE non exposées : réglage FPS ignoré (cadence matérielle par défaut)");
                    return;
                }

                var items = global::Android.Runtime.JNIEnv.GetArray<global::Android.Util.Range>(raw.Handle);
                if (items == null || items.Length == 0)
                {
                    AppLog.Warn("Camera", "Plages AE illisibles : réglage FPS ignoré");
                    return;
                }

                var ranges = new List<(int Lower, int Upper)>();
                foreach (var item in items)
                {
                    if (item is not global::Android.Util.Range range) continue;

                    int lower = (range.Lower as Java.Lang.Integer)?.IntValue() ?? 0;
                    int upper = (range.Upper as Java.Lang.Integer)?.IntValue() ?? 0;
                    if (upper > 0)
                    {
                        ranges.Add((lower, upper));
                    }
                }

                AppLog.Info("Camera",
                    "Plages AE disponibles : " +
                    string.Join(", ", ranges.Select(range => $"[{range.Lower}-{range.Upper}]")));

                var match = ranges
                    .Where(range => range.Lower <= _requestedFps && range.Upper >= _requestedFps)
                    .OrderBy(range => range.Upper - range.Lower)
                    .FirstOrDefault();

                if (match.Upper > 0)
                {
                    _aeFpsRange = match;
                    AppLog.Info("Camera",
                        $"Plage AE retenue : [{match.Lower}-{match.Upper}] (demande {_requestedFps} fps)");
                }
                else
                {
                    AppLog.Warn("Camera",
                        $"Aucune plage AE ne contient {_requestedFps} fps : réglage ignoré " +
                        "(le flux utilisera la cadence par défaut du matériel)");
                }
            }
            catch (Exception ex)
            {
                _aeFpsRange = null;
                AppLog.Warn("Camera", $"Analyse des plages AE impossible : {ex.Message}");
            }
        }

        public void Stop()
        {
            _shouldBeRunning = false;
            AppLog.Info("Camera", "Stop() demandé (l'aperçu ne doit plus être actif)");
            StopCore("arrêt demandé");
        }

        /// <summary>Fermeture effective du matériel, sans changer l'intention.</summary>
        private void StopCore(string reason)
        {
            if (_stopping)
            {
                AppLog.Debug("Camera", $"StopCore ignoré (arrêt déjà en cours), raison : {reason}");
                return;
            }

            AppLog.Info("Camera", $"Fermeture de la caméra ({reason})");
            _running = false;
            _stopping = true;

            StopHeartbeat();

            try { _session?.StopRepeating(); } catch { }
            try { _session?.Close(); } catch { }
            _session = null;

            try { _device?.Close(); } catch { }
            _device = null;

            try { _imageReader?.Close(); } catch { }
            _imageReader = null;

            try { _surface?.Release(); } catch { }
            _surface = null;

            var thread = _cameraThread;
            _cameraThread = null;
            _cameraHandler = null;

            if (thread != null)
            {
                try
                {
                    thread.QuitSafely();
                    thread.Join(500);
                }
                catch { }
            }

            _ring.Clear();
            _stopping = false;
            _startedAtNs = 0;
            Interlocked.Exchange(ref _lastFrameAtNs, 0);
            _previewStarted = false;

            Stats.SetRingCount(0);
            AppLog.Info("Camera", $"Caméra libérée ({reason}) — intention de démarrage conservée : {_shouldBeRunning}");
        }

        private bool SelectCamera(out string cameraId, out CameraCharacteristics characteristics)
        {
            cameraId = string.Empty;
            characteristics = null!;

            var manager = _cameraManager;
            if (manager == null) return false;

            var ids = manager.GetCameraIdList();
            if (ids == null || ids.Length == 0)
            {
                Raise("Aucune caméra détectée");
                return false;
            }

            // Priorité à la caméra frontale (usage « selfie / face caméra »), repli arrière.
            foreach (var id in ids)
            {
                var candidate = manager.GetCameraCharacteristics(id);
                var facing = (candidate?.Get(CameraCharacteristics.LensFacing) as Java.Lang.Integer)?.IntValue();
                if (facing == (int)LensFacing.Front)
                {
                    cameraId = id;
                    characteristics = candidate!;
                    IsFrontFacing = true;
                    break;
                }
            }

            if (string.IsNullOrEmpty(cameraId))
            {
                cameraId = ids[0];
                characteristics = manager.GetCameraCharacteristics(cameraId)!;
                IsFrontFacing = false;
            }

            var orientation = characteristics.Get(CameraCharacteristics.SensorOrientation) as Java.Lang.Integer;
            SensorOrientation = orientation?.IntValue() ?? 90;
            _characteristics = characteristics;

            AppLog.Info("Camera",
                $"Caméra retenue : id={cameraId}, " +
                $"face={(IsFrontFacing ? "frontale" : "arrière")}, " +
                $"orientation capteur={SensorOrientation}°");

            return true;
        }

        private void OnCameraOpened(CameraDevice device)
        {
            if (!_running || _stopping)
            {
                AppLog.Warn("Camera", "Caméra ouverte alors qu'elle n'est plus attendue : fermeture");
                try { device.Close(); } catch { }
                return;
            }

            AppLog.Info("Camera", "Caméra ouverte → création de la session de capture");
            _device = device;
            CreateSession();
        }

        private void OnCameraDisconnected()
        {
            AppLog.Warn("Camera",
                "Caméra déconnectée par le système (arrière-plan, autre application, verrouillage…)");
            _running = false;
            _session = null;
            _device = null;
            RecoverFromLoss("déconnexion système");
        }

        private void OnCameraClosed()
        {
            AppLog.Debug("Camera", "Callback OnClosed — matériel libéré");
            _device = null;
            _session = null;
        }

        private void OnCameraError(CameraError error)
        {
            string message = error switch
            {
                CameraError.CameraInUse => "Caméra déjà utilisée par une autre application",
                CameraError.MaxCamerasInUse => "Trop de caméras ouvertes",
                CameraError.CameraDisabled => "Caméra désactivée par le système",
                CameraError.CameraDevice => "Erreur matérielle caméra",
                CameraError.CameraService => "Service caméra en échec",
                _ => $"Erreur caméra : {error}"
            };

            AppLog.Error("Camera", $"{message} (code {error})");
            Raise(message);

            _running = false;
            _session = null;
            _device = null;
            RecoverFromLoss($"erreur caméra {error}");
        }

        private void CreateSession()
        {
            var device = _device;
            var surface = _surface;
            if (device == null || surface == null) return;

            try
            {
                var callback = new SessionCallback(this);

                if (global::Android.OS.Build.VERSION.SdkInt >= global::Android.OS.BuildVersionCodes.R)
                {
#pragma warning disable CA1416
                    var outputConfig = new global::Android.Hardware.Camera2.Params.OutputConfiguration(surface);
                    var sessionConfig = new global::Android.Hardware.Camera2.Params.SessionConfiguration(
                        (int)global::Android.Hardware.Camera2.Params.SessionType.Regular,
                        [outputConfig],
                        new HandlerExecutor(_cameraHandler!),
                        callback);

                    device.CreateCaptureSession(sessionConfig);
#pragma warning restore CA1416
                }
                else
                {
#pragma warning disable CA1422
                    device.CreateCaptureSession([surface], callback, _cameraHandler);
#pragma warning restore CA1422
                }
            }
            catch (Exception ex)
            {
                Raise($"Erreur création session : {ex.Message}");
            }
        }

        private void OnSessionConfigured(CameraCaptureSession session)
        {
            if (!_running || _stopping)
            {
                AppLog.Warn("Camera", "Session configurée alors que la caméra est arrêtée : fermeture");
                try { session.Close(); } catch { }
                return;
            }

            AppLog.Info("Camera", "Session de capture configurée");
            _session = session;
            StartRepeating();
        }

        private void OnSessionConfigureFailed()
        {
            AppLog.Error("Camera",
                "Configuration de la session refusée (combinaison de sorties non supportée ?) " +
                "→ aucun flux ne sera délivré (écran noir)");
            Raise("Configuration session caméra refusée");
            _running = false;
        }

        private void StartRepeating()
        {
            var device = _device;
            var session = _session;
            var surface = _surface;
            if (device == null || session == null || surface == null) return;

            try
            {
                var request = device.CreateCaptureRequest(CameraTemplate.Preview);
                if (request == null)
                {
                    AppLog.Error("Camera", "CreateCaptureRequest(PREVIEW) a renvoyé null");
                    return;
                }

                request.AddTarget(surface);

                if (_aeFpsRange is { } range)
                {
                    request.Set(
                        CaptureRequest.ControlAeTargetFpsRange!,
                        new global::Android.Util.Range(
                            Java.Lang.Integer.ValueOf(range.Lower),
                            Java.Lang.Integer.ValueOf(range.Upper)));
                }

                session.SetRepeatingRequest(request.Build()!, null, _cameraHandler);

                AppLog.Info("Camera",
                    "Capture continue démarrée" +
                    (_aeFpsRange is { } applied ? $" (AE [{applied.Lower}-{applied.Upper}])" : " (AE par défaut)"));
            }
            catch (Exception ex)
            {
                AppLog.Error("Camera", "Échec de la capture continue", ex);
                Raise($"Erreur capture continue : {ex.Message}");
            }
        }

        private void TrackCaptureRate(long timestampNs)
        {
            if (_lastRateCheckNs == 0)
            {
                _lastRateCheckNs = timestampNs;
                _framesReceived = 0;
                return;
            }

            long elapsed = timestampNs - _lastRateCheckNs;
            if (elapsed < 2_000_000_000L) return;

            double fps = _framesReceived * 1_000_000_000d / elapsed;
            _lastRateCheckNs = timestampNs;
            _framesReceived = 0;

            // Journalisé uniquement : le heartbeat porte déjà les compteurs détaillés,
            // et la ligne de statut de l'UI ne doit pas clignoter toutes les 2 s.
            AppLog.Debug("Camera", $"capture réelle={fps:F1} fps, buffer={_ring.Count} frames");
        }

        /// <summary>Appelé sur le thread caméra pour chaque frame disponible.</summary>
        private void OnImageAvailable(ImageReader reader)
        {
            if (_stopping) return;

            AndroidImage? image;
            try
            {
                image = reader.AcquireNextImage();
            }
            catch
            {
                return;
            }

            if (image == null) return;

            try
            {
                // Timestamp capteur : nanosecondes monotones (SENSOR_TIMESTAMP).
                long timestampNs = image.Timestamp;
                if (timestampNs <= 0)
                {
                    timestampNs = global::Android.OS.SystemClock.ElapsedRealtimeNanos();
                }

                _framesReceived++;
                Stats.Captured();
                Interlocked.Exchange(
                    ref _lastFrameAtNs,
                    global::Android.OS.SystemClock.ElapsedRealtimeNanos());
                TrackCaptureRate(timestampNs);

                // 1) Buffer de délai (aperçu 640×360, cadencé à PreviewStoreFps)
                long storeIntervalNs = 1_000_000_000L / DelayCamSettings.PreviewStoreFps;
                if (_lastStoredNs == 0 || timestampNs - _lastStoredNs >= storeIntervalNs)
                {
                    // Instantané AVANT toute lecture des plans (sinon `remaining` reflète
                    // la position laissée par la copie précédente).
                    string? frameInfo = _previewStarted ? null : YuvFrameCopy.Describe(image);

                    if (YuvFrameCopy.DownscaleToI420(
                            image,
                            DelayCamSettings.PreviewWidth,
                            DelayCamSettings.PreviewHeight,
                            _previewScratch,
                            _rowScratch))
                    {
                        _ring.Publish(_previewScratch, timestampNs);
                        _lastStoredNs = timestampNs;
                        Stats.Stored();
                        Stats.SetRingCount(_ring.Count);

                        if (!_previewStarted)
                        {
                            _previewStarted = true;
                            _reopenAttempts = 0;
                            AppLog.Info("Camera",
                                $"Première frame exploitable : {frameInfo} " +
                                $"→ buffer {DelayCamSettings.PreviewWidth}x{DelayCamSettings.PreviewHeight}");
                            PreviewReady?.Invoke(this, EventArgs.Empty);
                        }
                    }
                    else
                    {
                        Stats.CopyFailed();
                        if (_copyFailureLogs++ < 5)
                        {
                            AppLog.Error("Capture",
                                "Réduction YUV impossible (aucune frame dans le buffer → écran noir). Détail : " +
                                YuvFrameCopy.Describe(image));
                        }
                    }
                }

                // 2) Enregistrement : frame pleine résolution, uniquement si un buffer est libre.
                var encoder = _encoder;
                if (encoder != null && encoder.IsRunning)
                {
                    if (encoder.TryRentBuffer(out var buffer) && buffer != null)
                    {
                        if (YuvFrameCopy.CopyToI420(image, buffer, _rowScratch))
                        {
                            encoder.Submit(buffer, timestampNs);
                            Stats.Encoded();
                        }
                        else
                        {
                            encoder.ReturnBuffer(buffer);
                            Stats.EncodeDropped();
                        }
                    }
                    else
                    {
                        encoder.ReportDrop();
                        Stats.EncodeDropped();
                    }
                }
            }
            catch (Exception ex)
            {
                Raise($"Erreur capture : {ex.Message}");
            }
            finally
            {
                try { image.Close(); } catch { }
            }
        }

        public bool StartRecording()
        {
            if (_encoder?.IsRunning == true) return true;

            if (_device == null)
            {
                Raise("Caméra non démarrée");
                return false;
            }

            StopRecordingInternal();

            // Cadence de lecture du fichier : 30 fps max → ralenti si la capture est plus rapide.
            int playbackFps = Math.Min(30, _requestedFps);

            var encoder = new VideoEncoder(
                _context,
                DelayCamSettings.CaptureWidth,
                DelayCamSettings.CaptureHeight,
                _requestedFps,
                playbackFps,
                SensorOrientation);

            encoder.StatusChanged += (_, message) => Raise(message);

            if (!encoder.Start())
            {
                encoder.Dispose();
                return false;
            }

            _encoder = encoder;
            return true;
        }

        public async Task<string?> StopRecordingAsync()
        {
            var encoder = _encoder;
            if (encoder == null) return null;

            string? path = await encoder.StopAsync();
            encoder.Dispose();
            _encoder = null;
            return path;
        }

        private void StopRecordingInternal()
        {
            var encoder = _encoder;
            if (encoder == null) return;

            _encoder = null;
            try
            {
                encoder.Dispose();
            }
            catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { Stop(); } catch { }
                StopRecordingInternal();
            }

            base.Dispose(disposing);
        }

        private sealed class FrameListener(CameraEngine engine)
            : Java.Lang.Object, ImageReader.IOnImageAvailableListener
        {
            public void OnImageAvailable(ImageReader? reader)
            {
                if (reader != null) engine.OnImageAvailable(reader);
            }
        }

        private sealed class DeviceCallback(CameraEngine engine) : CameraDevice.StateCallback
        {
            public override void OnOpened(CameraDevice camera) => engine.OnCameraOpened(camera);

            public override void OnDisconnected(CameraDevice camera)
            {
                try { camera.Close(); } catch { }
                engine.OnCameraDisconnected();
            }

            public override void OnError(
                CameraDevice camera,
                [global::Android.Runtime.GeneratedEnum] CameraError error)
            {
                try { camera.Close(); } catch { }
                engine.OnCameraError(error);
            }

            public override void OnClosed(CameraDevice camera) => engine.OnCameraClosed();
        }

        private sealed class SessionCallback(CameraEngine engine) : CameraCaptureSession.StateCallback
        {
            public override void OnConfigured(CameraCaptureSession session) => engine.OnSessionConfigured(session);

            public override void OnConfigureFailed(CameraCaptureSession session) => engine.OnSessionConfigureFailed();
        }

        private sealed class HandlerExecutor(global::Android.OS.Handler handler)
            : Java.Lang.Object, Java.Util.Concurrent.IExecutor
        {
            public void Execute(Java.Lang.IRunnable? command)
            {
                if (command != null) handler.Post(command);
            }
        }
    }
}
