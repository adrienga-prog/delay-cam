using System.Globalization;
using Android.Opengl;
using Delay_Cam.Services;
using IGL10 = Javax.Microedition.Khronos.Opengles.IGL10;
using EGLConfig = Javax.Microedition.Khronos.Egl.EGLConfig;
using JavaNio = Java.Nio;

namespace Delay_Cam.Platforms.Android.Camera
{
    /// <summary>
    /// Renderer OpenGL ES 2.0 : trois textures LUMINANCE (Y/U/V) converties en RGB
    /// par un shader, avec rotation et cadrage « cover » calculés côté vertices.
    /// </summary>
    internal sealed class PreviewRenderer(GlDelayPreviewView owner)
        : Java.Lang.Object, GLSurfaceView.IRenderer
    {
        private const string VertexShaderSource = """
            attribute vec2 aPosition;
            attribute vec2 aTexCoord;
            varying vec2 vTexCoord;
            void main()
            {
                gl_Position = vec4(aPosition, 0.0, 1.0);
                vTexCoord = aTexCoord;
            }
            """;

        private const string FragmentShaderSource = """
            precision mediump float;
            varying vec2 vTexCoord;
            uniform sampler2D uTexY;
            uniform sampler2D uTexU;
            uniform sampler2D uTexV;
            void main()
            {
                float y = texture2D(uTexY, vTexCoord).r;
                float u = texture2D(uTexU, vTexCoord).r - 0.5;
                float v = texture2D(uTexV, vTexCoord).r - 0.5;
                y = 1.164383 * (y - 0.0625);
                float r = y + 1.596027 * v;
                float g = y - 0.391762 * u - 0.812968 * v;
                float b = y + 2.017232 * u;
                gl_FragColor = vec4(r, g, b, 1.0);
            }
            """;

        /// <summary>
        /// Variante « texture externe » (SurfaceTexture alimentée par la caméra).
        ///
        /// Indispensable pour la haute cadence : le HAL n'accepte la rafale 120/240 fps
        /// qu'avec une SurfaceTexture côté aperçu, et une SurfaceTexture **non consommée**
        /// cesse de recevoir des images. On la consomme donc ici, via
        /// <c>samplerExternalOES</c> + <c>updateTexImage()</c> sur le thread GL.
        /// </summary>
        private const string ExternalVertexShaderSource = """
            attribute vec2 aPosition;
            attribute vec2 aTexCoord;
            varying vec2 vTexCoord;
            void main()
            {
                gl_Position = vec4(aPosition, 0.0, 1.0);

                // Coordonnées neutres : la rotation d'aperçu est déjà appliquée à la
                // SurfaceView, et la matrice renvoyée par SurfaceTexture arrivait à zéro
                // sur ce HAL (échantillonnage d'un seul texel → aperçu noir).
                vTexCoord = aTexCoord;
            }
            """;

        private const string ExternalFragmentShaderSource = """
            #extension GL_OES_EGL_image_external : require
            precision mediump float;
            varying vec2 vTexCoord;
            uniform samplerExternalOES uTexExternal;
            void main()
            {
                gl_FragColor = texture2D(uTexExternal, vTexCoord);
            }
            """;

        private readonly GlDelayPreviewView _owner = owner;
        private readonly float[] _positionData = new float[8];
        private readonly float[] _texCoordData = new float[8];

        // --- Diagnostic de l'aperçu haute cadence -------------------------------
        // Une SurfaceTexture alimentée par la caméra ne signale rien si le HAL ne la
        // remplit pas : sans compteur, un aperçu noir restait inexpliqué.
        private long _externalFrames;
        private long _externalEmptySinceMs;
        private bool _externalEmptyLogged;
        private long _lastTraceMs;
        private bool _externalMatrixLogged;
        private long _externalBlackSinceMs;
        private bool _externalBlackChecked;
        private int _externalBlackSamples;
        private JavaNio.ByteBuffer? _sampleBuffer;

        private byte[]? _frameBuffer;
        private JavaNio.ByteBuffer? _uploadY;
        private JavaNio.ByteBuffer? _uploadU;
        private JavaNio.ByteBuffer? _uploadV;
        private JavaNio.FloatBuffer? _positions;
        private JavaNio.FloatBuffer? _texCoords;

        private int _program;
        private int _aPosition;
        private int _aTexCoord;
        private int _uTexY;
        private int _uTexU;
        private int _uTexV;

        // --- Rendu « texture externe » (haute cadence) ---
        private int _externalProgram;
        private int _extAPosition;
        private int _extATexCoord;
        private int _extUTexMatrix;
        private int _extUTexExternal;
        private int _externalTextureId;
        private global::Android.Graphics.SurfaceTexture? _externalTexture;
        private int _externalWidth = 1280;
        private int _externalHeight = 720;
        private global::Android.Views.Surface? _highSpeedSurface;
        private readonly float[] _texMatrix = new float[16];

        /// <summary>
        /// Surface alimentée par la caméra en haute cadence (SurfaceTexture consommée par
        /// ce renderer). À fournir comme cible de session : sans elle, la rafale
        /// 120/240 fps est refusée par le HAL.
        /// </summary>
        public global::Android.Views.Surface? HighSpeedSurface => _highSpeedSurface;
        private int _texY;
        private int _texU;
        private int _texV;

        private int _viewWidth;
        private int _viewHeight;
        private int _rotation = 90;
        private bool _mirror;
        private volatile bool _geometryDirty = true;
        private long _lastTimestamp = -1;
        private long _emptySinceMs;
        private bool _emptyReported;
        private bool _firstFrameLogged;
        private bool _engineMissingLogged;

        public CameraEngine? Engine { get; set; }

        public void OnSurfaceCreated(IGL10? gl, EGLConfig? config)
        {
            try
            {
                string vendor = GLES20.GlGetString(GLES20.GlVendor) ?? "?";
                string renderer = GLES20.GlGetString(GLES20.GlRenderer) ?? "?";
                string version = GLES20.GlGetString(GLES20.GlVersion) ?? "?";

                AppLog.Info("GL", $"Contexte ES créé : {vendor} / {renderer} / {version}");

                BuildProgram();
                BuildTextures();
                BuildBuffers();
                BuildExternalProgram();
                BuildExternalTexture();

                _lastTimestamp = -1;
                _emptySinceMs = 0;
                _emptyReported = false;
                _firstFrameLogged = false;
                _externalBlackSamples = 0;

                int error = GLES20.GlGetError();
                if (error != GLES20.GlNoError)
                {
                    AppLog.Error("GL", $"Erreur OpenGL après initialisation : 0x{error:X}");
                }

                AppLog.Info("GL",
                    $"Programme={_program}, aPosition={_aPosition}, aTexCoord={_aTexCoord}, " +
                    $"textures Y/U/V={_texY}/{_texU}/{_texV}");

                if (_aPosition < 0 || _aTexCoord < 0)
                {
                    AppLog.Error("GL",
                        "Attribut de shader introuvable (localisation -1) : rien ne sera dessiné");
                }

                Engine?.Stats.GlState = "ok";
                Engine?.Stats.GlSurfaceCreated();
            }
            catch (Exception ex)
            {
                AppLog.Critical("GL", "Initialisation OpenGL impossible (écran noir)", ex);
                Engine?.ReportStatus($"Erreur OpenGL : {ex.Message}");
                if (Engine != null) Engine.Stats.GlState = "erreur";
                _program = 0;
            }
        }

        public void OnSurfaceChanged(IGL10? gl, int width, int height)
        {
            _viewWidth = width;
            _viewHeight = height;
            GLES20.GlViewport(0, 0, width, height);

            AppLog.Debug("GL", $"Surface dimensionnée : {width}x{height}");
            Engine?.Stats.GlSurfaceChanged();
            Engine?.Stats.SetViewSize(width, height);

            _owner.OnGlSurfaceChanged(width, height);
        }

        public void Configure(int width, int height, int rotation, bool mirror)
        {
            if (width == _viewWidth && height == _viewHeight && rotation == _rotation && mirror == _mirror)
            {
                return;
            }

            AppLog.Info("GL",
                $"Transformation : {width}x{height}, rotation={rotation}°, miroir={mirror}");

            _viewWidth = width;
            _viewHeight = height;
            _rotation = ((rotation % 360) + 360) % 360;
            _mirror = mirror;
            _geometryDirty = true;
        }

        public void OnDrawFrame(IGL10? gl)
        {
            GLES20.GlClearColor(0f, 0f, 0f, 1f);
            GLES20.GlClear(GLES20.GlColorBufferBit);

            if (_program == 0 || _viewWidth <= 0 || _viewHeight <= 0) return;

            if (_geometryDirty)
            {
                RebuildGeometry();
                _geometryDirty = false;
            }

            var engine = Engine;
            if (engine == null)
            {
                if (!_engineMissingLogged)
                {
                    _engineMissingLogged = true;
                    AppLog.Error("GL",
                        "Le rendu tourne mais aucun moteur caméra n'est attaché (écran noir)");
                }

                return;
            }

            _engineMissingLogged = false;

            // Trace de diagnostic (2 s) : distingue « le rendu ne tourne pas », « pas en
            // mode haute cadence » et « la SurfaceTexture ne reçoit rien ».
            // Niveau Debug : sans intérêt en production, et deux lignes par seconde.
            long traceNow = global::Android.OS.SystemClock.ElapsedRealtime();
            if (traceNow - _lastTraceMs >= 2000)
            {
                _lastTraceMs = traceNow;
                AppLog.Debug("GL",
                    $"trace rendu : hauteCadence={engine.IsHighSpeedMode}, " +
                    $"textureExterne={(_externalTexture != null ? "oui" : "non")}, " +
                    $"programme={_externalProgram}, " +
                    $"imagesExternes={Interlocked.Read(ref _externalFrames)}");
            }

            // Haute cadence : l'aperçu vient directement de la SurfaceTexture (texture
            // externe), il n'y a ni buffer de délai ni conversion YUV.
            if (Engine?.IsHighSpeedMode == true && _externalTexture != null && _externalProgram != 0)
            {
                if (_geometryDirty)
                {
                    RebuildGeometry();
                    _geometryDirty = false;
                }

                DrawExternal();
                CheckExternalFrames();
                CheckExternalBlackness();
                return;
            }

            // Hors haute cadence : on réarme le diagnostic de la prochaine session.
            _externalEmptySinceMs = 0;
            _externalEmptyLogged = false;
            _externalFrames = 0;
            _externalBlackSinceMs = 0;
            _externalBlackChecked = false;

            var stats = engine.Stats;
            long now = global::Android.OS.SystemClock.ElapsedRealtimeNanos();
            long delay = engine.DelayNs;
            long target = now - delay;

            long timestamp = engine.Ring.GetFrameTimestampAt(target);
            if (timestamp == 0)
            {
                stats.GlNoFrame();
                ReportEmptyBuffer(engine);
                return;
            }

            _emptySinceMs = 0;
            _emptyReported = false;

            if (!_firstFrameLogged)
            {
                _firstFrameLogged = true;
                AppLog.Info("GL",
                    $"Première frame affichée (délai={delay / 1_000_000} ms, " +
                    $"écart={EcartMs(now, timestamp, delay)} ms)");
            }

            if (timestamp != _lastTimestamp)
            {
                _frameBuffer ??= new byte[DelayCamSettings.PreviewFrameBytes];

                if (!engine.Ring.TryCopyFrame(timestamp, _frameBuffer))
                {
                    AppLog.Warn("GL", $"Frame {timestamp} évincée du buffer entre sélection et copie");
                    _lastTimestamp = -1;
                    return;
                }

                _lastTimestamp = timestamp;
                UploadPlanes(_frameBuffer);

                stats.GlUploaded();
                stats.SetFrameDelta(EcartMs(now, timestamp, delay));

                // Témoin pour le chien de garde du moteur : la capture peut continuer à
                // livrer des frames alors que l'image affichée ne bouge plus (thread GL
                // bloqué, surface perdue). Ce compteur permet de le détecter.
                engine.NotePreviewDraw();
            }

            Draw();
            stats.GlDrew();
        }

        private static long EcartMs(long nowNs, long frameNs, long delayNs) =>
            Math.Max(0, Math.Abs(nowNs - frameNs) - delayNs) / 1_000_000;

        /// <summary>
        /// Le rendu tourne mais rien à afficher : c'est le symptôme « écran noir ».
        /// On le signale une fois, dans le journal et dans la ligne de statut.
        /// </summary>
        private void ReportEmptyBuffer(CameraEngine engine)
        {
            // En haute cadence, le flux part directement dans l'encodeur : il n'y a
            // volontairement aucun aperçu à afficher.
            if (engine.IsHighSpeedMode)
            {
                if (!_emptyReported)
                {
                    _emptyReported = true;
                    AppLog.Info("GL", "Mode haute cadence : aperçu suspendu (flux dirigé vers l'encodeur)");
                }

                return;
            }

            long now = global::Android.OS.SystemClock.ElapsedRealtime();

            if (_emptySinceMs == 0)
            {
                _emptySinceMs = now;
                return;
            }

            if (_emptyReported || now - _emptySinceMs < 3000) return;

            _emptyReported = true;
            AppLog.Error("GL",
                "Le rendu tourne mais le buffer de délai est vide : aucune frame n'arrive " +
                "de la capture (ou toutes les conversions échouent)");
            engine.ReportStatus("Aucune image reçue de la caméra");
        }

        private void UploadPlanes(byte[] frame)
        {
            int width = DelayCamSettings.PreviewWidth;
            int height = DelayCamSettings.PreviewHeight;
            int ySize = width * height;
            int cSize = ySize / 4;

            Upload(_texY, frame, 0, ySize, width, height, _uploadY!);
            Upload(_texU, frame, ySize, cSize, width / 2, height / 2, _uploadU!);
            Upload(_texV, frame, ySize + cSize, cSize, width / 2, height / 2, _uploadV!);
        }

        private static void Upload(
            int texture,
            byte[] frame,
            int offset,
            int length,
            int width,
            int height,
            JavaNio.ByteBuffer upload)
        {
            GLES20.GlBindTexture(GLES20.GlTexture2d, texture);
            upload.Clear();
            upload.Put(frame, offset, length);
            upload.Position(0);
            GLES20.GlTexSubImage2D(
                GLES20.GlTexture2d,
                0,
                0,
                0,
                width,
                height,
                GLES20.GlLuminance,
                GLES20.GlUnsignedByte,
                upload);
        }

        /// <summary>Programme « samplerExternalOES » (aperçu haute cadence).</summary>
        private void BuildExternalProgram()
        {
            try
            {
                int vertex = CompileShader(GLES20.GlVertexShader, ExternalVertexShaderSource);
                int fragment = CompileShader(GLES20.GlFragmentShader, ExternalFragmentShaderSource);

                _externalProgram = GLES20.GlCreateProgram();
                GLES20.GlAttachShader(_externalProgram, vertex);
                GLES20.GlAttachShader(_externalProgram, fragment);
                GLES20.GlLinkProgram(_externalProgram);

                int[] status = new int[1];
                GLES20.GlGetProgramiv(_externalProgram, GLES20.GlLinkStatus, status, 0);
                if (status[0] == 0)
                {
                    throw new InvalidOperationException(
                        $"Liaison shader externe : {GLES20.GlGetProgramInfoLog(_externalProgram)}");
                }

                _extAPosition = GLES20.GlGetAttribLocation(_externalProgram, "aPosition");
                _extATexCoord = GLES20.GlGetAttribLocation(_externalProgram, "aTexCoord");
                _extUTexMatrix = GLES20.GlGetUniformLocation(_externalProgram, "uTexMatrix");
                _extUTexExternal = GLES20.GlGetUniformLocation(_externalProgram, "uTexExternal");

                AppLog.Info("GL",
                    $"Programme texture externe={_externalProgram}, aPosition={_extAPosition}, " +
                    $"aTexCoord={_extATexCoord}");
            }
            catch (Exception ex)
            {
                _externalProgram = 0;
                AppLog.Error("GL", $"Shader texture externe indisponible : {ex.Message}");
            }
        }

        /// <summary>
        /// Taille de la SurfaceTexture d'aperçu haute cadence. DOIT correspondre à une
        /// taille annoncée par le HAL (`getHighSpeedVideoSizes`) : sinon la session
        /// contrainte est refusée (« Surface size … is not part of the high speed
        /// supported size list »). Elle était fixée en dur à 1280x720, ce qui échouait sur
        /// une caméra n'exposant que 1920x1080 en haute cadence.
        /// </summary>
        public void SetHighSpeedBufferSize(int width, int height)
        {
            if (width <= 0 || height <= 0) return;
            if (width == _externalWidth && height == _externalHeight) return;

            _externalWidth = width;
            _externalHeight = height;

            try
            {
                _externalTexture?.SetDefaultBufferSize(width, height);
                AppLog.Info("GL", $"SurfaceTexture haute cadence : buffer {width}x{height}");
            }
            catch (Exception ex)
            {
                AppLog.Warn("GL", $"Taille de la SurfaceTexture non appliquée : {ex.Message}");
            }
        }

        /// <summary>Crée la texture OES et la SurfaceTexture qui l'alimente (thread GL).</summary>
        private void BuildExternalTexture()
        {
            try
            {
                int[] textures = new int[1];
                GLES20.GlGenTextures(1, textures, 0);
                _externalTextureId = textures[0];

                GLES20.GlBindTexture(GLES11Ext.GlTextureExternalOes, _externalTextureId);
                GLES20.GlTexParameteri(GLES11Ext.GlTextureExternalOes, GLES20.GlTextureMinFilter, GLES20.GlLinear);
                GLES20.GlTexParameteri(GLES11Ext.GlTextureExternalOes, GLES20.GlTextureMagFilter, GLES20.GlLinear);
                GLES20.GlTexParameteri(GLES11Ext.GlTextureExternalOes, GLES20.GlTextureWrapS, GLES20.GlClampToEdge);
                GLES20.GlTexParameteri(GLES11Ext.GlTextureExternalOes, GLES20.GlTextureWrapT, GLES20.GlClampToEdge);

                _externalTexture = new global::Android.Graphics.SurfaceTexture(_externalTextureId);
                _externalTexture.SetDefaultBufferSize(_externalWidth, _externalHeight);

                // Écouteur indispensable : il compte les images réellement livrées par le
                // HAL. C'est la seule façon de distinguer « le HAL n'alimente pas la
                // surface » (aperçu noir) d'un problème de rendu OpenGL.
                _externalTexture.SetOnFrameAvailableListener(new ExternalFrameListener(this));

                _highSpeedSurface = new global::Android.Views.Surface(_externalTexture);

                AppLog.Info("GL",
                    $"SurfaceTexture haute cadence prête (texture OES={_externalTextureId}), " +
                    $"buffer {_externalWidth}x{_externalHeight}, surface=OK");
            }
            catch (Exception ex)
            {
                _externalTexture = null;
                _highSpeedSurface = null;
                AppLog.Error("GL", $"SurfaceTexture externe indisponible : {ex.Message}");
            }
        }

        /// <summary>Appelé par la SurfaceTexture à chaque image livrée par le HAL.</summary>
        internal void OnExternalFrame()
        {
            long count = Interlocked.Increment(ref _externalFrames);

            if (count == 1)
            {
                AppLog.Info("GL", "SurfaceTexture haute cadence : première image reçue du capteur");
            }
            else if (count % 300 == 0)
            {
                AppLog.Debug("GL", $"SurfaceTexture haute cadence : {count} images reçues");
            }
        }

        /// <summary>
        /// Aperçu noir en haute cadence : au bout de 3 s sans image sur la SurfaceTexture,
        /// on l'explique au lieu de laisser un écran noir muet.
        /// </summary>
        private void CheckExternalFrames()
        {
            if (Interlocked.Read(ref _externalFrames) > 0 || _externalEmptyLogged) return;

            long now = global::Android.OS.SystemClock.ElapsedRealtime();

            if (_externalEmptySinceMs == 0)
            {
                _externalEmptySinceMs = now;
                return;
            }

            if (now - _externalEmptySinceMs < 3000) return;

            _externalEmptyLogged = true;

            AppLog.Error("GL",
                "Aperçu noir en haute cadence : la SurfaceTexture d'aperçu ne reçoit aucune image " +
                "(le HAL n'alimente peut-être que la surface d'encodage) → cadence mémorisée " +
                "comme inutilisable sur cette caméra");

            // Signature sans ambiguïté : aucune image du tout. Le moteur mémorise la
            // cadence comme inutilisable et repart en session normale.
            Engine?.ReportHighSpeedUnusable("aucune image sur la SurfaceTexture d'aperçu");
        }

        /// <summary>
        /// Certains HAL (MagicOS/HONOR, frontale du Pura en 240 fps) livrent des images
        /// **vides** à la SurfaceTexture d'aperçu en session contrainte : le compteur de
        /// frames monte, l'écran reste noir ou violet.
        ///
        /// On échantillonne 5 zones du framebuffer **deux fois** (5 s, puis 2 s plus tard) :
        /// une scène simplement très sombre ne doit pas faire condamner la cadence sur une
        /// mesure unique. Une confirmation (max ≥ 8/255) mémorise la cadence comme valide ;
        /// deux mesures noires la mémorisent comme **inutilisable** sur cette caméra.
        /// </summary>
        private void CheckExternalBlackness()
        {
            if (_externalBlackChecked) return;

            // Un seul échantillon dans un coin donnait des faux positifs (zone sombre de
            // l'image alors que l'aperçu est parfaitement affiché). On teste 5 zones
            // réparties et il faut que TOUTES soient noires pour conclure.
            if (Interlocked.Read(ref _externalFrames) < 30) return;

            long now = global::Android.OS.SystemClock.ElapsedRealtime();

            if (_externalBlackSinceMs == 0)
            {
                _externalBlackSinceMs = now;
                return;
            }

            long waitMs = _externalBlackSamples == 0 ? 5000 : 2000;
            if (now - _externalBlackSinceMs < waitMs) return;

            try
            {
                int max = SampleFramebufferMaximum();

                if (max >= 8)
                {
                    _externalBlackChecked = true;

                    AppLog.Info("GL",
                        $"Aperçu haute cadence confirmé ({Interlocked.Read(ref _externalFrames)} images, " +
                        $"max {max}/255 sur 5 zones)");

                    Engine?.ReportHighSpeedConfirmed();
                    return;
                }

                if (_externalBlackSamples++ == 0)
                {
                    AppLog.Warn("GL",
                        $"Aperçu noir en haute cadence : première mesure à {max}/255, " +
                        "confirmation de la mesure dans 2 s");

                    _externalBlackSinceMs = now;
                    return;
                }

                _externalBlackChecked = true;

                long frames = Interlocked.Read(ref _externalFrames);

                AppLog.Error("GL",
                    $"Aperçu noir en haute cadence malgré {frames} images reçues " +
                    $"(2 mesures sur 5 zones, max {max}/255) : le HAL remplit la SurfaceTexture " +
                    "avec du noir → cadence mémorisée comme inutilisable sur cette caméra");

                Engine?.ReportHighSpeedUnusable(
                    "aperçu noir malgré des images reçues",
                    persistVerdict: false);
            }
            catch (Exception ex)
            {
                AppLog.Warn("GL", $"Échantillon de l'aperçu illisible : {ex.Message}");
            }
        }

        /// <summary>Valeur maximale (0-255) lue sur 5 zones réparties du framebuffer.</summary>
        private int SampleFramebufferMaximum()
        {
            const int patch = 16;
            int width = Math.Max(patch, _viewWidth);
            int height = Math.Max(patch, _viewHeight);

            int[] xs = [0, width - patch, 0, width - patch, (width - patch) / 2];
            int[] ys = [0, 0, height - patch, height - patch, (height - patch) / 2];

            _sampleBuffer ??= JavaNio.ByteBuffer.AllocateDirect(patch * patch * 4);

            int max = 0;

            for (int zone = 0; zone < xs.Length; zone++)
            {
                _sampleBuffer.Clear();

                GLES20.GlReadPixels(
                    xs[zone], ys[zone], patch, patch,
                    GLES20.GlRgba, GLES20.GlUnsignedByte, _sampleBuffer);

                _sampleBuffer.Position(0);

                for (int i = 0; i < patch * patch; i++)
                {
                    int r = _sampleBuffer.Get() & 0xFF;
                    int g = _sampleBuffer.Get() & 0xFF;
                    int b = _sampleBuffer.Get() & 0xFF;
                    _sampleBuffer.Get();

                    max = Math.Max(max, Math.Max(r, Math.Max(g, b)));
                }
            }

            return max;
        }

        private sealed class ExternalFrameListener(PreviewRenderer renderer)
            : Java.Lang.Object, global::Android.Graphics.SurfaceTexture.IOnFrameAvailableListener
        {
            public void OnFrameAvailable(global::Android.Graphics.SurfaceTexture? surfaceTexture)
                => renderer.OnExternalFrame();
        }

        /// <summary>
        /// Réinitialise l'état d'affichage. À appeler après un redémarrage de pipeline ou un
        /// abandon de la haute cadence : sans cela le rendu pouvait rester noir (l'ancienne
        /// texture externe restait sélectionnée et aucune nouvelle frame n'était tirée).
        /// </summary>
        internal void ResetPreviewState()
        {
            _lastTimestamp = -1;
            _emptySinceMs = 0;
            _emptyReported = false;
            _externalFrames = 0;
            _externalEmptySinceMs = 0;
            _externalEmptyLogged = false;
            _externalBlackSinceMs = 0;
            _externalBlackChecked = false;
            _externalBlackSamples = 0;
            _geometryDirty = true;
        }

        private JavaNio.FloatBuffer? _extPositions;
        private JavaNio.FloatBuffer? _extTexCoords;

        /// <summary>Consomme la SurfaceTexture (updateTexImage) et l'affiche.</summary>
        private void DrawExternal()
        {
            var texture = _externalTexture;
            if (texture == null) return;

            try
            {
                texture.UpdateTexImage();

                // Journalisée une fois : sur ce HAL la matrice est revenue à zéro, ce qui
                // rendait l'aperçu noir (un seul texel échantillonné).
                if (!_externalMatrixLogged)
                {
                    _externalMatrixLogged = true;
                    texture.GetTransformMatrix(_texMatrix);
                    AppLog.Info("GL",
                        "Matrice de texture externe : " +
                        string.Join(", ", _texMatrix.Select(v => v.ToString("0.##", CultureInfo.InvariantCulture))));
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("GL", $"updateTexImage impossible : {ex.Message}");
                return;
            }

            if (_extPositions == null || _extTexCoords == null)
            {
                // Le rendu externe réutilise la géométrie calculée pour l'aperçu YUV
                // (même rotation capteur + même cadrage « cover »). Sans elle, l'image de
                // la session contrainte s'affichait inclinée de 90° et avec un cadrage
                // différent — d'où l'impression de « changement d'objectif ».
                _extPositions = _positions;
                _extTexCoords = _texCoords;
            }

            var positions = _extPositions;

            if (positions == null) return;

            GLES20.GlUseProgram(_externalProgram);

            GLES20.GlActiveTexture(GLES20.GlTexture0);
            GLES20.GlBindTexture(GLES11Ext.GlTextureExternalOes, _externalTextureId);
            GLES20.GlUniform1i(_extUTexExternal, 0);
            GLES20.GlUniformMatrix4fv(_extUTexMatrix, 1, false, _texMatrix, 0);

            positions.Position(0);
            GLES20.GlEnableVertexAttribArray(_extAPosition);
            GLES20.GlVertexAttribPointer(_extAPosition, 2, GLES20.GlFloat, false, 0, positions);

            _extTexCoords!.Position(0);
            GLES20.GlEnableVertexAttribArray(_extATexCoord);
            GLES20.GlVertexAttribPointer(_extATexCoord, 2, GLES20.GlFloat, false, 0, _extTexCoords);

            GLES20.GlDrawArrays(GLES20.GlTriangleStrip, 0, 4);
        }

        private void Draw()
        {
            GLES20.GlUseProgram(_program);

            GLES20.GlActiveTexture(GLES20.GlTexture0);
            GLES20.GlBindTexture(GLES20.GlTexture2d, _texY);
            GLES20.GlUniform1i(_uTexY, 0);

            GLES20.GlActiveTexture(GLES20.GlTexture1);
            GLES20.GlBindTexture(GLES20.GlTexture2d, _texU);
            GLES20.GlUniform1i(_uTexU, 1);

            GLES20.GlActiveTexture(GLES20.GlTexture2);
            GLES20.GlBindTexture(GLES20.GlTexture2d, _texV);
            GLES20.GlUniform1i(_uTexV, 2);

            var positions = _positions;
            var texCoords = _texCoords;
            if (positions == null || texCoords == null) return;

            positions.Position(0);
            GLES20.GlEnableVertexAttribArray(_aPosition);
            GLES20.GlVertexAttribPointer(_aPosition, 2, GLES20.GlFloat, false, 0, positions);

            texCoords.Position(0);
            GLES20.GlEnableVertexAttribArray(_aTexCoord);
            GLES20.GlVertexAttribPointer(_aTexCoord, 2, GLES20.GlFloat, false, 0, texCoords);

            GLES20.GlDrawArrays(GLES20.GlTriangleStrip, 0, 4);
        }

        private void BuildProgram()
        {
            int vertex = CompileShader(GLES20.GlVertexShader, VertexShaderSource);
            int fragment = CompileShader(GLES20.GlFragmentShader, FragmentShaderSource);

            _program = GLES20.GlCreateProgram();
            GLES20.GlAttachShader(_program, vertex);
            GLES20.GlAttachShader(_program, fragment);
            GLES20.GlLinkProgram(_program);

            var status = new int[1];
            GLES20.GlGetProgramiv(_program, GLES20.GlLinkStatus, status, 0);
            if (status[0] == 0)
            {
                throw new InvalidOperationException($"Liaison shader : {GLES20.GlGetProgramInfoLog(_program)}");
            }

            GLES20.GlDeleteShader(vertex);
            GLES20.GlDeleteShader(fragment);

            _aPosition = GLES20.GlGetAttribLocation(_program, "aPosition");
            _aTexCoord = GLES20.GlGetAttribLocation(_program, "aTexCoord");
            _uTexY = GLES20.GlGetUniformLocation(_program, "uTexY");
            _uTexU = GLES20.GlGetUniformLocation(_program, "uTexU");
            _uTexV = GLES20.GlGetUniformLocation(_program, "uTexV");
        }

        private static int CompileShader(int type, string source)
        {
            int shader = GLES20.GlCreateShader(type);
            GLES20.GlShaderSource(shader, source);
            GLES20.GlCompileShader(shader);

            var status = new int[1];
            GLES20.GlGetShaderiv(shader, GLES20.GlCompileStatus, status, 0);
            if (status[0] == 0)
            {
                string log = GLES20.GlGetShaderInfoLog(shader) ?? string.Empty;
                GLES20.GlDeleteShader(shader);
                throw new InvalidOperationException($"Compilation shader : {log}");
            }

            return shader;
        }

        private void BuildTextures()
        {
            var ids = new int[3];
            GLES20.GlGenTextures(3, ids, 0);
            _texY = ids[0];
            _texU = ids[1];
            _texV = ids[2];

            int width = DelayCamSettings.PreviewWidth;
            int height = DelayCamSettings.PreviewHeight;
            int chromaSize = width * height / 4;

            _uploadY?.Dispose();
            _uploadU?.Dispose();
            _uploadV?.Dispose();

            _uploadY = JavaNio.ByteBuffer.AllocateDirect(width * height)!;
            _uploadU = JavaNio.ByteBuffer.AllocateDirect(chromaSize)!;
            _uploadV = JavaNio.ByteBuffer.AllocateDirect(chromaSize)!;

            InitTexture(_texY, width, height);
            InitTexture(_texU, width / 2, height / 2);
            InitTexture(_texV, width / 2, height / 2);
        }

        private static void InitTexture(int texture, int width, int height)
        {
            GLES20.GlBindTexture(GLES20.GlTexture2d, texture);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMinFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMagFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapS, GLES20.GlClampToEdge);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapT, GLES20.GlClampToEdge);
            GLES20.GlTexImage2D(
                GLES20.GlTexture2d,
                0,
                GLES20.GlLuminance,
                width,
                height,
                0,
                GLES20.GlLuminance,
                GLES20.GlUnsignedByte,
                null);
        }

