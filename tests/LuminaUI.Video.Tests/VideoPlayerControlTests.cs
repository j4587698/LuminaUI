using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LuminaUI.Video;
using LuminaUI.Controls;
using LuminaUI.Enums;
using LuminaUI.Demo;
using LuminaUI.Demo.Views;
using LuminaUI.Theming;
using Xunit;

namespace LuminaUI.Video.Tests;

public class VideoPlayerControlTests
{
    [AvaloniaFact]
    public void ControlsOperatePlayerAndDoNotSeekOnPositionNotifications()
    {
        var player = new FakePlayer { State = VideoPlaybackState.Paused, Duration = TimeSpan.FromMinutes(2) };
        var control = new VideoPlayerControl { Player = player };
        var window = new Window { Content = control };
        window.Show();
        var play = Find<Button>(control, "PlayPause");
        var seek = Find<LuminaPlaybackSlider>(control, "Seek");
        var mute = Find<Button>(control, "Mute");

        player.Position = TimeSpan.FromSeconds(30);
        player.Notify(nameof(IVideoPlayer.Position));
        Assert.Equal(0.25, seek.Value, 3);
        Assert.Equal(0, player.SeekCount);
        seek.Value = 0.5;
        Assert.Equal(TimeSpan.FromMinutes(1), player.Position);
        Assert.Equal(1, player.SeekCount);
        play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(VideoPlaybackState.Playing, player.State);
        play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(VideoPlaybackState.Paused, player.State);
        mute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(player.IsMuted);
        Find<Button>(control, "Stop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(VideoPlaybackState.Stopped, player.State);
        window.Close();
    }

    [AvaloniaFact]
    public void ActionFailureIsReportedAndPersistsAcrossPositionUpdates()
    {
        var player = new FakePlayer { State = VideoPlaybackState.Playing, PauseError = true };
        var control = new VideoPlayerControl { Player = player };
        var window = new Window { Content = control };
        window.Show();
        VideoErrorEventArgs? error = null;
        control.Error += (_, e) => error = e;

        Find<Button>(control, "PlayPause").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.IsType<NotSupportedException>(error?.Exception);
        player.Notify(nameof(IVideoPlayer.Position));
        Assert.Contains(control.GetLogicalDescendants().OfType<TextBlock>(), x => x.Text == "Error: Cannot pause");
        window.Close();
    }

    [AvaloniaFact]
    public void FullScreenRequestIsHandledByHostAndPlayerOwnershipIsPreserved()
    {
        var first = new FakePlayer();
        var second = new FakePlayer();
        var control = new VideoPlayerControl { Player = first };
        var window = new Window { Content = control };
        window.Show();
        var button = Find<Button>(control, "FullScreen");
        Assert.False(button.IsEnabled);
        control.FullScreenRequested += (_, _) => control.IsFullScreen = !control.IsFullScreen;
        Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(control.IsFullScreen);
        Assert.Equal("Exit full screen", ToolTip.GetTip(button));
        Assert.IsType<PathIcon>(button.Content);
        Assert.False(first.Disposed);
        control.Player = second;
        Assert.True(first.Disposed);
        window.Content = null;
        Assert.True(second.Disposed);
        Assert.Null(control.Player);
        window.Close();
    }

    [AvaloniaFact]
    public void PlayerErrorsAreForwardedAndRetiredPlayersAreUnsubscribed()
    {
        var first = new FakePlayer();
        var second = new FakePlayer();
        var control = new VideoPlayerControl { Player = first };
        var window = new Window { Content = control };
        window.Show();
        var errors = new List<VideoErrorEventArgs>();
        control.Error += (_, e) => errors.Add(e);
        var error = new VideoErrorEventArgs("Playback failed");
        first.RaiseError(error);
        Assert.Same(error, Assert.Single(errors));
        control.Player = second;
        first.RaiseError(error);
        Assert.Single(errors);
        window.Close();
        second.RaiseError(error);
        Assert.Single(errors);
    }

    [AvaloniaFact]
    public async Task PointerFocusedControlsHideWhenIdleAndReappearOnMovement()
    {
        var player = new FakePlayer { State = VideoPlaybackState.Playing, Duration = TimeSpan.FromMinutes(2) };
        var control = new VideoPlayerControl { Player = player };
        var window = new Window { Width = 700, Height = 400, Content = control };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var toolbar = Find<Border>(control, "PlaybackToolbar");
        var mute = Find<Button>(control, "Mute");
        var point = mute.TranslatePoint(new Point(12, 12), window)!.Value;
        window.MouseMove(point, RawInputModifiers.None);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Assert.True(player.IsMuted);
        await Task.Delay(TimeSpan.FromMilliseconds(3400));
        Dispatcher.UIThread.RunJobs();
        Assert.False(toolbar.IsVisible);
        window.MouseMove(new Point(100, 100), RawInputModifiers.None);
        Assert.True(toolbar.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void DraggingTheTimelineSeeksOnceOnRelease()
    {
        var player = new FakePlayer { State = VideoPlaybackState.Playing, Duration = TimeSpan.FromMinutes(2) };
        var control = new VideoPlayerControl { Player = player };
        var window = new Window { Width = 700, Height = 400, Content = control };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var seek = Find<LuminaPlaybackSlider>(control, "Seek");
        var start = seek.TranslatePoint(new Point(seek.Bounds.Width * 0.2, 10), window)!.Value;
        var end = seek.TranslatePoint(new Point(seek.Bounds.Width * 0.75, 10), window)!.Value;
        window.MouseMove(start, RawInputModifiers.None);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        Assert.Equal(0, player.SeekCount);
        window.MouseUp(end, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, player.SeekCount);
        Assert.InRange(player.Position.TotalSeconds, 88, 92);
        window.Close();
    }

    [AvaloniaFact]
    public void NarrowPlayerKeepsMuteAndPlayWhileCollapsingSecondaryControls()
    {
        var control = new VideoPlayerControl { Player = new FakePlayer { State = VideoPlaybackState.Paused } };
        var window = new Window { Width = 360, Height = 300, Content = control };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.False(Find<LuminaPlaybackSlider>(control, "Volume").IsVisible);
        Assert.True(Find<Button>(control, "Mute").IsVisible);
        Assert.True(Find<Button>(control, "PlayPause").IsVisible);
        window.Width = 700;
        Dispatcher.UIThread.RunJobs();
        Assert.True(Find<LuminaPlaybackSlider>(control, "Volume").IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void PlaybackCardBlursTheVideoBehindIt()
    {
        using var frame = new WriteableBitmap(new PixelSize(400, 200), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (var buffer = frame.Lock())
            for (var y = 0; y < 200; y++)
                for (var x = 0; x < 400; x++)
                    Marshal.WriteInt32(buffer.Address, y * buffer.RowBytes + x * 4,
                        unchecked((int)(x < 240 ? 0xFFFF0000u : 0xFF0000FFu)));
        var control = new VideoPlayerControl { Player = new FakePlayer { State = VideoPlaybackState.Paused, Frame = frame } };
        var window = new Window { Width = 400, Height = 200, Content = control };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            using var blurred = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No rendered frame.");
            var blur = Find<LuminaBackdropBlur>(control, "PlaybackBackdrop");
            blur.Mode = LuminaBackdropBlurMode.Off;
            Dispatcher.UIThread.RunJobs();
            using var unblurred = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No rendered frame.");
            using var a = blurred.Lock();
            using var b = unblurred.Lock();
            var offset = 155 * a.RowBytes + 240 * 4;
            Assert.NotEqual(Marshal.ReadInt32(a.Address, offset), Marshal.ReadInt32(b.Address, offset));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void DemoShowsUnsupportedMessageWithoutBackend()
    {
        var previousFactory = DemoPlatformServices.CreateVideoPlayer;
        DemoPlatformServices.CreateVideoPlayer = null;
        var window = new Window();
        try
        {
            var page = new VideoShowcasePage();
            window.Content = page;
            window.Show();
            Assert.True(Find<TextBlock>(page, "UnsupportedMessage").IsVisible);
            Assert.False(Find<VideoPlayerControl>(page, "PlayerControl").IsVisible);
        }
        finally
        {
            window.Close();
            DemoPlatformServices.CreateVideoPlayer = previousFactory;
        }
    }

    [AvaloniaFact]
    public void DemoOpensSourcesAndShowsPlayerErrors()
    {
        var previousFactory = DemoPlatformServices.CreateVideoPlayer;
        var previousMode = DemoPlatformServices.GetVideoRenderingMode;
        var player = new FakePlayer();
        DemoPlatformServices.CreateVideoPlayer = () => player;
        DemoPlatformServices.GetVideoRenderingMode = null;
        var window = new Window();
        try
        {
            var page = new VideoShowcasePage();
            window.Content = page;
            window.Show();
            var address = Find<TextBox>(page, "Address");
            var open = Find<Button>(page, "OpenVideo");
            var error = Find<TextBlock>(page, "ErrorStatus");
            address.Text = "https://example.com/first.mp4";
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(new Uri(address.Text), player.Source);
            Assert.Equal(VideoPlaybackState.Playing, player.State);
            player.RaiseError(new VideoErrorEventArgs("Playback failed"));
            Assert.True(error.IsVisible);
            Assert.Equal("Playback failed", error.Text);
            address.Text = "https://example.com/second.mp4";
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(new Uri(address.Text), player.Source);
            Assert.False(error.IsVisible);
        }
        finally
        {
            window.Close();
            DemoPlatformServices.CreateVideoPlayer = previousFactory;
            DemoPlatformServices.GetVideoRenderingMode = previousMode;
        }
    }

    [AvaloniaFact]
    public void DemoRestoresShellChromeAfterFullscreen()
    {
        var oldFactory = DemoPlatformServices.CreateVideoPlayer;
        var oldMode = DemoPlatformServices.GetVideoRenderingMode;
        DemoPlatformServices.CreateVideoPlayer = () => new FakePlayer();
        DemoPlatformServices.GetVideoRenderingMode = null;
        var window = new Window { Width = 400, Height = 800 };
        var theme = new LuminaTheme();
        Application.Current!.Styles.Add(theme);
        try
        {
            var root = new SandboxRootView();
            window.Content = root;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var shell = Find<LuminaShell>(root, "AppShell");
            Assert.True(shell.NavigateTo("NavVideo"));
            Dispatcher.UIThread.RunJobs();
            var page = Assert.IsType<VideoShowcasePage>(shell.ActivePage);
            Assert.True(shell.EffectiveIsShellHeaderVisible);
            var control = Find<VideoPlayerControl>(page, "PlayerControl");
            var button = Find<Button>(control, "FullScreen");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(shell.EffectiveIsShellChromeVisible);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(shell.EffectiveIsShellChromeVisible);
            Assert.True(shell.EffectiveIsShellHeaderVisible);
            Dispatcher.UIThread.RunJobs();
            var header = shell.GetVisualDescendants().OfType<Border>().Single(x => x.Name == "PART_ContentHeader");
            Assert.True(header.IsVisible);
        }
        finally
        {
            window.Close();
            Application.Current!.Styles.Remove(theme);
            DemoPlatformServices.CreateVideoPlayer = oldFactory;
            DemoPlatformServices.GetVideoRenderingMode = oldMode;
        }
    }

    [AvaloniaFact]
    public void DemoRecreatesPlayerAfterNavigationAndRestoresFullscreen()
    {
        var previousFactory = DemoPlatformServices.CreateVideoPlayer;
        var previousMode = DemoPlatformServices.GetVideoRenderingMode;
        var players = new List<FakePlayer>();
        DemoPlatformServices.CreateVideoPlayer = () => { var player = new FakePlayer(); players.Add(player); return player; };
        DemoPlatformServices.GetVideoRenderingMode = null;
        var window = new Window();
        try
        {
            var page = new VideoShowcasePage();
            window.Content = page;
            window.Show();
            var control = Find<VideoPlayerControl>(page, "PlayerControl");
            Assert.Same(players[0], control.Player);
            Find<Button>(control, "FullScreen").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(control.IsFullScreen);
            Assert.False(page.ShowShellChrome);
            Assert.Equal(WindowState.FullScreen, window.WindowState);
            window.Content = null;
            Assert.True(players[0].Disposed);
            Assert.False(control.IsFullScreen);
            Assert.True(page.ShowShellChrome);
            Assert.Equal(WindowState.Normal, window.WindowState);
            window.Content = page;
            Assert.Equal(2, players.Count);
            Assert.Same(players[1], control.Player);
            Assert.False(players[1].Disposed);
            window.Close();
            Assert.True(players[1].Disposed);
        }
        finally
        {
            window.Close();
            DemoPlatformServices.CreateVideoPlayer = previousFactory;
            DemoPlatformServices.GetVideoRenderingMode = previousMode;
        }
    }

    private static T Find<T>(Control parent, string name) where T : Control =>
        parent.GetLogicalDescendants().OfType<T>().Single(x => x.Name == name);

    private sealed class FakePlayer : IVideoPlayer
    {
        public bool Disposed { get; private set; }
        public bool PauseError { get; init; }
        public int SeekCount { get; private set; }
        public Uri? Source { get; set; }
        public VideoPlaybackState State { get; set; }
        public TimeSpan Position { get; set; }
        public TimeSpan? Duration { get; init; }
        public double BufferingProgress => 0;
        public double Volume { get; set; } = 1;
        public bool IsMuted { get; set; }
        public Bitmap? Frame { get; init; }
        public event PropertyChangedEventHandler? PropertyChanged;
        public event EventHandler? FrameChanged { add { } remove { } }
        public event EventHandler? Opened { add { } remove { } }
        public event EventHandler? Ended { add { } remove { } }
        public event EventHandler<VideoErrorEventArgs>? Error;
        public void Notify(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        public void RaiseError(VideoErrorEventArgs error) => Error?.Invoke(this, error);
        public void Play() { State = VideoPlaybackState.Playing; Notify(nameof(State)); }
        public void Pause()
        {
            if (PauseError) throw new NotSupportedException("Cannot pause");
            State = VideoPlaybackState.Paused; Notify(nameof(State));
        }
        public void Stop() { State = VideoPlaybackState.Stopped; Notify(nameof(State)); }
        public void Seek(TimeSpan position) { Position = position; SeekCount++; Notify(nameof(Position)); }
        public void Dispose() => Disposed = true;
    }
}
