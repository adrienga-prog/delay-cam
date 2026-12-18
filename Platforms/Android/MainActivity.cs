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

            // La barre de navigation doit prendre la couleur de l'application (bleu
            // #455A64). Deux obstacles selon la version d'Android :
            //  - depuis Android 15/16, l'affichage edge-to-edge est imposé : la barre est
            //    transparente, il faut donc que le contenu derrière elle soit bleu
            //    (d'où BackgroundColor de la page) ;
            //  - un « voile de contraste » gris est ajouté par le système par-dessus la
            //    couleur : on le désactive explicitement (API 29+).
            WindowCompat.SetDecorFitsSystemWindows(Window, true);

            try
            {
                Window.SetNavigationBarColor(global::Android.Graphics.Color.ParseColor("#455A64"));
                Window.SetStatusBarColor(global::Android.Graphics.Color.ParseColor("#455A64"));

                // Le binding .NET n'expose pas setNavigationBarContrastEnforced (API 29+).
                // Sans cet appel, Android 15/16 ajoute un voile sombre (~40 %) par-dessus
                // la couleur demandée : la barre apparaît grise au lieu du bleu.
                var method = Window.Class?.GetMethod(
                    "setNavigationBarContrastEnforced",
                    Java.Lang.Boolean.Type);

                method?.Invoke(Window, Java.Lang.Boolean.False);
            }
            catch (Exception ex)
            {
                Services.AppLog.Warn("UI", $"Couleur des barres système non appliquée : {ex.Message}");
            }

            // Icônes claires (blanches) sur les deux barres.
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                Window.InsetsController?.SetSystemBarsAppearance(
                    0,
                    (int)WindowInsetsControllerAppearance.LightStatusBars
                    | (int)WindowInsetsControllerAppearance.LightNavigationBars);
            }
            else if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                var decorView = Window.DecorView;
                decorView.SystemUiFlags = (SystemUiFlags)(
                    (int)decorView.SystemUiFlags
                    & ~(int)SystemUiFlags.LightStatusBar
                    & ~(int)SystemUiFlags.LightNavigationBar);
            }
        }
    }
}
