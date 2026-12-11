using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using LuminaUI.Video.Linux;
using System.Runtime.InteropServices;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(LuminaUI.Video.Linux.Tests.TestApp))]

namespace LuminaUI.Video.Linux.Tests;

public sealed class TestApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TestApp>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public class LinuxVideoPlayerTests
{
    [AvaloniaFact]
    public void MissingLibMpvReportsInstallationInstructions()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("LUMINA_TEST_MISSING_MPV") == "1", "Requires Linux with libmpv unavailable.");
        Assert.False(LinuxVideoPlayer.TryCheckAvailability(out var reason));
        Assert.Contains("Install libmpv", reason);
        var error = Assert.Throws<InvalidOperationException>(() => new LinuxVideoPlayer());
        Assert.Contains("Install libmpv", error.Message);
        Assert.IsType<DllNotFoundException>(error.InnerException);
    }

    [AvaloniaFact]
    public void MissingFileAndUnsupportedSourceReportErrors()
    {
        RequireLibMpv();
        Assert.True(LinuxVideoPlayer.TryCheckAvailability(out var reason));
        Assert.Null(reason);
        using var player = new LinuxVideoPlayer();
        VideoErrorEventArgs? error = null;
        player.Error += (_, e) => error = e;
        player.Source = new Uri(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mp4"));
        Assert.Equal(VideoPlaybackState.Failed, player.State);
        Assert.Equal(VideoErrorCode.SourceNotFound, error?.Code);
        Assert.IsType<FileNotFoundException>(error?.Exception);
        player.Source = new Uri("ftp://example.com/a");
        Assert.Equal(VideoPlaybackState.Failed, player.State);
        Assert.Equal(VideoErrorCode.InvalidSource, error?.Code);
        Assert.IsType<ArgumentException>(error?.Exception);
        player.Source = null;
        Assert.Equal(VideoPlaybackState.Empty, player.State);
    }

    [AvaloniaFact]
    public async Task PlayingSeekingSwitchingAndDisposal()
    {
        RequireLibMpv();
        var path = Environment.GetEnvironmentVariable("LUMINA_TEST_VIDEO")
            ?? throw new InvalidOperationException("Set LUMINA_TEST_VIDEO to a short local video file.");
        var player = new LinuxVideoPlayer();
        var view = new VideoView { Player = player };
        var button = new Button { Content = "Overlay", Width = 100, Height = 40, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var clicks = 0;
        button.Click += (_, _) => clicks++;
        var panel = new Grid();
        panel.Children.Add(view);
        panel.Children.Add(button);
        var window = new Window { Width = 480, Height = 320, Content = panel };
        window.Show();
        try
        {
            var source = new Uri(path);
            var opens = 0;
            var ends = 0;
            VideoErrorEventArgs? error = null;
            player.Opened += (_, _) => opens++;
            player.Ended += (_, _) => ends++;
            player.Error += (_, e) => error = e;
            player.Source = source;
            player.Play();
            await WaitFor(() => player.Frame is not null && player.Duration is not null && player.State == VideoPlaybackState.Playing, error: () => error);
            Assert.True(player.Frame!.PixelSize.Width > 0);
            Assert.True(player.Frame.PixelSize.Height > 0);
            using (var pixels = Assert.IsType<WriteableBitmap>(player.Frame).Lock())
            {
                var colors = new HashSet<int>();
                for (var y = 0; y < player.Frame.PixelSize.Height; y += 40)
                    for (var x = 0; x < player.Frame.PixelSize.Width; x += 40)
                        colors.Add(Marshal.ReadInt32(pixels.Address, y * pixels.RowBytes + x * 4) & 0x00ffffff);
                Assert.True(colors.Count > 10, "The video frame has no visible image.");
            }
            using var screenshot = window.CaptureRenderedFrame();
            Assert.NotNull(screenshot);
            Assert.Same(button, panel.Children[1]);
            window.MouseDown(new Point(20, 20), MouseButton.Left);
            window.MouseUp(new Point(20, 20), MouseButton.Left);
            Assert.Equal(1, clicks);
            player.Volume = 0.3;
            player.IsMuted = true;
            Assert.Equal(0.3, player.Volume);
            Assert.True(player.IsMuted);
            player.IsMuted = false;
            player.Pause();
            await WaitFor(() => player.State == VideoPlaybackState.Paused, error: () => error);
            player.Seek(TimeSpan.FromSeconds(1));
            player.Play();
            await WaitFor(() => player.State == VideoPlaybackState.Playing, error: () => error);
            player.Stop();
            Assert.Equal(VideoPlaybackState.Stopped, player.State);
            player.Source = null;
            Assert.Null(player.Frame);
            player.Source = source;
            player.Play();
            await WaitFor(() => ends == 1, error: () => error, timeout: 20);
            Assert.Equal(VideoPlaybackState.Ended, player.State);
            Assert.Equal(2, opens);
            player.Play();
            await WaitFor(() => player.State == VideoPlaybackState.Playing, error: () => error);
            await WaitFor(() => ends == 2, error: () => error, timeout: 20);
            player.Stop();
            Assert.Equal(VideoPlaybackState.Stopped, player.State);
            player.Play();
            await WaitFor(() => player.State == VideoPlaybackState.Playing, error: () => error);
        }
        finally
        {
            window.Close();
        }
        Assert.Throws<ObjectDisposedException>(() => player.Play());
        player.Dispose();
    }

    [AvaloniaFact]
    public async Task SwitchingWhileFramesAreArrivingDoesNotPublishOldFrames()
    {
        RequireLibMpv();
        var path = Environment.GetEnvironmentVariable("LUMINA_TEST_VIDEO")
            ?? throw new InvalidOperationException("Set LUMINA_TEST_VIDEO to a short local video file.");
        using var player = new LinuxVideoPlayer();
        VideoErrorEventArgs? error = null;
        player.Error += (_, e) => error = e;
        for (var i = 0; i < 3; i++)
        {
            player.Source = new Uri(path);
            player.Play();
            await WaitFor(() => player.Frame is not null, error: () => error);
            player.Source = null;
            await Task.Delay(150);
            Assert.Null(player.Frame);
            Assert.Equal(VideoPlaybackState.Empty, player.State);
        }
    }

    [AvaloniaFact]
    public async Task UnreachableAddressReportsPlaybackError()
    {
        RequireLibMpv();
        using var player = new LinuxVideoPlayer();
        VideoErrorEventArgs? error = null;
        player.Error += (_, e) => error = e;
        player.Source = new Uri("http://127.0.0.1:1/video.mp4");
        player.Play();
        await WaitFor(() => error is not null, error: () => null);
        Assert.Equal(VideoPlaybackState.Failed, player.State);
        Assert.Equal(VideoErrorCode.NetworkOrLoadFailed, error!.Code);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [AvaloniaFact]
    public async Task CorruptedFileReportsUnsupportedOrDecodeError()
    {
        RequireLibMpv();
        var badFile = Path.Combine(Path.GetTempPath(), $"lumina-corrupt-{Guid.NewGuid():N}.mp4");
        await File.WriteAllBytesAsync(badFile, [0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x11, 0x22, 0x33, 0x44, 0x55]);
        try
        {
            using var player = new LinuxVideoPlayer();
            VideoErrorEventArgs? error = null;
            player.Error += (_, e) => error = e;
            player.Source = new Uri(badFile);
            player.Play();
            await WaitFor(() => error is not null, error: () => null);
            Assert.Equal(VideoPlaybackState.Failed, player.State);
            Assert.True(
                error!.Code is VideoErrorCode.UnsupportedFormat or VideoErrorCode.DecodeFailed,
                $"Expected UnsupportedFormat or DecodeFailed, got {error.Code} ({error.Message})");
            Assert.False(string.IsNullOrWhiteSpace(error.Message));
        }
        finally
        {
            if (File.Exists(badFile)) File.Delete(badFile);
        }
    }

    [AvaloniaFact]
    public async Task HttpVideoProducesAFrame()
    {
        RequireLibMpv();
        var address = Environment.GetEnvironmentVariable("LUMINA_TEST_HTTP_VIDEO");
        Assert.SkipUnless(address is not null, "Set LUMINA_TEST_HTTP_VIDEO to a local HTTP video URL.");
        using var player = new LinuxVideoPlayer();
        VideoErrorEventArgs? error = null;
        player.Error += (_, e) => error = e;
        player.Source = new Uri(address!);
        player.Play();
        await WaitFor(() => player.Frame is not null, error: () => error);
    }

    private static void RequireLibMpv() =>
        Assert.SkipUnless(OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("LUMINA_TEST_MISSING_MPV") != "1", "Requires Linux with libmpv installed.");

    private static async Task WaitFor(Func<bool> condition, Func<VideoErrorEventArgs?> error, int timeout = 12)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeout);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            if (error() is { } e) throw new InvalidOperationException(e.Message, e.Exception);
            await Task.Delay(50);
        }
        Assert.True(condition(), "Timed out waiting for libmpv playback.");
    }
}
