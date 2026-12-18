using Delay_Cam.Services;
using Microsoft.Maui.Handlers;

#if ANDROID
using Delay_Cam.Platforms.Android.Camera;
#endif

namespace Delay_Cam.Controls
{
    /// <summary>
    /// Contrôle d'aperçu caméra avec délai.
    ///
    /// Côté Android, il délègue tout le pipeline (capture Camera2, buffer circulaire,
    /// rendu OpenGL) au handler : aucun traitement d'image ne transite par le thread UI.
    /// </summary>
    public class DelayedCameraView : View
    {
        public static readonly BindableProperty DelaySecondsProperty = BindableProperty.Create(
            nameof(DelaySeconds),
            typeof(int),
            typeof(DelayedCameraView),
            5);

        public static readonly BindableProperty CaptureFpsProperty = BindableProperty.Create(
            nameof(CaptureFps),
            typeof(int),
            typeof(DelayedCameraView),
            30);

        /// <summary>Délai d'affichage, en secondes.</summary>
        public int DelaySeconds
        {
            get => (int)GetValue(DelaySecondsProperty);
            set => SetValue(DelaySecondsProperty, value);
        }

        /// <summary>Cadence de capture demandée (30, 60, 120, 240…).</summary>
        public int CaptureFps
        {
            get => (int)GetValue(CaptureFpsProperty);
            set => SetValue(CaptureFpsProperty, value);
        }

        /// <summary>Délai maximal atteignable compte tenu du budget mémoire du buffer.</summary>
        public int MaxDelaySeconds => DelayCamSettings.MaxDelaySeconds;

        public bool IsRunning => AndroidHandler?.IsEngineRunning ?? false;

        public bool IsRecording => AndroidHandler?.IsEngineRecording ?? false;

        public event EventHandler<string>? StatusChanged;

        public event EventHandler? PreviewReady;

        internal void NotifyStatusChanged(string status) => StatusChanged?.Invoke(this, status);

        internal void NotifyPreviewReady() => PreviewReady?.Invoke(this, EventArgs.Empty);

#if ANDROID
        private DelayedCameraViewHandler? AndroidHandler => Handler as DelayedCameraViewHandler;
#else
        private object? AndroidHandler => null;
#endif

        /// <summary>
        /// Demande de démarrage. Mémorisée car OnAppearing de la page peut s'exécuter
        /// **avant** que MAUI n'attache le handler (donc avant l'existence du moteur) :
        /// le handler rejoue la demande dans ConnectHandler.
        /// </summary>
        internal bool StartRequested { get; private set; }

        /// <summary>Ouvre la caméra et démarre l'aperçu (permission déjà accordée).</summary>
        public void Start()
        {
            StartRequested = true;

            if (AndroidHandler == null)
            {
                AppLog.Warn("Pipeline",
                    "Start() demandé avant l'attachement du handler : démarrage différé");
                return;
            }

            AndroidHandler.StartPreview();
        }

        /// <summary>Libère la caméra et le thread de capture.</summary>
        public void Stop()
        {
            StartRequested = false;
            AndroidHandler?.StopPreview();
        }

        /// <summary>Démarre l'enregistrement MP4.</summary>
        public bool StartRecording() => AndroidHandler?.StartRecording() ?? false;

        /// <summary>Bascule entre caméra frontale et dorsale.</summary>
        public void SwitchCamera() => AndroidHandler?.SwitchCamera();

        /// <summary>Fait pivoter l'aperçu de 90° (correction d'orientation du capteur).</summary>
        public void RotatePreview() => AndroidHandler?.RotatePreview();

        /// <summary>Arrête l'enregistrement et retourne le chemin du fichier (null en cas d'échec).</summary>
        public Task<string?> StopRecordingAsync() =>
            AndroidHandler?.StopRecordingAsync() ?? Task.FromResult<string?>(null);
    }

#if ANDROID
    public class DelayedCameraViewHandler : ViewHandler<DelayedCameraView, GlDelayPreviewView>
    {
        public static readonly IPropertyMapper<DelayedCameraView, DelayedCameraViewHandler> Mapper =
            new PropertyMapper<DelayedCameraView, DelayedCameraViewHandler>(ViewHandler.ViewMapper)
            {
                [nameof(DelayedCameraView.DelaySeconds)] = MapDelaySeconds,
                [nameof(DelayedCameraView.CaptureFps)] = MapCaptureFps
            };

        private CameraEngine? _engine;

        public DelayedCameraViewHandler() : base(Mapper)
        {
        }

        public bool IsEngineRunning => _engine?.IsRunning == true;

        public bool IsEngineRecording => _engine?.IsRecording == true;

        protected override GlDelayPreviewView CreatePlatformView() => new(Context);

        protected override void ConnectHandler(GlDelayPreviewView platformView)
        {
            base.ConnectHandler(platformView);

            EnsureEngine(platformView);

            // La page a pu appeler Start() avant l'attachement du handler : on rejoue.
            if (VirtualView?.StartRequested == true)
            {
                AppLog.Info("Pipeline",
                    "Handler attaché après la demande de démarrage : lancement de l'aperçu");
                StartPreview();
            }
        }

