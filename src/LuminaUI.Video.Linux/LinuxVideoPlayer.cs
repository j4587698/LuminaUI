using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.OpenGL;
using Avalonia.Platform;
using Avalonia.Threading;

namespace LuminaUI.Video.Linux;

/// <summary>Linux libmpv player with OpenGL hardware-accelerated rendering and automatic software fallback. All public members and events use the Avalonia UI thread.</summary>
public sealed unsafe class LinuxVideoPlayer : IVideoPlayer, IVisualVideoPlayer
{
    private const int MaxDimension = 8192;
    private const long MaxFrameBytes = 128L * 1024 * 1024;
    private const int GlColorBufferBit = 0x00004000;

    private const ulong PropDuration = 1;
    private const ulong PropPause = 2;
    private const ulong PropEofReached = 3;
    private const ulong PropHwdecCurrent = 4;
    private const ulong PropDemuxerCacheTime = 5;
    private const ulong PropPausedForCache = 6;

    private readonly DispatcherTimer positionTimer;
    private readonly Lock renderLock = new();

    private IntPtr mpv;
    private IntPtr glRenderCtx;
    private IntPtr swRenderCtx;
    private GlInterface? activeGl;
    private LinuxVideoVisual? visual;
    private volatile LinuxVideoVisual? glVisual;

    // Pinned delegate references so GC never collects native callbacks.
    private readonly MpvNative.MpvWakeupCallbackFn wakeupCallback;
    private readonly MpvNative.MpvGetProcAddressFn getProcAddressCallback;
    private readonly MpvNative.MpvRenderUpdateFn glUpdateCallback;
    private readonly MpvNative.MpvRenderUpdateFn swUpdateCallback;

    private int wakeupQueued;
    private int swFrameQueued;

    private Uri? source;
    private VideoPlaybackState state = VideoPlaybackState.Empty;
    private TimeSpan position;
    private TimeSpan? duration;
    private double bufferingProgress;
    private double volume = 1.0;
    private bool isMuted;
    private double playbackRate = 1.0;
    private bool isLooping;
    private Stretch videoStretch = Stretch.Uniform;
    private WriteableBitmap? frame;
    private string renderingMode = "GPU (libmpv OpenGL)";
    private string? activeHwdec;

    private const string InstallInstructions =
        "libmpv is unavailable. Install libmpv for your Linux distribution " +
        "(Ubuntu/Debian: sudo apt install libmpv2; Fedora: sudo dnf install mpv-libs; Arch: sudo pacman -S mpv).";

    private int playbackGeneration;
    private long activeEntryId = -1;
    private string? lastErrorLog;
    private bool openedForCurrentSource;
    private bool stopRequested;
    private bool fileLoadedInMpv;
    private bool loadInFlight;
    private bool awaitingStartFile;
    private bool pendingPlayAfterRendererInit;
    private bool pausedForCache;
    private TimeSpan? pendingSeekPosition;
    private bool disposed;
    private bool pendingMpvDestroyOnGlDeinit;

    /// <summary>
    /// Checks whether the Linux <c>libmpv</c> backend can be loaded on the current machine without throwing.
    /// </summary>
    public static bool TryCheckAvailability(out string? errorMessage)
    {
        if (!OperatingSystem.IsLinux())
        {
            errorMessage = "The libmpv backend is supported on Linux only.";
            return false;
        }

        try
        {
            MpvNative.EnsureLoaded();
            errorMessage = null;
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            errorMessage = InstallInstructions;
            return false;
        }
    }

    public LinuxVideoPlayer()
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("The libmpv backend is supported on Linux only.");

        try
        {
            MpvNative.EnsureLoaded();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new InvalidOperationException(InstallInstructions, ex);
        }

