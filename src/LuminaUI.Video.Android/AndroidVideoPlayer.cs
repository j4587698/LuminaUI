using System.ComponentModel;
using System.Runtime.CompilerServices;
using Android.Views;
using AndroidX.Media3.Common;
using AndroidX.Media3.ExoPlayer;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace LuminaUI.Video.Android;

/// <summary>ExoPlayer backend. All members must be used on the Avalonia UI thread.</summary>
public sealed class AndroidVideoPlayer : IVideoPlayer, IVisualVideoPlayer
{
    private const int ExoStateBuffering = 2;
    private const int ExoStateReady = 3;
    private const int ExoStateEnded = 4;
    private const int ExoRepeatModeOff = 0;
    private const int ExoRepeatModeOne = 1;
    private readonly IExoPlayer player;
    private readonly PlayerListener playerListener;
    private readonly DispatcherTimer timer;
    private readonly AndroidVisualSessionGate<AndroidVideoVisual> visualGate = new();
    private Uri? source;
    private VideoPlaybackState state;
    private TimeSpan position;
    private TimeSpan? duration;
    private double buffering, volume = 1, playbackRate = 1.0;
    private bool muted, isLooping, disposed, opened, stopped, ended, pauseRequested;
    private string renderingMode = "OpenGL ES (initializing)";
    private DateTimeOffset surfaceDeadline;
    private bool surfaceTimeoutArmed;
    private Exception? surfaceError;

