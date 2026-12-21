using Delay_Cam.Services;

#if ANDROID
using AndroidX.Core.View;
#elif IOS || MACCATALYST
using UIKit;
#endif

namespace Delay_Cam.Views
{
    /// <summary>
    /// Page principale. Toute la partie image (capture, buffer de délai, rendu,
    /// encodage) est déléguée à <see cref="Controls.DelayedCameraView"/> : cette page
    /// ne gère que l'interface (délai, mode direct/différé, enregistrement).
    /// </summary>
    public partial class CameraPage : ContentPage
    {
        private bool _isRunning;
        private int _delayedModeGeneration;

        private float _pinchBaseZoom = 1f;
        private float _pinchAccumulated = 1f;
        private float _panBaseZoom = 1f;
        private float _lastZoomSent = 1f;
        private DateTime _lastZoomSentAt = DateTime.MinValue;
        private int _lastFeedbackStep = int.MinValue;
#if IOS || MACCATALYST
        private readonly UISelectionFeedbackGenerator _zoomSelectionFeedback = new();
#endif
        private int _delaySeconds = 5;
        private int _previousDelay = 5;

        private DateTime _startTime;
        private System.Threading.Timer? _timer;

        private DateTime _bufferStartTime;
        private bool _isBufferFilling;

        private System.Threading.Timer? _statusClearTimer;

        private bool _isRecording;
        private int _selectedFps = 30;
        private DateTime _recordingStartTime;
        private System.Threading.Timer? _recordingTimer;
        private System.Threading.Timer? _fpsNoticeTimer;

        private TaskCompletionSource<bool>? _previewReadyTcs;
        private TaskCompletionSource<bool>? _recordingSavedPopupTcs;

        public CameraPage()
        {
            InitializeComponent();
            LogService.Info("CameraPage", "Page caméra initialisée");
            LogService.Info("App", $"GalliDelay Cam {AppInfo.Current.VersionString} (versionCode {AppInfo.Current.BuildString})");

            // Version affichée en petit sous le titre (une seule source de vérité :
            // Directory.Build.props → ApplicationDisplayVersion).
            VersionLabel.Text = $"v{AppInfo.Current.VersionString}";

            FpsPicker.SelectedIndex = 0; // 30 fps par défaut

            // StatusChanged est déjà relié depuis le XAML ; PreviewReady ne l'est pas.
            CameraView.PreviewReady += OnCameraPreviewReady;
            CameraView.CameraCapabilitiesChanged += OnCameraCapabilitiesChanged;
            CameraView.CaptureFpsAdjusted += OnCaptureFpsAdjusted;

            ApplyMaxDelay();
            ApplyZoomRange();
        }

        private void ApplyMaxDelay()
        {
            int max = Math.Max(1, CameraView.MaxDelaySeconds);
            DelaySlider.Maximum = max;

            if (DelaySlider.Value > max)
            {
                DelaySlider.Value = max;
            }

            _delaySeconds = (int)Math.Round(DelaySlider.Value);
            DelayLabel.Text = $"{_delaySeconds}s";
        }

        /// <summary>
        /// Configure le ruban gradué selon la plage exposée par la caméra active (relue à
        /// chaque changement de capteur). Le zoom se pilote **uniquement au pincement** sur
        /// l'aperçu : il n'y a plus de curseur dans le panneau du bas.
        /// </summary>
        private void ApplyZoomRange()
        {
            float max = Math.Max(1f, CameraView.MaxZoom);
            float min = Math.Clamp(CameraView.MinZoom, 0.5f, max);

            MainThread.BeginInvokeOnMainThread(() =>
            {
                ZoomRuler.MinZoom = min;
                ZoomRuler.MaxZoom = max;
                ZoomRuler.SetZoom(Math.Clamp(1f, min, max));

                // Le moteur suit la même valeur : sans cela l'UI affichait 1× alors que le
                // moteur restait bloqué au plafond du mode précédent.
                CameraView.SetZoom(ZoomRuler.Zoom);

                // Le ruban n'a de sens que si le capteur sait zoomer.
                ZoomOverlay.IsVisible = max > 1.001f || min < 0.999f;
                ZoomLabel.Text = $"{ZoomRuler.Zoom:0.0}×";
            });
        }

        /// <summary>
        /// Pincement sur l'aperçu : le facteur suit les doigts et le ruban défile. La valeur
        /// n'est envoyée au moteur que si l'écart atteint 1 % ou toutes les 100 ms, pour ne
        /// pas saturer la file de requêtes caméra (chaque envoi réémet la requête répétée).
        /// </summary>
        private void OnPreviewPinch(object? sender, PinchGestureUpdatedEventArgs e)
        {
            switch (e.Status)
            {
                case GestureStatus.Started:
                    _pinchBaseZoom = ZoomRuler.Zoom;
                    _pinchAccumulated = 1f;
                    _lastFeedbackStep = GetZoomFeedbackStep(ZoomRuler.Zoom);
                    break;

                case GestureStatus.Running:
                    // MAUI fournit un facteur INCRÉMENTAL (≈1,0 à chaque événement) : il
                    // faut l'accumuler sur la durée du geste, sinon le zoom ne bouge
                    // quasiment pas (c'était le bug : la valeur restait proche de 1).
                    _pinchAccumulated *= (float)e.Scale;
                    ApplyZoomValue(_pinchBaseZoom * _pinchAccumulated);
                    break;

                case GestureStatus.Completed:
                case GestureStatus.Canceled:
                    // On garantit que le moteur est exactement sur la valeur affichée, et on
                    // trace le résultat du geste (Info : visible dans le journal terrain).
                    CameraView.SetZoom(ZoomRuler.Zoom);
                    ZoomLabel.Text = $"{ZoomRuler.Zoom:0.0}×";
                    LogService.Info("CameraPage", $"Zoom au pincement : {ZoomRuler.Zoom:0.0}×");
                    break;
            }
        }

