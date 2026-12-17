using Delay_Cam.Services;

#if ANDROID
using Android.Hardware.Camera2;
using Android.Media;
using Android.Runtime;
using AndroidX.Core.Content;
using AndroidX.Core.View;
using AndroidImage = Android.Media.Image;
#endif

namespace Delay_Cam.Views
{
    public partial class CameraPage : ContentPage
    {
        private bool _isRunning = false;
        private int _delaySeconds = 5;
        private DateTime _startTime;
        private System.Threading.Timer? _timer;
        private DateTime _bufferStartTime;
        private bool _isBufferFilling = false;
        private System.Threading.Timer? _statusClearTimer;

        // Enregistrement vidéo
        private bool _isRecording = false;
        private int _selectedFps = 30;
        private DateTime _recordingStartTime;
        private System.Threading.Timer? _recordingTimer;

#if ANDROID
        private CameraDevice? _cameraDevice;
        private CameraCaptureSession? _captureSession;
        private ImageReader? _imageReader;
        private Android.Views.Surface? _surface;
        private Android.OS.Handler? _cameraHandler;
        private Android.OS.HandlerThread? _cameraThread;
        private Platforms.Android.VideoRecordingService? _recordingService;
        private volatile bool _cameraClosing = false;
        private int _sensorOrientation = 0;
        private int _cameraRetryCount = 0;
#endif

        public CameraPage()
        {
            InitializeComponent();
            LogService.Info("CameraPage", "📱 Page caméra initialisée");

            // Initialiser le sélecteur FPS
            FpsPicker.SelectedIndex = 0; // 30 fps par défaut

            // Appliquer le FPS initial au contrôle de rendu
            ((Controls.DelayedCameraView)CameraView).SetTargetFps(_selectedFps);
        }

        protected override async void OnAppearing()
        {
            base.OnAppearing();
            LogService.Info("CameraPage", "👁️ Page caméra affichée");

#if ANDROID
            // Étendre le panneau de contrôle sous la barre de navigation (mode gestuel Android)
            if (Microsoft.Maui.ApplicationModel.Platform.CurrentActivity?.Window is Android.Views.Window window)
            {
                var decorView = window.DecorView;
                var insets = ViewCompat.GetRootWindowInsets(decorView);
                if (insets != null)
                {
                    var navBarInsets = insets.GetInsets(WindowInsetsCompat.Type.NavigationBars());
                    if (navBarInsets != null)
                    {
                        var navBarHeight = navBarInsets.Bottom;
                        double navBarDp = navBarHeight / DeviceDisplay.Current.MainDisplayInfo.Density;
                        ControlPanel.Padding = new Thickness(15, 15, 15, 20 + navBarDp);
                    }
                }
            }
#endif

            // Attendre que la caméra soit complètement libérée (si fermeture en cours)
#if ANDROID
            _cameraRetryCount = 0; // Reset compteur retry
            int retries = 0;
            LogService.Info("CameraPage", $"⏳ Vérification _cameraClosing={_cameraClosing}, _cameraDevice={(_cameraDevice != null ? "ouvert" : "null")}");
            while (_cameraClosing && retries < 40) // 4 secondes
            {
                await Task.Delay(100);
                retries++;
                if (retries % 5 == 0)
                    LogService.Info("CameraPage", $"⏳ Attente libération caméra... ({retries}/40)");
            }
            if (_cameraClosing)
            {
                LogService.Warning("CameraPage", "⚠️ Timeout attente libération caméra - RESET forcé");
                // Réinitialisation forcée
                _cameraClosing = false;
                _cameraDevice = null;
                _captureSession = null;
                _imageReader = null;
                _surface = null;
                _cameraThread = null;
                _cameraHandler = null;
            }
#endif

            // Laisser l'UI rendre l'overlay avant de démarrer le travail
            await Task.Delay(50);

            using var dotsCts = new System.Threading.CancellationTokenSource();
            _ = AnimateLoadingDots(dotsCts.Token);

            // Garantir au moins 1,5s d'affichage de l'overlay (évite le flash)
            var permTask = RequestCameraPermission();
            var minDelay = Task.Delay(1500);
            await Task.WhenAll(permTask, minDelay);
            var hasPermission = await permTask;

            if (hasPermission)
            {
                LogService.Success("CameraPage", "✅ Permission caméra accordée");
                await StartLivePreview();
            }
            else
            {
                LogService.Error("CameraPage", "❌ Permission caméra refusée");
                UpdateStatus("Permission caméra requise");
            }

            dotsCts.Cancel();
            MainThread.BeginInvokeOnMainThread(() => StartupOverlay.IsVisible = false);
        }

