using Android.Hardware.Camera2;
using Android.Media;
using Delay_Cam.Services;
using AndroidImage = Android.Media.Image;
using AndroidSurface = Android.Views.Surface;

namespace Delay_Cam.Platforms.Android.Camera
{
    /// <summary>
    /// Pipeline caméra Camera2 → ImageReader (YUV_420_888).
    ///
    /// Une frame capturée alimente deux consommateurs, sans jamais passer par le
    /// thread UI et sans conversion JPEG :
    ///  1. buffer de délai (frames 640×360 I420, poolées) lu par le rendu OpenGL ;
    ///  2. encodeur H.264 (frames 1280×720 I420 pleine résolution) si un
    ///     enregistrement est en cours.
    /// </summary>
    internal sealed class CameraEngine : Java.Lang.Object
    {
        private readonly global::Android.Content.Context _context;
        private readonly DelayFrameRing _ring;
        private readonly byte[] _previewScratch = new byte[DelayCamSettings.PreviewFrameBytes];
        private readonly byte[] _rowScratch = new byte[8192];

        private global::Android.OS.HandlerThread? _cameraThread;
        private global::Android.OS.Handler? _cameraHandler;
        private CameraManager? _cameraManager;
        private CameraDevice? _device;
        private CameraCaptureSession? _session;
        private ImageReader? _imageReader;
        private AndroidSurface? _surface;
        private volatile VideoEncoder? _encoder;
        private volatile bool _running;
        private volatile bool _stopping;
        private int _requestedFps = 30;
        private long _delayNs = 5 * 1_000_000_000L;
        private long _lastStoredNs;
        private bool _previewStarted;
        private long _framesReceived;
        private long _lastRateCheckNs;

        public CameraEngine(global::Android.Content.Context context)
        {
            _context = context;
            _ring = new DelayFrameRing(DelayCamSettings.RingCapacity, DelayCamSettings.PreviewFrameBytes);
        }

        public event EventHandler<string>? StatusChanged;
        public event EventHandler? PreviewReady;

        public DelayFrameRing Ring => _ring;

        public int SensorOrientation { get; private set; } = 90;

        public bool IsFrontFacing { get; private set; } = true;

        /// <summary>Cadence de capture réellement demandée (bornée à ce qu'une session normale accepte).</summary>
        public int CaptureFps => _requestedFps;

        public long DelayNs => Interlocked.Read(ref _delayNs);

        public bool IsRunning => _running;

        public bool IsRecording => _encoder?.IsRunning == true;

        public void SetDelaySeconds(double seconds)
        {
            long ns = (long)(Math.Clamp(seconds, 0d, 120d) * 1_000_000_000d);
            Interlocked.Exchange(ref _delayNs, ns);
        }

        public void SetCaptureFps(int fps)
        {
            // Une session Camera2 « normale » n'accepte pas 120/240 fps : la capture
            // haut débit exige une ConstrainedHighSpeedCaptureSession (non gérée ici).
            // On borne donc la demande, et l'éventuel ralenti dépend du rapport
            // capture/lecture à l'encodage.
            _requestedFps = Math.Clamp(fps, 15, 60);

            if (_requestedFps != fps)
            {
                Raise($"Capture limitée à {_requestedFps} fps par la session caméra");
            }

            if (_running && _session != null && _device != null && _surface != null)
            {
                StartRepeating();
            }
        }

        private void Raise(string message) => StatusChanged?.Invoke(this, message);

