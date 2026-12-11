using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using SkiaSharp;

namespace LuminaUI.Video.Linux;

/// <summary>
/// Renders planar I420 (YUV 4:2:0) video frames directly into Avalonia's Skia GPU render pass
/// using three reusable GL_R8 textures and a SkSL YUV->RGB shader. Eliminates LibVLC CPU swscale
/// RGB conversion, WriteableBitmap memcpy, and intermediate FBO copies.
/// Automatically falls back to the player's CPU RV32 WriteableBitmap path when no GPU GRContext
/// or OpenGL entry points are available (e.g. headless/software rendering).
/// </summary>
internal sealed unsafe class LinuxVideoVisual : Control
{
    private const uint GlTexture2D = 0x0DE1;
    private const uint GlTextureMinFilter = 0x2801;
    private const uint GlTextureMagFilter = 0x2802;
    private const uint GlWrapS = 0x2802;
    private const uint GlWrapT = 0x2803;
    private const int GlLinear = 0x2601;
    private const int GlClampToEdge = 0x812F;
    private const uint GlR8 = 0x8229;
    private const uint GlRed = 0x1903;
    private const uint GlUnsignedByte = 0x1401;
    private const uint GlUnpackRowLength = 0x0CF2;
    private const uint GlUnpackAlignment = 0x0CF5;

    private static readonly Lazy<GlFunctions?> Gl = new(LoadGlFunctions);
    private static readonly Lazy<SKRuntimeEffect?> YuvEffect = new(CompileYuvEffect);

    private readonly LinuxVideoPlayer owner;
    private readonly GpuYuvState gpuState;
    private Stretch stretch = Stretch.Uniform;
    private bool fallbackNotified;

