using Delay_Cam.Services;

namespace Delay_Cam.Platforms.Android.Camera
{
    /// <summary>
    /// Pont entre le cycle de vie de l'Activity Android et le moteur caméra.
    ///
    /// Android révoque l'accès à la caméra dès que l'application n'est plus visible
    /// (ou que le téléphone se verrouille) : sans libération explicite, le matériel
    /// reste « occupé » et la réouverture échoue au retour, ce qui se traduisait par
    /// un aperçu noir tant que l'application n'était pas tuée.
    ///
    /// On libère donc la caméra sur <c>OnStop</c> et on la rouvre sur <c>OnResume</c>
    /// (OnStop et non OnPause : ce dernier est aussi déclenché par les boîtes de
    /// dialogue système, ce qui provoquerait des cycles arrêt/relance inutiles).
    /// </summary>
    internal static class CameraLifecycleBridge
    {
        private static WeakReference<CameraEngine>? _engine;

        public static void Attach(CameraEngine engine)
        {
            _engine = new WeakReference<CameraEngine>(engine);
            AppLog.Debug("Lifecycle", "Moteur caméra attaché au cycle de vie de l'application");
        }

        public static void Detach(CameraEngine engine)
        {
            if (_engine != null &&
                _engine.TryGetTarget(out var current) &&
                ReferenceEquals(current, engine))
            {
                _engine = null;
                AppLog.Debug("Lifecycle", "Moteur caméra détaché du cycle de vie");
            }
        }

        public static void OnAppStopped()
        {
            if (_engine != null && _engine.TryGetTarget(out var engine))
            {
                engine.SuspendForBackground();
                return;
            }

            AppLog.Debug("Lifecycle", "OnStop : aucun moteur caméra attaché");
        }

        public static void OnAppResumed()
        {
            if (_engine != null && _engine.TryGetTarget(out var engine))
            {
                engine.ResumeFromBackground();
                return;
            }

            AppLog.Debug("Lifecycle", "OnResume : aucun moteur caméra attaché");
        }
    }
}
