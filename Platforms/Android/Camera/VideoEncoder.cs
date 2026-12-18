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

        private readonly global::Android.Content.Context _context;
        private readonly int _width;
        private readonly int _height;
        private readonly int _captureFps;
        private readonly int _playbackFps;
        private readonly int _orientationHint;
        private readonly int _frameBytes;

        private readonly ConcurrentQueue<byte[]> _queue = new();
        private readonly ConcurrentBag<byte[]> _pool = new();
        private readonly MediaCodec.BufferInfo _bufferInfo = new();

        private MediaCodec? _encoder;
        private MediaMuxer? _muxer;
        private Thread? _thread;
        private volatile bool _running;
        private bool _muxerStarted;
        private int _trackIndex = -1;
        private string? _outputPath;
        private long _encodedFrames;
        private long _droppedFrames;

        public VideoEncoder(global::Android.Content.Context context, int width, int height, int captureFps, int playbackFps, int orientationHint)
        {
            _context = context;
            _width = width;
            _height = height;
            _captureFps = captureFps;
            _playbackFps = Math.Clamp(playbackFps, 1, 60);
            _orientationHint = ((orientationHint % 360) + 360) % 360;
            _frameBytes = YuvFrameCopy.I420Size(width, height);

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

                var directory = new JavaFile(
                    global::Android.OS.Environment.GetExternalStoragePublicDirectory(
                        global::Android.OS.Environment.DirectoryDcim),
                    "Camera");
                if (!directory.Exists())
                {
                    directory.Mkdirs();
                }

                var fileName = $"DelayCam_{DateTime.Now:dd-MM-yy_HH-mm}_{_captureFps}fps.mp4";
                var file = new JavaFile(directory, fileName);
                _outputPath = file.AbsolutePath;

                _muxer = new MediaMuxer(_outputPath, MuxerOutputType.Mpeg4);
                _muxerStarted = false;
                _trackIndex = -1;
                _encodedFrames = 0;
                _droppedFrames = 0;

                _running = true;
                _thread = new Thread(EncodeLoop) { IsBackground = true, Name = "DelayCamEncoder" };
                _thread.Start();

                Raise($"Enregistrement démarré ({_captureFps} fps capture → {_playbackFps} fps lecture)");
                return true;
            }
            catch (Exception ex)
            {
                ReleaseCodec();
                Raise($"Impossible de démarrer l'encodage : {ex.Message}");
                return false;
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

            if (_outputPath != null && new JavaFile(_outputPath).Exists())
            {
                if (_encodedFrames == 0)
                {
                    // Fichier sans aucune image : illisible dans tous les lecteurs.
                    try { new JavaFile(_outputPath).Delete(); } catch { }
                    Raise("Aucune image encodée : fichier supprimé (la caméra n'a rien fourni)");
                    return null;
                }

                await AddToGallery(_outputPath);
                Raise($"Vidéo enregistrée : {Path.GetFileName(_outputPath)} ({_encodedFrames} frames, {_droppedFrames} droppées)");
                return _outputPath;
            }

            Raise("Aucun fichier vidéo produit");
            return null;
        }

        /// <summary>Boucle d'encodage : alimente MediaCodec, vide les sorties, muxe.</summary>
        private void EncodeLoop()
        {
            var frameDurationUs = 1_000_000L / _playbackFps;
            var presentationTimeUs = 0L;
            byte[]? pending = null;
            bool endQueued = false;
            int endWaitLoops = 0;

            try
            {
                while (true)
                {
                    if (pending == null && _queue.TryDequeue(out var dequeued))
                    {
                        pending = dequeued;
                    }

                    if (pending != null && !endQueued)
                    {
                        var inputIndex = _encoder!.DequeueInputBuffer(0);
                        if (inputIndex >= 0)
                        {
                            int queuedSize = 0;
                            bool written = false;

                            // 1) Voie nominale : COLOR_FormatYUV420Flexible + Image (strides
                            //    de l'encodeur respectés).
                            var image = _encoder.GetInputImage(inputIndex);
                            try
                            {
                                if (image != null)
                                {
                                    YuvFrameCopy.CopyI420ToImage(pending, _width, _height, image);
                                    written = true;
                                }
                                else
                                {
                                    // 2) Repli : certains encodeurs n'exposent pas d'Image.
                                    var input = _encoder.GetInputBuffer(inputIndex);
                                    if (input != null && input.Capacity() >= pending.Length)
                                    {
                                        input.Clear();
                                        input.Put(pending);
                                        queuedSize = pending.Length;
                                        written = true;
                                    }
                                }

                                // Le buffer d'entrée doit toujours être rendu à l'encodeur,
                                // sinon le codec finit par ne plus en fournir (blocage).
                                _encoder.QueueInputBuffer(
                                    inputIndex,
                                    0,
                                    queuedSize,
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
                            }
                            else
                            {
                                Interlocked.Increment(ref _droppedFrames);
                            }

                            _pool.Add(pending);
                            pending = null;
                        }
                    }

                    if (DrainOutputs())
                    {
                        break;
                    }

                    if (!_running && pending == null && !endQueued && _queue.IsEmpty)
                    {
                        var inputIndex = _encoder!.DequeueInputBuffer(0);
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

                    if (pending == null && _queue.IsEmpty)
                    {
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

        private bool DrainOutputs()
        {
            for (int i = 0; i < 16; i++)
            {
                int index = _encoder!.DequeueOutputBuffer(_bufferInfo, 0);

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
                    buffer.Position(_bufferInfo.Offset);
                    buffer.Limit(_bufferInfo.Offset + _bufferInfo.Size);
                    _muxer.WriteSampleData(_trackIndex, buffer, _bufferInfo);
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