        private async Task AnimateLoadingDots(System.Threading.CancellationToken ct)
        {
            string[] frames = ["Chargement", "Chargement.", "Chargement..", "Chargement..."];
            int i = 0;
            while (!ct.IsCancellationRequested)
            {
                string text = frames[i % frames.Length];
                MainThread.BeginInvokeOnMainThread(() => LoadingLabel.Text = text);
                i++;
                try { await Task.Delay(400, ct); }
                catch (TaskCanceledException) { break; }
            }
        }

        protected override void OnDisappearing()
        {
            base.OnDisappearing();
            LogService.Info("CameraPage", "👋 Page caméra masquée");

            // Arrêter l'enregistrement s'il est en cours
            if (_isRecording)
            {
                _recordingTimer?.Dispose();
                _recordingTimer = null;
#if ANDROID
                try
                {
                    _recordingService?.StopRecording().Wait(2000);
                }
                catch { }
#endif
                _isRecording = false;
            }

            StopCamera();
        }

        private async void OnViewLogsClicked(object? _, EventArgs e)
        {
            LogService.Info("CameraPage", "📋 Affichage des logs");

            var logs = LogService.GetAllLogs();
            var logPath = LogService.GetLogFilePath();

            var message = string.IsNullOrWhiteSpace(logs)
                ? "Aucun log pour le moment"
                : logs;

            message += $"\n\n📁 Fichier: {logPath}";

            await DisplayAlertAsync("Logs de diagnostic", message, "OK");
        }

        private static async Task<bool> RequestCameraPermission()
        {
            LogService.Info("CameraPage", "🔐 Demande de permissions...");

            // Permission caméra
            var cameraStatus = await Permissions.CheckStatusAsync<Permissions.Camera>();
            if (cameraStatus != PermissionStatus.Granted)
            {
                cameraStatus = await Permissions.RequestAsync<Permissions.Camera>();
            }

            // Permission stockage pour l'enregistrement
            var storageStatus = await Permissions.CheckStatusAsync<Permissions.StorageWrite>();
            if (storageStatus != PermissionStatus.Granted)
            {
                storageStatus = await Permissions.RequestAsync<Permissions.StorageWrite>();
            }

            LogService.Info("CameraPage", $"Permission caméra: {cameraStatus}");
            LogService.Info("CameraPage", $"Permission stockage: {storageStatus}");

            return cameraStatus == PermissionStatus.Granted;
        }

