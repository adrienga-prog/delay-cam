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
    /// <summary>
    /// Contrat entre la vue et son handler, indépendant de la plateforme.
    /// Android fournit l'implémentation réelle (Camera2 + OpenGL ES) ; Windows
    /// (maquette d'interface) et iOS/MacCatalyst fournissent des implémentations
    /// neutres. Auparavant la vue castait son handler en type concret côté Android et
    /// en « object » ailleurs, ce qui interdisait toute compilation sur les autres
    /// cibles (iOS, MacCatalyst, Windows).
    /// </summary>
    internal interface IDelayedCameraHandler
    {
        bool IsEngineRunning { get; }

        bool IsEngineRecording { get; }

        void StartPreview();

        void StopPreview();

        void SwitchCamera();

        void RotatePreview();

        bool StartRecording();

        Task<string?> StopRecordingAsync();

        /// <summary>Cadence maximale réellement tenue par la caméra active (0 = inconnue).</summary>
        int MaxSupportedFps { get; }

        /// <summary>Facteur de zoom minimal exposé par la caméra active (1 par défaut).</summary>
        float MinZoom { get; }

        /// <summary>Facteur de zoom maximal exposé par la caméra active (1 si inconnu).</summary>
        float MaxZoom { get; }

        /// <summary>Applique un facteur de zoom (changement d'objectif géré par le système).</summary>
        void SetZoom(float ratio);

        /// <summary>Impose la correction d'orientation de l'aperçu (0/90/180/270).</summary>
        void SetPreviewRotation(int degrees);

        /// <summary>Oublie les capacités haute cadence mémorisées sur l'appareil.</summary>
        void ResetHighSpeedMemory();

        /// <summary>
        /// Cadence **temporairement** retirée sur la caméra active (échecs à répétition),
        /// par opposition à « non prise en charge par le matériel ».
        /// </summary>
        bool IsFpsTemporarilyBlocked(int fps);
    }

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

        public bool IsRunning => NativeHandler?.IsEngineRunning ?? false;

        public bool IsRecording => NativeHandler?.IsEngineRecording ?? false;

        public event EventHandler<string>? StatusChanged;

        public event EventHandler? PreviewReady;

        internal void NotifyStatusChanged(string status) => StatusChanged?.Invoke(this, status);

        internal void NotifyPreviewReady() => PreviewReady?.Invoke(this, EventArgs.Empty);

        /// <summary>Cadence maximale réellement tenue par la caméra active (0 = inconnue).</summary>
        public int MaxSupportedFps => NativeHandler?.MaxSupportedFps ?? 0;

        /// <summary>Plage de zoom de la caméra active (1-1 si le zoom n'est pas exposé).</summary>
        public float MinZoom => NativeHandler?.MinZoom ?? 1f;

        public float MaxZoom => NativeHandler?.MaxZoom ?? 1f;

        /// <summary>Applique un facteur de zoom (le système change d'objectif si besoin).</summary>
        public void SetZoom(float ratio) => NativeHandler?.SetZoom(ratio);

        /// <summary>Émis quand les capacités de la caméra active ont été (re)lues.</summary>
        public event EventHandler? CameraCapabilitiesChanged;

        /// <summary>
        /// Émis quand la cadence demandée a été ramenée à une valeur tenable par la
        /// caméra (l'argument est la cadence réellement appliquée).
        /// </summary>
        public event EventHandler<int>? CaptureFpsAdjusted;

        internal void NotifyCameraCapabilitiesChanged() =>
            CameraCapabilitiesChanged?.Invoke(this, EventArgs.Empty);

        internal void NotifyCaptureFpsAdjusted(int fps) => CaptureFpsAdjusted?.Invoke(this, fps);

        /// <summary>Impose la correction d'orientation de l'aperçu (0/90/180/270).</summary>
        public void SetPreviewRotation(int degrees) => NativeHandler?.SetPreviewRotation(degrees);

        /// <summary>
        /// Oublie les cadences haute cadence mémorisées comme inutilisables sur cet appareil
        /// (menu Diagnostic). À utiliser après une mise à jour du firmware, ou si un
        /// « aperçu noir » venait d'une scène très sombre.
        /// </summary>
        public void ResetHighSpeedMemory() => NativeHandler?.ResetHighSpeedMemory();

        /// <summary>
        /// La cadence est-elle seulement **désactivée temporairement** sur cette caméra
        /// (échecs à répétition) ? Permet d'expliquer la différence dans l'interface.
        /// </summary>
        public bool IsFpsTemporarilyBlocked(int fps) =>
            NativeHandler?.IsFpsTemporarilyBlocked(fps) ?? false;

        /// <summary>Handler natif, quel que soit la plateforme (voir IDelayedCameraHandler).</summary>
        private IDelayedCameraHandler? NativeHandler => Handler as IDelayedCameraHandler;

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

            if (NativeHandler == null)
            {
                AppLog.Warn("Pipeline",
                    "Start() demandé avant l'attachement du handler : démarrage différé");
                return;
            }

            NativeHandler.StartPreview();
        }

        /// <summary>Libère la caméra et le thread de capture.</summary>
        public void Stop()
        {
            StartRequested = false;
            NativeHandler?.StopPreview();
        }

        /// <summary>Démarre l'enregistrement MP4.</summary>
        public bool StartRecording() => NativeHandler?.StartRecording() ?? false;

        /// <summary>Bascule entre caméra frontale et dorsale.</summary>
        public void SwitchCamera() => NativeHandler?.SwitchCamera();

        /// <summary>Fait pivoter l'aperçu de 90° (correction d'orientation du capteur).</summary>
        public void RotatePreview() => NativeHandler?.RotatePreview();

        /// <summary>Arrête l'enregistrement et retourne le chemin du fichier (null en cas d'échec).</summary>
        public Task<string?> StopRecordingAsync() =>
            NativeHandler?.StopRecordingAsync() ?? Task.FromResult<string?>(null);
    }

