using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using LuminaUI.Controls;
using LuminaUI.Enums;
using LuminaUI.Localization;
using System.ComponentModel;
using System.Resources;

namespace LuminaUI.Video;

/// <summary>
/// A templated video surface with localized, themeable Avalonia playback controls.
/// All members must be used on the UI thread.
/// By default (<see cref="AutoDisposePlayer"/> = <see langword="true"/>), the control owns its player
/// and disposes it when replaced or detached.
/// </summary>
[TemplatePart("PART_Surface", typeof(Panel))]
[TemplatePart("PART_VideoView", typeof(VideoView))]
[TemplatePart("PART_Toolbar", typeof(Control))]
[TemplatePart("PART_BackdropBlur", typeof(LuminaBackdropBlur))]
[TemplatePart("PART_StatusText", typeof(TextBlock))]
[TemplatePart("PART_SeekSlider", typeof(LuminaPlaybackSlider))]
[TemplatePart("PART_PlayPauseButton", typeof(Button))]
[TemplatePart("PART_StopButton", typeof(Button))]
[TemplatePart("PART_PositionText", typeof(TextBlock))]
[TemplatePart("PART_DurationText", typeof(TextBlock))]
[TemplatePart("PART_MuteButton", typeof(Button))]
[TemplatePart("PART_VolumeSlider", typeof(LuminaPlaybackSlider))]
[TemplatePart("PART_FullScreenButton", typeof(Button))]
[PseudoClasses(":playing", ":muted", ":fullscreen", ":controls-hidden", ":narrow", ":compact")]
public class VideoPlayerControl : TemplatedControl
{
    private const string ResourceBaseName = "LuminaUI.Video.Localization.Resources.LuminaVideoStrings";
    private static readonly Uri DefaultThemeUri = new("avares://LuminaUI.Video/Themes/VideoPlayerControl.axaml");

    public static readonly StyledProperty<IVideoPlayer?> PlayerProperty =
        AvaloniaProperty.Register<VideoPlayerControl, IVideoPlayer?>(nameof(Player));

    public static readonly StyledProperty<bool> IsFullScreenProperty =
        AvaloniaProperty.Register<VideoPlayerControl, bool>(nameof(IsFullScreen));

    public static readonly StyledProperty<Stretch> StretchProperty =
        AvaloniaProperty.Register<VideoPlayerControl, Stretch>(nameof(Stretch), Stretch.Uniform);

    public static readonly StyledProperty<bool> AutoDisposePlayerProperty =
        AvaloniaProperty.Register<VideoPlayerControl, bool>(nameof(AutoDisposePlayer), true);

    public static readonly StyledProperty<LuminaBackdropBlurMode> BackdropBlurModeProperty =
        AvaloniaProperty.Register<VideoPlayerControl, LuminaBackdropBlurMode>(nameof(BackdropBlurMode), LuminaBackdropBlurMode.Dynamic);

    public static readonly StyledProperty<bool> AutoHideControlsProperty =
        AvaloniaProperty.Register<VideoPlayerControl, bool>(nameof(AutoHideControls), true);

    public static readonly StyledProperty<TimeSpan> ControlsHideDelayProperty =
        AvaloniaProperty.Register<VideoPlayerControl, TimeSpan>(nameof(ControlsHideDelay), TimeSpan.FromSeconds(3));

    private readonly DispatcherTimer hideTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private Panel? surface;
    private VideoView? videoView;
    private Control? toolbar;
    private Button? playButton;
    private Button? stopButton;
    private Button? muteButton;
    private Button? fullScreenButton;
    private LuminaPlaybackSlider? seekSlider;
    private LuminaPlaybackSlider? volumeSlider;
    private TextBlock? positionText;
    private TextBlock? durationText;
    private TextBlock? statusText;

    private bool defaultResourcesAttached;
    private bool updating;
    private bool seeking;
    private bool changingVolume;
    private bool keyboardNavigation;
    private bool subscribedToPlayer;
    private int lastPositionSeconds = -1;
    private int lastDurationSeconds = -2;
    private EventHandler? fullScreenRequested;
    private string? errorMessage;