        private void OnCameraStatusChanged(object? _, string status)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                LogService.Info("NativeSurface", status);
            });
        }

        private int _previousDelay = 5;

        private void OnDelayChanged(object? _, ValueChangedEventArgs e)
        {
            _delaySeconds = (int)e.NewValue;
            DelayLabel.Text = $"{_delaySeconds}s";
        }

        private async void OnDelayDragCompleted(object? _, EventArgs e)
        {
            // Stocker le nouveau délai
            var oldDelay = _previousDelay;
            var newDelay = _delaySeconds;

            LogService.Info("CameraPage", $"⏱️ Délai ajusté: {oldDelay}s → {newDelay}s");

            // N'appliquer le délai QUE si on est en mode démarré (_isRunning = true)
            if (_isRunning)
            {
                // Si on augmente le délai et qu'on est en mode délai
                if (newDelay > oldDelay)
                {
                    // Montrer l'overlay de chargement
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        BufferLoadingOverlay.IsVisible = true;
                        BufferProgressBar.Progress = 0;
                        BufferProgressLabel.Text = "0%";
                    });

                    _isBufferFilling = true;
                    _bufferStartTime = DateTime.Now;

                    // Appliquer le nouveau délai
                    ((Controls.DelayedCameraView)CameraView).DelaySeconds = newDelay;

                    // Démarrer le remplissage du buffer
                    StartBufferFillProgress();

                    // Attendre la différence de temps
                    var waitTime = (newDelay - oldDelay) * 1000;
                    await Task.Delay(waitTime);

                    _isBufferFilling = false;

                    // Cacher l'indicateur de chargement
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        BufferLoadingOverlay.IsVisible = false;
                    });

                    LogService.Success("CameraPage", $"✅ Buffer rempli pour {newDelay}s");
                }
                else
                {
                    // Changement instantané si on réduit le délai
                    ((Controls.DelayedCameraView)CameraView).DelaySeconds = newDelay;
                }

                UpdateStatus($"En cours (délai: {newDelay}s)");
            }
            else
            {
                // Si on n'est pas en mode démarré, juste stocker la valeur
                // Elle sera appliquée quand l'utilisateur appuiera sur Démarrer
                LogService.Info("CameraPage", $"💡 Délai configuré à {newDelay}s (sera appliqué au démarrage)");
            }

            _previousDelay = newDelay;
        }

        private async void OnStartStopClicked(object? sender, EventArgs e)
        {
            if (_isRunning)
            {
                StopCamera();
            }
            else
            {
                await StartDelayedMode();
            }
        }

        private void OnFpsButtonClicked(object? sender, EventArgs e)
        {
            if (FpsPicker.IsEnabled)
            {
                UpdateFpsPopupSelection();
                MainThread.BeginInvokeOnMainThread(() => FpsPopup.IsVisible = true);
            }
        }

        private async Task StartLivePreview()
        {
            LogService.Info("CameraPage", "📷 Démarrage aperçu en direct...");
            UpdateStatus("Aperçu en direct");

#if ANDROID
            await StartAndroidCamera(isLivePreview: true);
#else
            UpdateStatus("Caméra disponible uniquement sur Android");
#endif
        }

        private async Task StartDelayedMode()
        {
            LogService.Info("CameraPage", "🎬 Démarrage de la caméra avec délai...");

            _isRunning = true;
            _previousDelay = _delaySeconds;

            // Mettre à jour l'icône du bouton
            MainThread.BeginInvokeOnMainThread(() =>
            {
                PlayIcon.IsVisible = false;
                StopIcon.IsVisible = true;
                StartStopLabel.Text = "Arrêter";
            });

            // Montrer l'indicateur de chargement
            MainThread.BeginInvokeOnMainThread(() =>
            {
                BufferLoadingOverlay.IsVisible = true;
                BufferProgressBar.Progress = 0;
                BufferProgressLabel.Text = "0%";
            });

            _isBufferFilling = true;
            _bufferStartTime = DateTime.Now;

            // Basculer en mode délai
            ((Controls.DelayedCameraView)CameraView).DelaySeconds = _delaySeconds;

            // Démarrer le remplissage du buffer
            StartBufferFillProgress();

            // Attendre que le buffer soit rempli
            await Task.Delay(_delaySeconds * 1000);

            _isBufferFilling = false;

            // Cacher l'indicateur de chargement
            MainThread.BeginInvokeOnMainThread(() =>
            {
                BufferLoadingOverlay.IsVisible = false;
                TimerLabel.IsVisible = true;
            });

            // Démarrer le chronomètre
            _startTime = DateTime.Now;
            _timer = new System.Threading.Timer(UpdateTimer, null, 0, 100);

            UpdateStatus($"En cours (délai: {_delaySeconds}s)");
            LogService.Success("CameraPage", "✅ Mode délai activé");
        }

        private void StartBufferFillProgress()
        {
            Task.Run(async () =>
            {
                while (_isBufferFilling)
                {
                    var elapsed = (DateTime.Now - _bufferStartTime).TotalSeconds;
                    var progress = Math.Min(elapsed / _delaySeconds, 1.0);

                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        BufferProgressBar.Progress = progress;
                        BufferProgressLabel.Text = $"{(int)(progress * 100)}%";
                    });

                    await Task.Delay(50);
                }
            });
        }

        private void UpdateTimer(object? _)
        {
            var elapsed = DateTime.Now - _startTime;
            var timeText = $"{elapsed:hh\\:mm\\:ss}";

            MainThread.BeginInvokeOnMainThread(() =>
            {
                TimerLabel.Text = timeText;
            });
        }

        private void StopCamera()
        {
            LogService.Info("CameraPage", "⏹️ Arrêt de la caméra");

            _timer?.Dispose();
            _timer = null;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                TimerLabel.IsVisible = false;
                BufferLoadingOverlay.IsVisible = false;
            });

            if (_isRunning)
            {
                _isRunning = false;

                UpdateStatus("Arrêté");

                MainThread.BeginInvokeOnMainThread(() =>
                {
                    PlayIcon.IsVisible = true;
                    StopIcon.IsVisible = false;
                    StartStopLabel.Text = "Démarrer";
                });

                LogService.Info("CameraPage", "✅ Mode caméra arrêté");
            }

#if ANDROID
            StopAndroidCamera();
#endif
        }

