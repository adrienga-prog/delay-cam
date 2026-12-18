using Microsoft.Extensions.DependencyInjection;

namespace Delay_Cam
{
    public partial class App : Application
    {
        public App()
        {
            InitializeComponent();
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            var window = new Window(new AppShell());

#if WINDOWS
            // Cible Windows = maquette : on force les proportions d'un téléphone
            // (HONOR VKJ-NX9 ≈ 412 x 915 dp) pour que la mise en page soit
            // représentative. Aucun effet sur Android.
            window.Width = 412;
            window.Height = 915;
#endif

            return window;
        }
    }
}