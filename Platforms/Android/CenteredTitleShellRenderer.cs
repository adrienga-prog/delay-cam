using Android.Content;
using Microsoft.Maui.Controls.Handlers.Compatibility;
using Microsoft.Maui.Controls.Platform.Compatibility;

namespace Delay_Cam.Platforms.Android
{
    public class CenteredTitleShellRenderer : ShellRenderer
    {
        public CenteredTitleShellRenderer(Context context) : base(context) { }

        protected override IShellToolbarAppearanceTracker CreateToolbarAppearanceTracker()
            => new CenteredTitleToolbarTracker(this);
    }
}