    public AndroidVideoPlayer()
    {
        Dispatcher.UIThread.VerifyAccess();
        player = new ExoPlayerBuilder(global::Android.App.Application.Context).Build()
            ?? throw new InvalidOperationException("Could not create ExoPlayer.");
        player.SetAudioAttributes(AndroidX.Media3.Common.AudioAttributes.Default, true);
        player.SetHandleAudioBecomingNoisy(true);
        playerListener = new PlayerListener(this);
        player.AddListener(playerListener);
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += Tick;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? FrameChanged { add { } remove { } }
    public event EventHandler? Opened;
    public event EventHandler? Ended;
    public event EventHandler<VideoErrorEventArgs>? Error;

    public Uri? Source
    {
        get => source;
        set
        {
            Verify();
            if (Equals(source, value) && state != VideoPlaybackState.Failed) return;
            player.PlayWhenReady = false;
            player.Stop();
            player.ClearMediaItems();
            visualGate.CurrentVisual?.ClearFrame();
            source = value;
            opened = stopped = ended = pauseRequested = false;
            SetPosition(TimeSpan.Zero);
            SetDuration(null);
            SetBuffering(0);
            Notify();
            Notify(nameof(CanPause));
            Notify(nameof(CanPauseWhileOpening));
            Notify(nameof(CanSeek));
            if (value is null)
            {
                SetState(VideoPlaybackState.Empty);
                UpdateTimerState();
                return;
            }
            try
            {
                if (surfaceError is not null)
                    throw new InvalidOperationException("The Android video surface is unavailable.", surfaceError);
                if (!value.IsAbsoluteUri || !(value.IsFile || value.Scheme is "http" or "https" or "content"))
                    throw new ArgumentException("Only absolute file, content, HTTP and HTTPS URIs are supported.");
                if (value.IsFile && !File.Exists(value.LocalPath))
                    throw new FileNotFoundException("Video file does not exist.", value.LocalPath);
                var uri = global::Android.Net.Uri.Parse(value.AbsoluteUri)
                    ?? throw new ArgumentException("Invalid video URI.");
                if (renderingMode == "OpenGL ES (initializing)")
                {
                    surfaceTimeoutArmed = false;
                    ArmSurfaceDeadlineIfRenderable();
                }
                player.SetMediaItem(MediaItem.FromUri(uri));
                SetState(VideoPlaybackState.Opening);
                player.Prepare();
                UpdateTimerState();
            }
            catch (Exception ex) { Fail(ex.Message, ex, MapException(ex)); }
        }
    }

    public VideoPlaybackState State => state;
    public TimeSpan Position => position;
    public TimeSpan? Duration => duration;
    public double BufferingProgress => buffering;
    public Bitmap? Frame => null;
    public bool CanPause => source is not null && state != VideoPlaybackState.Failed;
    public bool CanPauseWhileOpening => player.PlayWhenReady;
    public bool CanSeek => source is not null && state != VideoPlaybackState.Failed && player.IsCurrentMediaItemSeekable;
    public string RenderingMode => renderingMode;
    public double Volume
    {
        get => volume;
        set
        {
            Verify();
            if (!double.IsFinite(value) || value is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(value));
            if (volume == value) return;
            volume = value;
            player.Volume = muted ? 0 : (float)value;
            Notify();
        }
    }
    public bool IsMuted
    {
        get => muted;
        set
        {
            Verify();
            if (muted == value) return;
            muted = value;
            player.Volume = value ? 0 : (float)volume;
            Notify();
        }
    }
    public double PlaybackRate
    {
        get => playbackRate;
        set
        {
            Verify();
            var clamped = Math.Clamp(double.IsFinite(value) ? value : 1.0, 0.25, 4.0);
            if (Math.Abs(playbackRate - clamped) < 0.001) return;
            playbackRate = clamped;
            player.SetPlaybackSpeed((float)clamped);
            Notify();
        }
    }
    public bool IsLooping
    {
        get => isLooping;
        set
        {
            Verify();
            if (isLooping == value) return;
            isLooping = value;
            player.RepeatMode = value ? ExoRepeatModeOne : ExoRepeatModeOff;
            Notify();
        }
    }

    public void Play()
    {
        VerifySource();
        if (state == VideoPlaybackState.Ended)
        {
            if (!player.IsCurrentMediaItemSeekable) throw new NotSupportedException("The current source cannot be replayed.");
            player.SeekTo(0);
            ended = false;
        }
        stopped = false;
        pauseRequested = false;
        player.Play();
        SyncPlayerState();
        Notify(nameof(CanPauseWhileOpening));
        UpdateTimerState();
    }

    public void Pause()
    {
        VerifySource();
        stopped = false;
        pauseRequested = true;
        player.Pause();
        SyncPlayerState();
        Notify(nameof(CanPauseWhileOpening));
        UpdateTimerState();
    }

    public void Stop()
    {
        VerifySource();
        if (!player.IsCurrentMediaItemSeekable) throw new NotSupportedException("The current source cannot be stopped and rewound.");
        player.Pause();
        player.SeekTo(0);
        stopped = true;
        pauseRequested = true;
        ended = false;
        SetPosition(TimeSpan.Zero);
        SetState(VideoPlaybackState.Stopped);
        Notify(nameof(CanPauseWhileOpening));
        UpdateTimerState();
    }

    public void Seek(TimeSpan value)
    {
        VerifySource();
        if (!player.IsCurrentMediaItemSeekable) throw new NotSupportedException("The current source cannot be seeked.");
        if (value < TimeSpan.Zero || (duration is { } d && value > d)) throw new ArgumentOutOfRangeException(nameof(value));
        player.SeekTo((long)value.TotalMilliseconds);
        ended = stopped = false;
        SetPosition(value);
        if (state == VideoPlaybackState.Ended) SetState(VideoPlaybackState.Paused);
        UpdateTimerState();
    }

    public Control CreateVideoVisual()
    {
        Verify();
        if (visualGate.CurrentVisual is not null) throw new InvalidOperationException("The player already has a video visual.");
        ResetSurfaceInitializationState();
        var created = new AndroidVideoVisual(this);
        var visualGen = visualGate.Attach(created);
        created.BindVisualGeneration(visualGen);
        var size = player.VideoSize;
        if (size is not null && size.Width > 0 && size.Height > 0)
            created.SetVideoSize(size.Width, size.Height, size.PixelWidthHeightRatio);
        UpdateTimerState();
        return created;
    }

    public void SetVideoStretch(Stretch stretch) { Verify(); if (visualGate.CurrentVisual is { } current) current.Stretch = stretch; }

    public void DetachVideoVisual()
    {
        if (disposed) return;
        var oldVisual = visualGate.Detach();
        if (oldVisual is null) return;
        oldVisual.Stop();
        player.ClearVideoSurface();
        ResetSurfaceInitializationState();
        UpdateTimerState();
    }

    private void ResetSurfaceInitializationState()
    {
        surfaceError = null;
        surfaceTimeoutArmed = false;
        if (renderingMode != "OpenGL ES (initializing)")
        {
            renderingMode = "OpenGL ES (initializing)";
            Notify(nameof(RenderingMode));
        }
        ArmSurfaceDeadlineIfRenderable();
    }

    private static bool IsVisualRenderable(AndroidVideoVisual visual) =>
        visual.IsAttachedToVisualTree() && visual.IsEffectivelyVisible && visual.Bounds.Width > 0 && visual.Bounds.Height > 0;

    private void ArmSurfaceDeadlineIfRenderable()
    {
        if (visualGate.CurrentVisual is { } currentVisual && IsVisualRenderable(currentVisual))
        {
            if (!surfaceTimeoutArmed)
            {
                surfaceDeadline = DateTimeOffset.UtcNow.AddSeconds(15);
                surfaceTimeoutArmed = true;
            }
        }
        else
        {
            surfaceTimeoutArmed = false;
        }
    }

    internal void NotifyVisualAttachmentChanged(AndroidVideoVisual sender, int senderVisualGeneration)
    {
        if (disposed || !visualGate.IsCurrent(sender, senderVisualGeneration)) return;
        if (renderingMode == "OpenGL ES (initializing)")
            ArmSurfaceDeadlineIfRenderable();
        UpdateTimerState();
    }

    internal void SetSurface(AndroidVideoVisual sender, int senderVisualGeneration, Surface? surface, string? mode = null)
    {
        if (!visualGate.IsCurrent(sender, senderVisualGeneration)) return;
        player.SetVideoSurface(surface);
        if (surface is not null)
        {
            surfaceError = null;
            surfaceTimeoutArmed = false;
            renderingMode = mode ?? "GPU (OpenGL ES SurfaceTexture)";
            Notify(nameof(RenderingMode));
        }
        else
        {
            ResetSurfaceInitializationState();
        }
        UpdateTimerState();
    }

    internal void SurfaceFailed(AndroidVideoVisual sender, int senderVisualGeneration, Exception exception)
    {
        if (!visualGate.IsCurrent(sender, senderVisualGeneration)) return;
        surfaceError = exception;
        player.Pause();
        Fail(exception.Message, exception, VideoErrorCode.RenderFailed);
    }

    private void SyncPlayerState()
    {
        if (disposed || source is null || state == VideoPlaybackState.Failed) return;
        if (player.PlayerError is { } error)
        {
            Fail(FormatPlaybackError(error), error, MapPlaybackException(error));
            return;
        }
        SetPosition(TimeSpan.FromMilliseconds(Math.Max(0, player.CurrentPosition)));
        var milliseconds = player.Duration;
        SetDuration(milliseconds > 0 ? TimeSpan.FromMilliseconds(milliseconds) : null);
        SetBuffering(Math.Clamp(player.BufferedPercentage / 100.0, 0, 1));
        var size = player.VideoSize;
        if (size is not null && size.Width > 0 && size.Height > 0)
            visualGate.CurrentVisual?.SetVideoSize(size.Width, size.Height, size.PixelWidthHeightRatio);

        switch (player.PlaybackState)
        {
            case ExoStateBuffering:
                SetState(stopped ? VideoPlaybackState.Stopped : pauseRequested ? VideoPlaybackState.Paused : VideoPlaybackState.Opening);
                break;
            case ExoStateReady:
                if (!opened)
                {
                    opened = true;
                    Notify(nameof(CanSeek));
                    Opened?.Invoke(this, EventArgs.Empty);
                }
                SetState(stopped ? VideoPlaybackState.Stopped : player.IsPlaying ? VideoPlaybackState.Playing : VideoPlaybackState.Paused);
                break;
            case ExoStateEnded:
                SetState(VideoPlaybackState.Ended);
                if (!ended) { ended = true; Ended?.Invoke(this, EventArgs.Empty); }
                break;
        }
        UpdateTimerState();
    }

    private void UpdateTimerState()
    {
        if (disposed)
        {
            timer.Stop();
            return;
        }

        bool waitingForSurface = visualGate.CurrentVisual is not null && source is not null && renderingMode == "OpenGL ES (initializing)" && state != VideoPlaybackState.Failed;
        bool activePlayback = source is not null && state is VideoPlaybackState.Opening or VideoPlaybackState.Playing;
        if (waitingForSurface || activePlayback)
            timer.Start();
        else
            timer.Stop();
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (disposed || state == VideoPlaybackState.Failed)
        {
            timer.Stop();
            return;
        }
        try
        {
            if (visualGate.CurrentVisual is { } currentVisual && source is not null && renderingMode == "OpenGL ES (initializing)")
            {
                ArmSurfaceDeadlineIfRenderable();
                if (surfaceTimeoutArmed && DateTimeOffset.UtcNow >= surfaceDeadline)
                {
                    SurfaceFailed(currentVisual, currentVisual.VisualGeneration, new InvalidOperationException("The Avalonia OpenGL video surface did not initialize within 15 seconds."));
                    return;
                }
            }
            if (source is null)
            {
                UpdateTimerState();
                return;
            }
            SyncPlayerState();
        }
        catch (Exception ex) { Fail(ex.Message, ex); }
    }

    private void Verify() { Dispatcher.UIThread.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this); }
    private void VerifySource() { Verify(); if (source is null || state == VideoPlaybackState.Failed) throw new InvalidOperationException("No playable source is loaded."); }
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private void SetState(VideoPlaybackState value) { if (state != value) { state = value; Notify(nameof(State)); } }
    private void SetPosition(TimeSpan value) { if (position != value) { position = value; Notify(nameof(Position)); } }
    private void SetDuration(TimeSpan? value) { if (duration != value) { duration = value; Notify(nameof(Duration)); } }
    private void SetBuffering(double value) { if (buffering != value) { buffering = value; Notify(nameof(BufferingProgress)); } }
    private void Fail(string message, Exception? ex, VideoErrorCode code = VideoErrorCode.Unknown)
    {
        SetState(VideoPlaybackState.Failed);
        Notify(nameof(CanPause));
        Notify(nameof(CanSeek));
        UpdateTimerState();
        Error?.Invoke(this, new VideoErrorEventArgs(message, ex, code));
    }

