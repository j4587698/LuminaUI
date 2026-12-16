using System;
using Android.App;
using Android.Content.PM;
using Android.Content.Res;
using Android.OS;
using Android.Views;
using AndroidX.Core.SplashScreen;
using AndroidX.Core.View;
using Avalonia.Android;
using LuminaUI.Demo;
using LuminaUI.Theming;
using LuminaUI.Video.Android;

[assembly: UsesPermission(global::Android.Manifest.Permission.Internet)]

namespace LuminaUI.Demo.Android;
[Activity(
    Label = "LuminaUI Demo",
    Icon = "@mipmap/appicon",
    Theme = "@style/LuminaUI.LaunchTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    WindowSoftInputMode = SoftInput.AdjustNothing,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.UiMode | ConfigChanges.Locale | ConfigChanges.FontScale)]
public class MainActivity : AvaloniaMainActivity
{
    private static MainActivity? s_activeActivity;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        AndroidX.Core.SplashScreen.SplashScreen.InstallSplashScreen(this);
        s_activeActivity = this;
        DemoPlatformServices.CreateVideoPlayer = () => new AndroidVideoPlayer();
        DemoPlatformServices.GetVideoRenderingMode = player => ((AndroidVideoPlayer)player).RenderingMode;
        DemoPlatformServices.SetVideoFullscreen = SetVideoFullscreen;
        base.OnCreate(savedInstanceState);
        DemoPlatformServices.ExitApplication = FinishAndRemoveTask;
        LuminaThemeManager.ThemeModeChanged += OnThemeModeChanged;
        ApplySystemBarAppearance();
    }

    protected override void OnPause()
    {
        DemoPlatformServices.PauseVideo?.Invoke();
        base.OnPause();
    }

    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        Window?.DecorView.Post(ApplySystemBarAppearance);
    }

    protected override void OnDestroy()
    {
        LuminaThemeManager.ThemeModeChanged -= OnThemeModeChanged;
        if (ReferenceEquals(s_activeActivity, this))
        {
            s_activeActivity = null;
            DemoPlatformServices.ExitApplication = null;
            DemoPlatformServices.CreateVideoPlayer = null;
            DemoPlatformServices.GetVideoRenderingMode = null;
            DemoPlatformServices.SetVideoFullscreen = null;
        }
        base.OnDestroy();
    }

    private void SetVideoFullscreen(bool fullScreen)
    {
        if (Window is not { } window) return;
        var controller = new WindowInsetsControllerCompat(window, window.DecorView);
        if (fullScreen)
            controller.Hide(WindowInsetsCompat.Type.SystemBars());
        else
            controller.Show(WindowInsetsCompat.Type.SystemBars());
    }

    private void OnThemeModeChanged(object? sender, EventArgs e)
    {
        ApplySystemBarAppearance();
    }

    private void ApplySystemBarAppearance()
    {
        if (Window is not { } window)
        {
            return;
        }

        bool useDarkIcons = !LuminaThemeManager.IsDarkThemeActive;
        var controller = new WindowInsetsControllerCompat(window, window.DecorView)
        {
            AppearanceLightStatusBars = useDarkIcons,
            AppearanceLightNavigationBars = useDarkIcons
        };
    }
}
