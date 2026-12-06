using System;
using LuminaUI.Video;

namespace LuminaUI.Demo;

public static class DemoPlatformServices
{
    public static Action? ExitApplication { get; set; }
    public static Func<IVideoPlayer>? CreateVideoPlayer { get; set; }
    public static Func<IVideoPlayer, string>? GetVideoRenderingMode { get; set; }
    public static Action<bool>? SetVideoFullscreen { get; set; }
    public static Action? PauseVideo { get; set; }

    public static bool TryExitApplication()
    {
        Action? exitApplication = ExitApplication;
        if (exitApplication == null)
        {
            return false;
        }

        exitApplication();
        return true;
    }
}
