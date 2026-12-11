using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LibVLCSharp.Shared;

namespace LuminaUI.Video.Linux;

/// <summary>Linux LibVLC player. All public members and events use the Avalonia UI thread.</summary>
public sealed unsafe class LinuxVideoPlayer : IVideoPlayer, IVisualVideoPlayer
{
    private static readonly Lazy<bool> NativeResolver = new(RegisterNativeResolver);
    private readonly LibVLC libVlc;
    private readonly MediaPlayer player;
    private readonly DispatcherTimer timer;
    // Strict lock ordering when both are taken: displayLock -> swapLock.
    // LibVLC video callbacks only ever take swapLock for nanosecond pointer swaps.
    private readonly object displayLock = new();
    private readonly object swapLock = new();
    private LinuxVideoVisual? visual;
    private void* writeBuffer;
    private void* readyBuffer;
    private void* readBuffer;
    private int width, height, visibleWidth, visibleHeight;
    private int pitch, uvPitch, ySizeBytes, uvSizeBytes;
    private bool bufferIsYuv;
    private bool hasNewFrame;
    private bool hasDisplayedFrame;
    private int framePumpScheduled;
    private int pausedFramesAllowed;
    private volatile bool suppressPausedRedraws;
    private volatile bool preferGpuYuv;
    private int playbackError;
    private int playbackEnded;
    private string? frameError;
    private float buffering;
    private double reportedBuffering;
    private Uri? source;
    private VideoPlaybackState state;
    private TimeSpan position;
    private TimeSpan? duration;
    private TimeSpan? pendingSeek;
    private WriteableBitmap? bitmap;
    private string renderingMode = "CPU (LibVLC triple-buffered callbacks)";
    private double volume = 1;
    private bool muted, audioSettingsApplied, disposed, opened, ended, stopped;

