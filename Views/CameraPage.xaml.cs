using Delay_Cam.Services;

#if ANDROID
using AndroidX.Core.View;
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

            FpsPicker.SelectedIndex = 0; // 30 fps par défaut

            // StatusChanged est déjà relié depuis le XAML ; PreviewReady ne l'est pas.
            CameraView.PreviewReady += OnCameraPreviewReady;
            CameraView.CameraCapabilitiesChanged += OnCameraCapabilitiesChanged;
            CameraView.CaptureFpsAdjusted += OnCaptureFpsAdjusted;

            ApplyMaxDelay();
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
            UpdateStatus(status);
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

        private void OnCameraCapabilitiesChanged(object? sender, EventArgs e) => UpdateFpsWarning();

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
                ShowFpsNotice(
                    $"{_selectedFps} fps non pris en charge : cette caméra plafonne à {max} fps");
            }
        }

        /// <summary>Bascule frontale ↔ dorsale (le pipeline est recréé côté moteur).</summary>
        private void OnSwitchCameraClicked(object? sender, TappedEventArgs e)
        {
            LogService.Info("CameraPage", "Bascule caméra demandée");
            CameraView.SwitchCamera();
        }

        /// <summary>
        /// Appui sur la ligne de statut : accès au diagnostic (journal, partage, version).
        /// Indispensable pour récupérer un rapport d'erreur sans câble USB.
        /// </summary>
        private async void OnStatusTapped(object? sender, TappedEventArgs e)
        {
            const string showAction = "Afficher les dernières lignes";
            const string copyAction = "Copier les logs";
            const string shareAction = "Partager le fichier de log";
            const string rotate0 = "Rotation aperçu : 0°";
            const string rotate90 = "Rotation aperçu : 90°";
            const string rotate180 = "Rotation aperçu : 180°";
            const string rotate270 = "Rotation aperçu : 270°";
            const string infoAction = "Infos version";

            string choice = await DisplayActionSheetAsync(
                "Diagnostic", "Annuler", null,
                rotate0, rotate90, rotate180, rotate270, showAction, copyAction, shareAction, infoAction);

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

                    case showAction:
                        string recent = AppLog.GetRecentText(30);
                        await DisplayAlertAsync("Logs récents", recent, "OK");
                        break;

                    case copyAction:
                        await Clipboard.Default.SetTextAsync(AppLog.GetRecentText(400));
                        UpdateStatus("Logs copiés dans le presse-papiers", autoClear: true);
                        break;

                    case shareAction:
                        AppLog.Flush();
                        string? file = AppLog.SessionFile;
                        if (file != null && File.Exists(file))
                        {
                            await Share.Default.RequestAsync(new ShareFileRequest
                            {
                                Title = "Journal GalliDelay Cam",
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
                            $"Journal :\n{AppLog.SessionFile}",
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
                        ControlPanel.Padding = new Thickness(15, 15, 15, 20 + navBarDp);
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
            LogService.Info("CameraPage", "Activation du mode différé");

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

            _isBufferFilling = false;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                BufferLoadingOverlay.IsVisible = false;
                TimerLabel.IsVisible = true;
            });

            _startTime = DateTime.Now;
            _timer = new System.Threading.Timer(UpdateTimer, null, 0, 200);

            UpdateStatus($"En cours (délai: {_delaySeconds}s)");
            LogService.Success("CameraPage", "Mode différé activé");
        }

        private void StopDelayedMode()
        {
            LogService.Info("CameraPage", "Retour à l'aperçu direct");

            _isRunning = false;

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

        private void UpdateFpsPopupSelection()
        {
            var selected = Color.FromArgb("#455A64");
            var unselected = Color.FromArgb("#90A4AE");

            MainThread.BeginInvokeOnMainThread(() =>
            {
                FpsOption30.BackgroundColor = _selectedFps == 30 ? selected : unselected;
                FpsOption60.BackgroundColor = _selectedFps == 60 ? selected : unselected;
                FpsOption120.BackgroundColor = _selectedFps == 120 ? selected : unselected;
                FpsOption240.BackgroundColor = _selectedFps == 240 ? selected : unselected;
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
            _recordingSavedPopupTcs = new TaskCompletionSource<bool>();

            MainThread.BeginInvokeOnMainThread(() =>
            {
                RecordingSuccessIcon.IsVisible = success;
                RecordingFailIcon.IsVisible = !success;
                RecordingSavedTitleLabel.Text = success ? "Enregistrement terminé" : "Échec de l'enregistrement";
                RecordingSavedTitleLabel.TextColor = success ? Color.FromArgb("#1A1A2E") : Color.FromArgb("#C62828");
                RecordingSavedSubtitleLabel.Text = success
                    ? "Vidéo sauvegardée dans la galerie"
                    : (errorMessage ?? "Une erreur est survenue");
                RecordingSavedFileBorder.IsVisible = success;
                RecordingSavedFileLabel.Text = fileName;
                RecordingSavedPopup.IsVisible = true;
            });

            return _recordingSavedPopupTcs.Task;
        }

        private void OnRecordingSavedPopupOkClicked(object? sender, EventArgs e)
        {
            MainThread.BeginInvokeOnMainThread(() => RecordingSavedPopup.IsVisible = false);
            _recordingSavedPopupTcs?.TrySetResult(true);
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
