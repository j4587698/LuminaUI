using Avalonia.Input;

namespace LuminaUI.Video;

/// <summary>
/// Built-in playback and viewport actions that can be triggered by keyboard shortcuts or commands on <see cref="VideoPlayerControl"/>.
/// </summary>
public enum VideoPlayerAction
{
    PlayPause,
    Stop,
    SeekBackward,
    SeekForward,
    SeekBackwardLarge,
    SeekForwardLarge,
    VolumeUp,
    VolumeDown,
    ToggleMute,
    ToggleFullScreen,
    ExitFullScreen,
    ToggleLoop,
    DecreaseSpeed,
    IncreaseSpeed,
    ResetSpeed,
}

/// <summary>
/// Associates an additional <see cref="KeyGesture"/> with a <see cref="VideoPlayerAction"/>.
/// </summary>
public sealed class VideoPlayerShortcutBinding
{
    public VideoPlayerShortcutBinding()
    {
    }

    public VideoPlayerShortcutBinding(KeyGesture gesture, VideoPlayerAction action)
    {
        ArgumentNullException.ThrowIfNull(gesture);
        Gesture = gesture;
        Action = action;
    }

    public KeyGesture? Gesture { get; set; }

    public VideoPlayerAction Action { get; set; }
}

/// <summary>
/// Configurable keyboard shortcut map for <see cref="VideoPlayerControl"/>.
/// A new instance starts with common player defaults; set any property to <see langword="null"/> to disable that shortcut,
/// use <see cref="CreateEmpty"/> to start from a blank map, or set <see cref="VideoPlayerControl.EnableKeyboardShortcuts"/>
/// to <see langword="false"/> to turn off all keyboard shortcuts at once.
/// </summary>
public sealed class VideoPlayerShortcuts
{
    internal static readonly VideoPlayerShortcuts DefaultInstance = new();

    public KeyGesture? PlayPause { get; set; } = new(Key.Space);

    public KeyGesture? Stop { get; set; } = new(Key.S);

    public KeyGesture? SeekBackward { get; set; } = new(Key.Left);

    public KeyGesture? SeekForward { get; set; } = new(Key.Right);

    public KeyGesture? SeekBackwardLarge { get; set; } = new(Key.Left, KeyModifiers.Shift);

    public KeyGesture? SeekForwardLarge { get; set; } = new(Key.Right, KeyModifiers.Shift);

    public KeyGesture? VolumeUp { get; set; } = new(Key.Up);

    public KeyGesture? VolumeDown { get; set; } = new(Key.Down);

    public KeyGesture? ToggleMute { get; set; } = new(Key.M);

    public KeyGesture? ToggleFullScreen { get; set; } = new(Key.F);

    public KeyGesture? ExitFullScreen { get; set; } = new(Key.Escape);

    public KeyGesture? ToggleLoop { get; set; } = new(Key.L);

    public KeyGesture? DecreaseSpeed { get; set; } = new(Key.OemOpenBrackets);

    public KeyGesture? IncreaseSpeed { get; set; } = new(Key.OemCloseBrackets);

    public KeyGesture? ResetSpeed { get; set; } = new(Key.Back);

    /// <summary>
    /// Optional extra gesture-to-action bindings checked before the named shortcut slots,
    /// useful for binding multiple keys to the same action (such as <c>K</c> for play/pause or <c>F11</c> for fullscreen).
    /// </summary>
    public IList<VideoPlayerShortcutBinding> AdditionalBindings { get; } = new List<VideoPlayerShortcutBinding>();

    public static VideoPlayerShortcuts CreateDefault() => new();

    public static VideoPlayerShortcuts CreateEmpty()
    {
        var empty = new VideoPlayerShortcuts();
        empty.Clear();
        return empty;
    }

    public void Clear()
    {
        PlayPause = null;
        Stop = null;
        SeekBackward = null;
        SeekForward = null;
        SeekBackwardLarge = null;
        SeekForwardLarge = null;
        VolumeUp = null;
        VolumeDown = null;
        ToggleMute = null;
        ToggleFullScreen = null;
        ExitFullScreen = null;
        ToggleLoop = null;
        DecreaseSpeed = null;
        IncreaseSpeed = null;
        ResetSpeed = null;
        AdditionalBindings.Clear();
    }

    public void ResetToDefaults()
    {
        PlayPause = new(Key.Space);
        Stop = new(Key.S);
        SeekBackward = new(Key.Left);
        SeekForward = new(Key.Right);
        SeekBackwardLarge = new(Key.Left, KeyModifiers.Shift);
        SeekForwardLarge = new(Key.Right, KeyModifiers.Shift);
        VolumeUp = new(Key.Up);
        VolumeDown = new(Key.Down);
        ToggleMute = new(Key.M);
        ToggleFullScreen = new(Key.F);
        ExitFullScreen = new(Key.Escape);
        ToggleLoop = new(Key.L);
        DecreaseSpeed = new(Key.OemOpenBrackets);
        IncreaseSpeed = new(Key.OemCloseBrackets);
        ResetSpeed = new(Key.Back);
        AdditionalBindings.Clear();
    }

