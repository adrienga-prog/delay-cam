namespace Delay_Cam.Services.Logging
{
    /// <summary>
    /// Canal d'écriture d'un domaine : <c>LogHub.Camera.Info(…)</c> écrit à la fois dans
    /// <c>camera.log</c> et dans <c>application.log</c>, avec la catégorie du domaine.
    ///
    /// Volontairement minimal (aucun état propre, aucune allocation en plus de la ligne
    /// formatée) : il peut être appelé depuis le thread caméra ou le thread GL.
    /// </summary>
    public sealed class LogChannel
    {
        private readonly LogDomain _domain;
        private readonly string _category;

        internal LogChannel(LogDomain domain, string category)
        {
            _domain = domain;
            _category = category;
        }

        public LogDomain Domain => _domain;

        /// <summary>Vrai si les traces <c>Debug</c> sont écrites (faux en Release).</summary>
        public bool IsDebugEnabled => AppLog.IsDebugEnabled;

        public void Trace(string message) => AppLog.Write(LogLevel.Trace, _category, message, null, _domain);

        public void Debug(string message) => AppLog.Write(LogLevel.Debug, _category, message, null, _domain);

        public void Info(string message) => AppLog.Write(LogLevel.Info, _category, message, null, _domain);

        public void Warn(string message) => AppLog.Write(LogLevel.Warn, _category, message, null, _domain);

        public void Error(string message, Exception? exception = null) =>
            AppLog.Write(LogLevel.Error, _category, message, exception, _domain);

        public void Critical(string message, Exception? exception = null) =>
            AppLog.Write(LogLevel.Critical, _category, message, exception, _domain);

        /// <summary>
        /// Titre de section : rend le fichier lisible quand on cherche une phase précise
        /// (ouverture, configuration, enregistrement…).
        /// </summary>
        public void Section(string title) =>
            AppLog.Write(LogLevel.Info, _category, $"===== {title} =====", null, _domain);
    }

    /// <summary>
    /// Façade des journaux cloisonnés. Un canal par domaine ; les fichiers sont créés à
    /// la demande dans le dossier de session (<c>Logs/&lt;horodatage&gt;/</c>).
    /// </summary>
    public static class LogHub
    {
        /// <summary>Chronologie complète (tous les domaines).</summary>
        public static readonly LogChannel App = new(LogDomain.App, "App");

        /// <summary>Camera2 : objectif, session, requêtes, résultats, erreurs.</summary>
        public static readonly LogChannel Camera = new(LogDomain.Camera, "Camera");

        /// <summary>Rendu OpenGL / SurfaceTexture.</summary>
        public static readonly LogChannel Preview = new(LogDomain.Preview, "Preview");

        /// <summary>Encodage vidéo (MediaCodec / MediaMuxer).</summary>
        public static readonly LogChannel Recording = new(LogDomain.Recording, "Enregistrement");

        /// <summary>Fichiers, MediaStore, espace disque.</summary>
        public static readonly LogChannel Storage = new(LogDomain.Storage, "Stockage");

        /// <summary>Interface et cycle de vie.</summary>
        public static readonly LogChannel Ui = new(LogDomain.Ui, "UI");

        /// <summary>Fichier d'un domaine dans la session courante.</summary>
        public static string FileOf(LogDomain domain) => AppLog.GetFile(domain);
    }
}
