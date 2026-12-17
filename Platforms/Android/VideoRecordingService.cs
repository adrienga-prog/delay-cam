using Android.Media;
using Android.Content;
using Android.Provider;
using System.Collections.Concurrent;
using AndroidUri = Android.Net.Uri;
using JavaFile = Java.IO.File;
using SystemPath = System.IO.Path;

namespace Delay_Cam.Platforms.Android
{
    /// <summary>
    /// Service d'enregistrement vidéo haute fréquence (30-240 fps)
    /// Utilise MediaCodec pour encoder les frames JPEG en vidéo MP4
    /// </summary>
    public class VideoRecordingService(Context context) : IDisposable
    {
        private MediaCodec? _encoder;
        private MediaMuxer? _muxer;
        private bool _isRecording;
        private int _trackIndex = -1;
        private int _sensorOrientation = 0;
        private long _frameCount;
        private DateTime _startTime;
        private int _targetFps;
        private int _playbackFps;
        private readonly ConcurrentQueue<byte[]> _frameQueue = new();
        private Thread? _encodingThread;
        private string? _outputPath;

        public event EventHandler<string>? StatusChanged;
        public bool IsRecording => _isRecording;
        public int TargetFps => _targetFps;

        /// <summary>
        /// Démarre l'enregistrement vidéo avec le framerate spécifié
        /// </summary>
        public async Task<bool> StartRecording(int fps, int width = 1280, int height = 720, int sensorOrientation = 0)
        {
            try
            {
                if (_isRecording) return false;

                _sensorOrientation = sensorOrientation;
                _targetFps = fps;
                _playbackFps = fps > 30 ? 30 : fps;
                _frameCount = 0;
                _startTime = DateTime.Now;

                // Créer le fichier de sortie
                var videoDir = global::Android.OS.Environment.GetExternalStoragePublicDirectory(
                    global::Android.OS.Environment.DirectoryDcim);
                var cameraDir = new JavaFile(videoDir, "Camera");
                if (!cameraDir.Exists())
                    cameraDir.Mkdirs();

                var fileName = $"DelayCam_{DateTime.Now:dd-MM-yy_HH-mm}_{fps}fps.mp4";
                var outputFile = new JavaFile(cameraDir, fileName);
                _outputPath = outputFile.AbsolutePath;

                // Configurer l'encodeur MediaCodec
                var format = MediaFormat.CreateVideoFormat(MediaFormat.MimetypeVideoAvc, width, height);
                format.SetInteger(MediaFormat.KeyBitRate, 12_000_000); // 12 Mbps
                // KeyFrameRate = fps de LECTURE : le fichier MP4 contient des timestamps
                // espacés de 1/_playbackFps → le player lit à cette vitesse → slow-motion.
                format.SetInteger(MediaFormat.KeyFrameRate, _playbackFps);
                format.SetInteger(MediaFormat.KeyColorFormat, 21); // COLOR_FormatYUV420SemiPlanar
                format.SetInteger(MediaFormat.KeyIFrameInterval, 1);

                _encoder = MediaCodec.CreateEncoderByType(MediaFormat.MimetypeVideoAvc);
                _encoder.Configure(format, null, null, MediaCodecConfigFlags.Encode);
                _encoder.Start();

                // Créer le muxer pour écrire le fichier MP4
                _muxer = new MediaMuxer(_outputPath, MuxerOutputType.Mpeg4);

                _isRecording = true;

                // Démarrer le thread d'encodage
                _encodingThread = new Thread(EncodingLoop) { IsBackground = true };
                _encodingThread.Start();

                StatusChanged?.Invoke(this, $"Enregistrement démarré à {fps} fps");
                return true;
            }
            catch (Exception ex)
            {
                StatusChanged?.Invoke(this, $"Erreur démarrage: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Ajoute une frame JPEG à encoder
        /// </summary>
        public void EnqueueFrame(byte[] jpegData)
        {
            if (!_isRecording) return;

            // Limiter la taille de la queue
            if (_frameQueue.Count < _targetFps * 10) // Max 10 secondes de buffer
            {
                _frameQueue.Enqueue(jpegData);
            }
        }

        /// <summary>
        /// Arrête l'enregistrement et sauvegarde le fichier
        /// </summary>
        public async Task<string?> StopRecording()
        {
            try
            {
                if (!_isRecording) return null;

                _isRecording = false;

                // Timeout proportionnel : à 240fps l'encodage prend bien plus de 5s.
                // On laisse (durée enregistrée × facteur slow-mo + marge) secondes.
                var recordedSeconds = (int)(DateTime.Now - _startTime).TotalSeconds;
                var slowFactor = _targetFps > _playbackFps ? _targetFps / _playbackFps : 1;
                var joinTimeoutMs = Math.Max(30_000, recordedSeconds * slowFactor * 1000 + 15_000);
                _encodingThread?.Join(joinTimeoutMs);

                // Finaliser l'encodage
                if (_encoder != null)
                {
                    try
                    {
                        _encoder.Stop();
                        _encoder.Release();
                        _encoder = null;
                    }
                    catch (Exception ex)
                    {
                        StatusChanged?.Invoke(this, $"Erreur stop encoder: {ex.Message}");
                    }
                }

                // Finaliser le muxer
                if (_muxer != null)
                {
                    try
                    {
                        _muxer.Stop();
                        _muxer.Release();
                        _muxer = null;
                    }
                    catch (Exception ex)
                    {
                        StatusChanged?.Invoke(this, $"Erreur stop muxer: {ex.Message}");
                    }
                }

                var duration = DateTime.Now - _startTime;
                StatusChanged?.Invoke(this, $"Enregistrement terminé: {_frameCount} frames en {duration.TotalSeconds:F1}s");

                // Ajouter à la galerie
                if (_outputPath != null && new JavaFile(_outputPath).Exists() && context != null)
                {
                    await AddVideoToGallery(_outputPath);
                    return _outputPath;
                }

                return null;
            }
            catch (Exception ex)
            {
                StatusChanged?.Invoke(this, $"Erreur arrêt: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Boucle d'encodage qui traite les frames JPEG
        /// </summary>
        private void EncodingLoop()
        {
            // Slow-motion par timestamps : chaque frame est espacée de 1/_playbackFps s.
            // Exemple 240fps capturé, _playbackFps=30 :
            //   1920 frames × 33333µs = 64s dans le fichier → lu à 30fps → ralenti ×8.
            // Exemple 30fps : 1/_playbackFps = 1/30 = normal.
            var frameDurationUs = 1_000_000L / _playbackFps;
            var presentationTimeUs = 0L;
            var bufferInfo = new MediaCodec.BufferInfo();
            bool muxerStarted = false;

            while (_isRecording || !_frameQueue.IsEmpty)
            {
                try
                {
                    // Encoder les frames en entrée
                    if (_frameQueue.TryDequeue(out var yuvData))
                    {
                        // Les données reçues sont déjà en NV21 (YUV_420_888), pas besoin de décoder JPEG
                        var inputBufferIndex = _encoder?.DequeueInputBuffer(10000);
                        if (inputBufferIndex >= 0)
                        {
                            var inputBuffer = _encoder?.GetInputBuffer(inputBufferIndex.Value);
                            if (inputBuffer != null)
                            {
                                inputBuffer.Clear();
                                inputBuffer.Put(yuvData);

                                 var pts = presentationTimeUs;
                                  _encoder?.QueueInputBuffer(
                                     inputBufferIndex.Value,
                                     0,
                                     yuvData.Length,
                                     pts,
                                     0
                                 );

                                 _frameCount++;
                                 presentationTimeUs += frameDurationUs;
                            }
                        }
                    }

                    // Récupérer et écrire les buffers de sortie
                    if (_encoder != null)
                    {
                        var outputBufferIndex = _encoder.DequeueOutputBuffer(bufferInfo, 10000);

                        if (outputBufferIndex == (int)MediaCodecInfoState.OutputFormatChanged)
                        {
                            // Format de sortie disponible, ajouter la piste au muxer
                            if (!muxerStarted && _muxer != null)
                            {
                                var outputFormat = _encoder.OutputFormat;
                                if (outputFormat != null)
                                {
                                    _trackIndex = _muxer.AddTrack(outputFormat);

                                    // Pour caméra frontale portrait : rotation 270°
                                    // (compense la rotation physique de 90° horaire des pixels JPEG)
                                    _muxer.SetOrientationHint(270);

                                    _muxer.Start();
                                    muxerStarted = true;
                                }
                            }
                        }
                        else if (outputBufferIndex >= 0)
                        {
                            var outputBuffer = _encoder.GetOutputBuffer(outputBufferIndex);
                            if (outputBuffer != null && bufferInfo.Size > 0 && muxerStarted && _muxer != null)
                            {
                                outputBuffer.Position(bufferInfo.Offset);
                                outputBuffer.Limit(bufferInfo.Offset + bufferInfo.Size);
                                _muxer.WriteSampleData(_trackIndex, outputBuffer, bufferInfo);
                            }

                            _encoder.ReleaseOutputBuffer(outputBufferIndex, false);

                            if ((bufferInfo.Flags & MediaCodecBufferFlags.EndOfStream) != 0)
                            {
                                break;
                            }
                        }
                    }

                    // Petite pause pour éviter de surcharger le CPU
                    if (_frameQueue.IsEmpty)
                    {
                        Thread.Sleep(5);
                    }
                }
                catch (Exception ex)
                {
                    StatusChanged?.Invoke(this, $"Erreur encodage frame: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Ajoute la vidéo à la galerie Android
        /// </summary>
        private async Task AddVideoToGallery(string filePath)
        {
            try
            {
                if (context == null) return;

                // Utiliser MediaScannerConnection pour ajouter à la galerie
                // C'est la méthode recommandée pour Android moderne
                var tcs = new TaskCompletionSource<bool>();

                MediaScannerConnection.ScanFile(
                    context,
                    new[] { filePath },
                    new[] { "video/mp4" },
                    new MediaScannerCallback((path, uri) =>
                    {
                        if (uri != null)
                        {
                            StatusChanged?.Invoke(this, "Vidéo ajoutée à la galerie");
                            tcs.TrySetResult(true);
                        }
                        else
                        {
                            StatusChanged?.Invoke(this, "Échec ajout galerie");
                            tcs.TrySetResult(false);
                        }
                    })
                );

                await tcs.Task;
            }
            catch (Exception ex)
            {
                StatusChanged?.Invoke(this, $"Erreur ajout galerie: {ex.Message}");
            }
        }

        private class MediaScannerCallback : Java.Lang.Object, MediaScannerConnection.IOnScanCompletedListener
        {
            private readonly Action<string?, AndroidUri?> _callback;

            public MediaScannerCallback(Action<string?, AndroidUri?> callback)
            {
                _callback = callback;
            }

            public void OnScanCompleted(string? path, AndroidUri? uri)
            {
                _callback?.Invoke(path, uri);
            }
        }

        public void Dispose()
        {
            if (_isRecording)
            {
                _ = StopRecording();
            }

            _encoder?.Dispose();
            _muxer?.Dispose();
        }
    }
}
