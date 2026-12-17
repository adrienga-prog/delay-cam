using Microsoft.Extensions.Logging;
using Delay_Cam.Controls;
using Delay_Cam.Services;
#if ANDROID
using Delay_Cam.Platforms.Android;
#endif

namespace Delay_Cam
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            // Journalisation : à initialiser le plus tôt possible pour capturer les
            // erreurs de démarrage (permissions, handlers, création de la page).
            AppLog.Initialize();
            AppLog.InstallCrashHandlers();
            AppLog.LogEnvironment("Delay Cam");

            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                })
                .ConfigureMauiHandlers(handlers =>
                {
                    handlers.AddHandler<DelayedCameraView, DelayedCameraViewHandler>();
#if ANDROID
                    handlers.AddHandler<Shell, CenteredTitleShellRenderer>();
#endif
                });

#if DEBUG
            builder.Logging.AddDebug();
#endif

            AppLog.Info("App", "MauiApp construit");

            return builder.Build();
        }
    }
}