        public void Start()
        {
            if (_running) return;

            try
            {
                _cameraThread = new global::Android.OS.HandlerThread("DelayCamCapture");
                _cameraThread.Start();
                _cameraHandler = new global::Android.OS.Handler(_cameraThread.Looper!);

                _cameraManager = _context.GetSystemService(global::Android.Content.Context.CameraService) as CameraManager;
                if (_cameraManager == null)
                {
                    Raise("Service caméra indisponible");
                    Stop();
                    return;
                }

                if (!SelectCamera(out var cameraId, out _))
                {
                    Stop();
                    return;
                }

                _imageReader = ImageReader.NewInstance(
                    DelayCamSettings.CaptureWidth,
                    DelayCamSettings.CaptureHeight,
                    global::Android.Graphics.ImageFormatType.Yuv420888,
                    4);
                _imageReader.SetOnImageAvailableListener(new FrameListener(this), _cameraHandler);
                _surface = _imageReader.Surface;

                _lastStoredNs = 0;
                _previewStarted = false;
                _ring.Clear();

                _running = true;
                _cameraManager.OpenCamera(cameraId, new DeviceCallback(this), _cameraHandler);

                Raise($"Caméra {(IsFrontFacing ? "frontale" : "arrière")} en cours d'ouverture ({_requestedFps} fps)");
            }
            catch (Exception ex)
            {
                Raise($"Erreur démarrage caméra : {ex.Message}");
                Stop();
            }
        }

        public void Stop()
        {
            _running = false;
            _stopping = true;

            try { _session?.StopRepeating(); } catch { }
            try { _session?.Close(); } catch { }
            _session = null;

            try { _device?.Close(); } catch { }
            _device = null;

            try { _imageReader?.Close(); } catch { }
            _imageReader = null;

            try { _surface?.Release(); } catch { }
            _surface = null;

            var thread = _cameraThread;
            _cameraThread = null;
            _cameraHandler = null;

            if (thread != null)
            {
                try
                {
                    thread.QuitSafely();
                    thread.Join(500);
                }
                catch { }
            }

            _ring.Clear();
            _stopping = false;
        }

        private bool SelectCamera(out string cameraId, out CameraCharacteristics characteristics)
        {
            cameraId = string.Empty;
            characteristics = null!;

            var manager = _cameraManager;
            if (manager == null) return false;

            var ids = manager.GetCameraIdList();
            if (ids == null || ids.Length == 0)
            {
                Raise("Aucune caméra détectée");
                return false;
            }

            // Priorité à la caméra frontale (usage « selfie / face caméra »), repli arrière.
            foreach (var id in ids)
            {
                var candidate = manager.GetCameraCharacteristics(id);
                var facing = (candidate?.Get(CameraCharacteristics.LensFacing) as Java.Lang.Integer)?.IntValue();
                if (facing == (int)LensFacing.Front)
                {
                    cameraId = id;
                    characteristics = candidate!;
                    IsFrontFacing = true;
                    break;
                }
            }

            if (string.IsNullOrEmpty(cameraId))
            {
                cameraId = ids[0];
                characteristics = manager.GetCameraCharacteristics(cameraId)!;
                IsFrontFacing = false;
            }

            var orientation = characteristics.Get(CameraCharacteristics.SensorOrientation) as Java.Lang.Integer;
            SensorOrientation = orientation?.IntValue() ?? 90;

            return true;
        }

        private void OnCameraOpened(CameraDevice device)
        {
            if (!_running || _stopping)
            {
                try { device.Close(); } catch { }
                return;
            }

            _device = device;
            CreateSession();
        }

        private void OnCameraReleased()
        {
            _device = null;
            _session = null;
        }

        private void OnCameraError(CameraError error)
        {
            Raise(error switch
            {
                CameraError.CameraInUse => "Caméra déjà utilisée par une autre application",
                CameraError.MaxCamerasInUse => "Trop de caméras ouvertes",
                CameraError.CameraDisabled => "Caméra désactivée par le système",
                CameraError.CameraDevice => "Erreur matérielle caméra",
                CameraError.CameraService => "Service caméra en échec",
                _ => $"Erreur caméra : {error}"
            });

            _running = false;
        }

