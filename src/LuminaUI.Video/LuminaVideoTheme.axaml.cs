using Avalonia.Markup.Xaml;
using Avalonia.Styling;

[assembly: Avalonia.Metadata.XmlnsDefinition("https://github.com/luminaui", "LuminaUI.Video")]

namespace LuminaUI.Video;

/// <summary>
/// Theme resources and default <see cref="ControlTheme"/> for <see cref="VideoPlayerControl"/>.
/// Register in <c>Application.Styles</c> after <see cref="LuminaTheme"/>, or let
/// <see cref="VideoPlayerControl"/> load its built-in fallback automatically.
/// </summary>
public sealed class LuminaVideoTheme : Styles
{
    public LuminaVideoTheme()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
