using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace LuminaUI.Video.Browser;

/// <summary>
/// Renders HTML5 <c>&lt;video&gt;</c> frames inside the Avalonia visual tree.
/// Uses direct WebGL2 <c>texImage2D</c> → Skia <see cref="GRBackendTexture"/> rendering when GPU
/// rendering is active, and automatically falls back to Canvas 2D → <see cref="WriteableBitmap"/>
/// when running on Avalonia's software 2D canvas renderer.
/// </summary>
[SupportedOSPlatform("browser")]
internal sealed class BrowserVideoVisual : Control
{
    private const uint GlTexture2D = 0x0DE1;
    private const uint GlRgba8 = 0x8058;
    private const int MaxCpuFallbackWidth = 1920;
    private const int MaxCpuFallbackHeight = 1080;

    private readonly BrowserVideoPlayer owner;
    private TopLevel? topLevel;
    private Stretch stretch = Stretch.Uniform;
    private bool playbackActive;
    private bool animationLoopRunning;
    private bool useCpuFallback;
    private bool stopped;
    private WriteableBitmap? cpuBitmap;

    public BrowserVideoVisual(BrowserVideoPlayer owner)
    {
        this.owner = owner;
        ClipToBounds = true;
    }

    public Stretch Stretch
    {
        get => stretch;
        set
        {
            if (stretch == value) return;
            stretch = value;
            InvalidateVisual();
        }
    }

    public void SetPlaybackActive(bool active)
    {
        if (playbackActive == active) return;
        playbackActive = active;
        if (active) StartAnimationLoop();
    }

    public void RequestRedraw()
    {
        if (!stopped) InvalidateVisual();
    }

    public void ClearFrame()
    {
        var id = owner.JsPlayerId;
        if (id > 0 && BrowserVideoInterop.IsLoaded)
            BrowserVideoInterop.ReleaseWebGlTexture(id);
        cpuBitmap?.Dispose();
        cpuBitmap = null;
        InvalidateVisual();
    }

