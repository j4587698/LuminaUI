using Avalonia;
using Avalonia.iOS;
using Foundation;
using LuminaUI.Demo;
using LuminaUI.Video.Apple;
using UIKit;

namespace LuminaUI.Demo.iOS;

[Register("AppDelegate")]
#pragma warning disable CA1711
public partial class AppDelegate : AvaloniaAppDelegate<App>
#pragma warning restore CA1711
{
    private NSObject? _backgroundObserver;
    private NSObject? _terminateObserver;

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        DemoPlatformServices.CreateVideoPlayer = () => new AppleVideoPlayer();
        DemoPlatformServices.GetVideoRenderingMode = player => ((AppleVideoPlayer)player).RenderingMode;
        _backgroundObserver = NSNotificationCenter.DefaultCenter.AddObserver(
            UIApplication.DidEnterBackgroundNotification,
            _ => DemoPlatformServices.PauseVideo?.Invoke());
        _terminateObserver = NSNotificationCenter.DefaultCenter.AddObserver(
            UIApplication.WillTerminateNotification,
            _ => ClearVideoServices());
        return base.CustomizeAppBuilder(builder);
    }

    private void ClearVideoServices()
    {
        if (_backgroundObserver is not null)
        {
            NSNotificationCenter.DefaultCenter.RemoveObserver(_backgroundObserver);
            _backgroundObserver.Dispose();
            _backgroundObserver = null;
        }
        if (_terminateObserver is not null)
        {
            NSNotificationCenter.DefaultCenter.RemoveObserver(_terminateObserver);
            _terminateObserver.Dispose();
            _terminateObserver = null;
        }
        DemoPlatformServices.CreateVideoPlayer = null;
        DemoPlatformServices.GetVideoRenderingMode = null;
        DemoPlatformServices.PauseVideo = null;
    }
}
