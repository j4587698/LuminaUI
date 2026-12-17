using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LuminaUI.Controls;
using LuminaUI.Enums;
using LuminaUI.Localization;
using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Windows.Input;

namespace LuminaUI.Video;

/// <summary>
/// A templated video surface with localized, themeable Avalonia playback controls.
/// All members must be used on the UI thread.
/// By default (<see cref="AutoDisposePlayer"/> = <see langword="true"/>), the control owns its player
/// and disposes it when replaced or detached.
/// </summary>
[TemplatePart("PART_Surface", typeof(Panel))]
[TemplatePart("PART_VideoView", typeof(VideoView))]
[TemplatePart("PART_CenterPlayButton", typeof(Button))]
[TemplatePart("PART_BufferingIndicator", typeof(Control))]
[TemplatePart("PART_Toolbar", typeof(Control))]
[TemplatePart("PART_BackdropBlur", typeof(LuminaBackdropBlur))]
[TemplatePart("PART_StatusText", typeof(TextBlock))]
[TemplatePart("PART_SeekSlider", typeof(LuminaPlaybackSlider))]
[TemplatePart("PART_PlayPauseButton", typeof(Button))]
[TemplatePart("PART_RewindButton", typeof(Button))]
[TemplatePart("PART_ForwardButton", typeof(Button))]
[TemplatePart("PART_StopButton", typeof(Button))]
[TemplatePart("PART_PositionText", typeof(TextBlock))]
[TemplatePart("PART_DurationText", typeof(TextBlock))]
[TemplatePart("PART_SpeedButton", typeof(Button))]
[TemplatePart("PART_LoopButton", typeof(Button))]
[TemplatePart("PART_MuteButton", typeof(Button))]
[TemplatePart("PART_VolumeSlider", typeof(LuminaPlaybackSlider))]
[TemplatePart("PART_FullScreenButton", typeof(Button))]
[PseudoClasses(":playing", ":paused", ":ended", ":opening", ":muted", ":looping", ":fullscreen", ":controls-hidden", ":narrow", ":compact")]
public class VideoPlayerControl : TemplatedControl
{
    private const string ResourceBaseName = "LuminaUI.Video.Localization.Resources.LuminaVideoStrings";

    private static readonly double[] PlaybackSpeedOptions = [0.5, 0.75, 1.0, 1.25, 1.5, 2.0];

