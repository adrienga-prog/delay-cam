using System.Diagnostics;

namespace Delay_Cam.Services
{
    /// <summary>
    /// Compteurs thread-safe du pipeline image (capture, buffer, rendu, encodage).
    ///
    /// Les compteurs d'événements sont remis à zéro à chaque lecture (donc exprimés
    /// « depuis le dernier battement »), les jauges (taille du buffer, taille de la
    /// vue, écart de délai) sont lues telles quelles.
    ///
    /// C'est ce que le heartbeat écrit dans le journal : il permet de savoir en une
    /// ligne si le problème est côté capture, côté buffer, côté GL ou côté encodage.
    /// </summary>
    public sealed class PipelineStats(int ringCapacity)
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private long _captured;
        private long _stored;
        private long _copyFailures;
        private long _encoded;
        private long _encodeDrops;

        private long _glDraws;
        private long _glUploads;
        private long _glNoFrame;
        private long _glSurfaceCreated;
        private long _glSurfaceChanged;

        private long _ringCount;
        private long _viewWidth;
        private long _viewHeight;
        private long _frameDeltaMs;
        private long _firstStoredMs = -1;
        private long _firstDrawMs = -1;

        private volatile string _glState = "init";

        public int RingCapacity { get; } = ringCapacity;

        public string GlState
        {
            get => _glState;
            set => _glState = value ?? "?";
        }

        // --- Événements ---------------------------------------------------------
        public void Captured() => Interlocked.Increment(ref _captured);
        public void Stored()
        {
            Interlocked.Increment(ref _stored);
            if (Interlocked.Read(ref _firstStoredMs) < 0)
            {
                Interlocked.Exchange(ref _firstStoredMs, _clock.ElapsedMilliseconds);
            }
        }

        public void CopyFailed() => Interlocked.Increment(ref _copyFailures);
        public void Encoded() => Interlocked.Increment(ref _encoded);
        public void EncodeDropped() => Interlocked.Increment(ref _encodeDrops);
        public void GlSurfaceCreated() => Interlocked.Increment(ref _glSurfaceCreated);
        public void GlSurfaceChanged() => Interlocked.Increment(ref _glSurfaceChanged);

        public void GlDrew()
        {
            Interlocked.Increment(ref _glDraws);
            if (Interlocked.Read(ref _firstDrawMs) < 0)
            {
                Interlocked.Exchange(ref _firstDrawMs, _clock.ElapsedMilliseconds);
            }
        }

        public void GlUploaded() => Interlocked.Increment(ref _glUploads);
        public void GlNoFrame() => Interlocked.Increment(ref _glNoFrame);

        // --- Jauges -------------------------------------------------------------
        public void SetRingCount(int count) => Interlocked.Exchange(ref _ringCount, count);
        public void SetViewSize(int width, int height)
        {
            Interlocked.Exchange(ref _viewWidth, width);
            Interlocked.Exchange(ref _viewHeight, height);
        }

        public void SetFrameDelta(long milliseconds) => Interlocked.Exchange(ref _frameDeltaMs, milliseconds);

        /// <summary>Résumé d'une ligne, avec remise à zéro des compteurs d'événements.</summary>
        public string SnapshotAndDescribe()
        {
            long captured = Interlocked.Exchange(ref _captured, 0);
            long stored = Interlocked.Exchange(ref _stored, 0);
            long copyFailures = Interlocked.Exchange(ref _copyFailures, 0);
            long encoded = Interlocked.Exchange(ref _encoded, 0);
            long encodeDrops = Interlocked.Exchange(ref _encodeDrops, 0);
            long draws = Interlocked.Exchange(ref _glDraws, 0);
            long uploads = Interlocked.Exchange(ref _glUploads, 0);
            long noFrame = Interlocked.Exchange(ref _glNoFrame, 0);
            long surfaceCreated = Interlocked.Exchange(ref _glSurfaceCreated, 0);
            long surfaceChanged = Interlocked.Exchange(ref _glSurfaceChanged, 0);

            long ring = Interlocked.Read(ref _ringCount);
            long viewWidth = Interlocked.Read(ref _viewWidth);
            long viewHeight = Interlocked.Read(ref _viewHeight);
            long delta = Interlocked.Read(ref _frameDeltaMs);
            long firstStored = Interlocked.Read(ref _firstStoredMs);
            long firstDraw = Interlocked.Read(ref _firstDrawMs);

            return
                $"capture={captured} stockées={stored} copieKO={copyFailures} " +
                $"ring={ring}/{RingCapacity} | " +
                $"GL {_glState} {viewWidth}x{viewHeight} surfCréées={surfaceCreated} surfChangées={surfaceChanged} " +
                $"draws={draws} uploads={uploads} sansFrame={noFrame} delta={delta}ms | " +
                $"encodées={encoded} drops={encodeDrops} | " +
                $"1reFrame={(firstStored < 0 ? "jamais" : $"+{firstStored}ms")} " +
                $"1erDraw={(firstDraw < 0 ? "jamais" : $"+{firstDraw}ms")}";
        }
    }
}