    public LinuxVideoVisual(LinuxVideoPlayer owner)
    {
        this.owner = owner;
        ClipToBounds = true;
        gpuState = new GpuYuvState(owner, OnGpuCapabilityDetected);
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

    public void NotifyFrameAvailable() => InvalidateVisual();

    public void ReleaseResources() => gpuState.MarkDisposed();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        var implName = TopLevel.GetTopLevel(this)?.PlatformImpl?.GetType().FullName ?? string.Empty;
        var isHeadless = implName.Contains("Headless", StringComparison.OrdinalIgnoreCase);
        if (!isHeadless && Gl.Value is not null && YuvEffect.Value is not null)
            owner.SetGpuYuvEnabled(true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        gpuState.MarkDisposed();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnGpuCapabilityDetected(bool available)
    {
        if (available)
        {
            Dispatcher.UIThread.Post(() => owner.SetGpuYuvEnabled(true));
        }
        else if (!fallbackNotified)
        {
            fallbackNotified = true;
            Dispatcher.UIThread.Post(() => owner.SetGpuYuvEnabled(false));
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        context.Custom(new DirectYuvDrawOperation(new Rect(Bounds.Size), gpuState, stretch));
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

    private static SKRuntimeEffect? CompileYuvEffect()
    {
        const string sksl = """
            uniform shader texY;
            uniform shader texU;
            uniform shader texV;
            uniform float2 uvScale;
            uniform float isBt709;
            uniform float useAlpha;

            half4 main(float2 coord) {
                half4 sy = texY.eval(coord);
                half4 su = texU.eval(coord * uvScale);
                half4 sv = texV.eval(coord * uvScale);
                float y = mix(sy.r, sy.a, useAlpha);
                float u = mix(su.r, su.a, useAlpha) - 0.5;
                float v = mix(sv.r, sv.a, useAlpha) - 0.5;
                float y1 = (y - 16.0 / 255.0) * (255.0 / 219.0);
                float r709 = y1 + 1.5748 * v;
                float g709 = y1 - 0.1873 * u - 0.4681 * v;
                float b709 = y1 + 1.8556 * u;
                float r601 = y1 + 1.4020 * v;
                float g601 = y1 - 0.344136 * u - 0.714136 * v;
                float b601 = y1 + 1.7720 * u;
                float r = mix(r601, r709, isBt709);
                float g = mix(g601, g709, isBt709);
                float b = mix(b601, b709, isBt709);
                return half4(clamp(r, 0.0, 1.0), clamp(g, 0.0, 1.0), clamp(b, 0.0, 1.0), 1.0);
            }
            """;
        var effect = SKRuntimeEffect.CreateShader(sksl, out _);
        return effect;
    }

    private static GlFunctions? LoadGlFunctions()
    {
        nint lib = 0;
        foreach (var name in new[] { "libGL.so.1", "libGL.so", "libGLESv2.so.2", "libGLESv2.so" })
        {
            if (NativeLibrary.TryLoad(name, out lib))
                break;
        }
        if (lib == 0) return null;

        if (!NativeLibrary.TryGetExport(lib, "glGenTextures", out var gen) ||
            !NativeLibrary.TryGetExport(lib, "glDeleteTextures", out var del) ||
            !NativeLibrary.TryGetExport(lib, "glBindTexture", out var bind) ||
            !NativeLibrary.TryGetExport(lib, "glTexParameteri", out var param) ||
            !NativeLibrary.TryGetExport(lib, "glTexImage2D", out var img) ||
            !NativeLibrary.TryGetExport(lib, "glTexSubImage2D", out var subImg) ||
            !NativeLibrary.TryGetExport(lib, "glPixelStorei", out var store))
        {
            return null;
        }

        return new GlFunctions(gen, del, bind, param, img, subImg, store);
    }

    private sealed class GlFunctions(nint gen, nint del, nint bind, nint param, nint img, nint subImg, nint store)
    {
        public readonly delegate* unmanaged[Cdecl]<int, uint*, void> GenTextures = (delegate* unmanaged[Cdecl]<int, uint*, void>)gen;
        public readonly delegate* unmanaged[Cdecl]<int, uint*, void> DeleteTextures = (delegate* unmanaged[Cdecl]<int, uint*, void>)del;
        public readonly delegate* unmanaged[Cdecl]<uint, uint, void> BindTexture = (delegate* unmanaged[Cdecl]<uint, uint, void>)bind;
        public readonly delegate* unmanaged[Cdecl]<uint, uint, int, void> TexParameteri = (delegate* unmanaged[Cdecl]<uint, uint, int, void>)param;
        public readonly delegate* unmanaged[Cdecl]<uint, int, int, int, int, int, uint, uint, void*, void> TexImage2D =
            (delegate* unmanaged[Cdecl]<uint, int, int, int, int, int, uint, uint, void*, void>)img;
        public readonly delegate* unmanaged[Cdecl]<uint, int, int, int, int, int, uint, uint, void*, void> TexSubImage2D =
            (delegate* unmanaged[Cdecl]<uint, int, int, int, int, int, uint, uint, void*, void>)subImg;
        public readonly delegate* unmanaged[Cdecl]<uint, int, void> PixelStorei = (delegate* unmanaged[Cdecl]<uint, int, void>)store;
    }

    private sealed class GpuYuvState(LinuxVideoPlayer owner, Action<bool> capabilityCallback)
    {
        private uint texY, texU, texV;
        private GRBackendTexture? backendY, backendU, backendV;
        private SKImage? imgY, imgU, imgV;
        private int texWidth, texHeight, texUvWidth, texUvHeight;
        private bool usesAlphaChannel;
        private bool capabilityReported;
        private volatile bool disposed;

        public void MarkDisposed() => disposed = true;

        public void RenderToSkia(ImmediateDrawingContext context, Rect bounds, Stretch stretch)
        {
            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null)
            {
                ReportCapability(false);
                return;
            }

            using var lease = leaseFeature.Lease();
            var grContext = lease.GrContext;
            var canvas = lease.SkCanvas;
            var gl = Gl.Value;
            var effect = YuvEffect.Value;

            if (disposed)
            {
                ReleaseGlTextures(gl, grContext);
                return;
            }

            if (grContext is null || canvas is null || gl is null || effect is null)
            {
                ReportCapability(false);
                return;
            }

            ReportCapability(true);

            // Acquire latest I420 frame (if any) and upload directly to the 3 persistent GL_R8 textures.
            var hasVisibleFrame = owner.WithLockedYuvFrame((yPtr, uPtr, vPtr, w, h, visW, visH, yPitch, uvPitch, hasNew) =>
            {
                if (w <= 0 || h <= 0 || visW <= 0 || visH <= 0) return false;
                int uvW = (w + 1) / 2;
                int uvH = (h + 1) / 2;

                if (texY == 0 || texWidth != w || texHeight != h || texUvWidth != uvW || texUvHeight != uvH)
                {
                    if (!CreateTextures(gl, grContext, w, h, uvW, uvH))
                        return false;
                }

                if (hasNew && yPtr is not null && uPtr is not null && vPtr is not null)
                {
                    gl.PixelStorei(GlUnpackAlignment, 1);

                    gl.BindTexture(GlTexture2D, texY);
                    gl.PixelStorei(GlUnpackRowLength, yPitch);
                    gl.TexSubImage2D(GlTexture2D, 0, 0, 0, w, h, GlRed, GlUnsignedByte, yPtr);

                    gl.BindTexture(GlTexture2D, texU);
                    gl.PixelStorei(GlUnpackRowLength, uvPitch);
                    gl.TexSubImage2D(GlTexture2D, 0, 0, 0, uvW, uvH, GlRed, GlUnsignedByte, uPtr);

                    gl.BindTexture(GlTexture2D, texV);
                    gl.PixelStorei(GlUnpackRowLength, uvPitch);
                    gl.TexSubImage2D(GlTexture2D, 0, 0, 0, uvW, uvH, GlRed, GlUnsignedByte, vPtr);

                    gl.PixelStorei(GlUnpackRowLength, 0);
                    gl.PixelStorei(GlUnpackAlignment, 4);
                    gl.BindTexture(GlTexture2D, 0);
                    grContext.ResetContext();
                }

                if (imgY is null || imgU is null || imgV is null)
                    return false;

                var dest = CalculateDestRect(bounds.Size, visW, visH, stretch);
                if (dest.Width <= 0 || dest.Height <= 0) return true;

                var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
                using var shaderY = imgY.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling);
                using var shaderU = imgU.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling);
                using var shaderV = imgV.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling);
                using var children = new SKRuntimeEffectChildren(effect)
                {
                    ["texY"] = shaderY,
                    ["texU"] = shaderU,
                    ["texV"] = shaderV
                };
                using var uniforms = new SKRuntimeEffectUniforms(effect)
                {
                    ["uvScale"] = new[] { (float)uvW / w, (float)uvH / h },
                    ["isBt709"] = visH >= 720 ? 1.0f : 0.0f,
                    ["useAlpha"] = usesAlphaChannel ? 1.0f : 0.0f
                };
                using var yuvShader = effect.ToShader(uniforms, children);
                using var paint = new SKPaint { Shader = yuvShader, IsAntialias = false, BlendMode = SKBlendMode.Src };

                canvas.Save();
                canvas.ClipRect(new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height));
                canvas.Translate((float)dest.X, (float)dest.Y);
                canvas.Scale((float)(dest.Width / visW), (float)(dest.Height / visH));
                canvas.DrawRect(0, 0, visW, visH, paint);
                canvas.Restore();
                return true;
            });

            if (!hasVisibleFrame && texY != 0)
            {
                // Source cleared: release GPU textures promptly.
                ReleaseGlTextures(gl, grContext);
            }
        }

