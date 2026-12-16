using System.ComponentModel;
using System.Runtime.CompilerServices;
using AVFoundation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CoreAnimation;
using CoreFoundation;
using CoreMedia;
using CoreVideo;
using Foundation;

namespace LuminaUI.Video.Apple;

/// <summary>AVFoundation player for iOS and macOS. Public members use the Avalonia UI thread.</summary>
public sealed class AppleVideoPlayer : IVideoPlayer, IVisualVideoPlayer
{
    private enum OutputMode
    {
        MetalNv12,
        MetalBgra,
        CpuBgra
    }

    private static readonly TimeSpan StatusPollInterval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan HeadlessFramePollInterval = TimeSpan.FromMilliseconds(33);

    private readonly DispatcherTimer timer;
    private readonly List<IDisposable> kvoObservers = new();
    private readonly bool forceCpu;
    private readonly bool preferBgra;

    private AppleVideoVisual? visual;
    private AVPlayer? player;
    private AVPlayerItem? item;
    private AVPlayerItemVideoOutput? output;
    private OutputPullDelegate? outputDelegate;
    private NSObject? endObserver;
    private NSObject? failedToEndObserver;
    private WriteableBitmap? bitmap;

    private OutputMode outputMode;
    private string renderingMode;
    private Uri? source;
    private VideoPlaybackState state;
    private TimeSpan position;
    private TimeSpan? duration;
    private double buffering;
    private double volume = 1.0;
    private double playbackRate = 1.0;
    private double displayWidth;
    private double displayHeight;
    private bool muted;
    private bool isLooping;
    private bool disposed;
    private bool opened;
    private bool ended;
    private bool stopped;
    private bool pauseRequested;
    private bool nv12Unsupported;
    private bool metalUnavailable;
    private string? metalFallbackReason;
    private bool hasTopLevel;
    private bool restartingForLoop;
    private bool restartingFromEnded;
    private int pendingSeekCount;
    private int generation;
    private int seekGeneration;

