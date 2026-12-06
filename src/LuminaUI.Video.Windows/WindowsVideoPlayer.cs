using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Media;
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
    private readonly ID3D11Device device;
    private readonly ID3D11DeviceContext context;
    private readonly DispatcherTimer timer;
    private MediaPlayer? player;
    private MediaSource? mediaSource;
    private ID3D11Texture2D? target, staging;
    private IDirect3DSurface? surface;
    private WriteableBitmap? bitmap;
    private GpuVideoSurface? gpu;
    private string renderingMode = "CPU (no video surface attached)";
    private Uri? source;
    private VideoPlaybackState state;
    private TimeSpan position;
    private TimeSpan? duration;
    private double buffering;
    private double volume = 1;
    private bool muted, disposed, opened, stopped;
    private int available, generation;

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11SurfaceFromDXGISurface(IntPtr dxgiSurface, out IntPtr graphicsSurface);

    public WindowsVideoPlayer()
    {
        Dispatcher.UIThread.VerifyAccess();
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
            null!, out device, out _, out context).CheckError();
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        timer.Tick += Tick;
        timer.Start();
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
            if (value is null) { SetState(VideoPlaybackState.Empty); return; }
            try
            {
                if (!value.IsAbsoluteUri || !(value.IsFile || value.Scheme == Uri.UriSchemeHttp || value.Scheme == Uri.UriSchemeHttps))
                    throw new ArgumentException("Only absolute file, HTTP and HTTPS URIs are supported.");
                if (value.IsFile && !File.Exists(value.LocalPath))
                    throw new FileNotFoundException("Video file does not exist.", value.LocalPath);
                var current = Interlocked.Increment(ref generation);
                player = new MediaPlayer { IsVideoFrameServerEnabled = true, Volume = volume, IsMuted = muted };
                player.VideoFrameAvailable += (_, _) => { if (Volatile.Read(ref generation) == current) Interlocked.Exchange(ref available, 1); };
                player.MediaOpened += (_, _) => Post(current, () => { opened = true; SetState(VideoPlaybackState.Paused); Opened?.Invoke(this, EventArgs.Empty); });
                player.MediaEnded += (_, _) => Post(current, () => { SetState(VideoPlaybackState.Ended); Ended?.Invoke(this, EventArgs.Empty); });
                player.MediaFailed += (_, e) =>
                {
                    var message = e.ErrorMessage;
                    var exception = e.ExtendedErrorCode;
                    Post(current, () => Fail(message, exception));
                };
                mediaSource = MediaSource.CreateFromUri(value);
                SetState(VideoPlaybackState.Opening);
                player.Source = mediaSource;
            }
            catch (Exception ex) { Fail(ex.Message, ex); }
        }
    }

    public VideoPlaybackState State => state;
    public TimeSpan Position => position;
    public TimeSpan? Duration => duration;
    public double BufferingProgress => buffering;
    public Bitmap? Frame => bitmap;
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

    public void Play()
    {
        Verify();
        var p = RequirePlayer();
        if (state == VideoPlaybackState.Ended)
        {
            if (!p.PlaybackSession.CanSeek) throw new NotSupportedException("The current source cannot be replayed.");
            p.PlaybackSession.Position = TimeSpan.Zero;
            SetState(VideoPlaybackState.Paused);
        }
        p.Play();
        stopped = false;
    }
    public void Pause() { Verify(); var p = RequirePlayer(); if (!p.PlaybackSession.CanPause) throw new NotSupportedException("The current source cannot be paused."); p.Pause(); stopped = false; }
    public void Stop()
    {
        Verify();
        var p = RequirePlayer();
        if (!p.PlaybackSession.CanSeek || !p.PlaybackSession.CanPause) throw new NotSupportedException("The current source cannot be stopped and rewound.");
        p.Pause();
        p.PlaybackSession.Position = TimeSpan.Zero;
        stopped = true;
        SetPosition(TimeSpan.Zero);
        SetState(VideoPlaybackState.Stopped);
    }
    public void Seek(TimeSpan value)
    {
        Verify();
        var session = RequirePlayer().PlaybackSession;
        if (!session.CanSeek) throw new NotSupportedException("The current source cannot be seeked.");
        if (value < TimeSpan.Zero || (Duration is { } d && value > d)) throw new ArgumentOutOfRangeException(nameof(value));
        session.Position = value;
        stopped = false;
        if (state == VideoPlaybackState.Ended) SetState(VideoPlaybackState.Paused);
        SetPosition(value);
    }

    private MediaPlayer RequirePlayer() => player ?? throw new InvalidOperationException("No playable source is loaded.");
    private void Verify() { Dispatcher.UIThread.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this); }
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private void SetRenderingMode(string value) { if (renderingMode == value) return; renderingMode = value; Notify(nameof(RenderingMode)); }
    private void SetState(VideoPlaybackState value) { if (state == value) return; state = value; Notify(nameof(State)); }
    private void SetPosition(TimeSpan value) { if (position == value) return; position = value; Notify(nameof(Position)); }
    private void SetDuration(TimeSpan? value) { if (duration == value) return; duration = value; Notify(nameof(Duration)); }
    private void SetBuffering(double value) { if (buffering == value) return; buffering = value; Notify(nameof(BufferingProgress)); }
    private void Post(int current, Action action) => Dispatcher.UIThread.Post(() => { if (!disposed && generation == current) action(); });
    private void Fail(string message, Exception? ex)
    {
        SetState(VideoPlaybackState.Failed);
        Error?.Invoke(this, new VideoErrorEventArgs(string.IsNullOrWhiteSpace(message) ? "Windows media playback failed." : message, ex));
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (player is null || state == VideoPlaybackState.Failed) return;
        try
        {
            var session = player.PlaybackSession;
            SetPosition(session.Position);
            SetDuration(session.NaturalDuration > TimeSpan.Zero ? session.NaturalDuration : null);
            if (opened) SetBuffering(session.BufferingProgress);
            if (opened && state != VideoPlaybackState.Ended)
                SetState(stopped ? VideoPlaybackState.Stopped : session.PlaybackState switch
                {
                    MediaPlaybackState.Playing => VideoPlaybackState.Playing,
                    MediaPlaybackState.Paused => VideoPlaybackState.Paused,
                    MediaPlaybackState.Buffering => VideoPlaybackState.Opening,
                    _ => state
                });
            if (gpu is { IsReady: true } gpuSurface)
            {
                if (gpuSurface.CanSubmit && Interlocked.Exchange(ref available, 0) != 0)
                    gpuSurface.Submit(player, session.NaturalVideoWidth, session.NaturalVideoHeight);
            }
            else if (Interlocked.Exchange(ref available, 0) != 0)
                CopyFrame(session.NaturalVideoWidth, session.NaturalVideoHeight);
        }
        catch (Exception ex) { Fail(ex.Message, ex); }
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
            for (int y = 0; y < height; y++)
                Buffer.MemoryCopy((byte*)mapped.DataPointer + y * mapped.RowPitch, (byte*)fb.Address + y * fb.RowBytes, fb.RowBytes, width * 4);
        }
        finally { context.Unmap(staging!, 0); }
        FrameChanged?.Invoke(this, EventArgs.Empty);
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
        Interlocked.Exchange(ref available, 0);
        gpu?.Reset();
        opened = stopped = false;
        player?.Dispose(); player = null;
        mediaSource?.Dispose(); mediaSource = null;
        ReleaseFrames();
    }
    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (disposed) return;
        disposed = true;
        timer.Stop();
        timer.Tick -= Tick;
        DetachVideoSurface();
        ReleaseSource();
        context.Dispose();
        device.Dispose();
    }

    public void AttachVideoSurface(Visual host)
    {
        Verify();
        DetachVideoSurface();
        GpuVideoSurface? next = null;
        next = new GpuVideoSurface(host, device, context,
            () =>
            {
                if (disposed || !ReferenceEquals(gpu, next)) return;
                ReleaseFrames();
                SetRenderingMode("GPU (D3D11 shared texture)");
                Interlocked.Exchange(ref available, 1);
            },
            () => Interlocked.Exchange(ref available, 1),
            ex =>
            {
                if (disposed || !ReferenceEquals(gpu, next))
                {
                    System.Diagnostics.Trace.TraceError("GPU video cleanup failed: {0}", ex);
                    return;
                }
                gpu = null;
                next!.Close();
                SetRenderingMode($"CPU fallback: {ex.Message}");
                Interlocked.Exchange(ref available, 1);
            });
        gpu = next;
        SetRenderingMode("CPU (initializing GPU interop)");
        next.Initialize();
    }

    public void UpdateVideoSurfaceLayout(Size size, Stretch stretch) => gpu?.SetLayout(size, stretch);

    public void DetachVideoSurface()
    {
        var old = gpu;
        gpu = null;
        old?.Close();
        if (!disposed) SetRenderingMode("CPU (no video surface attached)");
    }
}
