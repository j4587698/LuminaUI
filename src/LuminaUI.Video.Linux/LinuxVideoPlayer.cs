using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LibVLCSharp.Shared;

namespace LuminaUI.Video.Linux;

/// <summary>Linux LibVLC player. All public members and events use the Avalonia UI thread.</summary>
public sealed unsafe class LinuxVideoPlayer : IVideoPlayer
{
    private static readonly Lazy<bool> NativeResolver = new(RegisterNativeResolver);
    private readonly LibVLC libVlc;
    private readonly MediaPlayer player;
    private readonly DispatcherTimer timer;
    private readonly object frameLock = new();
    private void* pixels;
    private void* displayedPixels;
    private int width, height, pitch;
    private int frameReady;
    private int playbackError;
    private int playbackEnded;
    private string? frameError;
    private float buffering;
    private double reportedBuffering;
    private Uri? source;
    private VideoPlaybackState state;
    private TimeSpan position;
    private TimeSpan? duration;
    private WriteableBitmap? bitmap;
    private double volume = 1;
    private bool muted, disposed, opened, ended, stopped;

    public LinuxVideoPlayer()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("The LibVLC backend is supported on Linux only.");

        try
        {
            _ = NativeResolver.Value;
            Core.Initialize();
            libVlc = new LibVLC();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or VLCException)
        {
            throw new InvalidOperationException("VLC/LibVLC 3 is unavailable. Install VLC and the LibVLC runtime and plugins for your Linux distribution.", ex);
        }

