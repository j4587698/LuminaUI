using System;
using System.Globalization;
using System.IO;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Browser;
using Avalonia.Platform.Storage;
using LuminaUI.Demo;
using LuminaUI.Video;
using LuminaUI.Video.Browser;

[assembly: SupportedOSPlatform("browser")]

namespace LuminaUI.Demo.Browser;

internal static class Program
{
    private static async Task Main(string[] args)
    {
        ApplyStartupCulture(args);
        DemoPlatformServices.CreateVideoPlayer = static () => new BrowserVideoPlayer();
        DemoPlatformServices.SetVideoFullscreen = BrowserVideoPlayer.SetDocumentFullscreen;
        DemoPlatformServices.LoadVideoFileAsync = LoadBrowserVideoFileAsync;

        try
        {
            await BrowserVideoPlayer.EnsureInitializedAsync();
        }
        catch
        {
            // BrowserVideoPlayer retries initialization lazily if startup preload fails.
        }

        await BuildAvaloniaApp().StartBrowserAppAsync("out");
    }

    private static async Task<bool> LoadBrowserVideoFileAsync(IVideoPlayer player, IStorageFile file)
    {
        if (player is not BrowserVideoPlayer browserPlayer)
            return false;

        await using var stream = await file.OpenReadAsync();
        var mimeType = Path.GetExtension(file.Name).ToLowerInvariant() switch
        {
            ".webm" => "video/webm",
            ".ogv" or ".ogg" => "video/ogg",
            ".mov" => "video/quicktime",
            ".m4v" => "video/x-m4v",
            _ => "video/mp4",
        };
        await browserPlayer.LoadStreamAsync(stream, mimeType);
        return true;
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .WithSourceHanSansCnFont();
    }

    private static void ApplyStartupCulture(string[] args)
    {
        if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
        {
            return;
        }

        CultureInfo culture = CultureInfo.GetCultureInfo(args[1]);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }
}
