using Avalonia;
using Avalonia.Controls;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Threading;

namespace LuminaUI.Video.Linux;

/// <summary>
/// Renders libmpv frames directly into an OpenGL FBO via Avalonia's <see cref="OpenGlControlBase"/>.
/// Automatically falls back to libmpv's software renderer on headless/non-GPU platforms.
/// </summary>
internal sealed class LinuxVideoVisual : OpenGlControlBase
{
    private static readonly TimeSpan GlInitFallbackTimeout = TimeSpan.FromMilliseconds(750);

    private readonly LinuxVideoPlayer owner;
    private int renderQueued;
    private double renderScaling = 1.0;
    private volatile bool glInitialized;
    private volatile bool glInitAttempted;
    private volatile bool stopped;
    private volatile bool disposeRequested;
    private bool isHeadless;
    private TopLevel? attachedTopLevel;
    private DispatcherTimer? glFallbackTimer;

    public LinuxVideoVisual(LinuxVideoPlayer owner)
    {
        this.owner = owner;
        IsHitTestVisible = false;
    }

    public bool IsGlActive => glInitialized;

    internal void MarkGlInitialized()
    {
        glInitialized = true;
    }

    internal void StopForDispose()
    {
        stopped = true;
        StopGlFallbackTimer();
    }

    internal void RequestGlDispose()
    {
        disposeRequested = true;
        stopped = true;
        StopGlFallbackTimer();
        if (glInitialized)
            RequestNextFrameRendering();
    }

    public void NotifyFrameReady()
    {
        if (!glInitialized || stopped) return;
        if (Interlocked.Exchange(ref renderQueued, 1) == 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref renderQueued, 0);
                if (glInitialized && !stopped)
                    RequestNextFrameRendering();
            }, DispatcherPriority.Render);
        }
    }

    public void RequestRepaint()
    {
        if (glInitialized && !stopped)
            RequestNextFrameRendering();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (attachedTopLevel is not null)
            attachedTopLevel.ScalingChanged -= OnTopLevelScalingChanged;

        attachedTopLevel = TopLevel.GetTopLevel(this);
        if (attachedTopLevel is not null)
            attachedTopLevel.ScalingChanged += OnTopLevelScalingChanged;

        renderScaling = attachedTopLevel?.RenderScaling ?? 1.0;
        var platformName = attachedTopLevel?.PlatformImpl?.GetType().FullName;
        isHeadless = platformName is not null && platformName.Contains("Headless", StringComparison.OrdinalIgnoreCase);

        if (isHeadless)
        {
            owner.ActivateSoftwareRenderer();
        }
        else if (!glInitialized && !glInitAttempted && !stopped)
        {
            StartGlFallbackTimer();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopGlFallbackTimer();
        if (attachedTopLevel is not null)
        {
            attachedTopLevel.ScalingChanged -= OnTopLevelScalingChanged;
            attachedTopLevel = null;
        }
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty && glInitialized && !stopped)
        {
            renderScaling = attachedTopLevel?.RenderScaling ?? TopLevel.GetTopLevel(this)?.RenderScaling ?? renderScaling;
            RequestNextFrameRendering();
        }
    }

    protected override void OnOpenGlInit(GlInterface gl)
    {
        base.OnOpenGlInit(gl);
        glInitAttempted = true;
        Dispatcher.UIThread.Post(StopGlFallbackTimer, DispatcherPriority.Normal);

        if (isHeadless || stopped)
            return;

        renderScaling = attachedTopLevel?.RenderScaling ?? TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        if (owner.AttachOpenGlRenderer(gl, this))
        {
            glInitialized = true;
            RequestNextFrameRendering();
        }
        else
        {
            glInitialized = false;
            Dispatcher.UIThread.Post(() =>
            {
                if (!stopped)
                    owner.ActivateSoftwareRenderer();
            }, DispatcherPriority.Normal);
        }
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        if (disposeRequested)
        {
            glInitialized = false;
            owner.DetachOpenGlRenderer(this);
            return;
        }
        if (!glInitialized || stopped)
            return;

        var pixelWidth = Math.Max(1, (int)Math.Round(Bounds.Width * renderScaling));
        var pixelHeight = Math.Max(1, (int)Math.Round(Bounds.Height * renderScaling));
        owner.RenderOpenGlFrame(gl, this, fb, pixelWidth, pixelHeight);
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        glInitialized = false;
        owner.DetachOpenGlRenderer(this);
        base.OnOpenGlDeinit(gl);
    }

    private void OnTopLevelScalingChanged(object? sender, EventArgs e)
    {
        renderScaling = attachedTopLevel?.RenderScaling ?? renderScaling;
        if (glInitialized && !stopped)
            RequestNextFrameRendering();
    }

    private void StartGlFallbackTimer()
    {
        StopGlFallbackTimer();
        glFallbackTimer = new DispatcherTimer { Interval = GlInitFallbackTimeout };
        glFallbackTimer.Tick += OnGlFallbackTimerTick;
        glFallbackTimer.Start();
    }

    private void StopGlFallbackTimer()
    {
        if (glFallbackTimer is null) return;
        glFallbackTimer.Stop();
        glFallbackTimer.Tick -= OnGlFallbackTimerTick;
        glFallbackTimer = null;
    }

    private void OnGlFallbackTimerTick(object? sender, EventArgs e)
    {
        StopGlFallbackTimer();
        if (!stopped && !glInitialized && !glInitAttempted && attachedTopLevel is not null)
            owner.ActivateSoftwareRenderer();
    }
}
