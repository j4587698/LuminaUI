using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace LuminaUI.Video.Windows;

/// <summary>Windows MediaPlayer frame server. Create, use, and dispose on the Avalonia UI thread.</summary>
public sealed class WindowsVideoPlayer : IVideoPlayer, ICompositionVideoPlayer
{
    private readonly DispatcherTimer timer;
    private ID3D11Device device;
    private ID3D11DeviceContext context;
    private long deviceLuid;
    private MediaPlayer? player;
    private MediaSource? mediaSource;
    private ID3D11Texture2D? target, staging;
    private IDirect3DSurface? surface;
    private WriteableBitmap? bitmap;
    private GpuVideoSurface? gpu;
    private Task pendingSurfaceClose = Task.CompletedTask;
    private string renderingMode = "CPU (no video surface attached)";
    private Uri? source;
    private VideoPlaybackState state;
    private TimeSpan position;
    private TimeSpan? duration;
    private double buffering;
    private double volume = 1;
    private double playbackRate = 1.0;
    private bool muted, isLooping, disposed, opened, stopped, playRequested, pauseRequested;
    private int availableGeneration, framePumpScheduled, generation, playbackSessionGeneration;

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11SurfaceFromDXGISurface(IntPtr dxgiSurface, out IntPtr graphicsSurface);