    static VideoPlayerControl()
    {
        FocusableProperty.OverrideDefaultValue<VideoPlayerControl>(true);
        LuminaLocalization.RegisterResourceManager(
            new ResourceManager(ResourceBaseName, typeof(VideoPlayerControl).Assembly),
            priority: 50);
    }

    public VideoPlayerControl()
    {
        hideTimer.Tick += OnHideTimerTick;
    }

    public IVideoPlayer? Player { get => GetValue(PlayerProperty); set => SetValue(PlayerProperty, value); }

    /// <summary>The host updates this after changing its fullscreen state.</summary>
    public bool IsFullScreen { get => GetValue(IsFullScreenProperty); set => SetValue(IsFullScreenProperty, value); }

    public Stretch Stretch { get => GetValue(StretchProperty); set => SetValue(StretchProperty, value); }

    public bool AutoDisposePlayer { get => GetValue(AutoDisposePlayerProperty); set => SetValue(AutoDisposePlayerProperty, value); }

    public LuminaBackdropBlurMode BackdropBlurMode { get => GetValue(BackdropBlurModeProperty); set => SetValue(BackdropBlurModeProperty, value); }

    public bool AutoHideControls { get => GetValue(AutoHideControlsProperty); set => SetValue(AutoHideControlsProperty, value); }

    public TimeSpan ControlsHideDelay { get => GetValue(ControlsHideDelayProperty); set => SetValue(ControlsHideDelayProperty, value); }

    /// <summary>Requests a fullscreen toggle; the host controls the window and updates <see cref="IsFullScreen"/>.</summary>
    public event EventHandler? FullScreenRequested
    {
        add
        {
            fullScreenRequested += value;
            if (fullScreenButton is not null) fullScreenButton.IsEnabled = true;
        }
        remove
        {
            fullScreenRequested -= value;
            if (fullScreenButton is not null) fullScreenButton.IsEnabled = fullScreenRequested is not null;
        }
    }

    /// <summary>Reports player failures and failures from control actions.</summary>
    public event EventHandler<VideoErrorEventArgs>? Error;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        DetachTemplateParts();
        base.OnApplyTemplate(e);

        surface = e.NameScope.Find<Panel>("PART_Surface");
        videoView = e.NameScope.Find<VideoView>("PART_VideoView");
        toolbar = e.NameScope.Find<Control>("PART_Toolbar");
        statusText = e.NameScope.Find<TextBlock>("PART_StatusText");
        seekSlider = e.NameScope.Find<LuminaPlaybackSlider>("PART_SeekSlider");
        playButton = e.NameScope.Find<Button>("PART_PlayPauseButton");
        stopButton = e.NameScope.Find<Button>("PART_StopButton");
        positionText = e.NameScope.Find<TextBlock>("PART_PositionText");
        durationText = e.NameScope.Find<TextBlock>("PART_DurationText");
        muteButton = e.NameScope.Find<Button>("PART_MuteButton");
        volumeSlider = e.NameScope.Find<LuminaPlaybackSlider>("PART_VolumeSlider");
        fullScreenButton = e.NameScope.Find<Button>("PART_FullScreenButton");

        if (videoView is not null)
        {
            videoView.AutoDisposePlayer = false;
            videoView.Stretch = Stretch;
            videoView.Player = Player;
            videoView.PointerPressed += OnVideoPointerPressed;
        }

        if (surface is not null)
        {
            surface.SizeChanged += OnSurfaceSizeChanged;
            surface.PointerMoved += OnSurfacePointerMoved;
            surface.AddHandler(PointerPressedEvent, OnSurfacePointerPressedTunnel, RoutingStrategies.Tunnel);
            ApplyResponsiveVisibility(surface.Bounds.Size);
        }

        if (toolbar is not null)
        {
            toolbar.GotFocus += OnToolbarGotFocus;
            toolbar.LostFocus += OnToolbarLostFocus;
        }

        if (playButton is not null) playButton.Click += OnPlayPauseClick;
        if (stopButton is not null) stopButton.Click += OnStopClick;
        if (muteButton is not null) muteButton.Click += OnMuteClick;
        if (fullScreenButton is not null) fullScreenButton.Click += OnFullScreenClick;

