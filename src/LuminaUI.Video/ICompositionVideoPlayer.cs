using Avalonia;
using Avalonia.Media;

namespace LuminaUI.Video;

/// <summary>Optional composition surface supplied by a platform player. UI thread only.</summary>
public interface ICompositionVideoPlayer
{
    void AttachVideoSurface(Visual host);
    void UpdateVideoSurfaceLayout(Size size, Stretch stretch);
    void DetachVideoSurface();
}
