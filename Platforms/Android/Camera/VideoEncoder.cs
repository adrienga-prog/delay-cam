using System.Collections.Concurrent;
using Android.Media;
using Android.Provider;
using Delay_Cam.Services;
using AndroidUri = Android.Net.Uri;
using JavaFile = Java.IO.File;

namespace Delay_Cam.Platforms.Android.Camera
{
    /// <summary>
    /// Encodeur H.264 / MP4 basé sur MediaCodec + MediaMuxer.
    ///
    /// Différences clés avec l'ancienne implémentation :
    /// - format d'entrée COLOR_FormatYUV420Flexible + <c>GetInputImage</c> : les
    ///   stride/pixelStride de l'encodeur sont respectés (plus de couleurs faussées
    ///   ni de BufferOverflow entre NV21 et NV12) ;
    /// - file d'attente bornée avec pool de buffers : aucune allocation pendant
    ///   l'enregistrement, et back-pressure explicite (frames droppées comptées) ;
    /// - boucle unique qui vide les buffers de sortie en continu ;
    /// - EOS envoyé proprement pour obtenir un MP4 finalisé.
    ///
    /// Le ralenti est obtenu par les timestamps : chaque frame est espacée de
    /// 1/playbackFps dans le fichier, alors qu'elle a été capturée plus vite.
    /// </summary>
    internal sealed class VideoEncoder : Java.Lang.Object
    {
        // CodecCapabilities : COLOR_FormatYUV420Flexible = 0x7F420888
        // (COLOR_FormatSurface = 0x7F000789 : c'est une AUTRE constante, utilisée pour
        //  l'encodage depuis une Surface — elle rendait l'Image d'entrée inexploitable.)
        private const int ColorFormatYuv420Flexible = 0x7F420888;
        private const int QueueCapacity = 12;
        private const int BufferPoolSize = 6;

        /// <summary>Attente max. d'un buffer d'entrée libre (µs) : évite l'attente active.</summary>
        private const int InputTimeoutUs = 10_000;

        /// <summary>Durée max. pendant laquelle une frame est retenue pour l'encodeur (ms).</summary>
        private const long PendingTimeoutMs = 500;

        private readonly global::Android.Content.Context _context;
        private readonly int _width;
        private readonly int _height;
        private readonly int _captureFps;
        private readonly int _playbackFps;
        private readonly int _orientationHint;
        private readonly int _frameBytes;

        /// <summary>
        /// Nombre de fois où chaque image encodée est écrite dans le fichier.
        ///
        /// C'est ce qui produit un ralenti **fluide** : au lieu d'espacer les images dans
        /// le temps (fichier à 3-5 fps, saccadé), on garde un fichier à
        /// <see cref="_playbackFps"/> = 30 fps et on répète chaque image N fois. Le
        /// fichier dure N fois plus longtemps, sans coût d'encodage supplémentaire
        /// (l'échantillon déjà compressé est simplement muxé N fois).
        /// </summary>
        private readonly int _repeatFactor;

        private readonly ConcurrentQueue<byte[]> _queue = new();
        private readonly ConcurrentBag<byte[]> _pool = new();
        private readonly MediaCodec.BufferInfo _bufferInfo = new();

        private MediaCodec? _encoder;
        private MediaMuxer? _muxer;
        private MediaStoreVideoFile? _file;
        private Thread? _thread;
        private volatile bool _running;
        private bool _muxerStarted;
        private int _trackIndex = -1;
        private string? _outputPath;
        private long _encodedFrames;
        private long _droppedFrames;
        private int _stallLogs;
        private int _writeFailureLogs;
        private int _inputLogs;
        private int _outputLogs;

        private long _muxerPtsUs;
        private long _sampleDurationUs;