        private void EnsureEngine(GlDelayPreviewView platformView)
        {
            if (_engine != null) return;

            AppLog.Info("Pipeline", "Création du moteur caméra (handler MAUI)");

            _engine = new CameraEngine(Context);
            _engine.StatusChanged += OnEngineStatusChanged;
            _engine.PreviewReady += OnEnginePreviewReady;
            _engine.CameraChanged += OnEngineCameraChanged;

            CameraLifecycleBridge.Attach(_engine);

            ApplyProperties();

            platformView.Engine = _engine;
            UpdatePreviewOrientation();
        }

        /// <summary>Répercute orientation capteur + correction (dorsale « à l'envers »).</summary>
        private void UpdatePreviewOrientation()
        {
            if (PlatformView == null || _engine == null) return;

            PlatformView.SetOrientation(_engine.SensorOrientation, _engine.PreviewRotationOffset);
        }

        private void OnEngineCameraChanged(object? sender, EventArgs e)
        {
            MainThread.BeginInvokeOnMainThread(UpdatePreviewOrientation);
        }

        protected override void DisconnectHandler(GlDelayPreviewView platformView)
        {
            platformView.Engine = null;

            if (_engine != null)
            {
                CameraLifecycleBridge.Detach(_engine);
                _engine.StatusChanged -= OnEngineStatusChanged;
                _engine.PreviewReady -= OnEnginePreviewReady;
                _engine.CameraChanged -= OnEngineCameraChanged;
                _engine.Dispose();
                _engine = null;
            }

            base.DisconnectHandler(platformView);
        }

        public void StartPreview()
        {
            var platformView = PlatformView;
            if (platformView == null)
            {
                AppLog.Error("Pipeline", "StartPreview sans vue de plateforme (aperçu impossible)");
                return;
            }

            EnsureEngine(platformView);

            if (_engine == null)
            {
                AppLog.Error("Pipeline", "Moteur caméra indisponible : aperçu impossible");
                return;
            }

            AppLog.Info("Pipeline",
                $"StartPreview : délai={VirtualView?.DelaySeconds}s, fps={VirtualView?.CaptureFps}");

            ApplyProperties();
            _engine.Start();

            UpdatePreviewOrientation();
        }

        public void SwitchCamera()
        {
            AppLog.Info("Pipeline", "Bascule caméra demandée depuis l'UI");
            _engine?.ToggleCamera();
        }

        public void RotatePreview()
        {
            AppLog.Info("Pipeline", "Rotation de l'aperçu demandée depuis l'UI");
            _engine?.RotatePreview();
        }

        public void StopPreview() => _engine?.Stop();

        public bool StartRecording() => _engine?.StartRecording() ?? false;

        public Task<string?> StopRecordingAsync() =>
            _engine?.StopRecordingAsync() ?? Task.FromResult<string?>(null);

        private void ApplyProperties()
        {
            if (_engine == null || VirtualView == null) return;

            _engine.SetDelaySeconds(VirtualView.DelaySeconds);
            _engine.SetCaptureFps(VirtualView.CaptureFps);
        }

        private void OnEngineStatusChanged(object? sender, string message)
        {
            MainThread.BeginInvokeOnMainThread(() => VirtualView?.NotifyStatusChanged(message));
        }

        private void OnEnginePreviewReady(object? sender, EventArgs e)
        {
            MainThread.BeginInvokeOnMainThread(() => VirtualView?.NotifyPreviewReady());
        }

        private static void MapDelaySeconds(DelayedCameraViewHandler handler, DelayedCameraView view)
        {
            handler._engine?.SetDelaySeconds(view.DelaySeconds);
        }

        private static void MapCaptureFps(DelayedCameraViewHandler handler, DelayedCameraView view)
        {
            handler._engine?.SetCaptureFps(view.CaptureFps);
        }
    }
#elif IOS || MACCATALYST
    public class DelayedCameraViewHandler : ViewHandler<DelayedCameraView, UIKit.UIView>
    {
        public static readonly IPropertyMapper<DelayedCameraView, DelayedCameraViewHandler> Mapper =
            new PropertyMapper<DelayedCameraView, DelayedCameraViewHandler>(ViewHandler.ViewMapper);

        public DelayedCameraViewHandler() : base(Mapper)
        {
        }

        protected override UIKit.UIView CreatePlatformView() => new();
    }
#else
    public class DelayedCameraViewHandler : ViewHandler<DelayedCameraView, object>
    {
        public static readonly IPropertyMapper<DelayedCameraView, DelayedCameraViewHandler> Mapper =
            new PropertyMapper<DelayedCameraView, DelayedCameraViewHandler>(ViewHandler.ViewMapper);

        public DelayedCameraViewHandler() : base(Mapper)
        {
        }

        protected override object CreatePlatformView() => new();
    }
#endif
}
