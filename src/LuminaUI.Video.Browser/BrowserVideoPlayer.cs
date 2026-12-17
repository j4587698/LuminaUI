using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace LuminaUI.Video.Browser;

/// <summary>
/// Browser WebAssembly <see cref="IVideoPlayer"/> backed by HTML5 <c>&lt;video&gt;</c>,
/// rendering directly into Avalonia's Skia WebGL2 pipeline with an automatic Canvas 2D CPU fallback.
/// All members must be used on the Avalonia UI thread.
/// </summary>
[SupportedOSPlatform("browser")]
public sealed class BrowserVideoPlayer : IVideoPlayer, IVisualVideoPlayer
{
    private readonly DispatcherTimer positionTimer;
    private BrowserVideoVisual? visual;
    private int jsId;
    private Uri? source;
    private bool sourceIsOwnedBlob;
    private VideoPlaybackState state = VideoPlaybackState.Empty;
    private TimeSpan position;
    private TimeSpan? duration;
    private double buffering;
    private double volume = 1.0;
    private double playbackRate = 1.0;
    private bool muted;
    private bool isLooping;
    private bool opened;
    private bool stopped;
    private bool ended;
    private bool playRequested;
    private bool pauseRequested;
    private bool disposed;
    private Stretch videoStretch = Stretch.Uniform;
    private string renderingMode = "WebGL2 (initializing)";
    private TimeSpan? pendingSeek;

    public BrowserVideoPlayer()
    {
        if (!OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("BrowserVideoPlayer can only run on WebAssembly browser hosts.");
        Dispatcher.UIThread.VerifyAccess();

        positionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        positionTimer.Tick += OnPositionTimerTick;

        if (BrowserVideoInterop.IsLoaded)
            InitializeJsPlayer();
        else
            _ = InitializeAsync();
    }

    /// <summary>
    /// Preloads the JavaScript interop module. Calling this during browser startup avoids asynchronous
    /// initialization on the first <see cref="BrowserVideoPlayer"/> instance.
    /// </summary>
    public static Task EnsureInitializedAsync()
    {
        if (!OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("BrowserVideoPlayer can only run on WebAssembly browser hosts.");
        return BrowserVideoInterop.EnsureLoadedAsync();
    }

    /// <summary>
    /// Requests or exits browser document fullscreen via the DOM Fullscreen API.
    /// </summary>
    public static void SetDocumentFullscreen(bool enabled)
    {
        if (!OperatingSystem.IsBrowser()) return;
        if (BrowserVideoInterop.IsLoaded)
            BrowserVideoInterop.SetDocumentFullscreen(enabled);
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
            SetSourceInternal(value, isOwnedBlob: false);
        }
    }

    public VideoPlaybackState State => state;
    public TimeSpan Position => position;
    public TimeSpan? Duration => duration;
    public double BufferingProgress => buffering;
    public Bitmap? Frame => null;
    public bool CanPause => source is not null && state != VideoPlaybackState.Failed;
    public bool CanPauseWhileOpening => playRequested && !pauseRequested && source is not null && state != VideoPlaybackState.Failed;
    public bool CanSeek => source is not null && state != VideoPlaybackState.Failed && (jsId > 0 ? BrowserVideoInterop.IsSeekable(jsId) : duration is { TotalSeconds: > 0 });
    public string RenderingMode => renderingMode;

    public double Volume
    {
        get => volume;
        set
        {
            Verify();
            if (!double.IsFinite(value) || value < 0 || value > 1) throw new ArgumentOutOfRangeException(nameof(value));
            if (Math.Abs(volume - value) < 0.0001) return;
            volume = value;
            if (jsId > 0) BrowserVideoInterop.SetVolume(jsId, value);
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
            if (jsId > 0) BrowserVideoInterop.SetMuted(jsId, value);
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
            if (jsId > 0) BrowserVideoInterop.SetPlaybackRate(jsId, clamped);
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
            if (jsId > 0) BrowserVideoInterop.SetLoop(jsId, value);
            Notify();
        }
    }

    /// <summary>
    /// Loads a video from a stream (such as a file picked via Avalonia's browser <c>StorageProvider</c>)
    /// by backing it with a browser <c>blob:</c> URL owned and automatically revoked by this player.
    /// </summary>
    public async Task LoadStreamAsync(Stream stream, string? mimeType = null, CancellationToken cancellationToken = default)
    {
        Verify();
        ArgumentNullException.ThrowIfNull(stream);

        await BrowserVideoInterop.EnsureLoadedAsync().ConfigureAwait(true);
        if (disposed) return;

        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, cancellationToken).ConfigureAwait(true);
        if (disposed) return;

        var bytes = ms.ToArray();
        if (bytes.Length == 0)
            throw new InvalidOperationException("The selected video file is empty.");

        var blobUrl = BrowserVideoInterop.CreateBlobUrl(bytes, string.IsNullOrWhiteSpace(mimeType) ? "video/mp4" : mimeType);
        if (disposed)
        {
            BrowserVideoInterop.RevokeBlobUrl(blobUrl);
            return;
        }

        SetSourceInternal(new Uri(blobUrl, UriKind.Absolute), isOwnedBlob: true);
    }