    // Material-Rounded 24x24 optical vector paths, parsed once and reused across controls.
    private static readonly Geometry PlayIconGeometry = Geometry.Parse(
        "M8 6.82v10.36c0 .79.87 1.27 1.54.84l8.14-5.18a1 1 0 0 0 0-1.69L9.54 5.98A.998.998 0 0 0 8 6.82z");
    private static readonly Geometry PauseIconGeometry = Geometry.Parse(
        "M8 5a2 2 0 0 0-2 2v10a2 2 0 1 0 4 0V7a2 2 0 0 0-2-2zm8 0a2 2 0 0 0-2 2v10a2 2 0 1 0 4 0V7a2 2 0 0 0-2-2z");
    private static readonly Geometry ReplayIconGeometry = Geometry.Parse(
        "M12 5V2.21c0-.45-.54-.67-.85-.35l-3.8 3.79c-.2.2-.2.51 0 .71l3.79 3.79c.32.31.86.09.86-.36V7c3.73 0 6.68 3.42 5.86 7.29-.47 2.27-2.31 4.1-4.57 4.57-3.57.75-6.75-1.7-7.23-5.01-.07-.48-.49-.85-.98-.85-.6 0-1.08.53-1 1.13.62 4.39 4.8 7.64 9.53 6.72 3.12-.61 5.63-3.12 6.24-6.24C20.84 9.48 16.94 5 12 5z");
    private static readonly Geometry Rewind10IconGeometry = Geometry.Parse(
        "M11.99 5V2.21c0-.45-.54-.67-.85-.35l-3.8 3.79c-.2.2-.2.51 0 .71l3.79 3.79c.32.31.86.09.86-.36V7c3.73 0 6.68 3.42 5.86 7.29-.47 2.27-2.31 4.1-4.57 4.57-3.57.75-6.75-1.7-7.23-5.01-.07-.48-.49-.85-.98-.85-.6 0-1.08.53-1 1.13.62 4.39 4.8 7.64 9.53 6.72 3.12-.61 5.63-3.12 6.24-6.24C20.84 9.48 16.94 5 11.99 5zM10.89 16h-.85v-3.26l-1.01.31v-.69l1.77-.63h.09V16zm4.28-1.76c0 .32-.03.6-.1.82s-.17.42-.29.57-.28.26-.45.33-.37.1-.59.1-.41-.03-.59-.1-.33-.18-.46-.33-.23-.34-.3-.57-.11-.5-.11-.82v-.74c0-.32.03-.6.1-.82s.17-.42.29-.57.28-.26.45-.33.37-.1.59-.1.41.03.59.1.33.18.46.33.23.34.3.57.11.5.11.82v.74zm-.85-.84c0-.19-.01-.35-.04-.48s-.07-.23-.12-.31-.11-.14-.19-.17-.16-.05-.25-.05-.18.02-.25.05-.14.09-.19.17-.09.18-.12.31-.04.29-.04.48v.97c0 .19.01.35.04.48s.07.24.12.32.11.14.19.17.16.05.25.05.18-.02.25-.05.14-.09.19-.17.09-.19.12-.32.04-.29.04-.48v-.97z");
    private static readonly Geometry Forward10IconGeometry = Geometry.Parse(
        "M18.01 13c0 3.31-2.69 6-6 6s-6-2.69-6-6 2.69-6 6-6v2.79c0 .45.54.67.85.35l3.79-3.79c.2-.2.2-.51 0-.71l-3.79-3.79c-.31-.32-.85-.09-.85.35V5c-4.95 0-8.85 4.48-7.82 9.63.61 3.12 3.12 5.63 6.24 6.24 4.73.92 8.91-2.33 9.53-6.72.08-.6-.4-1.13-1-1.13-.49 0-.91.37-.98.85-.02.04-.03.09-.03.13zm-7.12 3h-.85v-3.26l-1.01.31v-.69l1.77-.63h.09V16zm4.28-1.76c0 .32-.03.6-.1.82s-.17.42-.29.57-.28.26-.45.33-.37.1-.59.1-.41-.03-.59-.1-.33-.18-.46-.33-.23-.34-.3-.57-.11-.5-.11-.82v-.74c0-.32.03-.6.1-.82s.17-.42.29-.57.28-.26.45-.33.37-.1.59-.1.41.03.59.1.33.18.46.33.23.34.3.57.11.5.11.82v.74zm-.85-.84c0-.19-.01-.35-.04-.48s-.07-.23-.12-.31-.11-.14-.19-.17-.16-.05-.25-.05-.18.02-.25.05-.14.09-.19.17-.09.18-.12.31-.04.29-.04.48v.97c0 .19.01.35.04.48s.07.24.12.32.11.14.19.17.16.05.25.05.18-.02.25-.05.14-.09.19-.17.09-.19.12-.32.04-.29.04-.48v-.97z");
    private static readonly Geometry StopIconGeometry = Geometry.Parse(
        "M8 6h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2z");
    private static readonly Geometry LoopIconGeometry = Geometry.Parse(
        "M7 7h10v1.79c0 .45.54.67.85.35l2.79-2.79c.2-.2.2-.51 0-.71l-2.79-2.79c-.31-.31-.85-.09-.85.36V5H6c-.55 0-1 .45-1 1v4c0 .55.45 1 1 1s1-.45 1-1V7zm10 10H7v-1.79c0-.45-.54-.67-.85-.35l-2.79 2.79c-.2.2-.2.51 0 .71l2.79 2.79c.31.31.85.09.85-.36V19h11c.55 0 1-.45 1-1v-4c0-.55-.45-1-1-1s-1 .45-1 1v3z");
    private static readonly Geometry VolumeHighIconGeometry = Geometry.Parse(
        "M3 10v4c0 .55.45 1 1 1h3l3.29 3.29c.63.63 1.71.18 1.71-.71V6.41c0-.89-1.08-1.34-1.71-.71L7 9H4c-.55 0-1 .45-1 1zm13.5 2A4.5 4.5 0 0 0 14 7.97v8.05c1.48-.73 2.5-2.25 2.5-4.02zM14 4.45v.2c0 .38.25.71.6.85C17.18 6.53 19 9.06 19 12s-1.82 5.47-4.4 6.5c-.36.14-.6.47-.6.85v.2c0 .63.63 1.07 1.21.85C18.6 19.11 21 15.84 21 12s-2.4-7.11-5.79-8.4c-.58-.23-1.21.22-1.21.85z");
    private static readonly Geometry VolumeLowIconGeometry = Geometry.Parse(
        "M5 10v4c0 .55.45 1 1 1h3l3.29 3.29c.63.63 1.71.18 1.71-.71V6.41c0-.89-1.08-1.34-1.71-.71L9 9H6c-.55 0-1 .45-1 1zm13.5 2A4.5 4.5 0 0 0 16 7.97v8.05c1.48-.73 2.5-2.25 2.5-4.02z");
    private static readonly Geometry VolumeMutedIconGeometry = Geometry.Parse(
        "M3.63 3.63a.996.996 0 0 0 0 1.41L7.29 8.7 7 9H4c-.55 0-1 .45-1 1v4c0 .55.45 1 1 1h3l3.29 3.29c.63.63 1.71.18 1.71-.71v-4.17l4.18 4.18c-.49.37-1.02.68-1.6.91-.36.15-.58.53-.58.92 0 .72.73 1.18 1.39.91.8-.33 1.55-.77 2.22-1.31l1.34 1.34a.996.996 0 1 0 1.41-1.41L5.05 3.63a.996.996 0 0 0-1.42 0zM19 12c0 .82-.15 1.61-.41 2.34l1.53 1.53c.56-1.17.88-2.48.88-3.87 0-3.83-2.4-7.11-5.78-8.4-.59-.23-1.22.23-1.22.86v.19c0 .38.25.71.61.85C17.18 6.54 19 9.06 19 12zm-8.71-6.29l-.17.17L12 7.76V6.41c0-.89-1.08-1.33-1.71-.7zM16.5 12A4.5 4.5 0 0 0 14 7.97v1.79l2.48 2.48c.01-.08.02-.16.02-.24z");
    private static readonly Geometry FullScreenEnterIconGeometry = Geometry.Parse(
        "M6 14c-.55 0-1 .45-1 1v3c0 .55.45 1 1 1h3c.55 0 1-.45 1-1s-.45-1-1-1H7v-2c0-.55-.45-1-1-1zm0-4c.55 0 1-.45 1-1V7h2c.55 0 1-.45 1-1s-.45-1-1-1H6c-.55 0-1 .45-1 1v3c0 .55.45 1 1 1zm11 7h-2c-.55 0-1 .45-1 1s.45 1 1 1h3c.55 0 1-.45 1-1v-3c0-.55-.45-1-1-1s-1 .45-1 1v2zM14 6c0 .55.45 1 1 1h2v2c0 .55.45 1 1 1s1-.45 1-1V6c0-.55-.45-1-1-1h-3c-.55 0-1 .45-1 1z");
    private static readonly Geometry FullScreenExitIconGeometry = Geometry.Parse(
        "M6 16h2v2c0 .55.45 1 1 1s1-.45 1-1v-3c0-.55-.45-1-1-1H6c-.55 0-1 .45-1 1s.45 1 1 1zm2-8H6c-.55 0-1 .45-1 1s.45 1 1 1h3c.55 0 1-.45 1-1V6c0-.55-.45-1-1-1s-1 .45-1 1v2zm7 11c.55 0 1-.45 1-1v-2h2c.55 0 1-.45 1-1s-.45-1-1-1h-3c-.55 0-1 .45-1 1v3c0 .55.45 1 1 1zm1-11V6c0-.55-.45-1-1-1s-1 .45-1 1v3c0 .55.45 1 1 1h3c.55 0 1-.45 1-1s-.45-1-1-1h-2z");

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

    public static readonly StyledProperty<bool> EnableKeyboardShortcutsProperty =
        AvaloniaProperty.Register<VideoPlayerControl, bool>(nameof(EnableKeyboardShortcuts), true);

    public static readonly StyledProperty<VideoPlayerShortcuts?> ShortcutsProperty =
        AvaloniaProperty.Register<VideoPlayerControl, VideoPlayerShortcuts?>(nameof(Shortcuts));

