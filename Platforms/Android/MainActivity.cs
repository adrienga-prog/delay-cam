using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using AndroidX.Core.View;

namespace Delay_Cam.Platforms.Android
{
    [Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
    public class MainActivity : MauiAppCompatActivity
    {
        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);

            if (Window == null) return;

            Window.AddFlags(WindowManagerFlags.KeepScreenOn);
            WindowCompat.SetDecorFitsSystemWindows(Window, false);

            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                Window.InsetsController?.SetSystemBarsAppearance(
                    0,
                    (int)WindowInsetsControllerAppearance.LightStatusBars);
            }
            else if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                var decorView = Window.DecorView;
                decorView.SystemUiFlags = (SystemUiFlags)(
                    (int)decorView.SystemUiFlags
                    & ~(int)SystemUiFlags.LightStatusBar);
            }
        }
    }
}