        private bool CreateTextures(GlFunctions gl, GRContext grContext, int w, int h, int uvW, int uvH)
        {
            ReleaseGlTextures(gl, grContext);

            uint* ids = stackalloc uint[3];
            gl.GenTextures(3, ids);
            texY = ids[0];
            texU = ids[1];
            texV = ids[2];
            if (texY == 0 || texU == 0 || texV == 0)
            {
                ReleaseGlTextures(gl, grContext);
                return false;
            }

            InitR8Texture(gl, texY, w, h);
            InitR8Texture(gl, texU, uvW, uvH);
            InitR8Texture(gl, texV, uvW, uvH);
            gl.BindTexture(GlTexture2D, 0);
            grContext.ResetContext();

            backendY = new GRBackendTexture(w, h, false, new GRGlTextureInfo(GlTexture2D, texY, GlR8));
            backendU = new GRBackendTexture(uvW, uvH, false, new GRGlTextureInfo(GlTexture2D, texU, GlR8));
            backendV = new GRBackendTexture(uvW, uvH, false, new GRGlTextureInfo(GlTexture2D, texV, GlR8));

            usesAlphaChannel = false;
            imgY = SKImage.FromTexture(grContext, backendY, GRSurfaceOrigin.TopLeft, SKColorType.Gray8);
            imgU = SKImage.FromTexture(grContext, backendU, GRSurfaceOrigin.TopLeft, SKColorType.Gray8);
            imgV = SKImage.FromTexture(grContext, backendV, GRSurfaceOrigin.TopLeft, SKColorType.Gray8);

            if (imgY is null || imgU is null || imgV is null)
            {
                imgY?.Dispose(); imgU?.Dispose(); imgV?.Dispose();
                usesAlphaChannel = true;
                imgY = SKImage.FromTexture(grContext, backendY, GRSurfaceOrigin.TopLeft, SKColorType.Alpha8);
                imgU = SKImage.FromTexture(grContext, backendU, GRSurfaceOrigin.TopLeft, SKColorType.Alpha8);
                imgV = SKImage.FromTexture(grContext, backendV, GRSurfaceOrigin.TopLeft, SKColorType.Alpha8);
            }

            if (imgY is null || imgU is null || imgV is null)
            {
                ReleaseGlTextures(gl, grContext);
                ReportCapability(false);
                return false;
            }

            texWidth = w;
            texHeight = h;
            texUvWidth = uvW;
            texUvHeight = uvH;
            return true;
        }

