using Android.Media;
using Delay_Cam.Services;
using JavaFile = Java.IO.File;

namespace Delay_Cam.Platforms.Android.Camera
{
    /// <summary>
    /// Encodeur H.264 alimenté **directement par la caméra** via une surface d'entrée
    /// (<c>MediaCodec.createInputSurface</c>).
    ///
    /// C'est le seul chemin accepté par le HAL pour la haute cadence : la session
    /// contrainte n'émet la rafale que si une cible est une surface d'encodage
    /// (<c>createHighSpeedRequestList</c> renvoie alors 1 requête au lieu de 0).
    ///
    /// Le ralenti est obtenu en **réécrivant les timestamps** des échantillons
    /// encodés : 1/<c>playbackFps</c> s entre deux images. Exemple 240 fps captés
    /// lus à 30 fps = ×8.
    /// </summary>
    internal sealed class HighSpeedSurfaceEncoder : Java.Lang.Object
    {
        /// <summary>COLOR_FormatSurface : l'encodeur reçoit les images par sa Surface.</summary>
        private const int ColorFormatSurface = 0x7F000789;

        private readonly int _width;
        private readonly int _height;
        private readonly int _captureFps;
        private readonly int _orientationHint;

        private MediaCodec? _encoder;
        private MediaMuxer? _muxer;
        private Thread? _drainThread;
        private volatile bool _running;
        private volatile bool _drainCompleted;
        private bool _muxerStarted;
        private bool _recording;
        private int _trackIndex = -1;
        private int _playbackFps = 30;
        private long _sampleIndex;
        private long _framesDrained;
        private string? _outputPath;

        public HighSpeedSurfaceEncoder(int width, int height, int captureFps, int orientationHint)
        {
            _width = width;
            _height = height;
            _captureFps = captureFps;
            _orientationHint = ((orientationHint % 360) + 360) % 360;
        }

        public event EventHandler<string>? StatusChanged;

        public global::Android.Views.Surface? InputSurface { get; private set; }

        public long FramesDrained => Interlocked.Read(ref _framesDrained);

        public bool IsRecording => _recording;

        public bool IsRunning => _running;

        private void Raise(string message)
        {
            AppLog.Info("HS", message);
            StatusChanged?.Invoke(this, message);
        }

        public bool Start()
        {
            try
            {
                var format = MediaFormat.CreateVideoFormat(MediaFormat.MimetypeVideoAvc, _width, _height);
                format.SetInteger(MediaFormat.KeyBitRate, 20_000_000);
                format.SetInteger(MediaFormat.KeyFrameRate, _captureFps);
                format.SetInteger(MediaFormat.KeyIFrameInterval, 1);
                format.SetInteger(MediaFormat.KeyColorFormat, ColorFormatSurface);

                _encoder = MediaCodec.CreateEncoderByType(MediaFormat.MimetypeVideoAvc);
                _encoder.Configure(format, null, null, MediaCodecConfigFlags.Encode);
                InputSurface = _encoder.CreateInputSurface();
                _encoder.Start();

                _running = true;
                _drainThread = new Thread(DrainLoop) { IsBackground = true, Name = "HighSpeedEncoder" };
                _drainThread.Start();

                AppLog.Info("HS", $"Encodeur haute cadence {_width}x{_height} @ {_captureFps} fps prêt");
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Error("HS", $"Encodeur haute cadence impossible ({_width}x{_height} @ {_captureFps})", ex);
                Release();
                return false;
            }
        }

        /// <summary>Démarre l'écriture du fichier (l'encodeur tourne déjà).</summary>
        public bool StartRecording(int playbackFps)
        {
            if (_encoder == null) return false;

            try
            {
                _playbackFps = Math.Clamp(playbackFps, 1, 60);
                _sampleIndex = 0;

                var directory = new JavaFile(
                    global::Android.OS.Environment.GetExternalStoragePublicDirectory(
                        global::Android.OS.Environment.DirectoryDcim),
                    "Camera");
                if (!directory.Exists()) directory.Mkdirs();

                var file = new JavaFile(directory,
                    $"DelayCam_{DateTime.Now:dd-MM-yy_HH-mm}_{_captureFps}fps_ralenti.mp4");
                _outputPath = file.AbsolutePath;

                _muxer = new MediaMuxer(_outputPath, MuxerOutputType.Mpeg4);
                _muxerStarted = false;
                _trackIndex = -1;
                _recording = true;

                // L'événement OutputFormatChanged n'arrive qu'UNE fois, généralement bien
                // avant que l'utilisateur ne lance l'enregistrement (l'encodeur tourne en
                // continu depuis l'ouverture de la session). Sans cet appel, le muxer ne
                // démarrait jamais : 0 échantillon écrit, fichier supprimé.
                StartMuxerIfPossible();

                AppLog.Info("HS",
                    $"Enregistrement haute cadence démarré : {_width}x{_height} capturé à {_captureFps} fps, " +
                    $"écrit à {_playbackFps} fps (ralenti ×{(double)_captureFps / _playbackFps:0.#})");
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Error("HS", "Démarrage de l'enregistrement haute cadence impossible", ex);
                return false;
            }
        }