        if (seekSlider is not null)
        {
            seekSlider.AddHandler(PointerPressedEvent, OnSeekPointerPressedTunnel, RoutingStrategies.Tunnel);
            seekSlider.AddHandler(PointerReleasedEvent, OnSeekPointerReleasedTunnel, RoutingStrategies.Tunnel);
            seekSlider.PointerCaptureLost += OnSeekPointerCaptureLost;
            seekSlider.PropertyChanged += OnSeekPropertyChanged;
        }

        if (volumeSlider is not null)
        {
            volumeSlider.AddHandler(PointerPressedEvent, OnVolumePointerPressedTunnel, RoutingStrategies.Tunnel);
            volumeSlider.AddHandler(PointerReleasedEvent, OnVolumePointerReleasedTunnel, RoutingStrategies.Tunnel);
            volumeSlider.PointerCaptureLost += OnVolumePointerCaptureLost;
            volumeSlider.PropertyChanged += OnVolumePropertyChanged;
        }

        lastPositionSeconds = -1;
        lastDurationSeconds = -2;
        ApplyStaticLabelsAndIcons();
        RefreshControls();
        RevealControls();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PlayerProperty)
        {
            if (change.OldValue is IVideoPlayer old)
            {
                UnsubscribePlayer(old);
                if (videoView is not null && ReferenceEquals(videoView.Player, old))
                    videoView.Player = null;
                if (AutoDisposePlayer)
                    old.Dispose();
            }
            if (change.NewValue is IVideoPlayer current)
            {
                SubscribePlayer(current);
                if (videoView is not null)
                    videoView.Player = current;
            }
            seeking = false;
            errorMessage = null;
            lastPositionSeconds = -1;
            lastDurationSeconds = -2;
            RefreshControls();
            RevealControls();
        }
        else if (change.Property == IsFullScreenProperty)
        {
            PseudoClasses.Set(":fullscreen", IsFullScreen);
            UpdateFullScreenIcon();
        }
        else if (change.Property == StretchProperty)
        {
            if (videoView is not null) videoView.Stretch = Stretch;
        }
        else if (change.Property == AutoHideControlsProperty)
        {
            if (!AutoHideControls) RevealControls();
            else ScheduleHide();
        }
        else if (change.Property == ControlsHideDelayProperty)
        {
            hideTimer.Interval = ControlsHideDelay > TimeSpan.Zero ? ControlsHideDelay : TimeSpan.FromSeconds(3);
            if (hideTimer.IsEnabled) ScheduleHide();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        EnsureDefaultThemeResources();
        LuminaLocalization.LanguageChanged += OnLanguageChanged;
        if (Player is { } current)
        {
            SubscribePlayer(current);
            if (videoView is not null && !ReferenceEquals(videoView.Player, current))
                videoView.Player = current;
            RefreshControls();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        hideTimer.Stop();
        LuminaLocalization.LanguageChanged -= OnLanguageChanged;
        if (AutoDisposePlayer)
        {
            Player = null;
        }
        else if (Player is { } current)
        {
            UnsubscribePlayer(current);
        }
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Player is not { } player) return;
        switch (e.Key)
        {
            case Key.Space when IsPlayerReady(player):
                TogglePlayPause();
                e.Handled = true;
                break;
            case Key.M:
                Execute(p => p.IsMuted = !p.IsMuted);
                e.Handled = true;
                break;
            case Key.F when fullScreenRequested is not null:
                fullScreenRequested.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                break;
            case Key.Left when IsPlayerReady(player) && player is { CanSeek: true, Duration.TotalSeconds: > 0 }:
                SeekBy(TimeSpan.FromSeconds(-5));
                e.Handled = true;
                break;
            case Key.Right when IsPlayerReady(player) && player is { CanSeek: true, Duration.TotalSeconds: > 0 }:
                SeekBy(TimeSpan.FromSeconds(5));
                e.Handled = true;
                break;
            case Key.Up:
                Execute(p => p.Volume = Math.Clamp(p.Volume + 0.05, 0, 1));
                e.Handled = true;
                break;
            case Key.Down:
                Execute(p => p.Volume = Math.Clamp(p.Volume - 0.05, 0, 1));
                e.Handled = true;
                break;
        }
    }

    private void EnsureDefaultThemeResources()
    {
        if (defaultResourcesAttached || Theme is not null)
            return;

        if (this.TryFindResource(typeof(VideoPlayerControl), ActualThemeVariant, out _))
            return;

        var dict = (IResourceDictionary)AvaloniaXamlLoader.Load(DefaultThemeUri);
        Resources.MergedDictionaries.Add(dict);
        if (dict.TryGetResource(typeof(VideoPlayerControl), ActualThemeVariant, out var themeObj) && themeObj is ControlTheme controlTheme)
            SetCurrentValue(ThemeProperty, controlTheme);
        defaultResourcesAttached = true;
    }

    private void DetachTemplateParts()
    {
        if (videoView is not null)
        {
            videoView.PointerPressed -= OnVideoPointerPressed;
            videoView.AutoDisposePlayer = false;
            videoView.Player = null;
            videoView = null;
        }
        if (surface is not null)
        {
            surface.SizeChanged -= OnSurfaceSizeChanged;
            surface.PointerMoved -= OnSurfacePointerMoved;
            surface.RemoveHandler(PointerPressedEvent, OnSurfacePointerPressedTunnel);
            surface = null;
        }
        if (toolbar is not null)
        {
            toolbar.GotFocus -= OnToolbarGotFocus;
            toolbar.LostFocus -= OnToolbarLostFocus;
            toolbar = null;
        }
        if (playButton is not null) { playButton.Click -= OnPlayPauseClick; playButton = null; }
        if (stopButton is not null) { stopButton.Click -= OnStopClick; stopButton = null; }
        if (muteButton is not null) { muteButton.Click -= OnMuteClick; muteButton = null; }
        if (fullScreenButton is not null) { fullScreenButton.Click -= OnFullScreenClick; fullScreenButton = null; }
        if (seekSlider is not null)
        {
            seekSlider.RemoveHandler(PointerPressedEvent, OnSeekPointerPressedTunnel);
            seekSlider.RemoveHandler(PointerReleasedEvent, OnSeekPointerReleasedTunnel);
            seekSlider.PointerCaptureLost -= OnSeekPointerCaptureLost;
            seekSlider.PropertyChanged -= OnSeekPropertyChanged;
            seekSlider = null;
        }
        if (volumeSlider is not null)
        {
            volumeSlider.RemoveHandler(PointerPressedEvent, OnVolumePointerPressedTunnel);
            volumeSlider.RemoveHandler(PointerReleasedEvent, OnVolumePointerReleasedTunnel);
            volumeSlider.PointerCaptureLost -= OnVolumePointerCaptureLost;
            volumeSlider.PropertyChanged -= OnVolumePropertyChanged;
            volumeSlider = null;
        }
        positionText = null;
        durationText = null;
        statusText = null;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
            RefreshLocalizedStrings();
        else
            Dispatcher.UIThread.Post(RefreshLocalizedStrings);
    }

    private void RefreshLocalizedStrings()
    {
        ApplyStaticLabelsAndIcons();
        RefreshControls();
    }

    private void ApplyStaticLabelsAndIcons()
    {
        if (stopButton is not null)
            SetIcon(stopButton, "M6 6 H18 V18 H6 Z", Loc("Video.Stop", "Stop"));
        if (seekSlider is not null)
        {
            var seekLabel = Loc("Video.Seek", "Seek");
            ToolTip.SetTip(seekSlider, seekLabel);
            AutomationProperties.SetName(seekSlider, seekLabel);
        }
        if (volumeSlider is not null)
        {
            var volumeLabel = Loc("Video.Volume", "Volume");
            ToolTip.SetTip(volumeSlider, volumeLabel);
            AutomationProperties.SetName(volumeSlider, volumeLabel);
        }
    }

    private void OnPlayPauseClick(object? sender, RoutedEventArgs e) => TogglePlayPause();
    private void OnStopClick(object? sender, RoutedEventArgs e) => Execute(p => p.Stop());
    private void OnMuteClick(object? sender, RoutedEventArgs e) => Execute(p => p.IsMuted = !p.IsMuted);
    private void OnFullScreenClick(object? sender, RoutedEventArgs e) => fullScreenRequested?.Invoke(this, EventArgs.Empty);

    private void OnVideoPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (videoView is null || !e.GetCurrentPoint(videoView).Properties.IsLeftButtonPressed) return;
        Focus();
        if (e.ClickCount == 2 && fullScreenRequested is not null)
        {
            fullScreenRequested.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
        else if (e.ClickCount == 1 && IsPlayerReady(Player))
        {
            TogglePlayPause();
            e.Handled = true;
        }
    }

    private void OnSurfaceSizeChanged(object? sender, SizeChangedEventArgs e) => ApplyResponsiveVisibility(e.NewSize);

    private void ApplyResponsiveVisibility(Size size)
    {
        if (size.Width <= 0) return;
        bool narrow = size.Width < 420;
        bool compact = size.Width < 300;
        PseudoClasses.Set(":narrow", narrow);
        PseudoClasses.Set(":compact", compact);
        if (volumeSlider is not null) volumeSlider.IsVisible = !narrow;
        if (stopButton is not null) stopButton.IsVisible = !compact;
    }

    private void OnSurfacePointerMoved(object? sender, PointerEventArgs e) => RevealControls();

    private void OnSurfacePointerPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        keyboardNavigation = false;
        RevealControls();
    }

    private void OnToolbarGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)
        {
            keyboardNavigation = true;
            hideTimer.Stop();
        }
    }

    private void OnToolbarLostFocus(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (toolbar is not { IsKeyboardFocusWithin: true })
        {
            keyboardNavigation = false;
            ScheduleHide();
        }
    });

    private void OnSeekPointerPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        seeking = true;
        RevealControls();
    }

    private void OnSeekPointerReleasedTunnel(object? sender, PointerReleasedEventArgs e) =>
        Dispatcher.UIThread.Post(FinishSeek);

    private void OnSeekPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) => FinishSeek();

    private void OnVolumePointerPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        changingVolume = true;
        hideTimer.Stop();
    }

    private void OnVolumePointerReleasedTunnel(object? sender, PointerReleasedEventArgs e) => FinishVolumeChange();
    private void OnVolumePointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) => FinishVolumeChange();

    private void OnSeekPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != RangeBase.ValueProperty || updating || seekSlider is null) return;
        if (seeking && Player?.Duration is { } total)
            SetPositionText(TimeSpan.FromSeconds(total.TotalSeconds * seekSlider.Value));
        else
            SeekToSlider();
    }

    private void OnVolumePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == RangeBase.ValueProperty && !updating && volumeSlider is not null)
            Execute(p => p.Volume = volumeSlider.Value);
    }

    private void OnHideTimerTick(object? sender, EventArgs e)
    {
        hideTimer.Stop();
        if (AutoHideControls && Player?.State == VideoPlaybackState.Playing && !seeking && !changingVolume && !keyboardNavigation)
        {
            if (toolbar is not null) toolbar.IsVisible = false;
            PseudoClasses.Set(":controls-hidden", true);
        }
    }

    private void SubscribePlayer(IVideoPlayer player)
    {
        if (subscribedToPlayer) return;
        subscribedToPlayer = true;
        player.PropertyChanged += OnPlayerPropertyChanged;
        player.Error += OnPlayerError;
    }

    private void UnsubscribePlayer(IVideoPlayer player)
    {
        if (!subscribedToPlayer) return;
        subscribedToPlayer = false;
        player.PropertyChanged -= OnPlayerPropertyChanged;
        player.Error -= OnPlayerError;
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IVideoPlayer.Source)) seeking = false;
        if (e.PropertyName is null or "" or nameof(IVideoPlayer.Source) ||
            (e.PropertyName == nameof(IVideoPlayer.State) && Player?.State != VideoPlaybackState.Failed))
            errorMessage = null;
        if (toolbar is { IsVisible: false } && e.PropertyName is nameof(IVideoPlayer.Position) or nameof(IVideoPlayer.BufferingProgress))
            return;
        RefreshControls();
        if (e.PropertyName is null or "" or nameof(IVideoPlayer.State)) RevealControls();
    }

    private void OnPlayerError(object? sender, VideoErrorEventArgs e) => ReportError(e);

    private void ReportError(VideoErrorEventArgs e)
    {
        errorMessage = e.Message;
        if (statusText is not null)
        {
            statusText.Text = FormatLoc("Video.Error", "Error: {0}", errorMessage);
            statusText.IsVisible = true;
        }
        RevealControls();
        Error?.Invoke(this, e);
    }

    private void TogglePlayPause() =>
        Execute(p => { if (p.State == VideoPlaybackState.Playing) p.Pause(); else p.Play(); });

    private void SeekBy(TimeSpan delta)
    {
        if (Player?.Duration is not { TotalSeconds: > 0 } total) return;
        var target = Player.Position + delta;
        if (target < TimeSpan.Zero) target = TimeSpan.Zero;
        else if (target > total) target = total;
        Execute(p => p.Seek(target));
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
        if (seekSlider is not null && Player?.Duration is { TotalSeconds: > 0 } total)
            Execute(p => p.Seek(TimeSpan.FromSeconds(total.TotalSeconds * seekSlider.Value)));
    }

    private static bool IsPlayerReady(IVideoPlayer? player) =>
        player?.State is VideoPlaybackState.Playing or VideoPlaybackState.Paused or VideoPlaybackState.Stopped or VideoPlaybackState.Ended;

    private void RefreshControls()
    {
        var player = Player;
        var state = player?.State ?? VideoPlaybackState.Empty;
        var ready = IsPlayerReady(player);

        PseudoClasses.Set(":playing", state == VideoPlaybackState.Playing);
        PseudoClasses.Set(":muted", player?.IsMuted == true);
        PseudoClasses.Set(":fullscreen", IsFullScreen);

        if (playButton is not null)
        {
            playButton.IsEnabled = ready;
            SetIcon(playButton,
                state == VideoPlaybackState.Playing ? "M6 4 H10 V20 H6 Z M14 4 H18 V20 H14 Z" : "M7 4 L20 12 L7 20 Z",
                state == VideoPlaybackState.Playing ? Loc("Video.Pause", "Pause") : Loc("Video.Play", "Play"));
        }

        if (stopButton is not null)
            stopButton.IsEnabled = ready;

        if (muteButton is not null)
        {
            muteButton.IsEnabled = player is not null;
            SetIcon(muteButton,
                player?.IsMuted == true
                    ? "M3 9 H7 L12 5 V19 L7 15 H3 Z M16 9 L21 14 L19.6 15.4 L14.6 10.4 Z M19.6 8.6 L21 10 L16 15 L14.6 13.6 Z"
                    : "M3 9 H7 L12 5 V19 L7 15 H3 Z M15 8 C18 10 18 14 15 16 L14 14 C16 13 16 11 14 10 Z M17 5 C22 8 22 16 17 19 L16 17 C20 15 20 9 16 7 Z",
                player?.IsMuted == true ? Loc("Video.Unmute", "Unmute") : Loc("Video.Mute", "Mute"));
        }

        UpdateFullScreenIcon();
        if (fullScreenButton is not null)
            fullScreenButton.IsEnabled = fullScreenRequested is not null;

        if (seekSlider is not null)
            seekSlider.IsEnabled = ready && player is { CanSeek: true, Duration.TotalSeconds: > 0 };

        if (volumeSlider is not null)
            volumeSlider.IsEnabled = player is not null;

        SetPositionText(seeking && seekSlider is not null && player?.Duration is { } previewDuration
            ? TimeSpan.FromSeconds(previewDuration.TotalSeconds * seekSlider.Value)
            : player?.Position ?? TimeSpan.Zero);
        SetDurationText(player?.Duration);

        if (statusText is not null)
        {
            if (errorMessage is not null)
                statusText.Text = FormatLoc("Video.Error", "Error: {0}", errorMessage);
            else if (state != VideoPlaybackState.Failed)
                statusText.Text = state == VideoPlaybackState.Opening && player is not null
                    ? FormatLoc("Video.Loading", "Loading... {0}", player.BufferingProgress.ToString("P0"))
                    : string.Empty;
            statusText.IsVisible = !string.IsNullOrEmpty(statusText.Text);
        }

        updating = true;
        try
        {
            if (seekSlider is not null)
            {
                seekSlider.Step = player?.Duration is { TotalSeconds: > 0 } stepDuration
                    ? Math.Clamp(5.0 / stepDuration.TotalSeconds, 0.0005, 0.1)
                    : 0.01;
                seekSlider.BufferedValue = Math.Clamp(player?.BufferingProgress ?? 0, 0, 1);
                if (!seeking)
                    seekSlider.Value = player?.Duration is { TotalSeconds: > 0 } d
                        ? Math.Clamp(player.Position.TotalSeconds / d.TotalSeconds, 0, 1) : 0;
            }
            if (volumeSlider is not null)
                volumeSlider.Value = player?.Volume ?? 1;
        }
        finally { updating = false; }
    }

    private void SetPositionText(TimeSpan value)
    {
        if (positionText is null) return;
        var secs = Math.Max(0, (int)value.TotalSeconds);
        if (secs == lastPositionSeconds) return;
        lastPositionSeconds = secs;
        positionText.Text = FormatTime(value);
    }

    private void SetDurationText(TimeSpan? value)
    {
        if (durationText is null) return;
        var secs = value is { } total ? Math.Max(0, (int)total.TotalSeconds) : -1;
        if (secs == lastDurationSeconds) return;
        lastDurationSeconds = secs;
        durationText.Text = value is { } d ? FormatTime(d) : "--:--";
    }

    private static string FormatTime(TimeSpan value) =>
        value.TotalHours >= 1 ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}" : $"{value.Minutes:00}:{value.Seconds:00}";

    private static string Loc(string key, string fallback) =>
        LuminaLocalization.TryGet(key, out var value) ? value : fallback;

    private static string FormatLoc(string key, string fallbackFormat, object arg) =>
        string.Format(LuminaLocalization.CurrentCulture, Loc(key, fallbackFormat), arg);

    private static void SetIcon(Button button, string geometry, string label)
    {
        if (ToolTip.GetTip(button) as string == label && button.Content is PathIcon) return;
        if (button.Content is not PathIcon existing || ToolTip.GetTip(button) as string != label)
        {
            button.Content = new PathIcon { Data = Geometry.Parse(geometry), Width = 18, Height = 18 };
        }
        ToolTip.SetTip(button, label);
        AutomationProperties.SetName(button, label);
    }

    private void UpdateFullScreenIcon()
    {
        if (fullScreenButton is null) return;
        SetIcon(fullScreenButton,
            IsFullScreen
                ? "M4 9 H9 V4 H7 V7 H4 Z M15 4 V9 H20 V7 H17 V4 Z M4 15 H9 V20 H7 V17 H4 Z M15 15 H20 V17 H17 V20 H15 Z"
                : "M4 10 V4 H10 V6 H6 V10 Z M14 4 H20 V10 H18 V6 H14 Z M4 14 H6 V18 H10 V20 H4 Z M18 14 H20 V20 H14 V18 H18 Z",
            IsFullScreen ? Loc("Video.ExitFullScreen", "Exit full screen") : Loc("Video.FullScreen", "Full screen"));
    }

    private void RevealControls()
    {
        var wasHidden = toolbar is { IsVisible: false };
        if (toolbar is not null) toolbar.IsVisible = true;
        PseudoClasses.Set(":controls-hidden", false);
        if (wasHidden) RefreshControls();
        ScheduleHide();
    }

    private void ScheduleHide()
    {
        hideTimer.Stop();
        if (AutoHideControls && Player?.State == VideoPlaybackState.Playing && !seeking && !changingVolume && !keyboardNavigation)
            hideTimer.Start();
    }
}
