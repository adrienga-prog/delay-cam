using Android.Content;
using Android.Graphics;
using Android.Media;
using Android.Views;
using System.Collections.Concurrent;
using AndroidColor = Android.Graphics.Color;
using AndroidRect = Android.Graphics.Rect;

namespace Delay_Cam.Platforms.Android
{
    /// <summary>
    /// Vue native Android qui affiche un flux vidéo avec délai configurable
    /// Utilise un buffer circulaire pour stocker les frames et les rejouer avec décalage
    /// </summary>
    public class DelayedCameraSurfaceView : SurfaceView, ISurfaceHolderCallback
    {
        private readonly object _lock = new();
        private ISurfaceHolder? _holder;
        private bool _isRunning;
        private readonly ConcurrentQueue<DelayedFrame> _frameBuffer = new();
        private int _delayMs = 5000; // Délai par défaut: 5 secondes
        private Thread? _renderThread;
        private DateTime _lastFrameTime = DateTime.MinValue;
        private int _targetFps = 30; // FPS de rendu par défaut
        private int _frameIntervalMs = 33; // Intervalle entre frames (33ms = ~30 fps)

        public event EventHandler<string>? StatusChanged;

        public DelayedCameraSurfaceView(Context context) : base(context)
        {
            _holder = Holder;
            _holder?.AddCallback(this);
        }

        public void SetDelay(int delaySeconds)
        {
            _delayMs = delaySeconds * 1000;
            StatusChanged?.Invoke(this, $"Délai: {delaySeconds}s");
        }

        public void SetTargetFps(int fps)
        {
            _targetFps = fps;
            _frameIntervalMs = 1000 / fps;
            StatusChanged?.Invoke(this, $"FPS cible: {fps}");
        }

        public void EnqueueFrame(byte[] jpegData)
        {
            if (!_isRunning) return;

            // Limiter selon le FPS cible
            var now = DateTime.Now;
            if ((now - _lastFrameTime).TotalMilliseconds < _frameIntervalMs)
                return;

            _lastFrameTime = now;

            var frame = new DelayedFrame
            {
                Timestamp = now,
                JpegData = jpegData
            };

            _frameBuffer.Enqueue(frame);

            // Garder un buffer suffisant : délai + 5 secondes
            var cutoff = now.AddMilliseconds(-(_delayMs + 5000));
            while (_frameBuffer.TryPeek(out var old) && old.Timestamp < cutoff)
            {
                _frameBuffer.TryDequeue(out _);
            }
        }

        public void SurfaceCreated(ISurfaceHolder holder)
        {
            _isRunning = true;
            _renderThread = new Thread(RenderLoop) { IsBackground = true };
            _renderThread.Start();
            StatusChanged?.Invoke(this, "Surface créée");
        }

        public void SurfaceChanged(ISurfaceHolder holder, Format format, int width, int height)
        {
            StatusChanged?.Invoke(this, $"Surface: {width}x{height}");
        }

        public void SurfaceDestroyed(ISurfaceHolder holder)
        {
            _isRunning = false;
            _renderThread?.Join(2000);
            lock (_lock) { _holder = null; }
            StatusChanged?.Invoke(this, "Surface détruite");
        }

