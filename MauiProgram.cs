using Delay_Cam.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.LifecycleEvents;
using Delay_Cam.Controls;
#if ANDROID
using Delay_Cam.Platforms.Android;
using Delay_Cam.Platforms.Android.Camera;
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
            AppLog.LogEnvironment("GalliDelay Cam");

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

#if ANDROID
            // Cycle de vie Android : libère la caméra quand l'app n'est plus visible
            // et la rouvre au retour (Android en révoque l'accès en arrière-plan).
            builder.ConfigureLifecycleEvents(events =>
            {
                events.AddAndroid(android => android
                    .OnStart(activity => AppLog.Info("Lifecycle", "OnStart (activité visible)"))
                    .OnResume(activity =>
                    {
                        AppLog.Info("Lifecycle", "OnResume (application au premier plan)");
                        CameraLifecycleBridge.OnAppResumed();
                    })
                    .OnPause(activity => AppLog.Info("Lifecycle", "OnPause"))
                    .OnStop(activity =>
                    {
                        AppLog.Info("Lifecycle", "OnStop (application en arrière-plan)");
                        CameraLifecycleBridge.OnAppStopped();
                    })
                    .OnDestroy(activity => AppLog.Info("Lifecycle", "OnDestroy")));
            });
#endif

#if DEBUG
            builder.Logging.AddDebug();
#endif

            AppLog.Info("App", "MauiApp construit");

            return builder.Build();
        }
    }
}
