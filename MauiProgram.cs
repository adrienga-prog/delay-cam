using Microsoft.Extensions.Logging;
using Delay_Cam.Controls;
#if ANDROID
using Delay_Cam.Platforms.Android;
#endif

namespace Delay_Cam
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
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

            return builder.Build();
        }
    }
}
