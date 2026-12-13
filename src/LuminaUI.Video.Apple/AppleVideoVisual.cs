using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using CoreVideo;
using Foundation;
using Metal;
using SkiaSharp;

namespace LuminaUI.Video.Apple;

/// <summary>
/// Renders Apple AVFoundation <see cref="CVPixelBuffer"/> frames directly into Avalonia's Skia Metal
/// render pass using <c>CVMetalTextureCache</c> (zero CPU readback, zero <c>ICompositionGpuInterop</c>
/// semaphore round-trips, works on both macOS and iOS).
/// Prefers hardware-native NV12 (420v/420f) with a SkSL YUV-to-RGB shader, automatically falling back
/// to direct Metal BGRA and then CPU <see cref="Avalonia.Media.Imaging.WriteableBitmap"/> when needed.
/// </summary>
internal sealed class AppleVideoVisual : Control
{
    private const nuint MtlPixelFormatR8Unorm = 10;
    private const nuint MtlPixelFormatRG8Unorm = 30;
    private const nuint MtlPixelFormatBGRA8Unorm = 80;
    private const int MaxRetiredFrames = 3;

    private static readonly Lazy<SKRuntimeEffect?> Nv12Effect = new(CompileNv12Effect);
    private static readonly SKSamplingOptions LinearSampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    private readonly AppleVideoPlayer owner;
    private readonly MetalRenderState state;
    private TopLevel? attachedTopLevel;
    private Stretch stretch = Stretch.Uniform;
    private bool playbackActive;
    private bool frameLoopScheduled;
    private int frameLoopGeneration;
    private bool stopped;

    public AppleVideoVisual(AppleVideoPlayer owner)
    {
        this.owner = owner;
        ClipToBounds = true;
        state = new MetalRenderState(this, owner);
    }

    public bool HasTopLevel => attachedTopLevel is not null;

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

    public void SubmitFrame(CVPixelBuffer pixelBuffer, double displayWidth, double displayHeight)
    {
        if (stopped)
        {
            pixelBuffer.Dispose();
            return;
        }
        state.SubmitPixelBuffer(pixelBuffer, displayWidth, displayHeight);
        InvalidateVisual();
    }

    public void ClearFrame()
    {
        state.ClearFrame();
        InvalidateVisual();
    }

    public void SetPlaybackActive(bool active)
    {
        if (playbackActive == active) return;
        playbackActive = active;
        if (active && !stopped)
            EnsureFrameLoop();
    }