#if ANDROID
        private async Task StartAndroidCamera(bool isLivePreview = false)
        {
            try
            {
                var context = Platform.CurrentActivity;
                if (context == null)
                {
                    LogService.Error("CameraPage", "Context Android non disponible");
                    return;
                }

                var cameraManager = (CameraManager?)context.GetSystemService(Android.Content.Context.CameraService);
                if (cameraManager == null)
                {
                    LogService.Error("CameraPage", "CameraManager non disponible");
                    return;
                }

                // Trouver la caméra frontale
                string? frontCameraId = null;
                CameraCharacteristics? frontCameraCharacteristics = null;
                foreach (var id in cameraManager.GetCameraIdList() ?? [])
                {
                    var characteristics = cameraManager.GetCameraCharacteristics(id);
                    var facing = (characteristics?.Get(CameraCharacteristics.LensFacing) as Java.Lang.Integer)?.IntValue();

                    if (facing == (int)LensFacing.Front)
                    {
                        frontCameraId = id;
                        frontCameraCharacteristics = characteristics;
                        break;
                    }
                }

                if (string.IsNullOrEmpty(frontCameraId) || frontCameraCharacteristics == null)
                {
                    LogService.Error("CameraPage", "Caméra frontale non trouvée");
                    UpdateStatus("Caméra frontale introuvable");
                    return;
                }

                // Récupérer l'orientation du capteur (90, 180, 270, etc.)
                var sensorOrientationObj = frontCameraCharacteristics.Get(CameraCharacteristics.SensorOrientation) as Java.Lang.Integer;
                _sensorOrientation = sensorOrientationObj?.IntValue() ?? 0;
                LogService.Info("CameraPage", $"📦 Orientation capteur: {_sensorOrientation}°");

                LogService.Success("CameraPage", $"✅ Caméra frontale trouvée: {frontCameraId}");

                // Vérifier qu'aucune fermeture n'est en cours
                if (_cameraClosing)
                {
                    LogService.Warning("CameraPage", "⚠️ Fermeture caméra en cours, abandon démarrage");
                    return;
                }

                // Vérifier si une caméra est déjà ouverte
                if (_cameraDevice != null)
                {
                    LogService.Warning("CameraPage", "⚠️ Caméra déjà ouverte, fermeture d'abord");
                    StopAndroidCamera();
                    await Task.Delay(500);
                }

                LogService.Info("CameraPage", "🔧 Préparation ouverture caméra...");

                // Créer un HandlerThread dédié pour les callbacks Camera2 (évite les crashs mutex)
                _cameraThread = new Android.OS.HandlerThread("CameraBackground");
                _cameraThread.Start();
                _cameraHandler = new Android.OS.Handler(_cameraThread.Looper!);

                // Créer l'ImageReader en YUV_420_888 : pas de décodage JPEG → encode directement
                // Buffer de 8 images pour absorber les bursts à 240 fps
                _imageReader = ImageReader.NewInstance(1280, 720, Android.Graphics.ImageFormatType.Yuv420888, 8);
                _imageReader.SetOnImageAvailableListener(new ImageAvailableListener(OnImageAvailable), _cameraHandler);
                _surface = _imageReader.Surface;

                LogService.Info("CameraPage", "📸 ImageReader créé (1280x720, YUV_420_888, buffer 8)");

                // Définir le délai initial (0 pour aperçu direct)
                if (isLivePreview)
                {
                    ((Controls.DelayedCameraView)CameraView).DelaySeconds = 0;
                }

                // Ouvrir la caméra
                var callback = new CameraStateCallback(
                    onOpened: device =>
                    {
                        _cameraDevice = device;
                        LogService.Success("CameraPage", "✅ Caméra ouverte avec succès");
                        CreateCaptureSession();
                    },
                    onDisconnected: device =>
                    {
                        LogService.Warning("CameraPage", "⚠️ Caméra déconnectée");
                        device.Close();
                        _cameraDevice = null;
                    },
                    onError: (device, error) =>
                    {
                        LogService.Error("CameraPage", $"Erreur caméra: {error}");
                        var errorMsg = error switch
                        {
                            CameraError.CameraInUse => "Caméra en cours d'utilisation",
                            CameraError.MaxCamerasInUse => "Trop de caméras ouvertes",
                            CameraError.CameraDisabled => "Caméra désactivée par politique système",
                            CameraError.CameraDevice => "Erreur matériel caméra",
                            CameraError.CameraService => "Service caméra Android en échec",
                            _ => $"Erreur caméra: {error}"
                        };
                        UpdateStatus(errorMsg, autoClear: false);
                        device.Close();
                        _cameraDevice = null;

                        // Si CameraDisabled, attendre et réessayer UNE SEULE fois
                        if (error == CameraError.CameraDisabled && _cameraRetryCount < 1)
                        {
                            _cameraRetryCount++;
                            LogService.Warning("CameraPage", $"Réessai ouverture caméra dans 2s... (tentative {_cameraRetryCount})");
                            Task.Delay(2000).ContinueWith(_ =>
                            {
                                MainThread.BeginInvokeOnMainThread(async () =>
                                {
                                    await StartLivePreview();
                                });
                            });
                        }
                        else if (error == CameraError.CameraDisabled)
                        {
                            LogService.Error("CameraPage", "❌ Échec réouverture caméra après retry - redémarrez l'app");
                            UpdateStatus("Caméra bloquée - relancez l'app", autoClear: false);
                        }
                    },
                    onClosed: device =>
                    {
                        LogService.Info("CameraPage", "✅ Caméra hardware libérée (OnClosed)");
                        _cameraClosing = false;
                    }
                );

                LogService.Info("CameraPage", $"📞 Appel OpenCamera({frontCameraId})...");
                cameraManager.OpenCamera(frontCameraId, callback, _cameraHandler);
            }
            catch (System.Exception ex)
            {
                LogService.Error("CameraPage", $"Exception StartAndroidCamera: {ex.Message}");
                UpdateStatus($"Erreur: {ex.Message}");
            }
        }

        private void CreateCaptureSession()
        {
            try
            {
                if (_cameraDevice == null || _surface == null)
                {
                    LogService.Error("CameraPage", "Camera ou surface null");
                    return;
                }

                var callback = new CameraCaptureSessionCallback(
                    onConfigured: session =>
                    {
                        _captureSession = session;
                        LogService.Success("CameraPage", "✅ Session de capture créée");
                        StartRepeatingRequest();
                    },
                    onConfigureFailed: session =>
                    {
                        LogService.Error("CameraPage", "❌ Échec de configuration de la session");
                        UpdateStatus("Échec configuration session");
                    }
                );

                if (Android.OS.Build.VERSION.SdkInt >= Android.OS.BuildVersionCodes.R)
                {
#pragma warning disable CA1416
                    var outputConfig = new Android.Hardware.Camera2.Params.OutputConfiguration(_surface);
                    var sessionConfig = new Android.Hardware.Camera2.Params.SessionConfiguration(
                        (int)Android.Hardware.Camera2.Params.SessionType.Regular,
                        [outputConfig],
                        new HandlerExecutor(_cameraHandler!),
                        callback
                    );
                    _cameraDevice.CreateCaptureSession(sessionConfig);
#pragma warning restore CA1416
                }
                else
                {
#pragma warning disable CA1422
                    _cameraDevice.CreateCaptureSession(
                        [_surface],
                        callback,
                        _cameraHandler
                    );
#pragma warning restore CA1422
                }
            }
            catch (System.Exception ex)
            {
                LogService.Error("CameraPage", $"Exception CreateCaptureSession: {ex.Message}");
            }
        }

        private void StartRepeatingRequest()
        {
            try
            {
                if (_cameraDevice == null || _captureSession == null || _surface == null)
                {
                    LogService.Error("CameraPage", "Camera, session ou surface null");
                    return;
                }

                var requestBuilder = _cameraDevice.CreateCaptureRequest(CameraTemplate.Preview);
                requestBuilder?.AddTarget(_surface);

                if (requestBuilder != null)
                {
                    // Appliquer le FPS sélectionné
                    requestBuilder.Set(CaptureRequest.ControlAeTargetFpsRange!,
                        new Android.Util.Range(Java.Lang.Integer.ValueOf(_selectedFps), Java.Lang.Integer.ValueOf(_selectedFps)));

                    _captureSession.SetRepeatingRequest(requestBuilder.Build(), null, _cameraHandler);
                    LogService.Success("CameraPage", $"✅ Capture continue démarrée à {_selectedFps} fps");

                    // Afficher le bon message selon l'état
                    if (_isRunning)
                    {
                        UpdateStatus($"En cours (délai: {_delaySeconds}s) - {_selectedFps} fps");
                    }
                    else
                    {
                        UpdateStatus($"Aperçu en direct - {_selectedFps} fps");
                    }
                }
            }
            catch (System.Exception ex)
            {
                LogService.Error("CameraPage", $"Exception StartRepeatingRequest: {ex.Message}");
            }
        }

        private void UpdateCameraFps(int fps)
        {
            try
            {
                if (_cameraDevice == null || _captureSession == null || _surface == null)
                {
                    LogService.Warning("CameraPage", "Camera non initialisée, FPS sera appliqué au prochain démarrage");
                    return;
                }

                // Arrêter la capture actuelle
                _captureSession.StopRepeating();

                // Redémarrer avec le nouveau FPS
                var requestBuilder = _cameraDevice.CreateCaptureRequest(CameraTemplate.Preview);
                requestBuilder?.AddTarget(_surface);

                if (requestBuilder != null)
                {
                    requestBuilder.Set(CaptureRequest.ControlAeTargetFpsRange!,
                        new Android.Util.Range(Java.Lang.Integer.ValueOf(fps), Java.Lang.Integer.ValueOf(fps)));

                    _captureSession.SetRepeatingRequest(requestBuilder.Build(), null, _cameraHandler);
                    LogService.Success("CameraPage", $"✅ FPS de capture mis à jour: {fps} fps");

                    // Mettre à jour le statut
                    if (_isRunning)
                    {
                        UpdateStatus($"En cours (délai: {_delaySeconds}s) - {fps} fps");
                    }
                    else
                    {
                        UpdateStatus($"Aperçu en direct - {fps} fps");
                    }
                }
            }
            catch (System.Exception ex)
            {
                LogService.Error("CameraPage", $"Erreur mise à jour FPS: {ex.Message}");
            }
        }

        private void OnImageAvailable(ImageReader reader)
        {
            if (_cameraClosing || _cameraDevice == null) return;

            try
            {
                var image = reader?.AcquireNextImage();
                if (image == null) return;

                try
                {
                    // Extraire les 3 plans YUV_420_888 et les assembler en NV21
                    // NV21 = plan Y (W×H) + plan VU entrelacé (W×H/2)
                    var planes = image.GetPlanes();
                    if (planes == null || planes.Length < 3) return;

                    int width  = image.Width;
                    int height = image.Height;
                    int ySize  = width * height;
                    int uvSize = ySize / 2;

                    var yBuffer  = planes[0].Buffer;
                    var uBuffer  = planes[1].Buffer;
                    var vBuffer  = planes[2].Buffer;

                    if (yBuffer == null || uBuffer == null || vBuffer == null) return;

                    var nv21 = new byte[ySize + uvSize];

                    // Plan Y (luminance)
                    yBuffer.Get(nv21, 0, Math.Min(yBuffer.Remaining(), ySize));

                    // Plans U/V → entrelacé VU (NV21)
                    // pixelStride == 1 → plans contigus (format planaire)
                    // pixelStride == 2 → déjà entrelacé UV ou VU
                    int vRemaining = vBuffer.Remaining();
                    int uRemaining = uBuffer.Remaining();
                    int uvPixelStride = planes[1].PixelStride;

                    if (uvPixelStride == 2)
                    {
                        // Déjà entrelacé (NV12 ou NV21), copier directement
                        vBuffer.Get(nv21, ySize, Math.Min(vRemaining, uvSize));
                    }
                    else
                    {
                        // Planaire I420 → entrelacer V puis U
                        byte[] vBytes = new byte[vRemaining];
                        byte[] uBytes = new byte[uRemaining];
                        vBuffer.Get(vBytes);
                        uBuffer.Get(uBytes);
                        int halfW = width / 2;
                        int halfH = height / 2;
                        int idx = ySize;
                        for (int row = 0; row < halfH; row++)
                        {
                            for (int col = 0; col < halfW; col++)
                            {
                                int srcIdx = row * halfW + col;
                                nv21[idx++] = srcIdx < vBytes.Length ? vBytes[srcIdx] : (byte)128;
                                nv21[idx++] = srcIdx < uBytes.Length ? uBytes[srcIdx] : (byte)128;
                            }
                        }
                    }

                    // Pour l'aperçu : envoyer la frame NV21 (le SurfaceView sait la décoder)
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        ((Controls.DelayedCameraView)CameraView).EnqueueFrame(nv21);
                    });

                    // Pour l'enregistrement : toutes les frames sans exception
                    if (_isRecording && _recordingService != null)
                    {
                        _recordingService.EnqueueFrame(nv21);
                    }
                }
                finally
                {
                    image.Close();
                }
            }
            catch (System.Exception ex)
            {
                LogService.Error("CameraPage", $"Erreur capture frame: {ex.Message}");
            }
        }

        private void StopAndroidCamera()
        {
            _cameraClosing = true;
            try
            {
                try { _captureSession?.StopRepeating(); } catch { }
                try { _captureSession?.Close(); } catch { }
                _captureSession = null;

                try { _cameraDevice?.Close(); } catch { }
                _cameraDevice = null;

                try { _imageReader?.Close(); } catch { }
                _imageReader = null;

                try { _surface?.Release(); } catch { }
                _surface = null;

                // Arrêter le thread caméra proprement
                if (_cameraThread != null)
                {
                    _cameraThread.QuitSafely();
                    _cameraThread.Join(1000); // Augmenter timeout à 1s
                    _cameraThread = null;
                    _cameraHandler = null;
                }

                LogService.Info("CameraPage", "🛑 Caméra Android arrêtée (attente callback OnClosed)");
                // _cameraClosing sera remis à false dans le callback OnClosed de CameraStateCallback
            }
            catch (System.Exception ex)
            {
                LogService.Error("CameraPage", $"Erreur arrêt caméra: {ex.Message}");
                _cameraClosing = false; // Sécurité : en cas d'exception, on ne reste pas bloqué
            }
        }

        // Callbacks Camera2
        private class CameraStateCallback(
            Action<CameraDevice> onOpened,
            Action<CameraDevice> onDisconnected,
            Action<CameraDevice, CameraError> onError,
            Action<CameraDevice>? onClosed = null) : CameraDevice.StateCallback
        {
            public override void OnOpened(CameraDevice camera) => onOpened(camera);
            public override void OnDisconnected(CameraDevice camera) => onDisconnected(camera);
            public override void OnError(CameraDevice camera, [GeneratedEnum] CameraError error) => onError(camera, error);
            public override void OnClosed(CameraDevice camera) => onClosed?.Invoke(camera);
        }

        private class CameraCaptureSessionCallback(
            Action<CameraCaptureSession> onConfigured,
            Action<CameraCaptureSession> onConfigureFailed) : CameraCaptureSession.StateCallback
        {
            public override void OnConfigured(CameraCaptureSession session) => onConfigured(session);
            public override void OnConfigureFailed(CameraCaptureSession session) => onConfigureFailed(session);
        }

        private class ImageAvailableListener(Action<ImageReader> onImageAvailable) : Java.Lang.Object, ImageReader.IOnImageAvailableListener
        {
            public void OnImageAvailable(ImageReader? reader)
            {
                if (reader != null)
                    onImageAvailable(reader);
            }
        }

        private class HandlerExecutor(Android.OS.Handler handler) : Java.Lang.Object, Java.Util.Concurrent.IExecutor
        {
            public void Execute(Java.Lang.IRunnable? command)
            {
                if (command != null)
                    handler.Post(command);
            }
        }