        private void CreateSession()
        {
            var device = _device;
            var surface = _surface;
            if (device == null || surface == null) return;

            try
            {
                var callback = new SessionCallback(this);

                if (global::Android.OS.Build.VERSION.SdkInt >= global::Android.OS.BuildVersionCodes.R)
                {
#pragma warning disable CA1416
                    var outputConfig = new global::Android.Hardware.Camera2.Params.OutputConfiguration(surface);
                    var sessionConfig = new global::Android.Hardware.Camera2.Params.SessionConfiguration(
                        (int)global::Android.Hardware.Camera2.Params.SessionType.Regular,
                        [outputConfig],
                        new HandlerExecutor(_cameraHandler!),
                        callback);

                    device.CreateCaptureSession(sessionConfig);
#pragma warning restore CA1416
                }
                else
                {
#pragma warning disable CA1422
                    device.CreateCaptureSession([surface], callback, _cameraHandler);
#pragma warning restore CA1422
                }
            }
            catch (Exception ex)
            {
                Raise($"Erreur création session : {ex.Message}");
            }
        }

        private void OnSessionConfigured(CameraCaptureSession session)
        {
            if (!_running || _stopping)
            {
                try { session.Close(); } catch { }
                return;
            }

            _session = session;
            StartRepeating();
        }

        private void OnSessionConfigureFailed()
        {
            Raise("Configuration de la session caméra refusée");
            _running = false;
        }

        private void StartRepeating()
        {
            var device = _device;
            var session = _session;
            var surface = _surface;
            if (device == null || session == null || surface == null) return;

            try
            {
                var request = device.CreateCaptureRequest(CameraTemplate.Preview);
                if (request == null) return;

                request.AddTarget(surface);
                request.Set(
                    CaptureRequest.ControlAeTargetFpsRange!,
                    new global::Android.Util.Range(
                        Java.Lang.Integer.ValueOf(_requestedFps),
                        Java.Lang.Integer.ValueOf(_requestedFps)));

                session.SetRepeatingRequest(request.Build()!, null, _cameraHandler);
            }
            catch (Exception ex)
            {
                Raise($"Erreur capture continue : {ex.Message}");
            }
        }

        private void TrackCaptureRate(long timestampNs)
        {
            if (_lastRateCheckNs == 0)
            {
                _lastRateCheckNs = timestampNs;
                _framesReceived = 0;
                return;
            }

            long elapsed = timestampNs - _lastRateCheckNs;
            if (elapsed < 2_000_000_000L) return;

            double fps = _framesReceived * 1_000_000_000d / elapsed;
            _lastRateCheckNs = timestampNs;
            _framesReceived = 0;

            Raise($"Capture réelle {fps:F0} fps · buffer {_ring.Count} frames");
        }

        /// <summary>Appelé sur le thread caméra pour chaque frame disponible.</summary>
        private void OnImageAvailable(ImageReader reader)
        {
            if (_stopping) return;

            AndroidImage? image;
            try
            {
                image = reader.AcquireNextImage();
            }
            catch
            {
                return;
            }

            if (image == null) return;

            try
            {
                // Timestamp capteur : nanosecondes monotones (SENSOR_TIMESTAMP).
                long timestampNs = image.Timestamp;
                if (timestampNs <= 0)
                {
                    timestampNs = global::Android.OS.SystemClock.ElapsedRealtimeNanos();
                }

                _framesReceived++;
                TrackCaptureRate(timestampNs);

                // 1) Buffer de délai (aperçu 640×360, cadencé à PreviewStoreFps)
                long storeIntervalNs = 1_000_000_000L / DelayCamSettings.PreviewStoreFps;
                if (_lastStoredNs == 0 || timestampNs - _lastStoredNs >= storeIntervalNs)
                {
                    if (YuvFrameCopy.DownscaleToI420(
                            image,
                            DelayCamSettings.PreviewWidth,
                            DelayCamSettings.PreviewHeight,
                            _previewScratch,
                            _rowScratch))
                    {
                        _ring.Publish(_previewScratch, timestampNs);
                        _lastStoredNs = timestampNs;

                        if (!_previewStarted)
                        {
                            _previewStarted = true;
                            PreviewReady?.Invoke(this, EventArgs.Empty);
                        }
                    }
                }

                // 2) Enregistrement : frame pleine résolution, uniquement si un buffer est libre.
                var encoder = _encoder;
                if (encoder != null && encoder.IsRunning)
                {
                    if (encoder.TryRentBuffer(out var buffer) && buffer != null)
                    {
                        if (YuvFrameCopy.CopyToI420(image, buffer, _rowScratch))
                        {
                            encoder.Submit(buffer, timestampNs);
                        }
                        else
                        {
                            encoder.ReturnBuffer(buffer);
                        }
                    }
                    else
                    {
                        encoder.ReportDrop();
                    }
                }
            }
            catch (Exception ex)
            {
                Raise($"Erreur capture : {ex.Message}");
            }
            finally
            {
                try { image.Close(); } catch { }
            }
        }