    public AppleVideoPlayer()
    {
        Dispatcher.UIThread.VerifyAccess();
        forceCpu = Environment.GetEnvironmentVariable("LUMINA_APPLE_FORCE_CPU") == "1";
        preferBgra = string.Equals(
            Environment.GetEnvironmentVariable("LUMINA_APPLE_PIXEL_FORMAT"),
            "bgra",
            StringComparison.OrdinalIgnoreCase);

        outputMode = OutputMode.CpuBgra;
        renderingMode = forceCpu
            ? "CPU (forced)"
            : "CPU (no video visual attached)";

        timer = new DispatcherTimer { Interval = StatusPollInterval };
        timer.Tick += OnStatusTick;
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
            ClearBitmap();
            visual?.ClearFrame();
            source = value;
            opened = ended = stopped = pauseRequested = false;
            displayWidth = displayHeight = 0;
            SetPosition(TimeSpan.Zero);
            SetDuration(null);
            SetBuffering(0);
            Notify();
            Notify(nameof(CanPause));
            Notify(nameof(CanPauseWhileOpening));
            Notify(nameof(CanSeek));
            if (disposed) return;
            if (value is null)
            {
                SetState(VideoPlaybackState.Empty);
                UpdateLoops();
                return;
            }

            try
            {
                if (!value.IsAbsoluteUri || !(value.IsFile || value.Scheme is "http" or "https"))
                    throw new ArgumentException("Only absolute file, HTTP and HTTPS URIs are supported.");
                if (value.IsFile && !File.Exists(value.LocalPath))
                    throw new FileNotFoundException("Video file does not exist.", value.LocalPath);

                var current = Interlocked.Increment(ref generation);
                var url = value.IsFile ? NSUrl.FromFilename(value.LocalPath) : new NSUrl(value.AbsoluteUri);
                item = new AVPlayerItem(url);
                AttachVideoOutput(item);

                player = new AVPlayer(item)
                {
                    Volume = (float)volume,
                    Muted = muted
                };
                ApplyDefaultRate(player, playbackRate);
#if MACOS
                player.PreventsDisplaySleepDuringVideoPlayback = true;
#endif

                AttachObservers(current, player, item);
                SetState(VideoPlaybackState.Opening);
                UpdateLoops();
            }
            catch (Exception ex)
            {
                ReleaseSource();
                Fail(ex.Message, ex, MapException(ex));
            }
        }
    }

    public VideoPlaybackState State => state;
    public TimeSpan Position => position;
    public TimeSpan? Duration => duration;
    public double BufferingProgress => buffering;
    public Bitmap? Frame => bitmap;
    public bool CanPause => item is not null && opened && state != VideoPlaybackState.Failed;
    public bool CanPauseWhileOpening => opened && !pauseRequested;
    public bool CanSeek => item is not null && opened && state != VideoPlaybackState.Failed && HasSeekableRange();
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
            if (player is not null) player.Volume = (float)value;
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
            if (player is not null) player.Muted = value;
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
            if (player is not null)
            {
                ApplyDefaultRate(player, clamped);
                if (state == VideoPlaybackState.Playing || player.Rate > 0)
                    player.Rate = (float)clamped;
            }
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
            Notify();
        }
    }

    public void Play()
    {
        VerifySource();
        ConfigureAudioSessionIfNeeded();

        if (restartingFromEnded || restartingForLoop)
            return;

        pauseRequested = false;
        if (state == VideoPlaybackState.Ended)
        {
            stopped = false;
            ended = false;
            restartingFromEnded = true;
            SetPosition(TimeSpan.Zero);
            SetState(VideoPlaybackState.Paused);
            SeekTo(TimeSpan.Zero, resumePlayback: true);
            Notify(nameof(CanPauseWhileOpening));
            return;
        }

        stopped = false;
        ended = false;
        StartPlayback(player!);
        SyncPlaybackState();
        Notify(nameof(CanPauseWhileOpening));
        UpdateLoops();
    }

    public void Pause()
    {
        VerifySource();
        Interlocked.Increment(ref seekGeneration);
        pendingSeekCount = 0;
        restartingForLoop = false;
        restartingFromEnded = false;
        pauseRequested = true;
        player!.Pause();
        stopped = false;
        SyncPlaybackState();
        Notify(nameof(CanPauseWhileOpening));
        UpdateLoops();
    }

    public void Stop()
    {
        VerifySource();
        if (duration is null) throw new NotSupportedException("The current source cannot be stopped and rewound.");
        player!.Pause();
        pauseRequested = true;
        stopped = true;
        ended = false;
        restartingForLoop = false;
        restartingFromEnded = false;
        SetPosition(TimeSpan.Zero);
        SetState(VideoPlaybackState.Stopped);
        Notify(nameof(CanPauseWhileOpening));
        UpdateLoops();
        SeekTo(TimeSpan.Zero);
    }

    public void Seek(TimeSpan value)
    {
        VerifySource();
        if (item!.Status != AVPlayerItemStatus.ReadyToPlay)
            throw new NotSupportedException("The current source is not ready to seek.");
        if (value < TimeSpan.Zero || (duration is { } length && value > length))
            throw new ArgumentOutOfRangeException(nameof(value));
        stopped = false;
        ended = false;
        restartingForLoop = false;
        restartingFromEnded = false;
        SetPosition(value);
        if (state is VideoPlaybackState.Ended or VideoPlaybackState.Stopped) SetState(VideoPlaybackState.Paused);
        SeekTo(value);
    }

    public Control CreateVideoVisual()
    {
        Verify();
        if (visual is not null) throw new InvalidOperationException("The player already has a video visual.");
        visual = new AppleVideoVisual(this, startInFallback: forceCpu || metalUnavailable);
        hasTopLevel = visual.HasTopLevel;

        if (!forceCpu && !metalUnavailable)
        {
            var desiredMode = (preferBgra || nv12Unsupported) ? OutputMode.MetalBgra : OutputMode.MetalNv12;
            SwitchOutputMode(desiredMode);
            SetRenderingMode("GPU (initializing Skia Metal)");
        }
        else if (forceCpu)
        {
            SetRenderingMode("CPU (forced)");
        }
        else
        {
            SetRenderingMode(string.IsNullOrWhiteSpace(metalFallbackReason)
                ? "CPU fallback"
                : $"CPU fallback: {metalFallbackReason}");
        }

        UpdateLoops();
        return visual;
    }

    public void SetVideoStretch(Stretch stretch)
    {
        Verify();
        if (visual is not null) visual.Stretch = stretch;
    }

    public void DetachVideoVisual()
    {
        if (visual is null) return;
        visual.Stop();
        visual = null;
        hasTopLevel = false;
        if (!disposed)
        {
            SwitchOutputMode(OutputMode.CpuBgra);
            SetRenderingMode(forceCpu
                ? "CPU (forced)"
                : metalUnavailable
                    ? (string.IsNullOrWhiteSpace(metalFallbackReason) ? "CPU fallback" : $"CPU fallback: {metalFallbackReason}")
                    : "CPU (no video visual attached)");
            UpdateLoops();
        }
    }

    internal void OnVisualTopLevelChanged(AppleVideoVisual sender, bool attached)
    {
        if (disposed || !ReferenceEquals(visual, sender)) return;
        hasTopLevel = attached;
        UpdateLoops();
        if (attached)
        {
            RequestFrameNotification();
            if (opened && state != VideoPlaybackState.Failed)
                PullFrame(useHostTime: false);
        }
    }

    internal void OnMetalModeActive(AppleVideoVisual sender, string mode)
    {
        if (disposed || !ReferenceEquals(visual, sender) || forceCpu || metalUnavailable) return;
        ClearBitmap();
        SetRenderingMode(mode);
    }

    internal void OnNv12Unsupported(AppleVideoVisual sender)
    {
        if (disposed || !ReferenceEquals(visual, sender) || nv12Unsupported || forceCpu || metalUnavailable) return;
        nv12Unsupported = true;
        SwitchOutputMode(OutputMode.MetalBgra);
        PullFrame(useHostTime: false);
    }

    internal void OnMetalFallback(AppleVideoVisual sender, string reason)
    {
        if (disposed || !ReferenceEquals(visual, sender) || metalUnavailable) return;
        metalUnavailable = true;
        metalFallbackReason = reason;
        SwitchOutputMode(OutputMode.CpuBgra);
        SetRenderingMode($"CPU fallback: {reason}");
        PullFrame(useHostTime: false);
        UpdateLoops();
    }

    internal void PumpFrameOnVSync()
    {
        if (disposed || item is null || player is null || state == VideoPlaybackState.Failed)
            return;
        PullFrame(useHostTime: true);
    }

    private void SwitchOutputMode(OutputMode nextMode)
    {
        if (outputMode == nextMode) return;
        outputMode = nextMode;
        if (outputMode != OutputMode.CpuBgra)
            ClearBitmap();
        if (item is not null)
            AttachVideoOutput(item);
    }

    private void AttachVideoOutput(AVPlayerItem targetItem)
    {
        DetachVideoOutput(targetItem);

        var pixelFormat = outputMode == OutputMode.MetalNv12
            ? CVPixelFormatType.CV420YpCbCr8BiPlanarVideoRange
            : CVPixelFormatType.CV32BGRA;

        var attrs = new CVPixelBufferAttributes
        {
            PixelFormatType = pixelFormat,
            MetalCompatibility = outputMode != OutputMode.CpuBgra,
            AllocateWithIOSurface = true
        };

        var newOutput = new AVPlayerItemVideoOutput(attrs)
        {
            SuppressesPlayerRendering = true
        };
        var currentGen = generation;
        var pullDelegate = new OutputPullDelegate(this, currentGen);
        newOutput.SetDelegate(pullDelegate, DispatchQueue.MainQueue);
        targetItem.AddOutput(newOutput);
        newOutput.RequestNotificationOfMediaDataChange(0.03);

        output = newOutput;
        outputDelegate = pullDelegate;
    }

    private void DetachVideoOutput(AVPlayerItem? targetItem)
    {
        if (output is not null)
        {
            output.SetDelegate(null, null);
            if (targetItem is not null)
                targetItem.RemoveOutput(output);
            output.Dispose();
            output = null;
        }
        outputDelegate?.Dispose();
        outputDelegate = null;
    }

    private void AttachObservers(int current, AVPlayer targetPlayer, AVPlayerItem targetItem)
    {
        void PostIfCurrent(Action action) => Dispatcher.UIThread.Post(() =>
        {
            if (disposed || generation != current) return;
            action();
        });

        kvoObservers.Add(targetItem.AddObserver("status", NSKeyValueObservingOptions.Initial | NSKeyValueObservingOptions.New, _ =>
            PostIfCurrent(OnItemStatusChanged)));
        kvoObservers.Add(targetItem.AddObserver("loadedTimeRanges", NSKeyValueObservingOptions.New, _ =>
            PostIfCurrent(UpdateBufferingProgress)));
        kvoObservers.Add(targetItem.AddObserver("playbackBufferEmpty", NSKeyValueObservingOptions.New, _ =>
            PostIfCurrent(SyncPlaybackState)));
        kvoObservers.Add(targetItem.AddObserver("playbackLikelyToKeepUp", NSKeyValueObservingOptions.New, _ =>
            PostIfCurrent(SyncPlaybackState)));
        kvoObservers.Add(targetItem.AddObserver("presentationSize", NSKeyValueObservingOptions.Initial | NSKeyValueObservingOptions.New, _ =>
            PostIfCurrent(UpdatePresentationSize)));
        kvoObservers.Add(targetPlayer.AddObserver("timeControlStatus", NSKeyValueObservingOptions.New, _ =>
            PostIfCurrent(SyncPlaybackState)));
        kvoObservers.Add(targetPlayer.AddObserver("rate", NSKeyValueObservingOptions.New, _ =>
            PostIfCurrent(SyncPlaybackState)));

        endObserver = NSNotificationCenter.DefaultCenter.AddObserver(
            AVPlayerItem.DidPlayToEndTimeNotification,
            notification =>
            {
                var senderHandle = notification.Object?.Handle ?? IntPtr.Zero;
                PostIfCurrent(() =>
                {
                    if (item is null || senderHandle != item.Handle) return;
                    if (isLooping)
                    {
                        restartingForLoop = true;
                        SetPosition(TimeSpan.Zero);
                        SeekTo(TimeSpan.Zero, resumePlayback: true);
                        return;
                    }
                    SetPosition(duration ?? position);
                    SetState(VideoPlaybackState.Ended);
                    UpdateLoops();
                    if (ended) return;
                    ended = true;
                    Ended?.Invoke(this, EventArgs.Empty);
                });
            },
            fromObject: targetItem);

        failedToEndObserver = NSNotificationCenter.DefaultCenter.AddObserver(
            AVPlayerItem.ItemFailedToPlayToEndTimeNotification,
            notification =>
            {
                var senderHandle = notification.Object?.Handle ?? IntPtr.Zero;
                var nsError = notification.UserInfo?[AVPlayerItem.ItemFailedToPlayToEndTimeErrorKey] as NSError;
                var message = nsError?.LocalizedDescription ?? "AVFoundation failed while playing the video.";
                var code = MapNsError(nsError);
                PostIfCurrent(() =>
                {
                    if (item is null || senderHandle != item.Handle) return;
                    Fail(message, null, code);
                });
            },
            fromObject: targetItem);
    }

    private void OnItemStatusChanged()
    {
        if (disposed || item is null || player is null || state == VideoPlaybackState.Failed) return;

        if (item.Status == AVPlayerItemStatus.Failed)
        {
            var nsError = item.Error ?? player.Error;
            Fail(
                nsError?.LocalizedDescription ?? "AVFoundation could not open the video.",
                null,
                MapNsError(nsError));
            return;
        }

        if (item.Status != AVPlayerItemStatus.ReadyToPlay) return;

        UpdatePresentationSize();
        UpdateDuration();
        UpdateBufferingProgress();

        if (!opened)
        {
            opened = true;
            Notify(nameof(CanPause));
            Notify(nameof(CanPauseWhileOpening));
            Notify(nameof(CanSeek));
            Opened?.Invoke(this, EventArgs.Empty);
            RequestFrameNotification();
            PullFrame(useHostTime: false);
        }

        SyncPlaybackState();
        UpdateLoops();
    }

    private void SyncPlaybackState()
    {
        if (disposed || item is null || player is null || state == VideoPlaybackState.Failed) return;

        if (item.Status == AVPlayerItemStatus.Failed)
        {
            OnItemStatusChanged();
            return;
        }
        if (item.Status != AVPlayerItemStatus.ReadyToPlay) return;

        UpdateDuration();
        UpdatePosition();
        UpdateBufferingProgress();

        if (!ended && !restartingForLoop && !restartingFromEnded)
        {
            if (player.TimeControlStatus == AVPlayerTimeControlStatus.WaitingToPlayAtSpecifiedRate && !pauseRequested)
                SetState(VideoPlaybackState.Opening);
            else if (!stopped)
                SetState(!pauseRequested && player.Rate > 0 ? VideoPlaybackState.Playing : VideoPlaybackState.Paused);
        }

        UpdateLoops();
    }

    private void UpdateDuration()
    {
        if (item is null) return;
        var durationTime = item.Duration;
        SetDuration(durationTime.IsNumeric && durationTime.Seconds >= 0
            ? TimeSpan.FromSeconds(durationTime.Seconds)
            : null);
    }

    private void UpdatePosition()
    {
        if (item is null || stopped || ended || restartingForLoop || restartingFromEnded || pendingSeekCount > 0) return;
        var currentTime = item.CurrentTime;
        if (currentTime.IsNumeric && currentTime.Seconds >= 0)
            SetPosition(TimeSpan.FromSeconds(currentTime.Seconds));
    }

    private void UpdatePresentationSize()
    {
        if (item is null) return;
        var size = item.PresentationSize;
        if (size.Width > 0 && size.Height > 0)
        {
            displayWidth = size.Width;
            displayHeight = size.Height;
        }
    }

    private void UpdateBufferingProgress()
    {
        if (item is null) return;
        if (duration is { TotalSeconds: > 0 } total)
        {
            var ranges = item.LoadedTimeRanges;
            if (ranges is { Length: > 0 })
            {
                double maxBufferedSeconds = 0;
                foreach (var value in ranges)
                {
                    var range = value.CMTimeRangeValue;
                    if (!range.Start.IsNumeric || !range.Duration.IsNumeric) continue;
                    var end = range.Start.Seconds + range.Duration.Seconds;
                    if (end > maxBufferedSeconds) maxBufferedSeconds = end;
                }
                SetBuffering(Math.Clamp(maxBufferedSeconds / total.TotalSeconds, 0, 1));
                return;
            }
        }
        SetBuffering(item.PlaybackBufferEmpty ? 0 : item.PlaybackLikelyToKeepUp ? 1 : buffering);
    }

    private bool HasSeekableRange()
    {
        if (item is null || item.Status != AVPlayerItemStatus.ReadyToPlay) return false;
        var ranges = item.SeekableTimeRanges;
        if (ranges is { Length: > 0 })
        {
            foreach (var value in ranges)
            {
                var range = value.CMTimeRangeValue;
                if (range.Duration.IsNumeric && range.Duration.Seconds > 0)
                    return true;
            }
        }
        return duration is { TotalSeconds: > 0 };
    }

    private void UpdateLoops()
    {
        if (disposed)
        {
            timer.Stop();
            visual?.SetPlaybackActive(false);
            return;
        }

        bool isPlaying = item is not null && player is not null && state == VideoPlaybackState.Playing;
        bool isOpening = item is not null && player is not null && state == VideoPlaybackState.Opening;
        bool useVSyncLoop = visual is not null && hasTopLevel && !metalUnavailable && !forceCpu;

        visual?.SetPlaybackActive(isPlaying && useVSyncLoop);

        if (isPlaying || isOpening)
        {
            var desiredInterval = isPlaying && !useVSyncLoop
                ? HeadlessFramePollInterval
                : StatusPollInterval;
            if (timer.Interval != desiredInterval)
                timer.Interval = desiredInterval;
            if (!timer.IsEnabled)
                timer.Start();
        }
        else
        {
            timer.Stop();
        }
    }

    private void OnStatusTick(object? sender, EventArgs e)
    {
        if (disposed || item is null || player is null || state == VideoPlaybackState.Failed)
        {
            timer.Stop();
            return;
        }

        try
        {
            if (item.Status == AVPlayerItemStatus.Failed)
            {
                OnItemStatusChanged();
                return;
            }
            if (item.Status != AVPlayerItemStatus.ReadyToPlay) return;

            UpdateDuration();
            UpdatePosition();
            UpdateBufferingProgress();

            if (!ended && !restartingForLoop && !restartingFromEnded)
            {
                if (player.TimeControlStatus == AVPlayerTimeControlStatus.WaitingToPlayAtSpecifiedRate && !pauseRequested)
                    SetState(VideoPlaybackState.Opening);
                else if (!stopped)
                    SetState(!pauseRequested && player.Rate > 0 ? VideoPlaybackState.Playing : VideoPlaybackState.Paused);
            }

            // When running headless or in CPU fallback without VSync loop, pump frames here.
            bool useVSyncLoop = visual is not null && hasTopLevel && !metalUnavailable && !forceCpu;
            if (!useVSyncLoop && state == VideoPlaybackState.Playing)
                PullFrame(useHostTime: true);
        }
        catch (Exception ex)
        {
            Fail("Apple media playback failed.", ex);
        }
    }

    private void OnMediaDataWillChange(int callbackGeneration)
    {
        if (disposed || generation != callbackGeneration || item is null || state == VideoPlaybackState.Failed)
            return;
        PullFrame(useHostTime: false);
    }

    private void RequestFrameNotification()
    {
        if (output is not null && !disposed)
            output.RequestNotificationOfMediaDataChange(0.03);
    }

    private void PullFrame(bool useHostTime)
    {
        if (disposed || item is null || output is null || state == VideoPlaybackState.Failed || item.Status != AVPlayerItemStatus.ReadyToPlay)
            return;

        try
        {
            CMTime queryTime = CMTime.Invalid;
            if (useHostTime)
                queryTime = output.GetItemTime(CAAnimation.CurrentMediaTime());
            if (!queryTime.IsNumeric || queryTime.IsInvalid)
                queryTime = item.CurrentTime;
            if (!queryTime.IsNumeric || queryTime.IsInvalid)
                return;

            if (!output.HasNewPixelBufferForItemTime(queryTime))
                return;

            var presentationTime = CMTime.Invalid;
            var pixelBuffer = output.CopyPixelBuffer(queryTime, ref presentationTime);
            if (pixelBuffer is null)
                return;

            if (outputMode != OutputMode.CpuBgra && visual is not null)
            {
                // Keep display aspect ratio when orientation matches encoded frame dimensions.
                double effW = pixelBuffer.Width;
                double effH = pixelBuffer.Height;
                if (displayWidth > 0 && displayHeight > 0)
                {
                    bool encodedLandscape = effW >= effH;
                    bool displayLandscape = displayWidth >= displayHeight;
                    if (encodedLandscape == displayLandscape)
                    {
                        effW = displayWidth;
                        effH = displayHeight;
                    }
                }
                visual.SubmitFrame(pixelBuffer, effW, effH);
            }
            else
            {
                UpdateBitmap(pixelBuffer);
            }
        }
        catch (Exception ex)
        {
            Fail("Apple video frame presentation failed.", ex, VideoErrorCode.RenderFailed);
        }
    }

    private unsafe void UpdateBitmap(CVPixelBuffer pixelBuffer)
    {
        bool allocated = false;
        using (pixelBuffer)
        {
            if (pixelBuffer.PixelFormatType != CVPixelFormatType.CV32BGRA)
                return;

            pixelBuffer.Lock(CVPixelBufferLock.ReadOnly);
            try
            {
                var width = checked((int)pixelBuffer.Width);
                var height = checked((int)pixelBuffer.Height);
                var sourceStride = checked((int)pixelBuffer.BytesPerRow);
                var rowBytes = checked(width * 4);
                var bufferSize = checked((long)sourceStride * height);
                if (width <= 0 || height <= 0 || width > 8192 || height > 8192 || bufferSize > 128L * 1024 * 1024)
                    throw new InvalidOperationException("AVFoundation returned unsupported video dimensions.");
                if (pixelBuffer.BaseAddress == IntPtr.Zero || sourceStride < rowBytes)
                    throw new InvalidOperationException("AVFoundation returned an invalid video frame.");

                if (bitmap is null || bitmap.PixelSize.Width != width || bitmap.PixelSize.Height != height)
                {
                    var nextBitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                    var oldBitmap = bitmap;
                    bitmap = nextBitmap;
                    oldBitmap?.Dispose();
                    allocated = true;
                }

                using var target = bitmap.Lock();
                if (sourceStride == target.RowBytes)
                {
                    var totalBytes = (long)target.RowBytes * height;
                    Buffer.MemoryCopy((void*)pixelBuffer.BaseAddress, (void*)target.Address, totalBytes, totalBytes);
                }
                else
                {
                    for (var y = 0; y < height; y++)
                        Buffer.MemoryCopy(
                            (byte*)pixelBuffer.BaseAddress + y * sourceStride,
                            (byte*)target.Address + y * target.RowBytes,
                            target.RowBytes,
                            rowBytes);
                }
            }
            finally
            {
                pixelBuffer.Unlock(CVPixelBufferLock.ReadOnly);
            }
        }
        if (allocated) Notify(nameof(Frame));
        FrameChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SeekTo(TimeSpan value, bool resumePlayback = false)
    {
        if (player is null) return;
        var current = player;
        var currentGeneration = generation;
        var currentSeek = Interlocked.Increment(ref seekGeneration);
        pendingSeekCount++;
        var target = CMTime.FromSeconds(value.TotalSeconds, 600);
        _ = SeekAsync(current, currentGeneration, currentSeek, target, value, resumePlayback);
    }

    private async Task SeekAsync(
        AVPlayer current,
        int currentGeneration,
        int currentSeek,
        CMTime target,
        TimeSpan value,
        bool resumePlayback)
    {
        try
        {
            var completed = await current.SeekAsync(target, CMTime.Zero, CMTime.Zero).ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                if (disposed || generation != currentGeneration || currentSeek != Volatile.Read(ref seekGeneration) || state == VideoPlaybackState.Failed)
                    return;
                pendingSeekCount = 0;
                if (!completed)
                {
                    restartingForLoop = false;
                    restartingFromEnded = false;
                    if (resumePlayback)
                    {
                        Fail("Apple media playback could not restart from the beginning.", null, VideoErrorCode.Unknown);
                    }
                    return;
                }
                SetPosition(value);
                RequestFrameNotification();
                PullFrame(useHostTime: false);
                if (resumePlayback)
                {
                    ended = false;
                    stopped = false;
                    restartingForLoop = false;
                    restartingFromEnded = false;
                    StartPlayback(current);
                    SyncPlaybackState();
                    UpdateLoops();
                }
            });
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (disposed || generation != currentGeneration || currentSeek != Volatile.Read(ref seekGeneration) || state == VideoPlaybackState.Failed)
                    return;
                pendingSeekCount = 0;
                restartingForLoop = false;
                restartingFromEnded = false;
                Fail("Apple media playback could not seek to the requested position.", ex, VideoErrorCode.Unknown);
            });
        }
    }

    private void StartPlayback(AVPlayer targetPlayer)
    {
        ApplyDefaultRate(targetPlayer, playbackRate);
        targetPlayer.Play();
        if (!SupportsDefaultRate() && Math.Abs(playbackRate - 1.0) > 0.001)
            targetPlayer.Rate = (float)playbackRate;
    }

    private static bool SupportsDefaultRate() =>