#endif

        // Gestion de l'enregistrement vidéo
        private void OnFpsChanged(object? sender, EventArgs e)
        {
            if (FpsPicker.SelectedIndex < 0) return;

            var fpsValues = new[] { 30, 60, 120, 240 };
            _selectedFps = fpsValues[FpsPicker.SelectedIndex];

            // Mettre à jour le label FPS
            MainThread.BeginInvokeOnMainThread(() =>
            {
                FpsLabel.Text = $"{_selectedFps} fps";

                // Appliquer le FPS au rendu vidéo
                ((Controls.DelayedCameraView)CameraView).SetTargetFps(_selectedFps);
            });

#if ANDROID
            // Mettre à jour le FPS de capture de la caméra
            UpdateCameraFps(_selectedFps);
#endif

            LogService.Info("CameraPage", $"📊 FPS sélectionné: {_selectedFps} (rendu + capture)");
        }

        private void OnFpsPopupItemClicked(object? sender, EventArgs e)
        {
            if (e is TappedEventArgs tapped && tapped.Parameter is string param && int.TryParse(param, out var fps))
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

            var fpsValues = new[] { 30, 60, 120, 240 };
            FpsPicker.SelectedIndex = Array.IndexOf(fpsValues, fps);

            MainThread.BeginInvokeOnMainThread(() =>
            {
                FpsLabel.Text = $"{fps} fps";
                ((Controls.DelayedCameraView)CameraView).SetTargetFps(fps);
            });

#if ANDROID
            UpdateCameraFps(fps);
#endif
            LogService.Info("CameraPage", $"📊 FPS sélectionné: {fps} (rendu + capture)");
        }

        private void UpdateFpsPopupSelection()
        {
            var selected = "#455A64";
            var unselected = "#90A4AE";

            MainThread.BeginInvokeOnMainThread(() =>
            {
                FpsOption30.BackgroundColor  = Color.FromArgb(_selectedFps == 30  ? selected : unselected);
                FpsOption60.BackgroundColor  = Color.FromArgb(_selectedFps == 60  ? selected : unselected);
                FpsOption120.BackgroundColor = Color.FromArgb(_selectedFps == 120 ? selected : unselected);
                FpsOption240.BackgroundColor = Color.FromArgb(_selectedFps == 240 ? selected : unselected);
            });
        }

        private async void OnRecordClicked(object? sender, EventArgs e)
        {
            if (_isRecording)
            {
                await StopRecording();
            }
            else
            {
                await StartRecording();
            }
        }

        private async Task StartRecording()
        {
            try
            {
#if ANDROID
                if (_recordingService == null)
                {
                    _recordingService = new Platforms.Android.VideoRecordingService(Platform.CurrentActivity!);
                    _recordingService.StatusChanged += (s, msg) =>
                    {
                        LogService.Info("Recording", msg);
                        // Messages du service d'enregistrement : auto-clear sauf si c'est un message de démarrage
                        bool isPermanent = msg.Contains("démarré") || msg.Contains("Enregistrement démarré");
                        UpdateStatus(msg, autoClear: !isPermanent);
                    };
                }

                var success = await _recordingService.StartRecording(_selectedFps, 1280, 720, _sensorOrientation);

                if (success)
                {
                    _isRecording = true;
                    _recordingStartTime = DateTime.Now;

                    // Mettre à jour l'icône du bouton
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        RecIcon.IsVisible = false;
                        RecStopIcon.IsVisible = true; // mode stop
                        RecordingDurationLabel.IsVisible = true;
                        FpsPicker.IsEnabled = false;
                    });

                    // Démarrer le timer d'enregistrement
                    _recordingTimer = new System.Threading.Timer(UpdateRecordingDuration, null, 0, 100);

                    LogService.Success("CameraPage", $"🎥 Enregistrement démarré à {_selectedFps} fps");
                }
                else
                {
                    await DisplayAlertAsync("Erreur", "Impossible de démarrer l'enregistrement", "OK");
                }