    public void Play()
    {
        VerifySource();
        if (state == VideoPlaybackState.Ended)
        {
            if (jsId > 0 && !BrowserVideoInterop.IsSeekable(jsId))
                throw new NotSupportedException("The current source cannot be replayed.");
            ended = false;
            SetPosition(TimeSpan.Zero);
            if (jsId > 0) BrowserVideoInterop.Seek(jsId, 0);
            else pendingSeek = TimeSpan.Zero;
        }

        stopped = false;
        ended = false;
        playRequested = true;
        pauseRequested = false;
        Notify(nameof(CanPauseWhileOpening));

        if (jsId > 0)
        {
            BrowserVideoInterop.Play(jsId);
            if (opened)
                SetState(BrowserVideoInterop.GetReadyState(jsId) >= 3 ? VideoPlaybackState.Playing : VideoPlaybackState.Opening);
            else
                SetState(VideoPlaybackState.Opening);
        }
        else
        {
            SetState(VideoPlaybackState.Opening);
        }

        visual?.SetPlaybackActive(true);
        UpdateTimerState();
    }

    public void Pause()
    {
        VerifySource();
        stopped = false;
        playRequested = false;
        pauseRequested = true;
        if (jsId > 0) BrowserVideoInterop.Pause(jsId);
        SetState(VideoPlaybackState.Paused);
        Notify(nameof(CanPauseWhileOpening));
        visual?.SetPlaybackActive(false);
        UpdateTimerState();
    }

    public void Stop()
    {
        VerifySource();
        if (jsId > 0 && !BrowserVideoInterop.IsSeekable(jsId))
            throw new NotSupportedException("The current source cannot be stopped and rewound.");
        stopped = true;
        ended = false;
        playRequested = false;
        pauseRequested = true;
        if (jsId > 0)
        {
            BrowserVideoInterop.Pause(jsId);
            BrowserVideoInterop.Seek(jsId, 0);
        }
        else
        {
            pendingSeek = TimeSpan.Zero;
        }
        SetPosition(TimeSpan.Zero);
        SetState(VideoPlaybackState.Stopped);
        Notify(nameof(CanPauseWhileOpening));
        visual?.SetPlaybackActive(false);
        UpdateTimerState();
    }

    public void Seek(TimeSpan value)
    {
        VerifySource();
        if (jsId > 0 && !BrowserVideoInterop.IsSeekable(jsId))
            throw new NotSupportedException("The current source cannot be seeked.");
        if (value < TimeSpan.Zero || (duration is { } d && value > d))
            throw new ArgumentOutOfRangeException(nameof(value));

        ended = false;
        stopped = false;
        SetPosition(value);
        if (state is VideoPlaybackState.Ended or VideoPlaybackState.Stopped)
            SetState(VideoPlaybackState.Paused);

        if (jsId > 0)
            BrowserVideoInterop.Seek(jsId, value.TotalSeconds);
        else
            pendingSeek = value;

        visual?.RequestRedraw();
        UpdateTimerState();
    }