        /// <summary>Arrête l'écriture, finalise le MP4 et retourne son chemin.</summary>
        public string? StopRecording()
        {
            if (!_recording) return null;

            _recording = false;
            AppLog.Info("HS",
                $"Arrêt demandé — {_framesDrained} frames encodées, {_sampleIndex} échantillons écrits");

            // Laisse la boucle de drain vider les derniers échantillons.
            var deadline = DateTime.UtcNow.AddSeconds(6);
            while (DateTime.UtcNow < deadline && !_drainCompleted && _sampleIndex > 0)
            {
                Thread.Sleep(30);
            }

            string? path = _outputPath;

            if (_muxerStarted)
            {
                try { _muxer?.Stop(); } catch { }
                _muxerStarted = false;
            }

            try { _muxer?.Release(); } catch { }
            try { _muxer?.Dispose(); } catch { }
            _muxer = null;
            _trackIndex = -1;
            _outputPath = null;

            if (path != null && new JavaFile(path).Exists() && _sampleIndex > 0)
            {
                Raise($"Ralenti enregistré : {System.IO.Path.GetFileName(path)} " +
                      $"({_sampleIndex} images, ×{(double)_captureFps / _playbackFps:0.#})");

                try
                {
                    MediaScannerConnection.ScanFile(
                        global::Android.App.Application.Context,
                        [path],
                        ["video/mp4"],
                        null);
                }
                catch { }

                return path;
            }

            if (path != null && new JavaFile(path).Exists())
            {
                try { new JavaFile(path).Delete(); } catch { }
            }

            Raise("Aucune image encodée : fichier supprimé");
            return null;
        }

        private readonly object _muxerLock = new();

        /// <summary>
        /// Démarre le muxer dès que le format de sortie est connu. Idempotent et sûr
        /// depuis les deux threads (enregistrement et drain) : l'événement
        /// OutputFormatChanged n'arrive qu'une seule fois, souvent avant que
        /// l'utilisateur ne lance l'enregistrement.
        /// </summary>
        private void StartMuxerIfPossible()
        {
            lock (_muxerLock)
            {
                if (!_recording || _muxerStarted || _muxer == null || _encoder == null) return;

                try
                {
                    var format = _encoder.OutputFormat;
                    if (format == null) return;

                    _trackIndex = _muxer.AddTrack(format);
                    if (_orientationHint != 0)
                    {
                        _muxer.SetOrientationHint(_orientationHint);
                    }

                    _muxer.Start();
                    _muxerStarted = true;

                    AppLog.Info("HS", $"Muxer démarré : {format}");
                }
                catch (Exception ex)
                {
                    AppLog.Error("HS", $"Démarrage du muxer impossible : {ex.Message}");
                }
            }
        }

        private void DrainLoop()
        {
            var info = new MediaCodec.BufferInfo();

            while (_running)
            {
                try
                {
                    int index = _encoder!.DequeueOutputBuffer(info, 5000);

                    if (index == (int)MediaCodecInfoState.OutputFormatChanged)
                    {
                        StartMuxerIfPossible();
                        continue;
                    }

                    if (index == (int)MediaCodecInfoState.OutputBuffersChanged) continue;
                    if (index < 0) continue;

                    var buffer = _encoder.GetOutputBuffer(index);

                    if (buffer != null && info.Size > 0)
                    {
                        Interlocked.Increment(ref _framesDrained);

                        if (_muxerStarted && _muxer != null)
                        {
                            buffer.Position(info.Offset);
                            buffer.Limit(info.Offset + info.Size);

                            // Ré-estampillage : 1/playbackFps entre images ⇒ ralenti.
                            info.PresentationTimeUs = _sampleIndex * (1_000_000L / _playbackFps);
                            _muxer.WriteSampleData(_trackIndex, buffer, info);
                            _sampleIndex++;
                        }
                    }

                    bool endOfStream = (info.Flags & MediaCodecBufferFlags.EndOfStream) != 0;
                    _encoder.ReleaseOutputBuffer(index, false);

                    if (endOfStream) break;
                }
                catch (Exception ex)
                {
                    AppLog.Error("HS", $"Boucle d'encodage : {ex.Message}");
                    Thread.Sleep(20);
                }
            }

            _drainCompleted = true;
            AppLog.Info("HS", $"Boucle d'encodage terminée ({_framesDrained} frames)");
        }

        public void Release()
        {
            _running = false;

            if (_recording)
            {
                StopRecording();
            }

            try { _drainThread?.Join(1000); } catch { }
            _drainThread = null;

            try { _encoder?.Stop(); } catch { }
            try { _encoder?.Release(); } catch { }
            try { _encoder?.Dispose(); } catch { }
            _encoder = null;

            try { InputSurface?.Release(); } catch { }
            try { InputSurface?.Dispose(); } catch { }
            InputSurface = null;
        }
    }
}