    public void Stop()
    {
        stopped = true;
        playbackActive = false;
        animationLoopRunning = false;
        ClearFrame();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        topLevel = TopLevel.GetTopLevel(this);
        if (playbackActive) StartAnimationLoop();
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        topLevel = null;
        animationLoopRunning = false;
        var id = owner.JsPlayerId;
        if (id > 0 && BrowserVideoInterop.IsLoaded)
            BrowserVideoInterop.ReleaseWebGlTexture(id);
        cpuBitmap?.Dispose();
        cpuBitmap = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void StartAnimationLoop()
    {
        if (animationLoopRunning || !playbackActive || stopped || topLevel is null) return;
        // When requestVideoFrameCallback is supported by the browser, frame events drive exact
        // video-rate repaints (e.g. 30 Hz for 30 fps video) with zero redundant 60/144 Hz RAF redraws.
        var id = owner.JsPlayerId;
        if (id > 0 && BrowserVideoInterop.IsLoaded && BrowserVideoInterop.HasRvfc(id))
            return;
        animationLoopRunning = true;
        topLevel.RequestAnimationFrame(OnAnimationFrame);
    }

    private void OnAnimationFrame(TimeSpan _)
    {
        animationLoopRunning = false;
        if (stopped || !playbackActive || topLevel is null) return;
        InvalidateVisual();
        StartAnimationLoop();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (stopped || Bounds.Width <= 0 || Bounds.Height <= 0) return;

        var id = owner.JsPlayerId;
        if (id <= 0 || !BrowserVideoInterop.IsLoaded || !BrowserVideoInterop.HasFrame(id))
            return;

        if (!useCpuFallback)
        {
            context.Custom(new WebGlVideoDrawOperation(new Rect(Bounds.Size), this, id, stretch));
            return;
        }

        RenderCpuFallback(context, id);
    }

    private void RenderCpuFallback(DrawingContext context, int id)
    {
        var rgba = BrowserVideoInterop.CopyFrameRgba(id, MaxCpuFallbackWidth, MaxCpuFallbackHeight);
        if (rgba is null)
        {
            if (BrowserVideoInterop.IsCorsError(id))
            {
                owner.ReportRenderError(
                    "Cross-origin video frames were blocked by browser CORS policy. Ensure the video server sends 'Access-Control-Allow-Origin' headers, or choose a local video file.",
                    VideoErrorCode.NetworkOrLoadFailed);
            }
            return;
        }

        var w = BrowserVideoInterop.GetLastFrameWidth(id);
        var h = BrowserVideoInterop.GetLastFrameHeight(id);
        if (w <= 0 || h <= 0 || rgba.Length < w * h * 4) return;

        if (cpuBitmap is null || cpuBitmap.PixelSize.Width != w || cpuBitmap.PixelSize.Height != h)
        {
            cpuBitmap?.Dispose();
            cpuBitmap = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        }

        using (var locked = cpuBitmap.Lock())
        {
            var srcRowBytes = w * 4;
            if (locked.RowBytes == srcRowBytes)
            {
                Marshal.Copy(rgba, 0, locked.Address, srcRowBytes * h);
            }
            else
            {
                for (int y = 0; y < h; y++)
                    Marshal.Copy(rgba, y * srcRowBytes, IntPtr.Add(locked.Address, y * locked.RowBytes), srcRowBytes);
            }
        }

        var dest = CalculateDestRect(Bounds.Size, w, h, stretch);
        context.DrawImage(cpuBitmap, new Rect(0, 0, w, h), dest);
    }

    private void ActivateCpuFallback(string reason)
    {
        if (useCpuFallback) return;
        useCpuFallback = true;
        owner.SetRenderingMode(string.IsNullOrWhiteSpace(reason)
            ? "CPU fallback (Canvas 2D)"
            : $"CPU fallback (Canvas 2D: {reason})");
        InvalidateVisual();
    }

    private static Rect CalculateDestRect(Size hostSize, double sourceW, double sourceH, Stretch stretch)
    {
        double destW, destH;
        switch (stretch)
        {
            case Stretch.Fill:
                destW = hostSize.Width;
                destH = hostSize.Height;
                break;
            case Stretch.None:
                destW = sourceW;
                destH = sourceH;
                break;
            case Stretch.UniformToFill:
            {
                var scale = Math.Max(hostSize.Width / sourceW, hostSize.Height / sourceH);
                destW = sourceW * scale;
                destH = sourceH * scale;
                break;
            }
            default:
            {
                var scale = Math.Min(hostSize.Width / sourceW, hostSize.Height / sourceH);
                destW = sourceW * scale;
                destH = sourceH * scale;
                break;
            }
        }

        return new Rect(
            (hostSize.Width - destW) * 0.5,
            (hostSize.Height - destH) * 0.5,
            destW,
            destH);
    }

    private sealed class WebGlVideoDrawOperation(Rect bounds, BrowserVideoVisual visual, int playerId, Stretch stretch)
        : ICustomDrawOperation
    {
        public Rect Bounds => bounds;

        public void Dispose() { }

        public bool Equals(ICustomDrawOperation? other) => false;

        public bool HitTest(Point p) => bounds.Contains(p);

        public void Render(ImmediateDrawingContext context)
        {
            if (visual.stopped || visual.useCpuFallback) return;

            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null)
            {
                visual.ActivateCpuFallback("Skia lease unavailable");
                return;
            }

            using var lease = leaseFeature.Lease();
            var grContext = lease.GrContext;
            if (grContext is null)
            {
                visual.ActivateCpuFallback("WebGL2 GrContext unavailable");
                return;
            }

            var texId = BrowserVideoInterop.UploadFrameToWebGl(playerId);
            if (texId == 0) return;

            if (texId == -2)
            {
                visual.owner.ReportRenderError(
                    "Cross-origin video frames were blocked by browser CORS policy. Ensure the video server sends 'Access-Control-Allow-Origin' headers, or choose a local video file.",
                    VideoErrorCode.NetworkOrLoadFailed);
                return;
            }

            if (texId < 0)
            {
                var detail = BrowserVideoInterop.GetLastError(playerId);
                visual.ActivateCpuFallback(string.IsNullOrWhiteSpace(detail) ? "WebGL2 upload unavailable" : detail);
                return;
            }

            var vw = BrowserVideoInterop.GetLastFrameWidth(playerId);
            var vh = BrowserVideoInterop.GetLastFrameHeight(playerId);
            if (vw <= 0 || vh <= 0) return;

            if (BrowserVideoInterop.WasLastUploadPerformed(playerId))
                grContext.ResetContext(GRGlBackendState.TextureBinding | GRGlBackendState.PixelStore);

            var glInfo = new GRGlTextureInfo(GlTexture2D, (uint)texId, GlRgba8);
            using var backendTexture = new GRBackendTexture(vw, vh, false, glInfo);
            using var image = SKImage.FromTexture(grContext, backendTexture, GRSurfaceOrigin.TopLeft, SKColorType.Rgba8888, SKAlphaType.Premul);
            if (image is null)
            {
                visual.ActivateCpuFallback("Skia could not wrap WebGL2 texture");
                return;
            }

            visual.owner.SetRenderingMode("GPU (WebGL2 Skia direct)");

            var dest = CalculateDestRect(bounds.Size, vw, vh, stretch);
            var canvas = lease.SkCanvas;
            canvas.Save();
            canvas.ClipRect(new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height));
            var skDest = new SKRect((float)dest.X, (float)dest.Y, (float)dest.Right, (float)dest.Bottom);
            canvas.DrawImage(image, skDest, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            canvas.Restore();
        }
    }
}