    public KeyGesture? GetGesture(VideoPlayerAction action) => action switch
    {
        VideoPlayerAction.PlayPause => PlayPause,
        VideoPlayerAction.Stop => Stop,
        VideoPlayerAction.SeekBackward => SeekBackward,
        VideoPlayerAction.SeekForward => SeekForward,
        VideoPlayerAction.SeekBackwardLarge => SeekBackwardLarge,
        VideoPlayerAction.SeekForwardLarge => SeekForwardLarge,
        VideoPlayerAction.VolumeUp => VolumeUp,
        VideoPlayerAction.VolumeDown => VolumeDown,
        VideoPlayerAction.ToggleMute => ToggleMute,
        VideoPlayerAction.ToggleFullScreen => ToggleFullScreen,
        VideoPlayerAction.ExitFullScreen => ExitFullScreen,
        VideoPlayerAction.ToggleLoop => ToggleLoop,
        VideoPlayerAction.DecreaseSpeed => DecreaseSpeed,
        VideoPlayerAction.IncreaseSpeed => IncreaseSpeed,
        VideoPlayerAction.ResetSpeed => ResetSpeed,
        _ => null,
    };

    public void SetGesture(VideoPlayerAction action, KeyGesture? gesture)
    {
        switch (action)
        {
            case VideoPlayerAction.PlayPause: PlayPause = gesture; break;
            case VideoPlayerAction.Stop: Stop = gesture; break;
            case VideoPlayerAction.SeekBackward: SeekBackward = gesture; break;
            case VideoPlayerAction.SeekForward: SeekForward = gesture; break;
            case VideoPlayerAction.SeekBackwardLarge: SeekBackwardLarge = gesture; break;
            case VideoPlayerAction.SeekForwardLarge: SeekForwardLarge = gesture; break;
            case VideoPlayerAction.VolumeUp: VolumeUp = gesture; break;
            case VideoPlayerAction.VolumeDown: VolumeDown = gesture; break;
            case VideoPlayerAction.ToggleMute: ToggleMute = gesture; break;
            case VideoPlayerAction.ToggleFullScreen: ToggleFullScreen = gesture; break;
            case VideoPlayerAction.ExitFullScreen: ExitFullScreen = gesture; break;
            case VideoPlayerAction.ToggleLoop: ToggleLoop = gesture; break;
            case VideoPlayerAction.DecreaseSpeed: DecreaseSpeed = gesture; break;
            case VideoPlayerAction.IncreaseSpeed: IncreaseSpeed = gesture; break;
            case VideoPlayerAction.ResetSpeed: ResetSpeed = gesture; break;
            default: throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    public bool TryMatch(KeyEventArgs e, out VideoPlayerAction action)
    {
        ArgumentNullException.ThrowIfNull(e);
        return TryMatch(e, static _ => true, out action);
    }

    internal bool TryMatch(KeyEventArgs e, Func<VideoPlayerAction, bool> predicate, out VideoPlayerAction action)
    {
        for (int i = 0; i < AdditionalBindings.Count; i++)
        {
            var binding = AdditionalBindings[i];
            if (binding?.Gesture is { } gesture && gesture.Matches(e) && predicate(binding.Action))
            {
                action = binding.Action;
                return true;
            }
        }

        if (Matches(PlayPause, e) && predicate(VideoPlayerAction.PlayPause)) { action = VideoPlayerAction.PlayPause; return true; }
        if (Matches(Stop, e) && predicate(VideoPlayerAction.Stop)) { action = VideoPlayerAction.Stop; return true; }
        if (Matches(SeekBackwardLarge, e) && predicate(VideoPlayerAction.SeekBackwardLarge)) { action = VideoPlayerAction.SeekBackwardLarge; return true; }
        if (Matches(SeekForwardLarge, e) && predicate(VideoPlayerAction.SeekForwardLarge)) { action = VideoPlayerAction.SeekForwardLarge; return true; }
        if (Matches(SeekBackward, e) && predicate(VideoPlayerAction.SeekBackward)) { action = VideoPlayerAction.SeekBackward; return true; }
        if (Matches(SeekForward, e) && predicate(VideoPlayerAction.SeekForward)) { action = VideoPlayerAction.SeekForward; return true; }
        if (Matches(VolumeUp, e) && predicate(VideoPlayerAction.VolumeUp)) { action = VideoPlayerAction.VolumeUp; return true; }
        if (Matches(VolumeDown, e) && predicate(VideoPlayerAction.VolumeDown)) { action = VideoPlayerAction.VolumeDown; return true; }
        if (Matches(ToggleMute, e) && predicate(VideoPlayerAction.ToggleMute)) { action = VideoPlayerAction.ToggleMute; return true; }
        if (Matches(ExitFullScreen, e) && predicate(VideoPlayerAction.ExitFullScreen)) { action = VideoPlayerAction.ExitFullScreen; return true; }
        if (Matches(ToggleFullScreen, e) && predicate(VideoPlayerAction.ToggleFullScreen)) { action = VideoPlayerAction.ToggleFullScreen; return true; }
        if (Matches(ToggleLoop, e) && predicate(VideoPlayerAction.ToggleLoop)) { action = VideoPlayerAction.ToggleLoop; return true; }
        if (Matches(DecreaseSpeed, e) && predicate(VideoPlayerAction.DecreaseSpeed)) { action = VideoPlayerAction.DecreaseSpeed; return true; }
        if (Matches(IncreaseSpeed, e) && predicate(VideoPlayerAction.IncreaseSpeed)) { action = VideoPlayerAction.IncreaseSpeed; return true; }
        if (Matches(ResetSpeed, e) && predicate(VideoPlayerAction.ResetSpeed)) { action = VideoPlayerAction.ResetSpeed; return true; }

        action = default;
        return false;
    }

    private static bool Matches(KeyGesture? gesture, KeyEventArgs e) => gesture is not null && gesture.Matches(e);
}