    public delegate bool YuvFrameCallback(
        void* yPtr, void* uPtr, void* vPtr,
        int width, int height, int visibleWidth, int visibleHeight,
        int yPitch, int uvPitch, bool hasNewFrame);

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
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += Tick;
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
            opened = ended = stopped = audioSettingsApplied = false;
            pendingSeek = null;
            buffering = 0;
            reportedBuffering = 0;
            suppressPausedRedraws = false;
            Interlocked.Exchange(ref pausedFramesAllowed, 1);
            lock (swapLock)
            {
                hasNewFrame = false;
                hasDisplayedFrame = false;
            }
            visual?.NotifyFrameAvailable();
            Interlocked.Exchange(ref frameError, null);
            Interlocked.Exchange(ref playbackError, 0);
            Interlocked.Exchange(ref playbackEnded, 0);
            SetPosition(TimeSpan.Zero);
            SetDuration(null);
            Notify(nameof(BufferingProgress));
            Notify();
            if (value is null)
            {
                SetState(VideoPlaybackState.Empty);
                UpdateTimerState();
                return;
            }
            try
            {
                if (!value.IsAbsoluteUri || !(value.IsFile || value.Scheme is "http" or "https"))
                    throw new ArgumentException("Only absolute file, HTTP and HTTPS URIs are supported.");
                if (value.IsFile && !File.Exists(value.LocalPath))
                    throw new FileNotFoundException("Video file does not exist.", value.LocalPath);
                using var media = new Media(libVlc, value);
                player.Media = media;
                SetState(VideoPlaybackState.Stopped);
                UpdateTimerState();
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
    public bool CanPause => source is not null && player.CanPause;
    public bool CanSeek => source is not null && player.IsSeekable;
    public string RenderingMode => renderingMode;

    public Control CreateVideoVisual()
    {
        Verify();
        visual?.ReleaseResources();
        visual = new LinuxVideoVisual(this);
        return visual;
    }

    public void SetVideoStretch(Stretch stretch)
    {
        Verify();
        if (visual is not null) visual.Stretch = stretch;
    }

    public void DetachVideoVisual()
    {
        if (disposed) return;
        visual?.ReleaseResources();
        visual = null;
        preferGpuYuv = false;
    }

    internal void SetGpuYuvEnabled(bool enabled)
    {
        if (disposed) return;
        preferGpuYuv = enabled;
        if (!enabled)
            SetRenderingMode("CPU (LibVLC triple-buffered callbacks)");
    }

    internal bool WithLockedYuvFrame(YuvFrameCallback callback)
    {
        lock (displayLock)
        {
            void* src;
            int w, h, visW, visH, yP, uvP, ySz, uvSz;
            bool isNew;
            lock (swapLock)
            {
                if (!bufferIsYuv || readBuffer is null || readyBuffer is null || width <= 0 || height <= 0)
                    return false;

                isNew = hasNewFrame;
                if (hasNewFrame)
                {
                    var tmp = readBuffer;
                    readBuffer = readyBuffer;
                    readyBuffer = tmp;
                    hasNewFrame = false;
                    hasDisplayedFrame = true;
                }
                else if (!hasDisplayedFrame)
                {
                    return false;
                }

                src = readBuffer;
                w = width;
                h = height;
                visW = visibleWidth > 0 ? visibleWidth : w;
                visH = visibleHeight > 0 ? visibleHeight : h;
                yP = pitch;
                uvP = uvPitch;
                ySz = ySizeBytes;
                uvSz = uvSizeBytes;
            }

            var basePtr = (byte*)src;
            return callback(basePtr, basePtr + ySz, basePtr + ySz + uvSz, w, h, visW, visH, yP, uvP, isNew);
        }
    }

    private static bool RegisterNativeResolver()
    {
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(LibVLC).Assembly, ResolveNativeLibrary);
            return true;
        }
        catch (InvalidOperationException)
        {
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
            volume = value;
            player.Volume = (int)Math.Round(value * 100);
            Notify();
        }
    }

    public bool IsMuted
    {
        get => muted;
        set { Verify(); if (muted == value) return; muted = value; player.Mute = value; Notify(); }
    }

    public void Play()
    {
        VerifySource();
        if (state == VideoPlaybackState.Ended)
        {
            player.Stop();
            ended = false;
            audioSettingsApplied = false;
            Interlocked.Exchange(ref playbackEnded, 0);
            SetPosition(TimeSpan.Zero);
            SetState(VideoPlaybackState.Opening);
        }
        else if (state == VideoPlaybackState.Stopped && !opened)
        {
            SetState(VideoPlaybackState.Opening);
        }
        stopped = false;
        suppressPausedRedraws = false;
        if (!player.Play())
        {
            Fail("LibVLC could not start playback.", null);
            return;
        }
        ApplyAudioSettings();
        timer.Start();
    }

    public void Pause()
    {
        VerifySource();
        if (!player.CanPause) throw new NotSupportedException("The current source cannot be paused.");
        player.SetPause(true);
        stopped = false;
        suppressPausedRedraws = true;
        Interlocked.Exchange(ref pausedFramesAllowed, 0);
        SetState(VideoPlaybackState.Paused);
        UpdateTimerState();
    }

    public void Stop()
    {
        VerifySource();
        pendingSeek = null;
        suppressPausedRedraws = true;
        Interlocked.Exchange(ref pausedFramesAllowed, 0);
        if (state == VideoPlaybackState.Ended || !opened)
        {
            player.Stop();
            Interlocked.Exchange(ref playbackEnded, 0);
            stopped = true;
            ended = false;
            SetPosition(TimeSpan.Zero);
            SetState(VideoPlaybackState.Stopped);
            UpdateTimerState();
            return;
        }
        if (!player.IsSeekable || !player.CanPause) throw new NotSupportedException("The current source cannot be stopped and rewound.");
        player.SetPause(true);
        player.Time = 0;
        Interlocked.Exchange(ref pausedFramesAllowed, 1);
        stopped = true;
        ended = false;
        SetPosition(TimeSpan.Zero);
        SetState(VideoPlaybackState.Stopped);
        UpdateTimerState();
    }

    public void Seek(TimeSpan value)
    {
        VerifySource();
        if (value < TimeSpan.Zero || (duration is { } d && value > d)) throw new ArgumentOutOfRangeException(nameof(value));
        if (state == VideoPlaybackState.Ended)
        {
            player.Stop();
            ended = stopped = audioSettingsApplied = false;
            suppressPausedRedraws = false;
            Interlocked.Exchange(ref playbackEnded, 0);
            pendingSeek = value;
            SetPosition(value);
            SetState(VideoPlaybackState.Opening);
            if (!player.Play())
            {
                pendingSeek = null;
                Fail("LibVLC could not restart playback for seeking.", null);
                return;
            }
            timer.Start();
            return;
        }
        if (!player.IsSeekable) throw new NotSupportedException("The current source cannot be seeked.");
        pendingSeek = null;
        Interlocked.Exchange(ref pausedFramesAllowed, 1);
        player.Time = (long)value.TotalMilliseconds;
        ended = stopped = false;
        Interlocked.Exchange(ref playbackEnded, 0);
        SetPosition(value);
    }

    private uint ConfigureFrame(ref IntPtr opaque, IntPtr chroma, ref uint frameWidth, ref uint frameHeight, ref uint pitches, ref uint lines)
    {
        void* b0 = null;
        void* b1 = null;
        void* b2 = null;
        try
        {
            if (frameWidth == 0 || frameHeight == 0 || frameWidth > 8192 || frameHeight > 8192)
                throw new InvalidOperationException("LibVLC returned unsupported video dimensions.");

            uint visW = frameWidth, visH = frameHeight;
            if (player.Size(0, ref visW, ref visH) && visW > 0 && visH > 0)
            {
                visW = Math.Min(visW, frameWidth);
                visH = Math.Min(visH, frameHeight);
            }
            else
            {
                visW = frameWidth;
                visH = frameHeight;
            }

            bool useYuv = preferGpuYuv && visual is not null;
            int yP, uvP, ySz, uvSz;
            int allocW, allocH;
            nuint totalSize;

            if (useYuv)
            {
                allocW = checked((int)((frameWidth + 1) & ~1u));
                allocH = checked((int)((frameHeight + 1) & ~1u));
                int uvW = allocW / 2;
                int uvH = allocH / 2;
                yP = checked((allocW + 31) & ~31);
                uvP = checked((uvW + 31) & ~31);
                ySz = checked(yP * allocH);
                uvSz = checked(uvP * uvH);
                totalSize = checked((nuint)((long)ySz + 2L * uvSz));
            }
            else
            {
                allocW = (int)frameWidth;
                allocH = (int)frameHeight;
                yP = checked(((int)frameWidth * 4 + 31) & ~31);
                uvP = 0;
                ySz = checked(yP * allocH);
                uvSz = 0;
                totalSize = checked((nuint)ySz);
            }

            if (totalSize > 128u * 1024 * 1024)
                throw new InvalidOperationException("The LibVLC video frame exceeds the 128 MiB limit.");

            b0 = NativeMemory.AlignedAlloc(totalSize, 32);
            b1 = NativeMemory.AlignedAlloc(totalSize, 32);
            b2 = NativeMemory.AlignedAlloc(totalSize, 32);
            if (b0 is null || b1 is null || b2 is null)
                throw new OutOfMemoryException("Could not allocate LibVLC video frame buffers.");

            lock (displayLock)
            {
                lock (swapLock)
                {
                    FreeBuffersLocked();
                    writeBuffer = b0;
                    readyBuffer = b1;
                    readBuffer = b2;
                    b0 = b1 = b2 = null;
                    width = allocW;
                    height = allocH;
                    visibleWidth = (int)visW;
                    visibleHeight = (int)visH;
                    pitch = yP;
                    uvPitch = uvP;
                    ySizeBytes = ySz;
                    uvSizeBytes = uvSz;
                    bufferIsYuv = useYuv;
                    hasNewFrame = false;
                    hasDisplayedFrame = false;
                }
            }

            if (useYuv)
            {
                Marshal.WriteByte(chroma, 0, (byte)'I');
                Marshal.WriteByte(chroma, 1, (byte)'4');
                Marshal.WriteByte(chroma, 2, (byte)'2');
                Marshal.WriteByte(chroma, 3, (byte)'0');
                fixed (uint* pPitches = &pitches)
                fixed (uint* pLines = &lines)
                {
                    pPitches[0] = (uint)yP;
                    pPitches[1] = (uint)uvP;
                    pPitches[2] = (uint)uvP;
                    pLines[0] = (uint)allocH;
                    pLines[1] = (uint)(allocH / 2);
                    pLines[2] = (uint)(allocH / 2);
                }
                Dispatcher.UIThread.Post(() =>
                {
                    if (!disposed) SetRenderingMode("GPU (Skia OpenGL I420 shader)");
                });
            }
            else
            {
                Marshal.WriteByte(chroma, 0, (byte)'R');
                Marshal.WriteByte(chroma, 1, (byte)'V');
                Marshal.WriteByte(chroma, 2, (byte)'3');
                Marshal.WriteByte(chroma, 3, (byte)'2');
                pitches = (uint)yP;
                lines = frameHeight;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!disposed) SetRenderingMode("CPU (LibVLC triple-buffered callbacks)");
                });
            }

            return 1;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OverflowException or OutOfMemoryException)
        {
            if (b0 is not null) NativeMemory.AlignedFree(b0);
            if (b1 is not null) NativeMemory.AlignedFree(b1);
            if (b2 is not null) NativeMemory.AlignedFree(b2);
            Interlocked.Exchange(ref frameError, ex.Message);
            ScheduleFramePump();
            return 0;
        }
    }

    private IntPtr LockFrame(IntPtr opaque, IntPtr planes)
    {
        void* target;
        bool isYuv;
        int ySz, uvSz;
        lock (swapLock)
        {
            target = writeBuffer;
            isYuv = bufferIsYuv;
            ySz = ySizeBytes;
            uvSz = uvSizeBytes;
        }

        if (isYuv && target is not null)
        {
            var basePtr = (byte*)target;
            var planePtrs = (IntPtr*)planes;
            planePtrs[0] = (IntPtr)basePtr;
            planePtrs[1] = (IntPtr)(basePtr + ySz);
            planePtrs[2] = (IntPtr)(basePtr + ySz + uvSz);
        }
        else
        {
            Marshal.WriteIntPtr(planes, (IntPtr)target);
        }

        return (IntPtr)target;
    }

    private void UnlockFrame(IntPtr opaque, IntPtr picture, IntPtr planes)
    {
        // Intentionally lock-free: LibVLC may call lock/unlock across threads.
    }

    private void DisplayFrame(IntPtr opaque, IntPtr picture)
    {
        // LibVLC's vmem vout periodically re-displays the static paused picture (~13 Hz).
        // Skip redundant swaps and UI redraws while paused unless a seek/stop requested a refresh.
        if (suppressPausedRedraws && Interlocked.Exchange(ref pausedFramesAllowed, 0) == 0)
            return;

        bool scheduled;
        lock (swapLock)
        {
            if (writeBuffer is null || readyBuffer is null) return;
            var tmp = writeBuffer;
            writeBuffer = readyBuffer;
            readyBuffer = tmp;
            hasNewFrame = true;
            scheduled = true;
        }
        if (scheduled) ScheduleFramePump();
    }

    private void ReleaseFrame(ref IntPtr opaque)
    {
        lock (displayLock)
        {
            lock (swapLock)
            {
                FreeBuffersLocked();
                width = height = visibleWidth = visibleHeight = pitch = uvPitch = ySizeBytes = uvSizeBytes = 0;
                bufferIsYuv = false;
                hasNewFrame = false;
                hasDisplayedFrame = false;
            }
        }
    }

    private void FreeBuffersLocked()
    {
        if (writeBuffer is not null) { NativeMemory.AlignedFree(writeBuffer); writeBuffer = null; }
        if (readyBuffer is not null) { NativeMemory.AlignedFree(readyBuffer); readyBuffer = null; }
        if (readBuffer is not null) { NativeMemory.AlignedFree(readBuffer); readBuffer = null; }
    }

    private void OnBuffering(object? sender, MediaPlayerBufferingEventArgs e) => Volatile.Write(ref buffering, e.Cache);
    private void OnEncounteredError(object? sender, EventArgs e)
    {
        Interlocked.Exchange(ref playbackError, 1);
        ScheduleFramePump();
    }
    private void OnEndReached(object? sender, EventArgs e)
    {
        Interlocked.Exchange(ref playbackEnded, 1);
        ScheduleFramePump();
    }

    private void ScheduleFramePump()
    {
        if (Interlocked.Exchange(ref framePumpScheduled, 1) == 0)
            Dispatcher.UIThread.Post(PumpFrame, DispatcherPriority.Render);
    }

    private void PumpFrame()
    {
        Interlocked.Exchange(ref framePumpScheduled, 0);
        if (disposed || source is null || state == VideoPlaybackState.Failed) return;
        if (CheckPendingErrorsAndEnd()) return;

        bool isYuv;
        lock (swapLock) isYuv = bufferIsYuv;

        if (isYuv)
        {
            visual?.NotifyFrameAvailable();
            FrameChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        try { UpdateBitmap(); }
        catch (Exception ex) when (ex is OutOfMemoryException or ArgumentException or InvalidOperationException)
        {
            Fail("Could not display the LibVLC video frame.", ex);
        }
    }

    private bool CheckPendingErrorsAndEnd()
    {
        if (Interlocked.Exchange(ref frameError, null) is { } error)
        {
            Fail(error, null);
            return true;
        }
        if (Interlocked.Exchange(ref playbackError, 0) != 0)
        {
            Fail("LibVLC could not play the video. Check the source, network and installed VLC plugins.", null);
            return true;
        }
        if (Interlocked.Exchange(ref playbackEnded, 0) != 0)
        {
            pendingSeek = null;
            suppressPausedRedraws = true;
            SetState(VideoPlaybackState.Ended);
            UpdateTimerState();
            if (!ended) { ended = true; Ended?.Invoke(this, EventArgs.Empty); }
            return true;
        }
        return false;
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (disposed || source is null || state == VideoPlaybackState.Failed)
        {
            timer.Stop();
            return;
        }
        if (CheckPendingErrorsAndEnd()) return;
        SetPosition(TimeSpan.FromMilliseconds(Math.Max(0, player.Time)));
        SetDuration(player.Length > 0 ? TimeSpan.FromMilliseconds(player.Length) : null);
        var currentBuffering = BufferingProgress;
        if (reportedBuffering != currentBuffering)
        {
            reportedBuffering = currentBuffering;
            Notify(nameof(BufferingProgress));
        }
        switch (player.State)
        {
            case VLCState.Opening:
            case VLCState.Buffering:
                SetState(VideoPlaybackState.Opening);
                break;
            case VLCState.Playing:
            case VLCState.Paused:
                if (!audioSettingsApplied)
                {
                    ApplyAudioSettings();
                    audioSettingsApplied = true;
                }
                if (pendingSeek is { } targetSeek && player.IsSeekable)
                {
                    pendingSeek = null;
                    player.Time = (long)targetSeek.TotalMilliseconds;
                }
                if (!opened)
                {
                    opened = true;
                    Notify(nameof(CanPause));
                    Notify(nameof(CanSeek));
                    Opened?.Invoke(this, EventArgs.Empty);
                }
                var nextState = stopped ? VideoPlaybackState.Stopped
                    : player.State == VLCState.Playing ? VideoPlaybackState.Playing
                    : VideoPlaybackState.Paused;
                suppressPausedRedraws = nextState is VideoPlaybackState.Paused or VideoPlaybackState.Stopped;
                SetState(nextState);
                break;
            case VLCState.Ended:
                pendingSeek = null;
                suppressPausedRedraws = true;
                SetState(VideoPlaybackState.Ended);
                if (!ended) { ended = true; Ended?.Invoke(this, EventArgs.Empty); }
                break;
            case VLCState.Error:
                Fail("LibVLC could not play the video. Check the source, network and installed VLC plugins.", null);
                break;
        }
        UpdateTimerState();
    }

    private void ApplyAudioSettings()
    {
        player.Volume = (int)Math.Round(volume * 100);
        player.Mute = muted;
    }

    private void UpdateTimerState()
    {
        if (disposed || source is null || state is VideoPlaybackState.Empty or VideoPlaybackState.Failed or VideoPlaybackState.Ended or VideoPlaybackState.Stopped)
        {
            timer.Stop();
            return;
        }

        if (state is VideoPlaybackState.Opening or VideoPlaybackState.Playing || pendingSeek is not null)
            timer.Start();
        else
            timer.Stop();
    }

    private void UpdateBitmap()
    {
        bool updated = false;
        lock (displayLock)
        {
            void* src;
            int visW, visH, p;
            lock (swapLock)
            {
                if (bufferIsYuv || !hasNewFrame || readyBuffer is null || readBuffer is null || width <= 0 || height <= 0)
                    return;
                var tmp = readBuffer;
                readBuffer = readyBuffer;
                readyBuffer = tmp;
                hasNewFrame = false;
                hasDisplayedFrame = true;
                src = readBuffer;
                visW = visibleWidth > 0 ? visibleWidth : width;
                visH = visibleHeight > 0 ? visibleHeight : height;
                p = pitch;
            }

            if (bitmap is null || bitmap.PixelSize.Width != visW || bitmap.PixelSize.Height != visH)
            {
                bitmap?.Dispose();
                bitmap = new WriteableBitmap(new PixelSize(visW, visH), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                Notify(nameof(Frame));
            }
            using var target = bitmap.Lock();
            if (p == target.RowBytes)
            {
                var totalBytes = (long)p * visH;
                Buffer.MemoryCopy(src, (void*)target.Address, totalBytes, totalBytes);
            }
            else
            {
                for (var y = 0; y < visH; y++)
                    Buffer.MemoryCopy((byte*)src + y * p, (byte*)target.Address + y * target.RowBytes, target.RowBytes, visW * 4);
            }
            updated = true;
        }
        if (updated) FrameChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearBitmap()
    {
        if (bitmap is null) return;
        bitmap.Dispose();
        bitmap = null;
        Notify(nameof(Frame));
        FrameChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Verify() { Dispatcher.UIThread.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this); }
    private void VerifySource() { Verify(); if (source is null || state == VideoPlaybackState.Failed) throw new InvalidOperationException("No playable source is loaded."); }
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private void SetRenderingMode(string value) { if (renderingMode != value) { renderingMode = value; Notify(nameof(RenderingMode)); } }
    private void SetState(VideoPlaybackState value) { if (state != value) { state = value; Notify(nameof(State)); } }
    private void SetPosition(TimeSpan value) { if (position != value) { position = value; Notify(nameof(Position)); } }
    private void SetDuration(TimeSpan? value) { if (duration != value) { duration = value; Notify(nameof(Duration)); } }
    private void Fail(string message, Exception? ex)
    {
        pendingSeek = null;
        suppressPausedRedraws = true;
        player.Stop();
        SetState(VideoPlaybackState.Failed);
        UpdateTimerState();
        Error?.Invoke(this, new VideoErrorEventArgs(message, ex));
    }

    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (disposed) return;
        disposed = true;
        timer.Stop();
        timer.Tick -= Tick;
        visual?.ReleaseResources();
        visual = null;
        player.Stop();
        player.Buffering -= OnBuffering;
        player.EncounteredError -= OnEncounteredError;
        player.EndReached -= OnEndReached;
        player.Dispose();
        libVlc.Dispose();
        ClearBitmap();
        lock (displayLock)
        {
            lock (swapLock)
            {
                FreeBuffersLocked();
            }
        }
    }
}
