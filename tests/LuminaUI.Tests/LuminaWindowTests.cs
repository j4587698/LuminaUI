using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using LuminaUI.Controls;
using Xunit;

namespace LuminaUI.Tests;

public sealed class LuminaWindowTests
{
    [AvaloniaFact]
    public void DefaultsToOpaqueWindowWithoutTransparency()
    {
        var window = new LuminaWindow();

        Assert.False(window.UseWindowGlass);
        Assert.False(window.IsWindowGlassEnabled);
        Assert.Equal(new[] { WindowTransparencyLevel.None }, window.TransparencyLevelHint);
    }

    [AvaloniaFact]
    public void EnablingAndDisablingWindowGlassUpdatesTransparencyPreferences()
    {
        var window = new LuminaWindow();

        window.UseWindowGlass = true;
        Assert.Equal(
            new[] { WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent },
            window.TransparencyLevelHint);
        Assert.Equal(Brushes.Transparent, window.Background);

        window.UseWindowGlass = false;
        Assert.Equal(new[] { WindowTransparencyLevel.None }, window.TransparencyLevelHint);
    }

    [AvaloniaFact]
    public void ChromeChangesDoNotReapplyIdenticalTransparencyPreferences()
    {
        var window = new LuminaWindow { UseWindowGlass = true };
        var preferences = window.TransparencyLevelHint;

        window.WindowChromeMode = LuminaWindowChromeMode.Extended;
        Assert.Same(preferences, window.TransparencyLevelHint);
        Assert.True(window.ExtendClientAreaToDecorationsHint);

        window.ExtendedSystemButtonMode = LuminaExtendedSystemButtonMode.Lumina;
        Assert.Same(preferences, window.TransparencyLevelHint);
        Assert.Equal(WindowDecorations.BorderOnly, window.WindowDecorations);

        window.WindowChromeMode = LuminaWindowChromeMode.Platform;
        Assert.False(window.ExtendClientAreaToDecorationsHint);
        Assert.Equal(new[] { WindowTransparencyLevel.None }, window.TransparencyLevelHint);
        window.WindowChromeMode = LuminaWindowChromeMode.Lumina;
        Assert.Equal(
            new[] { WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent },
            window.TransparencyLevelHint);
        Assert.Equal(WindowDecorations.None, window.WindowDecorations);
    }

    [AvaloniaFact]
    public void EquivalentPreferenceListIsNotReplaced()
    {
        var preferences = new[]
        {
            WindowTransparencyLevel.AcrylicBlur,
            WindowTransparencyLevel.Blur,
            WindowTransparencyLevel.Transparent
        };
        var window = new LuminaWindow { UseWindowGlass = true, TransparencyLevelHint = preferences };

        window.WindowChromeMode = LuminaWindowChromeMode.Extended;

        Assert.Same(preferences, window.TransparencyLevelHint);
    }

    [AvaloniaFact]
    public void ChromeChangesRestoreDifferentTransparencyPreferences()
    {
        var window = new LuminaWindow
        {
            UseWindowGlass = true,
            TransparencyLevelHint = new[] { WindowTransparencyLevel.None }
        };

        window.WindowChromeMode = LuminaWindowChromeMode.Extended;

        Assert.Equal(
            new[] { WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent },
            window.TransparencyLevelHint);
    }
}
