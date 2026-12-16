using System;
using Avalonia;
#if DEBUG
using LuminaUI.Diagnostics;
#endif
using LuminaUI.Demo;
#if WINDOWS
using LuminaUI.Video.Windows;
#elif MACOS
using LuminaUI.Video.Apple;
#else
using LuminaUI.Video.Linux;
#endif

namespace LuminaUI.Demo.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
#if WINDOWS
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            DemoPlatformServices.CreateVideoPlayer = () => new WindowsVideoPlayer();
            DemoPlatformServices.GetVideoRenderingMode = player => ((WindowsVideoPlayer)player).RenderingMode;
        }
#elif MACOS
        DemoPlatformServices.CreateVideoPlayer = () => new AppleVideoPlayer();
        DemoPlatformServices.GetVideoRenderingMode = player => ((AppleVideoPlayer)player).RenderingMode;
#else
        if (OperatingSystem.IsLinux())
        {
            DemoPlatformServices.CreateVideoPlayer = () => new LinuxVideoPlayer();
            DemoPlatformServices.GetVideoRenderingMode = player => ((LinuxVideoPlayer)player).RenderingMode;
        }
#endif
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            Environment.ExitCode = 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .UseSkia()
            .UseHarfBuzz()
            .WithInterFont()
            .LogToTrace()
#if DEBUG
            .UseLuminaUIDiagnostics()
#endif
            ;
}