        /// <summary>
        /// Défilement sur le ruban gradué : un glissement horizontal fait défiler les
        /// graduations et change le zoom (vers la gauche = zoomer).
        /// </summary>
        private void OnRulerPanUpdated(object? sender, PanUpdatedEventArgs e)
        {
            switch (e.StatusType)
            {
                case GestureStatus.Started:
                    _panBaseZoom = ZoomRuler.Zoom;
                    _lastFeedbackStep = GetZoomFeedbackStep(ZoomRuler.Zoom);
                    break;

                case GestureStatus.Running:
                {
                    float width = (float)Math.Max(1, ZoomRuler.Width);
                    float range = Math.Max(0.5f, CameraView.MaxZoom - Math.Clamp(CameraView.MinZoom, 0.5f, 10f));

                    // Un glissement sur toute la largeur parcourt ~65 % de la plage : assez
                    // réactif au doigt, sans devenir incontrôlable sur un long ruban.
                    float delta = -(float)(e.TotalX / width) * range * 0.65f;
                    ApplyZoomValue(_panBaseZoom + delta);
                    break;
                }

                case GestureStatus.Completed:
                case GestureStatus.Canceled:
                    CameraView.SetZoom(ZoomRuler.Zoom);
                    ZoomLabel.Text = $"{ZoomRuler.Zoom:0.0}×";
                    LogService.Info("CameraPage", $"Zoom au défilement : {ZoomRuler.Zoom:0.0}×");
                    break;
            }
        }

        /// <summary>
        /// Applique un facteur de zoom : ruban, pilule, retour haptique par graduation, puis
        /// envoi au moteur (throttlé : 1 % d'écart ou 100 ms).
        /// </summary>
        private void ApplyZoomValue(float zoom)
        {
            float max = Math.Max(1f, CameraView.MaxZoom);
            float min = Math.Clamp(CameraView.MinZoom, 0.5f, max);
            float clamped = Math.Clamp(zoom, min, max);

            ZoomRuler.SetZoom(clamped);
            ZoomLabel.Text = $"{clamped:0.0}×";
            PlayZoomFeedback(clamped);

            var now = DateTime.UtcNow;
            if (Math.Abs(clamped - _lastZoomSent) >= 0.01f
                || (now - _lastZoomSentAt).TotalMilliseconds >= 100)
            {
                _lastZoomSent = clamped;
                _lastZoomSentAt = now;
                CameraView.SetZoom(clamped);
            }
        }

        /// <summary>
        /// Retour de sélection à chaque graduation visible franchie, sans vibration à
        /// chaque événement du geste.
        /// </summary>
        private void PlayZoomFeedback(float zoom)
        {
            int step = GetZoomFeedbackStep(zoom);
            if (step == _lastFeedbackStep)
            {
                return;
            }

            _lastFeedbackStep = step;

#if ANDROID
            if (ZoomRuler.Handler?.PlatformView is global::Android.Views.View platformView)
            {
                platformView.PerformHapticFeedback(global::Android.Views.FeedbackConstants.ClockTick);
            }
#elif IOS || MACCATALYST
            _zoomSelectionFeedback.SelectionChanged();
            _zoomSelectionFeedback.Prepare();
#else
            HapticFeedback.Default.Perform(HapticFeedbackType.Click);
#endif
        }

        private int GetZoomFeedbackStep(float zoom)
        {
            return (int)Math.Floor((zoom - ZoomRuler.MinZoom) / ZoomRuler.TickStep);
        }

        protected override async void OnAppearing()
        {
            base.OnAppearing();
            LogService.Info("CameraPage", "Page caméra affichée");

            ApplyNavigationBarPadding();

            _previewReadyTcs = new TaskCompletionSource<bool>();

            using var dotsCts = new CancellationTokenSource();
            _ = AnimateLoadingDots(dotsCts.Token);

            bool hasPermission = await RequestCameraPermission();
            if (!hasPermission)
            {
                LogService.Error("CameraPage", "Permission caméra refusée");
                UpdateStatus("Permission caméra requise", autoClear: false);
                MainThread.BeginInvokeOnMainThread(() => StartupOverlay.IsVisible = false);
                return;
            }

            // Démarrage du pipeline : la caméra s'ouvre en aperçu direct (délai 0).
            // L'écran doit rester allumé : la veille ferait passer l'activité en
            // arrière-plan, Android révoquerait la caméra et l'aperçu se figerait.
            SetKeepScreenOn(true);

            CameraView.DelaySeconds = 0;
            CameraView.Start();

            var ready = _previewReadyTcs.Task;
            await Task.WhenAny(ready, Task.Delay(6000));

            dotsCts.Cancel();
            MainThread.BeginInvokeOnMainThread(() => StartupOverlay.IsVisible = false);

            if (ready.IsCompletedSuccessfully)
            {
                LogService.Success("CameraPage", "Aperçu prêt");
            }
            else
            {
                LogService.Warning("CameraPage", "Aperçu non confirmé après 6 secondes");
            }
        }

