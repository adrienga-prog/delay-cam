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

        private readonly GlDelayPreviewView _owner = owner;
        private readonly float[] _positionData = new float[8];
        private readonly float[] _texCoordData = new float[8];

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

                _lastTimestamp = -1;
                _emptySinceMs = 0;
                _emptyReported = false;
                _firstFrameLogged = false;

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

            AppLog.Info("GL", $"Surface dimensionnée : {width}x{height}");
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