    public void Stop()
    {
        stopped = true;
        playbackActive = false;
        frameLoopScheduled = false;
        frameLoopGeneration++;
        state.Dispose();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        attachedTopLevel = TopLevel.GetTopLevel(this);
        owner.OnVisualTopLevelChanged(this, attachedTopLevel is not null);
        if (playbackActive && !stopped)
            EnsureFrameLoop();
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        attachedTopLevel = null;
        frameLoopScheduled = false;
        frameLoopGeneration++;
        owner.OnVisualTopLevelChanged(this, false);
        state.ReleaseForDetach();
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (stopped || state.IsFallback || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        context.Custom(new DirectMetalDrawOperation(new Rect(Bounds.Size), state, stretch));
    }

    private void EnsureFrameLoop()
    {
        if (frameLoopScheduled || !playbackActive || stopped || attachedTopLevel is null)
            return;
        frameLoopScheduled = true;
        int loopGen = frameLoopGeneration;
        attachedTopLevel.RequestAnimationFrame(_ => OnAnimationFrame(loopGen));
    }

    private void OnAnimationFrame(int expectedGeneration)
    {
        if (expectedGeneration != frameLoopGeneration)
            return;
        frameLoopScheduled = false;
        if (!playbackActive || stopped || attachedTopLevel is null)
            return;
        owner.PumpFrameOnVSync();
        if (playbackActive && !stopped && attachedTopLevel is not null)
            EnsureFrameLoop();
    }

    private static Rect CalculateDestRect(Size hostSize, double sourceW, double sourceH, Stretch stretch)
    {
        if (sourceW <= 0 || sourceH <= 0 || hostSize.Width <= 0 || hostSize.Height <= 0)
            return default;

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
                double scale = Math.Max(hostSize.Width / sourceW, hostSize.Height / sourceH);
                destW = sourceW * scale;
                destH = sourceH * scale;
                break;
            }
            default:
            {
                double scale = Math.Min(hostSize.Width / sourceW, hostSize.Height / sourceH);
                destW = sourceW * scale;
                destH = sourceH * scale;
                break;
            }
        }
        return new Rect((hostSize.Width - destW) / 2.0, (hostSize.Height - destH) / 2.0, destW, destH);
    }

    private static SKRuntimeEffect? CompileNv12Effect()
    {
        const string sksl = """
            uniform shader texY;
            uniform shader texCbCr;
            uniform float2 uvScale;
            uniform float colorMatrix;
            uniform float isFullRange;
            uniform float useAlphaY;

            half4 main(float2 coord) {
                half4 sy = texY.eval(coord);
                half4 suv = texCbCr.eval(coord * uvScale);
                float yRaw = mix(sy.r, sy.a, useAlphaY);
                float yLimited = (yRaw - 16.0 / 255.0) * (255.0 / 219.0);
                float y = mix(yLimited, yRaw, isFullRange);

                float cbCentered = suv.r - (128.0 / 255.0);
                float crCentered = suv.g - (128.0 / 255.0);
                float uvRangeScale = mix(255.0 / 224.0, 1.0, isFullRange);
                float u = cbCentered * uvRangeScale;
                float v = crCentered * uvRangeScale;

                // BT.601 (0), BT.709 (1), BT.2020 (2)
                float3 rgb601 = float3(
                    y + 1.402000 * v,
                    y - 0.344136 * u - 0.714136 * v,
                    y + 1.772000 * u);
                float3 rgb709 = float3(
                    y + 1.574800 * v,
                    y - 0.187324 * u - 0.468124 * v,
                    y + 1.855600 * u);
                float3 rgb2020 = float3(
                    y + 1.474600 * v,
                    y - 0.164553 * u - 0.571353 * v,
                    y + 1.881400 * u);

                float is709 = step(0.5, colorMatrix) * (1.0 - step(1.5, colorMatrix));
                float is2020 = step(1.5, colorMatrix);
                float3 rgb = mix(mix(rgb601, rgb709, is709), rgb2020, is2020);
                return half4(clamp(rgb, 0.0, 1.0), 1.0);
            }
            """;
        return SKRuntimeEffect.CreateShader(sksl, out _);
    }

    private sealed class DirectMetalDrawOperation(Rect bounds, MetalRenderState state, Stretch stretch) : ICustomDrawOperation
    {
        public Rect Bounds { get; } = bounds;
        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Point p) => Bounds.Contains(p);
        public void Render(ImmediateDrawingContext context) => state.RenderToSkia(context, Bounds, stretch);
        public void Dispose() { }
    }

    private sealed class MetalRenderState(AppleVideoVisual host, AppleVideoPlayer owner) : IDisposable
    {
        [DllImport("/System/Library/Frameworks/CoreVideo.framework/CoreVideo")]
        private static extern int CVMetalTextureCacheCreate(
            IntPtr allocator,
            IntPtr cacheAttributes,
            IntPtr metalDevice,
            IntPtr textureAttributes,
            out IntPtr cacheOut);

        [DllImport("/System/Library/Frameworks/CoreVideo.framework/CoreVideo")]
        private static extern int CVMetalTextureCacheCreateTextureFromImage(
            IntPtr allocator,
            IntPtr textureCache,
            IntPtr sourceImage,
            IntPtr textureAttributes,
            nuint pixelFormat,
            nuint width,
            nuint height,
            nuint planeIndex,
            out IntPtr textureOut);

        [DllImport("/System/Library/Frameworks/CoreVideo.framework/CoreVideo")]
        private static extern IntPtr CVMetalTextureGetTexture(IntPtr image);

        [DllImport("/System/Library/Frameworks/CoreVideo.framework/CoreVideo")]
        private static extern void CVMetalTextureCacheFlush(IntPtr textureCache, ulong options);

        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        private static extern void CFRelease(IntPtr value);

        private sealed class MetalFrame : IDisposable
        {
            public required CVPixelBuffer PixelBuffer { get; init; }
            public required IntPtr CvTex0 { get; init; }
            public IntPtr CvTex1 { get; init; }
            public required GRBackendTexture BackendTex0 { get; init; }
            public GRBackendTexture? BackendTex1 { get; init; }
            public required SKImage Image0 { get; init; }
            public SKImage? Image1 { get; init; }
            public SKShader? ShaderY { get; init; }
            public SKShader? ShaderCbCr { get; init; }
            public SKShader? YuvShader { get; init; }
            public required int Width { get; init; }
            public required int Height { get; init; }
            public required double DisplayWidth { get; init; }
            public required double DisplayHeight { get; init; }
            public required bool IsNv12 { get; init; }

            public void Dispose()
            {
                YuvShader?.Dispose();
                ShaderY?.Dispose();
                ShaderCbCr?.Dispose();
                Image0.Dispose();
                Image1?.Dispose();
                BackendTex0.Dispose();
                BackendTex1?.Dispose();
                if (CvTex0 != IntPtr.Zero) CFRelease(CvTex0);
                if (CvTex1 != IntPtr.Zero) CFRelease(CvTex1);
                PixelBuffer.Dispose();
            }
        }

        private readonly object handoffSync = new();
        private readonly object gpuSync = new();
        private readonly Queue<MetalFrame> retiredFrames = new();

        private CVPixelBuffer? pendingBuffer;
        private double pendingDisplayWidth, pendingDisplayHeight;
        private bool clearRequested;
        private volatile bool disposed;
        private volatile bool fallbackTriggered;
        private volatile bool nv12FallbackTriggered;
        private string? reportedMode;

        // Render-thread GPU state (guarded by gpuSync)
        private IMTLDevice? metalDevice;
        private IntPtr textureCache;
        private MetalFrame? currentFrame;
        private SKPaint? drawPaint;
        private SKRuntimeEffectUniforms? nv12Uniforms;
        private readonly float[] uvScaleBuffer = new float[2];
        private SKColorType? resolvedYColorType;
        private bool resolvedUseAlphaY;
        private float? cachedColorMatrix;
        private int cachedColorHeight;
        private int framesSinceFlush;

        public bool IsFallback => fallbackTriggered;

        public void SubmitPixelBuffer(CVPixelBuffer pixelBuffer, double displayWidth, double displayHeight)
        {
            CVPixelBuffer? superseded = null;
            lock (handoffSync)
            {
                if (disposed || fallbackTriggered)
                {
                    superseded = pixelBuffer;
                }
                else
                {
                    superseded = pendingBuffer;
                    pendingBuffer = pixelBuffer;
                    pendingDisplayWidth = displayWidth;
                    pendingDisplayHeight = displayHeight;
                    clearRequested = false;
                }
            }
            superseded?.Dispose();
        }

        public void ClearFrame()
        {
            CVPixelBuffer? dropped;
            lock (handoffSync)
            {
                dropped = pendingBuffer;
                pendingBuffer = null;
                clearRequested = true;
            }
            dropped?.Dispose();
        }

        public void RenderToSkia(ImmediateDrawingContext context, Rect bounds, Stretch stretch)
        {
            if (disposed || fallbackTriggered) return;

            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null)
            {
                TriggerFallback("Skia API lease is unavailable.");
                return;
            }

            using var lease = leaseFeature.Lease();
            var grContext = lease.GrContext;
            var canvas = lease.SkCanvas;
            if (grContext is null || canvas is null)
            {
                TriggerFallback("Skia GPU GRContext is unavailable.");
                return;
            }
            if (grContext.Backend != GRBackend.Metal)
            {
                TriggerFallback($"Skia GPU backend is {grContext.Backend}, not Metal.");
                return;
            }

            lock (gpuSync)
            {
                if (disposed)
                {
                    ReleaseGpuResourcesLocked();
                    return;
                }

                if (!EnsureTextureCacheLocked())
                {
                    TriggerFallback("CoreVideo could not create a Metal texture cache.");
                    return;
                }
                if (reportedMode is null)
                    ReportMode("GPU (Skia Metal ready)");

                CVPixelBuffer? nextBuffer;
                double displayW, displayH;
                bool shouldClear;
                lock (handoffSync)
                {
                    shouldClear = clearRequested;
                    clearRequested = false;
                    nextBuffer = pendingBuffer;
                    pendingBuffer = null;
                    displayW = pendingDisplayWidth;
                    displayH = pendingDisplayHeight;
                }

                if (shouldClear && currentFrame is not null)
                {
                    RetireFrameLocked(currentFrame);
                    currentFrame = null;
                    cachedColorMatrix = null;
                }

                if (nextBuffer is not null)
                {
                    var built = BuildMetalFrameLocked(grContext, nextBuffer, displayW, displayH);
                    if (built is not null)
                    {
                        if (currentFrame is not null)
                            RetireFrameLocked(currentFrame);
                        currentFrame = built;
                        ReportMode(built.IsNv12
                            ? "GPU (Skia Metal NV12 direct)"
                            : "GPU (Skia Metal BGRA direct)");
                    }
                }

                if (currentFrame is null) return;

                var dest = CalculateDestRect(bounds.Size, currentFrame.DisplayWidth, currentFrame.DisplayHeight, stretch);
                if (dest.Width <= 0 || dest.Height <= 0) return;

                drawPaint ??= new SKPaint { IsAntialias = false, BlendMode = SKBlendMode.Src };

                canvas.Save();
                canvas.ClipRect(new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height));
                if (currentFrame.IsNv12 && currentFrame.YuvShader is not null)
                {
                    drawPaint.Shader = currentFrame.YuvShader;
                    canvas.Translate((float)dest.X, (float)dest.Y);
                    canvas.Scale((float)(dest.Width / currentFrame.Width), (float)(dest.Height / currentFrame.Height));
                    canvas.DrawRect(0, 0, currentFrame.Width, currentFrame.Height, drawPaint);
                    drawPaint.Shader = null;
                }
                else
                {
                    drawPaint.Shader = null;
                    var srcRect = new SKRect(0, 0, currentFrame.Width, currentFrame.Height);
                    var dstRect = new SKRect((float)dest.X, (float)dest.Y, (float)(dest.X + dest.Width), (float)(dest.Y + dest.Height));
                    canvas.DrawImage(currentFrame.Image0, srcRect, dstRect, LinearSampling, drawPaint);
                }
                canvas.Restore();
            }
        }

        private bool EnsureTextureCacheLocked()
        {
            if (textureCache != IntPtr.Zero)
                return true;

            var device = metalDevice ?? MTLDevice.SystemDefault;
            if (device is null)
                return false;

            var status = CVMetalTextureCacheCreate(IntPtr.Zero, IntPtr.Zero, device.Handle, IntPtr.Zero, out var created);
            if (status != 0 || created == IntPtr.Zero)
            {
                if (metalDevice is null) device.Dispose();
                return false;
            }

            metalDevice = device;
            textureCache = created;
            return true;
        }

        private MetalFrame? BuildMetalFrameLocked(GRContext grContext, CVPixelBuffer pixelBuffer, double displayWidth, double displayHeight)
        {
            var format = pixelBuffer.PixelFormatType;
            var width = checked((int)pixelBuffer.Width);
            var height = checked((int)pixelBuffer.Height);
            if (width <= 0 || height <= 0 || width > 8192 || height > 8192)
            {
                pixelBuffer.Dispose();
                return null;
            }

            var effW = displayWidth > 0 ? displayWidth : width;
            var effH = displayHeight > 0 ? displayHeight : height;

            if (format is CVPixelFormatType.CV420YpCbCr8BiPlanarVideoRange or CVPixelFormatType.CV420YpCbCr8BiPlanarFullRange)
            {
                return BuildNv12FrameLocked(grContext, pixelBuffer, width, height, effW, effH,
                    isFullRange: format == CVPixelFormatType.CV420YpCbCr8BiPlanarFullRange);
            }

            if (format == CVPixelFormatType.CV32BGRA)
            {
                return BuildBgraFrameLocked(grContext, pixelBuffer, width, height, effW, effH);
            }

            pixelBuffer.Dispose();
            TriggerFallback($"Unsupported Apple pixel format: {format}.");
            return null;
        }

        private MetalFrame? BuildNv12FrameLocked(
            GRContext grContext,
            CVPixelBuffer pixelBuffer,
            int width,
            int height,
            double displayWidth,
            double displayHeight,
            bool isFullRange)
        {
            var effect = Nv12Effect.Value;
            if (effect is null)
            {
                pixelBuffer.Dispose();
                TriggerNv12Fallback();
                return null;
            }

            var yW = checked((int)pixelBuffer.GetWidthOfPlane(0));
            var yH = checked((int)pixelBuffer.GetHeightOfPlane(0));
            var uvW = checked((int)pixelBuffer.GetWidthOfPlane(1));
            var uvH = checked((int)pixelBuffer.GetHeightOfPlane(1));
            if (yW <= 0 || yH <= 0 || uvW <= 0 || uvH <= 0)
            {
                pixelBuffer.Dispose();
                TriggerNv12Fallback();
                return null;
            }

            IntPtr cvTexY = IntPtr.Zero;
            IntPtr cvTexUv = IntPtr.Zero;
            GRBackendTexture? backendY = null;
            GRBackendTexture? backendUv = null;
            SKImage? imgY = null;
            SKImage? imgUv = null;
            SKShader? shaderY = null;
            SKShader? shaderCbCr = null;
            SKShader? yuvShader = null;

            try
            {
                if (CVMetalTextureCacheCreateTextureFromImage(
                        IntPtr.Zero, textureCache, pixelBuffer.Handle, IntPtr.Zero,
                        MtlPixelFormatR8Unorm, (nuint)yW, (nuint)yH, 0, out cvTexY) != 0 || cvTexY == IntPtr.Zero)
                {
                    pixelBuffer.Dispose();
                    TriggerNv12Fallback();
                    return null;
                }

                if (CVMetalTextureCacheCreateTextureFromImage(
                        IntPtr.Zero, textureCache, pixelBuffer.Handle, IntPtr.Zero,
                        MtlPixelFormatRG8Unorm, (nuint)uvW, (nuint)uvH, 1, out cvTexUv) != 0 || cvTexUv == IntPtr.Zero)
                {
                    CFRelease(cvTexY);
                    pixelBuffer.Dispose();
                    TriggerNv12Fallback();
                    return null;
                }

                var mtlTexY = CVMetalTextureGetTexture(cvTexY);
                var mtlTexUv = CVMetalTextureGetTexture(cvTexUv);
                if (mtlTexY == IntPtr.Zero || mtlTexUv == IntPtr.Zero)
                {
                    CFRelease(cvTexY);
                    CFRelease(cvTexUv);
                    pixelBuffer.Dispose();
                    TriggerNv12Fallback();
                    return null;
                }

                backendY = new GRBackendTexture(yW, yH, false, new GRMtlTextureInfo(mtlTexY));
                backendUv = new GRBackendTexture(uvW, uvH, false, new GRMtlTextureInfo(mtlTexUv));

                bool useAlphaY = resolvedUseAlphaY;
                if (resolvedYColorType is { } cachedColorType)
                {
                    imgY = SKImage.FromTexture(
                        grContext,
                        backendY,
                        GRSurfaceOrigin.TopLeft,
                        cachedColorType,
                        useAlphaY ? SKAlphaType.Premul : SKAlphaType.Opaque);
                }
                else
                {
                    imgY = SKImage.FromTexture(grContext, backendY, GRSurfaceOrigin.TopLeft, SKColorType.R8Unorm, SKAlphaType.Opaque);
                    if (imgY is not null)
                    {
                        resolvedYColorType = SKColorType.R8Unorm;
                        resolvedUseAlphaY = false;
                    }
                    else
                    {
                        imgY = SKImage.FromTexture(grContext, backendY, GRSurfaceOrigin.TopLeft, SKColorType.Gray8, SKAlphaType.Opaque);
                        if (imgY is not null)
                        {
                            resolvedYColorType = SKColorType.Gray8;
                            resolvedUseAlphaY = false;
                        }
                        else
                        {
                            imgY = SKImage.FromTexture(grContext, backendY, GRSurfaceOrigin.TopLeft, SKColorType.Alpha8, SKAlphaType.Premul);
                            if (imgY is not null)
                            {
                                resolvedYColorType = SKColorType.Alpha8;
                                resolvedUseAlphaY = true;
                            }
                        }
                    }
                    useAlphaY = resolvedUseAlphaY;
                }
                imgUv = SKImage.FromTexture(grContext, backendUv, GRSurfaceOrigin.TopLeft, SKColorType.Rg88, SKAlphaType.Opaque);

                if (imgY is null || imgUv is null)
                {
                    imgY?.Dispose();
                    imgUv?.Dispose();
                    backendY.Dispose();
                    backendUv.Dispose();
                    CFRelease(cvTexY);
                    CFRelease(cvTexUv);
                    pixelBuffer.Dispose();
                    TriggerNv12Fallback();
                    return null;
                }

                if (cachedColorMatrix is null || cachedColorHeight != yH)
                {
                    cachedColorMatrix = ResolveColorMatrixMode(pixelBuffer, yH);
                    cachedColorHeight = yH;
                }

                shaderY = imgY.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearSampling);
                shaderCbCr = imgUv.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearSampling);
                using var children = new SKRuntimeEffectChildren(effect)
                {
                    ["texY"] = shaderY,
                    ["texCbCr"] = shaderCbCr
                };
                nv12Uniforms ??= new SKRuntimeEffectUniforms(effect);
                uvScaleBuffer[0] = (float)uvW / yW;
                uvScaleBuffer[1] = (float)uvH / yH;
                nv12Uniforms["uvScale"] = uvScaleBuffer;
                nv12Uniforms["colorMatrix"] = cachedColorMatrix.Value;
                nv12Uniforms["isFullRange"] = isFullRange ? 1.0f : 0.0f;
                nv12Uniforms["useAlphaY"] = useAlphaY ? 1.0f : 0.0f;
                yuvShader = effect.ToShader(nv12Uniforms, children);
                if (yuvShader is null)
                {
                    shaderY.Dispose();
                    shaderCbCr.Dispose();
                    imgY.Dispose();
                    imgUv.Dispose();
                    backendY.Dispose();
                    backendUv.Dispose();
                    CFRelease(cvTexY);
                    CFRelease(cvTexUv);
                    pixelBuffer.Dispose();
                    TriggerNv12Fallback();
                    return null;
                }

                return new MetalFrame
                {
                    PixelBuffer = pixelBuffer,
                    CvTex0 = cvTexY,
                    CvTex1 = cvTexUv,
                    BackendTex0 = backendY,
                    BackendTex1 = backendUv,
                    Image0 = imgY,
                    Image1 = imgUv,
                    ShaderY = shaderY,
                    ShaderCbCr = shaderCbCr,
                    YuvShader = yuvShader,
                    Width = yW,
                    Height = yH,
                    DisplayWidth = displayWidth,
                    DisplayHeight = displayHeight,
                    IsNv12 = true
                };
            }
            catch
            {
                yuvShader?.Dispose();
                shaderY?.Dispose();
                shaderCbCr?.Dispose();
                imgY?.Dispose();
                imgUv?.Dispose();
                backendY?.Dispose();
                backendUv?.Dispose();
                if (cvTexY != IntPtr.Zero) CFRelease(cvTexY);
                if (cvTexUv != IntPtr.Zero) CFRelease(cvTexUv);
                pixelBuffer.Dispose();
                TriggerNv12Fallback();
                return null;
            }
        }

        private MetalFrame? BuildBgraFrameLocked(
            GRContext grContext,
            CVPixelBuffer pixelBuffer,
            int width,
            int height,
            double displayWidth,
            double displayHeight)
        {
            IntPtr cvTex = IntPtr.Zero;
            GRBackendTexture? backendTex = null;
            SKImage? image = null;
            try
            {
                if (CVMetalTextureCacheCreateTextureFromImage(
                        IntPtr.Zero, textureCache, pixelBuffer.Handle, IntPtr.Zero,
                        MtlPixelFormatBGRA8Unorm, (nuint)width, (nuint)height, 0, out cvTex) != 0 || cvTex == IntPtr.Zero)
                {
                    pixelBuffer.Dispose();
                    TriggerFallback("CoreVideo could not create a BGRA Metal texture from pixel buffer.");
                    return null;
                }

                var mtlTex = CVMetalTextureGetTexture(cvTex);
                if (mtlTex == IntPtr.Zero)
                {
                    CFRelease(cvTex);
                    pixelBuffer.Dispose();
                    TriggerFallback("CoreVideo returned a null Metal texture.");
                    return null;
                }

                backendTex = new GRBackendTexture(width, height, false, new GRMtlTextureInfo(mtlTex));
                image = SKImage.FromTexture(grContext, backendTex, GRSurfaceOrigin.TopLeft, SKColorType.Bgra8888, SKAlphaType.Opaque);
                if (image is null)
                {
                    backendTex.Dispose();
                    CFRelease(cvTex);
                    pixelBuffer.Dispose();
                    TriggerFallback("Skia could not wrap the Metal BGRA texture.");
                    return null;
                }

                return new MetalFrame
                {
                    PixelBuffer = pixelBuffer,
                    CvTex0 = cvTex,
                    BackendTex0 = backendTex,
                    Image0 = image,
                    Width = width,
                    Height = height,
                    DisplayWidth = displayWidth,
                    DisplayHeight = displayHeight,
                    IsNv12 = false
                };
            }
            catch (Exception ex)
            {
                image?.Dispose();
                backendTex?.Dispose();
                if (cvTex != IntPtr.Zero) CFRelease(cvTex);
                pixelBuffer.Dispose();
                TriggerFallback(ex.Message);
                return null;
            }
        }

        private static float ResolveColorMatrixMode(CVPixelBuffer pixelBuffer, int height)
        {
            try
            {
                var matrix = pixelBuffer.GetAttachment<NSString>(CVImageBuffer.YCbCrMatrixKey, out _);
                if (matrix is not null)
                {
                    if (matrix.Equals(CVImageBuffer.YCbCrMatrix_ITU_R_2020)) return 2.0f;
                    if (matrix.Equals(CVImageBuffer.YCbCrMatrix_ITU_R_709_2)) return 1.0f;
                    if (matrix.Equals(CVImageBuffer.YCbCrMatrix_ITU_R_601_4)) return 0.0f;
                }
            }
            catch
            {
                // Fall back to resolution heuristic if attachment lookup fails.
            }
            return height >= 720 ? 1.0f : 0.0f;
        }

        private void RetireFrameLocked(MetalFrame frame)
        {
            retiredFrames.Enqueue(frame);
            bool evicted = false;
            while (retiredFrames.Count > MaxRetiredFrames)
            {
                retiredFrames.Dequeue().Dispose();
                evicted = true;
            }
            if (evicted && ++framesSinceFlush >= 30 && textureCache != IntPtr.Zero)
            {
                framesSinceFlush = 0;
                CVMetalTextureCacheFlush(textureCache, 0);
            }
        }

        private void ReportMode(string mode)
        {
            if (reportedMode == mode) return;
            reportedMode = mode;
            Dispatcher.UIThread.Post(() => owner.OnMetalModeActive(host, mode));
        }

        private void TriggerNv12Fallback()
        {
            if (nv12FallbackTriggered) return;
            nv12FallbackTriggered = true;
            Dispatcher.UIThread.Post(() => owner.OnNv12Unsupported(host));
        }

        private void TriggerFallback(string reason)
        {
            if (fallbackTriggered) return;
            fallbackTriggered = true;
            CVPixelBuffer? dropped;
            lock (handoffSync)
            {
                dropped = pendingBuffer;
                pendingBuffer = null;
            }
            dropped?.Dispose();
            Dispatcher.UIThread.Post(() => owner.OnMetalFallback(host, reason));
        }

        private void ReleaseGpuResourcesLocked()
        {
            currentFrame?.Dispose();
            currentFrame = null;
            while (retiredFrames.Count > 0)
                retiredFrames.Dequeue().Dispose();
            if (textureCache != IntPtr.Zero)
            {
                CVMetalTextureCacheFlush(textureCache, 0);
                CFRelease(textureCache);
                textureCache = IntPtr.Zero;
            }
            framesSinceFlush = 0;
            cachedColorMatrix = null;
            cachedColorHeight = 0;
            metalDevice?.Dispose();
            metalDevice = null;
            nv12Uniforms?.Dispose();
            nv12Uniforms = null;
            drawPaint?.Dispose();
            drawPaint = null;
        }

        public void ReleaseForDetach()
        {
            CVPixelBuffer? dropped;
            lock (handoffSync)
            {
                dropped = pendingBuffer;
                pendingBuffer = null;
            }
            dropped?.Dispose();

            lock (gpuSync)
            {
                ReleaseGpuResourcesLocked();
            }
        }

        public void Dispose()
        {
            disposed = true;
            ReleaseForDetach();
        }
    }
}