    public static readonly StyledProperty<TimeSpan> SeekStepProperty =
        AvaloniaProperty.Register<VideoPlayerControl, TimeSpan>(nameof(SeekStep), TimeSpan.FromSeconds(5));

    public static readonly StyledProperty<TimeSpan> LargeSeekStepProperty =
        AvaloniaProperty.Register<VideoPlayerControl, TimeSpan>(nameof(LargeSeekStep), TimeSpan.FromSeconds(10));

    public static readonly StyledProperty<double> VolumeStepProperty =
        AvaloniaProperty.Register<VideoPlayerControl, double>(nameof(VolumeStep), 0.05);

    private readonly DispatcherTimer hideTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer singleClickTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly VideoPlayerActionCommand actionCommand;
    private Panel? surface;
    private VideoView? videoView;
    private Button? centerPlayButton;
    private Control? bufferingIndicator;
    private Control? toolbar;
    private Button? playButton;
    private Button? rewindButton;
    private Button? forwardButton;
    private Button? stopButton;
    private Button? speedButton;
    private Button? loopButton;
    private Button? muteButton;
    private Button? fullScreenButton;
    private LuminaPlaybackSlider? seekSlider;
    private LuminaPlaybackSlider? volumeSlider;
    private TextBlock? positionText;
    private TextBlock? durationText;
    private TextBlock? statusText;
    private Flyout? speedFlyout;

