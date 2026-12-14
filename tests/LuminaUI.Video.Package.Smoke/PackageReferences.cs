using LuminaUI.Video;

namespace LuminaUI.Video.Package.Smoke;

public static class PackageReferences
{
    public static Type Control => typeof(VideoPlayerControl);

#if WINDOWS
    public static Type Backend => typeof(LuminaUI.Video.Windows.WindowsVideoPlayer);
#elif ANDROID
    public static Type Backend => typeof(LuminaUI.Video.Android.AndroidVideoPlayer);
#elif IOS || MACOS
    public static Type Backend => typeof(LuminaUI.Video.Apple.AppleVideoPlayer);
#else
    public static Type Backend => typeof(LuminaUI.Video.Linux.LinuxVideoPlayer);
#endif
}