    public Control CreateVideoVisual()
    {
        Verify();
        if (visual is not null)
            throw new InvalidOperationException("The player already has a video visual.");
        visual = new BrowserVideoVisual(this) { Stretch = videoStretch };
        visual.SetPlaybackActive(state is VideoPlaybackState.Playing or VideoPlaybackState.Opening);
        return visual;
    }

    public void SetVideoStretch(Stretch stretch)
    {
        Verify();
        videoStretch = stretch;
        if (visual is not null) visual.Stretch = stretch;
    }

    public void DetachVideoVisual()
    {
        if (disposed) return;
        visual?.Stop();
        visual = null;
    }

    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (disposed) return;
        disposed = true;
        positionTimer.Stop();
        positionTimer.Tick -= OnPositionTimerTick;
        visual?.Stop();
        visual = null;
        if (jsId > 0)
        {
            var id = jsId;
            jsId = 0;
            BrowserVideoInterop.Unregister(id);
            BrowserVideoInterop.DisposePlayer(id);
        }
        source = null;
    }

    internal int JsPlayerId => jsId;

    internal void SetRenderingMode(string mode)
    {
        if (renderingMode == mode) return;
        renderingMode = mode;
        Notify(nameof(RenderingMode));
    }

    internal void ReportRenderError(string message, VideoErrorCode code)
    {
        if (disposed || state == VideoPlaybackState.Failed) return;
        if (jsId > 0) BrowserVideoInterop.Pause(jsId);
        playRequested = false;
        visual?.SetPlaybackActive(false);
        Fail(message, null, code);
    }

    internal void HandleJsEvent(string kind, string detail)
    {
        if (disposed || jsId == 0) return;

        switch (kind)
        {
            case "metadata":
            case "durationchange":
                SyncMetadata();
                break;

            case "loadeddata":
            case "canplay":
                SyncMetadata();
                if (!opened)
                {
                    opened = true;
                    Notify(nameof(CanPause));
                    Notify(nameof(CanSeek));
                    Notify(nameof(CanPauseWhileOpening));
                    Opened?.Invoke(this, EventArgs.Empty);
                    if (disposed) return;
                }
                if (state == VideoPlaybackState.Opening && !playRequested && !stopped && !ended)
                    SetState(VideoPlaybackState.Paused);
                visual?.RequestRedraw();
                UpdateTimerState();
                break;

            case "playing":
                SyncMetadata();
                if (!opened)
                {
                    opened = true;
                    Notify(nameof(CanPause));
                    Notify(nameof(CanSeek));
                    Opened?.Invoke(this, EventArgs.Empty);
                    if (disposed) return;
                }
                ended = false;
                stopped = false;
                playRequested = true;
                pauseRequested = false;
                SetState(VideoPlaybackState.Playing);
                Notify(nameof(CanPauseWhileOpening));
                visual?.SetPlaybackActive(true);
                visual?.RequestRedraw();
                UpdateTimerState();
                break;

            case "pause":
                if (!stopped && !ended && state != VideoPlaybackState.Failed)
                {
                    playRequested = false;
                    SetState(VideoPlaybackState.Paused);
                    Notify(nameof(CanPauseWhileOpening));
                }
                visual?.SetPlaybackActive(false);
                UpdateTimerState();
                break;

            case "waiting":
                if (!stopped && !pauseRequested && state != VideoPlaybackState.Failed && state != VideoPlaybackState.Ended)
                    SetState(VideoPlaybackState.Opening);
                UpdateTimerState();
                break;

            case "seeked":
                SyncMetadata();
                visual?.RequestRedraw();
                break;

            case "frame":
                visual?.RequestRedraw();
                break;

            case "progress":
                if (jsId > 0)
                    SetBuffering(BrowserVideoInterop.GetBufferingProgress(jsId));
                break;

            case "ended":
                if (isLooping) break;
                SyncMetadata();
                if (duration is { } total)
                    SetPosition(total);
                ended = true;
                playRequested = false;
                SetState(VideoPlaybackState.Ended);
                Notify(nameof(CanPauseWhileOpening));
                visual?.SetPlaybackActive(false);
                UpdateTimerState();
                Ended?.Invoke(this, EventArgs.Empty);
                break;

            case "playerror":
            {
                var parts = detail.Split('|', 2);
                var name = parts.Length > 0 ? parts[0] : "Error";
                var msg = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1] : "Browser playback could not start.";
                playRequested = false;
                visual?.SetPlaybackActive(false);
                if (string.Equals(name, "NotAllowedError", StringComparison.OrdinalIgnoreCase))
                {
                    // Autoplay blocked by browser policy; keep source ready in Paused state and surface error.
                    SetState(VideoPlaybackState.Paused);
                    Notify(nameof(CanPauseWhileOpening));
                    UpdateTimerState();
                    Error?.Invoke(this, new VideoErrorEventArgs(
                        "Browser blocked autoplay with audio. Click Play or mute the player first.",
                        null,
                        VideoErrorCode.Unknown));
                }
                else
                {
                    var code = string.Equals(name, "NotSupportedError", StringComparison.OrdinalIgnoreCase)
                        ? VideoErrorCode.UnsupportedFormat
                        : VideoErrorCode.NetworkOrLoadFailed;
                    Fail(msg, null, code);
                }
                break;
            }

            case "error":
            {
                var parts = detail.Split('|', 2);
                _ = int.TryParse(parts.Length > 0 ? parts[0] : "0", out var mediaErrCode);
                var rawMsg = parts.Length > 1 ? parts[1] : string.Empty;
                var (code, message) = MapHtmlMediaError(mediaErrCode, rawMsg);
                Fail(message, null, code);
                break;
            }
        }
    }

    private async Task InitializeAsync()
    {
        try
        {
            await BrowserVideoInterop.EnsureLoadedAsync().ConfigureAwait(true);
            if (disposed) return;
            InitializeJsPlayer();
            FlushPendingStateToJs();
        }
        catch (Exception ex)
        {
            if (!disposed)
                Fail($"Browser video module failed to initialize: {ex.Message}", ex, VideoErrorCode.BackendUnavailable);
        }
    }

    private void InitializeJsPlayer()
    {
        jsId = BrowserVideoInterop.CreatePlayer();
        BrowserVideoInterop.Register(jsId, this);
        BrowserVideoInterop.SetVolume(jsId, volume);
        BrowserVideoInterop.SetMuted(jsId, muted);
        BrowserVideoInterop.SetPlaybackRate(jsId, playbackRate);
        BrowserVideoInterop.SetLoop(jsId, isLooping);
    }

    private void FlushPendingStateToJs()
    {
        if (jsId == 0 || disposed) return;
        if (source is not null)
        {
            BrowserVideoInterop.SetSource(jsId, source.AbsoluteUri, sourceIsOwnedBlob);
            if (pendingSeek is { } seekPos)
            {
                pendingSeek = null;
                BrowserVideoInterop.Seek(jsId, seekPos.TotalSeconds);
            }
            if (playRequested && !pauseRequested)
                BrowserVideoInterop.Play(jsId);
        }
    }

    private void SetSourceInternal(Uri? value, bool isOwnedBlob)
    {
        visual?.ClearFrame();
        source = value;
        sourceIsOwnedBlob = isOwnedBlob;
        opened = stopped = ended = playRequested = pauseRequested = false;
        pendingSeek = null;
        SetPosition(TimeSpan.Zero);
        SetDuration(null);
        SetBuffering(0);
        Notify(nameof(Source));
        Notify(nameof(CanPause));
        Notify(nameof(CanPauseWhileOpening));
        Notify(nameof(CanSeek));

        if (value is null)
        {
            if (jsId > 0) BrowserVideoInterop.SetSource(jsId, null, false);
            SetState(VideoPlaybackState.Empty);
            visual?.SetPlaybackActive(false);
            UpdateTimerState();
            return;
        }

        try
        {
            if (!value.IsAbsoluteUri || value.Scheme is not ("http" or "https" or "blob" or "data"))
                throw new ArgumentException("Browser playback supports absolute HTTP, HTTPS, blob, and data URIs.");

            SetState(VideoPlaybackState.Opening);
            if (jsId > 0)
                BrowserVideoInterop.SetSource(jsId, value.AbsoluteUri, isOwnedBlob);
            UpdateTimerState();
        }
        catch (Exception ex)
        {
            Fail(ex.Message, ex, ex is ArgumentException ? VideoErrorCode.InvalidSource : VideoErrorCode.Unknown);
        }
    }

    private void OnPositionTimerTick(object? sender, EventArgs e)
    {
        if (disposed || jsId == 0 || source is null || state == VideoPlaybackState.Failed)
        {
            positionTimer.Stop();
            return;
        }

        SyncMetadata();
        if (state == VideoPlaybackState.Playing && !BrowserVideoInterop.HasRvfc(jsId))
            visual?.RequestRedraw();
    }

    private void SyncMetadata()
    {
        if (jsId == 0 || disposed) return;
        var posSec = BrowserVideoInterop.GetPosition(jsId);
        SetPosition(TimeSpan.FromSeconds(posSec));

        var durSec = BrowserVideoInterop.GetDuration(jsId);
        SetDuration(durSec > 0 ? TimeSpan.FromSeconds(durSec) : null);

        SetBuffering(BrowserVideoInterop.GetBufferingProgress(jsId));
        Notify(nameof(CanSeek));
    }

    private void UpdateTimerState()
    {
        if (disposed || source is null || state is VideoPlaybackState.Empty or VideoPlaybackState.Failed or VideoPlaybackState.Ended or VideoPlaybackState.Stopped)
        {
            positionTimer.Stop();
            return;
        }

        if (state is VideoPlaybackState.Playing or VideoPlaybackState.Opening)
            positionTimer.Start();
        else
            positionTimer.Stop();
    }

    private void Fail(string message, Exception? ex, VideoErrorCode code)
    {
        playRequested = false;
        SetState(VideoPlaybackState.Failed);
        Notify(nameof(CanPause));
        Notify(nameof(CanPauseWhileOpening));
        Notify(nameof(CanSeek));
        visual?.SetPlaybackActive(false);
        UpdateTimerState();
        Error?.Invoke(this, new VideoErrorEventArgs(
            string.IsNullOrWhiteSpace(message) ? "Browser video playback failed." : message,
            ex,
            code));
    }

    private static (VideoErrorCode Code, string Message) MapHtmlMediaError(int mediaErrCode, string rawMessage)
    {
        // HTMLMediaElement MediaError codes: 1=ABORTED, 2=NETWORK, 3=DECODE, 4=SRC_NOT_SUPPORTED.
        var summary = mediaErrCode switch
        {
            2 => "Browser network error while loading video (check URL and CORS Access-Control-Allow-Origin headers).",
            3 => "Browser failed to decode the video stream.",
            4 => "The video URL or media format is not supported by this browser (or blocked by CORS).",
            1 => "Browser video loading was aborted.",
            _ => "Browser video playback failed.",
        };
        var code = mediaErrCode switch
        {
            2 => VideoErrorCode.NetworkOrLoadFailed,
            3 => VideoErrorCode.DecodeFailed,
            4 => VideoErrorCode.UnsupportedFormat,
            _ => VideoErrorCode.Unknown,
        };
        var message = !string.IsNullOrWhiteSpace(rawMessage) ? $"{summary} ({rawMessage})" : summary;
        return (code, message);
    }

    private void Verify()
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
    }

    private void VerifySource()
    {
        Verify();
        if (source is null || state == VideoPlaybackState.Failed)
            throw new InvalidOperationException("No playable source is loaded.");
    }

    private void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void SetState(VideoPlaybackState value)
    {
        if (state == value) return;
        state = value;
        Notify(nameof(State));
    }

    private void SetPosition(TimeSpan value)
    {
        if (position == value) return;
        position = value;
        Notify(nameof(Position));
    }

    private void SetDuration(TimeSpan? value)
    {
        if (duration == value) return;
        duration = value;
        Notify(nameof(Duration));
    }

    private void SetBuffering(double value)
    {
        if (Math.Abs(buffering - value) < 0.001) return;
        buffering = value;
        Notify(nameof(BufferingProgress));
    }
}
