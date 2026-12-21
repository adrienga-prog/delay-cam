using Android.Hardware.Camera2;
using Android.Media;
using Delay_Cam.Services;
using Delay_Cam.Services.Logging;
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
    ///  1. buffer de dé
    /// lai (frames 640×360 I420, poolées) lu par le rendu OpenGL ;
    ///  2. encodeur H.264 (frames 1280×720 I420 pleine résolution) si un
    ///     enregistrement est en cours.
    /// </summary>
    internal sealed class CameraEngine : Java.Lang.Object
    {
        /// <summary>
        /// Capture haute cadence (sessions contraintes) : désactivée.
        ///
        /// Le HAL de l'appareil de test refuse la rafale
        /// (« supportBatchmodeScene is invalid » → liste de requêtes vide), ce qui
        /// provoquait des redémarrages en boucle : aperçu sacadé à 120/240, aucune
        /// image à 60, et enregistrements démarrés pendant un redémarrage (fichiers
        /// illisibles). Le capteur n'expose d'ailleurs que 30 fps en session normale.
        ///
        /// Le ralenti est donc obtenu **côté fichier** : capture 30 fps, timestamps
        /// espacés selon le facteur demandé (240 → ×8).
        /// </summary>
        private static readonly bool EnableHighSpeedCapture = true;

        /// <summary>
        /// Cadences proposées par le sélecteur. La détection « vérifiée » ne raisonne que
        /// sur ces valeurs : 30 fps est toujours servi par la session normale.
        /// </summary>
        private static readonly int[] HighSpeedCandidateFps = [60, 120, 240];

        /// <summary>
        /// Préfixe des verdicts mémorisés par couple (caméra, cadence).
        ///
        /// Certains HAL (la frontale du Pura, par exemple) **annoncent** 240 fps dans
        /// `getHighSpeedVideoFpsRanges` alors que la session contrainte ne produit qu'un
        /// aperçu noir ou aucune image. Les capacités sont donc **vérifiées à l'exécution**
        /// puis mémorisées : une cadence qui casse l'image n'est plus proposée.
        /// </summary>
        private const string HighSpeedPreferencePrefix = "delaycam.highspeed";

        private readonly global::Android.Content.Context _context;
        private readonly DelayFrameRing _ring;
        private readonly byte[] _previewScratch = new byte[DelayCamSettings.PreviewFrameBytes];
        private readonly byte[] _rowScratch = new byte[8192];

        private global::Android.OS.HandlerThread? _cameraThread;
        private global::Android.OS.Handler? _cameraHandler;
        private CameraManager? _cameraManager;
        private CameraDevice? _device;
        private CameraCaptureSession? _session;
        private CaptureRequest.Builder? _previewRequestBuilder;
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
        private int _encodeCopyLogs;
        private (int Lower, int Upper)? _aeFpsRange;
        private System.Threading.Timer? _heartbeatTimer;
        private CameraCharacteristics? _characteristics;
        private volatile bool _shouldBeRunning;
        private long _startedAtNs;
        private long _lastFrameAtNs;
        private int _reopenAttempts;
        private volatile bool _reopenScheduled;
        private volatile bool _appInBackground;

        /// <summary>
        /// Horodatage de la dernière frame **réellement affichée** (thread OpenGL).
        ///
        /// Distingue deux pannes que l'utilisateur décrit de la même façon (« la caméra
        /// se fige ») : un flux muet (aucune frame n'arrive, déjà couvert par
        /// <see cref="_lastFrameAtNs"/>) et un **gel du rendu** (les frames arrivent mais
        /// l'image affichée ne change plus : thread GL bloqué, surface perdue).
        /// </summary>
        private long _lastDrawAtNs;

        /// <summary>Une réinitialisation du rendu a déjà été tentée pour le gel en cours.</summary>
        private bool _renderFreezeRecoveryDone;

        /// <summary>Dernier état système journalisé (veille, verrouillage, thermique).</summary>
        private CameraSystemState.Snapshot? _lastSystemState;

        /// <summary>Un repli hors haute cadence pour cause thermique est déjà programmé.</summary>
        private volatile bool _thermalFallbackScheduled;

        /// <summary>
        /// Caméra suspendue parce que l'écran est **verrouillé** (et non par le cycle de vie) :
        /// Android interdit l'accès caméra derrière le verrouillage. Il faut alors rouvrir
        /// explicitement au déverrouillage, car aucun `OnResume` n'est émis à ce moment-là.
        /// </summary>
        private bool _suspendedForKeyguard;

        // --- Mode de capture (normal ou haute cadence) ---
        private bool _highSpeed;
        private bool _highSpeedUnsupported;
        private (int Lower, int Upper)? _highSpeedFpsRange;

        /// <summary>
        /// Requête de la session contrainte, conservée pour pouvoir **changer le zoom**
        /// (une session haute cadence exige une rafale reconstruite à chaque modification).
        /// </summary>
        private CaptureRequest.Builder? _highSpeedRequestBuilder;
        private int _captureWidth = DelayCamSettings.CaptureWidth;
        private int _captureHeight = DelayCamSettings.CaptureHeight;

        /// <summary>
        /// Cadence maximale que la **taille de capture retenue** sait tenir en session
        /// normale (`getOutputMinFrameDuration`), 0 si inconnue.
        ///
        /// C'est le garde-fou contre les HAL constructeur qui annoncent 60/120 fps dans les
        /// plages AE alors que la taille choisie ne les tient pas : le couple
        /// (taille, plage AE) est accepté à la configuration puis ne livre **aucune
        /// image** (aperçu violet + « Aucune image reçue de la caméra »).
        /// </summary>
        private int _maxNormalFps;

        /// <summary>Ne plus imposer de plage AE : le HAL choisit (après un échec de flux).</summary>
        private bool _aeRangeSuppressed;

        /// <summary>Le repli « sans plage AE » a déjà été tenté pour ce pipeline.</summary>
        private bool _aeRangeRetryDone;
        private int _encodeWidth = DelayCamSettings.CaptureWidth;
        private int _encodeHeight = DelayCamSettings.CaptureHeight;
        private const string FrontRotationKey = "delaycam.rotation.front";
        private const string RearRotationKey = "delaycam.rotation.rear";

        // Corrections d'orientation persistées (le montage du capteur varie d'un
        // modèle à l'autre, et l'utilisateur peut l'ajuster via le menu Diagnostic).
        private int _frontRotationOffset = global::Microsoft.Maui.Storage.Preferences.Get(FrontRotationKey, 0);
        private int _rearRotationOffset = global::Microsoft.Maui.Storage.Preferences.Get(RearRotationKey, 0);
        private global::Android.Graphics.SurfaceTexture? _probeTexture;
        private HighSpeedSurfaceEncoder? _probeEncoder;
        private AndroidSurface? _previewSurface;

        /// <summary>
        /// Surface d'aperçu fournie par le rendu OpenGL (SurfaceTexture consommée en
        /// texture externe). Utilisée comme cible de session en haute cadence : le HAL
        /// refuse toutes les autres combinaisons.
        /// </summary>
        private AndroidSurface? _hsPreviewSurface;

        /// <summary>
        /// Fournisseur de la SurfaceTexture d'aperçu (posé par le handler MAUI). Reçoit la
        /// taille retenue pour la haute cadence : la SurfaceTexture DOIT être configurée à
        /// cette taille, sinon la session contrainte est refusée.
        /// </summary>
        public Func<int, int, AndroidSurface?>? HighSpeedSurfaceProvider { get; set; }

        private long _probeFrames;
        private long _probeReported;
        private bool _isHighSpeedRecording;
        private double _measuredFps;
        private int _recordCopyLogs;

        // --- Journal caméra : suivi du capteur, sans allocation par frame ---
        private readonly CameraDiagnostics.SensorSnapshot _probe = new();
        private readonly CameraCaptureSession.CaptureCallback _captureCallback;
        private string? _activePhysicalId;
        private int _pulseTicks;
        private int _probeTicks;
        private int _bufferLostCount;
        private int _captureFailedCount;
        private static bool _inventoryLogged;

        /// <summary>
        /// Tampon de lecture d'un plan entier de l'image caméra (un seul accès JNI par
        /// plan au lieu d'un par ligne, qui coûtait ~700 ms par frame 720p).
        /// </summary>
        private byte[] _planeScratch = [];
        private string? _cameraId;
        private string? _preferredCameraId;
        private float _zoomRatio = 1f;
        private float _minZoom = 1f;
        private float _maxZoom = 1f;
        private bool _useZoomRatio;
        private global::Android.Util.Size? _activeArraySize;
        private readonly List<(int Width, int Height, int FpsMin, int FpsMax)> _highSpeedConfigs = new();

        /// <summary>Plages AE (cadence « normale ») exposées par la caméra active.</summary>
        private readonly List<(int Lower, int Upper)> _aeFpsRanges = new();

        public CameraEngine(global::Android.Content.Context context)
        {
            _context = context;
            _ring = new DelayFrameRing(DelayCamSettings.RingCapacity, DelayCamSettings.PreviewFrameBytes);
            Stats = new PipelineStats(DelayCamSettings.RingCapacity);
            _captureCallback = new CaptureProbeCallback(this);
        }

        /// <summary>Compteurs partagés avec le rendu OpenGL (heartbeat de diagnostic).</summary>
        public PipelineStats Stats { get; }

        public event EventHandler<string>? StatusChanged;
        public event EventHandler? PreviewReady;

        /// <summary>Émis quand la caméra active change (bascule) : le rendu doit se réorienter.</summary>
        public event EventHandler? CameraChanged;

        public DelayFrameRing Ring => _ring;

        public int SensorOrientation { get; private set; } = 90;

        public bool IsFrontFacing { get; private set; } = true;

        /// <summary>
        /// Correction d'orientation de l'aperçu, en degrés.
        ///
        /// Valeur de départ : 0° pour les deux caméras — la formule Camera2 de
        /// <c>GlDelayPreviewView</c> (orientation capteur ± rotation écran) donne déjà
        /// l'image à l'endroit sur la plupart des appareils. Une correction de 180° y
        /// avait été ajoutée par erreur pour la dorsale, ce qui la retournait.
        /// Reste ajustable en direct (menu Diagnostic → rotation 0/90/180/270°) et
        /// **persistée** entre deux lancements, car le montage du capteur varie d'un
        /// modèle à l'autre.
        /// </summary>
        public int PreviewRotationOffset =>
            ((IsFrontFacing ? _frontRotationOffset : _rearRotationOffset) % 360 + 360) % 360;

        /// <summary>Fait pivoter l'aperçu de 90° (sens horaire) pour la caméra courante.</summary>
        public void RotatePreview(int deltaDegrees = 90)
        {
            SetPreviewRotation(PreviewRotationOffset + deltaDegrees);
        }

        /// <summary>Fixe la correction d'orientation de l'aperçu pour la caméra courante.</summary>
        public void SetPreviewRotation(int degrees)
        {
            int normalized = ((degrees % 360) + 360) % 360;

            if (IsFrontFacing)
            {
                _frontRotationOffset = normalized;
            }
            else
            {
                _rearRotationOffset = normalized;
            }

            try
            {
                global::Microsoft.Maui.Storage.Preferences.Set(FrontRotationKey, _frontRotationOffset);
                global::Microsoft.Maui.Storage.Preferences.Set(RearRotationKey, _rearRotationOffset);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Camera", $"Mémorisation de la rotation impossible : {ex.Message}");
            }

            AppLog.Info("Camera",
                $"Correction d'orientation ({(IsFrontFacing ? "frontale" : "arrière")}) = {PreviewRotationOffset}°");

            CameraChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Cadence de capture réellement demandée (bornée à ce qu'une session normale accepte).</summary>
        public int CaptureFps => _requestedFps;

        /// <summary>
        /// Cadence **souhaitée par l'utilisateur** (ex. 240), avant tout ajustement au
        /// matériel. C'est elle qui détermine le facteur de ralenti du fichier : demander
        /// 240 sur une caméra qui ne capte que 30 fps doit produire un ralenti ×8, et non
        /// une vidéo à vitesse réelle.
        /// </summary>
        public int DesiredCaptureFps { get; private set; } = 30;

        public long DelayNs => Interlocked.Read(ref _delayNs);

        public bool IsRunning => _running;

        public bool IsRecording => _isHighSpeedRecording || _encoder?.IsRunning == true;

        /// <summary>Vrai quand la capture passe par la session contrainte haute cadence.</summary>
        public bool IsHighSpeedMode => _highSpeed && _running;

        /// <summary>
        /// Cadence maximale réellement exposée par la caméra active (0 = inconnue tant
        /// que la caméra n'est pas ouverte).
        ///
        /// Elle dépend du couple capteur/matériel : la dorsale du HONOR VKJ-NX9 annonce
        /// jusqu'à 240 fps en haute cadence, sa frontale plafonne à 30 fps. Cela permet
        /// de prévenir l'utilisateur au lieu de laisser croire que la cadence demandée
        /// est appliquée.
        /// </summary>
        public int MaxSupportedFps { get; private set; }

        /// <summary>Émis quand les capacités de la caméra active sont (re)connues.</summary>
        public event EventHandler? CapabilitiesChanged;

        /// <summary>
        /// Émis avec la nouvelle valeur quand la cadence demandée est ramenée à une
        /// cadence réellement tenable (l'UI doit alors se mettre à jour).
        /// </summary>
        public event EventHandler<int>? CaptureFpsAdjusted;

        /// <summary>
        /// Recalcule la cadence maximale tenable **par l'application** sur la caméra
        /// active, et ramène la demande si elle la dépasse.
        ///
        /// Tant que la session haute cadence n'est pas activée
        /// (<see cref="EnableHighSpeedCapture"/>), la limite réelle est celle des plages
        /// AE « normales » (30 fps) même si le capteur annonce 240 fps : mieux vaut
        /// basculer explicitement sur une cadence tenable que laisser croire au 240.
        /// </summary>
        private void UpdateMaxSupportedFps()
        {
            // Cadence haute cadence **promettable** : uniquement les valeurs du sélecteur
            // réellement déclarées par le HAL *et* non retirées après échecs consécutifs.
            int highSpeedMax = 0;
            var blockedFps = new HashSet<int>();

            foreach (var config in _highSpeedConfigs)
            {
                foreach (int fps in HighSpeedCandidateFps)
                {
                    if (fps < config.FpsMin || fps > config.FpsMax || fps <= highSpeedMax) continue;

                    if (IsHighSpeedBlocked(fps))
                    {
                        blockedFps.Add(fps);
                        continue;
                    }

                    highSpeedMax = fps;
                }
            }

            int refusedForCamera = blockedFps.Count;

            int normalMax = _aeFpsRanges.Count == 0
                ? 0
                : _aeFpsRanges.Max(range => range.Upper);

            // La taille de capture retenue peut plafonner **sous** la plage AE annoncée :
            // le HAL accepte alors la requête puis ne livre plus rien. On ne promet donc
            // que ce que le débit réel de la taille autorise.
            if (_maxNormalFps > 0)
            {
                normalMax = normalMax > 0 ? Math.Min(normalMax, _maxNormalFps) : _maxNormalFps;
            }

            // Un échec **isolé** ne retire pas la cadence du sélecteur : seuls des échecs
            // consécutifs sans succès (mémorisés, cf. NoteHighSpeedFailure) la bloquent,
            // et 24 h au maximum. Le repli de la session en cours est géré séparément par
            // _highSpeedUnsupported : c'est ce qui évite qu'un simple incident (bascule,
            // HAL occupé) fasse « perdre » le 240 fps d'une dorsale qui le tient très bien.
            int deliverable = EnableHighSpeedCapture
                ? Math.Max(highSpeedMax, normalMax)
                : normalMax;

            // Lecture des capacités **ratée** (StreamConfigurationMap indisponible,
            // exception) : on ne dégrade pas ce qui était déjà annoncé — sinon un incident
            // de lecture ferait afficher « 240 fps non pris en charge » alors que la caméra
            // le tient parfaitement.
            if (!_highSpeedCapabilitiesRead && deliverable < MaxSupportedFps)
            {
                AppLog.Warn("Camera",
                    "Capacités haute cadence non lues : maximum annoncé conservé " +
                    $"({MaxSupportedFps} fps) au lieu de le réduire à {deliverable} fps");
                return;
            }

            if (deliverable <= 0)
            {
                return;
            }

            if (deliverable != MaxSupportedFps)
            {
                MaxSupportedFps = deliverable;

                AppLog.Info("Camera",
                    $"Cadence maximale tenable : {deliverable} fps (capteur : haute cadence " +
                    $"vérifiée {highSpeedMax} fps{(refusedForCamera > 0 ? $", {refusedForCamera} refusée(s) sur cet appareil" : string.Empty)}, " +
                    $"plages AE {normalMax} fps, session haute cadence " +
                    $"{(EnableHighSpeedCapture ? "activée" : "désactivée")})");
            }

            if (_requestedFps > deliverable)
            {
                AppLog.Warn("Camera",
                    $"{_requestedFps} fps demandés : bascule automatique sur {deliverable} fps " +
                    "(cadence maximale tenable par cette caméra)");

                _requestedFps = deliverable;
                CaptureFpsAdjusted?.Invoke(this, deliverable);
            }

            CapabilitiesChanged?.Invoke(this, EventArgs.Empty);
        }

        // -------------------------------------- capacités haute cadence vérifiées

        /// <summary>
        /// Nombre d'échecs **consécutifs** (sans succès entre-temps) avant de retirer une
        /// cadence du sélecteur. Un seul incident (bascule de caméra, HAL occupé) ne doit
        /// jamais faire perdre une cadence que l'appareil tient réellement.
        /// </summary>
        private const int HighSpeedFailuresBeforeBlock = 2;

        /// <summary>Durée du retrait après échecs consécutifs (au-delà, la cadence revient).</summary>
        private static readonly TimeSpan HighSpeedBlockDuration = TimeSpan.FromHours(24);

        private static string HighSpeedPreferenceKey(string suffix, string cameraId, int fps) =>
            $"{HighSpeedPreferencePrefix}.{cameraId}.{fps}.{suffix}";

        /// <summary>
        /// Caméra qui a **réellement exécuté** la tentative haute cadence.
        ///
        /// Indispensable : `_cameraId` change dès qu'une bascule est demandée, donc un échec
        /// tardif du pipeline précédent était attribué à la nouvelle caméra (la dorsale
        /// « perdait » son 240 fps à cause d'un incident de la frontale, et inversement).
        /// </summary>
        private string? _highSpeedCameraId;

        private string CurrentHighSpeedCameraId => _highSpeedCameraId ?? _cameraId ?? string.Empty;

        /// <summary>
        /// Les configurations haute cadence ont-elles été **lues** pour la caméra courante ?
        /// Faux si la lecture a échoué (map indisponible, exception) : dans ce cas on ne
        /// dégrade pas le maximum annoncé, pour ne pas afficher « non pris en charge » sur
        /// une simple erreur de lecture.
        /// </summary>
        private bool _highSpeedCapabilitiesRead;

        /// <summary>
        /// Cette cadence est-elle temporairement retirée pour la caméra courante ?
        /// (2 échecs consécutifs, pendant 24 h au maximum)
        ///
        /// **Une cadence déjà confirmée n'est jamais retirée** : une vidéo enregistrée en
        /// 240 fps prouve que le matériel sait le faire, un échec ultérieur (HAL occupé,
        /// bascule) ne doit pas la faire passer pour « non prise en charge ».
        /// </summary>
        private bool IsHighSpeedBlocked(int fps)
        {
            string cameraId = CurrentHighSpeedCameraId;
            if (cameraId.Length == 0) return false;

            try
            {
                string confirmedKey = HighSpeedPreferenceKey("confirmedAt", cameraId, fps);
                if (global::Microsoft.Maui.Storage.Preferences.Get(confirmedKey, 0L) > 0)
                {
                    return false;
                }

                string key = HighSpeedPreferenceKey("blockedUntil", cameraId, fps);
                long until = global::Microsoft.Maui.Storage.Preferences.Get(key, 0L);

                if (until <= 0) return false;

                if (DateTime.UtcNow.Ticks >= until)
                {
                    global::Microsoft.Maui.Storage.Preferences.Remove(key);
                    return false;
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Comptabilise un échec de session contrainte (non ambigu uniquement).</summary>
        private void NoteHighSpeedFailure(int fps, string cameraId)
        {
            if (cameraId.Length == 0) return;

            try
            {
                string failuresKey = HighSpeedPreferenceKey("failures", cameraId, fps);
                int failures = global::Microsoft.Maui.Storage.Preferences.Get(failuresKey, 0) + 1;

                if (failures >= HighSpeedFailuresBeforeBlock)
                {
                    global::Microsoft.Maui.Storage.Preferences.Set(
                        HighSpeedPreferenceKey("blockedUntil", cameraId, fps),
                        DateTime.UtcNow.Add(HighSpeedBlockDuration).Ticks);

                    global::Microsoft.Maui.Storage.Preferences.Set(failuresKey, 0);

                    LogHub.Camera.Warn(
                        $"Haute cadence {fps} fps retirée du sélecteur pendant " +
                        $"{HighSpeedBlockDuration.TotalHours:0} h (caméra {cameraId}, " +
                        $"{failures} échecs consécutifs sans succès) — menu Diagnostic pour réessayer");
                }
                else
                {
                    global::Microsoft.Maui.Storage.Preferences.Set(failuresKey, failures);

                    LogHub.Camera.Info(
                        $"Échec haute cadence {fps} fps mémorisé (caméra {cameraId}, " +
                        $"{failures}/{HighSpeedFailuresBeforeBlock}) : la cadence reste proposée");
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("Camera", $"Mémorisation de l'échec haute cadence impossible : {ex.Message}");
            }
        }

        /// <summary>
        /// La session contrainte fonctionne réellement (images reçues **et** aperçu non
        /// noir) : les échecs mémorisés pour ce couple (caméra, cadence) sont effacés.
        /// </summary>
        internal void ReportHighSpeedConfirmed()
        {
            if (!_highSpeed) return;

            string cameraId = CurrentHighSpeedCameraId;
            if (cameraId.Length == 0) return;

            try
            {
                string failuresKey = HighSpeedPreferenceKey("failures", cameraId, _requestedFps);
                string blockedKey = HighSpeedPreferenceKey("blockedUntil", cameraId, _requestedFps);
                string confirmedKey = HighSpeedPreferenceKey("confirmedAt", cameraId, _requestedFps);

                bool firstConfirmation =
                    global::Microsoft.Maui.Storage.Preferences.Get(confirmedKey, 0L) == 0;

                global::Microsoft.Maui.Storage.Preferences.Set(confirmedKey, DateTime.UtcNow.Ticks);
                global::Microsoft.Maui.Storage.Preferences.Remove(failuresKey);
                global::Microsoft.Maui.Storage.Preferences.Remove(blockedKey);

                if (firstConfirmation)
                {
                    LogHub.Camera.Info(
                        $"Haute cadence {_requestedFps} fps confirmée sur la caméra {cameraId} : " +
                        "elle ne sera plus jamais retirée du sélecteur sur cet appareil");
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("Camera", $"Mise à jour de la mémoire haute cadence impossible : {ex.Message}");
            }
        }

        /// <summary>
        /// La session contrainte est acceptée par le HAL mais **inutilisable** : aucune
        /// image, ou aperçu noir. On repart en session normale ; `persistVerdict` ne vaut que
        /// pour les échecs **non ambigus** (aucune image) — un aperçu noir peut venir d'une
        /// scène très sombre et ne doit pas condamner la cadence.
        /// </summary>
        internal void ReportHighSpeedUnusable(string reason, bool persistVerdict = true)
        {
            if (!_highSpeed || _highSpeedUnsupported) return;

            int fps = _requestedFps;
            string cameraId = CurrentHighSpeedCameraId;

            if (persistVerdict)
            {
                NoteHighSpeedFailure(fps, cameraId);
            }

            _highSpeedUnsupported = true;

            bool blocked = persistVerdict && IsHighSpeedBlocked(fps);

            LogHub.Camera.Error(
                $"Haute cadence {fps} fps inutilisable sur la caméra {cameraId} ({reason}) : " +
                "retour au mode normal, " +
                (blocked
                    ? "cadence retirée du sélecteur (2 échecs consécutifs)"
                    : persistVerdict
                        ? "cadence toujours proposée (1 échec)"
                        : "échec non mémorisé (scène peut-être trop sombre)"));

            // Si la cadence vient d'être bloquée, le maximum promettable change : l'UI est
            // resynchronisée. Sinon MaxSupportedFps ne bouge pas (on peut réessayer).
            UpdateMaxSupportedFps();
            SyncRequestedFpsToNormal();

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!_shouldBeRunning) return;

                Raise("Haute cadence inutilisable sur cette caméra : mode normal rétabli");
                StopCore("haute cadence inutilisable");
                StartCore();
            });
        }

        /// <summary>
        /// La cadence est-elle **temporairement** retirée sur la caméra courante (échecs à
        /// répétition) — par opposition à « non prise en charge par le matériel » ?
        /// Sert à expliquer la différence dans l'interface.
        /// </summary>
        public bool IsHighSpeedTemporarilyBlocked(int fps) => IsHighSpeedBlocked(fps);

        /// <summary>
        /// Après un repli en mode normal, la cadence **affichée** revient à celle réellement
        /// captée (30 fps) sans toucher à `MaxSupportedFps` : la cadence haute reste
        /// sélectionnable pour réessayer, et n'est grisée que si elle est bloquée.
        /// </summary>
        private void SyncRequestedFpsToNormal()
        {
            int normalMax = _aeFpsRanges.Count == 0 ? 30 : _aeFpsRanges.Max(range => range.Upper);

            if (_maxNormalFps > 0)
            {
                normalMax = Math.Min(normalMax, _maxNormalFps);
            }

            int target = Math.Clamp(normalMax, 15, 60);

            if (_requestedFps == target) return;

            _requestedFps = target;
            CaptureFpsAdjusted?.Invoke(this, target);
            CapabilitiesChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Oublie les verdicts mémorisés (menu Diagnostic). Utile après une mise à jour du
        /// firmware, ou si un « aperçu noir » venait en réalité d'une scène très sombre.
        /// </summary>
        public void ResetHighSpeedMemory()
        {
            try
            {
                var manager = _cameraManager
                    ?? _context.GetSystemService(global::Android.Content.Context.CameraService)
                        as CameraManager;

                var ids = manager?.GetCameraIdList() ?? [];

                int cleared = 0;

                foreach (var id in ids)
                {
                    foreach (int fps in HighSpeedCandidateFps)
                    {
                        foreach (string suffix in (string[])["failures", "blockedUntil", "confirmedAt"])
                        {
                            string key = HighSpeedPreferenceKey(suffix, id, fps);
                            if (!global::Microsoft.Maui.Storage.Preferences.ContainsKey(key)) continue;

                            global::Microsoft.Maui.Storage.Preferences.Remove(key);
                            cleared++;
                        }

                        // Ancien format (0.10.7) : « delaycam.highspeed.<cam>.<fps> = ko/ok ».
                        string legacyKey = $"{HighSpeedPreferencePrefix}.{id}.{fps}";
                        if (global::Microsoft.Maui.Storage.Preferences.ContainsKey(legacyKey))
                        {
                            global::Microsoft.Maui.Storage.Preferences.Remove(legacyKey);
                            cleared++;
                        }
                    }
                }

                _highSpeedUnsupported = false;
                _highSpeedCameraId = null;
                UpdateMaxSupportedFps();

                LogHub.Camera.Info(
                    $"Capacités haute cadence réinitialisées ({cleared} entrée(s) oubliée(s))");

                if (_running)
                {
                    RestartPipeline("capacités haute cadence réinitialisées");
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("Camera",
                    $"Réinitialisation des capacités haute cadence impossible : {ex.Message}");
            }
        }

        public void SetDelaySeconds(double seconds)
        {
            long ns = (long)(Math.Clamp(seconds, 0d, 120d) * 1_000_000_000d);
            Interlocked.Exchange(ref _delayNs, ns);
        }

        /// <summary>
        /// Cadence de capture demandée (15-240 fps).
        ///
        /// Au-delà de 30 fps, une session Camera2 normale ne suffit pas : il faut une
        /// <c>ConstrainedHighSpeedCaptureSession</c> (voir <see cref="ResolveCaptureMode"/>).
        /// Le pipeline est recréé car le mode et la taille de capture changent.
        /// </summary>
        public void SetCaptureFps(int fps)
        {
            fps = Math.Clamp(fps, 15, 240);

            // L'intention de l'utilisateur est conservée telle quelle (elle donne le
            // facteur de ralenti) ; seule la cadence de capture est ramenée à ce que le
            // matériel sait tenir.
            DesiredCaptureFps = fps;

            // Basculer vers une cadence tenable plutôt que d'accepter une valeur que le
            // matériel ne sait pas produire (l'UI est prévenue et se met à jour).
            if (MaxSupportedFps > 0 && fps > MaxSupportedFps)
            {
                AppLog.Warn("Camera",
                    $"{fps} fps non tenables : bascule sur {MaxSupportedFps} fps " +
                    "(maximum de cette caméra)");

                fps = MaxSupportedFps;
                CaptureFpsAdjusted?.Invoke(this, fps);
            }

            if (_requestedFps == fps)
            {
                return;
            }

            _requestedFps = fps;
            _highSpeedUnsupported = false;   // nouvelle tentative autorisée
            _aeRangeSuppressed = false;      // et on réessaie la plage AE « normale »
            _aeRangeRetryDone = false;
            AppLog.Info("Camera", $"Cadence de capture demandée : {fps} fps");

            if (_running && EnableHighSpeedCapture)
            {
                // Le mode de capture peut changer (normal ↔ haute cadence) : il faut
                // alors recréer la session. Sans haute cadence, seule la cadence de
                // lecture du fichier change → aucun redémarrage, aucun à-coup.
                RestartPipeline($"cadence → {fps} fps");
            }
        }

        /// <summary>
        /// Bascule entre le **groupe arrière et la caméra frontale**.
        ///
        /// Elle ne parcourt plus la liste des ID : sur un téléphone à trois objectifs
        /// arrière, chaque objectif est un ID distinct et l'ancienne version passait de
        /// l'un à l'autre avant d'atteindre la frontale. Les objectifs arrière sont ici
        /// considérés comme **un seul appareil** (zoom optique), pas comme des caméras.
        /// </summary>
        public void ToggleCamera()
        {
            var manager = _cameraManager;
            if (manager == null)
            {
                ReportStatus("Service caméra indisponible");
                return;
            }

            var ids = manager.GetCameraIdList();
            if (ids == null || ids.Length == 0)
            {
                ReportStatus("Aucune caméra disponible sur cet appareil");
                return;
            }

            var rear = new List<string>();
            var front = new List<string>();

            foreach (var id in ids)
            {
                var characteristics = manager.GetCameraCharacteristics(id);
                if (characteristics == null) continue;

                var facing = (characteristics.Get(CameraCharacteristics.LensFacing) as Java.Lang.Integer)?.IntValue();
                if (facing == (int)LensFacing.Front) front.Add(id);
                else rear.Add(id);
            }

            bool wantFront = !IsFrontFacing;
            var pool = wantFront ? front : rear;

            if (pool.Count == 0)
            {
                ReportStatus(wantFront ? "Aucune caméra frontale" : "Aucune caméra arrière");
                return;
            }

            // Côté arrière : privilégier la caméra LOGIQUE (multi-capteurs), c'est elle qui
            // gère le changement d'objectif quand on zoome, comme l'application photo.
            string next = pool[0];
            if (!wantFront)
            {
                var logical = pool.FirstOrDefault(id => IsLogicalMultiCamera(manager, id));
                if (logical != null) next = logical;
            }

            AppLog.Info("Camera",
                $"Bascule caméra : {(_cameraId ?? "?")} ({(IsFrontFacing ? "frontale" : "arrière")}) " +
                $"→ {next} ({(wantFront ? "frontale" : "arrière")})");

            _preferredCameraId = next;
            _highSpeedUnsupported = false;
            _aeRangeSuppressed = false;
            _aeRangeRetryDone = false;

            if (_running)
            {
                RestartPipeline($"bascule caméra → {next}");
            }
            else
            {
                StartCore();
            }
        }

        /// <summary>
        /// La caméra est-elle une caméra « logique » regroupant plusieurs capteurs ?
        /// On se base sur `PhysicalCameraIds`, renseigné uniquement pour les caméras
        /// logiques (API 28+) — l'API des capacités renvoie un `Java.Lang.Object` peu
        /// pratique à convertir dans le binding .NET.
        /// </summary>
        private bool IsLogicalMultiCamera(CameraManager manager, string cameraId)
        {
            try
            {
                if (!OperatingSystem.IsAndroidVersionAtLeast(28)) return false;

                var characteristics = manager.GetCameraCharacteristics(cameraId);
                var physicalIds = characteristics?.PhysicalCameraIds;

                return physicalIds != null && physicalIds.Count > 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Plage de zoom réellement exposée par la caméra retenue.</summary>
        public float MinZoom => _minZoom;

        public float MaxZoom => _maxZoom;

        public float CurrentZoom => _zoomRatio;

        /// <summary>
        /// Plafond de zoom en session contrainte (60/120/240 fps).
        ///
        /// Dans une session contrainte le HAL **ne change pas d'objectif** : au-delà de
        /// ce facteur, tout n'est plus que recadrage numérique du grand-angle et l'image
        /// devient floue (« de la paté »), alors qu'en 30 fps le téléphone bascule sur son
        /// téléobjectif. On plafonne donc le ralenti à ~2×, ce qu'un capteur 720p tient
        /// encore proprement.
        /// </summary>
        private const float HighSpeedMaxZoom = 2.0f;

        private float _sensorMinZoom = 1f;
        private float _sensorMaxZoom = 1f;

        /// <summary>
        /// Applique la plage de zoom du mode courant : plage complète du capteur en normal,
        /// plafonnée en haute cadence. Prévenu l'UI (ruban gradué + pilule).
        /// </summary>
        private void ApplyZoomLimitForMode()
        {
            float targetMax = _highSpeed
                ? Math.Min(_sensorMaxZoom, MathF.Max(_sensorMinZoom, HighSpeedMaxZoom))
                : _sensorMaxZoom;

            if (Math.Abs(targetMax - _maxZoom) < 0.001f) return;

            _maxZoom = targetMax;

            if (_zoomRatio > _maxZoom)
            {
                _zoomRatio = _maxZoom;

                if (_running && _highSpeed)
                {
                    UpdateHighSpeedZoom();
                }
            }

            LogHub.Camera.Info(_highSpeed
                ? $"Zoom plafonné à {_maxZoom:0.0}× en haute cadence (le HAL ne change pas " +
                  $"d'objectif en session contrainte) — plage capteur {_sensorMinZoom:0.0}-{_sensorMaxZoom:0.0}×"
                : $"Zoom rendu à la plage du capteur : {_sensorMinZoom:0.0}-{_sensorMaxZoom:0.0}×");

            CapabilitiesChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Applique un facteur de zoom. Le pipeline n'est pas recréé : seule la requête
        /// répétée est réémise. Sur une caméra logique (plusieurs objectifs), c'est le
        /// service caméra qui change d'objectif selon le facteur — comportement de
        /// l'application photo native.
        /// </summary>
        public void SetZoom(float ratio)
        {
            float clamped = Math.Clamp(ratio, _minZoom, Math.Max(_minZoom, _maxZoom));

            if (Math.Abs(clamped - _zoomRatio) < 0.005f) return;

            if (_highSpeed)
            {
                // Le zoom est aussi possible en session contrainte : il faut reconstruire
                // la rafale (`createHighSpeedRequestList`) et la réémettre. C'était la
                // raison pour laquelle le zoom « ne répondait pas » en 60/120/240 fps.
                _zoomRatio = clamped;
                AppLog.Debug("Camera", $"Zoom haute cadence : {clamped:0.0}×");

                if (_running) UpdateHighSpeedZoom();
                return;
            }

            _zoomRatio = clamped;
            AppLog.Debug("Camera",
                $"Zoom : {clamped:0.0}× (plage {_minZoom:0.0}-{_maxZoom:0.0}×)");

            if (_running) UpdateZoomRequest();
        }

        /// <summary>
        /// Réémet la requête répétée avec le nouveau facteur de zoom, **sur le thread
        /// caméra**. Manipuler la session depuis le thread UI pendant que le pipeline
        /// livre des frames provoquait des gestes de pincement « bloqués » puis un
        /// figeage de l'aperçu.
        /// </summary>
        private void UpdateZoomRequest()
        {
            var builder = _previewRequestBuilder;
            var session = _session;
            var handler = _cameraHandler;

            if (builder == null || session == null || handler == null) return;

            handler.Post(() =>
            {
                try
                {
                    if (_session == null || _previewRequestBuilder == null) return;

                    ApplyZoom(_previewRequestBuilder);
                    _session.SetRepeatingRequest(_previewRequestBuilder.Build()!, _captureCallback, _cameraHandler);
                }
                catch (Exception ex)
                {
                    // Ne jamais remonter une erreur à l'UI pour un simple ajustement de zoom.
                    AppLog.Warn("Camera", $"Mise à jour du zoom ignorée : {ex.Message}");
                }
            });
        }

        /// <summary>
        /// Réémet la rafale haute cadence avec le zoom courant, **sur le thread caméra**.
        ///
        /// Une session contrainte n'accepte ni `setRepeatingRequest` ni une liste
        /// construite à la main : il faut repasser par
        /// <c>createHighSpeedRequestList</c>, sinon le HAL lève une
        /// <c>IllegalArgumentException</c> et le zoom reste sans effet.
        /// </summary>
        private void UpdateHighSpeedZoom()
        {
            var builder = _highSpeedRequestBuilder;
            var handler = _cameraHandler;

            if (builder == null || handler == null) return;

            handler.Post(() =>
            {
                try
                {
                    var currentBuilder = _highSpeedRequestBuilder;
                    var session = _session as CameraConstrainedHighSpeedCaptureSession;

                    if (currentBuilder == null || session == null) return;

                    ApplyZoom(currentBuilder);

#pragma warning disable CA1422 // API 23 : garanti par la session contrainte
                    var burst = session.CreateHighSpeedRequestList(currentBuilder.Build()!);
#pragma warning restore CA1422

                    if (burst == null || burst.Count == 0) return;

                    session.SetRepeatingBurst(burst, _captureCallback, _cameraHandler);
                }
                catch (Exception ex)
                {
                    // Ne jamais remonter une erreur à l'UI pour un ajustement de zoom.
                    LogHub.Camera.Warn($"Zoom haute cadence ignoré : {ex.Message}");
                }
            });
        }

        private void RestartPipeline(string reason)
        {
            if (!MainThread.IsMainThread)
            {
                MainThread.BeginInvokeOnMainThread(() => RestartPipeline(reason));
                return;
            }

            if (!_shouldBeRunning) return;

            AppLog.Info("Camera", $"Redémarrage du pipeline ({reason})");
            StopCore(reason);
            StartCore();
        }

        private void Raise(string message) => StatusChanged?.Invoke(this, message);

        /// <summary>Permet aux composants (rendu GL) de remonter une erreur dans l'UI et le journal.</summary>
        public void ReportStatus(string message)
        {
            AppLog.Warn("Camera", message);
            Raise(message);
        }

        /// <summary>
        /// Témoin de progression de l'aperçu : appelé par le thread OpenGL à chaque frame
        /// **nouvellement affichée** (et non à chaque passe de rendu).
        ///
        /// Le chien de garde s'en sert pour détecter une image figée alors que la capture
        /// continue de livrer des frames — cas qu'aucun compteur de capture ne révèle.
        /// Coût : un unique échange atomique, aucun verrou, aucune allocation.
        /// </summary>
        internal void NotePreviewDraw() =>
            Interlocked.Exchange(
                ref _lastDrawAtNs,
                global::Android.OS.SystemClock.ElapsedRealtimeNanos());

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

            // Une mise en arrière-plan réelle prend le pas sur la suspension liée au
            // verrouillage : c'est le cycle de vie qui rouvrira la caméra au retour.
            _suspendedForKeyguard = false;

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
            _suspendedForKeyguard = false;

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

            // Écran verrouillé / éteint : Android REFUSE toute ouverture de caméra tant
            // que l'activité n'est pas réellement visible (CAMERA_DISABLED, « cannot open
            // camera from background »). Autant ne pas essayer : on diffère l'ouverture
            // et le battement la déclenchera au déverrouillage (aucune pile d'exception
            // dans le journal, aucune réouverture en boucle).
            var startupState = CameraSystemState.Capture();

            if (startupState.KeyguardLocked || !startupState.ScreenOn)
            {
                _suspendedForKeyguard = true;
                _appInBackground = true;

                LogHub.Camera.Info(
                    $"Ouverture différée ({CameraSystemState.Describe(startupState)}) : " +
                    "Android interdit la caméra tant que l'écran est verrouillé ou éteint — " +
                    "ouverture au déverrouillage");

                StartHeartbeat();
                return;
            }

            // État précédent : un retour de session contrainte exige de recréer la surface
            // d'aperçu (certains HAL affichent du noir sinon).
            bool wasHighSpeed = _highSpeed;

            LogHub.Camera.Section($"OUVERTURE — caméra demandée : {_preferredCameraId ?? "automatique"}, " +
                                  $"cadence {_requestedFps} fps");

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
                    ResolveCaptureMode();

                    // Caméra qui exécute réellement la tentative : les verdicts de capacité
                    // lui sont attribués (`_cameraId` change dès qu'une bascule est demandée,
                    // un échec tardif ne doit pas être imputé à la nouvelle caméra).
                    if (_highSpeed)
                    {
                        _highSpeedCameraId = cameraId;
                    }

                    if (!_highSpeed)
                    {
                        ResolveFpsRange(_characteristics);
                    }

                    // Le ralenti n'a pas le droit de zoomer comme le mode normal : le HAL
                    // ne change pas d'objectif dans une session contrainte.
                    ApplyZoomLimitForMode();
                }

                if (_highSpeed)
                {
                    // Haute cadence : la SEULE cible acceptée par le HAL est une surface
                    // d'encodage MediaCodec (validé sur l'appareil : la rafale est
                    // acceptée dès qu'elle est présente). Pas d'aperçu dans ce mode :
                    // le flux part directement dans l'encodeur.
                    _probeEncoder = new HighSpeedSurfaceEncoder(
                        _captureWidth, _captureHeight, _requestedFps, SensorOrientation);
                    _probeReported = 0;
                    _probeEncoder.StatusChanged += (_, message) => Raise(message);

                    if (!_probeEncoder.Start())
                    {
                        _probeEncoder.Release();
                        _probeEncoder = null;
                        _surface = null;

                        AppLog.Error("Camera", "Surface d'encodage haute cadence indisponible : repli");
                        StopCore("encodeur haute cadence indisponible");
                        _highSpeedUnsupported = true;
                        MainThread.BeginInvokeOnMainThread(StartCore);
                        return;
                    }

                    _surface = _probeEncoder.InputSurface;

                    // Le HAL n'accepte la rafale qu'avec **SurfaceTexture + surface
                    // d'encodeur** (un ImageReader, même PRIVATE, est refusé : la liste de
                    // requêtes haute cadence revient vide). La SurfaceTexture est consommée
                    // par le rendu OpenGL en texture externe : aperçu direct, sans copie CPU.
                    _hsPreviewSurface = HighSpeedSurfaceProvider?.Invoke(_captureWidth, _captureHeight);

                    if (_hsPreviewSurface == null)
                    {
                        AppLog.Error("Camera",
                            "SurfaceTexture d'aperçu indisponible : haute cadence impossible, repli en mode normal");

                        _probeEncoder.Release();
                        _probeEncoder = null;
                        _surface = null;

                        StopCore("aperçu haute cadence indisponible");
                        _highSpeedUnsupported = true;
                        MainThread.BeginInvokeOnMainThread(StartCore);
                        return;
                    }
                }
                else
                {
                    _imageReader = ImageReader.NewInstance(
                        _captureWidth,
                        _captureHeight,
                        global::Android.Graphics.ImageFormatType.Yuv420888,
                        _highSpeed ? 8 : 4);
                    _imageReader.SetOnImageAvailableListener(new FrameListener(this), _cameraHandler);
                    _surface = _imageReader.Surface;
                }

                // Détail de la cible de session : Debug (une ligne par ouverture).
                AppLog.Debug("Camera",
                    _highSpeed
                        ? $"Surface haute cadence : SurfaceTexture {_captureWidth}x{_captureHeight} " +
                          $"(les sessions contraintes n'acceptent pas les ImageReader YUV)"
                        : $"ImageReader {_captureWidth}x{_captureHeight} YUV_420_888 (maxImages=4), " +
                          $"surface={(_surface != null ? "OK" : "NULL")}");

                // Preuve que la cadence ne change PAS le périphérique : le même id est
                // réutilisé, seule la session (normale / contrainte) change.
                LogHub.Camera.Debug(
                    $"Périphérique inchangé : id={_cameraId ?? "?"}, " +
                    $"orientation capteur {SensorOrientation}°, correction d'aperçu {PreviewRotationOffset}° " +
                    $"(la cadence de capture ne pilote pas le choix de la caméra)");

                _lastStoredNs = 0;
                _previewStarted = false;
                _copyFailureLogs = 0;
                _ring.Clear();
                Stats.SetRingCount(0);

                StartHeartbeat();

                _running = true;
                _startedAtNs = global::Android.OS.SystemClock.ElapsedRealtimeNanos();
                Interlocked.Exchange(ref _lastFrameAtNs, 0);

                // Nouveau pipeline : le rendu n'a encore rien affiché de cette session
                // (0 = inconnu, pas « figé » sinon on alerterait au démarrage).
                Interlocked.Exchange(ref _lastDrawAtNs, 0);
                _renderFreezeRecoveryDone = false;
                _cameraManager.OpenCamera(cameraId, new DeviceCallback(this), _cameraHandler);

                Raise($"Caméra {(IsFrontFacing ? "frontale" : "arrière")} en cours d'ouverture ({_requestedFps} fps)");

                if (wasHighSpeed && !_highSpeed)
                {
                    // Retour d'une session contrainte : on repart d'un état de rendu propre
                    // (compteurs, géométrie) sans toucher au matériel.
                    LogHub.Camera.Info("Retour d'une session contrainte : rendu réinitialisé");
                    CameraChanged?.Invoke(this, EventArgs.Empty);
                }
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
            // Pas de formatage de la ligne de statistiques en Release (AppLog.Debug filtré).
            if (AppLog.IsDebugEnabled)
            {
                AppLog.Debug("Heartbeat", Stats.SnapshotAndDescribe());
            }

            // Veille / verrouillage / thermique : ce sont les causes **extérieures** d'un
            // aperçu qui se fige (Android révoque la caméra d'une activité en arrière-plan,
            // et un capteur étranglé thermiquement cesse de livrer des images).
            var systemState = CameraSystemState.Capture();
            TrackSystemState(systemState);

            // Pulsation écrite en production (une ligne toutes les ~10 s dans camera.log) :
            // c'est la piste principale quand la caméra « plante de temps en temps »,
            // car elle montre l'état réel du capteur juste avant l'incident.
            if (_running && ++_pulseTicks % 5 == 0)
            {
                LogHub.Camera.Info(
                    $"Pulsation : {_measuredFps:0.0} i/s, buffer {_ring.Count}/{DelayCamSettings.RingCapacity}, " +
                    $"frames {_framesReceived}, mode {(_highSpeed ? "haute cadence" : "normal")} · " +
                    $"{CameraSystemState.Describe(systemState)} · {_probe.Describe()}");
            }

            if (_highSpeed)
            {
                long total = _probeEncoder?.FramesDrained ?? 0;
                long delta = total - _probeReported;
                _probeReported = total;

                // Trace par battement : réservée au Debug (bavarde en production).
                AppLog.Debug("HS",
                    $"Encodeur haute cadence : +{delta} images depuis le dernier battement " +
                    $"(total {total})");

                if (delta > 0)
                {
                    Interlocked.Exchange(
                        ref _lastFrameAtNs,
                        global::Android.OS.SystemClock.ElapsedRealtimeNanos());

                    // Aucun ImageReader en session contrainte : seule une nouvelle image
                    // drainée prouve que le flux est encore actif.
                    if (!_previewStarted)
                    {
                        _previewStarted = true;
                        _reopenAttempts = 0;

                        Raise($"Aperçu haute cadence actif ({_requestedFps} fps, zoom disponible)");
                        PreviewReady?.Invoke(this, EventArgs.Empty);
                    }
                }
            }

            if (!_running || !_shouldBeRunning || _stopping) return;

            long nowNs = global::Android.OS.SystemClock.ElapsedRealtimeNanos();
            long last = Interlocked.Read(ref _lastFrameAtNs);
            long reference = last != 0 ? last : _startedAtNs;
            if (reference == 0) return;

            // --- Gel du RENDU : les frames arrivent, l'image affichée ne change plus. ---
            // Sans ce contrôle, un thread OpenGL bloqué ou une surface perdue passait
            // inaperçu (la capture est saine) et l'utilisateur voyait « la caméra se figer ».
            if (!_highSpeed && !_appInBackground)
            {
                long drawAt = Interlocked.Read(ref _lastDrawAtNs);
                long drawAgeMs = (nowNs - drawAt) / 1_000_000;

                if (drawAt == 0 || drawAgeMs < 1500)
                {
                    // Rendu qui progresse — ou pipeline qui n'a pas encore rien affiché.
                    _renderFreezeRecoveryDone = false;
                }
                else if (drawAgeMs >= 3000 && last != 0 && (nowNs - last) / 1_000_000 < 2000)
                {
                    LogHub.Preview.Error(
                        $"Aucune nouvelle image affichée depuis {drawAgeMs} ms alors que la capture " +
                        $"continue de livrer des frames (dernière frame captée il y a " +
                        $"{(nowNs - last) / 1_000_000} ms) : gel du rendu, pas de la capture");

                    if (!_renderFreezeRecoveryDone)
                    {
                        // Première tentative : réinitialiser l'état d'affichage (frame
                        // courante, compteurs, géométrie) sans toucher au matériel.
                        _renderFreezeRecoveryDone = true;
                        Interlocked.Exchange(ref _lastDrawAtNs, nowNs);
                        Raise("Aperçu figé : réinitialisation du rendu");
                        MainThread.BeginInvokeOnMainThread(
                            () => CameraChanged?.Invoke(this, EventArgs.Empty));
                    }
                    else
                    {
                        // Le rendu ne repart pas après réinitialisation : on recrée tout le
                        // pipeline (surface d'aperçu comprise).
                        Interlocked.Exchange(ref _lastDrawAtNs, nowNs);
                        RecoverFromLoss("rendu figé");
                        return;
                    }
                }
            }

            long silentMs = (nowNs - reference) / 1_000_000;
            if (silentMs < 3000) return;

            AppLog.Error("Camera",
                $"Aucune frame depuis {silentMs} ms alors que la caméra est censée tourner → récupération");

            // Seconde chance avant de relancer à l'identique : une plage AE imposée que le
            // HAL ne peut pas honorer donne une session « configurée » mais muette. On
            // réessaie une fois sans elle, en laissant le service choisir sa cadence.
            if (!_highSpeed && !_appInBackground && _aeFpsRange is { } imposed && !_aeRangeRetryDone)
            {
                _aeRangeRetryDone = true;
                _aeRangeSuppressed = true;

                LogHub.Camera.Warn(
                    $"Flux muet avec la plage AE imposée [{imposed.Lower}-{imposed.Upper}] : " +
                    "nouvel essai SANS plage AE (le HAL choisira sa cadence)");

                Raise("Cadence refusée par la caméra : nouvel essai en cadence automatique");
                RecoverFromLoss($"flux muet (plage AE [{imposed.Lower}-{imposed.Upper}])");
                return;
            }

            RecoverFromLoss($"flux muet ({silentMs} ms)");
        }

        /// <summary>
        /// Journalise les changements d'état du système et réagit aux deux causes
        /// extérieures d'un aperçu figé : la **veille** (écran éteint, verrouillage) et
        /// l'**étranglement thermique** du capteur.
        ///
        /// Un journal qui se termine par « écran ÉTEINT » ou « thermique sévère » explique
        /// l'incident sans instrumentation supplémentaire.
        /// </summary>
        private void TrackSystemState(CameraSystemState.Snapshot state)
        {
            // Comparaison avec l'état précédent AVANT de le remplacer : l'alerte « écran
            // éteint » ne doit être écrite qu'une fois, pas à chaque battement.
            bool screenWentOff = _lastSystemState is { ScreenOn: true } && !state.ScreenOn;

            bool changed = _lastSystemState is not { } previous
                || previous.ScreenOn != state.ScreenOn
                || previous.KeyguardLocked != state.KeyguardLocked
                || previous.BatterySaver != state.BatterySaver
                || previous.ThermalStatus != state.ThermalStatus;

            _lastSystemState = state;

            if (changed)
            {
                LogHub.Camera.Info($"État système : {CameraSystemState.Describe(state)}");
            }

            if (screenWentOff && _running && !_appInBackground)
            {
                // L'écran s'éteint alors que la capture doit continuer : Android suspend
                // l'activité, donc libère la caméra. FLAG_KEEP_SCREEN_ON n'a pas tenu.
                LogHub.Camera.Warn(
                    "Écran éteint alors que la capture est censée tourner : maintien de " +
                    "l'écran actif inopérant → la caméra va être suspendue par le système");
            }

            // --- Verrouillage de l'écran -----------------------------------------
            // Android REFUSE l'accès caméra tant que l'écran est verrouillé (erreur
            // CameraDisabled). Sans ce test, le moteur rouvrait la caméra en boucle
            // derrière le verrouillage et l'aperçu restait figé au déverrouillage.
            // Aucun OnResume n'est émis quand l'utilisateur déverrouille : c'est ici que
            // la réouverture est décidée.
            if (state.KeyguardLocked)
            {
                if (_shouldBeRunning && !_appInBackground && !_suspendedForKeyguard)
                {
                    // Réservé tout de suite : le battement suivant ne doit pas reprogrammer
                    // la même suspension avant que le thread principal ne l'exécute.
                    _suspendedForKeyguard = true;

                    LogHub.Camera.Warn(
                        "Écran verrouillé : caméra suspendue (Android interdit l'accès caméra " +
                        "derrière le verrouillage) — réouverture au déverrouillage");

                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        SuspendForBackground();

                        // Rétabli APRÈS l'appel (SuspendForBackground remet le drapeau à faux)
                        // puis le battement est relancé : StopCore l'a arrêté, or c'est lui
                        // qui surveille le déverrouillage.
                        _suspendedForKeyguard = true;
                        StartHeartbeat();
                    });
                }
            }
            else if (_suspendedForKeyguard && _appInBackground)
            {
                _suspendedForKeyguard = false;
                LogHub.Camera.Info("Écran déverrouillé : réouverture de la caméra");

                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (_shouldBeRunning) ResumeFromBackground();
                });
            }

            // Session contrainte (60/120/240 fps) = gros émetteur de chaleur : dès le
            // niveau « modéré », le HAL de certains modèles cesse de livrer des images.
            // On revient en session normale **avant** le gel, mais jamais pendant un
            // enregistrement (on ne tronque pas un fichier en cours).
            if (_highSpeed
                && state.ThermalStatus >= CameraSystemState.ThermalModerate
                && !_isHighSpeedRecording
                && !_thermalFallbackScheduled)
            {
                _thermalFallbackScheduled = true;

                string reason = $"thermique {CameraSystemState.ThermalLabel(state.ThermalStatus)}";

                LogHub.Camera.Warn(
                    $"Capteur étranglé ({reason}) : abandon de la session contrainte " +
                    $"({_requestedFps} fps) → retour en session normale");

                MainThread.BeginInvokeOnMainThread(() =>
                {
                    FallbackFromHighSpeed(reason, capabilityIssue: false);
                    _thermalFallbackScheduled = false;
                });
            }
        }

        /// <summary>
        /// Perte inattendue du matériel (déconnexion système, flux muet, erreur) :
        /// on arrête proprement puis on retente l'ouverture, sans perdre l'intention
        /// de l'utilisateur (contrairement à Stop()).
        /// </summary>
        private void RecoverFromLoss(string reason)
        {
            // L'état système est journalisé **avec** la cause : écran éteint ou thermique
            // sévère explique immédiatement un aperçu qui se fige, sans instrumentation.
            LogHub.Camera.Warn(
                $"Récupération demandée ({reason}) — état système : " +
                CameraSystemState.Describe(CameraSystemState.Capture()));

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

            // La caméra ne doit JAMAIS rester figée sur la dernière image. Les cinq
            // premières tentatives sont rapprochées (incident bref : autre application,
            // HAL momentanément occupé) ; au-delà, on continue à réessayer toutes les
            // 10 s. Auparavant l'abandon laissait l'aperçu gelé pour de bon, jusqu'au
            // prochain passage en arrière-plan.
            int delayMs = attempt switch
            {
                1 => 400,
                2 => 1200,
                3 => 2500,
                4 or 5 => 4000,
                _ => 10_000
            };

            if (attempt == 6)
            {
                LogHub.Camera.Warn(
                    "Caméra toujours indisponible après 5 tentatives : poursuite des " +
                    "réouvertures toutes les 10 s (l'aperçu ne reste pas figé)");
                Raise("Caméra indisponible — nouvelles tentatives automatiques");
            }

            // Trois échecs consécutifs en session contrainte : elle chauffe et certains
            // HAL cessent de la servir. On repasse en session normale, plus sûre, au lieu
            // de réessayer indéfiniment la même configuration.
            if (_highSpeed && attempt >= 3)
            {
                _highSpeedUnsupported = true;
                LogHub.Camera.Warn(
                    $"Haute cadence abandonnée après {attempt} échecs de réouverture : " +
                    $"retour en session normale (≤ 60 fps), cause d'origine : {reason}");
            }

            _reopenScheduled = true;
            AppLog.Info("Camera",
                $"Réouverture dans {delayMs} ms (tentative {attempt}, cause : {reason})");

            _ = Task.Delay(delayMs).ContinueWith(_ => MainThread.BeginInvokeOnMainThread(() =>
            {
                _reopenScheduled = false;

                if (!_shouldBeRunning || _running) return;

                AppLog.Info("Camera", $"Tentative de réouverture {attempt}");
                StartCore();
            }));
        }

        private void StopHeartbeat()
        {
            _heartbeatTimer?.Dispose();
            _heartbeatTimer = null;
        }

        /// <summary>
        /// Choisit le mode de capture : session normale (≤ 30 fps) ou session
        /// contrainte haute cadence (120/240 fps) avec la configuration réellement
        /// exposée par le capteur.
        /// </summary>
        private void ResolveCaptureMode()
        {
            _highSpeed = false;
            _highSpeedFpsRange = null;

            // Résolution de capture : **négociée avec le HAL** (aucune taille en dur).
            // Un 1280x720 imposé échoue sur les modèles qui n'exposent pas cette taille en
            // YUV_420_888 (l'ImageReader ne peut alors pas être créé).
            if (_characteristics != null)
            {
                (_captureWidth, _captureHeight) = ChooseCaptureSize(_characteristics);
            }
            else
            {
                _captureWidth = DelayCamSettings.CaptureWidth;
                _captureHeight = DelayCamSettings.CaptureHeight;
            }

            _encodeWidth = _captureWidth;
            _encodeHeight = _captureHeight;

            // Débit réel de la taille retenue : sert à plafonner la cadence demandée.
            _maxNormalFps = ReadMaxFrameRateForCaptureSize();

            if (_requestedFps <= 30)
            {
                AppLog.Info("Camera", $"Mode capture NORMAL ({_captureWidth}x{_captureHeight}, {_requestedFps} fps)");
                return;
            }

            if (!EnableHighSpeedCapture)
            {
                int factor = Math.Max(1, _requestedFps / 30);
                AppLog.Info("Camera",
                    $"{_requestedFps} fps demandés : capture en mode NORMAL ({_captureWidth}x{_captureHeight}, " +
                    $"{Math.Min(_requestedFps, 30)} fps max), ralenti ×{factor} obtenu à l'encodage");
                return;
            }

            if (_highSpeedUnsupported)
            {
                AppLog.Warn("Camera",
                    $"Haute cadence déjà refusée par cet appareil : capture en mode normal " +
                    $"({_captureWidth}x{_captureHeight}, 30 fps max)");
                return;
            }

            // Capacité déclarée mais **retirée** après échecs consécutifs sur cette caméra :
            // on ne retente pas (session acceptée puis aucune image).
            if (IsHighSpeedBlocked(_requestedFps))
            {
                LogHub.Camera.Warn(
                    $"Haute cadence {_requestedFps} fps retirée pour cette caméra " +
                    "(échecs consécutifs) : capture en mode normal — Diagnostic pour réessayer");
                return;
            }

            var candidates = _highSpeedConfigs
                .Where(config => config.FpsMin <= _requestedFps && config.FpsMax >= _requestedFps)
                .OrderBy(config => config.FpsMax - config.FpsMin)      // plage la plus précise
                .ThenBy(config => config.Width * config.Height)        // la plus petite surface (720p)
                .ToList();

            if (candidates.Count == 0)
            {
                AppLog.Error("Camera",
                    $"Aucune configuration HAUTE CADENCE ne couvre {_requestedFps} fps sur cette caméra " +
                    $"({_highSpeedConfigs.Count} configuration(s) connue(s)) → repli en mode normal, " +
                    "la cadence réelle sera celle du matériel (≤ 30 fps)");

                return;
            }

            var best = candidates[0];
            _highSpeed = true;
            _captureWidth = best.Width;
            _captureHeight = best.Height;
            _highSpeedFpsRange = (best.FpsMin, best.FpsMax);

            AppLog.Info("Camera",
                $"Mode capture HAUTE CADENCE : {_captureWidth}x{_captureHeight}, " +
                $"plage [{best.FpsMin}-{best.FpsMax}] pour une demande de {_requestedFps} fps " +
                $"(caméra {_cameraId ?? "?"}, capacité " +
                $"{(IsHighSpeedBlocked(_requestedFps) ? "retirée" : "disponible")})");
        }

        /// <summary>
        /// Choisit la résolution de capture **parmi celles réellement exposées par le HAL**
        /// (`getOutputSizes(YUV_420_888)`), au lieu d'imposer 1280×720.
        ///
        /// Règles : dimensions paires, surface ≤ 1080p (coût de copie et mémoire bornés),
        /// puis la plus petite taille ≥ 720p (donc la plus proche possible de la cible).
        /// Si le capteur n'expose rien ≥ 720p, on prend sa plus grande taille ; s'il
        /// n'expose aucune taille sous 1080p, on prend la plus petite disponible.
        /// </summary>
        private (int Width, int Height) ChooseCaptureSize(CameraCharacteristics characteristics)
        {
            try
            {
                var map = characteristics.Get(CameraCharacteristics.ScalerStreamConfigurationMap)
                    as global::Android.Hardware.Camera2.Params.StreamConfigurationMap;

                var sizes = map?.GetOutputSizes((int)global::Android.Graphics.ImageFormatType.Yuv420888);

                if (sizes == null || sizes.Length == 0)
                {
                    AppLog.Warn("Camera",
                        $"Aucune taille YUV exposée : repli sur {DelayCamSettings.CaptureWidth}x" +
                        $"{DelayCamSettings.CaptureHeight}");
                    return (DelayCamSettings.CaptureWidth, DelayCamSettings.CaptureHeight);
                }

                int targetArea = DelayCamSettings.CaptureWidth * DelayCamSettings.CaptureHeight;
                const int maxArea = 1920 * 1080;

                var usable = sizes
                    .Where(size => size.Width > 1 && size.Height > 1)
                    .Where(size => size.Width % 2 == 0 && size.Height % 2 == 0)
                    .ToList();

                var bounded = usable.Where(size => size.Width * size.Height <= maxArea).ToList();
                if (bounded.Count == 0) bounded = usable;

                var chosen = bounded
                    .OrderByDescending(size => size.Width * size.Height)
                    .LastOrDefault(size => size.Width * size.Height >= targetArea);

                chosen ??= bounded.OrderByDescending(size => size.Width * size.Height).FirstOrDefault();

                if (chosen == null)
                {
                    return (DelayCamSettings.CaptureWidth, DelayCamSettings.CaptureHeight);
                }

                AppLog.Info("Camera",
                    $"Taille de capture retenue : {chosen.Width}x{chosen.Height} " +
                    $"(cible {DelayCamSettings.CaptureWidth}x{DelayCamSettings.CaptureHeight}, " +
                    $"{usable.Count} tailles YUV disponibles)");

                return (chosen.Width, chosen.Height);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Camera",
                    $"Négociation de la taille de capture impossible ({ex.Message}) : " +
                    $"repli sur {DelayCamSettings.CaptureWidth}x{DelayCamSettings.CaptureHeight}");
                return (DelayCamSettings.CaptureWidth, DelayCamSettings.CaptureHeight);
            }
        }

        /// <summary>
        /// Cadence maximale que la taille de capture retenue sait tenir en session normale,
        /// lue via <c>getOutputMinFrameDuration</c>.
        ///
        /// Les plages AE ne suffisent pas : un HAL peut annoncer [15-60] pour un capteur
        /// qui ne tient 60 fps qu'en 720p. Appliquer [60,60] sur une taille qui ne le tient
        /// pas donne une session acceptée… puis zéro image (aperçu violet).
        /// </summary>
        private int ReadMaxFrameRateForCaptureSize()
        {
            try
            {
                if (_captureWidth <= 1 || _captureHeight <= 1) return 0;

                var map = _characteristics?.Get(CameraCharacteristics.ScalerStreamConfigurationMap)
                    as global::Android.Hardware.Camera2.Params.StreamConfigurationMap;

                if (map == null) return 0;

                long minDurationNs = map.GetOutputMinFrameDuration(
                    (int)global::Android.Graphics.ImageFormatType.Yuv420888,
                    new global::Android.Util.Size(_captureWidth, _captureHeight));

                if (minDurationNs <= 0) return 0;

                int fps = (int)Math.Round(1_000_000_000d / minDurationNs);
                fps = Math.Clamp(fps, 1, 480);

                AppLog.Info("Camera",
                    $"Débit de la taille {_captureWidth}x{_captureHeight} : {fps} fps max " +
                    $"(frame minimale {minDurationNs / 1000} µs)");

                return fps;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Camera", $"Durée minimale de frame illisible : {ex.Message}");
                return 0;
            }
        }

        /// <summary>
        /// Taille d'encodage : on garde la résolution de capture si l'encodeur H.264
        /// tient la cadence, sinon on descend par facteurs entiers (1×, 2×, 3× vers
        /// 640×360) pour rester compatible avec la copie YUV décimée.
        /// </summary>
        private (int Width, int Height) ChooseEncodeSize()
        {
            var candidates = new List<(int Width, int Height)> { (_captureWidth, _captureHeight) };

            if (_captureWidth % 2 == 0 && _captureHeight % 2 == 0)
            {
                candidates.Add((_captureWidth / 2, _captureHeight / 2));
            }

            candidates.Add((DelayCamSettings.PreviewWidth, DelayCamSettings.PreviewHeight));

            foreach (var candidate in candidates.Distinct())
            {
                if (candidate.Width < 2 || candidate.Height < 2) continue;

                if (EncoderSupports(candidate.Width, candidate.Height, _requestedFps))
                {
                    AppLog.Info("Encoder",
                        $"Taille d'encodage retenue : {candidate.Width}x{candidate.Height} @ {_requestedFps} fps");
                    return candidate;
                }

                AppLog.Warn("Encoder",
                    $"{candidate.Width}x{candidate.Height} non supporté à {_requestedFps} fps par l'encodeur H.264");
            }

            AppLog.Error("Encoder",
                $"Aucune taille d'encodage ne tient {_requestedFps} fps ; l'encodeur limitera la cadence " +
                "(le ralenti sera moins marqué que demandé)");

            return (_captureWidth, _captureHeight);
        }

        /// <summary>Interroge MediaCodec pour savoir si un encodeur H.264 matériel tient w×h à fps.</summary>
        private static bool EncoderSupports(int width, int height, int fps)
        {
            try
            {
                var list = new MediaCodecList(MediaCodecListKind.AllCodecs);

                foreach (var info in list.GetCodecInfos() ?? [])
                {
                    if (info == null || !info.IsEncoder) continue;

                    // IsSoftwareOnly : API 29
                    if (OperatingSystem.IsAndroidVersionAtLeast(29) && info.IsSoftwareOnly) continue;

                    // GetCapabilitiesForType LÈVE « codec does not support type » pour tout
                    // encodeur qui n'expose pas H.264 (encodeurs audio AAC, HEVC seul…).
                    // Sans ce filtre, l'exception interrompait la boucle et TOUTES les
                    // tailles étaient déclarées « non supportées » à tort.
                    if (info.GetSupportedTypes()?.Any(type =>
                            string.Equals(type, MediaFormat.MimetypeVideoAvc, StringComparison.OrdinalIgnoreCase)) != true)
                    {
                        continue;
                    }

                    try
                    {
                        var capabilities = info.GetCapabilitiesForType(MediaFormat.MimetypeVideoAvc);
                        var video = capabilities?.VideoCapabilities;
                        if (video == null || !video.IsSizeSupported(width, height)) continue;

                        var rates = video.GetSupportedFrameRatesFor(width, height);
                        int maxFps = (rates?.Upper as Java.Lang.Integer)?.IntValue() ?? 0;

                        if (maxFps >= fps) return true;
                    }
                    catch
                    {
                        // Un codec peut refuser l'interrogation : on passe au suivant.
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("Encoder", $"Interrogation des capacités d'encodage impossible : {ex.Message}");
            }

            return false;
        }

        /// <summary>
        /// Journalise ce que le matériel accepte réellement : sans ces informations,
        /// un écran noir ou un ralenti inexistant sont indiagnosticables.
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

                LogHighSpeedCapabilities(characteristics, map);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Camera", $"Lecture des capacités impossible : {ex.Message}");
            }
        }

        /// <summary>
        /// Récupère les configurations haute cadence (120/240 fps) exposées par le
        /// capteur : ce sont les seules utilisables dans une session contrainte.
        /// </summary>
        private void LogHighSpeedCapabilities(
            CameraCharacteristics characteristics,
            global::Android.Hardware.Camera2.Params.StreamConfigurationMap? map)
        {
            _highSpeedConfigs.Clear();
            _highSpeedCapabilitiesRead = false;

            if (map == null)
            {
                AppLog.Warn("Camera", "StreamConfigurationMap indisponible : haute cadence non vérifiable");
                return;
            }

            try
            {
                if (!OperatingSystem.IsAndroidVersionAtLeast(23))
                {
                    AppLog.Warn("Camera", "Haute cadence indisponible avant Android 6 (API 23)");
                    return;
                }

                var sizes = map.GetHighSpeedVideoSizes();
                if (sizes == null || sizes.Length == 0)
                {
                    // Réponse claire du HAL : aucune taille haute cadence.
                    _highSpeedCapabilitiesRead = true;
                    AppLog.Warn("Camera", "Aucune taille haute cadence : 120/240 fps impossible sur cette caméra");
                    return;
                }

                // Les sessions contraintes exigent le niveau FULL (1) ou LEVEL_3 (3) : sur
                // LEGACY (2) et EXTERNAL (4), le HAL annonce parfois des plages haute
                // cadence qu'il ne sait pas servir (aperçu noir). On ne les propose pas.
                int hardwareLevel = (characteristics.Get(CameraCharacteristics.InfoSupportedHardwareLevel)
                    as Java.Lang.Integer)?.IntValue() ?? -1;

                if (hardwareLevel is 2 or 4)
                {
                    _highSpeedCapabilitiesRead = true;
                    AppLog.Warn("Camera",
                        $"Niveau matériel {(hardwareLevel == 2 ? "LEGACY" : "EXTERNAL")} : " +
                        "haute cadence non proposée (sessions contraintes non fiables sur ce niveau)");
                    return;
                }

                foreach (var size in sizes)
                {
                    var ranges = map.GetHighSpeedVideoFpsRangesFor(size);
                    if (ranges == null) continue;

                    foreach (var range in ranges)
                    {
                        int lower = (range.Lower as Java.Lang.Integer)?.IntValue() ?? 0;
                        int upper = (range.Upper as Java.Lang.Integer)?.IntValue() ?? 0;
                        if (upper <= 0) continue;

                        _highSpeedConfigs.Add((size.Width, size.Height, lower, upper));
                        AppLog.Info("Camera",
                            $"Haute cadence : {size.Width}x{size.Height} [{lower}-{upper}] fps");
                    }
                }

                if (_highSpeedConfigs.Count == 0)
                {
                    AppLog.Warn("Camera", "Tailles haute cadence annoncées mais aucune plage de FPS lisible");
                }

                _highSpeedCapabilitiesRead = true;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Camera", $"Lecture des capacités haute cadence impossible : {ex.Message}");
            }

            UpdateMaxSupportedFps();
        }

        /// <summary>
        /// Choisit une plage AE réellement supportée. Forcer une plage absente
        /// (ex. [30,30] ou [240,240]) peut faire échouer la session ou figer le flux.
        /// </summary>
        private void ResolveFpsRange(CameraCharacteristics characteristics)
        {
            _aeFpsRange = null;
            _aeFpsRanges.Clear();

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

                _aeFpsRanges.AddRange(ranges);

                // Plafond réel : min(plage AE annoncée, débit de la taille de capture).
                int aemax = ranges.Max(range => range.Upper);
                int limit = _maxNormalFps > 0 ? Math.Min(aemax, _maxNormalFps) : aemax;

                if (_requestedFps > limit)
                {
                    int wanted = _requestedFps;

                    AppLog.Warn("Camera",
                        $"{wanted} fps demandés mais la session normale plafonne à {limit} fps " +
                        $"(plages AE jusqu'à {aemax} fps, taille {_captureWidth}x{_captureHeight}" +
                        (_maxNormalFps > 0 ? $" limitée à {_maxNormalFps} fps" : string.Empty) +
                        ") → capture à " + limit + " fps");

                    _requestedFps = limit;
                    CaptureFpsAdjusted?.Invoke(this, limit);
                    Raise($"{wanted} fps indisponibles : capture à {limit} fps");
                }

                if (_aeRangeSuppressed)
                {
                    // Une plage AE imposée a déjà donné une session muette : on laisse le
                    // HAL choisir la cadence plutôt que de reproduire le même échec.
                    _aeFpsRange = null;

                    AppLog.Warn("Camera",
                        "Plage AE volontairement non imposée (échec de flux précédent) : " +
                        "le HAL choisit lui-même la cadence");

                    UpdateMaxSupportedFps();
                    return;
                }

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
                    // Repli : la plage la plus élevée **sous le plafond réel**. Prendre
                    // aveuglément la plus élevée annoncée était la cause d'un flux muet
                    // (ex. [60,60] imposé à une taille qui ne tient que 30 fps).
                    var fallback = ranges
                        .Where(range => range.Upper <= limit)
                        .OrderByDescending(range => range.Upper)
                        .ThenByDescending(range => range.Lower)
                        .FirstOrDefault();

                    if (fallback.Upper <= 0)
                    {
                        fallback = ranges.OrderBy(range => range.Upper).First();
                    }

                    if (fallback.Upper > 0)
                    {
                        _aeFpsRange = fallback;
                        AppLog.Warn("Camera",
                            $"Aucune plage AE ne contient exactement {_requestedFps} fps → repli sur " +
                            $"[{fallback.Lower}-{fallback.Upper}] (plafond {limit} fps)");
                    }
                    else
                    {
                        AppLog.Warn("Camera", "Aucune plage AE exploitable : réglage FPS ignoré");
                    }
                }
            }
            catch (Exception ex)
            {
                _aeFpsRange = null;
                AppLog.Warn("Camera", $"Analyse des plages AE impossible : {ex.Message}");
            }

            UpdateMaxSupportedFps();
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
            _previewRequestBuilder = null;
            _highSpeedRequestBuilder = null;

            try { _device?.Close(); } catch { }
            _device = null;

            try { _imageReader?.Close(); } catch { }
            _imageReader = null;

            try { _probeTexture?.Release(); } catch { }
            _probeTexture = null;

            try { _probeEncoder?.Release(); } catch { }
            _probeEncoder = null;

            try { _surface?.Release(); } catch { }
            _surface = null;

            try { _previewSurface?.Release(); } catch { }
            _previewSurface = null;

            // La SurfaceTexture d'aperçu haute cadence appartient au rendu OpenGL : elle
            // doit survivre aux recréations de session, on ne la libère donc pas ici.
            _hsPreviewSurface = null;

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
            _measuredFps = 0;

            Stats.SetRingCount(0);
            AppLog.Info("Camera", $"Caméra libérée ({reason}) — intention de démarrage conservée : {_shouldBeRunning}");
        }

        /// <summary>
        /// Choisit la caméra en fonction de la cadence demandée.
        ///
        /// Sur beaucoup d'appareils (dont le HONOR de test), la caméra frontale
        /// n'expose **aucune** configuration haute cadence : seules les caméras
        /// arrière savent produire 120/240 fps. On sélectionne donc :
        ///  - ≤ 30 fps  → caméra frontale en priorité (usage selfie) ;
        ///  - > 30 fps  → caméra capable de la cadence demandée (frontale si elle
        ///                l'expose, sinon arrière).
        /// </summary>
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

            if (!_inventoryLogged)
            {
                _inventoryLogged = true;
                CameraDiagnostics.LogInventory(manager);
            }

            var candidates = new List<(string Id, CameraCharacteristics Characteristics, bool IsFront, bool SupportsFps)>();

            foreach (var id in ids)
            {
                var candidate = manager.GetCameraCharacteristics(id);
                if (candidate == null) continue;

                var facing = (candidate.Get(CameraCharacteristics.LensFacing) as Java.Lang.Integer)?.IntValue();
                bool isFront = facing == (int)LensFacing.Front;
                bool supportsFps = EnableHighSpeedCapture
                    && _requestedFps > 30
                    && SupportsHighSpeed(candidate, _requestedFps);

                candidates.Add((id, candidate, isFront, supportsFps));

                AppLog.Debug("Camera",
                    $"Caméra {id} : {(isFront ? "frontale" : "arrière")}" +
                    (_requestedFps > 30
                        ? supportsFps
                            ? $" — haute cadence {_requestedFps} fps disponible"
                            : $" — pas de haute cadence à {_requestedFps} fps"
                        : string.Empty));
            }

            if (candidates.Count == 0)
            {
                Raise("Aucune caméra exploitable");
                return false;
            }

            // La cadence demandée ne pilote PLUS le choix de la caméra : elle est ramenée
            // à ce que la caméra retenue sait tenir (bascule signalée à l'utilisateur).
            // Choisir une autre caméra « parce qu'elle ferait du 240 » surprenait : on se
            // retrouvait en frontale sans l'avoir demandé.
            if (_requestedFps > 30)
            {
                var capable = candidates.Where(c => c.SupportsFps).ToList();

                AppLog.Info("Camera",
                    capable.Count > 0
                        ? $"Caméras capables de {_requestedFps} fps : " +
                          string.Join(", ", capable.Select(c => c.Id))
                        : $"Aucune caméra ne peut tenir {_requestedFps} fps : la cadence sera " +
                          "ramenée au maximum tenable");
            }

            var ordered = candidates.OrderByDescending(c => c.IsFront).ToList();

            // Choix manuel de l'utilisateur (bouton de bascule) : prioritaire s'il reste valide.
            if (_preferredCameraId != null)
            {
                int preferredIndex = ordered.FindIndex(c => c.Id == _preferredCameraId);

                if (preferredIndex >= 0)
                {
                    ordered.Insert(0, ordered[preferredIndex]);
                    ordered.RemoveAt(preferredIndex + 1);
                    AppLog.Info("Camera", $"Caméra {_preferredCameraId} imposée par l'utilisateur");
                }
                else
                {
                    AppLog.Warn("Camera",
                        $"Caméra {_preferredCameraId} indisponible à {_requestedFps} fps : sélection automatique");
                    _preferredCameraId = null;
                }
            }

            var chosen = ordered[0];

            cameraId = chosen.Id;
            characteristics = chosen.Characteristics;
            IsFrontFacing = chosen.IsFront;

            bool cameraChanged = _cameraId != chosen.Id;
            _cameraId = chosen.Id;

            if (cameraChanged)
            {
                // Les capacités sont propres à chaque capteur : on repart de zéro avant
                // de les reprober (sinon la frontale hériterait du 240 fps de la dorsale).
                MaxSupportedFps = 0;
                _aeFpsRanges.Clear();
                _highSpeedConfigs.Clear();

                // La cadence avait pu être ramenée sur la caméra précédente (30 sur la
                // frontale) : on retente l'intention de l'utilisateur sur celle-ci, sinon
                // la dorsale ne serait jamais tentée en 120/240 fps.
                _requestedFps = Math.Clamp(DesiredCaptureFps, 15, 240);
                _highSpeedUnsupported = false;
                _aeRangeSuppressed = false;
                _aeRangeRetryDone = false;
                _maxNormalFps = 0;
            }

            var orientation = characteristics.Get(CameraCharacteristics.SensorOrientation) as Java.Lang.Integer;
            SensorOrientation = orientation?.IntValue() ?? 90;
            _characteristics = characteristics;

            // Zoom : plage propre au capteur retenu (et remise à 1× en cas de changement).
            ReadZoomCapabilities(characteristics, cameraChanged);

            AppLog.Info("Camera",
                $"Caméra retenue : id={cameraId}, " +
                $"face={(IsFrontFacing ? "frontale" : "arrière")}, " +
                $"orientation capteur={SensorOrientation}° (correction d'aperçu {PreviewRotationOffset}°)");

            // Identité complète de l'objectif (capteurs physiques, focales, niveaux).
            CameraDiagnostics.LogLensIdentity(
                manager,
                cameraId,
                characteristics,
                cameraChanged ? "changement de caméra" : "ouverture");

            if (cameraChanged)
            {
                CameraChanged?.Invoke(this, EventArgs.Empty);
            }

            return true;
        }

        /// <summary>Relit les capacités de zoom du capteur retenu et recadre le facteur courant.</summary>
        private void ReadZoomCapabilities(CameraCharacteristics characteristics, bool cameraChanged)
        {
            _useZoomRatio = false;
            _minZoom = 1f;
            _maxZoom = 1f;
            _activeArraySize = null;

            try
            {
                _activeArraySize = characteristics.Get(CameraCharacteristics.SensorInfoActiveArraySize)
                    as global::Android.Util.Size;

                if (OperatingSystem.IsAndroidVersionAtLeast(30))
                {
                    var range = characteristics.Get(CameraCharacteristics.ControlZoomRatioRange)
                        as global::Android.Util.Range;

                    if (range?.Lower is Java.Lang.Float lower && range.Upper is Java.Lang.Float upper)
                    {
                        _useZoomRatio = true;
                        _minZoom = Math.Max(0.1f, lower.FloatValue());
                        _maxZoom = Math.Max(_minZoom, upper.FloatValue());
                    }
                }

                if (!_useZoomRatio)
                {
                    var max = characteristics.Get(CameraCharacteristics.ScalerAvailableMaxDigitalZoom)
                        as Java.Lang.Float;
                    _maxZoom = Math.Max(1f, max?.FloatValue() ?? 1f);
                }

                AppLog.Info("Camera",
                    $"Zoom : plage {_minZoom:0.0}-{_maxZoom:0.0}× " +
                    (_useZoomRatio ? "(zoomRatio, caméra logique)" : "(recadrage capteur)"));

                if (_activeArraySize != null)
                {
                    LogHub.Camera.Info(
                        $"Recadrage possible : matrice active {_activeArraySize.Width}x{_activeArraySize.Height} " +
                        $"(zoom numérique max {_maxZoom:0.0}×)");
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("Camera", $"Capacités de zoom illisibles : {ex.Message}");
            }

            if (cameraChanged) _zoomRatio = 1f;

            _sensorMinZoom = _minZoom;
            _sensorMaxZoom = _maxZoom;

            _zoomRatio = Math.Clamp(_zoomRatio, _minZoom, Math.Max(_minZoom, _maxZoom));
        }

        /// <summary>Applique le zoom courant à une requête de capture.</summary>
        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(
            "Interoperability",
            "CA1416:Validate platform compatibility",
            Justification = "Le zoomRatio est uniquement utilisé sous les gardes Android 11/API 30 dans cette méthode.")]
        private void ApplyZoom(CaptureRequest.Builder request)
        {
            try
            {
                if (_zoomRatio <= 1.001f && _minZoom >= 1f) return;

                // ControlZoomRatio n'existe qu'à partir d'Android 11 (API 30) : `_useZoomRatio`
                // n'est armé que sous cette garde (voir ReadZoomCapabilities), mais l'analyse
                // de compatibilité (CA1416) ne raisonne pas sur un champ — la garde doit donc
                // être répétée ici. Sous API 30, l'absence du zoomRatio fait retomber sur le
                // recadrage capteur ci-dessous, comme sur une caméra sans caméra logique.
                if (_useZoomRatio && OperatingSystem.IsAndroidVersionAtLeast(30))
                {
#pragma warning disable CA1416 // CaptureRequest.ControlZoomRatio est garanti API 30+ par la garde ci-dessus.
                    request.Set(CaptureRequest.ControlZoomRatio!, Java.Lang.Float.ValueOf(_zoomRatio));
#pragma warning restore CA1416
                    return;
                }

                var size = _activeArraySize;
                if (size == null || size.Width <= 0 || size.Height <= 0) return;

                float width = size.Width / _zoomRatio;
                float height = size.Height / _zoomRatio;
                int centerX = size.Width / 2;
                int centerY = size.Height / 2;

                var crop = new global::Android.Graphics.Rect(
                    (int)(centerX - (width / 2)),
                    (int)(centerY - (height / 2)),
                    (int)(centerX + (width / 2)),
                    (int)(centerY + (height / 2)));

                request.Set(CaptureRequest.ScalerCropRegion!, crop);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Camera", $"Application du zoom impossible : {ex.Message}");
            }
        }

        /// <summary>La caméra expose-t-elle une configuration haute cadence couvrant fps ?</summary>
        private static bool SupportsHighSpeed(CameraCharacteristics characteristics, int fps)
        {
            try
            {
                if (!OperatingSystem.IsAndroidVersionAtLeast(23)) return false;

                var map = characteristics.Get(CameraCharacteristics.ScalerStreamConfigurationMap)
                    as global::Android.Hardware.Camera2.Params.StreamConfigurationMap;

                var sizes = map?.GetHighSpeedVideoSizes();
                if (sizes == null) return false;

                foreach (var size in sizes)
                {
                    var ranges = map!.GetHighSpeedVideoFpsRangesFor(size);
                    if (ranges == null) continue;

                    foreach (var range in ranges)
                    {
                        int lower = (range.Lower as Java.Lang.Integer)?.IntValue() ?? 0;
                        int upper = (range.Upper as Java.Lang.Integer)?.IntValue() ?? 0;

                        if (lower <= fps && upper >= fps) return true;
                    }
                }
            }
            catch { }

            return false;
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

            LogHub.Camera.Error(
                $"{message} (code {error}) — cause probable : {CameraDiagnostics.DescribeCameraError(error)}. " +
                $"Caméra {_cameraId ?? "?"}, face {(IsFrontFacing ? "frontale" : "arrière")}, " +
                $"mode {(_highSpeed ? "haute cadence" : "normal")}");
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

                if (_highSpeed)
                {
                    if (!OperatingSystem.IsAndroidVersionAtLeast(23))
                    {
                        AppLog.Error("Camera", "Session haute cadence indisponible avant Android 6 (API 23)");
                        return;
                    }

                    AppLog.Info("Camera",
                        $"Création d'une session CONTRAINTE haute cadence ({_captureWidth}x{_captureHeight})");

#pragma warning disable CA1422 // API 30+ : SessionConfiguration(SessionType.HighSpeed), non géré par tous les HAL
                    var highSpeedSurfaces = new List<AndroidSurface>();
                    if (_hsPreviewSurface != null) highSpeedSurfaces.Add(_hsPreviewSurface);
                    if (_probeEncoder?.InputSurface != null) highSpeedSurfaces.Add(_probeEncoder.InputSurface);
                    if (highSpeedSurfaces.Count == 0 && surface != null) highSpeedSurfaces.Add(surface);

                    AppLog.Info("Camera",
                        $"Surfaces de la session contrainte : {highSpeedSurfaces.Count} " +
                        $"(aperçu{(_probeEncoder?.InputSurface != null ? " + encodeur" : string.Empty)})");

                    device.CreateConstrainedHighSpeedCaptureSession(highSpeedSurfaces, callback, _cameraHandler);
#pragma warning restore CA1422
                    return;
                }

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
                FallbackFromHighSpeed("création de session impossible");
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
            if (_highSpeed)
            {
                // La session contrainte a été refusée (taille de surface hors liste, HAL
                // restrictif…) : on revient en mode normal plutôt que de laisser un
                // aperçu cassé et une erreur permanente.
                FallbackFromHighSpeed("session contrainte refusée");
                return;
            }

            AppLog.Error("Camera",
                "Configuration de la session refusée (combinaison de sorties non supportée ?) " +
                "→ aucun flux ne sera délivré (écran noir)");
            Raise("Configuration session caméra refusée");
            _running = false;
        }

        /// <summary>
        /// Abandonne la haute cadence et repart en capture normale : évite l'aperçu figé ou
        /// coloré (SurfaceTexture jamais alimentée) qui suivait un refus de session.
        /// </summary>
        private void FallbackFromHighSpeed(string reason, bool capabilityIssue = true)
        {
            if (!_highSpeed) return;

            // Refus / échec de la session contrainte : c'est un aveu du HAL, on comptabilise
            // l'échec (2 consécutifs → cadence retirée 24 h). Un repli **thermique** n'est
            // pas un défaut de capacité : il ne compte pas.
            if (capabilityIssue)
            {
                NoteHighSpeedFailure(_requestedFps, CurrentHighSpeedCameraId);
            }

            _highSpeed = false;
            _highSpeedUnsupported = true;

            try { _probeEncoder?.Release(); } catch { }
            _probeEncoder = null;
            _hsPreviewSurface = null;

            AppLog.Warn("Camera",
                $"Haute cadence abandonnée ({reason}) → reprise en mode normal " +
                $"(cadence réelle ≤ 30 fps, ralenti obtenu à l'encodage)");

            // La cadence affichée revient à celle réellement captée, sans retirer la cadence
            // haute du sélecteur (sauf si elle vient d'être bloquée).
            UpdateMaxSupportedFps();
            SyncRequestedFpsToNormal();

            MainThread.BeginInvokeOnMainThread(() =>
            {
                ReportStatus($"{_requestedFps} fps indisponible sur cette caméra : mode normal rétabli");
                StopCore(reason);
                StartCore();
            });
        }

        private void StartRepeating()
        {
            var device = _device;
            var session = _session;
            var surface = _surface;
            if (device == null || session == null || surface == null) return;

            try
            {
                if (_highSpeed)
                {
                    StartHighSpeedRepeating(device, session, surface);
                    return;
                }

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

                ApplyZoom(request);

                // On conserve le builder : le zoom réémettra cette même requête au lieu
                // d'en reconstruire une (AE/AF compris) à chaque mouvement de doigt.
                _previewRequestBuilder = request;

                // Le callback alimente le journal caméra (erreurs du HAL, objectif actif,
                // état AE/AF) : sans lui, un échec de capture restait totalement muet.
                session.SetRepeatingRequest(request.Build()!, _captureCallback, _cameraHandler);

                AppLog.Info("Camera",
                    "Capture continue démarrée" +
                    (_aeFpsRange is { } applied ? $" (AE [{applied.Lower}-{applied.Upper}])" : " (AE par défaut)"));

                // Référence de diagnostic : tous les réglages réellement envoyés au HAL.
                CameraDiagnostics.LogRequestSettings(request, "Réglages de la requête d'aperçu");
            }
            catch (Exception ex)
            {
                AppLog.Error("Camera", "Échec de la capture continue", ex);
                Raise($"Erreur capture continue : {ex.Message}");
            }
        }

        /// <summary>
        /// Lance le flux haute cadence. Une session contrainte exige :
        /// - un template RECORD ;
        /// - une plage AE correspondant exactement à une plage haute cadence ;
        /// - la stabilisation vidéo désactivée ;
        /// - un envoi par <c>setRepeatingBurst</c> (jamais setRepeatingRequest).
        /// </summary>
        private void StartHighSpeedRepeating(CameraDevice device, CameraCaptureSession session, AndroidSurface surface)
        {
            try
            {
                if (session is not CameraConstrainedHighSpeedCaptureSession highSpeedSession)
                {
                    AppLog.Error("Camera", "La session n'est pas une session contrainte : haute cadence impossible");
                    Raise("Session haute cadence indisponible");
                    return;
                }

                var request = device.CreateCaptureRequest(CameraTemplate.Record);
                if (request == null)
                {
                    AppLog.Error("Camera", "CreateCaptureRequest(RECORD) a renvoyé null");
                    return;
                }

                if (_hsPreviewSurface != null)
                {
                    request.AddTarget(_hsPreviewSurface);
                }

                if (_probeEncoder?.InputSurface != null)
                {
                    request.AddTarget(_probeEncoder.InputSurface);
                }

                if (_hsPreviewSurface == null && _probeEncoder?.InputSurface == null)
                {
                    request.AddTarget(surface);
                }

                (int Lower, int Upper) range = _highSpeedFpsRange ?? (_requestedFps, _requestedFps);

                request.Set(
                    CaptureRequest.ControlAeTargetFpsRange!,
                    new global::Android.Util.Range(
                        Java.Lang.Integer.ValueOf(range.Lower),
                        Java.Lang.Integer.ValueOf(range.Upper)));

                request.Set(
                    CaptureRequest.ControlVideoStabilizationMode!,
                    Java.Lang.Integer.ValueOf((int)ControlVideoStabilizationMode.Off));

                // Même référence de diagnostic que pour l'aperçu : ce qui part réellement
                // dans la session contrainte (plage AE exacte, stabilisation désactivée).
                CameraDiagnostics.LogRequestSettings(request, "Réglages de la requête haute cadence");

#pragma warning disable CA1416 // API 23 : garanti par la session contrainte
                var burst = highSpeedSession.CreateHighSpeedRequestList(request.Build()!);
#pragma warning restore CA1416

                AppLog.Info("Probe",
                    $"createHighSpeedRequestList → {burst?.Count ?? 0} requête(s) " +
                    $"(surface encodeur : {(_probeEncoder?.InputSurface != null ? "oui" : "non")})");

                if (burst == null || burst.Count == 0)
                {
                    AppLog.Error("Probe",
                        "Le HAL refuse la rafale haute cadence même avec une surface d'encodeur");
                    OnHighSpeedUnsupported("liste de requêtes vide (HAL)");
                    return;
                }

                // Requête conservée : le zoom reconstruira la rafale avec le nouveau facteur.
                _highSpeedRequestBuilder = request;

                // Le callback alimente le journal (état AE/AF, ISO, exposition réels) : en
                // haute cadence, c'est lui qui explique une image sombre (exposition bornée
                // par la durée de frame).
                highSpeedSession.SetRepeatingBurst(burst, _captureCallback, _cameraHandler);

                AppLog.Info("Camera",
                    $"Capture HAUTE CADENCE démarrée : {_captureWidth}x{_captureHeight}, " +
                    $"AE [{range.Lower}-{range.Upper}], {burst?.Count ?? 0} requête(s) par rafale");
            }
            catch (Exception ex)
            {
                AppLog.Error("Camera", "Échec du démarrage de la capture haute cadence", ex);
                OnHighSpeedUnsupported(ex.Message);
            }
        }

        /// <summary>
        /// Le HAL refuse la session contrainte (fréquent : implémentations constructeur
        /// qui exigent leur propre chemin « slow motion »). On repasse en mode normal
        /// une seule fois pour ne pas boucler sur des redémarrages.
        /// </summary>
        private void OnHighSpeedUnsupported(string reason)
        {
            if (_highSpeedUnsupported) return;

            // Le HAL refuse la session contrainte pour la cadence demandée : échec
            // comptabilisé (2 consécutifs → cadence retirée 24 h sur cette caméra).
            NoteHighSpeedFailure(_requestedFps, CurrentHighSpeedCameraId);

            _highSpeedUnsupported = true;

            AppLog.Error("Camera",
                $"120/240 fps indisponible sur cet appareil ({reason}) → capture en mode normal. " +
                "Le ralenti temps réel n'est pas accessible via Camera2 sur ce modèle.");

            UpdateMaxSupportedFps();
            SyncRequestedFpsToNormal();

            Raise($"{_requestedFps} fps indisponibles sur cette caméra");

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!_shouldBeRunning) return;
                StopCore("haute cadence refusée");
                StartCore();
            });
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
            _measuredFps = fps;

            // Journalisé uniquement : le heartbeat porte déjà les compteurs détaillés,
            // et la ligne de statut de l'UI ne doit pas clignoter toutes les 2 s.
            if (AppLog.IsDebugEnabled)
            {
                AppLog.Debug("Camera", $"capture réelle={fps:F1} fps, buffer={_ring.Count} frames");
            }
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

            // Tampon de lecture « plan entier » (aperçu ET encodage) : un seul accès JNI
            // par plan au lieu d'un par ligne, qui verrouillait le buffer graphique et
            // coûtait jusqu'à 775 ms par frame 720p.
            int planeScratchNeeded = _captureWidth * _captureHeight * 2;
            if (_planeScratch.Length < planeScratchNeeded)
            {
                _planeScratch = new byte[planeScratchNeeded];
            }

            try
            {
                if (_highSpeed)
                {
                    // Image PRIVATE : rien à convertir, on la libère (le finally s'en
                    // charge). Sert uniquement de cible d'aperçu exigée par le HAL et
                    // de témoin de vie du flux.
                    Interlocked.Exchange(
                        ref _lastFrameAtNs,
                        global::Android.OS.SystemClock.ElapsedRealtimeNanos());
                    return;
                }
                // Timestamp capteur : nanosecondes monotones (SENSOR_TIMESTAMP).
                long timestampNs = image.Timestamp;
                if (timestampNs <= 0)
                {
                    timestampNs = global::Android.OS.SystemClock.ElapsedRealtimeNanos();
                }

                _framesReceived++;
                Stats.Captured();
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
                            _planeScratch))
                    {
                        _ring.Publish(_previewScratch, timestampNs);
                        Interlocked.Exchange(
                            ref _lastFrameAtNs,
                            global::Android.OS.SystemClock.ElapsedRealtimeNanos());
                        _lastStoredNs = timestampNs;
                        Stats.Stored();
                        Stats.SetRingCount(_ring.Count);

                        if (!_previewStarted)
                        {
                            _previewStarted = true;
                            _reopenAttempts = 0;
                            _renderFreezeRecoveryDone = false;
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

                // 2) Enregistrement : frame à la taille d'encodage choisie, seulement si
                //    un buffer du pool est libre (sinon on compte la frame comme perdue).
                var encoder = _encoder;
                if (encoder != null && encoder.IsRunning)
                {
                    if (encoder.TryRentBuffer(out var buffer) && buffer != null)
                    {
                        long copyStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();

                        bool copied = _encodeWidth == _captureWidth && _encodeHeight == _captureHeight
                            ? YuvFrameCopy.CopyToI420(image, buffer, _planeScratch)
                            : YuvFrameCopy.DownscaleToI420(image, _encodeWidth, _encodeHeight, buffer, _rowScratch);

                        // Mesure du coût réel : si cette copie dépasse quelques ms, elle
                        // bloque le thread de capture (le HAL cesse alors de livrer des
                        // frames → aperçu figé pendant l'enregistrement).
                        double copyMs = (System.Diagnostics.Stopwatch.GetTimestamp() - copyStartTicks)
                                        * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                        if (_recordCopyLogs < 12 || copyMs > 25)
                        {
                            _recordCopyLogs++;
                            AppLog.Debug("Capture",
                                $"copie encodage {_encodeWidth}x{_encodeHeight} : {copyMs:0.0} ms " +
                                $"(image {_captureWidth}x{_captureHeight})");
                        }

                        if (copied)
                        {
                            encoder.Submit(buffer, timestampNs);
                            Stats.Encoded();
                        }
                        else
                        {
                            encoder.ReturnBuffer(buffer);
                            Stats.EncodeDropped();

                            // Ne jamais échouer en silence : une copie KO = enregistrement
                            // sans image (fichier supprimé → « échec de l'enregistrement »).
                            if (_encodeCopyLogs++ < 5)
                            {
                                AppLog.Error("Capture",
                                    "Copie d'encodage impossible (frame jetée). Détail : " +
                                    YuvFrameCopy.Describe(image));
                            }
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
                LogHub.Camera.Error(
                    $"Exception pendant le traitement d'une frame (thread caméra, mode " +
                    $"{(_highSpeed ? "haute cadence" : "normal")})", ex);
                Raise($"Erreur capture : {ex.Message}");
            }
            finally
            {
                try { image.Close(); } catch { }
            }
        }

        public bool StartRecording()
        {
            if (_isHighSpeedRecording || _encoder?.IsRunning == true) return true;

            if (_device == null)
            {
                Raise("Caméra non démarrée");
                return false;
            }

            // --- Haute cadence : l'encodeur est déjà alimenté par la caméra via sa
            //     Surface ; il ne reste qu'à démarrer l'écriture du fichier. ---
            if (_highSpeed)
            {
                var highSpeedEncoder = _probeEncoder;
                if (highSpeedEncoder == null || !highSpeedEncoder.IsRunning)
                {
                    Raise("Encodeur haute cadence indisponible");
                    return false;
                }

                if (!OperatingSystem.IsAndroidVersionAtLeast(26))
                {
                    Raise("Enregistrement haute cadence impossible avant Android 8 (API 26)");
                    return false;
                }

                int slowPlaybackFps = Math.Min(30, _requestedFps);

                if (!highSpeedEncoder.StartRecording(slowPlaybackFps)) return false;

                _isHighSpeedRecording = true;

                AppLog.Info("Encoder",
                    $"Enregistrement HAUTE CADENCE : {_captureWidth}x{_captureHeight} @ {_requestedFps} fps " +
                    $"→ lecture {slowPlaybackFps} fps (ralenti ×{(double)_requestedFps / slowPlaybackFps:0.#})");

                return true;
            }

            StopRecordingInternal();

            // Ralenti = cadence souhaitée / cadence réellement captée (240 souhaités sur
            // 30 fps réels → ×8). Le fichier reste à 30 fps : chaque image est écrite
            // plusieurs fois, ce qui donne un ralenti FLUIDE au lieu d'un fichier à 5 fps.
            int desiredFps = Math.Max(30, DesiredCaptureFps);
            double captureRate = _measuredFps > 1 ? _measuredFps : Math.Min(_requestedFps, 30);
            captureRate = Math.Clamp(captureRate, 10, 60);

            double slowFactor = Math.Max(1.0, desiredFps / captureRate);
            int repeat = Math.Clamp((int)Math.Round(slowFactor), 1, 16);
            const int playbackFps = 30;

            var (encodeWidth, encodeHeight) = ChooseEncodeSize();
            _encodeWidth = encodeWidth;
            _encodeHeight = encodeHeight;

            AppLog.Info("Encoder",
                $"Enregistrement : capture {_captureWidth}x{_captureHeight} à {captureRate:0.#} fps réels " +
                $"({_requestedFps} fps tenables, {desiredFps} fps souhaités) → fichier " +
                $"{encodeWidth}x{encodeHeight} à {playbackFps} fps, chaque image écrite {repeat}× " +
                $"(ralenti ×{repeat})");

            var encoder = new VideoEncoder(
                _context,
                encodeWidth,
                encodeHeight,
                // Nom du fichier et messages : on garde la cadence SOUHAITÉE (240),
                // c'est elle que l'utilisateur reconnaît (le fichier est ralenti ×N).
                desiredFps,
                playbackFps,
                // Le fichier doit être orienté comme l'aperçu corrigé (sinon la vidéo
                // apparaît couchée/inversée dans la galerie).
                (SensorOrientation + PreviewRotationOffset) % 360,
                repeat);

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
            if (_isHighSpeedRecording)
            {
                _isHighSpeedRecording = false;

                var highSpeedEncoder = _probeEncoder;
                // StopRecording() attend la fin du drain (jusqu'à 6 s) : hors du thread UI,
                // sinon l'écran se fige après chaque arrêt d'enregistrement.
                string? slowPath = null;
                if (highSpeedEncoder != null)
                {
                    slowPath = await Task.Run(() => StopHighSpeedRecording(highSpeedEncoder));
                }

                // Une vidéo réellement écrite en haute cadence est la **preuve** que le mode
                // fonctionne : la cadence est marquée confirmée (elle ne sera plus jamais
                // retirée du sélecteur sur cette caméra).
                if (slowPath != null)
                {
                    ReportHighSpeedConfirmed();
                }

                AppLog.Info("Encoder",
                    slowPath != null ? $"Ralenti haute cadence écrit : {slowPath}" : "Aucun ralenti produit");
                return slowPath;
            }

            var encoder = _encoder;
            if (encoder == null) return null;

            string? path = await encoder.StopAsync();
            encoder.Dispose();
            _encoder = null;
            return path;
        }

        private static string? StopHighSpeedRecording(HighSpeedSurfaceEncoder encoder)
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(26)) return null;
            return encoder.StopRecording();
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

        // ------------------------------------------------ retour du capteur (journal)

        /// <summary>
        /// Appelé à chaque résultat de capture (thread caméra). Coût maîtrisé : on ne lit
        /// que quelques entiers, et l'on n'écrit qu'au changement d'objectif physique ou
        /// à la cadence de la pulsation périodique.
        /// </summary>
        internal void OnCaptureProbe(CaptureResult? result)
        {
            if (result == null) return;

            CameraDiagnostics.ReadSnapshot(result, _probe);

            string? physicalId = _probe.PhysicalId;
            if (!string.IsNullOrEmpty(physicalId) && physicalId != _activePhysicalId)
            {
                _activePhysicalId = physicalId;
                LogHub.Camera.Info(
                    $"Objectif physique actif : {physicalId} (facteur demandé {_zoomRatio:0.0}×) — " +
                    "le HAL a changé d'objectif");
            }

            if (CameraDiagnostics.Log.IsDebugEnabled && ++_probeTicks % 60 == 0)
            {
                CameraDiagnostics.LogResultSnapshot(result, "résultat capteur");
            }
        }

        /// <summary>Une requête de capture a été rejetée par le HAL (jamais silencieux).</summary>
        internal void OnCaptureRejected(CaptureFailure? failure)
        {
            int count = ++_captureFailedCount;
            if (count > 5 && count % 30 != 0) return;

            LogHub.Camera.Error(
                $"Requête de capture rejetée (#{count}) : " +
                (failure != null
                    ? CameraDiagnostics.DescribeCaptureFailure(failure)
                    : "aucun détail fourni par le HAL"));
        }

        /// <summary>Image perdue : le HAL n'a pas trouvé de buffer libre (saturation).</summary>
        internal void OnCaptureBufferLost(long frameNumber)
        {
            int count = ++_bufferLostCount;
            if (count > 5 && count % 30 != 0) return;

            LogHub.Camera.Warn(
                $"Image perdue côté HAL (#{count}, image {frameNumber}) : aucun buffer disponible " +
                "→ thread caméra saturé ou ImageReader trop court");
        }

        /// <summary>Séquence avortée : le HAL a interrompu les requêtes (souvent avant une erreur).</summary>
        internal void OnCaptureSequenceAborted(int sequenceId)
        {
            LogHub.Camera.Warn(
                $"Séquence de capture {sequenceId} avortée par le HAL (session interrompue)");
        }

        private sealed class FrameListener(CameraEngine engine)
            : Java.Lang.Object, ImageReader.IOnImageAvailableListener
        {
            public void OnImageAvailable(ImageReader? reader)
            {
                if (reader != null) engine.OnImageAvailable(reader);
            }
        }

        /// <summary>Sonde : compte les frames reçues par la SurfaceTexture en haute cadence.</summary>
        private void OnProbeFrame()
        {
            Interlocked.Increment(ref _probeFrames);
            Interlocked.Exchange(
                ref _lastFrameAtNs,
                global::Android.OS.SystemClock.ElapsedRealtimeNanos());
        }

        private sealed class ProbeListener(CameraEngine engine)
            : Java.Lang.Object, global::Android.Graphics.SurfaceTexture.IOnFrameAvailableListener
        {
            public void OnFrameAvailable(global::Android.Graphics.SurfaceTexture? surfaceTexture)
                => engine.OnProbeFrame();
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

        /// <summary>
        /// Retour du HAL sur chaque requête : c'est ici que se voient les échecs silencieux
        /// (requête rejetée, image perdue, séquence avortée) et le changement d'objectif.
        /// </summary>
        private sealed class CaptureProbeCallback(CameraEngine engine) : CameraCaptureSession.CaptureCallback
        {
            public override void OnCaptureCompleted(
                CameraCaptureSession? session,
                CaptureRequest? request,
                TotalCaptureResult? result) => engine.OnCaptureProbe(result);

            public override void OnCaptureFailed(
                CameraCaptureSession? session,
                CaptureRequest? request,
                CaptureFailure? failure) => engine.OnCaptureRejected(failure);

            public override void OnCaptureBufferLost(
                CameraCaptureSession? session,
                CaptureRequest? request,
                AndroidSurface? surface,
                long frameNumber) => engine.OnCaptureBufferLost(frameNumber);

            public override void OnCaptureSequenceAborted(
                CameraCaptureSession? session,
                int sequenceId) => engine.OnCaptureSequenceAborted(sequenceId);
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
