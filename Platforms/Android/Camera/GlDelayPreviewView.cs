using Android.Opengl;
using Delay_Cam.Services;
using Javax.Microedition.Khronos.Egl;
using Javax.Microedition.Khronos.Opengles;
using JavaNio = Java.Nio;

namespace Delay_Cam.Platforms.Android.Camera
{
    /// <summary>
    /// Aperçu différé rendu en OpenGL ES 2.0.
    ///
    /// Le buffer de délai contient des frames I420 640×360. Elles sont envoyées au
    /// GPU sous forme de trois textures LUMINANCE (Y, U, V) et converties en RGB par
    /// un shader : aucun décodage JPEG, aucune allocation par frame, conversion
    /// couleur et mise à l'échelle assurées par le GPU.
    ///
    /// Le rendu tourne en continu (RENDERMODE_CONTINUOUSLY) mais les textures ne sont
    /// ré-uploadées que lorsque la frame affichée change.
    /// </summary>
    public sealed class GlDelayPreviewView : GLSurfaceView
    {
        private readonly PreviewRenderer _renderer;
        private int _sensorOrientation = 90;
        private int _rotationOffset;
        private int _viewWidth;
        private int _viewHeight;

        public GlDelayPreviewView(global::Android.Content.Context context) : base(context)
        {
            SetEGLContextClientVersion(2);
            _renderer = new PreviewRenderer(this);
            SetRenderer(_renderer);

            AppLog.Info("GL", "Vue d'aperçu OpenGL créée");
        }

        internal CameraEngine? Engine
        {
            get => _renderer.Engine;
            set
            {
                _renderer.Engine = value;
                ApplyTransform();
            }
        }

        /// <summary>
        /// Surface alimentée par la caméra en haute cadence. Sa SurfaceTexture est
        /// consommée par le rendu OpenGL (texture externe) : c'est la seule cible
        /// d'aperçu que le HAL accepte avec la surface d'encodage pour la rafale
        /// 120/240 fps.
        /// </summary>
        public global::Android.Views.Surface? HighSpeedSurface => _renderer.HighSpeedSurface;

        /// <summary>
        /// Prépare la Surface d'aperçu haute cadence pour une taille donnée — celle que le
        /// moteur a retenue dans `getHighSpeedVideoSizes` — puis la renvoie. Sans cela, la
        /// SurfaceTexture restait en 1280x720 et la session contrainte était refusée sur
        /// les caméras qui n'exposent que 1920x1080 en haute cadence.
        /// </summary>
        public global::Android.Views.Surface? GetHighSpeedSurface(int width, int height)
        {
            // Une SurfaceTexture **réutilisée** après une session normale donne un aperçu
            // noir sur certains HAL (mesuré sur HONOR/MagicOS : ~200 images/s reçues,
            // échantillon 11/255, alors qu'une surface fraîche donne 128/255). Recréer la
            // surface EGL avant de la fournir à la session contrainte est la seule
            // séquence qui donne une image.
            RecreateSurface();
            global::Android.OS.SystemClock.Sleep(250);

            _renderer.SetHighSpeedBufferSize(width, height);
            return HighSpeedSurface;
        }

        /// <summary>Orientation du capteur (0/90/180/270) + correction éventuelle, en degrés.</summary>
        public void SetOrientation(int sensorOrientation, int rotationOffsetDegrees)
        {
            if (_sensorOrientation != sensorOrientation || _rotationOffset != rotationOffsetDegrees)
            {
                AppLog.Info("GL",
                    $"Orientation reçue : capteur {sensorOrientation}°, correction {rotationOffsetDegrees}°");
            }

            _sensorOrientation = sensorOrientation;
            _rotationOffset = ((rotationOffsetDegrees % 360) + 360) % 360;
            ApplyTransform();
        }

        internal void OnGlSurfaceChanged(int width, int height)
        {
            _viewWidth = width;
            _viewHeight = height;
            ApplyTransform();
        }

        /// <summary>Remet le rendu à zéro (redémarrage de pipeline, abandon de la haute cadence).</summary>
        internal void ResetPreviewState() => _renderer.ResetPreviewState();

        /// <summary>
        /// Recrée la surface EGL du rendu. Après une session contrainte, certains HAL
        /// laissent l'aperçu noir jusqu'à ce que la surface soit recréée : c'est le seul
        /// moyen de retrouver une image sans changer de caméra.
        /// </summary>
        internal void RecreateSurface()
        {
            try
            {
                OnPause();
                OnResume();
                AppLog.Info("GL", "Surface EGL recréée");
            }
            catch (Exception ex)
            {
                AppLog.Warn("GL", $"Recréation de la surface impossible : {ex.Message}");
            }
        }

        private void ApplyTransform()
        {
            int rotation = _sensorOrientation;
            if (_viewWidth > 0 && _viewHeight > 0)
            {
                int deviceRotation = GetDisplayRotationDegrees();
                // Formule Camera2 : rotation d'aperçu du capteur vers l'écran.
                rotation = _renderer.Engine?.IsFrontFacing == true
                    ? (_sensorOrientation + deviceRotation) % 360
                    : (_sensorOrientation - deviceRotation + 360) % 360;

                rotation = (rotation + _rotationOffset) % 360;
            }

            _renderer.Configure(_viewWidth, _viewHeight, rotation, mirror: false);
        }

        private int GetDisplayRotationDegrees()
        {
            try
            {
                if (OperatingSystem.IsAndroidVersionAtLeast(30))
                {
                    return MapRotation(Context?.Display?.Rotation);
                }

#pragma warning disable CA1422
                var displayManager = Context?.GetSystemService(global::Android.Content.Context.DisplayService)
                    as global::Android.Hardware.Display.DisplayManager;
                var display = displayManager?.GetDisplay(global::Android.Views.Display.DefaultDisplay);
                return MapRotation(display?.Rotation);
#pragma warning restore CA1422
            }
            catch
            {
                return 0;
            }
        }

        private static int MapRotation(global::Android.Views.SurfaceOrientation? rotation) => rotation switch
        {
            global::Android.Views.SurfaceOrientation.Rotation90 => 90,
            global::Android.Views.SurfaceOrientation.Rotation180 => 180,
            global::Android.Views.SurfaceOrientation.Rotation270 => 270,
            _ => 0
        };

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _renderer.Engine = null;
            }

            base.Dispose(disposing);
        }
    }
}
