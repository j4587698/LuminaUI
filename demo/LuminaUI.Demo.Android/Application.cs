using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using LuminaUI.Demo;

namespace LuminaUI.Demo.Android;

[Application(UsesCleartextTraffic = true)]
public class Application : AvaloniaAndroidApplication<App>
{
    protected Application(nint javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        return base.CustomizeAppBuilder(builder);
    }
}