#else
                await DisplayAlertAsync("Non supporté", "L'enregistrement n'est disponible que sur Android", "OK");
#endif
            }
            catch (Exception ex)
            {
                LogService.Error("CameraPage", $"Erreur démarrage enregistrement: {ex.Message}");
                await DisplayAlertAsync("Erreur", ex.Message, "OK");
            }
        }

        private async Task StopRecording()
        {
            try
            {
                _recordingTimer?.Dispose();
                _recordingTimer = null;

#if ANDROID
                if (_recordingService != null)
                {
                    // Afficher l'overlay AVANT d'appeler StopRecording (qui prend du temps)
                    MainThread.BeginInvokeOnMainThread(() => SavingOverlay.IsVisible = true);

                    // Laisser l'UI se rafraîchir
                    await Task.Delay(50);

                    var outputPath = await _recordingService.StopRecording();
                    _isRecording = false;

                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        SavingOverlay.IsVisible = false;
                        RecIcon.IsVisible = true;
                        RecStopIcon.IsVisible = false; // mode record
                        RecordingDurationLabel.IsVisible = false;
                        RecordingDurationLabel.Text = "0s";
                        FpsPicker.IsEnabled = true;
                    });

                    if (!string.IsNullOrEmpty(outputPath))
                    {
                        await ShowRecordingSavedPopup(System.IO.Path.GetFileName(outputPath), success: true);
                        LogService.Success("CameraPage", $"✅ Vidéo sauvegardée: {outputPath}");
                    }
                    else
                    {
                        await ShowRecordingSavedPopup(string.Empty, success: false, errorMessage: "Impossible de sauvegarder la vidéo");
                        LogService.Error("CameraPage", "❌ Chemin de sortie vide après arrêt enregistrement");
                    }
                }