        protected override void OnDisappearing()
        {
            base.OnDisappearing();
            LogService.Info("CameraPage", "Page caméra masquée");

            if (_isRecording)
            {
                _recordingTimer?.Dispose();
                _recordingTimer = null;
                _ = CameraView.StopRecordingAsync();
                _isRecording = false;
            }

            if (_isRunning)
            {
                StopDelayedMode();
            }

            _timer?.Dispose();
            _timer = null;

            MainThread.BeginInvokeOnMainThread(() => SavingOverlay.IsVisible = false);

            CameraView.Stop();
            SetKeepScreenOn(false);
        }

        /// <summary>
        /// Maintient l'écran allumé pendant l'aperçu, et le relâche à la sortie de la page.
        ///
        /// Deux verrous volontairement cumulés :
        ///  - `MainActivity` pose `FLAG_KEEP_SCREEN_ON` à la création de l'activité et à
        ///    chaque reprise au premier plan (surcouches constructeur) ;
        ///  - cette API MAUI l'applique à la fenêtre courante et le **relâche** quand la
        ///    page disparaît, ce qui rend l'état explicite et traçable.
        ///
        /// Sans cela, la mise en veille de l'écran fait passer l'activité en arrière-plan :
        /// Android révoque la caméra, et au retour l'aperçu peut rester figé sur la
        /// dernière image (surface/SurfaceTexture périmée).
        ///
        /// Android uniquement : la cible Windows est une maquette d'interface sans caméra.
        /// </summary>
        private static void SetKeepScreenOn(bool enabled)
        {
#if ANDROID
            try
            {
                DeviceDisplay.Current.KeepScreenOn = enabled;
                AppLog.Info("UI", $"Maintien de l'écran allumé {(enabled ? "activé" : "relâché")}");
            }
            catch (Exception ex)
            {
                AppLog.Warn("UI", $"Maintien de l'écran non appliqué : {ex.Message}");
            }
#endif
        }

        private static async Task<bool> RequestCameraPermission()
        {
            LogService.Info("CameraPage", "Demande de permissions...");

            var cameraStatus = await Permissions.CheckStatusAsync<Permissions.Camera>();
            if (cameraStatus != PermissionStatus.Granted)
            {
                cameraStatus = await Permissions.RequestAsync<Permissions.Camera>();
            }

            LogService.Info("CameraPage", $"Permission caméra: {cameraStatus}");
            return cameraStatus == PermissionStatus.Granted;
        }

        private void OnCameraStatusChanged(object? sender, string status)
        {
            LogService.Info("CameraPipeline", status);

            // Les fins d'enregistrement sont déjà annoncées par la carte temporaire :
            // les répéter dans la ligne de statut créait un doublon qui restait collé au
            // bas de l'aperçu. Le journal, lui, conserve tout.
            if (status.StartsWith("Vidéo enregistrée", StringComparison.OrdinalIgnoreCase)
                || status.StartsWith("Vidéo sauvegardée", StringComparison.OrdinalIgnoreCase)
                || status.StartsWith("Ralenti enregistré", StringComparison.OrdinalIgnoreCase))
            {
                UpdateStatus(string.Empty);
                return;
            }

            // « Caméra arrière/frontale en cours d'ouverture » est un état TRANSITOIRE. Il
            // est normalement effacé par PreviewReady, mais le moteur peut l'émettre APRÈS
            // le premier rendu (bascule de caméra, réouverture au retour au premier plan) :
            // le message arrivait alors après l'effacement et restait affiché pour toujours.
            // On l'affiche donc avec effacement automatique (3 s), comme les autres notices.
            bool transient = status.Contains("en cours d'ouverture", StringComparison.OrdinalIgnoreCase);

            UpdateStatus(status, autoClear: transient);
        }

        private void OnCameraPreviewReady(object? sender, EventArgs e)
        {
            _previewReadyTcs?.TrySetResult(true);

            // Le statut transitoire « … en cours d'ouverture » doit disparaître une fois
            // le flux actif, sinon il reste affiché indéfiniment par-dessus l'aperçu.
            // Le moteur réémet cet événement à chaque (ré)ouverture, y compris après
            // une bascule de caméra.
            UpdateStatus(string.Empty);
        }

        private void OnCameraCapabilitiesChanged(object? sender, EventArgs e)
        {
            // La caméra active a changé (bascule, réouverture) : le maximum tenable aussi,
            // donc le menu FPS et l'avertissement doivent être rafraîchis.
            UpdateFpsWarning();
            UpdateFpsPopupSelection();
            ApplyZoomRange();
        }