        public VideoEncoder(
            global::Android.Content.Context context,
            int width,
            int height,
            int captureFps,
            int playbackFps,
            int orientationHint,
            int repeatFactor = 1)
        {
            _context = context;
            _width = width;
            _height = height;
            _captureFps = captureFps;
            _playbackFps = Math.Clamp(playbackFps, 1, 60);
            _orientationHint = ((orientationHint % 360) + 360) % 360;
            _frameBytes = YuvFrameCopy.I420Size(width, height);
            _repeatFactor = Math.Clamp(repeatFactor, 1, 16);
            _sampleDurationUs = 1_000_000L / _playbackFps;

            for (int i = 0; i < BufferPoolSize; i++)
            {
                _pool.Add(new byte[_frameBytes]);
            }
        }

        public event EventHandler<string>? StatusChanged;

        public bool IsRunning => _running;

        public long DroppedFrames => Interlocked.Read(ref _droppedFrames);

        public string? OutputPath => _outputPath;

        private void Raise(string message)
        {
            AppLog.Info("Encoder", message);
            StatusChanged?.Invoke(this, message);
        }

        public bool Start()
        {
            // MediaMuxer(FileDescriptor, …) n'existe qu'à partir d'Android 8 (API 26) :
            // avant, l'appel lève NoSuchMethodError. La sortie passant par MediaStore
            // (is_pending / relative_path), inexploitable avant Android 10, aucun repli
            // par fichier temporaire n'apporterait de fonctionnalité — on explique donc
            // l'échec, et la garde prouve l'API à l'analyseur (CA1416).
            if (!OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                Raise("Enregistrement impossible avant Android 8 (API 26)");
                return false;
            }

            try
            {
                var format = MediaFormat.CreateVideoFormat(MediaFormat.MimetypeVideoAvc, _width, _height);
                format.SetInteger(MediaFormat.KeyBitRate, 12_000_000);      // 12 Mbps
                format.SetInteger(MediaFormat.KeyFrameRate, _playbackFps);  // cadence de lecture
                format.SetInteger(MediaFormat.KeyIFrameInterval, 1);        // 1 keyframe/s
                format.SetInteger(MediaFormat.KeyColorFormat, ColorFormatYuv420Flexible);

                _encoder = MediaCodec.CreateEncoderByType(MediaFormat.MimetypeVideoAvc);
                _encoder.Configure(format, null, null, MediaCodecConfigFlags.Encode);
                _encoder.Start();

                LogCodecCapabilities();

                // Fichier créé par MediaStore (stockage scopé) : l'écriture en chemin
                // direct dans DCIM échoue en EACCES, notamment quand un fichier homonyme
                // existe déjà mais reste invisible pour l'application.
                var displayName = VideoFileNaming.BuildDisplayName(_context, DateTime.Now);
                var file = MediaStoreVideoFile.Create(_context, displayName);
                if (file == null)
                {
                    ReleaseCodec();
                    Raise("Impossible de créer le fichier vidéo (stockage refusé)");
                    return false;
                }

                _file = file;
                _outputPath = file.DisplayName;

                // FileDescriptor est annoncé nullable par la liaison Java : sans ce
                // contrôle, le compilateur signale un risque d'argument null (CS8604).
                var fileDescriptor = file.Descriptor.FileDescriptor;
                if (fileDescriptor == null)
                {
                    file.Delete();
                    ReleaseCodec();
                    Raise("Impossible d'ouvrir le fichier vidéo (descripteur invalide)");
                    return false;
                }

                _muxer = new MediaMuxer(fileDescriptor!, MuxerOutputType.Mpeg4);
                _muxerStarted = false;
                _trackIndex = -1;
                _encodedFrames = 0;
                _droppedFrames = 0;

                _running = true;
                _thread = new Thread(EncodeLoop) { IsBackground = true, Name = "DelayCamEncoder" };
                _thread.Start();

                Raise(_repeatFactor > 1
                    ? $"Enregistrement démarré ({_captureFps} fps souhaités → fichier " +
                      $"{_playbackFps} fps, chaque image ×{_repeatFactor} : ralenti ×{_repeatFactor})"
                    : $"Enregistrement démarré ({_captureFps} fps → {_playbackFps} fps)");
                return true;
            }
            catch (Exception ex)
            {
                ReleaseCodec();
                Raise($"Impossible de démarrer l'encodage : {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Journalise le codec retenu et les formats couleur qu'il accepte vraiment.
        /// Indispensable : si H.264 n'expose pas COLOR_FormatYUV420Flexible, les frames
        /// envoyées depuis le CPU sont ignorées (aucune sortie, MP4 vide) — il faut alors
        /// passer par une Surface d'entrée.
        /// </summary>
        private void LogCodecCapabilities()
        {
            try
            {
                string? name = _encoder?.CodecInfo?.Name;
                var capabilities = _encoder?.CodecInfo?.GetCapabilitiesForType(MediaFormat.MimetypeVideoAvc);
                string formats = capabilities?.ColorFormats == null
                    ? "(inconnus)"
                    : string.Join(", ", capabilities.ColorFormats.Select(value => $"0x{value:X}"));

                bool flexible = capabilities?.ColorFormats?.Contains(ColorFormatYuv420Flexible) == true;

                AppLog.Info("Encoder",
                    $"Codec H.264 : {name} | formats couleur : {formats} | " +
                    $"YUV420Flexible {(flexible ? "SUPPORTÉ" : "NON supporté (entrée Surface requise)")}");
            }
            catch (Exception ex)
            {
                AppLog.Warn("Encoder", $"Capacités du codec illisibles : {ex.Message}");
            }
        }

        /// <summary>Récupère un buffer du pool (false si l'encodeur est saturé).</summary>
        public bool TryRentBuffer(out byte[]? buffer)
        {
            if (!_running)
            {
                buffer = null;
                return false;
            }

            return _pool.TryTake(out buffer) && buffer != null;
        }

        public void ReturnBuffer(byte[] buffer) => _pool.Add(buffer);

        /// <summary>Soumet une frame I420 pleine résolution déjà copiée dans un buffer du pool.</summary>
        public void Submit(byte[] buffer, long timestampNs)
        {
            if (!_running)
            {
                _pool.Add(buffer);
                return;
            }

            if (_queue.Count >= QueueCapacity)
            {
                Interlocked.Increment(ref _droppedFrames);
                _pool.Add(buffer);
                return;
            }

            _queue.Enqueue(buffer);
        }

        public void ReportDrop() => Interlocked.Increment(ref _droppedFrames);

        public async Task<string?> StopAsync()
        {
            if (_thread == null) return null;

            _running = false;
            await Task.Run(() =>
            {
                try { _thread.Join(20_000); } catch { }
            });

            ReleaseCodec();

            var file = _file;
            _file = null;

            if (file == null)
            {
                Raise("Aucun fichier vidéo produit");
                return null;
            }

            if (_encodedFrames == 0)
            {
                // Fichier sans aucune image : illisible dans tous les lecteurs.
                file.Delete();
                Raise("Aucune image encodée : fichier supprimé (la caméra n'a rien fourni)");
                return null;
            }

            // Publication dans la galerie (is_pending 1 → 0) : remplace le scan média.
            file.Publish();
            Raise($"Vidéo enregistrée : {file.DisplayName} ({_encodedFrames} frames, {_droppedFrames} droppées)");
            return file.DisplayName;
        }

        /// <summary>Boucle d'encodage : alimente MediaCodec, vide les sorties, muxe.</summary>
        private void EncodeLoop()
        {
            var frameDurationUs = 1_000_000L / _playbackFps;
            var presentationTimeUs = 0L;
            byte[]? pending = null;
            long pendingSinceMs = 0;
            bool endQueued = false;
            int endWaitLoops = 0;
            long lastStatsMs = 0;

            try
            {
                while (true)
                {
                    bool progressed = false;

                    if (pending == null && _queue.TryDequeue(out var dequeued))
                    {
                        pending = dequeued;
                        pendingSinceMs = 0;
                    }

                    if (pending != null && !endQueued)
                    {
                        // ATTENTION : ne jamais reboucler ici sans attente. Un
                        // DequeueInputBuffer(0) qui échoue en continu faisait tourner ce
                        // thread à 100 % d'un cœur, affamant le thread de capture et le
                        // rendu OpenGL → aperçu figé pendant l'enregistrement.
                        var inputIndex = _encoder!.DequeueInputBuffer(InputTimeoutUs);
                        if (inputIndex >= 0)
                        {
                            bool written = false;
                            int queuedSize = 0;
                            if (_inputLogs < 10)
                            {
                                _inputLogs++;
                                AppLog.Debug("Encoder",
                                    $"entrée acceptée #{_inputLogs} : index={inputIndex}, " +
                                    $"frame attendue={_frameBytes} o");
                            }

                            // Voie d'entrée : tampon brut I420 si le codec expose exactement
                            // la taille d'une frame (cas Qualcomm : capacité = width*height*3/2,
                            // aucun padding). L'ancienne implémentation passait par
                            // getInputImage(), ce qui perturbait le codec : il acceptait 4 à 6
                            // frames puis n'émettait plus AUCUNE sortie (MP4 vide).
                            var input = _encoder.GetInputBuffer(inputIndex);
                            global::Android.Media.Image? image = null;
                            try
                            {
                                if (input != null && input.Capacity() == _frameBytes)
                                {
                                    input.Clear();
                                    input.Put(pending);
                                    queuedSize = pending.Length;
                                    written = true;
                                }
                                else if ((image = _encoder.GetInputImage(inputIndex)) != null)
                                {
                                    // Repli « planaire paddé » : strides du codec respectés.
                                    queuedSize = ImageBytes(image);
                                    if (queuedSize <= 0)
                                    {
                                        queuedSize = _frameBytes;
                                    }

                                    if (_inputLogs == 1)
                                    {
                                        var planes = image.GetPlanes();
                                        AppLog.Debug("Encoder",
                                            $"Image d'entrée : {image.Width}x{image.Height}, " +
                                            $"plans={planes?.Length ?? 0}, " +
                                            $"Y rowStride={planes?[0].RowStride} " +
                                            $"pixelStride={planes?[0].PixelStride}, " +
                                            $"octets attendus={queuedSize} (I420 théorique={_frameBytes})");
                                    }

                                    YuvFrameCopy.CopyI420ToImage(pending, _width, _height, image);
                                    written = true;
                                }
                                else if (input != null && input.Capacity() >= pending.Length)
                                {
                                    input.Clear();
                                    input.Put(pending);
                                    queuedSize = pending.Length;
                                    written = true;
                                }

                                // Le tampon d'entrée doit toujours être rendu, même vide :
                                // sinon le codec finit par ne plus en fournir (blocage).
                                _encoder.QueueInputBuffer(
                                    inputIndex,
                                    0,
                                    written ? queuedSize : 0,
                                    presentationTimeUs,
                                    MediaCodecBufferFlags.None);
                            }
                            finally
                            {
                                try { image?.Close(); } catch { }
                            }

                            if (written)
                            {
                                presentationTimeUs += frameDurationUs;
                                _encodedFrames++;
                                progressed = true;
                            }
                            else
                            {
                                Interlocked.Increment(ref _droppedFrames);

                                if (_writeFailureLogs++ < 3)
                                {
                                    AppLog.Error("Encoder",
                                        "Image d'entrée inexploitable (format couleur non honoré ?) " +
                                        $"pour une frame de {_frameBytes} octets");
                                }
                            }

                            _pool.Add(pending);
                            pending = null;
                            pendingSinceMs = 0;
                        }
                        else
                        {
                            // L'encodeur n'accepte rien : abandonner la frame au bout de
                            // 500 ms plutôt que la retenir indéfiniment (sinon le pool se
                            // vide, la capture n'a plus de buffer et l'aperçu se fige).
                            long nowMs = global::Android.OS.SystemClock.ElapsedRealtime();
                            if (pendingSinceMs == 0)
                            {
                                pendingSinceMs = nowMs;
                            }
                            else if (nowMs - pendingSinceMs > PendingTimeoutMs)
                            {
                                Interlocked.Increment(ref _droppedFrames);
                                _pool.Add(pending);
                                pending = null;
                                pendingSinceMs = 0;

                                if (_stallLogs++ < 5)
                                {
                                    AppLog.Warn("Encoder",
                                        "Encodeur saturé : frame abandonnée après 500 ms sans buffer d'entrée");
                                }
                            }
                        }
                    }

                    if (DrainOutputs())
                    {
                        break;
                    }

                    if (!_running && pending == null && !endQueued && _queue.IsEmpty)
                    {
                        var inputIndex = _encoder!.DequeueInputBuffer(InputTimeoutUs);
                        if (inputIndex >= 0)
                        {
                            _encoder.QueueInputBuffer(inputIndex, 0, 0, presentationTimeUs, MediaCodecBufferFlags.EndOfStream);
                            endQueued = true;
                        }
                    }

                    if (endQueued && ++endWaitLoops > 600)
                    {
                        // Garde-fou : certains encodeurs n'émettent jamais l'EOS.
                        break;
                    }

                    // Diagnostic : état de la boucle une fois par seconde (Debug seulement :
                    // pas de formatage en Release, la boucle d'encodage est chaude).
                    long statsMs = global::Android.OS.SystemClock.ElapsedRealtime();
                    if (AppLog.IsDebugEnabled && statsMs - lastStatsMs >= 1000)
                    {
                        lastStatsMs = statsMs;
                        AppLog.Debug("Encoder",
                            $"encodage : {_encodedFrames} frames, " +
                            $"{Interlocked.Read(ref _droppedFrames)} droppées, file={_queue.Count}, " +
                            $"pool={_pool.Count}, enAttente={(pending != null ? 1 : 0)}");
                    }

                    if (!progressed && pending == null)
                    {
                        // Rien à faire : ne pas brûler un cœur (l'aperçu serait figé).
                        Thread.Sleep(2);
                    }
                }
            }
            catch (Exception ex)
            {
                Raise($"Erreur encodage : {ex.Message}");
            }
            finally
            {
                while (_queue.TryDequeue(out var left))
                {
                    _pool.Add(left);
                }
            }
        }

        /// <summary>
        /// Octets réellement attendus par l'encodeur pour une frame, d'après les tampons
        /// des plans de l'Image. Le rowStride peut être supérieur à la largeur (padding
        /// matériel) : c'est cette taille-là qu'il faut déclarer au codec.
        /// </summary>
        private static int ImageBytes(global::Android.Media.Image image)
        {
            try
            {
                var planes = image.GetPlanes();
                if (planes == null || planes.Length == 0)
                {
                    return 0;
                }

                int total = 0;
                foreach (var plane in planes)
                {
                    var buffer = plane.Buffer;
                    if (buffer != null)
                    {
                        total += buffer.Capacity();
                    }
                }

                return total;
            }
            catch
            {
                return 0;
            }
        }

        private bool DrainOutputs()
        {
            for (int i = 0; i < 16; i++)
            {
                int index = _encoder!.DequeueOutputBuffer(_bufferInfo, 0);

                if (_outputLogs < 20)
                {
                    _outputLogs++;
                    AppLog.Debug("Encoder",
                        $"sortie brute #{_outputLogs} : index={index}, taille={_bufferInfo.Size}, " +
                        $"drapeaux={_bufferInfo.Flags}");
                }

                if (index == (int)MediaCodecInfoState.TryAgainLater)
                {
                    return false;
                }

                if (index == (int)MediaCodecInfoState.OutputFormatChanged)
                {
                    ConfigureMuxer();
                    continue;
                }

                if (index == (int)MediaCodecInfoState.OutputBuffersChanged)
                {
                    continue;
                }

                if (index < 0)
                {
                    return false;
                }

                var buffer = _encoder.GetOutputBuffer(index);
                if (buffer != null && _bufferInfo.Size > 0 && _muxerStarted && _muxer != null)
                {
                    // Écriture répétée : le fichier reste à 30 fps (fluide) et dure
                    // « facteur de ralenti » fois plus longtemps. Le même échantillon
                    // compressé est muxé plusieurs fois → aucun coût d'encodage.
                    for (int repeat = 0; repeat < _repeatFactor; repeat++)
                    {
                        buffer.Position(_bufferInfo.Offset);
                        buffer.Limit(_bufferInfo.Offset + _bufferInfo.Size);

                        _bufferInfo.PresentationTimeUs = _muxerPtsUs;
                        _muxerPtsUs += _sampleDurationUs;

                        _muxer.WriteSampleData(_trackIndex, buffer, _bufferInfo);
                    }
                }

                bool endOfStream = (_bufferInfo.Flags & MediaCodecBufferFlags.EndOfStream) != 0;
                _encoder.ReleaseOutputBuffer(index, false);

                if (endOfStream)
                {
                    AppLog.Info("Encoder",
                        $"Fin de flux atteinte : {_encodedFrames} frames encodées, {_droppedFrames} droppées");
                    return true;
                }
            }

            return false;
        }

        private void ConfigureMuxer()
        {
            if (_muxerStarted || _muxer == null || _encoder == null) return;

            var format = _encoder.OutputFormat;
            if (format == null) return;

            _trackIndex = _muxer.AddTrack(format);
            if (_orientationHint != 0)
            {
                _muxer.SetOrientationHint(_orientationHint);
            }

            _muxer.Start();
            _muxerStarted = true;

            AppLog.Info("Encoder", $"Piste ajoutée et muxer démarré : {format}");
        }

        private void ReleaseCodec()
        {
            try { _encoder?.Stop(); } catch { }
            try { _encoder?.Release(); } catch { }
            try { _encoder?.Dispose(); } catch { }
            _encoder = null;

            try
            {
                if (_muxerStarted) _muxer?.Stop();
            }
            catch { }
            try { _muxer?.Release(); } catch { }
            try { _muxer?.Dispose(); } catch { }
            _muxer = null;
            _muxerStarted = false;
        }

        private async Task AddToGallery(string filePath)
        {
            try
            {
                var completion = new TaskCompletionSource<bool>();
                var callback = new ScanCallback((_, uri) => completion.TrySetResult(uri != null));

                MediaScannerConnection.ScanFile(
                    _context,
                    [filePath],
                    ["video/mp4"],
                    callback);

                // MediaScannerConnection garde la référence Java jusqu'à la fin du scan :
                // on ne libère pas callback ici (le GC s'en charge), pour éviter un
                // rappel JNI vers un objet managé déjà disposé.
                await Task.WhenAny(completion.Task, Task.Delay(3000));

                if (!completion.Task.IsCompletedSuccessfully || !completion.Task.Result)
                {
                    Raise("Vidéo enregistrée (indexation galerie non confirmée)");
                }
            }
            catch (Exception ex)
            {
                Raise($"Vidéo enregistrée, erreur galerie : {ex.Message}");
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _running = false;
                try { _thread?.Join(5000); } catch { }
                ReleaseCodec();
            }

            base.Dispose(disposing);
        }

        private sealed class ScanCallback(Action<string?, AndroidUri?> callback)
            : Java.Lang.Object, MediaScannerConnection.IOnScanCompletedListener
        {
            public void OnScanCompleted(string? path, AndroidUri? uri) => callback(path, uri);
        }
    }
}