#endif
            }
            catch (Exception ex)
            {
                MainThread.BeginInvokeOnMainThread(() => SavingOverlay.IsVisible = false);
                LogService.Error("CameraPage", $"Erreur arrêt enregistrement: {ex.Message}");
                await ShowRecordingSavedPopup(string.Empty, success: false, errorMessage: ex.Message);
            }
        }

        private void UpdateRecordingDuration(object? _)
        {
            if (!_isRecording) return;

            var duration = DateTime.Now - _recordingStartTime;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                RecordingDurationLabel.Text = $"{duration:hh\\:mm\\:ss}";
            });
        }

        private TaskCompletionSource<bool>? _recordingSavedPopupTcs;

        private Task ShowRecordingSavedPopup(string fileName, bool success = true, string? errorMessage = null)
        {
            _recordingSavedPopupTcs = new TaskCompletionSource<bool>();
            MainThread.BeginInvokeOnMainThread(() =>
            {
                RecordingSuccessIcon.IsVisible = success;
                RecordingFailIcon.IsVisible = !success;
                RecordingSavedTitleLabel.Text = success ? "Enregistrement terminé" : "Échec de l'enregistrement";
                RecordingSavedTitleLabel.TextColor = success ? Color.FromArgb("#1A1A2E") : Color.FromArgb("#C62828");
                RecordingSavedSubtitleLabel.Text = success ? "Vidéo sauvegardée dans la galerie" : (errorMessage ?? "Une erreur est survenue");
                RecordingSavedFileBorder.IsVisible = success;
                RecordingSavedFileLabel.Text = fileName;
                RecordingSavedPopup.IsVisible = true;
            });
            return _recordingSavedPopupTcs.Task;
        }

        private void OnRecordingSavedPopupOkClicked(object? sender, EventArgs e)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                RecordingSavedPopup.IsVisible = false;
            });
            _recordingSavedPopupTcs?.TrySetResult(true);
        }

        private void UpdateStatus(string message, bool autoClear = false)
        {
            // Supprimer uniquement les emojis (Unicode > U+1F000), garder lettres accentuées
            var cleanMessage = System.Text.RegularExpressions.Regex.Replace(
                message,
                @"[\uD800-\uDFFF]|\p{So}|\p{Cs}",
                ""
            ).Trim();

            MainThread.BeginInvokeOnMainThread(() =>
            {
                StatusLabel.Text = cleanMessage;
            });

            // Annuler le timer précédent
            _statusClearTimer?.Dispose();
            _statusClearTimer = null;

            // Si autoClear, effacer après 3 secondes
            if (autoClear)
            {
                _statusClearTimer = new System.Threading.Timer(_ =>
                {
                    MainThread.BeginInvokeOnMainThread(() => StatusLabel.Text = "");
                    _statusClearTimer?.Dispose();
                    _statusClearTimer = null;
                }, null, 3000, System.Threading.Timeout.Infinite);
            }
        }
    }
}
