using Android.Content;
using Android.OS;

namespace Delay_Cam.Platforms.Android.Camera
{
    /// <summary>
    /// État du **système** qui peut interrompre la caméra sans que l'application en soit
    /// responsable : veille de l'écran, verrouillage, économie d'énergie, thermique.
    ///
    /// C'est la réponse directe au symptôme « la caméra se fige au bout d'un moment » :
    /// si l'écran s'éteint, Android met l'activité en arrière-plan et **révoque l'accès à
    /// la caméra** ; si le capteur chauffe, le HAL cesse de livrer des images. Sans cette
    /// mesure, le journal ne montre qu'un flux muet, sans cause.
    ///
    /// Aucune allocation par frame : la mesure n'est faite qu'au battement (≈2 s).
    /// </summary>
    internal static class CameraSystemState
    {
        // Niveaux PowerManager.THERMAL_STATUS_* (API 29+).
        public const int ThermalNone = 0;
        public const int ThermalLight = 1;
        public const int ThermalModerate = 2;
        public const int ThermalSevere = 3;

        /// <summary>Photographie de l'état système au moment du battement.</summary>
        internal readonly record struct Snapshot(
            bool ScreenOn,
            bool KeyguardLocked,
            bool BatterySaver,
            int ThermalStatus);

        // Résolution paresseuse de getCurrentThermalStatus() : le binding .NET n'expose pas
        // getCurrentThermalStatus de façon homogène selon les versions du SDK Android.
        // Même approche que MainActivity pour setNavigationBarContrastEnforced.
        private static Java.Lang.Reflect.Method? _thermalMethod;
        private static bool _thermalMethodResolved;

        public static Snapshot Capture()
        {
            bool screenOn = true;
            bool keyguardLocked = false;
            bool batterySaver = false;

            try
            {
                var context = global::Android.App.Application.Context;

                if (context.GetSystemService(Context.PowerService) is PowerManager power)
                {
                    screenOn = power.IsInteractive;
                    batterySaver = power.IsPowerSaveMode;
                }

                if (context.GetSystemService(Context.KeyguardService) is global::Android.App.KeyguardManager keyguard)
                {
                    keyguardLocked = keyguard.IsKeyguardLocked;
                }
            }
            catch
            {
                // Service indisponible : on ne bloque jamais le diagnostic pour cela.
            }

            return new Snapshot(screenOn, keyguardLocked, batterySaver, ReadThermalStatus());
        }

        public static string Describe(Snapshot state) =>
            $"écran {(state.ScreenOn ? "allumé" : "ÉTEINT")}, " +
            $"verrouillage {(state.KeyguardLocked ? "actif" : "inactif")}, " +
            $"économie d'énergie {(state.BatterySaver ? "active" : "inactive")}, " +
            $"thermique {ThermalLabel(state.ThermalStatus)} ({state.ThermalStatus})";

        public static string ThermalLabel(int status) => status switch
        {
            <= ThermalNone => "nominal",
            ThermalLight => "léger",
            ThermalModerate => "modéré",
            ThermalSevere => "sévère",
            4 => "critique",
            5 => "urgence",
            _ => "arrêt imminent"
        };

        /// <summary>État thermique du boîtier (0 = nominal, 3 = sévère). 0 avant Android 10.</summary>
        private static int ReadThermalStatus()
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(29)) return 0;

            try
            {
                var power = global::Android.App.Application.Context
                    .GetSystemService(Context.PowerService) as PowerManager;

                if (power == null) return 0;

                if (!_thermalMethodResolved)
                {
                    _thermalMethodResolved = true;
                    _thermalMethod = power.Class?.GetMethod("getCurrentThermalStatus");
                }

                if (_thermalMethod == null) return 0;

                return _thermalMethod.Invoke(power) is Java.Lang.Integer value
                    ? value.IntValue()
                    : 0;
            }
            catch
            {
                return 0;
            }
        }
    }
}