#if ANDROID
    public class DelayedCameraViewHandler
        : ViewHandler<DelayedCameraView, GlDelayPreviewView>, IDelayedCameraHandler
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

        public int MaxSupportedFps => _engine?.MaxSupportedFps ?? 0;

        public float MinZoom => _engine?.MinZoom ?? 1f;

        public float MaxZoom => _engine?.MaxZoom ?? 1f;

        public void SetZoom(float ratio) => _engine?.SetZoom(ratio);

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

            // Le moteur a besoin de la SurfaceTexture d'aperçu (consommée en texture
            // externe par le rendu) pour créer la session haute cadence acceptée par le HAL.
            _engine.HighSpeedSurfaceProvider = (width, height) => PlatformView?.GetHighSpeedSurface(width, height);

            _engine.StatusChanged += OnEngineStatusChanged;
            _engine.PreviewReady += OnEnginePreviewReady;
            _engine.CameraChanged += OnEngineCameraChanged;
            _engine.CapabilitiesChanged += OnEngineCapabilitiesChanged;
            _engine.CaptureFpsAdjusted += OnEngineCaptureFpsAdjusted;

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
            MainThread.BeginInvokeOnMainThread(() =>
            {
                // Nouvelle caméra (ou redémarrage de pipeline) : on repart d'un état de
                // rendu propre, sinon l'aperçu peut rester noir (ancienne frame/texture).
                PlatformView?.ResetPreviewState();
                UpdatePreviewOrientation();
            });
        }

        private void OnEngineCapabilitiesChanged(object? sender, EventArgs e)
        {
            MainThread.BeginInvokeOnMainThread(() => VirtualView?.NotifyCameraCapabilitiesChanged());
        }

        private void OnEngineCaptureFpsAdjusted(object? sender, int fps)
        {
            MainThread.BeginInvokeOnMainThread(() => VirtualView?.NotifyCaptureFpsAdjusted(fps));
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
                _engine.CapabilitiesChanged -= OnEngineCapabilitiesChanged;
                _engine.CaptureFpsAdjusted -= OnEngineCaptureFpsAdjusted;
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

        public void SetPreviewRotation(int degrees)
        {
            AppLog.Info("Pipeline", $"Rotation de l'aperçu fixée à {degrees}° depuis l'UI");
            _engine?.SetPreviewRotation(degrees);
        }

        public void ResetHighSpeedMemory()
        {
            AppLog.Info("Pipeline", "Réinitialisation des capacités haute cadence demandée depuis l'UI");
            _engine?.ResetHighSpeedMemory();
        }

        public bool IsFpsTemporarilyBlocked(int fps) =>
            _engine?.IsHighSpeedTemporarilyBlocked(fps) ?? false;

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
    public class DelayedCameraViewHandler
        : ViewHandler<DelayedCameraView, UIKit.UIView>, IDelayedCameraHandler
    {
        public static readonly IPropertyMapper<DelayedCameraView, DelayedCameraViewHandler> Mapper =
            new PropertyMapper<DelayedCameraView, DelayedCameraViewHandler>(ViewHandler.ViewMapper);

        public DelayedCameraViewHandler() : base(Mapper)
        {
        }

        protected override UIKit.UIView CreatePlatformView() => new();

        // Implémentation neutre : le pipeline caméra n'existe pas (encore) sur iOS.
        public bool IsEngineRunning => false;

        public void ResetHighSpeedMemory() { }

        public bool IsFpsTemporarilyBlocked(int fps) => false;

        public int MaxSupportedFps => 0;

        public float MinZoom => 1f;

        public float MaxZoom => 1f;

        public void SetZoom(float ratio) { }

        public void SetPreviewRotation(int degrees)
        {
        }

        public bool IsEngineRecording => false;

        public void StartPreview()
        {
        }

        public void StopPreview()
        {
        }

        public void SwitchCamera()
        {
        }

        public void RotatePreview()
        {
        }

        public bool StartRecording() => false;

        public Task<string?> StopRecordingAsync() => Task.FromResult<string?>(null);
    }
#elif WINDOWS
    /// <summary>
    /// Cible Windows : maquette d'interface uniquement. Le pipeline caméra est
    /// Android-only (Camera2 / MediaCodec / OpenGL ES), donc on rend un substitut
    /// visuel occupant exactement la même place que l'aperçu vidéo sur téléphone.
    /// Cela permet de dessiner/modifier l'UI sur PC avec Hot Reload et XAML Live
    /// Preview, sans appareil branché.
    /// </summary>
    public class DelayedCameraViewHandler
        : ViewHandler<DelayedCameraView, Microsoft.UI.Xaml.Controls.Border>, IDelayedCameraHandler
    {
        public static readonly IPropertyMapper<DelayedCameraView, DelayedCameraViewHandler> Mapper =
            new PropertyMapper<DelayedCameraView, DelayedCameraViewHandler>(ViewHandler.ViewMapper);

        public DelayedCameraViewHandler() : base(Mapper)
        {
        }

        protected override Microsoft.UI.Xaml.Controls.Border CreatePlatformView()
        {
            var title = new Microsoft.UI.Xaml.Controls.TextBlock
            {
                Text = "Aperçu caméra",
                FontSize = 20,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    Windows.UI.Color.FromArgb(255, 176, 190, 197)),
                HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Center,
                TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
            };

            var details = new Microsoft.UI.Xaml.Controls.TextBlock
            {
                Text = "Indisponible sur PC (Camera2 / MediaCodec = Android)\n"
                     + "Maquette : modifiez l'interface ici, le rendu téléphone est identique",
                FontSize = 12.5,
                Margin = new Microsoft.UI.Xaml.Thickness(0, 8, 0, 0),
                TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    Windows.UI.Color.FromArgb(255, 120, 144, 156)),
                HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Center,
                TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
            };

            var panel = new Microsoft.UI.Xaml.Controls.StackPanel
            {
                HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Center,
                VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center,
                MaxWidth = 280,
            };
            panel.Children.Add(title);
            panel.Children.Add(details);

            return new Microsoft.UI.Xaml.Controls.Border
            {
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    Windows.UI.Color.FromArgb(255, 38, 50, 56)),
                Child = panel,
            };
        }

        // Implémentation neutre : maquette d'interface, aucun pipeline caméra.
        public bool IsEngineRunning => false;

        public void ResetHighSpeedMemory() { }

        public bool IsFpsTemporarilyBlocked(int fps) => false;

        public int MaxSupportedFps => 0;

        public float MinZoom => 1f;

        public float MaxZoom => 1f;

        public void SetZoom(float ratio) { }

        public void SetPreviewRotation(int degrees)
        {
        }

        public bool IsEngineRecording => false;

        public void StartPreview()
        {
        }

        public void StopPreview()
        {
        }

        public void SwitchCamera()
        {
        }

        public void RotatePreview()
        {
        }

        public bool StartRecording() => false;

        public Task<string?> StopRecordingAsync() => Task.FromResult<string?>(null);
    }
#else
    public class DelayedCameraViewHandler
        : ViewHandler<DelayedCameraView, object>, IDelayedCameraHandler
    {
        public static readonly IPropertyMapper<DelayedCameraView, DelayedCameraViewHandler> Mapper =
            new PropertyMapper<DelayedCameraView, DelayedCameraViewHandler>(ViewHandler.ViewMapper);

        public DelayedCameraViewHandler() : base(Mapper)
        {
        }

        protected override object CreatePlatformView() => new();

        // Plateforme non prise en charge : implémentation neutre.
        public bool IsEngineRunning => false;

        public void ResetHighSpeedMemory() { }

        public bool IsFpsTemporarilyBlocked(int fps) => false;

        public int MaxSupportedFps => 0;

        public float MinZoom => 1f;

        public float MaxZoom => 1f;

        public void SetZoom(float ratio) { }

        public void SetPreviewRotation(int degrees)
        {
        }

        public bool IsEngineRecording => false;

        public void StartPreview()
        {
        }

        public void StopPreview()
        {
        }

        public void SwitchCamera()
        {
        }

        public void RotatePreview()
        {
        }

        public bool StartRecording() => false;

        public Task<string?> StopRecordingAsync() => Task.FromResult<string?>(null);
    }
#endif
}
