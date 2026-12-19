namespace Delay_Cam.Services.Logging
{
    /// <summary>
    /// Cloisonnement des journaux : un domaine = un fichier dans le dossier de session.
    ///
    /// Le but est de pouvoir ouvrir **un seul fichier** quand on cherche une panne précise
    /// (caméra, rendu, encodage…) sans devoir trier des milliers de lignes d'interface.
    /// Chaque ligne est aussi écrite dans <c>application.log</c> : ce fichier reste la
    /// chronologie complète, indispensable pour corréler deux domaines (ex. une perte de
    /// flux caméra au moment d'un arrêt d'enregistrement).
    /// </summary>
    public enum LogDomain
    {
        /// <summary>Chronologie complète (reçoit **toutes** les lignes).</summary>
        App = 0,

        /// <summary>Camera2 : objectif, session, requêtes, résultats, erreurs du HAL.</summary>
        Camera = 1,

        /// <summary>Rendu OpenGL, SurfaceTexture, cadence d'affichage.</summary>
        Preview = 2,

        /// <summary>MediaCodec / MediaMuxer / écriture des vidéos.</summary>
        Recording = 3,

        /// <summary>Fichiers et MediaStore.</summary>
        Storage = 4,

        /// <summary>Interface, cycle de vie, permissions.</summary>
        Ui = 5
    }

    public static class LogDomains
    {
        /// <summary>Fichiers de log, dans le dossier de session.</summary>
        public static string FileName(LogDomain domain) => domain switch
        {
            LogDomain.Camera => "camera.log",
            LogDomain.Preview => "preview.log",
            LogDomain.Recording => "enregistrement.log",
            LogDomain.Storage => "stockage.log",
            LogDomain.Ui => "interface.log",
            _ => "application.log"
        };

        /// <summary>
        /// Domaine déduit de la catégorie historique (<c>AppLog.Info("Camera", …)</c>).
        ///
        /// Ce routage automatique évite de modifier les quelque soixante appels déjà
        /// présents dans le pipeline : la catégorie existait, elle devient le domaine.
        /// </summary>
        public static LogDomain FromCategory(string category) => category switch
        {
            "Camera" or "Capture" or "Session" or "Heartbeat" or "HS" or "Zoom" or "Lens"
                => LogDomain.Camera,

            "Pipeline" or "Preview" or "GL" or "Render" or "Renderer"
                => LogDomain.Preview,

            "Encoder" or "Recording" or "Recorder" or "Muxer"
                => LogDomain.Recording,

            "Storage" or "MediaStore" or "File"
                => LogDomain.Storage,

            "UI" or "App" or "Lifecycle" or "Env" or "Crash"
                => LogDomain.Ui,

            _ => LogDomain.App
        };
    }
}