        private void BuildBuffers()
        {
            _positions?.Dispose();
            _texCoords?.Dispose();

            _positions = CreateFloatBuffer(8);
            _texCoords = CreateFloatBuffer(8);

            RebuildGeometry();
        }

        private static JavaNio.FloatBuffer CreateFloatBuffer(int floats)
        {
            var buffer = JavaNio.ByteBuffer.AllocateDirect(floats * 4)!;
            buffer.Order(JavaNio.ByteOrder.NativeOrder()!);
            return buffer.AsFloatBuffer();
        }

        /// <summary>
        /// Calcule les 4 sommets (NDC) et les coordonnées de texture selon la taille de
        /// la vue, la rotation et le miroir éventuel. Cadrage « cover » : l'image
        /// remplit l'écran, quitte à rogner les bords.
        /// </summary>
        private void RebuildGeometry()
        {
            var positions = _positions;
            var texCoords = _texCoords;
            if (positions == null || texCoords == null) return;
            if (_viewWidth <= 0 || _viewHeight <= 0) return;

            float imageWidth = DelayCamSettings.PreviewWidth;
            float imageHeight = DelayCamSettings.PreviewHeight;

            bool swap = _rotation is 90 or 270;
            float rotatedWidth = swap ? imageHeight : imageWidth;
            float rotatedHeight = swap ? imageWidth : imageHeight;

            float scale = Math.Max(_viewWidth / rotatedWidth, _viewHeight / rotatedHeight);
            float rectWidth = rotatedWidth * scale;
            float rectHeight = rotatedHeight * scale;
            float offsetX = (_viewWidth - rectWidth) / 2f;
            float offsetY = (_viewHeight - rectHeight) / 2f;

            ReadOnlySpan<float> cornerX = [0f, rectWidth, 0f, rectWidth];
            ReadOnlySpan<float> cornerY = [0f, 0f, rectHeight, rectHeight];

            for (int i = 0; i < 4; i++)
            {
                float pixelX = offsetX + cornerX[i];
                float pixelY = offsetY + cornerY[i];

                _positionData[(i * 2) + 0] = (2f * pixelX / _viewWidth) - 1f;
                _positionData[(i * 2) + 1] = 1f - (2f * pixelY / _viewHeight);

                float u = cornerX[i] / rectWidth;
                float v = cornerY[i] / rectHeight;

                if (_mirror) u = 1f - u;

                float s;
                float t;
                switch (_rotation)
                {
                    case 90:
                        s = v;
                        t = 1f - u;
                        break;
                    case 180:
                        s = 1f - u;
                        t = 1f - v;
                        break;
                    case 270:
                        s = 1f - v;
                        t = u;
                        break;
                    default:
                        s = u;
                        t = v;
                        break;
                }

                _texCoordData[(i * 2) + 0] = s;
                _texCoordData[(i * 2) + 1] = t;
            }

            positions.Clear();
            positions.Put(_positionData, 0, _positionData.Length);
            positions.Position(0);

            texCoords.Clear();
            texCoords.Put(_texCoordData, 0, _texCoordData.Length);
            texCoords.Position(0);
        }
    }
}