    private static VideoErrorCode MapException(Exception ex) => ex switch
    {
        FileNotFoundException => VideoErrorCode.SourceNotFound,
        ArgumentException => VideoErrorCode.InvalidSource,
        InvalidOperationException when ex.Message.Contains("surface", StringComparison.OrdinalIgnoreCase) => VideoErrorCode.RenderFailed,
        _ => VideoErrorCode.Unknown,
    };

    private static VideoErrorCode MapPlaybackException(PlaybackException? error)
    {
        if (error is null) return VideoErrorCode.Unknown;
        var code = error.ErrorCode;
        if (code == 2005) return VideoErrorCode.SourceNotFound; // ERROR_CODE_IO_FILE_NOT_FOUND
        if (code is >= 2000 and < 3000) return VideoErrorCode.NetworkOrLoadFailed;
        if (code is >= 3000 and < 4000) return VideoErrorCode.UnsupportedFormat;
        if (code is >= 4000 and < 5000) return VideoErrorCode.DecodeFailed;
        if (code is >= 5000 and < 6000) return VideoErrorCode.RenderFailed;
        return VideoErrorCode.Unknown;
    }

    private static string FormatPlaybackError(PlaybackException? error)
    {
        if (error is null) return "Android playback failed.";
        if (!string.IsNullOrWhiteSpace(error.Message))
            return error.Message;
        return $"Android playback failed ({error.ErrorCodeName}).";
    }

    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (disposed) return;
        disposed = true;
        timer.Stop();
        timer.Tick -= Tick;
        player.RemoveListener(playerListener);
        playerListener.Dispose();
        visualGate.DisposeAndDetach()?.Stop();
        player.ClearVideoSurface();
        player.Release();
        player.Dispose();
    }

    private sealed class PlayerListener(AndroidVideoPlayer owner) : Java.Lang.Object, IPlayerListener
    {
        public void OnPlaybackStateChanged(int playbackState) => owner.SyncPlayerState();
        public void OnIsPlayingChanged(bool isPlaying) => owner.SyncPlayerState();
        public void OnPlayWhenReadyChanged(bool playWhenReady, int reason)
        {
            if (owner.disposed) return;
            owner.SyncPlayerState();
            owner.Notify(nameof(CanPauseWhileOpening));
        }
        public void OnPlayerError(PlaybackException? error)
        {
            if (!owner.disposed)
                owner.Fail(FormatPlaybackError(error), error, MapPlaybackException(error));
        }
        public void OnVideoSizeChanged(VideoSize? videoSize)
        {
            if (!owner.disposed && videoSize is { Width: > 0, Height: > 0 })
                owner.visualGate.CurrentVisual?.SetVideoSize(videoSize.Width, videoSize.Height, videoSize.PixelWidthHeightRatio);
        }
    }
}
