using Avalonia.Controls;
using Avalonia.Media;

namespace LuminaUI.Video;

/// <summary>Optional Avalonia visual supplied by a platform player. UI thread only.</summary>
public interface IVisualVideoPlayer
{
    Control CreateVideoVisual();
    void SetVideoStretch(Stretch stretch);
    void DetachVideoVisual() { }
}
