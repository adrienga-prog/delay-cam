namespace Delay_Cam.Services
{
    /// <summary>
    /// Constantes du pipeline image (aperçu différé + enregistrement).
    ///
    /// Choix par défaut : le buffer de délai stocke des frames YUV 640×360 (345 600 o)
    /// à 30 fps. Avec un budget mémoire de 150 Mo, cela donne un buffer d'environ
    /// 455 frames, soit ~15 s de délai maximum.
    ///
    /// Contrairement à l'ancienne implémentation (frames 720p non bornées, jusqu'à
    /// plusieurs centaines de Mo, voire > 1 Go), la mémoire est ici préallouée une
    /// fois pour toutes et strictement bornée.
    /// </summary>
    public static class DelayCamSettings
    {
        // --- Flux d'aperçu / délai (mémoire vive) --------------------------------
        public const int PreviewWidth = 640;
        public const int PreviewHeight = 360;

        /// <summary>Cadence de stockage dans le buffer de délai (indépendante de la capture).</summary>
        public const int PreviewStoreFps = 30;

        /// <summary>
        /// Budget mémoire maximum alloué au buffer de délai (frames préallouées une
        /// fois pour toutes au démarrage du pipeline).
        ///
        /// 150 Mo / 345 600 o ≈ 455 frames, soit ~15 s de délai à 30 fps.
        /// Augmenter cette valeur allonge le délai maximum mais expose davantage au
        /// risque d'OOM sur les appareils d'entrée de gamme.
        /// </summary>
        public const long RingMemoryBudgetBytes = 150L * 1024 * 1024;

        // --- Flux d'enregistrement (encodeur H.264) ------------------------------
        public const int CaptureWidth = 1280;
        public const int CaptureHeight = 720;

        /// <summary>Taille d'une frame I420 du buffer de délai.</summary>
        public static int PreviewFrameBytes => PreviewWidth * PreviewHeight * 3 / 2;

        /// <summary>Nombre de frames conservées dans le buffer circulaire.</summary>
        public static int RingCapacity =>
            Math.Max(PreviewStoreFps * 5, (int)(RingMemoryBudgetBytes / PreviewFrameBytes));

        /// <summary>Délai maximum réellement atteignable, en secondes.</summary>
        public static int MaxDelaySeconds =>
            Math.Max(1, (RingCapacity - 1) / PreviewStoreFps);
    }
}
