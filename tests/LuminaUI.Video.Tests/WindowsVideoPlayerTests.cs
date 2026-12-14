using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using LuminaUI.Video;
using LuminaUI.Video.Windows;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(LuminaUI.Video.Tests.TestApp))]

namespace LuminaUI.Video.Tests;

public sealed class TestApp : Application
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TestApp>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public class WindowsVideoPlayerTests
{
    [AvaloniaFact]
    public void MissingFileRaisesErrorAndClearingSourceResetsState()
    {
        using var player = new WindowsVideoPlayer();
        VideoErrorEventArgs? error = null;
        player.Error += (_, e) => error = e;
        player.Source = new Uri(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mp4"));
        Assert.Equal(VideoPlaybackState.Failed, player.State);
        Assert.IsType<FileNotFoundException>(error?.Exception);
        player.Source = null;
        Assert.Equal(VideoPlaybackState.Empty, player.State);
        Assert.Null(player.Frame);
        Assert.Null(player.Duration);
    }

    [AvaloniaFact]
    public void SwitchingInvalidSourcesReportsEachFailure()
    {
        using var player = new WindowsVideoPlayer();
        var errors = 0;
        player.Error += (_, _) => errors++;
        player.Source = new Uri("ftp://example.com/a");
        player.Source = new Uri("ftp://example.com/b");
        player.Source = new Uri("ftp://example.com/b");
        Assert.Equal(3, errors);
        Assert.Equal(VideoPlaybackState.Failed, player.State);
    }

    [AvaloniaFact]
    public void DisposalIsIdempotentAndRejectsFurtherOperations()
    {
        var player = new WindowsVideoPlayer();
        player.Dispose();
        player.Dispose();
        Assert.Throws<ObjectDisposedException>(() => player.Play());
        Assert.Throws<ObjectDisposedException>(() => player.Source = null);
    }

    [AvaloniaFact]
    public void InvalidVolumeAndOperationsWithoutSourceFailExplicitly()
    {
        using var player = new WindowsVideoPlayer();
        Assert.Throws<ArgumentOutOfRangeException>(() => player.Volume = double.NaN);
        Assert.Throws<InvalidOperationException>(() => player.Play());
        Assert.Throws<InvalidOperationException>(() => player.Seek(TimeSpan.Zero));
    }

    [AvaloniaFact]
    public async Task ReplacingSourceIgnoresCallbacksFromRetiredPlayer()
    {
        using var player = new WindowsVideoPlayer();
        var errors = 0;
        player.Error += (_, _) => errors++;
        player.Source = new Uri("http://127.0.0.1:1/first.mp4");
        Assert.Equal(VideoPlaybackState.Opening, player.State);
        player.Play();
        player.Source = new Uri("http://127.0.0.1:1/second.mp4");
        Assert.Equal(VideoPlaybackState.Opening, player.State);
        player.Play();
        player.Source = null;
        await Task.Delay(1000);
        Assert.Equal(VideoPlaybackState.Empty, player.State);
        Assert.Equal(0, errors);
    }

    [AvaloniaFact]
    public async Task UnsupportedCompositorReportsCpuFallback()
    {
        var player = new WindowsVideoPlayer();
        var view = new VideoView { Player = player };
        var window = new Window { Content = view };
        window.Show();
        await Task.Delay(500);
        Assert.StartsWith("CPU fallback:", player.RenderingMode);
        window.Close();
    }
}
