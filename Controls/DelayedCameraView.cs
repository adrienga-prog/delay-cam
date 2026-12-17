using Microsoft.Maui.Handlers;

#if ANDROID
using Delay_Cam.Platforms.Android;
#endif

namespace Delay_Cam.Controls
{
    public class DelayedCameraView : View
    {
        public static readonly BindableProperty DelaySecondsProperty =
            BindableProperty.Create(nameof(DelaySeconds), typeof(int), typeof(DelayedCameraView), 5);

        public int DelaySeconds
        {
            get => (int)GetValue(DelaySecondsProperty);
            set => SetValue(DelaySecondsProperty, value);
        }

        public event EventHandler<string>? StatusChanged;

        internal void NotifyStatusChanged(string status)
        {
            StatusChanged?.Invoke(this, status);
        }

        public void EnqueueFrame(byte[] jpegData)
        {
#if ANDROID
            if (Handler?.PlatformView is DelayedCameraSurfaceView surfaceView)
            {
                surfaceView.EnqueueFrame(jpegData);
            }
#endif
        }

        public void SetTargetFps(int fps)
        {
#if ANDROID
            if (Handler?.PlatformView is DelayedCameraSurfaceView surfaceView)
            {
                surfaceView.SetTargetFps(fps);
            }
#endif
        }
    }

#if ANDROID
    public class DelayedCameraViewHandler : ViewHandler<DelayedCameraView, DelayedCameraSurfaceView>
    {
        public static readonly IPropertyMapper<DelayedCameraView, DelayedCameraViewHandler> Mapper =
            new PropertyMapper<DelayedCameraView, DelayedCameraViewHandler>(ViewHandler.ViewMapper)
            {
                [nameof(DelayedCameraView.DelaySeconds)] = MapDelaySeconds
            };

        public DelayedCameraViewHandler() : base(Mapper)
        {
        }

        protected override DelayedCameraSurfaceView CreatePlatformView()
        {
            var surfaceView = new DelayedCameraSurfaceView(Context);
            surfaceView.StatusChanged += OnStatusChanged;
            return surfaceView;
        }

        private void OnStatusChanged(object? sender, string status)
        {
            VirtualView?.NotifyStatusChanged(status);
        }

        protected override void DisconnectHandler(DelayedCameraSurfaceView platformView)
        {
            platformView.StatusChanged -= OnStatusChanged;
            base.DisconnectHandler(platformView);
        }

        private static void MapDelaySeconds(DelayedCameraViewHandler handler, DelayedCameraView view)
        {
            handler.PlatformView?.SetDelay(view.DelaySeconds);
        }
    }
#elif IOS || MACCATALYST
    public class DelayedCameraViewHandler : ViewHandler<DelayedCameraView, UIKit.UIView>
    {
        public static readonly IPropertyMapper<DelayedCameraView, DelayedCameraViewHandler> Mapper = 
            new PropertyMapper<DelayedCameraView, DelayedCameraViewHandler>(ViewHandler.ViewMapper);

        public DelayedCameraViewHandler() : base(Mapper)
        {
        }

        protected override UIKit.UIView CreatePlatformView()
        {
            return new UIKit.UIView();
        }
    }
#elif WINDOWS
    public class DelayedCameraViewHandler : ViewHandler<DelayedCameraView, Microsoft.UI.Xaml.FrameworkElement>
    {
        public static readonly IPropertyMapper<DelayedCameraView, DelayedCameraViewHandler> Mapper = 
            new PropertyMapper<DelayedCameraView, DelayedCameraViewHandler>(ViewHandler.ViewMapper);

        public DelayedCameraViewHandler() : base(Mapper)
        {
        }

        protected override Microsoft.UI.Xaml.FrameworkElement CreatePlatformView()
        {
            return new Microsoft.UI.Xaml.Controls.Border();
        }
    }
#else
    public class DelayedCameraViewHandler : ViewHandler<DelayedCameraView, object>
    {
        public static readonly IPropertyMapper<DelayedCameraView, DelayedCameraViewHandler> Mapper = 
            new PropertyMapper<DelayedCameraView, DelayedCameraViewHandler>(ViewHandler.ViewMapper);

        public DelayedCameraViewHandler() : base(Mapper)
        {
        }

        protected override object CreatePlatformView()
        {
            return new object();
        }
    }
#endif
}