        public bool StartRecording()
        {
            if (_encoder?.IsRunning == true) return true;

            if (_device == null)
            {
                Raise("Caméra non démarrée");
                return false;
            }

            StopRecordingInternal();

            // Cadence de lecture du fichier : 30 fps max → ralenti si la capture est plus rapide.
            int playbackFps = Math.Min(30, _requestedFps);

            var encoder = new VideoEncoder(
                _context,
                DelayCamSettings.CaptureWidth,
                DelayCamSettings.CaptureHeight,
                _requestedFps,
                playbackFps,
                SensorOrientation);

            encoder.StatusChanged += (_, message) => Raise(message);

            if (!encoder.Start())
            {
                encoder.Dispose();
                return false;
            }

            _encoder = encoder;
            return true;
        }

        public async Task<string?> StopRecordingAsync()
        {
            var encoder = _encoder;
            if (encoder == null) return null;

            string? path = await encoder.StopAsync();
            encoder.Dispose();
            _encoder = null;
            return path;
        }

        private void StopRecordingInternal()
        {
            var encoder = _encoder;
            if (encoder == null) return;

            _encoder = null;
            try
            {
                encoder.Dispose();
            }
            catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { Stop(); } catch { }
                StopRecordingInternal();
            }

            base.Dispose(disposing);
        }

        private sealed class FrameListener(CameraEngine engine)
            : Java.Lang.Object, ImageReader.IOnImageAvailableListener
        {
            public void OnImageAvailable(ImageReader? reader)
            {
                if (reader != null) engine.OnImageAvailable(reader);
            }
        }

        private sealed class DeviceCallback(CameraEngine engine) : CameraDevice.StateCallback
        {
            public override void OnOpened(CameraDevice camera) => engine.OnCameraOpened(camera);

            public override void OnDisconnected(CameraDevice camera)
            {
                try { camera.Close(); } catch { }
                engine.OnCameraReleased();
            }

            public override void OnError(
                CameraDevice camera,
                [global::Android.Runtime.GeneratedEnum] CameraError error)
            {
                try { camera.Close(); } catch { }
                engine.OnCameraError(error);
            }

            public override void OnClosed(CameraDevice camera) => engine.OnCameraReleased();
        }

        private sealed class SessionCallback(CameraEngine engine) : CameraCaptureSession.StateCallback
        {
            public override void OnConfigured(CameraCaptureSession session) => engine.OnSessionConfigured(session);

            public override void OnConfigureFailed(CameraCaptureSession session) => engine.OnSessionConfigureFailed();
        }

        private sealed class HandlerExecutor(global::Android.OS.Handler handler)
            : Java.Lang.Object, Java.Util.Concurrent.IExecutor
        {
            public void Execute(Java.Lang.IRunnable? command)
            {
                if (command != null) handler.Post(command);
            }
        }
    }
}
