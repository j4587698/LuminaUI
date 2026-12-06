using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LuminaUI.Controls;
using System.ComponentModel;

namespace LuminaUI.Video;

/// <summary>
/// A video surface with Avalonia playback controls. All members must be used on the UI thread.
/// The control owns its player and disposes it when replaced or detached.
/// </summary>
public sealed class VideoPlayerControl : UserControl
{
    public static readonly StyledProperty<IVideoPlayer?> PlayerProperty =
        AvaloniaProperty.Register<VideoPlayerControl, IVideoPlayer?>(nameof(Player));

    public static readonly StyledProperty<bool> IsFullScreenProperty =
        AvaloniaProperty.Register<VideoPlayerControl, bool>(nameof(IsFullScreen));

    private readonly VideoView video = new();
    private readonly Border toolbar;
    private readonly Button play = new() { Name = "PlayPause" };
    private readonly Button stop = new() { Name = "Stop" };
    private readonly Button mute = new() { Name = "Mute" };
    private readonly Button fullScreen = new() { Name = "FullScreen" };
    private readonly LuminaPlaybackSlider seek = CreateSlider("Seek");
    private readonly LuminaPlaybackSlider volume = CreateSlider("Volume", 76);
    private readonly TextBlock position = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White, FontSize = 12 };
    private readonly TextBlock duration = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(170, 174, 184)), FontSize = 12 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White };
    private readonly DispatcherTimer hideTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool updating;
    private bool seeking;
    private bool changingVolume;
    private bool keyboardNavigation;
    private EventHandler? fullScreenRequested;
    private string? errorMessage;

    public VideoPlayerControl()
    {
        var time = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            Children =
            {
                position,
                new TextBlock { Text = "/", FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(127, 130, 140)), VerticalAlignment = VerticalAlignment.Center },
                duration
            }
        };
        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto,Auto,Auto") };
        buttons.Children.Add(play);
        Grid.SetColumn(stop, 1); buttons.Children.Add(stop);
        Grid.SetColumn(time, 2); buttons.Children.Add(time);
        Grid.SetColumn(mute, 4); buttons.Children.Add(mute);
        Grid.SetColumn(volume, 5); buttons.Children.Add(volume);
        Grid.SetColumn(fullScreen, 6); buttons.Children.Add(fullScreen);
        foreach (var button in new[] { play, stop, mute, fullScreen })
        {
            button.Background = Brushes.Transparent;
            button.Foreground = Brushes.White;
            button.Margin = new Thickness(0);
            button.Width = 36;
            button.Height = 36;
            button.Padding = new Thickness(9);
            button.CornerRadius = new CornerRadius(6);
        }
        fullScreen.Margin = new Thickness(10, 0, 0, 0);
        SetIcon(stop, "M6 6 H18 V18 H6 Z", "Stop");
        ToolTip.SetTip(seek, "Seek");
        ToolTip.SetTip(volume, "Volume");
        AutomationProperties.SetName(seek, "Seek");
        AutomationProperties.SetName(volume, "Volume");
        var content = new StackPanel { Spacing = 0, Children = { status, seek, buttons } };
        var card = new Grid();
        card.Children.Add(new LuminaBackdropBlur
        {
            Name = "PlaybackBackdrop",
            BlurRadius = 16,
            CornerRadius = new CornerRadius(14)
        });
        card.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(155, 20, 21, 28)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            IsHitTestVisible = false
        });
        card.Children.Add(new Border { Padding = new Thickness(16, 8, 16, 8), Child = content });
        toolbar = new Border
        {
            Name = "PlaybackToolbar",
            Background = Brushes.Transparent,
            Margin = new Thickness(16),
            MaxWidth = 1000,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = card
        };
        var surface = new Grid { Background = Brushes.Black, ClipToBounds = true };
        surface.Children.Add(video);
        surface.Children.Add(toolbar);
        surface.SizeChanged += (_, e) =>
        {
            volume.IsVisible = e.NewSize.Width >= 420;
            stop.IsVisible = e.NewSize.Width >= 300;
        };
        Content = surface;

        play.Click += (_, _) => Execute(p => { if (p.State == VideoPlaybackState.Playing) p.Pause(); else p.Play(); });
        stop.Click += (_, _) => Execute(p => p.Stop());
        mute.Click += (_, _) => Execute(p => p.IsMuted = !p.IsMuted);
        fullScreen.Click += (_, _) => fullScreenRequested?.Invoke(this, EventArgs.Empty);
        seek.AddHandler(PointerPressedEvent, (_, _) => { seeking = true; RevealControls(); }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        seek.AddHandler(PointerReleasedEvent, (_, _) => Dispatcher.UIThread.Post(FinishSeek), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        seek.PointerCaptureLost += (_, _) => FinishSeek();
        volume.AddHandler(PointerPressedEvent, (_, _) =>
        {
            changingVolume = true;
            hideTimer.Stop();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        volume.AddHandler(PointerReleasedEvent, (_, _) => FinishVolumeChange(), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        volume.PointerCaptureLost += (_, _) => FinishVolumeChange();
        seek.PropertyChanged += (_, e) =>
        {
            if (e.Property != RangeBase.ValueProperty || updating) return;
            if (seeking && Player?.Duration is { } total)
                position.Text = FormatTime(TimeSpan.FromSeconds(total.TotalSeconds * seek.Value));
            else SeekToSlider();
        };
        volume.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && !updating) Execute(p => p.Volume = volume.Value);
        };
        surface.PointerMoved += (_, _) => RevealControls();
        surface.AddHandler(PointerPressedEvent, (_, _) =>
        {
            keyboardNavigation = false;
            RevealControls();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        toolbar.GotFocus += (_, e) =>
        {
            if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)
            {
                keyboardNavigation = true;
                hideTimer.Stop();
            }
        };
        toolbar.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!toolbar.IsKeyboardFocusWithin) { keyboardNavigation = false; ScheduleHide(); }
        });
        hideTimer.Tick += (_, _) =>
        {
            hideTimer.Stop();
            if (Player?.State == VideoPlaybackState.Playing && !seeking && !changingVolume && !keyboardNavigation)
                toolbar.IsVisible = false;
        };
        RefreshControls();
    }

    public IVideoPlayer? Player { get => GetValue(PlayerProperty); set => SetValue(PlayerProperty, value); }

    /// <summary>The host updates this after changing its fullscreen state.</summary>
    public bool IsFullScreen { get => GetValue(IsFullScreenProperty); set => SetValue(IsFullScreenProperty, value); }

    /// <summary>Requests a fullscreen toggle; the host controls the window and updates <see cref="IsFullScreen"/>.</summary>
    public event EventHandler? FullScreenRequested
    {
        add { fullScreenRequested += value; fullScreen.IsEnabled = true; }
        remove { fullScreenRequested -= value; fullScreen.IsEnabled = fullScreenRequested is not null; }
    }

    /// <summary>Reports player failures and failures from control actions.</summary>
    public event EventHandler<VideoErrorEventArgs>? Error;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PlayerProperty)
        {
            if (change.OldValue is IVideoPlayer old)
            {
                old.PropertyChanged -= OnPlayerPropertyChanged;
                old.Error -= OnPlayerError;
            }
            if (change.NewValue is IVideoPlayer current)
            {
                current.PropertyChanged += OnPlayerPropertyChanged;
                current.Error += OnPlayerError;
            }
            seeking = false;
            errorMessage = null;
            video.Player = Player;
            RefreshControls();
            RevealControls();
        }
        else if (change.Property == IsFullScreenProperty)
            UpdateFullScreenIcon();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        hideTimer.Stop();
        Player = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IVideoPlayer.Source)) seeking = false;
        if (e.PropertyName is null or "" or nameof(IVideoPlayer.State) or nameof(IVideoPlayer.Source))
            errorMessage = null;
        RefreshControls();
        if (e.PropertyName is null or "" or nameof(IVideoPlayer.State)) RevealControls();
    }

    private void OnPlayerError(object? sender, VideoErrorEventArgs e) => ReportError(e);

    private void ReportError(VideoErrorEventArgs e)
    {
        errorMessage = e.Message;
        status.Text = $"Error: {errorMessage}";
        status.IsVisible = true;
        RevealControls();
        Error?.Invoke(this, e);
    }

    private void Execute(Action<IVideoPlayer> action)
    {
        if (Player is not { } player) return;
        try { errorMessage = null; action(player); RefreshControls(); }
        catch (Exception ex) { ReportError(new VideoErrorEventArgs(ex.Message, ex)); }
        RevealControls();
    }

    private void FinishSeek()
    {
        if (!seeking) return;
        seeking = false;
        SeekToSlider();
    }

    private void FinishVolumeChange()
    {
        changingVolume = false;
        ScheduleHide();
    }

    private void SeekToSlider()
    {
        if (Player?.Duration is { TotalSeconds: > 0 } total)
            Execute(p => p.Seek(TimeSpan.FromSeconds(total.TotalSeconds * seek.Value)));
    }

    private void RefreshControls()
    {
        var player = Player;
        var state = player?.State ?? VideoPlaybackState.Empty;
        var ready = state is VideoPlaybackState.Playing or VideoPlaybackState.Paused or VideoPlaybackState.Stopped or VideoPlaybackState.Ended;
        play.IsEnabled = stop.IsEnabled = ready;
        seek.IsEnabled = ready && player?.Duration is { TotalSeconds: > 0 };
        mute.IsEnabled = volume.IsEnabled = player is not null;
        SetIcon(play, state == VideoPlaybackState.Playing ? "M6 4 H10 V20 H6 Z M14 4 H18 V20 H14 Z" : "M7 4 L20 12 L7 20 Z",
            state == VideoPlaybackState.Playing ? "Pause" : "Play");
        SetIcon(mute, player?.IsMuted == true
                ? "M3 9 H7 L12 5 V19 L7 15 H3 Z M16 9 L21 14 L19.6 15.4 L14.6 10.4 Z M19.6 8.6 L21 10 L16 15 L14.6 13.6 Z"
                : "M3 9 H7 L12 5 V19 L7 15 H3 Z M15 8 C18 10 18 14 15 16 L14 14 C16 13 16 11 14 10 Z M17 5 C22 8 22 16 17 19 L16 17 C20 15 20 9 16 7 Z",
            player?.IsMuted == true ? "Unmute" : "Mute");
        UpdateFullScreenIcon();
        fullScreen.IsEnabled = fullScreenRequested is not null;
        position.Text = FormatTime(seeking && player?.Duration is { } previewDuration
            ? TimeSpan.FromSeconds(previewDuration.TotalSeconds * seek.Value)
            : player?.Position ?? TimeSpan.Zero);
        duration.Text = player?.Duration is { } total ? FormatTime(total) : "--:--";
        if (errorMessage is not null)
            status.Text = $"Error: {errorMessage}";
        else if (state != VideoPlaybackState.Failed)
            status.Text = state == VideoPlaybackState.Opening && player is not null
                ? $"Loading... {player.BufferingProgress:P0}" : "";
        status.IsVisible = !string.IsNullOrEmpty(status.Text);
        updating = true;
        try
        {
            if (!seeking)
                seek.Value = player?.Duration is { TotalSeconds: > 0 } d
                    ? Math.Clamp(player.Position.TotalSeconds / d.TotalSeconds, 0, 1) : 0;
            volume.Value = player?.Volume ?? 1;
        }
        finally { updating = false; }
    }

    private static string FormatTime(TimeSpan value) =>
        value.TotalHours >= 1 ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}" : $"{value.Minutes:00}:{value.Seconds:00}";

    private static LuminaPlaybackSlider CreateSlider(string name, double width = double.NaN) => new()
    {
        Name = name,
        Minimum = 0,
        Maximum = 1,
        Step = 0.01,
        Width = width,
        Height = 20,
        TrackHeight = 3,
        ThumbSize = 9,
        TrackBrush = new SolidColorBrush(Color.FromArgb(85, 255, 255, 255)),
        BufferedBrush = Brushes.Transparent,
        ProgressBrush = Brushes.White,
        ThumbBrush = Brushes.White,
        ThumbBorderBrush = Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
        Cursor = new Cursor(StandardCursorType.Hand)
    };

    private static void SetIcon(Button button, string geometry, string label)
    {
        if (ToolTip.GetTip(button) as string == label) return;
        button.Content = new PathIcon { Data = Geometry.Parse(geometry), Width = 18, Height = 18 };
        ToolTip.SetTip(button, label);
        AutomationProperties.SetName(button, label);
    }

    private void UpdateFullScreenIcon() => SetIcon(fullScreen,
        IsFullScreen ? "M4 9 H9 V4 H7 V7 H4 Z M15 4 V9 H20 V7 H17 V4 Z M4 15 H9 V20 H7 V17 H4 Z M15 15 H20 V17 H17 V20 H15 Z"
            : "M4 10 V4 H10 V6 H6 V10 Z M14 4 H20 V10 H18 V6 H14 Z M4 14 H6 V18 H10 V20 H4 Z M18 14 H20 V20 H14 V18 H18 Z",
        IsFullScreen ? "Exit full screen" : "Full screen");

    private void RevealControls()
    {
        toolbar.IsVisible = true;
        ScheduleHide();
    }

    private void ScheduleHide()
    {
        hideTimer.Stop();
        if (Player?.State == VideoPlaybackState.Playing && !seeking && !changingVolume && !keyboardNavigation)
            hideTimer.Start();
    }
}