        /// <summary>
        /// Le matériel ne tient pas la cadence demandée : le moteur l'a ramenée à une
        /// valeur tenable. On aligne l'UI et on explique la bascule dans le bandeau
        /// (seul message affiché pour ce cas — plus de doublon blanc sur l'aperçu).
        /// </summary>
        private void OnCaptureFpsAdjusted(object? sender, int fps)
        {
            int requested = _selectedFps;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                // Bascule effective : le sélecteur ET l'étiquette adoptent la cadence
                // réellement appliquée par la caméra (plus de « 240→30 » ambigu).
                _selectedFps = fps;

                int[] values = [30, 60, 120, 240];
                int index = Array.IndexOf(values, fps);

                if (index >= 0 && FpsPicker.SelectedIndex != index)
                {
                    // Déclenche OnFpsChanged → ApplyFpsSelection(fps) : étiquette, moteur et
                    // intention (DesiredCaptureFps) sont alignés sur la cadence tenable.
                    FpsPicker.SelectedIndex = index;
                }
                else
                {
                    FpsLabel.Text = $"{fps} fps";
                    CameraView.CaptureFps = fps;
                }

                if (requested > fps)
                {
                    // Le message reste affiché même si le bandeau d'état est mis à jour.
                    ShowFpsNotice(
                        $"{requested} fps non pris en charge par cette caméra → " +
                        $"cadence appliquée : {fps} fps");
                }
            });