    private bool defaultResourcesAttached;
    private bool updating;
    private bool seeking;
    private bool suppressSeekUntilRelease;
    private bool changingVolume;
    private bool keyboardNavigation;
    private bool speedFlyoutOpen;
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
            CultureInfo.GetCultureInfo("en"),
            priority: 50);
    }

    public VideoPlayerControl()
    {
        actionCommand = new VideoPlayerActionCommand(this);
        hideTimer.Tick += OnHideTimerTick;
        singleClickTimer.Tick += OnSingleClickTimerTick;
    }

    public IVideoPlayer? Player { get => GetValue(PlayerProperty); set => SetValue(PlayerProperty, value); }

    /// <summary>The host updates this after changing its fullscreen state.</summary>
    public bool IsFullScreen { get => GetValue(IsFullScreenProperty); set => SetValue(IsFullScreenProperty, value); }

    public Stretch Stretch { get => GetValue(StretchProperty); set => SetValue(StretchProperty, value); }

    public bool AutoDisposePlayer { get => GetValue(AutoDisposePlayerProperty); set => SetValue(AutoDisposePlayerProperty, value); }

    public LuminaBackdropBlurMode BackdropBlurMode { get => GetValue(BackdropBlurModeProperty); set => SetValue(BackdropBlurModeProperty, value); }

    public bool AutoHideControls { get => GetValue(AutoHideControlsProperty); set => SetValue(AutoHideControlsProperty, value); }

    public TimeSpan ControlsHideDelay { get => GetValue(ControlsHideDelayProperty); set => SetValue(ControlsHideDelayProperty, value); }

    /// <summary>Master switch for keyboard shortcuts handled by this control. Set to <see langword="false"/> to disable all built-in and custom shortcuts at once.</summary>
    public bool EnableKeyboardShortcuts { get => GetValue(EnableKeyboardShortcutsProperty); set => SetValue(EnableKeyboardShortcutsProperty, value); }

    /// <summary>Custom keyboard shortcut map. When <see langword="null"/>, built-in default shortcuts are used.</summary>
    public VideoPlayerShortcuts? Shortcuts { get => GetValue(ShortcutsProperty); set => SetValue(ShortcutsProperty, value); }

    /// <summary>Seek delta used by <see cref="VideoPlayerAction.SeekBackward"/> and <see cref="VideoPlayerAction.SeekForward"/>.</summary>
    public TimeSpan SeekStep { get => GetValue(SeekStepProperty); set => SetValue(SeekStepProperty, value); }

    /// <summary>Seek delta used by <see cref="VideoPlayerAction.SeekBackwardLarge"/> and <see cref="VideoPlayerAction.SeekForwardLarge"/>.</summary>
    public TimeSpan LargeSeekStep { get => GetValue(LargeSeekStepProperty); set => SetValue(LargeSeekStepProperty, value); }

    /// <summary>Volume delta (0..1) used by <see cref="VideoPlayerAction.VolumeUp"/> and <see cref="VideoPlayerAction.VolumeDown"/>.</summary>
    public double VolumeStep { get => GetValue(VolumeStepProperty); set => SetValue(VolumeStepProperty, value); }

    /// <summary>
    /// Command that executes a <see cref="VideoPlayerAction"/> passed as its parameter, allowing external
    /// <see cref="LuminaShortcut"/> or window-level <see cref="KeyBinding"/> bindings to control the player.
    /// </summary>
    public ICommand ActionCommand => actionCommand;

    /// <summary>Requests a fullscreen toggle; the host controls the window and updates <see cref="IsFullScreen"/>.</summary>
    public event EventHandler? FullScreenRequested
    {
        add
        {
            fullScreenRequested += value;
            if (fullScreenButton is not null) fullScreenButton.IsEnabled = fullScreenRequested is not null;
            actionCommand.RaiseCanExecuteChanged();
        }
        remove
        {
            fullScreenRequested -= value;
            if (fullScreenButton is not null) fullScreenButton.IsEnabled = fullScreenRequested is not null;
            actionCommand.RaiseCanExecuteChanged();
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
        centerPlayButton = e.NameScope.Find<Button>("PART_CenterPlayButton");
        bufferingIndicator = e.NameScope.Find<Control>("PART_BufferingIndicator");
        toolbar = e.NameScope.Find<Control>("PART_Toolbar");
        statusText = e.NameScope.Find<TextBlock>("PART_StatusText");
        seekSlider = e.NameScope.Find<LuminaPlaybackSlider>("PART_SeekSlider");
        playButton = e.NameScope.Find<Button>("PART_PlayPauseButton");
        rewindButton = e.NameScope.Find<Button>("PART_RewindButton");
        forwardButton = e.NameScope.Find<Button>("PART_ForwardButton");
        stopButton = e.NameScope.Find<Button>("PART_StopButton");
        positionText = e.NameScope.Find<TextBlock>("PART_PositionText");
        durationText = e.NameScope.Find<TextBlock>("PART_DurationText");
        speedButton = e.NameScope.Find<Button>("PART_SpeedButton");
        loopButton = e.NameScope.Find<Button>("PART_LoopButton");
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

        if (centerPlayButton is not null) centerPlayButton.Click += OnPlayPauseClick;
        if (playButton is not null) playButton.Click += OnPlayPauseClick;
        if (rewindButton is not null) rewindButton.Click += OnRewindClick;
        if (forwardButton is not null) forwardButton.Click += OnForwardClick;
        if (stopButton is not null) stopButton.Click += OnStopClick;
        if (speedButton is not null) speedButton.Click += OnSpeedClick;
        if (loopButton is not null) loopButton.Click += OnLoopClick;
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
            singleClickTimer.Stop();
            speedFlyout?.Hide();
            speedFlyoutOpen = false;
            Exception? disposeError = null;
            if (change.OldValue is IVideoPlayer old)
            {
                UnsubscribePlayer(old);
                if (videoView is not null && ReferenceEquals(videoView.Player, old))
                    videoView.Player = null;
                if (AutoDisposePlayer)
                {
                    try { old.Dispose(); }
                    catch (Exception ex) { disposeError = ex; }
                }
            }
            seeking = false;
            suppressSeekUntilRelease = false;
            changingVolume = false;
            errorMessage = null;
            lastPositionSeconds = -1;
            lastDurationSeconds = -2;
            if (change.NewValue is IVideoPlayer current)
            {
                SubscribePlayer(current);
                if (videoView is not null)
                    videoView.Player = current;
            }
            RefreshControls();
            RevealControls();
            if (disposeError is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(disposeError).Throw();
        }
        else if (change.Property == IsFullScreenProperty)
        {
            PseudoClasses.Set(":fullscreen", IsFullScreen);
            UpdateFullScreenIcon();
            actionCommand.RaiseCanExecuteChanged();
        }
        else if (change.Property == SeekStepProperty)
        {
            RefreshControls();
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
        ApplyStaticLabelsAndIcons();
        if (Player is { } current)
        {
            SubscribePlayer(current);
            if (videoView is not null && !ReferenceEquals(videoView.Player, current))
                videoView.Player = current;
        }
        RefreshControls();
        RevealControls();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        hideTimer.Stop();
        singleClickTimer.Stop();
        seeking = false;
        suppressSeekUntilRelease = false;
        changingVolume = false;
        keyboardNavigation = false;
        speedFlyout?.Hide();
        speedFlyoutOpen = false;
        LuminaLocalization.LanguageChanged -= OnLanguageChanged;
        if (AutoDisposePlayer)
        {
            SetCurrentValue(PlayerProperty, null);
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
        if (e.Handled || !EnableKeyboardShortcuts) return;
        if (IsTextInputSource(e.Source) && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0)
            return;

        var map = Shortcuts ?? VideoPlayerShortcuts.DefaultInstance;
        if (map.TryMatch(e, CanExecuteAction, out var action) && ExecuteAction(action))
            e.Handled = true;
    }

    public bool CanExecuteAction(VideoPlayerAction action)
    {
        var player = Player;
        return action switch
        {
            VideoPlayerAction.PlayPause => CanTogglePlayPause(player),
            VideoPlayerAction.Stop => IsPlayerReady(player) && player is { CanSeek: true, CanPause: true, Duration.TotalSeconds: > 0 },
            VideoPlayerAction.SeekBackward or VideoPlayerAction.SeekForward or VideoPlayerAction.SeekBackwardLarge or VideoPlayerAction.SeekForwardLarge =>
                IsPlayerReady(player) && player is { CanSeek: true, Duration.TotalSeconds: > 0 },
            VideoPlayerAction.VolumeUp or VideoPlayerAction.VolumeDown or VideoPlayerAction.ToggleMute or VideoPlayerAction.ToggleLoop
                or VideoPlayerAction.DecreaseSpeed or VideoPlayerAction.IncreaseSpeed or VideoPlayerAction.ResetSpeed =>
                player is not null,
            VideoPlayerAction.ToggleFullScreen => fullScreenRequested is not null,
            VideoPlayerAction.ExitFullScreen => IsFullScreen && fullScreenRequested is not null,
            _ => false,
        };
    }

    public bool ExecuteAction(VideoPlayerAction action)
    {
        if (!CanExecuteAction(action)) return false;

        switch (action)
        {
            case VideoPlayerAction.PlayPause:
                TogglePlayPause();
                return true;
            case VideoPlayerAction.Stop:
                Execute(p => p.Stop());
                return true;
            case VideoPlayerAction.SeekBackward:
                SeekBy(-GetEffectiveSeekStep(SeekStep, TimeSpan.FromSeconds(5)));
                return true;
            case VideoPlayerAction.SeekForward:
                SeekBy(GetEffectiveSeekStep(SeekStep, TimeSpan.FromSeconds(5)));
                return true;
            case VideoPlayerAction.SeekBackwardLarge:
                SeekBy(-GetEffectiveSeekStep(LargeSeekStep, TimeSpan.FromSeconds(10)));
                return true;
            case VideoPlayerAction.SeekForwardLarge:
                SeekBy(GetEffectiveSeekStep(LargeSeekStep, TimeSpan.FromSeconds(10)));
                return true;
            case VideoPlayerAction.VolumeUp:
            {
                var step = GetEffectiveVolumeStep();
                Execute(p => p.Volume = Math.Clamp(p.Volume + step, 0, 1), clearError: false);
                return true;
            }
            case VideoPlayerAction.VolumeDown:
            {
                var step = GetEffectiveVolumeStep();
                Execute(p => p.Volume = Math.Clamp(p.Volume - step, 0, 1), clearError: false);
                return true;
            }
            case VideoPlayerAction.ToggleMute:
                Execute(p => p.IsMuted = !p.IsMuted, clearError: false);
                return true;
            case VideoPlayerAction.ToggleFullScreen:
            case VideoPlayerAction.ExitFullScreen:
                singleClickTimer.Stop();
                fullScreenRequested?.Invoke(this, EventArgs.Empty);
                return true;
            case VideoPlayerAction.ToggleLoop:
                Execute(p => p.IsLooping = !p.IsLooping, clearError: false);
                return true;
            case VideoPlayerAction.DecreaseSpeed:
                Execute(p => p.PlaybackRate = StepSpeed(p.PlaybackRate, -1), clearError: false);
                return true;
            case VideoPlayerAction.IncreaseSpeed:
                Execute(p => p.PlaybackRate = StepSpeed(p.PlaybackRate, 1), clearError: false);
                return true;
            case VideoPlayerAction.ResetSpeed:
                Execute(p => p.PlaybackRate = 1.0, clearError: false);
                return true;
            default:
                return false;
        }
    }

    private bool IsTextInputSource(object? source)
    {
        for (var current = source as Visual; current is not null && !ReferenceEquals(current, this); current = current.GetVisualParent())
        {
            if (current is TextBox)
                return true;
        }
        return false;
    }

    private static TimeSpan GetEffectiveSeekStep(TimeSpan configured, TimeSpan fallback) =>
        configured > TimeSpan.Zero ? configured : fallback;

    private double GetEffectiveVolumeStep()
    {
        var step = VolumeStep;
        return double.IsFinite(step) && step > 0 ? Math.Clamp(step, 0.001, 1.0) : 0.05;
    }

    private static double StepSpeed(double currentRate, int direction)
    {
        if (direction > 0)
        {
            for (int i = 0; i < PlaybackSpeedOptions.Length; i++)
            {
                if (PlaybackSpeedOptions[i] > currentRate + 0.001)
                    return PlaybackSpeedOptions[i];
            }
            return PlaybackSpeedOptions[^1];
        }

        for (int i = PlaybackSpeedOptions.Length - 1; i >= 0; i--)
        {
            if (PlaybackSpeedOptions[i] < currentRate - 0.001)
                return PlaybackSpeedOptions[i];
        }
        return PlaybackSpeedOptions[0];
    }

    private void EnsureDefaultThemeResources()
    {
        if (defaultResourcesAttached || Theme is not null)
            return;

        if (this.TryFindResource(typeof(VideoPlayerControl), ActualThemeVariant, out _))
            return;

        var defaultTheme = new LuminaVideoTheme();
        Resources.MergedDictionaries.Add(defaultTheme.Resources);
        if (defaultTheme.Resources.TryGetResource(typeof(VideoPlayerControl), ActualThemeVariant, out var themeObj) && themeObj is ControlTheme controlTheme)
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
        if (centerPlayButton is not null) { centerPlayButton.Click -= OnPlayPauseClick; centerPlayButton = null; }
        bufferingIndicator = null;
        if (playButton is not null) { playButton.Click -= OnPlayPauseClick; playButton = null; }
        if (rewindButton is not null) { rewindButton.Click -= OnRewindClick; rewindButton = null; }
        if (forwardButton is not null) { forwardButton.Click -= OnForwardClick; forwardButton = null; }
        if (stopButton is not null) { stopButton.Click -= OnStopClick; stopButton = null; }
        if (speedButton is not null) { speedButton.Click -= OnSpeedClick; speedButton = null; }
        if (loopButton is not null) { loopButton.Click -= OnLoopClick; loopButton = null; }
        if (muteButton is not null) { muteButton.Click -= OnMuteClick; muteButton = null; }
        if (fullScreenButton is not null) { fullScreenButton.Click -= OnFullScreenClick; fullScreenButton = null; }
        if (speedFlyout is not null)
        {
            speedFlyout.Hide();
            speedFlyout.Opened -= OnSpeedFlyoutOpened;
            speedFlyout.Closed -= OnSpeedFlyoutClosed;
            speedFlyout = null;
        }
        speedFlyoutOpen = false;
        seeking = false;
        suppressSeekUntilRelease = false;
        changingVolume = false;
        keyboardNavigation = false;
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
        if (rewindButton is not null)
            SetIcon(rewindButton, Rewind10IconGeometry, 17, 17, default, Loc("Video.Rewind10", "Rewind 10 seconds"));
        if (forwardButton is not null)
            SetIcon(forwardButton, Forward10IconGeometry, 17, 17, default, Loc("Video.Forward10", "Forward 10 seconds"));
        if (stopButton is not null)
            SetIcon(stopButton, StopIconGeometry, 12, 12, default, Loc("Video.Stop", "Stop"));
        if (speedButton is not null)
        {
            var speedLabel = Loc("Video.Speed", "Playback speed");
            ToolTip.SetTip(speedButton, speedLabel);
            AutomationProperties.SetName(speedButton, speedLabel);
        }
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

    private void OnPlayPauseClick(object? sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, centerPlayButton))
            Focus();
        TogglePlayPause();
    }
    private void OnRewindClick(object? sender, RoutedEventArgs e) { singleClickTimer.Stop(); SeekBy(TimeSpan.FromSeconds(-10)); }
    private void OnForwardClick(object? sender, RoutedEventArgs e) { singleClickTimer.Stop(); SeekBy(TimeSpan.FromSeconds(10)); }
    private void OnStopClick(object? sender, RoutedEventArgs e)
    {
        singleClickTimer.Stop();
        Execute(p => p.Stop());
    }
    private void OnLoopClick(object? sender, RoutedEventArgs e) { singleClickTimer.Stop(); Execute(p => p.IsLooping = !p.IsLooping, clearError: false); }
    private void OnMuteClick(object? sender, RoutedEventArgs e) { singleClickTimer.Stop(); Execute(p => p.IsMuted = !p.IsMuted, clearError: false); }
    private void OnFullScreenClick(object? sender, RoutedEventArgs e)
    {
        singleClickTimer.Stop();
        fullScreenRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnSpeedClick(object? sender, RoutedEventArgs e)
    {
        singleClickTimer.Stop();
        if (speedButton is null || Player is null) return;
        speedFlyout ??= CreateSpeedFlyout();
        PopulateSpeedFlyout(speedFlyout);
        speedFlyout.ShowAt(speedButton);
    }

    private Flyout CreateSpeedFlyout()
    {
        ControlTheme presenterTheme;
        if (this.TryFindResource("LuminaVideoSpeedFlyoutPresenterTheme", ThemeVariant.Dark, out var themeObj) &&
            themeObj is ControlTheme foundTheme)
        {
            presenterTheme = foundTheme;
        }
        else
        {
            presenterTheme = new ControlTheme(typeof(FlyoutPresenter));
            presenterTheme.Setters.Add(new Setter(BackgroundProperty, Brushes.Transparent));
            presenterTheme.Setters.Add(new Setter(BorderBrushProperty, Brushes.Transparent));
            presenterTheme.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0)));
            presenterTheme.Setters.Add(new Setter(PaddingProperty, new Thickness(0)));
            presenterTheme.Setters.Add(new Setter(MinWidthProperty, 0.0));
            presenterTheme.Setters.Add(new Setter(MinHeightProperty, 0.0));
            presenterTheme.Setters.Add(new Setter(TemplateProperty, new FuncControlTemplate<FlyoutPresenter>((presenter, _) =>
                new ContentPresenter
                {
                    Name = "PART_ContentPresenter",
                    [!ContentPresenter.ContentProperty] = presenter[!ContentControl.ContentProperty],
                    [!ContentPresenter.ContentTemplateProperty] = presenter[!ContentControl.ContentTemplateProperty],
                })));
        }

        var flyout = new Flyout
        {
            Placement = PlacementMode.Top,
            ShowMode = FlyoutShowMode.Transient,
            FlyoutPresenterTheme = presenterTheme,
        };
        flyout.Opened += OnSpeedFlyoutOpened;
        flyout.Closed += OnSpeedFlyoutClosed;
        return flyout;
    }

    private void PopulateSpeedFlyout(Flyout flyout)
    {
        var currentRate = Player?.PlaybackRate ?? 1.0;
        ControlTheme? optionTheme = this.TryFindResource("LuminaVideoSpeedOptionButtonTheme", ThemeVariant.Dark, out var btnThemeObj) &&
                                    btnThemeObj is ControlTheme foundBtnTheme
            ? foundBtnTheme
            : null;
        var panel = new StackPanel { Spacing = 2, MinWidth = 76 };
        foreach (var rate in PlaybackSpeedOptions)
        {
            var selected = Math.Abs(currentRate - rate) < 0.01;
            var optionButton = new Button
            {
                Content = FormatSpeed(rate),
                Theme = optionTheme,
            };
            if (optionTheme is not null)
            {
                optionButton.Classes.Set("active", selected);
            }
            else
            {
                optionButton.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
                optionButton.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center;
                optionButton.Height = 28;
                optionButton.Padding = new Thickness(12, 0);
                optionButton.CornerRadius = new CornerRadius(7);
                optionButton.FontSize = 12;
                optionButton.FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal;
                optionButton.Foreground = Brushes.White;
                optionButton.Background = selected
                    ? new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF))
                    : Brushes.Transparent;
                optionButton.BorderThickness = default;
                optionButton.Cursor = new Cursor(StandardCursorType.Hand);
            }
            optionButton.Click += (_, _) =>
            {
                Execute(p => p.PlaybackRate = rate, clearError: false);
                flyout.Hide();
            };
            panel.Children.Add(optionButton);
        }

        flyout.Content = new ThemeVariantScope
        {
            RequestedThemeVariant = ThemeVariant.Dark,
            Child = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x14, 0x16, 0x1E)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(4),
                Child = panel,
            }
        };
    }

    private void OnSpeedFlyoutOpened(object? sender, EventArgs e)
    {
        speedFlyoutOpen = true;
        hideTimer.Stop();
    }

    private void OnSpeedFlyoutClosed(object? sender, EventArgs e)
    {
        speedFlyoutOpen = false;
        seeking = false;
        suppressSeekUntilRelease = false;
        changingVolume = false;
        keyboardNavigation = toolbar is { IsKeyboardFocusWithin: true };
        ScheduleHide();
    }

    private void OnVideoPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (videoView is null || !e.GetCurrentPoint(videoView).Properties.IsLeftButtonPressed) return;
        Focus();
        if (e.ClickCount >= 2 && fullScreenRequested is not null)
        {
            singleClickTimer.Stop();
            if (e.ClickCount == 2)
                fullScreenRequested.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
        else if (CanTogglePlayPause(Player) && (e.ClickCount == 1 || fullScreenRequested is null))
        {
            if (fullScreenRequested is not null)
            {
                var doubleTapTime = Application.Current?.PlatformSettings?.GetDoubleTapTime(e.Pointer.Type);
                var delay = doubleTapTime is { Ticks: > 0 } dt
                    ? dt
                    : TimeSpan.FromMilliseconds(500);
                // Add one frame of margin so timer jitter cannot fire ahead of a valid OS double-click.
                singleClickTimer.Interval = delay + TimeSpan.FromMilliseconds(16);
                singleClickTimer.Stop();
                singleClickTimer.Start();
            }
            else
            {
                TogglePlayPause();
            }
            e.Handled = true;
        }
    }

    private void OnSingleClickTimerTick(object? sender, EventArgs e)
    {
        singleClickTimer.Stop();
        if (CanTogglePlayPause(Player))
            TogglePlayPause();
    }

    private void OnSurfaceSizeChanged(object? sender, SizeChangedEventArgs e) => ApplyResponsiveVisibility(e.NewSize);

    private void ApplyResponsiveVisibility(Size size)
    {
        if (size.Width <= 0) return;
        bool hideSkip = size.Width < 540;
        bool narrow = size.Width < 440;
        bool compact = size.Width < 340;
        PseudoClasses.Set(":narrow", narrow);
        PseudoClasses.Set(":compact", compact);
        if (rewindButton is not null) rewindButton.IsVisible = !hideSkip;
        if (forwardButton is not null) forwardButton.IsVisible = !hideSkip;
        if (loopButton is not null) loopButton.IsVisible = !narrow;
        if (volumeSlider is not null) volumeSlider.IsVisible = !narrow;
        if (speedButton is not null) speedButton.IsVisible = !compact;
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
        if (!this.IsAttachedToVisualTree()) return;
        if (toolbar is not { IsKeyboardFocusWithin: true })
        {
            keyboardNavigation = false;
            ScheduleHide();
        }
    });

    private void OnSeekPointerPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        singleClickTimer.Stop();
        suppressSeekUntilRelease = false;
        seeking = true;
        RevealControls();
    }

    private void OnSeekPointerReleasedTunnel(object? sender, PointerReleasedEventArgs e) =>
        Dispatcher.UIThread.Post(FinishSeek);

    private void OnSeekPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) => FinishSeek();

    private void OnVolumePointerPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        singleClickTimer.Stop();
        changingVolume = true;
        hideTimer.Stop();
    }

    private void OnVolumePointerReleasedTunnel(object? sender, PointerReleasedEventArgs e) => FinishVolumeChange();
    private void OnVolumePointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) => FinishVolumeChange();

    private void OnSeekPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != RangeBase.ValueProperty || updating || seekSlider is null) return;
        if (suppressSeekUntilRelease) return;
        if (seeking && Player?.Duration is { } total)
            SetPositionText(TimeSpan.FromSeconds(total.TotalSeconds * seekSlider.Value));
        else
            SeekToSlider();
    }

    private void OnVolumePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == RangeBase.ValueProperty && !updating && volumeSlider is not null)
            Execute(p => p.Volume = volumeSlider.Value, clearError: false);
    }

    private void OnHideTimerTick(object? sender, EventArgs e)
    {
        hideTimer.Stop();
        if (AutoHideControls && Player?.State == VideoPlaybackState.Playing && !seeking && !changingVolume && !keyboardNavigation && !speedFlyoutOpen)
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
        if (e.PropertyName == nameof(IVideoPlayer.Source))
        {
            if (seeking)
            {
                seeking = false;
                suppressSeekUntilRelease = true;
            }
        }
        if (e.PropertyName is null or "" or nameof(IVideoPlayer.Source) ||
            (e.PropertyName == nameof(IVideoPlayer.State) && Player?.State != VideoPlaybackState.Failed))
            errorMessage = null;
        if (toolbar is { IsVisible: false } && e.PropertyName is nameof(IVideoPlayer.Position) or nameof(IVideoPlayer.BufferingProgress))
            return;
        if (e.PropertyName == nameof(IVideoPlayer.Position))
        {
            RefreshPosition();
            return;
        }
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

    private void TogglePlayPause()
    {
        singleClickTimer.Stop();
        Execute(p =>
        {
            if (p.State is VideoPlaybackState.Playing or VideoPlaybackState.Opening)
            {
                if (p.CanPause) p.Pause();
            }
            else
            {
                p.Play();
            }
        });
    }

    private void SeekBy(TimeSpan delta)
    {
        if (!IsPlayerReady(Player) || Player is not { CanSeek: true, Duration: { TotalSeconds: > 0 } total }) return;
        var target = Player.Position + delta;
        if (target < TimeSpan.Zero) target = TimeSpan.Zero;
        else if (target > total) target = total;
        Execute(p => p.Seek(target));
    }

    private void Execute(Action<IVideoPlayer> action, bool clearError = true)
    {
        if (Player is not { } player) return;
        try
        {
            if (clearError) errorMessage = null;
            action(player);
            RefreshControls();
        }
        catch (Exception ex)
        {
            var code = ex switch
            {
                FileNotFoundException => VideoErrorCode.SourceNotFound,
                ArgumentException => VideoErrorCode.InvalidSource,
                _ => VideoErrorCode.Unknown,
            };
            ReportError(new VideoErrorEventArgs(ex.Message, ex, code));
        }
        RevealControls();
    }

    private void FinishSeek()
    {
        suppressSeekUntilRelease = false;
        if (!seeking || !this.IsAttachedToVisualTree()) return;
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
        if (seekSlider is not null && IsPlayerReady(Player) && Player is { CanSeek: true, Duration: { TotalSeconds: > 0 } total })
            Execute(p => p.Seek(TimeSpan.FromSeconds(total.TotalSeconds * seekSlider.Value)));
    }

    private static bool IsPlayerReady(IVideoPlayer? player) =>
        player?.State is VideoPlaybackState.Playing or VideoPlaybackState.Paused or VideoPlaybackState.Stopped or VideoPlaybackState.Ended;

    private static bool CanTogglePlayPause(IVideoPlayer? player) =>
        player?.State switch
        {
            VideoPlaybackState.Playing => player.CanPause,
            VideoPlaybackState.Opening => player.CanPause && player.CanPauseWhileOpening,
            _ => IsPlayerReady(player)
        };

    private void RefreshControls()
    {
        var player = Player;
        var state = player?.State ?? VideoPlaybackState.Empty;
        var ready = IsPlayerReady(player);

        PseudoClasses.Set(":playing", state == VideoPlaybackState.Playing);
        PseudoClasses.Set(":paused", state == VideoPlaybackState.Paused);
        PseudoClasses.Set(":ended", state == VideoPlaybackState.Ended);
        PseudoClasses.Set(":opening", state == VideoPlaybackState.Opening);
        PseudoClasses.Set(":muted", player?.IsMuted == true);
        PseudoClasses.Set(":looping", player?.IsLooping == true);
        PseudoClasses.Set(":fullscreen", IsFullScreen);

        var canSeekNow = ready && player is { CanSeek: true, Duration.TotalSeconds: > 0 };

        if (centerPlayButton is not null)
        {
            var showCenter = state is VideoPlaybackState.Paused or VideoPlaybackState.Stopped or VideoPlaybackState.Ended;
            centerPlayButton.IsVisible = showCenter;
            if (showCenter)
            {
                var isEnded = state == VideoPlaybackState.Ended;
                SetIcon(centerPlayButton,
                    isEnded ? ReplayIconGeometry : PlayIconGeometry,
                    isEnded ? 24 : 23,
                    24,
                    isEnded ? default : new Thickness(3, 0, 0, 0),
                    isEnded ? Loc("Video.Replay", "Replay") : Loc("Video.Play", "Play"));
            }
        }

        if (bufferingIndicator is not null)
            bufferingIndicator.IsVisible = state == VideoPlaybackState.Opening && player is not null;

        if (playButton is not null)
        {
            var isPlaying = state == VideoPlaybackState.Playing ||
                (state == VideoPlaybackState.Opening && player?.CanPauseWhileOpening == true);
            playButton.IsEnabled = CanTogglePlayPause(player);
            SetIcon(playButton,
                isPlaying ? PauseIconGeometry : PlayIconGeometry,
                isPlaying ? 14 : 15,
                16,
                isPlaying ? default : new Thickness(2, 0, 0, 0),
                isPlaying ? Loc("Video.Pause", "Pause") : Loc("Video.Play", "Play"));
        }

        if (rewindButton is not null)
            rewindButton.IsEnabled = canSeekNow;

        if (forwardButton is not null)
            forwardButton.IsEnabled = canSeekNow;

        if (stopButton is not null)
            stopButton.IsEnabled = ready;

        if (speedButton is not null)
        {
            speedButton.IsEnabled = player is not null;
            speedButton.Content = FormatSpeed(player?.PlaybackRate ?? 1.0);
        }

        if (loopButton is not null)
        {
            loopButton.IsEnabled = player is not null;
            var looping = player?.IsLooping == true;
            loopButton.Classes.Set("active", looping);
            SetIcon(loopButton,
                LoopIconGeometry,
                16,
                16,
                default,
                looping ? Loc("Video.LoopOn", "Loop: On") : Loc("Video.LoopOff", "Loop: Off"));
        }

        if (muteButton is not null)
        {
            muteButton.IsEnabled = player is not null;
            var isMuted = player?.IsMuted == true || (player?.Volume ?? 1) <= 0.001;
            var vol = player?.Volume ?? 1;
            var volGeometry = isMuted
                ? VolumeMutedIconGeometry
                : vol < 0.5 ? VolumeLowIconGeometry : VolumeHighIconGeometry;
            var volWidth = isMuted ? 17 : vol < 0.5 ? 14 : 17;
            var volHeight = isMuted ? 17 : 15;
            SetIcon(muteButton,
                volGeometry,
                volWidth,
                volHeight,
                default,
                player?.IsMuted == true ? Loc("Video.Unmute", "Unmute") : Loc("Video.Mute", "Mute"));
        }

        UpdateFullScreenIcon();
        if (fullScreenButton is not null)
            fullScreenButton.IsEnabled = fullScreenRequested is not null;

        if (seekSlider is not null)
            seekSlider.IsEnabled = canSeekNow;

        if (volumeSlider is not null)
            volumeSlider.IsEnabled = player is not null;

        SetDurationText(player?.Duration);

        if (statusText is not null)
        {
            if (errorMessage is not null)
                statusText.Text = FormatLoc("Video.Error", "Error: {0}", errorMessage);
            else if (state == VideoPlaybackState.Failed)
                statusText.Text = FormatLoc("Video.Error", "Error: {0}", Loc("Video.PlaybackFailed", "Playback failed."));
            else
                statusText.Text = state == VideoPlaybackState.Opening && player is not null && bufferingIndicator is null
                    ? FormatLoc("Video.Loading", "Loading... {0}", player.BufferingProgress.ToString("P0"))
                    : string.Empty;
            statusText.IsVisible = !string.IsNullOrEmpty(statusText.Text);
        }

        updating = true;
        try
        {
            if (seekSlider is not null)
            {
                var seekStepSeconds = GetEffectiveSeekStep(SeekStep, TimeSpan.FromSeconds(5)).TotalSeconds;
                seekSlider.Step = player?.Duration is { TotalSeconds: > 0 } stepDuration
                    ? Math.Clamp(seekStepSeconds / stepDuration.TotalSeconds, 0.0005, 0.1)
                    : 0.01;
                seekSlider.BufferedValue = Math.Clamp(player?.BufferingProgress ?? 0, 0, 1);
            }
            if (volumeSlider is not null)
                volumeSlider.Value = player?.Volume ?? 1;
        }
        finally { updating = false; }

        RefreshPosition();
        actionCommand.RaiseCanExecuteChanged();
    }

    private void RefreshPosition()
    {
        var player = Player;
        SetPositionText(seeking && seekSlider is not null && player?.Duration is { } previewDuration
            ? TimeSpan.FromSeconds(previewDuration.TotalSeconds * seekSlider.Value)
            : player?.Position ?? TimeSpan.Zero);
        if (seeking || seekSlider is null) return;

        updating = true;
        try
        {
            seekSlider.Value = player?.Duration is { TotalSeconds: > 0 } d
                ? Math.Clamp(player.Position.TotalSeconds / d.TotalSeconds, 0, 1) : 0;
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

    private static string FormatTime(TimeSpan value)
    {
        if (value < TimeSpan.Zero) value = TimeSpan.Zero;
        return value.TotalHours >= 1
            ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}"
            : $"{value.Minutes:00}:{value.Seconds:00}";
    }

    private static string FormatSpeed(double rate) =>
        Math.Abs(rate - Math.Round(rate)) < 0.01
            ? $"{Math.Round(rate):0}x"
            : $"{rate:0.##}x";

    private static string Loc(string key, string fallback) =>
        LuminaLocalization.TryGet(key, out var value) ? value : fallback;

    private static string FormatLoc(string key, string fallbackFormat, object arg) =>
        string.Format(LuminaLocalization.CurrentCulture, Loc(key, fallbackFormat), arg);

    private static void SetIcon(Button button, Geometry geometry, double width, double height, Thickness margin, string label)
    {
        if (button.Content is PathIcon existing && ReferenceEquals(existing.Data, geometry))
        {
            if (ToolTip.GetTip(button) as string != label)
            {
                ToolTip.SetTip(button, label);
                AutomationProperties.SetName(button, label);
            }
            return;
        }

        var icon = new PathIcon
        {
            Data = geometry,
            Width = width,
            Height = height,
            Margin = margin,
        };
        icon[!TemplatedControl.ForegroundProperty] = button[!TemplatedControl.ForegroundProperty];
        button.Content = icon;
        ToolTip.SetTip(button, label);
        AutomationProperties.SetName(button, label);
    }

    private void UpdateFullScreenIcon()
    {
        if (fullScreenButton is null) return;
        SetIcon(fullScreenButton,
            IsFullScreen ? FullScreenExitIconGeometry : FullScreenEnterIconGeometry,
            15,
            15,
            default,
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
        if (this.IsAttachedToVisualTree() && AutoHideControls && Player?.State == VideoPlaybackState.Playing && !seeking && !changingVolume && !keyboardNavigation && !speedFlyoutOpen)
            hideTimer.Start();
    }

    private sealed class VideoPlayerActionCommand(VideoPlayerControl owner) : ICommand
    {
        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter) =>
            TryGetAction(parameter, out var action) && owner.CanExecuteAction(action);

        public void Execute(object? parameter)
        {
            if (TryGetAction(parameter, out var action))
                owner.ExecuteAction(action);
        }

        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);

        private static bool TryGetAction(object? parameter, out VideoPlayerAction action)
        {
            if (parameter is VideoPlayerAction typed)
            {
                action = typed;
                return true;
            }

            if (parameter is string text && Enum.TryParse(text, ignoreCase: true, out action))
                return true;

            action = default;
            return false;
        }
    }
}