        private void RenderLoop()
        {
            var frameCount = 0;
            var lastLogTime = DateTime.MinValue;
            var lastRenderTime = DateTime.Now;

            while (_isRunning)
            {
                try
                {
                    // Calcul dynamique du sleep selon le FPS cible
                    var targetInterval = _frameIntervalMs;
                    var now = DateTime.Now;
                    var elapsed = (now - lastRenderTime).TotalMilliseconds;
                    var sleepTime = Math.Max(1, targetInterval - (int)elapsed);

                    Thread.Sleep(sleepTime);
                    lastRenderTime = DateTime.Now;

                    if (_frameBuffer.IsEmpty)
                        continue;

                    // Log périodique (toutes les 3 secondes)
                    if ((now - lastLogTime).TotalSeconds >= 3)
                    {
                        StatusChanged?.Invoke(this, $"Buffer: {_frameBuffer.Count} frames, Rendu: {frameCount} frames @ {_targetFps} fps");
                        lastLogTime = now;
                        frameCount = 0;
                    }

                    // Si délai = 0, afficher la frame la plus récente (mode aperçu direct)
                    if (_delayMs == 0)
                    {
                        // Optimisation : prendre directement la dernière sans itérer
                        DelayedFrame? latestFrame = null;

                        // Vider les anciennes frames et garder seulement la plus récente
                        while (_frameBuffer.TryDequeue(out var frame))
                        {
                            latestFrame = frame;

                            // Si le buffer a plus de 2 frames, continuer à vider
                            if (_frameBuffer.Count <= 1)
                                break;
                        }

                        if (latestFrame != null)
                        {
                            DrawFrame(latestFrame.JpegData);
                            frameCount++;
                        }
                    }
                    else
                    {
                        // Mode délai : trouver la frame à afficher (délai en arrière)
                        var targetTime = DateTime.Now.AddMilliseconds(-_delayMs);
                        DelayedFrame? bestFrame = null;
                        var minDiff = TimeSpan.MaxValue;

                        foreach (var frame in _frameBuffer)
                        {
                            var diff = (frame.Timestamp - targetTime).Duration();
                            if (diff < minDiff)
                            {
                                minDiff = diff;
                                bestFrame = frame;
                            }
                        }

                        // Afficher la meilleure frame trouvée, même si elle n'est pas parfaite
                        if (bestFrame != null && minDiff.TotalSeconds < 2)
                        {
                            DrawFrame(bestFrame.JpegData);
                            frameCount++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    StatusChanged?.Invoke(this, $"Erreur rendu: {ex.Message}");
                }
            }
        }

        private void DrawFrame(byte[] nv21Data)
        {
            ISurfaceHolder? holder;
            lock (_lock) { holder = _holder; }
            if (holder == null) return;

            Canvas? canvas = null;
            try
            {
                canvas = holder.LockCanvas();
                if (canvas == null) return;

                // Décoder NV21 → Bitmap via YuvImage (évite tout aller-retour JPEG)
                // La largeur/hauteur est fixée à 1280×720 côté ImageReader
                const int imgW = 1280;
                const int imgH = 720;

                Bitmap? bitmap = null;
                try
                {
                    var yuvImage = new YuvImage(nv21Data, ImageFormatType.Nv21, imgW, imgH, null);
                    using var ms = new System.IO.MemoryStream();
                    yuvImage.CompressToJpeg(new AndroidRect(0, 0, imgW, imgH), 80, ms);
                    var jpegBytes = ms.ToArray();
                    bitmap = BitmapFactory.DecodeByteArray(jpegBytes, 0, jpegBytes.Length);
                }
                catch
                {
                    return;
                }

                if (bitmap == null) return;

                try
                {
                    var canvasWidth = canvas.Width;
                    var canvasHeight = canvas.Height;

                    canvas.DrawColor(AndroidColor.Black);

                    // Rotation 270° via transformation canvas (évite Bitmap.CreateBitmap = ~3,6 Mo)
                    canvas.Save();
                    canvas.Translate(canvasWidth / 2f, canvasHeight / 2f);
                    canvas.Rotate(270);

                    float vpW = canvasHeight;
                    float vpH = canvasWidth;
                    float vpRatio = vpW / vpH;
                    float bmpRatio = (float)imgW / imgH;

                    float srcLeft, srcTop, srcRight, srcBottom;
                    if (bmpRatio > vpRatio)
                    {
                        float newW = imgH * vpRatio;
                        srcLeft = (imgW - newW) / 2f;
                        srcTop = 0;
                        srcRight = srcLeft + newW;
                        srcBottom = imgH;
                    }
                    else
                    {
                        float newH = imgW / vpRatio;
                        srcLeft = 0;
                        srcTop = (imgH - newH) / 2f;
                        srcRight = imgW;
                        srcBottom = srcTop + newH;
                    }

                    var src = new AndroidRect((int)srcLeft, (int)srcTop, (int)srcRight, (int)srcBottom);
                    var dst = new AndroidRect(-(int)(vpW / 2f), -(int)(vpH / 2f), (int)(vpW / 2f), (int)(vpH / 2f));
                    canvas.DrawBitmap(bitmap, src, dst, null);
                    canvas.Restore();
                }
                finally
                {
                    bitmap.Recycle();
                }
            }
            catch (Exception ex)
            {
                StatusChanged?.Invoke(this, $"DrawFrame error: {ex.Message}");
            }
            finally
            {
                if (canvas != null)
                {
                    try { holder.UnlockCanvasAndPost(canvas); } catch { }
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _isRunning = false;
                _renderThread?.Join(1000);
                lock (_lock) { _holder = null; }
                Holder?.RemoveCallback(this);
            }
            base.Dispose(disposing);
        }

        private class DelayedFrame
        {
            public DateTime Timestamp { get; set; }
            public byte[] JpegData { get; set; } = [];
        }
    }
}
