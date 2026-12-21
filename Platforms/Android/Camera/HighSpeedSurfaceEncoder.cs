using Android.Media;
using Delay_Cam.Services;
using JavaFile = Java.IO.File;
using System.Runtime.Versioning;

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

        /// <summary>Échelle de ralenti (cadence captée / cadence de lecture).</summary>
        private double _slowScale = 8d;

        /// <summary>Premier horodatage source (temps capteur) de l'enregistrement courant.</summary>
        private long _firstSourcePtsUs = -1;

        /// <summary>Dernier horodatage écrit (doit rester strictement croissant).</summary>
        private long _lastPtsUs;

        // --- Diagnostic du débit réel et des interruptions ---
        private long _lastSourcePtsUs;
        private int _diagWindowFrames;
        private int _diagGaps;
        private long _diagMaxGapUs;
        private long _framesDrained;
        private string? _outputPath;
        private MediaStoreVideoFile? _file;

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
                format.SetInteger(MediaFormat.KeyBitRate, 40_000_000);
                format.SetInteger(MediaFormat.KeyFrameRate, _captureFps);
                format.SetInteger(MediaFormat.KeyIFrameInterval, 1);
                format.SetInteger(MediaFormat.KeyColorFormat, ColorFormatSurface);

                // Indispensable à 240 fps : sans ces deux clés, l'encodeur s'alloue pour un
                // débit vidéo « classique » et laisse tomber des images (observé : ~196
                // images/s au lieu de 240 → saccades dans le ralenti).
                //  - operating-rate : cadence d'entrée attendue (images/seconde) ;
                //  - priority 0 : temps réel (à défaut d'images, on préfère sauter une
                //    image que retarder le flux).
                format.SetInteger("operating-rate", _captureFps);
                format.SetInteger(MediaFormat.KeyPriority, 0);

                _encoder = MediaCodec.CreateEncoderByType(MediaFormat.MimetypeVideoAvc);
                _encoder.Configure(format, null, null, MediaCodecConfigFlags.Encode);
                InputSurface = _encoder.CreateInputSurface();
                _encoder.Start();

                _running = true;
                _drainThread = new Thread(DrainLoop) { IsBackground = true, Name = "HighSpeedEncoder" };
                _drainThread.Start();

                AppLog.Info("HS", $"Encodeur haute cadence {_width}x{_height} @ {_captureFps} fps prêt");

                // Capacité matérielle réelle du codec à cette taille : si le maximum est
                // sous la cadence demandée, les images manquantes sont structurelles (et non
                // un problème de tampon) → il faut viser une cadence tenable.
                try
                {
                    var capabilities = _encoder.CodecInfo?
                        .GetCapabilitiesForType(MediaFormat.MimetypeVideoAvc)?
                        .VideoCapabilities;

                    if (capabilities != null)
                    {
                        var rates = capabilities.GetSupportedFrameRatesFor(_width, _height);
                        var lower = (rates?.Lower as Java.Lang.Number)?.DoubleValue();
                        var upper = (rates?.Upper as Java.Lang.Number)?.DoubleValue();

                        AppLog.Info("HS",
                            $"Capacités codec à {_width}x{_height} : {lower:0}-{upper:0} fps, " +
                            $"débit {capabilities.BitrateRange?.Lower}-{capabilities.BitrateRange?.Upper} bps");
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn("HS", $"Capacités du codec illisibles : {ex.Message}");
                }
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
        [SupportedOSPlatform("android26.0")]
        public bool StartRecording(int playbackFps)
        {
            if (_encoder == null) return false;

            // MediaMuxer(FileDescriptor, …) n'existe qu'à partir d'Android 8 (API 26) :
            // avant, l'appel lève NoSuchMethodError. Aucun repli n'est utile ici, car la
            // sortie passe par MediaStore (is_pending / relative_path), lui-même
            // inexploitable avant Android 10. Cette garde explicite prévient
            // l'utilisateur et prouve l'API à l'analyseur de compatibilité (CA1416).
            if (!OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                Raise("Enregistrement haute cadence impossible avant Android 8 (API 26)");
                return false;
            }

            try
            {
                _playbackFps = Math.Clamp(playbackFps, 1, 60);
                _sampleIndex = 0;
                _firstSourcePtsUs = -1;
                _lastPtsUs = 0;
                _slowScale = Math.Max(1d, (double)_captureFps / _playbackFps);

                // Fichier créé par MediaStore (stockage scopé) : même raison que pour
                // VideoEncoder, l'écriture en chemin direct dans DCIM peut être refusée.
                var context = global::Android.App.Application.Context;
                var displayName = VideoFileNaming.BuildDisplayName(context, DateTime.Now, "ralenti");
                var mediaFile = MediaStoreVideoFile.Create(context, displayName);
                if (mediaFile == null)
                {
                    AppLog.Error("HS", "Création du fichier vidéo impossible (stockage refusé)");
                    return false;
                }

                _file = mediaFile;
                _outputPath = mediaFile.DisplayName;

                // FileDescriptor est annoncé nullable par la liaison Java : sans ce
                // contrôle, le compilateur signale un risque d'argument null (CS8604).
                var fileDescriptor = mediaFile.Descriptor.FileDescriptor;
                if (fileDescriptor == null)
                {
                    mediaFile.Delete();
                    AppLog.Error("HS", "Descripteur du fichier vidéo indisponible");
                    return false;
                }

                // L'appel est protégé ci-dessus par Android 8 (API 26) ; le composant
                // d'analyse ne propage pas toujours cette garde à travers le try/catch.
#pragma warning disable CA1416
                _muxer = new MediaMuxer(fileDescriptor!, MuxerOutputType.Mpeg4);
#pragma warning restore CA1416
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
        [SupportedOSPlatform("android26.0")]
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

            var file = _file;
            _file = null;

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

            if (file != null && _sampleIndex > 0)
            {
                // Publication dans la galerie (is_pending 1 → 0) : remplace le scan média.
                file.Publish();
                Raise($"Ralenti enregistré : {file.DisplayName} " +
                      $"({_sampleIndex} images, ×{(double)_captureFps / _playbackFps:0.#})");
                return file.DisplayName;
            }

            file?.Delete();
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
        [SupportedOSPlatform("android26.0")]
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
                        if (OperatingSystem.IsAndroidVersionAtLeast(26))
                        {
                            StartMuxerIfPossible();
                        }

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

                            // Le codec restitue l'horodatage réel de la frame (temps capteur
                            // issu de la Surface). On le remet à l'échelle du ralenti au lieu
                            // d'espacer les images à pas fixe : une image perdue devient une
                            // micro-pause correcte dans le temps, plus un saut de mouvement.
                            long sourcePtsUs = info.PresentationTimeUs;
                            long scaledUs;

                            if (sourcePtsUs > 0)
                            {
                                if (_firstSourcePtsUs < 0)
                                {
                                    _firstSourcePtsUs = sourcePtsUs;
                                }

                                long relativeUs = Math.Max(0, sourcePtsUs - _firstSourcePtsUs);
                                scaledUs = (long)Math.Round(relativeUs * _slowScale);
                            }
                            else
                            {
                                // Repli : certains codecs ne propagent pas l'horodatage.
                                scaledUs = _sampleIndex * (1_000_000L / _playbackFps);
                            }

                            // Le PTS doit rester strictement croissant pour le muxer.
                            if (scaledUs <= _lastPtsUs)
                            {
                                scaledUs = _lastPtsUs + 1;
                            }

                            _lastPtsUs = scaledUs;
                            info.PresentationTimeUs = scaledUs;

                            // Diagnostic : débit réellement encodé et interruptions du flux.
                            if (sourcePtsUs > 0)
                            {
                                if (_lastSourcePtsUs > 0 && sourcePtsUs > _lastSourcePtsUs)
                                {
                                    long deltaUs = sourcePtsUs - _lastSourcePtsUs;
                                    long expectedUs = 1_000_000L / Math.Max(1, _captureFps);

                                    if (deltaUs > expectedUs * 3 / 2)
                                    {
                                        _diagGaps++;
                                        if (deltaUs > _diagMaxGapUs)
                                        {
                                            _diagMaxGapUs = deltaUs;
                                        }
                                    }
                                }

                                _lastSourcePtsUs = sourcePtsUs;
                                _diagWindowFrames++;

                                if (_diagWindowFrames >= Math.Max(30, _captureFps))
                                {
                                    // Débit encodé : mesure de diagnostic, donc Debug
                                    // (sinon une ligne par seconde pendant l'enregistrement).
                                    AppLog.Debug("HS",
                                        $"débit : {_diagWindowFrames} images encodées, " +
                                        $"interruptions : {_diagGaps} " +
                                        $"(plus long écart {_diagMaxGapUs / 1000} ms) " +
                                        $"pour une cadence cible de {_captureFps} fps");

                                    _diagWindowFrames = 0;
                                    _diagGaps = 0;
                                    _diagMaxGapUs = 0;
                                }
                            }

#pragma warning disable CA1416
                            _muxer.WriteSampleData(_trackIndex, buffer, info);
#pragma warning restore CA1416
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

            if (_recording && OperatingSystem.IsAndroidVersionAtLeast(26))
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