    public WindowsVideoPlayer()
    {
        Dispatcher.UIThread.VerifyAccess();
        (device, context, deviceLuid) = CreateDevice(adapter: null);
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += Tick;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? FrameChanged;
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
            ReleaseSource();
            source = value;
            Notify();
            SetPosition(TimeSpan.Zero);
            SetDuration(null);
            SetBuffering(0);
            if (value is null)
            {
                SetState(VideoPlaybackState.Empty);
                UpdateTimerState();
                return;
            }
            try
            {
                if (!value.IsAbsoluteUri || !(value.IsFile || value.Scheme == Uri.UriSchemeHttp || value.Scheme == Uri.UriSchemeHttps))
                    throw new ArgumentException("Only absolute file, HTTP and HTTPS URIs are supported.");
                if (value.IsFile && !File.Exists(value.LocalPath))
                    throw new FileNotFoundException("Video file does not exist.", value.LocalPath);
                var current = Interlocked.Increment(ref generation);
                player = new MediaPlayer { IsVideoFrameServerEnabled = true, Volume = volume, IsMuted = muted, IsLoopingEnabled = isLooping };
                player.PlaybackSession.PlaybackRate = playbackRate;
                player.VideoFrameAvailable += (_, _) =>
                {
                    if (Volatile.Read(ref generation) != current) return;
                    Volatile.Write(ref availableGeneration, current);
                    ScheduleFramePump();
                };
                player.PlaybackSession.PlaybackStateChanged += (_, _) => Post(current, () =>
                {
                    SyncPlaybackSession();
                    UpdateTimerState();
                });
                player.MediaOpened += (_, _) => Post(current, () =>
                {
                    opened = true;
                    if (player is not null) player.PlaybackSession.PlaybackRate = playbackRate;
                    if (!playRequested && !stopped)
                        SetState(VideoPlaybackState.Paused);
                    SyncPlaybackSession();
                    Notify(nameof(CanPause));
                    Notify(nameof(CanPauseWhileOpening));
                    Notify(nameof(CanSeek));
                    Opened?.Invoke(this, EventArgs.Empty);
                    if (disposed || generation != current) return;
                    UpdateTimerState();
                });
                player.MediaEnded += (_, _) =>
                {
                    var sessionGen = Volatile.Read(ref playbackSessionGeneration);
                    Post(current, () =>
                    {
                        if (Volatile.Read(ref playbackSessionGeneration) != sessionGen || stopped) return;
                        playRequested = false;
                        SyncPlaybackSession();
                        SetState(VideoPlaybackState.Ended);
                        UpdateTimerState();
                        Ended?.Invoke(this, EventArgs.Empty);
                    });
                };
                player.MediaFailed += (_, e) =>
                {
                    var mediaError = e.Error;
                    var message = e.ErrorMessage;
                    var exception = e.ExtendedErrorCode;
                    Post(current, () => Fail(
                        FormatMediaFailure(mediaError, message, exception),
                        exception,
                        MapMediaPlayerError(mediaError)));
                };
                mediaSource = MediaSource.CreateFromUri(value);
                SetState(VideoPlaybackState.Opening);
                player.Source = mediaSource;
                UpdateTimerState();
            }
            catch (Exception ex) { Fail(ex.Message, ex, MapException(ex)); }
        }
    }

    public VideoPlaybackState State => state;
    public TimeSpan Position => position;
    public TimeSpan? Duration => duration;
    public double BufferingProgress => buffering;
    public Bitmap? Frame => bitmap;
    public bool CanPause => player is not null && opened && player.PlaybackSession.CanPause;
    public bool CanPauseWhileOpening => opened && !pauseRequested;
    public bool CanSeek => player is not null && opened && player.PlaybackSession.CanSeek;
    /// <summary>Active frame-transfer path and, when applicable, the reason for CPU fallback.</summary>
    public string RenderingMode => renderingMode;
    public double Volume
    {
        get => volume;
        set
        {
            Verify();
            if (!double.IsFinite(value) || value < 0 || value > 1) throw new ArgumentOutOfRangeException(nameof(value));
            if (volume == value) return;
            if (player is not null) player.Volume = value;
            volume = value;
            Notify();
        }
    }
    public bool IsMuted
    {
        get => muted;
        set { Verify(); if (muted == value) return; if (player is not null) player.IsMuted = value; muted = value; Notify(); }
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
            if (player is not null) player.PlaybackSession.PlaybackRate = clamped;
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
            if (player is not null) player.IsLoopingEnabled = value;
            Notify();
        }
    }

    public void Play()
    {
        Verify();
        var p = RequirePlayer();
        if (state == VideoPlaybackState.Ended)
        {
            if (!p.PlaybackSession.CanSeek) throw new NotSupportedException("The current source cannot be replayed.");
            Interlocked.Increment(ref playbackSessionGeneration);
            p.PlaybackSession.Position = TimeSpan.Zero;
            SetState(VideoPlaybackState.Paused);
        }
        playRequested = true;
        pauseRequested = false;
        stopped = false;
        p.Play();
        SyncPlaybackSession();
        Notify(nameof(CanPauseWhileOpening));
        UpdateTimerState();
    }

    public void Pause()
    {
        Verify();
        var p = RequirePlayer();
        if (!p.PlaybackSession.CanPause) throw new NotSupportedException("The current source cannot be paused.");
        playRequested = false;
        pauseRequested = true;
        p.Pause();
        stopped = false;
        SyncPlaybackSession();
        Notify(nameof(CanPauseWhileOpening));
        UpdateTimerState();
    }

    public void Stop()
    {
        Verify();
        var p = RequirePlayer();
        if (!p.PlaybackSession.CanSeek || !p.PlaybackSession.CanPause) throw new NotSupportedException("The current source cannot be stopped and rewound.");
        playRequested = false;
        pauseRequested = true;
        Interlocked.Increment(ref playbackSessionGeneration);
        p.Pause();
        p.PlaybackSession.Position = TimeSpan.Zero;
        stopped = true;
        SetPosition(TimeSpan.Zero);
        SetState(VideoPlaybackState.Stopped);
        Notify(nameof(CanPauseWhileOpening));
        UpdateTimerState();
    }

    public void Seek(TimeSpan value)
    {
        Verify();
        var session = RequirePlayer().PlaybackSession;
        if (!session.CanSeek) throw new NotSupportedException("The current source cannot be seeked.");
        if (value < TimeSpan.Zero || (Duration is { } d && value > d)) throw new ArgumentOutOfRangeException(nameof(value));
        Interlocked.Increment(ref playbackSessionGeneration);
        session.Position = value;
        stopped = false;
        if (state is VideoPlaybackState.Ended or VideoPlaybackState.Stopped) SetState(VideoPlaybackState.Paused);
        SetPosition(value);
        UpdateTimerState();
    }

    private MediaPlayer RequirePlayer() =>
        player is not null && state != VideoPlaybackState.Failed
            ? player
            : throw new InvalidOperationException("No playable source is loaded.");
    private void Verify() { Dispatcher.UIThread.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this); }
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private void SetRenderingMode(string value) { if (renderingMode == value) return; renderingMode = value; Notify(nameof(RenderingMode)); }
    private void SetState(VideoPlaybackState value) { if (state == value) return; state = value; Notify(nameof(State)); }
    private void SetPosition(TimeSpan value) { if (position == value) return; position = value; Notify(nameof(Position)); }
    private void SetDuration(TimeSpan? value) { if (duration == value) return; duration = value; Notify(nameof(Duration)); }
    private void SetBuffering(double value) { if (buffering == value) return; buffering = value; Notify(nameof(BufferingProgress)); }
    private void Post(int current, Action action) => Dispatcher.UIThread.Post(() => { if (!disposed && generation == current) action(); });

    private void Fail(string message, Exception? ex, VideoErrorCode code = VideoErrorCode.Unknown)
    {
        ReleaseSource();
        SetState(VideoPlaybackState.Failed);
        UpdateTimerState();
        Error?.Invoke(this, new VideoErrorEventArgs(
            string.IsNullOrWhiteSpace(message) ? "Windows media playback failed." : message,
            ex,
            code));
    }

    private static VideoErrorCode MapMediaPlayerError(MediaPlayerError error) => error switch
    {
        MediaPlayerError.NetworkError => VideoErrorCode.NetworkOrLoadFailed,
        MediaPlayerError.DecodingError => VideoErrorCode.DecodeFailed,
        MediaPlayerError.SourceNotSupported => VideoErrorCode.UnsupportedFormat,
        _ => VideoErrorCode.Unknown,
    };

    private static VideoErrorCode MapException(Exception ex) => ex switch
    {
        FileNotFoundException => VideoErrorCode.SourceNotFound,
        ArgumentException => VideoErrorCode.InvalidSource,
        _ => VideoErrorCode.Unknown,
    };

    private static string FormatMediaFailure(MediaPlayerError error, string? message, Exception? extendedError)
    {
        if (!string.IsNullOrWhiteSpace(message))
            return message;

        var summary = error switch
        {
            MediaPlayerError.NetworkError => "Windows media network error.",
            MediaPlayerError.DecodingError => "Windows media decoding failed.",
            MediaPlayerError.SourceNotSupported => "The media format or codec is not supported on Windows.",
            MediaPlayerError.Aborted => "Windows media playback was aborted.",
            _ => "Windows media playback failed.",
        };

        return extendedError is not null && !string.IsNullOrWhiteSpace(extendedError.Message)
            ? $"{summary} ({extendedError.Message})"
            : summary;
    }

    private void UpdateTimerState()
    {
        if (disposed || player is null || state is VideoPlaybackState.Empty or VideoPlaybackState.Failed or VideoPlaybackState.Ended or VideoPlaybackState.Stopped)
        {
            timer.Stop();
            return;
        }

        if (playRequested ||
            state is VideoPlaybackState.Opening or VideoPlaybackState.Playing ||
            (opened && player.PlaybackSession.PlaybackState is MediaPlaybackState.Playing or MediaPlaybackState.Buffering or MediaPlaybackState.Opening))
        {
            timer.Start();
        }
        else
        {
            timer.Stop();
        }
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (disposed || player is null || state == VideoPlaybackState.Failed)
        {
            timer.Stop();
            return;
        }

        try
        {
            SyncPlaybackSession();
            if (HasAvailableFrame())
                PumpFrame();
            UpdateTimerState();
        }
        catch (Exception ex) { Fail(ex.Message, ex); }
    }

    private void SyncPlaybackSession()
    {
        if (player is null || state == VideoPlaybackState.Failed) return;
        var session = player.PlaybackSession;
        SetPosition(session.Position);
        SetDuration(session.NaturalDuration > TimeSpan.Zero ? session.NaturalDuration : null);
        if (opened) SetBuffering(session.BufferingProgress);
        if (opened && state != VideoPlaybackState.Ended)
        {
            if (session.PlaybackState == MediaPlaybackState.Playing)
                playRequested = false;

            SetState(stopped ? VideoPlaybackState.Stopped : session.PlaybackState switch
            {
                MediaPlaybackState.Playing => VideoPlaybackState.Playing,
                MediaPlaybackState.Paused => playRequested ? state : VideoPlaybackState.Paused,
                MediaPlaybackState.Buffering => pauseRequested ? VideoPlaybackState.Paused : VideoPlaybackState.Opening,
                _ => state
            });
        }
    }

    private bool HasAvailableFrame()
    {
        var currentGen = Volatile.Read(ref generation);
        return currentGen != 0 && Volatile.Read(ref availableGeneration) == currentGen;
    }

    private bool TryConsumeAvailableFrame()
    {
        var currentGen = Volatile.Read(ref generation);
        return currentGen != 0 && Interlocked.CompareExchange(ref availableGeneration, 0, currentGen) == currentGen;
    }

    private void MarkFrameAvailableForCurrentSource()
    {
        var currentGen = Volatile.Read(ref generation);
        if (currentGen != 0 && player is not null)
            Volatile.Write(ref availableGeneration, currentGen);
    }

    private void ScheduleFramePump()
    {
        if (Interlocked.Exchange(ref framePumpScheduled, 1) == 0)
            Dispatcher.UIThread.Post(PumpFrame, DispatcherPriority.Render);
    }

    private void PumpFrame()
    {
        Interlocked.Exchange(ref framePumpScheduled, 0);
        if (disposed || player is null || state == VideoPlaybackState.Failed) return;
        try
        {
            var session = player.PlaybackSession;
            if (gpu is { IsReady: true } gpuSurface)
            {
                if (gpuSurface.CanSubmit && TryConsumeAvailableFrame())
                    gpuSurface.Submit(player, session.NaturalVideoWidth, session.NaturalVideoHeight);
            }
            else if (TryConsumeAvailableFrame())
            {
                CopyFrame(session.NaturalVideoWidth, session.NaturalVideoHeight);
            }
        }
        catch (Exception ex) { Fail(ex.Message, ex, VideoErrorCode.RenderFailed); }
    }

    private unsafe void CopyFrame(uint width, uint height)
    {
        if (width == 0 || height == 0) return;
        if (bitmap is null || bitmap.PixelSize.Width != width || bitmap.PixelSize.Height != height)
        {
            ReleaseFrames();
            var desc = new Texture2DDescription
            {
                Width = width, Height = height, MipLevels = 1, ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
            };
            target = device.CreateTexture2D(desc);
            desc.Usage = ResourceUsage.Staging;
            desc.BindFlags = BindFlags.None;
            desc.CPUAccessFlags = CpuAccessFlags.Read;
            staging = device.CreateTexture2D(desc);
            using var dxgi = target.QueryInterface<IDXGISurface>();
            Marshal.ThrowExceptionForHR(CreateDirect3D11SurfaceFromDXGISurface(dxgi.NativePointer, out var ptr));
            try { surface = WinRT.MarshalInterface<IDirect3DSurface>.FromAbi(ptr); }
            finally { Marshal.Release(ptr); }
            bitmap = new WriteableBitmap(new PixelSize(checked((int)width), checked((int)height)), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            Notify(nameof(Frame));
        }
        player!.CopyFrameToVideoSurface(surface!);
        context.CopyResource(staging!, target!);
        var mapped = context.Map(staging!, 0, MapMode.Read);
        try
        {
            using var fb = bitmap.Lock();
            if (mapped.RowPitch == fb.RowBytes)
            {
                var totalBytes = (long)fb.RowBytes * height;
                Buffer.MemoryCopy((void*)mapped.DataPointer, (void*)fb.Address, totalBytes, totalBytes);
            }
            else
            {
                for (int y = 0; y < height; y++)
                    Buffer.MemoryCopy((byte*)mapped.DataPointer + y * mapped.RowPitch, (byte*)fb.Address + y * fb.RowBytes, fb.RowBytes, width * 4);
            }
        }
        finally { context.Unmap(staging!, 0); }
        FrameChanged?.Invoke(this, EventArgs.Empty);
    }

    private (ID3D11Device Device, ID3D11DeviceContext Context)? AcquireDeviceForLuid(long targetLuid)
    {
        if (disposed) return null;
        if (deviceLuid == targetLuid)
            return (device, context);

        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
        {
            using (adapter)
            {
                if (adapter.Description1.Luid != targetLuid) continue;
                var (nextDevice, nextContext, nextLuid) = CreateDevice(adapter);
                ReleaseFrames();
                var oldContext = context;
                var oldDevice = device;
                device = nextDevice;
                context = nextContext;
                deviceLuid = nextLuid;
                if (pendingSurfaceClose.IsCompleted)
                {
                    oldContext.Dispose();
                    oldDevice.Dispose();
                }
                else
                {
                    _ = DisposeDeviceAfterAsync(pendingSurfaceClose, oldContext, oldDevice);
                }
                return (device, context);
            }
        }

        return null;
    }

    private static (ID3D11Device Device, ID3D11DeviceContext Context, long Luid) CreateDevice(IDXGIAdapter? adapter)
    {
        var driverType = adapter is null ? DriverType.Hardware : DriverType.Unknown;
        D3D11.D3D11CreateDevice(adapter, driverType, DeviceCreationFlags.BgraSupport,
            null!, out var createdDevice, out _, out var createdContext).CheckError();
        try
        {
            using var dxgiDevice = createdDevice.QueryInterface<IDXGIDevice>();
            dxgiDevice.GetAdapter(out var resolvedAdapter).CheckError();
            using (resolvedAdapter)
            {
                return (createdDevice, createdContext, resolvedAdapter.Description.Luid);
            }
        }
        catch
        {
            createdContext.Dispose();
            createdDevice.Dispose();
            throw;
        }
    }

    private void ReleaseFrames()
    {
        surface?.Dispose(); surface = null;
        staging?.Dispose(); staging = null;
        target?.Dispose(); target = null;
        bitmap?.Dispose(); bitmap = null;
        Notify(nameof(Frame));
        FrameChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ReleaseSource()
    {
        Interlocked.Increment(ref generation);
        Interlocked.Increment(ref playbackSessionGeneration);
        Volatile.Write(ref availableGeneration, 0);
        gpu?.Reset();
        opened = stopped = playRequested = pauseRequested = false;
        player?.Dispose(); player = null;
        mediaSource?.Dispose(); mediaSource = null;
        ReleaseFrames();
        Notify(nameof(CanPause));
        Notify(nameof(CanPauseWhileOpening));
        Notify(nameof(CanSeek));
    }

    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (disposed) return;
        disposed = true;
        timer.Stop();
        timer.Tick -= Tick;
        var closeTask = DetachVideoSurfaceCore();
        ReleaseSource();
        var oldContext = context;
        var oldDevice = device;
        if (closeTask.IsCompleted)
        {
            oldContext.Dispose();
            oldDevice.Dispose();
        }
        else
        {
            _ = DisposeDeviceAfterAsync(closeTask, oldContext, oldDevice);
        }
    }

    private Task TrackSurfaceClose(Task closeTask)
    {
        if (closeTask.IsCompleted)
            return pendingSurfaceClose;
        pendingSurfaceClose = pendingSurfaceClose.IsCompleted
            ? closeTask
            : Task.WhenAll(pendingSurfaceClose, closeTask);
        return pendingSurfaceClose;
    }

    private static async Task DisposeDeviceAfterAsync(Task closeTask, ID3D11DeviceContext oldContext, ID3D11Device oldDevice)
    {
        try { await closeTask; }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("GPU video shutdown failed: {0}", ex); }
        finally
        {
            oldContext.Dispose();
            oldDevice.Dispose();
        }
    }

    public void AttachVideoSurface(Visual host)
    {
        Verify();
        DetachVideoSurface();
        GpuVideoSurface? next = null;
        next = new GpuVideoSurface(host, AcquireDeviceForLuid,
            () =>
            {
                if (disposed || !ReferenceEquals(gpu, next)) return;
                ReleaseFrames();
                SetRenderingMode("GPU (D3D11 shared texture)");
                MarkFrameAvailableForCurrentSource();
                ScheduleFramePump();
            },
            () =>
            {
                if (disposed || !ReferenceEquals(gpu, next)) return;
                MarkFrameAvailableForCurrentSource();
                if (Interlocked.Exchange(ref framePumpScheduled, 1) == 0)
                    Dispatcher.UIThread.Post(PumpFrame, DispatcherPriority.Background);
            },
            () =>
            {
                if (disposed || !ReferenceEquals(gpu, next)) return;
                if (HasAvailableFrame())
                    ScheduleFramePump();
            },
            ex =>
            {
                if (disposed || !ReferenceEquals(gpu, next))
                {
                    System.Diagnostics.Trace.TraceError("GPU video cleanup failed: {0}", ex);
                    return;
                }
                gpu = null;
                TrackSurfaceClose(next!.CloseAsync());
                SetRenderingMode($"CPU fallback: {ex.Message}");
                MarkFrameAvailableForCurrentSource();
                ScheduleFramePump();
            });
        gpu = next;
        SetRenderingMode("CPU (initializing GPU interop)");
        next.Initialize();
    }

    public void UpdateVideoSurfaceLayout(Size size, Stretch stretch) => gpu?.SetLayout(size, stretch);

    public void DetachVideoSurface() => _ = DetachVideoSurfaceCore();

    private Task DetachVideoSurfaceCore()
    {
        var old = gpu;
        gpu = null;
        var closeTask = old?.CloseAsync() ?? Task.CompletedTask;
        var tracked = TrackSurfaceClose(closeTask);
        if (!disposed) SetRenderingMode("CPU (no video surface attached)");
        return tracked;
    }
}
