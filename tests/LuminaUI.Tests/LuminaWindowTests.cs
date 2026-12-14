using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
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
        window.Show();
        try
        {
            window.UseWindowGlass = true;
            Assert.Equal(
                new[] { WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent },
                window.TransparencyLevelHint);
            Assert.Equal(Brushes.Transparent, window.Background);

            window.UseWindowGlass = false;
            Assert.Equal(new[] { WindowTransparencyLevel.None }, window.TransparencyLevelHint);
            Assert.NotEqual(Brushes.Transparent, window.Background);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ExplicitBackgroundIsNotOverwrittenOnShowStateThemeOrChromeChanges()
    {
        var customBrush = new SolidColorBrush(Colors.Crimson);
        var window = new LuminaWindow
        {
            Background = customBrush,
            ContentBackground = new SolidColorBrush(Colors.SteelBlue)
        };

        window.Show();
        try
        {
            Assert.Same(customBrush, window.Background);

            window.WindowState = WindowState.Maximized;
            Assert.Same(customBrush, window.Background);

            window.RequestedThemeVariant = ThemeVariant.Dark;
            Assert.Same(customBrush, window.Background);

            window.WindowChromeMode = LuminaWindowChromeMode.Extended;
            Assert.Same(customBrush, window.Background);

            window.WindowChromeMode = LuminaWindowChromeMode.Platform;
            Assert.Same(customBrush, window.Background);

            window.UseWindowGlass = true;
            Assert.Same(customBrush, window.Background);

            window.UseWindowGlass = false;
            Assert.Same(customBrush, window.Background);

            window.ClearValue(Window.BackgroundProperty);
            Assert.Equal(Colors.SteelBlue, ((ISolidColorBrush)window.Background!).Color);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void StyleBackgroundIsNotOverwrittenByInternalDefaults()
    {
        var styleBrush = new SolidColorBrush(Colors.MediumPurple);
        var style = new Style(x => x.OfType<LuminaWindow>())
        {
            Setters = { new Setter(Window.BackgroundProperty, styleBrush) }
        };

        var appStyles = Application.Current!.Styles;
        appStyles.Add(style);
        var window = new LuminaWindow
        {
            ContentBackground = new SolidColorBrush(Colors.SteelBlue)
        };
        try
        {
            window.Show();
            Assert.Same(styleBrush, window.Background);

            window.WindowState = WindowState.Maximized;
            Assert.Same(styleBrush, window.Background);

            window.RequestedThemeVariant = ThemeVariant.Dark;
            Assert.Same(styleBrush, window.Background);

            window.WindowChromeMode = LuminaWindowChromeMode.Extended;
            Assert.Same(styleBrush, window.Background);

            window.WindowChromeMode = LuminaWindowChromeMode.Platform;
            Assert.Same(styleBrush, window.Background);

            window.UseWindowGlass = true;
            Assert.Same(styleBrush, window.Background);

            window.UseWindowGlass = false;
            window.RefreshWindowMaterial();
            Assert.Same(styleBrush, window.Background);
        }
        finally
        {
            window.Close();
            appStyles.Remove(style);
        }
    }

    [AvaloniaFact]
    public void DefaultOpaqueBackgroundFollowsThemeAndGlassToggle()
    {
        var window = new LuminaWindow();
        window.Show();
        try
        {
            Assert.NotNull(window.Background);
            Assert.NotEqual(Brushes.Transparent, window.Background);

            window.UseWindowGlass = true;
            Assert.Equal(Brushes.Transparent, window.Background);

            window.UseWindowGlass = false;
            Assert.NotNull(window.Background);
            Assert.NotEqual(Brushes.Transparent, window.Background);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void WindowDialogInheritsLuminaWindowThemeAndRespectsGlassAndStyleBackground()
    {
        var dialog = new LuminaWindowDialog();
        dialog.Show();
        try
        {
            Assert.False(dialog.UseWindowGlass);
            Assert.NotNull(dialog.Background);
            Assert.NotEqual(Brushes.Transparent, dialog.Background);

            dialog.UseWindowGlass = true;
            Assert.Equal(Brushes.Transparent, dialog.Background);
            Assert.Equal(
                new[] { WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent },
                dialog.TransparencyLevelHint);

            dialog.UseWindowGlass = false;
            Assert.NotNull(dialog.Background);
            Assert.NotEqual(Brushes.Transparent, dialog.Background);
        }
        finally
        {
            dialog.Close();
        }

        var styleBrush = new SolidColorBrush(Colors.CadetBlue);
        var style = new Style(x => x.OfType<LuminaWindowDialog>())
        {
            Setters = { new Setter(Window.BackgroundProperty, styleBrush) }
        };
        var appStyles = Application.Current!.Styles;
        appStyles.Add(style);
        var styledDialog = new LuminaWindowDialog();
        try
        {
            styledDialog.Show();
            Assert.Same(styleBrush, styledDialog.Background);

            styledDialog.UseWindowGlass = true;
            Assert.Same(styleBrush, styledDialog.Background);
        }
        finally
        {
            styledDialog.Close();
            appStyles.Remove(style);
        }
    }

    [AvaloniaFact]
    public void BoundBackgroundSurvivesMaterialUpdatesAndReceivesNewValues()
    {
        var initialBrush = new SolidColorBrush(Colors.MediumSeaGreen);
        var updatedBrush = new SolidColorBrush(Colors.DarkOrange);
        var subject = new SimpleBrushObservable(initialBrush);
        var window = new LuminaWindow
        {
            ContentBackground = new SolidColorBrush(Colors.SlateGray)
        };
        using var binding = window.Bind(Window.BackgroundProperty, subject);

        window.Show();
        try
        {
            Assert.Same(initialBrush, window.Background);

            window.WindowState = WindowState.Maximized;
            window.RequestedThemeVariant = ThemeVariant.Dark;
            window.WindowChromeMode = LuminaWindowChromeMode.Extended;
            window.RefreshWindowMaterial();
            Assert.Same(initialBrush, window.Background);

            subject.OnNext(updatedBrush);
            Assert.Same(updatedBrush, window.Background);
        }
        finally
        {
            window.Close();
        }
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

    [AvaloniaFact]
    public void ApplyWindowChromeDefaultsFalse_UpdatesDefaultBackgroundAcrossThemeChanges()
    {
        var window = new LuminaWindow
        {
            ApplyWindowChromeDefaults = false,
            RequestedThemeVariant = ThemeVariant.Light
        };
        window.Show();
        try
        {
            var lightBrush = Assert.IsAssignableFrom<IBrush>(window.FindResource(ThemeVariant.Light, "LuminaBackgroundBrush"));
            var darkBrush = Assert.IsAssignableFrom<IBrush>(window.FindResource(ThemeVariant.Dark, "LuminaBackgroundBrush"));
            Assert.NotSame(lightBrush, darkBrush);
            Assert.Same(lightBrush, window.Background);

            window.RequestedThemeVariant = ThemeVariant.Dark;
            Assert.Same(darkBrush, window.Background);

            window.RequestedThemeVariant = ThemeVariant.Light;
            Assert.Same(lightBrush, window.Background);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void EffectiveWindowBackgroundProperty_IsReadOnly()
    {
        Assert.True(LuminaWindow.EffectiveWindowBackgroundProperty.IsReadOnly);
    }

    private sealed class SimpleBrushObservable(IBrush? initial) : IObservable<IBrush?>
    {
        private readonly List<IObserver<IBrush?>> _observers = new();
        private IBrush? _current = initial;

        public IDisposable Subscribe(IObserver<IBrush?> observer)
        {
            _observers.Add(observer);
            observer.OnNext(_current);
            return new Subscription(this, observer);
        }

        public void OnNext(IBrush? value)
        {
            _current = value;
            foreach (var observer in _observers.ToArray())
                observer.OnNext(value);
        }

        private sealed class Subscription(SimpleBrushObservable owner, IObserver<IBrush?> observer) : IDisposable
        {
            public void Dispose() => owner._observers.Remove(observer);
        }
    }
}