#if IOS
        OperatingSystem.IsIOSVersionAtLeast(16);
#elif MACOS
        OperatingSystem.IsMacOSVersionAtLeast(13);
#else
        false;
#endif

    private static void ApplyDefaultRate(AVPlayer targetPlayer, double rate)
    {
#if IOS
        if (OperatingSystem.IsIOSVersionAtLeast(16))
            targetPlayer.DefaultRate = (float)rate;
#elif MACOS
        if (OperatingSystem.IsMacOSVersionAtLeast(13))
            targetPlayer.DefaultRate = (float)rate;
#endif
    }

    private static void ConfigureAudioSessionIfNeeded()
    {
#if IOS
        try
        {
            var session = AVAudioSession.SharedInstance();
            session.SetCategory(AVAudioSessionCategory.Playback);
            session.SetActive(true);
        }
        catch
        {
            // Non-fatal: continue playback with default audio session.
        }
#endif
    }

    private void ReleaseSource()
    {
        Interlocked.Increment(ref generation);
        Interlocked.Increment(ref seekGeneration);
        pendingSeekCount = 0;
        restartingForLoop = false;
        restartingFromEnded = false;
        visual?.SetPlaybackActive(false);
        visual?.ClearFrame();

        foreach (var observer in kvoObservers)
            observer.Dispose();
        kvoObservers.Clear();

        if (endObserver is not null)
        {
            NSNotificationCenter.DefaultCenter.RemoveObserver(endObserver);
            endObserver.Dispose();
            endObserver = null;
        }
        if (failedToEndObserver is not null)
        {
            NSNotificationCenter.DefaultCenter.RemoveObserver(failedToEndObserver);
            failedToEndObserver.Dispose();
            failedToEndObserver = null;
        }
        if (player is not null)
        {
            player.Pause();
            player.ReplaceCurrentItemWithPlayerItem(null);
            player.Dispose();
            player = null;
        }
        DetachVideoOutput(item);
        item?.Dispose();
        item = null;
        opened = false;
        Notify(nameof(CanPauseWhileOpening));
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
    private void VerifySource() { Verify(); if (player is null || item is null || state == VideoPlaybackState.Failed) throw new InvalidOperationException("No playable source is loaded."); }
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private void SetState(VideoPlaybackState value) { if (state != value) { state = value; Notify(nameof(State)); } }
    private void SetPosition(TimeSpan value) { if (position != value) { position = value; Notify(nameof(Position)); } }
    private void SetDuration(TimeSpan? value) { if (duration != value) { duration = value; Notify(nameof(Duration)); } }
    private void SetBuffering(double value) { if (buffering != value) { buffering = value; Notify(nameof(BufferingProgress)); } }
    private void SetRenderingMode(string value)
    {
        if (renderingMode == value) return;
        renderingMode = value;
        Notify(nameof(RenderingMode));
    }

    private void Fail(string message, Exception? ex, VideoErrorCode code = VideoErrorCode.Unknown)
    {
        Interlocked.Increment(ref seekGeneration);
        pendingSeekCount = 0;
        restartingForLoop = false;
        restartingFromEnded = false;
        player?.Pause();
        SetState(VideoPlaybackState.Failed);
        Notify(nameof(CanPause));
        Notify(nameof(CanSeek));
        UpdateLoops();
        Error?.Invoke(this, new VideoErrorEventArgs(
            string.IsNullOrWhiteSpace(message) ? "Apple media playback failed." : message,
            ex,
            code));
    }

    private static VideoErrorCode MapException(Exception ex) => ex switch
    {
        FileNotFoundException => VideoErrorCode.SourceNotFound,
        ArgumentException => VideoErrorCode.InvalidSource,
        _ => VideoErrorCode.Unknown,
    };

    private static VideoErrorCode MapNsError(NSError? error)
    {
        if (error is null) return VideoErrorCode.Unknown;
        var domain = error.Domain;
        var code = (long)error.Code;

        if (domain == NSError.NSUrlErrorDomain)
            return code == -1100 ? VideoErrorCode.SourceNotFound : VideoErrorCode.NetworkOrLoadFailed;

        if (domain == NSError.CocoaErrorDomain)
            return code == 260 ? VideoErrorCode.SourceNotFound : VideoErrorCode.Unknown;

        if (string.Equals(domain, "AVFoundationErrorDomain", StringComparison.Ordinal))
        {
            return code switch
            {
                -11828 or -11838 or -11848 or -11849 => VideoErrorCode.UnsupportedFormat,
                -11829 or -11839 => VideoErrorCode.DecodeFailed,
                -11850 => VideoErrorCode.NetworkOrLoadFailed,
                _ => error.UserInfo[NSError.UnderlyingErrorKey] is NSError inner
                    ? MapNsError(inner)
                    : VideoErrorCode.Unknown
            };
        }

        if (string.Equals(domain, "CoreMediaErrorDomain", StringComparison.Ordinal) ||
            string.Equals(domain, "OSStatusErrorDomain", StringComparison.Ordinal))
        {
            return code switch
            {
                <= -12900 and >= -12920 => VideoErrorCode.DecodeFailed,
                -12847 or -12642 => VideoErrorCode.UnsupportedFormat,
                _ => VideoErrorCode.Unknown
            };
        }

        return error.UserInfo[NSError.UnderlyingErrorKey] is NSError underlying
            ? MapNsError(underlying)
            : VideoErrorCode.Unknown;
    }

    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (disposed) return;
        disposed = true;
        timer.Stop();
        timer.Tick -= OnStatusTick;
        DetachVideoVisual();
        ReleaseSource();
        ClearBitmap();
    }

    private sealed class OutputPullDelegate(AppleVideoPlayer owner, int expectedGeneration) : AVPlayerItemOutputPullDelegate
    {
        public override void OutputMediaDataWillChange(AVPlayerItemOutput sender)
        {
            Dispatcher.UIThread.Post(() => owner.OnMediaDataWillChange(expectedGeneration));
        }

        public override void OutputSequenceWasFlushed(AVPlayerItemOutput output)
        {
            Dispatcher.UIThread.Post(() => owner.OnMediaDataWillChange(expectedGeneration));
        }
    }
}
