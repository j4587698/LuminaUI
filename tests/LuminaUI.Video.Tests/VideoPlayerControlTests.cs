using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LuminaUI.Controls;
using LuminaUI.Demo;
using LuminaUI.Demo.Views;
using LuminaUI.Enums;
using LuminaUI.Localization;
using LuminaUI.Theming;
using LuminaUI.Video;
using Xunit;

namespace LuminaUI.Video.Tests;

public class VideoPlayerControlTests
{
    [AvaloniaFact]
    public void BufferingPlaybackCanBePausedWhenSupported()
    {
        var player = new FakePlayer { State = VideoPlaybackState.Opening, CanPauseWhileOpening = true };
        var control = new VideoPlayerControl { Player = player };
        var window = new Window { Content = control };
        window.Show();
        try
        {
            var play = Find<Button>(control, "PART_PlayPauseButton");
            Assert.True(play.IsEnabled);
            play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(VideoPlaybackState.Paused, player.State);
            player.State = VideoPlaybackState.Opening;
            player.Notify(nameof(IVideoPlayer.State));
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
            Assert.Equal(VideoPlaybackState.Paused, player.State);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void BufferingPlaybackCannotBePausedWhenUnsupported()
    {
        var player = new FakePlayer { State = VideoPlaybackState.Opening, CanPause = false, CanPauseWhileOpening = true };
        var control = new VideoPlayerControl { Player = player };
        var window = new Window { Content = control };
        window.Show();
        try
        {
            Assert.False(Find<Button>(control, "PART_PlayPauseButton").IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void OpeningPlaybackIsNotPausableWithoutBackendOptIn()
    {
        var player = new FakePlayer { State = VideoPlaybackState.Opening };
        var control = new VideoPlayerControl { Player = player };
        var window = new Window { Content = control };
        window.Show();
        try
        {
            Assert.False(Find<Button>(control, "PART_PlayPauseButton").IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ControlsOperatePlayerAndDoNotSeekOnPositionNotifications()
    {
        var player = new FakePlayer { State = VideoPlaybackState.Paused, Duration = TimeSpan.FromMinutes(2) };
        var control = new VideoPlayerControl { Player = player };
        var window = new Window { Content = control };
        window.Show();
        var play = Find<Button>(control, "PART_PlayPauseButton");
        var seek = Find<LuminaPlaybackSlider>(control, "PART_SeekSlider");
        var mute = Find<Button>(control, "PART_MuteButton");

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
        Find<Button>(control, "PART_StopButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(VideoPlaybackState.Stopped, player.State);
        window.Close();
    }

    [AvaloniaFact]
    public void ActionFailureIsReportedAndPersistsAcrossPositionUpdates()
    {
        var previousCulture = LuminaLocalization.CurrentCulture;
        LuminaLocalization.SetCulture("en-US");
        var player = new FakePlayer { State = VideoPlaybackState.Playing, PauseError = true };
        var control = new VideoPlayerControl { Player = player };
        var window = new Window { Content = control };
        try
        {
            window.Show();
            VideoErrorEventArgs? error = null;
            control.Error += (_, e) => error = e;

            Find<Button>(control, "PART_PlayPauseButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsType<NotSupportedException>(error?.Exception);
            player.Notify(nameof(IVideoPlayer.Position));
            Assert.Equal("Error: Cannot pause", Find<TextBlock>(control, "PART_StatusText").Text);
        }
        finally
        {
            window.Close();
            LuminaLocalization.SetCulture(previousCulture);
        }
    }

    [AvaloniaFact]
    public void FullScreenRequestIsHandledByHostAndPlayerOwnershipIsPreserved()
    {
        var previousCulture = LuminaLocalization.CurrentCulture;
        LuminaLocalization.SetCulture("en-US");
        var first = new FakePlayer();
        var second = new FakePlayer();
        var control = new VideoPlayerControl { Player = first };
        var window = new Window { Content = control };
        try
        {
            window.Show();
            var button = Find<Button>(control, "PART_FullScreenButton");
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
        }
        finally
        {
            window.Close();
            LuminaLocalization.SetCulture(previousCulture);
        }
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
        var toolbar = Find<Border>(control, "PART_Toolbar");
        var mute = Find<Button>(control, "PART_MuteButton");
        var point = mute.TranslatePoint(new Point(12, 12), window)!.Value;
        window.MouseMove(point, RawInputModifiers.None);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Assert.True(player.IsMuted);
        await Task.Delay(TimeSpan.FromMilliseconds(3400));
        Dispatcher.UIThread.RunJobs();
        Assert.False(toolbar.IsVisible);
        Assert.Contains(":controls-hidden", control.Classes);
        window.MouseMove(new Point(100, 100), RawInputModifiers.None);
        Assert.True(toolbar.IsVisible);
        Assert.DoesNotContain(":controls-hidden", control.Classes);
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
        var seek = Find<LuminaPlaybackSlider>(control, "PART_SeekSlider");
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
        Assert.False(Find<LuminaPlaybackSlider>(control, "PART_VolumeSlider").IsVisible);
        Assert.True(Find<Button>(control, "PART_MuteButton").IsVisible);
        Assert.True(Find<Button>(control, "PART_PlayPauseButton").IsVisible);
        window.Width = 700;
        Dispatcher.UIThread.RunJobs();
        Assert.True(Find<LuminaPlaybackSlider>(control, "PART_VolumeSlider").IsVisible);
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
            var blur = Find<LuminaBackdropBlur>(control, "PART_BackdropBlur");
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
            var button = Find<Button>(control, "PART_FullScreenButton");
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
        var theme = new LuminaTheme();
        Application.Current!.Styles.Add(theme);
        try
        {
            var page = new VideoShowcasePage();
            window.Content = page;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var control = Find<VideoPlayerControl>(page, "PlayerControl");
            Assert.Same(players[0], control.Player);
            Find<Button>(control, "PART_FullScreenButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(control.IsFullScreen);
            Assert.False(page.ShowShellChrome);
            Assert.Equal(WindowState.FullScreen, window.WindowState);
            window.Content = null;
            Assert.True(players[0].Disposed);
            Assert.False(control.IsFullScreen);
            Assert.True(page.ShowShellChrome);
            Assert.Equal(WindowState.Normal, window.WindowState);
            window.Content = page;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, players.Count);
            Assert.Same(players[1], control.Player);
            Assert.False(players[1].Disposed);
            window.Close();
            Assert.True(players[1].Disposed);
        }
        finally
        {
            window.Close();
            Application.Current!.Styles.Remove(theme);
            DemoPlatformServices.CreateVideoPlayer = previousFactory;
            DemoPlatformServices.GetVideoRenderingMode = previousMode;
        }
    }

    [AvaloniaFact]
    public void SeekSliderStepScalesWithDurationAndShowsBufferingProgress()
    {
        var player = new FakePlayer
        {
            State = VideoPlaybackState.Playing,
            Duration = TimeSpan.FromHours(2),
            BufferingProgress = 0.65
        };
        var control = new VideoPlayerControl { Player = player };
        var window = new Window { Content = control };
        window.Show();
        var seek = Find<LuminaPlaybackSlider>(control, "PART_SeekSlider");
        Assert.InRange(seek.Step, 0.0005, 0.001);
        Assert.Equal(0.65, seek.BufferedValue, 3);
        window.Close();
    }

    [AvaloniaFact]
    public void NonSeekablePlayerDisablesSeekSlider()
    {
        var player = new FakePlayer
        {
            State = VideoPlaybackState.Playing,
            Duration = TimeSpan.FromMinutes(5),
            CanSeek = false
        };
        var control = new VideoPlayerControl { Player = player };
        var window = new Window { Content = control };
        window.Show();
        Assert.False(Find<LuminaPlaybackSlider>(control, "PART_SeekSlider").IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public void KeyboardShortcutsOperatePlaybackVolumeAndFullScreen()
    {
        var player = new FakePlayer
        {
            State = VideoPlaybackState.Paused,
            Duration = TimeSpan.FromMinutes(2),
            Position = TimeSpan.FromSeconds(20),
            Volume = 0.5
        };
        var control = new VideoPlayerControl { Player = player };
        var fullScreenCount = 0;
        control.FullScreenRequested += (_, _) => fullScreenCount++;
        var window = new Window { Width = 700, Height = 400, Content = control };
        window.Show();
        control.Focus();

        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
        Assert.Equal(VideoPlaybackState.Playing, player.State);

        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
        Assert.Equal(TimeSpan.FromSeconds(25), player.Position);

        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
        Assert.Equal(TimeSpan.FromSeconds(20), player.Position);

        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Up });
        Assert.Equal(0.55, player.Volume, 3);

        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
        Assert.Equal(0.50, player.Volume, 3);

        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.M });
        Assert.True(player.IsMuted);

        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F });
        Assert.Equal(1, fullScreenCount);

        window.Close();
    }

    [AvaloniaFact]
    public void AutoDisposeDisabledAndVisualPropertiesForwardToInnerControls()
    {
        var player = new FakePlayer { State = VideoPlaybackState.Paused, Duration = TimeSpan.FromMinutes(1) };
        var control = new VideoPlayerControl
        {
            AutoDisposePlayer = false,
            Stretch = Avalonia.Media.Stretch.UniformToFill,
            BackdropBlurMode = LuminaBackdropBlurMode.Off,
            Player = player
        };
        var window = new Window { Content = control };
        window.Show();

        var view = Find<VideoView>(control, "PART_VideoView");
        var blur = Find<LuminaBackdropBlur>(control, "PART_BackdropBlur");
        Assert.Equal(Avalonia.Media.Stretch.UniformToFill, view.Stretch);
        Assert.Equal(LuminaBackdropBlurMode.Off, blur.Mode);

        window.Content = null;
        Assert.False(player.Disposed);
        Assert.Same(player, control.Player);

        window.Content = control;
        player.Position = TimeSpan.FromSeconds(30);
        player.Notify(nameof(IVideoPlayer.Position));
        Assert.Equal(0.5, Find<LuminaPlaybackSlider>(control, "PART_SeekSlider").Value, 3);

        window.Close();
        Assert.False(player.Disposed);
        player.Dispose();
    }

    [AvaloniaFact]
    public void LiveLocalizationUpdatesTooltipsAndStatusText()
    {
        var previousCulture = LuminaLocalization.CurrentCulture;
        var player = new FakePlayer { State = VideoPlaybackState.Paused };
        var control = new VideoPlayerControl { Player = player };
        var window = new Window { Content = control };
        try
        {
            LuminaLocalization.SetCulture("en-US");
            window.Show();
            var play = Find<Button>(control, "PART_PlayPauseButton");
            Assert.Equal("Play", ToolTip.GetTip(play));

            LuminaLocalization.SetCulture("zh-CN");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("播放", ToolTip.GetTip(play));
            Assert.Equal("静音", ToolTip.GetTip(Find<Button>(control, "PART_MuteButton")));
        }
        finally
        {
            window.Close();
            LuminaLocalization.SetCulture(previousCulture);
        }
    }

    [AvaloniaFact]
    public void CustomControlThemeOverridesDefaultTemplateAndPreservesPlayer()
    {
        var player = new FakePlayer { State = VideoPlaybackState.Paused };
        var customTheme = new ControlTheme(typeof(VideoPlayerControl));
        customTheme.Setters.Add(new Setter(
            Avalonia.Controls.Primitives.TemplatedControl.TemplateProperty,
            new FuncControlTemplate<VideoPlayerControl>((_, scope) =>
            {
                var play = new Button { Name = "PART_PlayPauseButton" };
                scope.Register("PART_PlayPauseButton", play);
                var view = new VideoView { Name = "PART_VideoView" };
                scope.Register("PART_VideoView", view);
                var grid = new Grid();
                grid.Children.Add(view);
                grid.Children.Add(play);
                return grid;
            })));

        var control = new VideoPlayerControl { Theme = customTheme, Player = player };
        var window = new Window { Content = control };
        window.Show();

        var customPlay = Find<Button>(control, "PART_PlayPauseButton");
        customPlay.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(VideoPlaybackState.Playing, player.State);
        Assert.Contains(":playing", control.Classes);
        Assert.False(player.Disposed);

        window.Close();
        Assert.True(player.Disposed);
    }

    [AvaloniaFact]
    public void RewindForwardLoopSpeedAndCenterOverlayOperatePlayer()
    {
        var player = new FakePlayer
        {
            State = VideoPlaybackState.Paused,
            Duration = TimeSpan.FromMinutes(2),
            Position = TimeSpan.FromSeconds(30),
        };
        var control = new VideoPlayerControl { Player = player };
        var window = new Window { Width = 800, Height = 450, Content = control };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var centerPlay = Find<Button>(control, "PART_CenterPlayButton");
        var buffering = Find<Control>(control, "PART_BufferingIndicator");
        var rewind = Find<Button>(control, "PART_RewindButton");
        var forward = Find<Button>(control, "PART_ForwardButton");
        var loop = Find<Button>(control, "PART_LoopButton");
        var speed = Find<Button>(control, "PART_SpeedButton");

        Assert.True(centerPlay.IsVisible);
        Assert.False(buffering.IsVisible);
        Assert.Equal("1x", speed.Content);

        forward.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(TimeSpan.FromSeconds(40), player.Position);

        rewind.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(TimeSpan.FromSeconds(30), player.Position);

        loop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(player.IsLooping);
        Assert.Contains(":looping", control.Classes);
        Assert.Contains("active", loop.Classes);

        player.PlaybackRate = 1.5;
        player.Notify(nameof(IVideoPlayer.PlaybackRate));
        Assert.Equal("1.5x", speed.Content);

        centerPlay.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(VideoPlaybackState.Playing, player.State);
        Assert.False(centerPlay.IsVisible);

        player.State = VideoPlaybackState.Opening;
        player.Notify(nameof(IVideoPlayer.State));
        Assert.True(buffering.IsVisible);
        Assert.False(centerPlay.IsVisible);

        player.State = VideoPlaybackState.Ended;
        player.Notify(nameof(IVideoPlayer.State));
        Assert.False(buffering.IsVisible);
        Assert.True(centerPlay.IsVisible);

        window.Close();
    }

    [AvaloniaFact]
    public async Task DoubleClickVideoRequestsFullScreenWithoutTogglingPlayback()
    {
        var player = new FakePlayer { State = VideoPlaybackState.Playing, Duration = TimeSpan.FromMinutes(1) };
        var control = new VideoPlayerControl { Player = player };
        var fullScreenCount = 0;
        control.FullScreenRequested += (_, _) => fullScreenCount++;
        var window = new Window { Width = 640, Height = 360, Content = control };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var view = Find<VideoView>(control, "PART_VideoView");
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
        var props = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);

        // Simulate a slow double-click (400ms apart, within the 500ms default OS double-tap window).
        view.RaiseEvent(new PointerPressedEventArgs(view, pointer, view, new Point(50, 50), 1, props, KeyModifiers.None, clickCount: 1));
        Assert.Equal(VideoPlaybackState.Playing, player.State);
        Assert.Equal(0, fullScreenCount);

        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(VideoPlaybackState.Playing, player.State);

        view.RaiseEvent(new PointerPressedEventArgs(view, pointer, view, new Point(50, 50), 401, props, KeyModifiers.None, clickCount: 2));
        Assert.Equal(1, fullScreenCount);
        Assert.Equal(VideoPlaybackState.Playing, player.State);

        var doubleTapTime = Application.Current?.PlatformSettings?.GetDoubleTapTime(PointerType.Mouse)
            ?? TimeSpan.FromMilliseconds(500);
        var waitMs = (int)Math.Ceiling(doubleTapTime.TotalMilliseconds) + 120;

        await Task.Delay(waitMs);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(VideoPlaybackState.Playing, player.State);

        // Single click without a second click should toggle playback after the double-tap window.
        view.RaiseEvent(new PointerPressedEventArgs(view, pointer, view, new Point(50, 50), 1000, props, KeyModifiers.None, clickCount: 1));
        Assert.Equal(VideoPlaybackState.Playing, player.State);
        await Task.Delay(waitMs);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(VideoPlaybackState.Paused, player.State);

        window.Close();
    }

    [AvaloniaFact]
    public void SpeedFlyoutRendersOptionsInDarkScopeAndUpdatesPlaybackRate()
    {
        var player = new FakePlayer { State = VideoPlaybackState.Paused, Duration = TimeSpan.FromMinutes(1) };
        var control = new VideoPlayerControl { Player = player };
        var window = new Window
        {
            Width = 800,
            Height = 450,
            RequestedThemeVariant = ThemeVariant.Light,
            Content = control,
        };
        window.Styles.Add(new LuminaTheme());
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var speedButton = Find<Button>(control, "PART_SpeedButton");
        Assert.Equal("1x", speedButton.Content);

        speedButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        // Flyout must open with a templated FlyoutPresenter, Dark ThemeVariantScope, and visible speed options.
        var speedFlyoutField = typeof(VideoPlayerControl).GetField("speedFlyout", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var flyout = Assert.IsType<Flyout>(speedFlyoutField?.GetValue(control));
        Assert.True(flyout.IsOpen);
        Assert.Equal(FlyoutShowMode.Transient, flyout.ShowMode);
        Assert.NotNull(flyout.FlyoutPresenterTheme);
        Assert.Contains(flyout.FlyoutPresenterTheme!.Setters, s => s is Setter setter && setter.Property == Avalonia.Controls.Primitives.TemplatedControl.TemplateProperty);

        var darkScope = Assert.IsType<ThemeVariantScope>(flyout.Content);
        Assert.Equal(ThemeVariant.Dark, darkScope.RequestedThemeVariant);

        var options = darkScope.GetLogicalDescendants().OfType<Button>().ToList();
        Assert.Equal(6, options.Count);
        var twoX = Assert.Single(options, b => Equals(b.Content, "2x"));
        twoX.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2.0, player.PlaybackRate, 3);
        Assert.Equal("2x", speedButton.Content);
        Assert.False(flyout.IsOpen);

        window.Close();
    }

    [AvaloniaFact]
    public void StoppedStateShowsCenterPlayAndChineseFallbackErrorIsLocalized()
    {
        var previousCulture = LuminaLocalization.CurrentCulture;
        LuminaLocalization.SetCulture("zh-CN");
        var player = new FakePlayer { State = VideoPlaybackState.Stopped, Duration = TimeSpan.FromMinutes(1) };
        var control = new VideoPlayerControl { Player = player };
        var window = new Window { Width = 800, Height = 450, Content = control };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var centerPlay = Find<Button>(control, "PART_CenterPlayButton");
            Assert.True(centerPlay.IsVisible);

            centerPlay.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(VideoPlaybackState.Playing, player.State);
            Assert.False(centerPlay.IsVisible);

            var loopButton = Find<Button>(control, "PART_LoopButton");
            loopButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(player.IsLooping);

            var forwardButton = Find<Button>(control, "PART_ForwardButton");
            forwardButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(TimeSpan.FromSeconds(10), player.Position);

            var rewindButton = Find<Button>(control, "PART_RewindButton");
            rewindButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(TimeSpan.Zero, player.Position);

            player.State = VideoPlaybackState.Failed;
            player.Notify(nameof(IVideoPlayer.State));
            var status = Find<TextBlock>(control, "PART_StatusText");
            Assert.Equal("错误：播放失败。", status.Text);
        }
        finally
        {
            window.Close();
            LuminaLocalization.SetCulture(previousCulture);
        }
    }

    [AvaloniaFact]
    public void EnglishVariantUsesNeutralVideoResourcesBeforeChineseFallback()
    {
        var previousCulture = LuminaLocalization.CurrentCulture;
        var previousFallback = LuminaLocalization.FallbackCulture;
        var player = new FakePlayer { State = VideoPlaybackState.Failed };
        var control = new VideoPlayerControl { Player = player };
        var window = new Window { Width = 800, Height = 450, Content = control };
        try
        {
            LuminaLocalization.SetFallbackCulture("zh-CN");
            LuminaLocalization.SetCulture("en-GB");
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var status = Find<TextBlock>(control, "PART_StatusText");
            Assert.Equal("Error: Playback failed.", status.Text);
        }
        finally
        {
            window.Close();
            LuminaLocalization.SetFallbackCulture(previousFallback);
            LuminaLocalization.SetCulture(previousCulture);
        }
    }

    [AvaloniaFact]
    public void DefaultKeyboardShortcutsCoverCommonActionsAndIgnoreUnmatchedModifiers()
    {
        var player = new FakePlayer
        {
            State = VideoPlaybackState.Playing,
            Duration = TimeSpan.FromMinutes(2),
            Position = TimeSpan.FromSeconds(30),
            Volume = 0.5,
            PlaybackRate = 1.0,
        };
        var control = new VideoPlayerControl { Player = player };
        int fullScreenRequests = 0;
        control.FullScreenRequested += (_, _) =>
        {
            fullScreenRequests++;
            control.IsFullScreen = !control.IsFullScreen;
        };
        var window = new Window { Width = 800, Height = 450, Content = control };
        window.Show();
        try
        {
            // Unmatched modifiers must not trigger plain-key shortcuts.
            var ctrlF = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F, KeyModifiers = KeyModifiers.Control };
            control.RaiseEvent(ctrlF);
            Assert.False(ctrlF.Handled);
            Assert.Equal(0, fullScreenRequests);

            var ctrlM = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.M, KeyModifiers = KeyModifiers.Control };
            control.RaiseEvent(ctrlM);
            Assert.False(ctrlM.Handled);
            Assert.False(player.IsMuted);

            // Escape must not be swallowed when not in fullscreen.
            var escNotFull = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            control.RaiseEvent(escNotFull);
            Assert.False(escNotFull.Handled);
            Assert.Equal(0, fullScreenRequests);

            // F enters fullscreen; Escape exits fullscreen.
            var enterFs = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F };
            control.RaiseEvent(enterFs);
            Assert.True(enterFs.Handled);
            Assert.True(control.IsFullScreen);

            var exitFs = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            control.RaiseEvent(exitFs);
            Assert.True(exitFs.Handled);
            Assert.False(control.IsFullScreen);
            Assert.Equal(2, fullScreenRequests);

            // Seek small (+/-5s) and large (Shift +/-10s).
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            Assert.Equal(TimeSpan.FromSeconds(35), player.Position);
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
            Assert.Equal(TimeSpan.FromSeconds(30), player.Position);
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right, KeyModifiers = KeyModifiers.Shift });
            Assert.Equal(TimeSpan.FromSeconds(40), player.Position);
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left, KeyModifiers = KeyModifiers.Shift });
            Assert.Equal(TimeSpan.FromSeconds(30), player.Position);

            // Volume, mute, loop.
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Up });
            Assert.Equal(0.55, player.Volume, 3);
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
            Assert.Equal(0.50, player.Volume, 3);
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.M });
            Assert.True(player.IsMuted);
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.L });
            Assert.True(player.IsLooping);

            // Speed decrease ([), increase (]), reset (Backspace).
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.OemCloseBrackets });
            Assert.Equal(1.25, player.PlaybackRate, 3);
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.OemCloseBrackets });
            Assert.Equal(1.5, player.PlaybackRate, 3);
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.OemOpenBrackets });
            Assert.Equal(1.25, player.PlaybackRate, 3);
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Back });
            Assert.Equal(1.0, player.PlaybackRate, 3);

            // Play/Pause (Space) and Stop (S).
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
            Assert.Equal(VideoPlaybackState.Paused, player.State);
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.S });
            Assert.Equal(VideoPlaybackState.Stopped, player.State);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CustomShortcutsStepsAdditionalBindingsAndMasterToggleWork()
    {
        var player = new FakePlayer
        {
            State = VideoPlaybackState.Playing,
            Duration = TimeSpan.FromMinutes(3),
            Position = TimeSpan.FromSeconds(60),
            Volume = 0.4,
        };
        var custom = new VideoPlayerShortcuts
        {
            PlayPause = new KeyGesture(Key.K),
            Stop = null, // disabled individually
            ToggleMute = new KeyGesture(Key.M, KeyModifiers.Control),
            ToggleFullScreen = new KeyGesture(Key.F11),
        };
        custom.AdditionalBindings.Add(new VideoPlayerShortcutBinding(new KeyGesture(Key.P), VideoPlayerAction.PlayPause));

        var control = new VideoPlayerControl
        {
            Player = player,
            Shortcuts = custom,
            SeekStep = TimeSpan.FromSeconds(15),
            LargeSeekStep = TimeSpan.FromSeconds(30),
            VolumeStep = 0.2,
        };
        int fullScreenCount = 0;
        control.FullScreenRequested += (_, _) => fullScreenCount++;
        var window = new Window { Width = 800, Height = 450, Content = control };
        window.Show();
        try
        {
            // Remapped PlayPause works with K and additional binding P; old Space does not.
            var oldSpace = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space };
            control.RaiseEvent(oldSpace);
            Assert.False(oldSpace.Handled);
            Assert.Equal(VideoPlaybackState.Playing, player.State);

            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.K });
            Assert.Equal(VideoPlaybackState.Paused, player.State);
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.P });
            Assert.Equal(VideoPlaybackState.Playing, player.State);

            // Disabled Stop (S) is ignored.
            var stopEvt = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.S };
            control.RaiseEvent(stopEvt);
            Assert.False(stopEvt.Handled);
            Assert.Equal(VideoPlaybackState.Playing, player.State);

            // Custom Ctrl+M, F11, and custom steps.
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.M, KeyModifiers = KeyModifiers.Control });
            Assert.True(player.IsMuted);
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F11 });
            Assert.Equal(1, fullScreenCount);
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            Assert.Equal(TimeSpan.FromSeconds(75), player.Position);
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right, KeyModifiers = KeyModifiers.Shift });
            Assert.Equal(TimeSpan.FromSeconds(105), player.Position);
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Up });
            Assert.Equal(0.6, player.Volume, 3);

            // One-click master switch disables all shortcuts without losing custom map.
            control.EnableKeyboardShortcuts = false;
            var disabledK = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.K };
            control.RaiseEvent(disabledK);
            Assert.False(disabledK.Handled);
            Assert.Equal(VideoPlaybackState.Playing, player.State);

            // ActionCommand still works explicitly even when keyboard shortcuts are disabled.
            Assert.True(control.ActionCommand.CanExecute(VideoPlayerAction.PlayPause));
            control.ActionCommand.Execute(VideoPlayerAction.PlayPause);
            Assert.Equal(VideoPlaybackState.Paused, player.State);
            control.ActionCommand.Execute("ToggleLoop");
            Assert.True(player.IsLooping);

            // Re-enabling restores custom shortcuts.
            control.EnableKeyboardShortcuts = true;
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.K });
            Assert.Equal(VideoPlaybackState.Playing, player.State);

            // Empty shortcut map disables all shortcuts too.
            control.Shortcuts = VideoPlayerShortcuts.CreateEmpty();
            var emptySpace = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space };
            control.RaiseEvent(emptySpace);
            Assert.False(emptySpace.Handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void PlainShortcutsDoNotStealKeysFromChildTextBox()
    {
        var player = new FakePlayer { State = VideoPlaybackState.Playing, Duration = TimeSpan.FromMinutes(1) };
        var control = new VideoPlayerControl
        {
            Player = player,
            Shortcuts = new VideoPlayerShortcuts { ToggleMute = new KeyGesture(Key.M, KeyModifiers.Control) },
        };
        var window = new Window { Width = 800, Height = 450, Content = control };
        window.Show();
        try
        {
            var textBox = new TextBox();
            var surface = Find<Panel>(control, "PART_Surface");
            surface.Children.Add(textBox);

            // Plain key bubbling from TextBox must not be intercepted by VideoPlayerControl.
            var plainKey = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space };
            textBox.RaiseEvent(plainKey);
            Assert.False(plainKey.Handled);
            Assert.Equal(VideoPlaybackState.Playing, player.State);

            // Modifier shortcut (Ctrl+M) is still allowed.
            var modKey = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.M, KeyModifiers = KeyModifiers.Control };
            textBox.RaiseEvent(modKey);
            Assert.True(modKey.Handled);
            Assert.True(player.IsMuted);
        }
        finally
        {
            window.Close();
        }
    }

    private static T Find<T>(Control parent, string name) where T : Control =>
        parent.GetVisualDescendants().OfType<T>().FirstOrDefault(x => x.Name == name)
        ?? parent.GetLogicalDescendants().OfType<T>().Single(x => x.Name == name);

    private sealed class FakePlayer : IVideoPlayer
    {
        public bool Disposed { get; private set; }
        public bool PauseError { get; init; }
        public int SeekCount { get; private set; }
        public Uri? Source { get; set; }
        public VideoPlaybackState State { get; set; }
        public TimeSpan Position { get; set; }
        public TimeSpan? Duration { get; init; }
        public double BufferingProgress { get; set; }
        public bool CanSeek { get; init; } = true;
        public bool CanPause { get; init; } = true;
        public bool CanPauseWhileOpening { get; init; }
        public double Volume { get; set; } = 1;
        public bool IsMuted { get; set; }
        public double PlaybackRate { get; set; } = 1.0;
        public bool IsLooping { get; set; }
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
