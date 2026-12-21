using Microsoft.Maui.Graphics;

namespace Delay_Cam.Controls
{
    /// <summary>
    /// Ruban de graduations du zoom : il **défile** horizontalement quand le facteur change
    /// (pincement), avec un repère central et les valeurs entières annotées.
    ///
    /// Dessiné avec <see cref="GraphicsView"/> : aucune image, aucune dépendance, et le
    /// rendu suit la densité de l'écran.
    /// </summary>
    public sealed class ZoomRulerView : GraphicsView
    {
        private readonly RulerDrawable _ruler = new();

        public ZoomRulerView()
        {
            Drawable = _ruler;
            BackgroundColor = Colors.Transparent;
        }

        public float MinZoom
        {
            get => _ruler.MinZoom;
            set
            {
                _ruler.MinZoom = value;
                Invalidate();
            }
        }

        public float MaxZoom
        {
            get => _ruler.MaxZoom;
            set
            {
                _ruler.MaxZoom = value;
                Invalidate();
            }
        }

        public float Zoom => _ruler.Zoom;

        public float TickStep => GetTickStep(MinZoom, MaxZoom);

        private static float GetTickStep(float minZoom, float maxZoom)
        {
            return (maxZoom - minZoom) <= 6f ? 0.5f : 1f;
        }

        /// <summary>Fixe le facteur affiché ; <paramref name="animate"/> fait défiler le ruban.</summary>
        public void SetZoom(float zoom, bool animate = false)
        {
            zoom = Math.Clamp(zoom, _ruler.MinZoom, Math.Max(_ruler.MinZoom, _ruler.MaxZoom));

            if (!animate || Math.Abs(zoom - _ruler.Zoom) < 0.005f)
            {
                _ruler.Zoom = zoom;
                Invalidate();
                return;
            }

            float from = _ruler.Zoom;
            this.AbortAnimation("ZoomRuler");

            new Animation(value =>
            {
                _ruler.Zoom = (float)value;
                Invalidate();
            }, from, zoom).Commit(this, "ZoomRuler", length: 140, easing: Easing.CubicOut);
        }

        private sealed class RulerDrawable : IDrawable
        {
            public float MinZoom { get; set; } = 1f;

            public float MaxZoom { get; set; } = 1f;

            public float Zoom { get; set; } = 1f;

            public void Draw(ICanvas canvas, RectF rect)
            {
                if (rect.Width <= 0 || rect.Height <= 0) return;

                canvas.SaveState();

                // Pas de fond : les graduations se dessinent directement sur l'image.
                // La zone tactile reste celle de la vue entière (PanGestureRecognizer sur
                // le GraphicsView), elle ne dépend donc pas de ce dessin.

                float centerX = rect.Center.X;
                float pixelsPerUnit = rect.Width / Math.Max(0.6f, (MaxZoom - MinZoom) * 2.2f);
                float step = GetTickStep(MinZoom, MaxZoom);

                for (float value = MinZoom; value <= MaxZoom + 0.001f; value += step)
                {
                    float x = centerX + ((value - Zoom) * pixelsPerUnit);
                    if (x < rect.Left + 2 || x > rect.Right - 2) continue;

                    bool major = Math.Abs(value - MathF.Round(value)) < 0.01f;

                    canvas.StrokeColor = major ? Colors.White : Color.FromArgb("#99FFFFFF");
                    // Traits affinés de 40 % (1,6 → 1,0 et 1,0 → 0,6) : plus discret sur l'image.
                    canvas.StrokeSize = major ? 1f : 0.6f;

                    float height = major ? rect.Height * 0.5f : rect.Height * 0.28f;
                    canvas.DrawLine(x, rect.Bottom - height - 3, x, rect.Bottom - 3);

                    if (major)
                    {
                        canvas.FontSize = 9;
                        canvas.FontColor = Color.FromArgb("#E6FFFFFF");
                        canvas.DrawString(
                            $"{value:0.#}×",
                            x - 16,
                            rect.Top + 1,
                            32,
                            rect.Height * 0.5f,
                            HorizontalAlignment.Center,
                            VerticalAlignment.Top);
                    }
                }

                // Repère central : COURT (sous les chiffres) et bordeaux — un trait sur
                // toute la hauteur masquait les graduations qui défilent derrière.
                canvas.FillColor = Color.FromArgb("#8B1E2B");
                float markerHeight = rect.Height * 0.42f;
                canvas.FillRoundedRectangle(
                    centerX - 1.5f,
                    rect.Bottom - markerHeight - 3f,
                    3f,
                    markerHeight,
                    1.5f);

                canvas.RestoreState();
            }
        }
    }
}