        MediaPlayer? createdPlayer = null;
        try
        {
            player = createdPlayer = new MediaPlayer(libVlc);
            player.SetVideoFormatCallbacks(ConfigureFrame, ReleaseFrame);
            player.SetVideoCallbacks(LockFrame, UnlockFrame, DisplayFrame);
            player.Buffering += OnBuffering;
            player.EncounteredError += OnEncounteredError;
            player.EndReached += OnEndReached;
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            timer.Tick += Tick;
            timer.Start();
        }
        catch
        {
            createdPlayer?.Dispose();
            libVlc.Dispose();
            throw;
        }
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
            player.Stop();
            player.Media = null;
            ClearBitmap();
            source = value;
            opened = ended = stopped = false;
            buffering = 0;
            reportedBuffering = 0;
            Interlocked.Exchange(ref frameReady, 0);
            Interlocked.Exchange(ref frameError, null);
            Interlocked.Exchange(ref playbackError, 0);
            Interlocked.Exchange(ref playbackEnded, 0);
            SetPosition(TimeSpan.Zero);
            SetDuration(null);
            Notify(nameof(BufferingProgress));
            Notify();
            if (value is null) { SetState(VideoPlaybackState.Empty); return; }
            try
            {
                if (!value.IsAbsoluteUri || !(value.IsFile || value.Scheme is "http" or "https"))
                    throw new ArgumentException("Only absolute file, HTTP and HTTPS URIs are supported.");
                if (value.IsFile && !File.Exists(value.LocalPath))
                    throw new FileNotFoundException("Video file does not exist.", value.LocalPath);
                using var media = new Media(libVlc, value);
                player.Media = media;
                SetState(VideoPlaybackState.Opening);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or VLCException)
            {
                Fail(ex.Message, ex);
            }
        }
    }

    public VideoPlaybackState State => state;
    public TimeSpan Position => position;
    public TimeSpan? Duration => duration;
    public double BufferingProgress => Math.Clamp(Volatile.Read(ref buffering) / 100.0, 0, 1);
    public Bitmap? Frame => bitmap;
    public string RenderingMode => "CPU (LibVLC video callbacks)";

    private static bool RegisterNativeResolver()
    {
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(LibVLC).Assembly, ResolveNativeLibrary);
            return true;
        }
        catch (InvalidOperationException)
        {
            // Another LibVLCSharp user already owns the assembly's resolver.
            return false;
        }
    }

    private static IntPtr ResolveNativeLibrary(string name, Assembly assembly, DllImportSearchPath? searchPath)
        => name == "libvlc" && NativeLibrary.TryLoad("libvlc.so.5", assembly, searchPath, out var handle)
            ? handle : IntPtr.Zero;

    public double Volume
    {
        get => volume;
        set
        {
            Verify();
            if (!double.IsFinite(value) || value is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(value));
            if (volume == value) return;
            player.Volume = (int)Math.Round(value * 100);
            volume = value;
            Notify();
        }
    }

    public bool IsMuted
    {
        get => muted;
        set { Verify(); if (muted == value) return; player.Mute = value; muted = value; Notify(); }
    }

    public void Play()
    {
        VerifySource();
        if (state == VideoPlaybackState.Ended)
        {
            player.Stop();
            ended = false;
            Interlocked.Exchange(ref playbackEnded, 0);
            SetPosition(TimeSpan.Zero);
            SetState(VideoPlaybackState.Opening);
        }
        stopped = false;
        if (!player.Play()) Fail("LibVLC could not start playback.", null);
    }

    public void Pause()
    {
        VerifySource();
        if (!player.CanPause) throw new NotSupportedException("The current source cannot be paused.");
        player.SetPause(true);
        stopped = false;
    }

    public void Stop()
    {
        VerifySource();
        if (state == VideoPlaybackState.Ended)
        {
            player.Stop();
            Interlocked.Exchange(ref playbackEnded, 0);
            stopped = true;
            ended = false;
            SetPosition(TimeSpan.Zero);
            SetState(VideoPlaybackState.Stopped);
            return;
        }
        if (!player.IsSeekable || !player.CanPause) throw new NotSupportedException("The current source cannot be stopped and rewound.");
        player.SetPause(true);
        player.Time = 0;
        stopped = true;
        ended = false;
        SetPosition(TimeSpan.Zero);
        SetState(VideoPlaybackState.Stopped);
    }

    public void Seek(TimeSpan value)
    {
        VerifySource();
        if (!player.IsSeekable) throw new NotSupportedException("The current source cannot be seeked.");
        if (value < TimeSpan.Zero || (duration is { } d && value > d)) throw new ArgumentOutOfRangeException(nameof(value));
        player.Time = (long)value.TotalMilliseconds;
        ended = stopped = false;
        Interlocked.Exchange(ref playbackEnded, 0);
        SetPosition(value);
        if (state == VideoPlaybackState.Ended) SetState(VideoPlaybackState.Paused);
    }

    private uint ConfigureFrame(ref IntPtr opaque, IntPtr chroma, ref uint frameWidth, ref uint frameHeight, ref uint pitches, ref uint lines)
    {
        try
        {
            if (frameWidth == 0 || frameHeight == 0 || frameWidth > 8192 || frameHeight > 8192)
                throw new InvalidOperationException("LibVLC returned unsupported video dimensions.");
            var rowBytes = checked(((int)frameWidth * 4 + 31) & ~31);
            var size = checked((nuint)(rowBytes * (long)frameHeight));
            if (size > 128u * 1024 * 1024)
                throw new InvalidOperationException("The LibVLC video frame exceeds the 128 MiB limit.");
            var buffer = NativeMemory.AlignedAlloc(size, 32);
            if (buffer is null) throw new OutOfMemoryException("Could not allocate a LibVLC video frame.");
            var displayed = NativeMemory.AlignedAlloc(size, 32);
            if (displayed is null)
            {
                NativeMemory.AlignedFree(buffer);
                throw new OutOfMemoryException("Could not allocate a LibVLC display frame.");
            }
            lock (frameLock)
            {
                NativeMemory.AlignedFree(pixels);
                NativeMemory.AlignedFree(displayedPixels);
                pixels = buffer;
                displayedPixels = displayed;
                width = (int)frameWidth;
                height = (int)frameHeight;
                pitch = rowBytes;
                Interlocked.Exchange(ref frameReady, 0);
            }
            Marshal.WriteByte(chroma, 0, (byte)'R');
            Marshal.WriteByte(chroma, 1, (byte)'V');
            Marshal.WriteByte(chroma, 2, (byte)'3');
            Marshal.WriteByte(chroma, 3, (byte)'2');
            pitches = (uint)rowBytes;
            lines = frameHeight;
            return 1;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OverflowException or OutOfMemoryException)
        {
            Interlocked.Exchange(ref frameError, ex.Message);
            return 0;
        }
    }

    private IntPtr LockFrame(IntPtr opaque, IntPtr planes)
    {
        Monitor.Enter(frameLock);
        Marshal.WriteIntPtr(planes, (IntPtr)pixels);
        return IntPtr.Zero;
    }

    private void UnlockFrame(IntPtr opaque, IntPtr picture, IntPtr planes) => Monitor.Exit(frameLock);
    private void DisplayFrame(IntPtr opaque, IntPtr picture)
    {
        lock (frameLock)
        {
            if (pixels is null || displayedPixels is null) return;
            var size = (long)pitch * height;
            Buffer.MemoryCopy(pixels, displayedPixels, size, size);
            Interlocked.Exchange(ref frameReady, 1);
        }
    }

    private void ReleaseFrame(ref IntPtr opaque)
    {
        lock (frameLock)
        {
            NativeMemory.AlignedFree(pixels);
            NativeMemory.AlignedFree(displayedPixels);
            pixels = null;
            displayedPixels = null;
            width = height = pitch = 0;
            Interlocked.Exchange(ref frameReady, 0);
        }
    }

    private void OnBuffering(object? sender, MediaPlayerBufferingEventArgs e) => Volatile.Write(ref buffering, e.Cache);
    private void OnEncounteredError(object? sender, EventArgs e) => Interlocked.Exchange(ref playbackError, 1);
    private void OnEndReached(object? sender, EventArgs e) => Interlocked.Exchange(ref playbackEnded, 1);

    private void Tick(object? sender, EventArgs e)
    {
        if (disposed || source is null || state == VideoPlaybackState.Failed) return;
        if (Interlocked.Exchange(ref frameError, null) is { } error) { Fail(error, null); return; }
        if (Interlocked.Exchange(ref playbackError, 0) != 0)
        {
            Fail("LibVLC could not play the video. Check the source, network and installed VLC plugins.", null);
            return;
        }
        if (Interlocked.Exchange(ref frameReady, 0) != 0)
        {
            try { UpdateBitmap(); }
            catch (Exception ex) when (ex is OutOfMemoryException or ArgumentException or InvalidOperationException)
            {
                Fail("Could not display the LibVLC video frame.", ex);
                return;
            }
        }
        SetPosition(TimeSpan.FromMilliseconds(Math.Max(0, player.Time)));
        SetDuration(player.Length > 0 ? TimeSpan.FromMilliseconds(player.Length) : null);
        var currentBuffering = BufferingProgress;
        if (reportedBuffering != currentBuffering)
        {
            reportedBuffering = currentBuffering;
            Notify(nameof(BufferingProgress));
        }
        if (Interlocked.Exchange(ref playbackEnded, 0) != 0)
        {
            SetState(VideoPlaybackState.Ended);
            if (!ended) { ended = true; Ended?.Invoke(this, EventArgs.Empty); }
            return;
        }
        switch (player.State)
        {
            case VLCState.Opening:
            case VLCState.Buffering:
                SetState(VideoPlaybackState.Opening);
                break;
            case VLCState.Playing:
            case VLCState.Paused:
                if (!opened) { opened = true; Opened?.Invoke(this, EventArgs.Empty); }
                SetState(stopped ? VideoPlaybackState.Stopped : player.State == VLCState.Playing ? VideoPlaybackState.Playing : VideoPlaybackState.Paused);
                break;
            case VLCState.Ended:
                SetState(VideoPlaybackState.Ended);
                if (!ended) { ended = true; Ended?.Invoke(this, EventArgs.Empty); }
                break;
            case VLCState.Error:
                Fail("LibVLC could not play the video. Check the source, network and installed VLC plugins.", null);
                break;
        }
    }

    private void UpdateBitmap()
    {
        lock (frameLock)
        {
            if (displayedPixels is null || width <= 0 || height <= 0) return;
            if (bitmap is null || bitmap.PixelSize.Width != width || bitmap.PixelSize.Height != height)
            {
                bitmap?.Dispose();
                bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            }
            using var target = bitmap.Lock();
            for (var y = 0; y < height; y++)
                Buffer.MemoryCopy((byte*)displayedPixels + y * pitch, (byte*)target.Address + y * target.RowBytes, target.RowBytes, width * 4);
        }
        FrameChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearBitmap()
    {
        if (bitmap is null) return;
        bitmap.Dispose();
        bitmap = null;
        FrameChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Verify() { Dispatcher.UIThread.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this); }
    private void VerifySource() { Verify(); if (source is null || state == VideoPlaybackState.Failed) throw new InvalidOperationException("No playable source is loaded."); }
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private void SetState(VideoPlaybackState value) { if (state != value) { state = value; Notify(nameof(State)); } }
    private void SetPosition(TimeSpan value) { if (position != value) { position = value; Notify(nameof(Position)); } }
    private void SetDuration(TimeSpan? value) { if (duration != value) { duration = value; Notify(nameof(Duration)); } }
    private void Fail(string message, Exception? ex)
    {
        player.Stop();
        SetState(VideoPlaybackState.Failed);
        Error?.Invoke(this, new VideoErrorEventArgs(message, ex));
    }

    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (disposed) return;
        disposed = true;
        timer.Stop();
        player.Stop();
        player.Buffering -= OnBuffering;
        player.EncounteredError -= OnEncounteredError;
        player.EndReached -= OnEndReached;
        player.Dispose();
        libVlc.Dispose();
        ClearBitmap();
        lock (frameLock)
        {
            NativeMemory.AlignedFree(pixels);
            NativeMemory.AlignedFree(displayedPixels);
            pixels = null;
            displayedPixels = null;
        }
    }
}