        mpv = MpvNative.mpv_create();
        if (mpv == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                "Could not create libmpv instance. Ensure libmpv is installed and LC_NUMERIC is set to C.");
        }

        try
        {
            MpvNative.mpv_set_option_string(mpv, "vo", "libmpv");
            MpvNative.mpv_set_option_string(mpv, "hwdec", "no");
            MpvNative.mpv_set_option_string(mpv, "keep-open", "yes");
            MpvNative.mpv_set_option_string(mpv, "idle", "yes");
            MpvNative.mpv_set_option_string(mpv, "terminal", "no");
            MpvNative.mpv_set_option_string(mpv, "osc", "no");
            MpvNative.mpv_set_option_string(mpv, "osd-level", "0");
            MpvNative.mpv_set_option_string(mpv, "audio-fallback-to-null", "yes");
            MpvNative.mpv_set_option_string(mpv, "video-timing-offset", "0");

            var initErr = MpvNative.mpv_initialize(mpv);
            if (initErr < 0)
                throw new InvalidOperationException($"libmpv initialization failed: {MpvNative.GetErrorString(initErr)}");

            MpvNative.mpv_request_log_messages(mpv, "error");
            MpvNative.mpv_observe_property(mpv, PropDuration, "duration", MpvNative.MPV_FORMAT_DOUBLE);
            MpvNative.mpv_observe_property(mpv, PropPause, "pause", MpvNative.MPV_FORMAT_FLAG);
            MpvNative.mpv_observe_property(mpv, PropEofReached, "eof-reached", MpvNative.MPV_FORMAT_FLAG);
            MpvNative.mpv_observe_property(mpv, PropHwdecCurrent, "hwdec-current", MpvNative.MPV_FORMAT_STRING);
            MpvNative.mpv_observe_property(mpv, PropDemuxerCacheTime, "demuxer-cache-time", MpvNative.MPV_FORMAT_DOUBLE);
            MpvNative.mpv_observe_property(mpv, PropPausedForCache, "paused-for-cache", MpvNative.MPV_FORMAT_FLAG);

            wakeupCallback = OnMpvWakeup;
            getProcAddressCallback = GetGlProcAddress;
            glUpdateCallback = OnGlRenderUpdate;
            swUpdateCallback = OnSwRenderUpdate;

            MpvNative.mpv_set_wakeup_callback(
                mpv,
                Marshal.GetFunctionPointerForDelegate(wakeupCallback),
                IntPtr.Zero);

            ApplyAudioSettings();
            ApplyPlaybackSettings();
            ApplyStretchSettings();

            positionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            positionTimer.Tick += OnPositionTimerTick;
        }
        catch
        {
            if (mpv != IntPtr.Zero)
            {
                MpvNative.mpv_terminate_destroy(mpv);
                mpv = IntPtr.Zero;
            }
            throw;
        }
    }

    public Uri? Source
    {
        get => source;
        set
        {
            ThrowIfDisposed();
            SetSource(value);
        }
    }

    public VideoPlaybackState State => state;
    public bool CanPauseWhileOpening => true;
    public TimeSpan Position => position;
    public TimeSpan? Duration => duration;
    public double BufferingProgress => bufferingProgress;

    public double Volume
    {
        get => volume;
        set
        {
            ThrowIfDisposed();
            if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            var clamped = Math.Clamp(value, 0, 1);
            if (Math.Abs(volume - clamped) < 0.0001) return;
            volume = clamped;
            ApplyAudioSettings();
            OnPropertyChanged();
        }
    }

    public bool IsMuted
    {
        get => isMuted;
        set
        {
            ThrowIfDisposed();
            if (isMuted == value) return;
            isMuted = value;
            ApplyAudioSettings();
            OnPropertyChanged();
        }
    }

    public double PlaybackRate
    {
        get => playbackRate;
        set
        {
            ThrowIfDisposed();
            var clamped = Math.Clamp(double.IsFinite(value) ? value : 1.0, 0.25, 4.0);
            if (Math.Abs(playbackRate - clamped) < 0.001) return;
            playbackRate = clamped;
            ApplyPlaybackSettings();
            OnPropertyChanged();
        }
    }

    public bool IsLooping
    {
        get => isLooping;
        set
        {
            ThrowIfDisposed();
            if (isLooping == value) return;
            isLooping = value;
            ApplyPlaybackSettings();
            OnPropertyChanged();
        }
    }

    public Bitmap? Frame => frame;
    public string RenderingMode => renderingMode;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? FrameChanged;
    public event EventHandler? Opened;
    public event EventHandler? Ended;
    public event EventHandler<VideoErrorEventArgs>? Error;

    Control IVisualVideoPlayer.CreateVideoVisual()
    {
        ThrowIfDisposed();
        visual = new LinuxVideoVisual(this);
        return visual;
    }

    void IVisualVideoPlayer.SetVideoStretch(Stretch stretch)
    {
        if (disposed) return;
        videoStretch = stretch;
        ApplyStretchSettings();
        visual?.RequestRepaint();
    }

    void IVisualVideoPlayer.DetachVideoVisual()
    {
        visual?.StopForDispose();
        visual = null;
    }

    public void Play()
    {
        ThrowIfDisposed();
        if (source is null)
        {
            Fail("Cannot play because Source is not set.", null, VideoErrorCode.InvalidSource);
            return;
        }

        EnsureRenderContextForPlayback();

        if ((state == VideoPlaybackState.Playing && fileLoadedInMpv) ||
            (state == VideoPlaybackState.Opening && (fileLoadedInMpv || loadInFlight || pendingPlayAfterRendererInit)))
        {
            return;
        }

        if (state == VideoPlaybackState.Paused && fileLoadedInMpv)
        {
            MpvNative.SetFlag(mpv, "pause", false);
            SetState(pausedForCache ? VideoPlaybackState.Opening : VideoPlaybackState.Playing);
            return;
        }

        if (state == VideoPlaybackState.Paused && (loadInFlight || pendingPlayAfterRendererInit))
        {
            MpvNative.SetFlag(mpv, "pause", false);
            SetState(VideoPlaybackState.Opening);
            return;
        }

        if (state == VideoPlaybackState.Ended && fileLoadedInMpv)
        {
            MpvNative.Command(mpv, "seek", "0", "absolute");
            MpvNative.SetFlag(mpv, "pause", false);
            SetPosition(TimeSpan.Zero);
            SetState(VideoPlaybackState.Playing);
            return;
        }

        // Start / restart loading from the beginning.
        playbackGeneration++;
        pausedForCache = false;
        stopRequested = false;
        fileLoadedInMpv = false;
        loadInFlight = false;
        awaitingStartFile = false;
        activeEntryId = -1;
        SetState(VideoPlaybackState.Opening);

        bool hasRenderContext;
        lock (renderLock)
        {
            hasRenderContext = glRenderCtx != IntPtr.Zero || swRenderCtx != IntPtr.Zero;
        }

        if (!hasRenderContext)
        {
            // OpenGlControlBase.OnOpenGlInit runs on the first render pass; defer loadfile until the render context is ready.
            pendingPlayAfterRendererInit = true;
            return;
        }

        pendingPlayAfterRendererInit = false;
        StartLoadFile();
    }

    private void StartLoadFile()
    {
        if (disposed || source is null || stopRequested || state is VideoPlaybackState.Empty or VideoPlaybackState.Stopped or VideoPlaybackState.Failed)
            return;

        lastErrorLog = null;
        bool startPaused = state == VideoPlaybackState.Paused;
        MpvNative.SetFlag(mpv, "pause", startPaused);
        ApplyAudioSettings();
        ApplyPlaybackSettings();
        ApplyStretchSettings();

        var mediaArg = source.IsFile ? source.LocalPath : source.AbsoluteUri;
        var err = MpvNative.Command(mpv, "loadfile", mediaArg, "replace");
        if (err < 0)
        {
            loadInFlight = false;
            awaitingStartFile = false;
            Fail($"libmpv could not start playback: {MpvNative.GetErrorString(err)}", null, VideoErrorCode.NetworkOrLoadFailed);
        }
        else
        {
            loadInFlight = true;
            awaitingStartFile = true;
        }
    }

    public void Pause()
    {
        ThrowIfDisposed();
        if (state is VideoPlaybackState.Playing or VideoPlaybackState.Opening)
        {
            MpvNative.SetFlag(mpv, "pause", true);
            SetState(VideoPlaybackState.Paused);
        }
    }

    public void Stop()
    {
        ThrowIfDisposed();
        pendingPlayAfterRendererInit = false;
        pendingSeekPosition = null;
        if (source is null)
        {
            SetState(VideoPlaybackState.Empty);
            return;
        }

        playbackGeneration++;
        stopRequested = true;
        pausedForCache = false;
        fileLoadedInMpv = false;
        loadInFlight = false;
        awaitingStartFile = false;
        activeEntryId = -1;
        MpvNative.Command(mpv, "stop");
        DrainPendingMpvEventsDiscarded();
        ClearSoftwareFrame();
        SetPosition(TimeSpan.Zero);
        SetBufferingProgress(0);
        SetState(VideoPlaybackState.Stopped);
        visual?.RequestRepaint();
    }

    public void Seek(TimeSpan target)
    {
        ThrowIfDisposed();
        if (source is null) return;

        var clamped = target < TimeSpan.Zero ? TimeSpan.Zero : target;
        if (duration is { } d && clamped > d)
            clamped = d;

        if (!fileLoadedInMpv)
        {
            if (loadInFlight || pendingPlayAfterRendererInit)
            {
                pendingSeekPosition = clamped;
                SetPosition(clamped);
                return;
            }
            if (state is VideoPlaybackState.Stopped or VideoPlaybackState.Failed or VideoPlaybackState.Ended)
            {
                pendingSeekPosition = clamped;
                SetPosition(clamped);
                if (state == VideoPlaybackState.Ended) SetState(VideoPlaybackState.Paused);
                return;
            }
        }

        pendingSeekPosition = null;
        var secondsText = clamped.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        if (state == VideoPlaybackState.Ended)
        {
            MpvNative.SetFlag(mpv, "pause", true);
            MpvNative.Command(mpv, "seek", secondsText, "absolute");
            SetPosition(clamped);
            SetState(VideoPlaybackState.Paused);
            return;
        }

        MpvNative.Command(mpv, "seek", secondsText, "absolute");
        SetPosition(clamped);
    }

    internal bool AttachOpenGlRenderer(GlInterface gl, LinuxVideoVisual ownerVisual)
    {
        lock (renderLock)
        {
            if (disposed || mpv == IntPtr.Zero || !ReferenceEquals(visual, ownerVisual))
                return false;

            if (glRenderCtx != IntPtr.Zero)
            {
                // Never free a different visual's OpenGL render context on this GL context.
                if (!ReferenceEquals(glVisual, ownerVisual))
                    return false;

                MpvNative.mpv_render_context_set_update_callback(glRenderCtx, IntPtr.Zero, IntPtr.Zero);
                MpvNative.mpv_render_context_free(glRenderCtx);
                glRenderCtx = IntPtr.Zero;
            }

            FreeSoftwareRenderContextLocked();

            activeGl = gl;
            glVisual = ownerVisual;

            var apiTypePtr = Marshal.StringToCoTaskMemUTF8("opengl");
            try
            {
                var initParams = new MpvNative.MpvOpenGlInitParams
                {
                    GetProcAddress = Marshal.GetFunctionPointerForDelegate(getProcAddressCallback),
                    GetProcAddressCtx = IntPtr.Zero,
                    ExtraExts = IntPtr.Zero,
                };

                var parameters = stackalloc MpvNative.MpvRenderParam[3];
                parameters[0] = new MpvNative.MpvRenderParam
                {
                    Type = MpvNative.MPV_RENDER_PARAM_API_TYPE,
                    Data = apiTypePtr,
                };
                parameters[1] = new MpvNative.MpvRenderParam
                {
                    Type = MpvNative.MPV_RENDER_PARAM_OPENGL_INIT_PARAMS,
                    Data = (IntPtr)(&initParams),
                };
                parameters[2] = new MpvNative.MpvRenderParam
                {
                    Type = MpvNative.MPV_RENDER_PARAM_INVALID,
                    Data = IntPtr.Zero,
                };

                var err = MpvNative.mpv_render_context_create(out glRenderCtx, mpv, parameters);
                if (err < 0 || glRenderCtx == IntPtr.Zero)
                {
                    glRenderCtx = IntPtr.Zero;
                    activeGl = null;
                    glVisual = null;
                    return false;
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(apiTypePtr);
            }

            // Publish initialization before registering libmpv's update callback so the first frame is never dropped.
            ownerVisual.MarkGlInitialized();
            MpvNative.mpv_render_context_set_update_callback(
                glRenderCtx,
                Marshal.GetFunctionPointerForDelegate(glUpdateCallback),
                IntPtr.Zero);

            MpvNative.mpv_set_property_string(mpv, "hwdec", "auto-safe");
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (disposed) return;
            ClearSoftwareFrame();
            UpdateRenderingMode();
            if (pendingPlayAfterRendererInit && !stopRequested && source is not null)
            {
                pendingPlayAfterRendererInit = false;
                StartLoadFile();
            }
        });

        return true;
    }

    internal void RenderOpenGlFrame(GlInterface gl, LinuxVideoVisual ownerVisual, int fboId, int pixelWidth, int pixelHeight)
    {
        bool notifyFrameChanged = false;

        lock (renderLock)
        {
            if (disposed || !ReferenceEquals(glVisual, ownerVisual) || glRenderCtx == IntPtr.Zero)
                return;

            activeGl = gl;
            bool hasActiveMedia = source is not null && state is VideoPlaybackState.Opening or VideoPlaybackState.Playing or VideoPlaybackState.Paused or VideoPlaybackState.Ended;

            if (!hasActiveMedia)
            {
                gl.ClearColor(0, 0, 0, 0);
                gl.Clear(GlColorBufferBit);
                return;
            }

            var ctx = glRenderCtx;
            var flags = MpvNative.mpv_render_context_update(ctx);

            var fbo = new MpvNative.MpvOpenGlFbo
            {
                Fbo = fboId,
                Width = pixelWidth,
                Height = pixelHeight,
                InternalFormat = 0,
            };
            int flipY = 1;
            int blockForTargetTime = 0;

            var parameters = stackalloc MpvNative.MpvRenderParam[4];
            parameters[0] = new MpvNative.MpvRenderParam
            {
                Type = MpvNative.MPV_RENDER_PARAM_OPENGL_FBO,
                Data = (IntPtr)(&fbo),
            };
            parameters[1] = new MpvNative.MpvRenderParam
            {
                Type = MpvNative.MPV_RENDER_PARAM_FLIP_Y,
                Data = (IntPtr)(&flipY),
            };
            parameters[2] = new MpvNative.MpvRenderParam
            {
                Type = MpvNative.MPV_RENDER_PARAM_BLOCK_FOR_TARGET_TIME,
                Data = (IntPtr)(&blockForTargetTime),
            };
            parameters[3] = new MpvNative.MpvRenderParam
            {
                Type = MpvNative.MPV_RENDER_PARAM_INVALID,
                Data = IntPtr.Zero,
            };

            MpvNative.mpv_render_context_render(ctx, parameters);
            MpvNative.mpv_render_context_report_swap(ctx);
            notifyFrameChanged = (flags & MpvNative.MPV_RENDER_UPDATE_FRAME) != 0;
        }

        if (notifyFrameChanged && FrameChanged is not null)
        {
            // Keep FrameChanged listeners (e.g., frame counters or diagnostics) notified on new frames without touching WriteableBitmap.
            Dispatcher.UIThread.Post(() =>
            {
                if (!disposed)
                    FrameChanged?.Invoke(this, EventArgs.Empty);
            }, DispatcherPriority.Background);
        }
    }

    internal void DetachOpenGlRenderer(LinuxVideoVisual ownerVisual)
    {
        IntPtr mpvToDestroy = IntPtr.Zero;
        lock (renderLock)
        {
            if (!ReferenceEquals(glVisual, ownerVisual))
                return;

            glVisual = null;

            if (glRenderCtx != IntPtr.Zero)
            {
                MpvNative.mpv_render_context_set_update_callback(glRenderCtx, IntPtr.Zero, IntPtr.Zero);
                MpvNative.mpv_render_context_free(glRenderCtx);
                glRenderCtx = IntPtr.Zero;
            }
            activeGl = null;

            if (pendingMpvDestroyOnGlDeinit && mpv != IntPtr.Zero)
            {
                mpvToDestroy = mpv;
                mpv = IntPtr.Zero;
                pendingMpvDestroyOnGlDeinit = false;
            }
        }

        if (mpvToDestroy != IntPtr.Zero)
            MpvNative.mpv_terminate_destroy(mpvToDestroy);
    }

    internal void ActivateSoftwareRenderer()
    {
        int createErr = 0;
        bool created = false;

        lock (renderLock)
        {
            if (disposed || mpv == IntPtr.Zero || glRenderCtx != IntPtr.Zero || swRenderCtx != IntPtr.Zero)
                return;

            MpvNative.mpv_set_property_string(mpv, "hwdec", "no");

            var apiTypePtr = Marshal.StringToCoTaskMemUTF8("sw");
            try
            {
                var parameters = stackalloc MpvNative.MpvRenderParam[2];
                parameters[0] = new MpvNative.MpvRenderParam
                {
                    Type = MpvNative.MPV_RENDER_PARAM_API_TYPE,
                    Data = apiTypePtr,
                };
                parameters[1] = new MpvNative.MpvRenderParam
                {
                    Type = MpvNative.MPV_RENDER_PARAM_INVALID,
                    Data = IntPtr.Zero,
                };

                createErr = MpvNative.mpv_render_context_create(out swRenderCtx, mpv, parameters);
                if (createErr < 0 || swRenderCtx == IntPtr.Zero)
                {
                    swRenderCtx = IntPtr.Zero;
                    pendingPlayAfterRendererInit = false;
                }
                else
                {
                    MpvNative.mpv_render_context_set_update_callback(
                        swRenderCtx,
                        Marshal.GetFunctionPointerForDelegate(swUpdateCallback),
                        IntPtr.Zero);
                    created = true;
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(apiTypePtr);
            }
        }

        if (!created)
        {
            Fail($"libmpv could not initialize software video rendering ({MpvNative.GetErrorString(createErr)}).", null, VideoErrorCode.RenderFailed);
            return;
        }

        UpdateRenderingMode();
        if (pendingPlayAfterRendererInit && !stopRequested && source is not null)
        {
            pendingPlayAfterRendererInit = false;
            StartLoadFile();
        }
    }

    private void EnsureRenderContextForPlayback()
    {
        // If no OpenGL visual is attached (e.g., standalone player or headless tests), activate the software renderer immediately.
        if (visual is null)
        {
            ActivateSoftwareRenderer();
        }
    }

    private IntPtr GetGlProcAddress(IntPtr ctx, string name)
        => activeGl?.GetProcAddress(name) ?? IntPtr.Zero;

    private void OnGlRenderUpdate(IntPtr ctx)
    {
        glVisual?.NotifyFrameReady();
    }

    private void OnSwRenderUpdate(IntPtr ctx)
    {
        if (Interlocked.Exchange(ref swFrameQueued, 1) == 0)
        {
            Dispatcher.UIThread.Post(RenderSoftwareFrame, DispatcherPriority.Render);
        }
    }

    private void RenderSoftwareFrame()
    {
        Interlocked.Exchange(ref swFrameQueued, 0);

        WriteableBitmap? newlyAllocated = null;
        string? renderError = null;
        bool rendered = false;

        lock (renderLock)
        {
            if (disposed || swRenderCtx == IntPtr.Zero || mpv == IntPtr.Zero)
                return;

            var ctx = swRenderCtx;
            var flags = MpvNative.mpv_render_context_update(ctx);
            if ((flags & MpvNative.MPV_RENDER_UPDATE_FRAME) == 0)
                return;

            if (source is null || stopRequested || state is VideoPlaybackState.Empty or VideoPlaybackState.Stopped or VideoPlaybackState.Failed)
                return;

            if (!MpvNative.TryGetInt64(mpv, "video-params/w", out var rawW) ||
                !MpvNative.TryGetInt64(mpv, "video-params/h", out var rawH) ||
                rawW <= 0 || rawH <= 0)
            {
                return;
            }

            if (rawW > MaxDimension || rawH > MaxDimension)
            {
                renderError = "libmpv returned unsupported video dimensions.";
            }
            else
            {
                var width = (int)rawW;
                var height = (int)rawH;
                var totalBytes = (long)width * height * 4;
                if (totalBytes <= 0 || totalBytes > MaxFrameBytes)
                {
                    renderError = "The libmpv video frame exceeds the 128 MiB limit.";
                }
                else
                {
                    var targetFrame = frame;
                    if (targetFrame is null || targetFrame.PixelSize.Width != width || targetFrame.PixelSize.Height != height)
                    {
                        newlyAllocated = new WriteableBitmap(
                            new PixelSize(width, height),
                            new Vector(96, 96),
                            PixelFormat.Bgra8888,
                            AlphaFormat.Opaque);
                        targetFrame = newlyAllocated;
                    }

                    using (var fb = targetFrame.Lock())
                    {
                        int* size = stackalloc int[2];
                        size[0] = width;
                        size[1] = height;
                        nuint stride = (nuint)fb.RowBytes;
                        var formatPtr = Marshal.StringToCoTaskMemUTF8("bgr0");
                        try
                        {
                            var parameters = stackalloc MpvNative.MpvRenderParam[5];
                            parameters[0] = new MpvNative.MpvRenderParam
                            {
                                Type = MpvNative.MPV_RENDER_PARAM_SW_SIZE,
                                Data = (IntPtr)size,
                            };
                            parameters[1] = new MpvNative.MpvRenderParam
                            {
                                Type = MpvNative.MPV_RENDER_PARAM_SW_FORMAT,
                                Data = formatPtr,
                            };
                            parameters[2] = new MpvNative.MpvRenderParam
                            {
                                Type = MpvNative.MPV_RENDER_PARAM_SW_STRIDE,
                                Data = (IntPtr)(&stride),
                            };
                            parameters[3] = new MpvNative.MpvRenderParam
                            {
                                Type = MpvNative.MPV_RENDER_PARAM_SW_POINTER,
                                Data = fb.Address,
                            };
                            parameters[4] = new MpvNative.MpvRenderParam
                            {
                                Type = MpvNative.MPV_RENDER_PARAM_INVALID,
                                Data = IntPtr.Zero,
                            };

                            var err = MpvNative.mpv_render_context_render(ctx, parameters);
                            if (err < 0)
                            {
                                renderError = $"libmpv failed to render video frame ({MpvNative.GetErrorString(err)}).";
                            }
                            else
                            {
                                rendered = true;
                            }
                        }
                        finally
                        {
                            Marshal.FreeCoTaskMem(formatPtr);
                        }
                    }

                    if (rendered)
                        MpvNative.mpv_render_context_report_swap(ctx);
                }
            }
        }

        if (renderError is not null)
        {
            newlyAllocated?.Dispose();
            Fail(renderError, null, VideoErrorCode.RenderFailed);
            return;
        }

        if (!rendered)
        {
            newlyAllocated?.Dispose();
            return;
        }

        if (newlyAllocated is not null)
        {
            var oldFrame = frame;
            frame = newlyAllocated;
            oldFrame?.Dispose();
            OnPropertyChanged(nameof(Frame));
        }

        FrameChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnMpvWakeup(IntPtr ctx)
    {
        if (Interlocked.Exchange(ref wakeupQueued, 1) == 0)
        {
            Dispatcher.UIThread.Post(DrainMpvEvents, DispatcherPriority.Normal);
        }
    }

    private void DrainMpvEvents()
    {
        Interlocked.Exchange(ref wakeupQueued, 0);
        if (disposed || mpv == IntPtr.Zero)
            return;

        while (!disposed && mpv != IntPtr.Zero)
        {
            var ev = MpvNative.mpv_wait_event(mpv, 0);
            if (ev == null || ev->EventId == MpvNative.MPV_EVENT_NONE)
                break;

            switch (ev->EventId)
            {
                case MpvNative.MPV_EVENT_LOG_MESSAGE:
                    HandleLogMessage(ev->Data);
                    break;

                case MpvNative.MPV_EVENT_START_FILE:
                    if (ev->Data != IntPtr.Zero)
                    {
                        var startData = (MpvNative.MpvEventStartFile*)ev->Data;
                        activeEntryId = startData->PlaylistEntryId;
                        awaitingStartFile = false;
                    }
                    break;

                case MpvNative.MPV_EVENT_FILE_LOADED:
                    if (source is not null && !stopRequested && !awaitingStartFile && activeEntryId != -1)
                    {
                        fileLoadedInMpv = true;
                        loadInFlight = false;
                        if (pendingSeekPosition is { } seekTarget)
                        {
                            pendingSeekPosition = null;
                            var seekText = seekTarget.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
                            MpvNative.Command(mpv, "seek", seekText, "absolute");
                            SetPosition(seekTarget);
                        }
                        RefreshDurationAndPosition();
                        if (disposed || stopRequested || source is null) return;
                        if (state == VideoPlaybackState.Opening && !pausedForCache)
                            SetState(VideoPlaybackState.Playing);
                        if (disposed || stopRequested || source is null) return;
                        if (!openedForCurrentSource)
                        {
                            openedForCurrentSource = true;
                            Opened?.Invoke(this, EventArgs.Empty);
                        }
                    }
                    break;

                case MpvNative.MPV_EVENT_VIDEO_RECONFIG:
                    activeHwdec = MpvNative.GetPropertyString(mpv, "hwdec-current");
                    UpdateRenderingMode();
                    break;

                case MpvNative.MPV_EVENT_END_FILE:
                    HandleEndFile(ev->Data);
                    break;

                case MpvNative.MPV_EVENT_PROPERTY_CHANGE:
                    HandlePropertyChange(ev->ReplyUserdata, ev->Data);
                    break;
            }
        }
    }

    private void HandleLogMessage(IntPtr data)
    {
        if (data == IntPtr.Zero)
            return;

        var msg = (MpvNative.MpvEventLogMessage*)data;
        var text = msg->Text == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(msg->Text)?.Trim();
        if (string.IsNullOrWhiteSpace(text))
            return;

        var prefix = msg->Prefix == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(msg->Prefix)?.Trim();
        lastErrorLog = string.IsNullOrWhiteSpace(prefix) ? text : $"{prefix}: {text}";
    }

    private void HandleEndFile(IntPtr data)
    {
        if (data == IntPtr.Zero)
            return;

        var endData = (MpvNative.MpvEventEndFile*)data;
        if (activeEntryId == -1 || endData->PlaylistEntryId != activeEntryId)
            return;

        if (endData->Reason == MpvNative.MPV_END_FILE_REASON_STOP || stopRequested)
            return;

        if (endData->Reason == MpvNative.MPV_END_FILE_REASON_ERROR)
        {
            fileLoadedInMpv = false;
            loadInFlight = false;
            awaitingStartFile = false;
            var (code, message) = ClassifyMpvError(endData->Error, lastErrorLog);
            Fail(message, null, code);
            return;
        }

        if (endData->Reason == MpvNative.MPV_END_FILE_REASON_EOF && source is not null && state != VideoPlaybackState.Ended)
        {
            fileLoadedInMpv = false;
            loadInFlight = false;
            awaitingStartFile = false;
            if (duration is { } d)
                SetPosition(d);
            if (disposed || stopRequested || source is null) return;
            SetState(VideoPlaybackState.Ended);
            if (disposed || stopRequested || source is null) return;
            Ended?.Invoke(this, EventArgs.Empty);
        }
    }

    private static (VideoErrorCode Code, string Message) ClassifyMpvError(int mpvError, string? detail)
    {
        var hasCodecDetail = detail is not null &&
            (detail.Contains("decoder", StringComparison.OrdinalIgnoreCase) ||
             detail.Contains("codec", StringComparison.OrdinalIgnoreCase));
        var hasFormatDetail = detail is not null &&
            (detail.Contains("format", StringComparison.OrdinalIgnoreCase) ||
             detail.Contains("demux", StringComparison.OrdinalIgnoreCase) ||
             detail.Contains("Invalid data", StringComparison.OrdinalIgnoreCase));

        var code = mpvError switch
        {
            MpvNative.MPV_ERROR_UNKNOWN_FORMAT => hasCodecDetail ? VideoErrorCode.DecodeFailed : VideoErrorCode.UnsupportedFormat,
            MpvNative.MPV_ERROR_NOTHING_TO_PLAY => hasCodecDetail ? VideoErrorCode.DecodeFailed : VideoErrorCode.UnsupportedFormat,
            MpvNative.MPV_ERROR_UNSUPPORTED => VideoErrorCode.UnsupportedFormat,
            MpvNative.MPV_ERROR_VO_INIT_FAILED or MpvNative.MPV_ERROR_AO_INIT_FAILED => VideoErrorCode.RenderFailed,
            MpvNative.MPV_ERROR_LOADING_FAILED when hasCodecDetail => VideoErrorCode.DecodeFailed,
            MpvNative.MPV_ERROR_LOADING_FAILED when hasFormatDetail => VideoErrorCode.UnsupportedFormat,
            MpvNative.MPV_ERROR_LOADING_FAILED => VideoErrorCode.NetworkOrLoadFailed,
            _ when hasCodecDetail => VideoErrorCode.DecodeFailed,
            _ when hasFormatDetail => VideoErrorCode.UnsupportedFormat,
            _ => VideoErrorCode.Unknown,
        };

        var reasonText = mpvError < 0 ? MpvNative.GetErrorString(mpvError) : "unknown error";
        var summary = code switch
        {
            VideoErrorCode.DecodeFailed => $"libmpv could not decode the video ({reasonText}).",
            VideoErrorCode.UnsupportedFormat => $"Unsupported or corrupted media format ({reasonText}).",
            VideoErrorCode.NetworkOrLoadFailed => $"libmpv could not load the media source ({reasonText}). Check the source and network connection.",
            VideoErrorCode.RenderFailed => $"libmpv video/audio output initialization failed ({reasonText}).",
            _ => $"libmpv could not play the video ({reasonText}).",
        };

        return string.IsNullOrWhiteSpace(detail)
            ? (code, summary)
            : (code, $"{summary} Details: {detail}");
    }

    private void HandlePropertyChange(ulong propertyId, IntPtr data)
    {
        if (data == IntPtr.Zero)
            return;

        var prop = (MpvNative.MpvEventProperty*)data;
        switch (propertyId)
        {
            case PropDuration when prop->Format == MpvNative.MPV_FORMAT_DOUBLE && prop->Data != IntPtr.Zero:
            {
                var seconds = *(double*)prop->Data;
                if (seconds > 0 && !double.IsNaN(seconds) && !double.IsInfinity(seconds))
                    SetDuration(TimeSpan.FromSeconds(seconds));
                break;
            }

            case PropEofReached when prop->Format == MpvNative.MPV_FORMAT_FLAG && prop->Data != IntPtr.Zero:
            {
                var reached = *(int*)prop->Data != 0;
                if (reached && source is not null && !stopRequested && fileLoadedInMpv && state != VideoPlaybackState.Ended)
                {
                    if (duration is { } d)
                        SetPosition(d);
                    if (disposed || stopRequested || source is null) return;
                    SetState(VideoPlaybackState.Ended);
                    if (disposed || stopRequested || source is null) return;
                    Ended?.Invoke(this, EventArgs.Empty);
                }
                break;
            }

            case PropHwdecCurrent when prop->Format == MpvNative.MPV_FORMAT_STRING && prop->Data != IntPtr.Zero:
            {
                var strPtr = *(IntPtr*)prop->Data;
                activeHwdec = strPtr == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(strPtr);
                UpdateRenderingMode();
                break;
            }

            case PropDemuxerCacheTime when prop->Format == MpvNative.MPV_FORMAT_DOUBLE && prop->Data != IntPtr.Zero:
            {
                var cacheTime = *(double*)prop->Data;
                if (duration is { TotalSeconds: > 0 } d && !double.IsNaN(cacheTime) && !double.IsInfinity(cacheTime))
                    SetBufferingProgress(Math.Clamp(cacheTime / d.TotalSeconds, 0, 1));
                break;
            }

            case PropPause when prop->Format == MpvNative.MPV_FORMAT_FLAG && prop->Data != IntPtr.Zero:
            {
                var isPaused = *(int*)prop->Data != 0;
                if (fileLoadedInMpv && !stopRequested && state is VideoPlaybackState.Playing or VideoPlaybackState.Paused)
                {
                    SetState(isPaused ? VideoPlaybackState.Paused :
                        pausedForCache ? VideoPlaybackState.Opening : VideoPlaybackState.Playing);
                }
                break;
            }

            case PropPausedForCache when prop->Format == MpvNative.MPV_FORMAT_FLAG && prop->Data != IntPtr.Zero:
            {
                pausedForCache = *(int*)prop->Data != 0;
                if (fileLoadedInMpv && !stopRequested && state is VideoPlaybackState.Playing or VideoPlaybackState.Opening)
                {
                    SetState(pausedForCache ? VideoPlaybackState.Opening : VideoPlaybackState.Playing);
                }
                break;
            }
        }
    }

    private void OnPositionTimerTick(object? sender, EventArgs e)
    {
        if (disposed || mpv == IntPtr.Zero || state != VideoPlaybackState.Playing)
        {
            positionTimer.Stop();
            return;
        }

        RefreshDurationAndPosition();
    }

    private void RefreshDurationAndPosition()
    {
        if (mpv == IntPtr.Zero) return;

        if (MpvNative.TryGetDouble(mpv, "duration", out var durSec) && durSec > 0 && !double.IsNaN(durSec) && !double.IsInfinity(durSec))
            SetDuration(TimeSpan.FromSeconds(durSec));

        if (MpvNative.TryGetDouble(mpv, "time-pos", out var posSec) && posSec >= 0 && !double.IsNaN(posSec) && !double.IsInfinity(posSec))
            SetPosition(TimeSpan.FromSeconds(posSec));

        if (duration is { TotalSeconds: > 0 } d)
        {
            if (MpvNative.TryGetDouble(mpv, "demuxer-cache-time", out var cacheSec) && cacheSec >= 0 && !double.IsNaN(cacheSec))
                SetBufferingProgress(Math.Clamp(cacheSec / d.TotalSeconds, 0, 1));
            else if (source is { IsFile: true })
                SetBufferingProgress(1.0);
        }
    }

    private void SetSource(Uri? value)
    {
        playbackGeneration++;
        stopRequested = true;
        pausedForCache = false;
        pendingPlayAfterRendererInit = false;
        pendingSeekPosition = null;
        fileLoadedInMpv = false;
        loadInFlight = false;
        awaitingStartFile = false;
        openedForCurrentSource = false;
        activeEntryId = -1;
        lastErrorLog = null;

        MpvNative.Command(mpv, "stop");
        DrainPendingMpvEventsDiscarded();
        ClearSoftwareFrame();
        SetDuration(null);
        SetPosition(TimeSpan.Zero);
        SetBufferingProgress(0);

        if (value is null)
        {
            if (source != value)
            {
                source = null;
                OnPropertyChanged(nameof(Source));
            }
            SetState(VideoPlaybackState.Empty);
            visual?.RequestRepaint();
            return;
        }

        if (!value.IsAbsoluteUri)
        {
            source = null;
            OnPropertyChanged(nameof(Source));
            Fail("Source must be an absolute file, HTTP or HTTPS URI.", new ArgumentException("Source must be an absolute URI.", nameof(value)), VideoErrorCode.InvalidSource);
            return;
        }

        if (!value.IsFile &&
            !string.Equals(value.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(value.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            source = null;
            OnPropertyChanged(nameof(Source));
            Fail($"Unsupported URI scheme '{value.Scheme}'.", new ArgumentException($"Unsupported URI scheme '{value.Scheme}'.", nameof(value)), VideoErrorCode.InvalidSource);
            return;
        }

        if (value.IsFile && !File.Exists(value.LocalPath))
        {
            source = null;
            OnPropertyChanged(nameof(Source));
            Fail($"Video file not found: {value.LocalPath}", new FileNotFoundException("Video file not found.", value.LocalPath), VideoErrorCode.SourceNotFound);
            return;
        }

        source = value;
        OnPropertyChanged(nameof(Source));
        SetState(VideoPlaybackState.Stopped);
        visual?.RequestRepaint();
    }

    private void ApplyAudioSettings()
    {
        if (mpv == IntPtr.Zero) return;
        MpvNative.SetDouble(mpv, "volume", volume * 100.0);
        MpvNative.SetFlag(mpv, "mute", isMuted);
    }

    private void ApplyPlaybackSettings()
    {
        if (mpv == IntPtr.Zero) return;
        MpvNative.SetDouble(mpv, "speed", playbackRate);
        MpvNative.mpv_set_property_string(mpv, "loop-file", isLooping ? "inf" : "no");
    }

    private void ApplyStretchSettings()
    {
        if (mpv == IntPtr.Zero) return;
        switch (videoStretch)
        {
            case Stretch.Uniform:
                MpvNative.mpv_set_property_string(mpv, "keepaspect", "yes");
                MpvNative.mpv_set_property_string(mpv, "video-unscaled", "no");
                MpvNative.SetDouble(mpv, "panscan", 0.0);
                break;
            case Stretch.UniformToFill:
                MpvNative.mpv_set_property_string(mpv, "keepaspect", "yes");
                MpvNative.mpv_set_property_string(mpv, "video-unscaled", "no");
                MpvNative.SetDouble(mpv, "panscan", 1.0);
                break;
            case Stretch.Fill:
                MpvNative.mpv_set_property_string(mpv, "keepaspect", "no");
                MpvNative.mpv_set_property_string(mpv, "video-unscaled", "no");
                MpvNative.SetDouble(mpv, "panscan", 0.0);
                break;
            case Stretch.None:
                MpvNative.mpv_set_property_string(mpv, "keepaspect", "yes");
                MpvNative.mpv_set_property_string(mpv, "video-unscaled", "yes");
                MpvNative.SetDouble(mpv, "panscan", 0.0);
                break;
        }
    }

    private void UpdateRenderingMode()
    {
        string mode;
        bool isGl;
        lock (renderLock)
        {
            isGl = glRenderCtx != IntPtr.Zero;
        }

        if (isGl)
        {
            var hw = string.IsNullOrWhiteSpace(activeHwdec) || string.Equals(activeHwdec, "no", StringComparison.OrdinalIgnoreCase)
                ? "software decode"
                : $"hwdec: {activeHwdec}";
            mode = $"GPU (libmpv OpenGL, {hw})";
        }
        else
        {
            mode = "CPU (libmpv software render)";
        }

        if (renderingMode != mode)
        {
            renderingMode = mode;
            OnPropertyChanged(nameof(RenderingMode));
        }
    }

    private void FreeSoftwareRenderContextLocked()
    {
        if (swRenderCtx != IntPtr.Zero)
        {
            MpvNative.mpv_render_context_set_update_callback(swRenderCtx, IntPtr.Zero, IntPtr.Zero);
            MpvNative.mpv_render_context_free(swRenderCtx);
            swRenderCtx = IntPtr.Zero;
        }
    }

    private void ClearSoftwareFrame()
    {
        if (frame is not null)
        {
            var old = frame;
            frame = null;
            OnPropertyChanged(nameof(Frame));
            FrameChanged?.Invoke(this, EventArgs.Empty);
            old.Dispose();
        }
    }

    private void DrainPendingMpvEventsDiscarded()
    {
        if (mpv == IntPtr.Zero) return;
        while (true)
        {
            var ev = MpvNative.mpv_wait_event(mpv, 0);
            if (ev == null || ev->EventId == MpvNative.MPV_EVENT_NONE)
                break;
        }
    }

    private void Fail(string message, Exception? exception, VideoErrorCode code = VideoErrorCode.Unknown)
    {
        playbackGeneration++;
        pendingPlayAfterRendererInit = false;
        pendingSeekPosition = null;
        fileLoadedInMpv = false;
        loadInFlight = false;
        awaitingStartFile = false;
        activeEntryId = -1;
        if (mpv != IntPtr.Zero)
        {
            MpvNative.Command(mpv, "stop");
            DrainPendingMpvEventsDiscarded();
        }
        SetState(VideoPlaybackState.Failed);
        Error?.Invoke(this, new VideoErrorEventArgs(message, exception, code));
    }

    private void SetState(VideoPlaybackState value)
    {
        if (state == value) return;
        state = value;
        if (state == VideoPlaybackState.Playing)
            positionTimer.Start();
        else
            positionTimer.Stop();
        OnPropertyChanged(nameof(State));
    }

    private void SetPosition(TimeSpan value)
    {
        if (position == value) return;
        position = value;
        OnPropertyChanged(nameof(Position));
    }

    private void SetDuration(TimeSpan? value)
    {
        if (duration == value) return;
        duration = value;
        OnPropertyChanged(nameof(Duration));
    }

    private void SetBufferingProgress(double value)
    {
        if (Math.Abs(bufferingProgress - value) < 0.001) return;
        bufferingProgress = value;
        OnPropertyChanged(nameof(BufferingProgress));
    }

    private void ThrowIfDisposed()
    {
        if (disposed)
            throw new ObjectDisposedException(nameof(LinuxVideoPlayer));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        playbackGeneration++;
        positionTimer.Stop();
        positionTimer.Tick -= OnPositionTimerTick;
        var currentVisual = visual;
        visual = null;

        IntPtr mpvToDestroy = IntPtr.Zero;
        bool requestGlDispose = false;
        lock (renderLock)
        {
            if (mpv != IntPtr.Zero)
            {
                MpvNative.mpv_set_wakeup_callback(mpv, IntPtr.Zero, IntPtr.Zero);
                MpvNative.Command(mpv, "stop");
            }

            FreeSoftwareRenderContextLocked();

            if (glRenderCtx != IntPtr.Zero)
            {
                // OpenGL render contexts must be freed on the GL thread during OnOpenGlDeinit or the next GL frame.
                MpvNative.mpv_render_context_set_update_callback(glRenderCtx, IntPtr.Zero, IntPtr.Zero);
                pendingMpvDestroyOnGlDeinit = true;
                requestGlDispose = true;
            }
            else if (mpv != IntPtr.Zero)
            {
                mpvToDestroy = mpv;
                mpv = IntPtr.Zero;
            }
        }

        if (requestGlDispose)
            currentVisual?.RequestGlDispose();
        else
            currentVisual?.StopForDispose();

        if (mpvToDestroy != IntPtr.Zero)
            MpvNative.mpv_terminate_destroy(mpvToDestroy);

        if (frame is not null)
        {
            frame.Dispose();
            frame = null;
        }
    }
}
