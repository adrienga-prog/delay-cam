using Android.Views;
using Android.Widget;
using AndroidX.AppCompat.Widget;
using Microsoft.Maui.Controls.Platform.Compatibility;

namespace Delay_Cam.Platforms.Android
{
    public class CenteredTitleToolbarTracker(IShellContext shellContext) : ShellToolbarAppearanceTracker(shellContext)
    {
        public override void SetAppearance(AndroidX.AppCompat.Widget.Toolbar toolbar, IShellToolbarTracker toolbarTracker, ShellAppearance appearance)
        {
            base.SetAppearance(toolbar, toolbarTracker, appearance);
            ApplyTitleArea(toolbar);
        }

        public override void ResetAppearance(AndroidX.AppCompat.Widget.Toolbar toolbar, IShellToolbarTracker toolbarTracker)
        {
            base.ResetAppearance(toolbar, toolbarTracker);
            ApplyTitleArea(toolbar);
        }

        /// <summary>
        /// Barre un peu plus haute que la norme (56 dp) : le titre et le numéro de version
        /// (Shell.TitleView de CameraPage) tiennent alors avec de l'air au-dessus et en
        /// dessous. Sans cela, la version longeait le bord de la fenêtre caméra.
        /// </summary>
        private static void ApplyTitleArea(AndroidX.AppCompat.Widget.Toolbar toolbar)
        {
            try
            {
                float density = toolbar.Resources?.DisplayMetrics?.Density ?? 1f;
                int height = (int)Math.Round(74 * density);

                var layoutParams = toolbar.LayoutParameters;
                if (layoutParams != null && layoutParams.Height != height)
                {
                    layoutParams.Height = height;
                    toolbar.LayoutParameters = layoutParams;
                }
            }
            catch (System.Exception)
            {
                // Hauteur non modifiable sur ce thème : la barre garde sa taille par défaut.
            }

            CenterTitle(toolbar);
        }

        private static void CenterTitle(AndroidX.AppCompat.Widget.Toolbar toolbar)
        {
            for (int i = 0; i < toolbar.ChildCount; i++)
            {
                if (toolbar.GetChildAt(i) is TextView titleView)
                {
                    titleView.Gravity = global::Android.Views.GravityFlags.Center;
                    var layoutParams = titleView.LayoutParameters;
                    if (layoutParams != null)
                    {
                        layoutParams.Width = global::Android.Views.ViewGroup.LayoutParams.MatchParent;
                        titleView.LayoutParameters = layoutParams;
                    }
                    break;
                }
            }
        }
    }
}