        private static void InitR8Texture(GlFunctions gl, uint id, int w, int h)
        {
            gl.BindTexture(GlTexture2D, id);
            gl.TexParameteri(GlTexture2D, GlTextureMinFilter, GlLinear);
            gl.TexParameteri(GlTexture2D, GlTextureMagFilter, GlLinear);
            gl.TexParameteri(GlTexture2D, GlWrapS, GlClampToEdge);
            gl.TexParameteri(GlTexture2D, GlWrapT, GlClampToEdge);
            gl.TexImage2D(GlTexture2D, 0, (int)GlR8, w, h, 0, GlRed, GlUnsignedByte, null);
        }

        private void ReleaseGlTextures(GlFunctions? gl, GRContext? grContext)
        {
            imgY?.Dispose(); imgY = null;
            imgU?.Dispose(); imgU = null;
            imgV?.Dispose(); imgV = null;
            backendY?.Dispose(); backendY = null;
            backendU?.Dispose(); backendU = null;
            backendV?.Dispose(); backendV = null;
            if (gl is not null && (texY != 0 || texU != 0 || texV != 0))
            {
                uint* ids = stackalloc uint[3] { texY, texU, texV };
                gl.DeleteTextures(3, ids);
                grContext?.ResetContext();
            }
            texY = texU = texV = 0;
            texWidth = texHeight = texUvWidth = texUvHeight = 0;
        }

        private void ReportCapability(bool available)
        {
            if (capabilityReported && available) return;
            capabilityReported = true;
            capabilityCallback(available);
        }
    }

    private sealed class DirectYuvDrawOperation(Rect bounds, GpuYuvState state, Stretch stretch) : ICustomDrawOperation
    {
        public Rect Bounds { get; } = bounds;
        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Point p) => Bounds.Contains(p);
        public void Render(ImmediateDrawingContext context) => state.RenderToSkia(context, Bounds, stretch);
        public void Dispose() { }
    }
}
