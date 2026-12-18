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
            CenterTitle(toolbar);
        }

        public override void ResetAppearance(AndroidX.AppCompat.Widget.Toolbar toolbar, IShellToolbarTracker toolbarTracker)
        {
            base.ResetAppearance(toolbar, toolbarTracker);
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