            LogService.Warning("CameraPage", $"Cadence : {requested} fps souhaités, {fps} fps captés");
        }

        /// <summary>Affiche le bandeau rouge d'information de cadence (masqué après 6 s).</summary>
        private void ShowFpsNotice(string message)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                FpsWarningLabel.Text = message;
                FpsWarningOverlay.IsVisible = true;
            });

            _fpsNoticeTimer?.Dispose();
            _fpsNoticeTimer = new System.Threading.Timer(_ =>
            {
                MainThread.BeginInvokeOnMainThread(() => FpsWarningOverlay.IsVisible = false);
                _fpsNoticeTimer?.Dispose();
                _fpsNoticeTimer = null;
            }, null, 6000, System.Threading.Timeout.Infinite);
        }

        /// <summary>
        /// Affiche l'avertissement « cadence non prise en charge » si la sélection
        /// courante dépasse ce que la caméra active sait tenir.
        ///
        /// La cadence maximale dépend du capteur : sur le HONOR VKJ-NX9, la dorsale
        /// annonce 240 fps en haute cadence alors que la frontale plafonne à 30 fps.
        /// </summary>
        private void UpdateFpsWarning()
        {
            int max = CameraView.MaxSupportedFps;

            if (max > 0 && _selectedFps > max)
            {
                // Distinction importante : une cadence retirée après échecs à répétition
                // n'est PAS « non prise en charge » par le matériel.
                ShowFpsNotice(
                    CameraView.IsFpsTemporarilyBlocked(_selectedFps)
                        ? $"{_selectedFps} fps désactivés temporairement sur cette caméra " +
                          "(échecs à répétition) — Diagnostic pour réessayer"
                        : $"{_selectedFps} fps non pris en charge : cette caméra plafonne à {max} fps");
            }
        }

        /// <summary>Bascule frontale ↔ dorsale (le pipeline est recréé côté moteur).</summary>
        private void OnSwitchCameraClicked(object? sender, TappedEventArgs e)
        {
            LogService.Info("CameraPage", "Bascule caméra demandée");
            CameraView.SwitchCamera();

            // Chaque capteur a sa propre plage de zoom : le ruban repart de 1× (le moteur
            // réinitialise aussi son facteur). La plage exacte sera rafraîchie par
            // CameraCapabilitiesChanged.
            MainThread.BeginInvokeOnMainThread(() =>
            {
                ZoomRuler.SetZoom(1f);
                ZoomLabel.Text = "1,0×";
            });
        }

        /// <summary>
        /// Appui sur la ligne de statut : accès au diagnostic (journal, partage, version).
        /// Indispensable pour récupérer un rapport d'erreur sans câble USB.
        /// </summary>
        private async void OnStatusTapped(object? sender, TappedEventArgs e)
        {
            const string showAction = "Afficher les dernières lignes";
            const string copyAction = "Copier les logs";
            const string shareCameraAction = "Partager le journal caméra";
            const string shareAction = "Partager le journal complet";
            const string rotate0 = "Rotation aperçu : 0°";
            const string rotate90 = "Rotation aperçu : 90°";
            const string rotate180 = "Rotation aperçu : 180°";
            const string rotate270 = "Rotation aperçu : 270°";
            const string infoAction = "Infos version";
#if ANDROID
            const string systemAction = "État système (veille, thermique)";
            const string resetHighSpeedAction = "Réinitialiser les cadences testées";
#endif

            // L'état système n'a de sens que sur Android (cible réelle du pipeline caméra).
            var actions = new List<string>
            {
                rotate0, rotate90, rotate180, rotate270,
#if ANDROID
                systemAction,
                resetHighSpeedAction,
#endif
                showAction, copyAction, shareCameraAction, shareAction, infoAction
            };

            string choice = await DisplayActionSheetAsync(
                "Diagnostic", "Annuler", null, actions.ToArray());

            try
            {
                switch (choice)
                {
                    // Valeur explicite plutôt qu'un « +90° » cumulatif : impossible de se
                    // perdre, et le choix est mémorisé entre deux lancements.
                    case rotate0:
                        CameraView.SetPreviewRotation(0);
                        UpdateStatus("Rotation aperçu : 0°", autoClear: true);
                        break;

                    case rotate90:
                        CameraView.SetPreviewRotation(90);
                        UpdateStatus("Rotation aperçu : 90°", autoClear: true);
                        break;

                    case rotate180:
                        CameraView.SetPreviewRotation(180);
                        UpdateStatus("Rotation aperçu : 180°", autoClear: true);
                        break;

                    case rotate270:
                        CameraView.SetPreviewRotation(270);
                        UpdateStatus("Rotation aperçu : 270°", autoClear: true);
                        break;

#if ANDROID
                    // Réponse immédiate à « est-ce la veille ou la chaleur ? » : l'état
                    // réel du système, au moment où l'utilisateur constate le gel.
                    case systemAction:
                    {
                        var state = Delay_Cam.Platforms.Android.Camera.CameraSystemState.Capture();

                        await DisplayAlertAsync(
                            "État système",
                            Delay_Cam.Platforms.Android.Camera.CameraSystemState.Describe(state) + "\n\n" +
                            "Écran ÉTEINT ou thermique sévère = coupure venue du système, " +
                            "pas de l'application. Détail dans camera.log.",
                            "OK");
                        break;
                    }
#endif

#if ANDROID
                    // Les cadences haute cadence sont mémorisées par caméra après vérification :
                    // ce menu permet de repartir de zéro (firmware mis à jour, faux noir).
                    case resetHighSpeedAction:
                        CameraView.ResetHighSpeedMemory();
                        UpdateStatus("Cadences testées réinitialisées", autoClear: true);
                        break;
#endif

                    case showAction:
                        string recent = AppLog.GetRecentText(30);
                        await DisplayAlertAsync("Logs récents", recent, "OK");
                        break;

                    case copyAction:
                        await Clipboard.Default.SetTextAsync(AppLog.GetRecentText(400));
                        UpdateStatus("Logs copiés dans le presse-papiers", autoClear: true);
                        break;

                    case shareCameraAction:
                        // Le journal caméra est le plus utile à transmettre : objectif,
                        // réglages de la requête et erreurs du HAL y sont regroupés.
                        AppLog.Flush();
                        string cameraFile = LogService.CameraLogFile;
                        if (File.Exists(cameraFile))
                        {
                            await Share.Default.RequestAsync(new ShareFileRequest
                            {
                                Title = "Journal caméra GalliDelay Cam",
                                File = new ShareFile(cameraFile)
                            });
                        }
                        else
                        {
                            await DisplayAlertAsync(
                                "Logs",
                                $"Aucune activité caméra journalisée pour l'instant.\n\nAttendu :\n{cameraFile}",
                                "OK");
                        }
                        break;

                    case shareAction:
                        AppLog.Flush();
                        string? file = AppLog.SessionFile;
                        if (file != null && File.Exists(file))
                        {
                            await Share.Default.RequestAsync(new ShareFileRequest
                            {
                                Title = "Journal complet GalliDelay Cam",
                                File = new ShareFile(file)
                            });
                        }
                        else
                        {
                            await DisplayAlertAsync("Logs", $"Fichier introuvable : {AppLog.SessionFile ?? "(aucun)"}", "OK");
                        }
                        break;

                    case infoAction:
                        await DisplayAlertAsync(
                            "GalliDelay Cam",
                            $"Version {AppInfo.Current.VersionString} (build {AppInfo.Current.BuildString})\n" +
                            $"Délai max : {CameraView.MaxDelaySeconds} s\n\n" +
                            $"Dossier de session :\n{AppLog.SessionDirectory}\n\n" +
                            "Fichiers : application.log (tout), camera.log, preview.log,\n" +
                            "enregistrement.log, stockage.log, interface.log",
                            "OK");
                        break;
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("UI", "Action diagnostic impossible", ex);
            }
        }

        private void OnFpsChanged(object? sender, EventArgs e)
        {
            if (FpsPicker.SelectedIndex < 0) return;

            int[] values = [30, 60, 120, 240];
            if (FpsPicker.SelectedIndex >= values.Length) return;

            ApplyFpsSelection(values[FpsPicker.SelectedIndex]);
        }

        private void ApplyNavigationBarPadding()
        {
#if ANDROID
            try
            {
                if (Microsoft.Maui.ApplicationModel.Platform.CurrentActivity?.Window is Android.Views.Window window)
                {
                    var insets = ViewCompat.GetRootWindowInsets(window.DecorView);
                    var navBarInsets = insets?.GetInsets(WindowInsetsCompat.Type.NavigationBars());
                    if (navBarInsets != null)
                    {
                        double density = DeviceDisplay.Current.MainDisplayInfo.Density;
                        double navBarDp = navBarInsets.Bottom / (density <= 0 ? 1 : density);
                        // 18 dp en haut (aperçu -> bloc Délai) et 40 dp en bas : les
                        // boutons restent à distance de la barre de navigation, qui
                        // s'ajoute encore via navBarDp.
                        ControlPanel.Padding = new Thickness(15, 18, 15, 40 + navBarDp);
                    }
                }
            }
            catch { }
#endif
        }

        private async Task AnimateLoadingDots(CancellationToken cancellationToken)
        {
            string[] frames = ["Chargement", "Chargement.", "Chargement..", "Chargement..."];
            int index = 0;

            while (!cancellationToken.IsCancellationRequested)
            {
                string text = frames[index % frames.Length];
                MainThread.BeginInvokeOnMainThread(() => LoadingLabel.Text = text);
                index++;

                try
                {
                    await Task.Delay(400, cancellationToken);
                }
                catch (TaskCanceledException)
                {
                    break;
                }
            }
        }

        private void OnDelayChanged(object? sender, ValueChangedEventArgs e)
        {
            _delaySeconds = (int)Math.Round(e.NewValue);
            DelayLabel.Text = $"{_delaySeconds}s";
        }

        private async void OnDelayDragCompleted(object? sender, EventArgs e)
        {
            int previous = _previousDelay;
            int current = _delaySeconds;

            LogService.Info("CameraPage", $"Délai ajusté: {previous}s → {current}s");

            if (!_isRunning)
            {
                LogService.Info("CameraPage", $"Délai configuré à {current}s (appliqué au démarrage)");
                _previousDelay = current;
                return;
            }

            if (current > previous)
            {
                // Augmenter le délai : le buffer doit se remplir avant que l'image
                // affichée ne corresponde réellement à « maintenant - délai ».
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    BufferLoadingOverlay.IsVisible = true;
                    BufferProgressBar.Progress = 0;
                    BufferProgressLabel.Text = "0%";
                });

                _isBufferFilling = true;
                _bufferStartTime = DateTime.Now;
                CameraView.DelaySeconds = current;
                StartBufferFillProgress();

                await Task.Delay((current - previous) * 1000);

                _isBufferFilling = false;
                MainThread.BeginInvokeOnMainThread(() => BufferLoadingOverlay.IsVisible = false);
                LogService.Success("CameraPage", $"Buffer rempli pour {current}s");
            }
            else
            {
                // Réduire le délai est immédiat : la frame existe déjà dans le buffer.
                CameraView.DelaySeconds = current;
            }

            UpdateStatus($"En cours (délai: {current}s)");
            _previousDelay = current;
        }

        private async void OnStartStopClicked(object? sender, EventArgs e)
        {
            if (_isRunning)
            {
                StopDelayedMode();
                return;
            }

            if (!CameraView.IsRunning)
            {
                UpdateStatus("Caméra non démarrée", autoClear: true);
                return;
            }

            await StartDelayedModeAsync();
        }

        private async Task StartDelayedModeAsync()
        {
            int generation = ++_delayedModeGeneration;
            LogService.Info("CameraPage", $"Activation du mode différé (génération {generation}, délai {_delaySeconds}s)");

            _isRunning = true;
            _previousDelay = _delaySeconds;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                PlayIcon.IsVisible = false;
                StopIcon.IsVisible = true;
                StartStopLabel.Text = "Arrêter";

                BufferLoadingOverlay.IsVisible = true;
                BufferProgressBar.Progress = 0;
                BufferProgressLabel.Text = "0%";
            });

            _isBufferFilling = true;
            _bufferStartTime = DateTime.Now;

            CameraView.DelaySeconds = _delaySeconds;
            StartBufferFillProgress();

            await Task.Delay(Math.Max(1, _delaySeconds) * 1000);

            // L'utilisateur a pu appuyer sur « Arrêter » PENDANT le remplissage du buffer :
            // StopDelayedMode() a alors invalidé cette génération. Sans ce garde, la suite
            // s'exécutait quand même : chrono vert qui tourne, alors que le bouton est
            // revenu sur play.png et que le délai est à 0 (bug constaté).
            if (generation != _delayedModeGeneration || !_isRunning)
            {
                _isBufferFilling = false;
                LogService.Warning("CameraPage",
                    $"Démarrage du mode différé abandonné (génération {generation} obsolète) : " +
                    "le chrono n'est pas démarré");
                return;
            }

            _isBufferFilling = false;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                BufferLoadingOverlay.IsVisible = false;
                TimerLabel.IsVisible = true;
            });

            _startTime = DateTime.Now;
            _timer = new System.Threading.Timer(UpdateTimer, null, 0, 200);

            UpdateStatus($"En cours (délai: {_delaySeconds}s)");
            LogService.Success("CameraPage",
                $"Mode différé activé, chrono démarré (génération {generation})");
        }

        private void StopDelayedMode()
        {
            _isRunning = false;
            _delayedModeGeneration++;   // invalide tout démarrage encore en attente

            LogService.Info("CameraPage",
                $"Retour à l'aperçu direct (génération {_delayedModeGeneration})");

            _timer?.Dispose();
            _timer = null;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                TimerLabel.IsVisible = false;
                BufferLoadingOverlay.IsVisible = false;

                PlayIcon.IsVisible = true;
                StopIcon.IsVisible = false;
                StartStopLabel.Text = "Démarrer";
            });

            // Délai 0 : la frame la plus récente du buffer est affichée.
            CameraView.DelaySeconds = 0;

            UpdateStatus("Aperçu en direct");
        }

        private void StartBufferFillProgress()
        {
            _ = Task.Run(async () =>
            {
                while (_isBufferFilling)
                {
                    double elapsed = (DateTime.Now - _bufferStartTime).TotalSeconds;
                    double progress = Math.Min(elapsed / Math.Max(1, _delaySeconds), 1d);

                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        BufferProgressBar.Progress = progress;
                        BufferProgressLabel.Text = $"{(int)(progress * 100)}%";
                    });

                    await Task.Delay(50);
                }
            });
        }

        private void UpdateTimer(object? state)
        {
            // Sécurité : si le mode différé a été arrêté entre deux ticks, le chrono ne
            // doit ni afficher une durée ni rester visible.
            if (!_isRunning)
            {
                MainThread.BeginInvokeOnMainThread(() => TimerLabel.IsVisible = false);
                return;
            }

            var elapsed = DateTime.Now - _startTime;
            string text = $"{elapsed:hh\\:mm\\:ss}";

            MainThread.BeginInvokeOnMainThread(() => TimerLabel.Text = text);
        }

        private void OnFpsButtonClicked(object? sender, EventArgs e)
        {
            if (!FpsPicker.IsEnabled) return;

            UpdateFpsPopupSelection();
            MainThread.BeginInvokeOnMainThread(() => FpsPopup.IsVisible = true);
        }

        private void OnFpsPopupItemClicked(object? sender, EventArgs e)
        {
            if (e is TappedEventArgs tapped && tapped.Parameter is string parameter && int.TryParse(parameter, out int fps))
            {
                int max = CameraView.MaxSupportedFps;

                // Cadence grisée : on ne fait STRICTEMENT rien — pas d'application, pas de
                // message, et surtout pas de fermeture du menu (l'appui est consommé par la
                // pastille). On garde une trace dans le journal pour le diagnostic.
                if (max > 0 && fps > max)
                {
                    LogService.Info("CameraPage",
                        $"{fps} fps ignoré : non pris en charge par cette caméra (max {max} fps)");
                    return;
                }

                ApplyFpsSelection(fps);
            }

            MainThread.BeginInvokeOnMainThread(() => FpsPopup.IsVisible = false);
        }

        private void OnFpsPopupDismiss(object? sender, EventArgs e)
        {
            MainThread.BeginInvokeOnMainThread(() => FpsPopup.IsVisible = false);
        }

        private void ApplyFpsSelection(int fps)
        {
            _selectedFps = fps;

            int[] values = [30, 60, 120, 240];
            FpsPicker.SelectedIndex = Array.IndexOf(values, fps);

            MainThread.BeginInvokeOnMainThread(() =>
            {
                FpsLabel.Text = $"{fps} fps";
                CameraView.CaptureFps = fps;
            });

            LogService.Info("CameraPage", $"FPS sélectionné: {fps}");

            // Message immédiat si le capteur ne tient pas cette cadence (dépend de
            // l'appareil : frontale limitée à 30 fps sur le HONOR de test).
            UpdateFpsWarning();
        }

        /// <summary>
        /// État des options du menu FPS : la cadence retenue est en bleu-gris foncé, les
        /// autres en gris clair, et celles que le capteur actif ne tient pas sont
        /// **grisées** (fond gris + opacité réduite) et refusées au toucher.
        /// </summary>
        private void UpdateFpsPopupSelection()
        {
            int max = CameraView.MaxSupportedFps;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                bool anyDisabled = false;

                Apply(FpsOption30, 30);
                Apply(FpsOption60, 60);
                Apply(FpsOption120, 120);
                Apply(FpsOption240, 240);

                FpsPopupHint.IsVisible = anyDisabled;

                void Apply(Border option, int fps)
                {
                    bool supported = max <= 0 || fps <= max;
                    if (!supported) anyDisabled = true;

                    bool selected = _selectedFps == fps;

                    option.Opacity = supported ? 1.0 : 0.4;
                    option.BackgroundColor = Color.FromArgb(
                        supported
                            ? (selected ? "#455A64" : "#90A4AE")
                            : "#B0BEC5");

                    // La pastille grisée reste SENSIBLE : elle consomme le toucher (sinon il
                    // traverserait jusqu'au fond de la popup, qui la refermerait). C'est
                    // OnFpsPopupItemClicked qui ignore l'appui, sans rien fermer.
                    option.IsEnabled = true;
                    option.InputTransparent = false;
                }
            });
        }

        private async void OnRecordClicked(object? sender, EventArgs e)
        {
            if (_isRecording)
            {
                await StopRecordingAsync();
            }
            else
            {
                await StartRecordingAsync();
            }
        }

        private async Task StartRecordingAsync()
        {
            try
            {
                if (!CameraView.IsRunning)
                {
                    await DisplayAlertAsync("Caméra", "Démarrez la caméra avant d'enregistrer.", "OK");
                    return;
                }

                if (!CameraView.StartRecording())
                {
                    await DisplayAlertAsync("Erreur", "Impossible de démarrer l'enregistrement.", "OK");
                    return;
                }

                _isRecording = true;
                _recordingStartTime = DateTime.Now;

                MainThread.BeginInvokeOnMainThread(() =>
                {
                    RecIcon.IsVisible = false;
                    RecStopIcon.IsVisible = true;
                    RecordLabel.Text = "Arrêter";
                    RecordingDurationLabel.IsVisible = true;
                    FpsPicker.IsEnabled = false;
                });

                _recordingTimer = new System.Threading.Timer(UpdateRecordingDuration, null, 0, 200);

                UpdateStatus($"Enregistrement ({_selectedFps} fps)");
                LogService.Success("CameraPage", $"Enregistrement démarré à {_selectedFps} fps");
            }
            catch (Exception ex)
            {
                LogService.Error("CameraPage", $"Erreur démarrage enregistrement: {ex.Message}");
                await DisplayAlertAsync("Erreur", ex.Message, "OK");
            }
        }

        private async Task StopRecordingAsync()
        {
            try
            {
                _recordingTimer?.Dispose();
                _recordingTimer = null;

                MainThread.BeginInvokeOnMainThread(() => SavingOverlay.IsVisible = true);
                await Task.Delay(50);

                string? outputPath = await CameraView.StopRecordingAsync();
                _isRecording = false;

                MainThread.BeginInvokeOnMainThread(() =>
                {
                    SavingOverlay.IsVisible = false;
                    RecIcon.IsVisible = true;
                    RecStopIcon.IsVisible = false;
                    RecordLabel.Text = "Enregistrer";
                    RecordingDurationLabel.IsVisible = false;
                    RecordingDurationLabel.Text = "0s";
                    FpsPicker.IsEnabled = true;
                });

                if (!string.IsNullOrEmpty(outputPath))
                {
                    await ShowRecordingSavedPopup(Path.GetFileName(outputPath), success: true);
                    LogService.Success("CameraPage", $"Vidéo sauvegardée: {outputPath}");
                }
                else
                {
                    await ShowRecordingSavedPopup(
                        string.Empty,
                        success: false,
                        errorMessage: "Impossible de sauvegarder la vidéo");
                    LogService.Error("CameraPage", "Chemin de sortie vide après arrêt enregistrement");
                }
            }
            catch (Exception ex)
            {
                MainThread.BeginInvokeOnMainThread(() => SavingOverlay.IsVisible = false);
                LogService.Error("CameraPage", $"Erreur arrêt enregistrement: {ex.Message}");
                await ShowRecordingSavedPopup(string.Empty, success: false, errorMessage: ex.Message);
            }
        }

        private void UpdateRecordingDuration(object? state)
        {
            if (!_isRecording) return;

            var duration = DateTime.Now - _recordingStartTime;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                RecordingDurationLabel.Text = $"{duration:hh\\:mm\\:ss}";
            });
        }

        private Task ShowRecordingSavedPopup(string fileName, bool success = true, string? errorMessage = null)
        {
            // Une nouvelle capture peut se terminer avant que l'utilisateur n'ait cliqué
            // sur OK : on libère l'attente précédente pour ne pas laisser de tâche orpheline.
            _recordingSavedPopupTcs?.TrySetResult(true);
            _recordingSavedPopupTcs = new TaskCompletionSource<bool>();

            MainThread.BeginInvokeOnMainThread(() =>
            {
                RecordingSuccessIcon.IsVisible = success;
                RecordingFailIcon.IsVisible = !success;

                // Carte blanche quasi opaque (90 %) : lisible sur l'aperçu, le panneau du
                // bas restant visible (le voile ne couvre que la zone caméra).
                RecordingSavedCard.BackgroundColor = Color.FromArgb("#E6FFFFFF");

                RecordingSavedTitleLabel.Text = success ? "Enregistrement terminé" : "Échec de l'enregistrement";
                RecordingSavedTitleLabel.TextColor = Color.FromArgb(success ? "#1A1A2E" : "#C62828");
                RecordingSavedSubtitleLabel.Text = success
                    ? "Vidéo sauvegardée dans la galerie"
                    : (errorMessage ?? "Une erreur est survenue");
                RecordingSavedFileBorder.IsVisible = success;
                RecordingSavedFileLabel.Text = fileName;
                RecordingSavedPopup.IsVisible = true;
            });

            // La carte reste affichée jusqu'à l'appui sur OK (demande explicite) : plus de
            // fermeture automatique, le message ne disparaît jamais tout seul.
            return _recordingSavedPopupTcs.Task;
        }

        private void OnRecordingSavedPopupOkClicked(object? sender, EventArgs e)
        {
            MainThread.BeginInvokeOnMainThread(HideRecordingSavedPopup);
            _recordingSavedPopupTcs?.TrySetResult(true);
        }

        /// <summary>Ferme la carte.</summary>
        private void HideRecordingSavedPopup()
        {
            RecordingSavedPopup.IsVisible = false;
        }

        private void UpdateStatus(string message, bool autoClear = false)
        {
            string cleanMessage = System.Text.RegularExpressions.Regex.Replace(
                message,
                @"[\uD800-\uDFFF]|\p{So}|\p{Cs}",
                string.Empty).Trim();

            MainThread.BeginInvokeOnMainThread(() => StatusLabel.Text = cleanMessage);

            _statusClearTimer?.Dispose();
            _statusClearTimer = null;

            if (!autoClear) return;

            _statusClearTimer = new System.Threading.Timer(_ =>
            {
                MainThread.BeginInvokeOnMainThread(() => StatusLabel.Text = string.Empty);
                _statusClearTimer?.Dispose();
                _statusClearTimer = null;
            }, null, 3000, System.Threading.Timeout.Infinite);
        }
    }
}
