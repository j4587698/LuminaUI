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
    private readonly LinuxVideoPlayer owner;
    private int renderQueued;
    private double renderScaling = 1.0;
    private bool glInitialized;
    private bool isHeadless;

    public LinuxVideoVisual(LinuxVideoPlayer owner)
    {
        this.owner = owner;
        IsHitTestVisible = false;
    }

    public bool IsGlActive => glInitialized;

    public void NotifyFrameReady()
    {
        if (!glInitialized) return;
        if (Interlocked.Exchange(ref renderQueued, 1) == 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref renderQueued, 0);
                if (glInitialized)
                    RequestNextFrameRendering();
            }, DispatcherPriority.Render);
        }
    }

    public void RequestRepaint()
    {
        if (glInitialized)
            RequestNextFrameRendering();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        var topLevel = TopLevel.GetTopLevel(this);
        renderScaling = topLevel?.RenderScaling ?? 1.0;
        var platformName = topLevel?.PlatformImpl?.GetType().FullName;
        isHeadless = platformName is not null && platformName.Contains("Headless", StringComparison.OrdinalIgnoreCase);

        if (isHeadless)
        {
            owner.ActivateSoftwareRenderer();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty && glInitialized)
        {
            renderScaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? renderScaling;
            RequestNextFrameRendering();
        }
    }

    protected override void OnOpenGlInit(GlInterface gl)
    {
        base.OnOpenGlInit(gl);
        if (isHeadless)
            return;

        renderScaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        if (owner.AttachOpenGlRenderer(gl, this))
        {
            glInitialized = true;
            RequestNextFrameRendering();
        }
        else
        {
            owner.ActivateSoftwareRenderer();
        }
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        if (!glInitialized)
            return;

        var pixelWidth = Math.Max(1, (int)Math.Round(Bounds.Width * renderScaling));
        var pixelHeight = Math.Max(1, (int)Math.Round(Bounds.Height * renderScaling));
        owner.RenderOpenGlFrame(gl, fb, pixelWidth, pixelHeight);
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        glInitialized = false;
        owner.DetachOpenGlRenderer(this);
        base.OnOpenGlDeinit(gl);
    }
}
