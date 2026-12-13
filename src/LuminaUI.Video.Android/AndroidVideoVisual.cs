using System.Runtime.CompilerServices;
using Android.Graphics;
using Android.Opengl;
using Android.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using Java.Nio;
using SkiaSharp;

namespace LuminaUI.Video.Android;

/// <summary>
/// Renders Android ExoPlayer frames directly from an external OpenGL ES <see cref="SurfaceTexture"/>
/// into Avalonia's Skia GPU render pass (zero intermediate FBO and zero <c>glCopyTexSubImage2D</c> snapshot).
/// Automatically falls back to an adaptive source-sized <see cref="OpenGlControlBase"/> if direct Skia OES
/// wrapping is unavailable or a non-axis-aligned surface transform is encountered.
/// </summary>
internal sealed class AndroidVideoVisual : Control
{
    private const int ExternalTexture = 0x8D65;
    private const uint GlRgba8 = 0x8058;
    private const double MinInitSurfaceDip = 16;
    private const double MaxFboDimensionPx = 4096;

    private readonly AndroidVideoPlayer owner;
    private readonly DirectOesState directState;
    private AndroidVideoSurface? fallbackSurface;
    private TopLevel? attachedTopLevel;
    private double renderScaling = 1;
    private int videoWidth, videoHeight;
    private float pixelRatio = 1;
    private Stretch stretch = Stretch.Uniform;
    private bool usingFallback;
    private bool stopped;

    public AndroidVideoVisual(AndroidVideoPlayer owner)
    {
        this.owner = owner;
        ClipToBounds = true;
        directState = new DirectOesState(this, owner);
    }

    public Stretch Stretch
    {
        get => stretch;
        set
        {
            if (stretch == value) return;
            stretch = value;
            if (usingFallback) InvalidateArrange();
            else InvalidateVisual();
        }
    }

    public void SetVideoSize(int width, int height, float ratio)
    {
        var normalizedRatio = ratio > 0 ? ratio : 1f;
        if (videoWidth == width && videoHeight == height && pixelRatio == normalizedRatio) return;
        videoWidth = width;
        videoHeight = height;
        pixelRatio = normalizedRatio;
        directState.SetVideoSize(width, height, normalizedRatio);
        if (usingFallback)
        {
            fallbackSurface?.SetHasVideoSize(width > 0 && height > 0);
            InvalidateArrange();
        }
        else
        {
            InvalidateVisual();
        }
    }

    public void ClearFrame()
    {
        videoWidth = 0;
        videoHeight = 0;
        directState.SetVideoSize(0, 0, 1);
        if (usingFallback)
        {
            fallbackSurface?.SetHasVideoSize(false);
            fallbackSurface?.ClearFrame();
        }
        else
        {
            directState.ClearFrame();
            InvalidateVisual();
        }
    }

    public void Stop()
    {
        stopped = true;
        directState.StopAndRelease(permanent: true);
        fallbackSurface?.Stop();
    }

    internal void ActivateFallback()
    {
        if (usingFallback || stopped) return;
        usingFallback = true;
        directState.StopAndRelease(permanent: true);
        fallbackSurface = new AndroidVideoSurface(owner)
        {
            RenderTransformOrigin = RelativePoint.TopLeft,
            RenderScaling = renderScaling
        };
        fallbackSurface.SetHasVideoSize(videoWidth > 0 && videoHeight > 0);
        RenderOptions.SetBitmapInterpolationMode(fallbackSurface, BitmapInterpolationMode.LowQuality);
        VisualChildren.Add(fallbackSurface);
        LogicalChildren.Add(fallbackSurface);
        InvalidateMeasure();
        InvalidateArrange();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        attachedTopLevel = TopLevel.GetTopLevel(this);
        directState.OnAttached(ElementComposition.GetElementVisual(this)?.Compositor, attachedTopLevel);
        if (attachedTopLevel is not null)
        {
            renderScaling = attachedTopLevel.RenderScaling > 0 ? attachedTopLevel.RenderScaling : 1;
            if (fallbackSurface is not null) fallbackSurface.RenderScaling = renderScaling;
            attachedTopLevel.ScalingChanged += OnScalingChanged;
        }
        if (usingFallback) InvalidateArrange();
        else InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (attachedTopLevel is not null)
        {
            attachedTopLevel.ScalingChanged -= OnScalingChanged;
            attachedTopLevel = null;
        }
        if (!usingFallback)
            directState.StopAndRelease(permanent: false);
        base.OnDetachedFromVisualTree(e);
    }

    private void OnScalingChanged(object? sender, EventArgs e)
    {
        if (attachedTopLevel is null) return;
        renderScaling = attachedTopLevel.RenderScaling > 0 ? attachedTopLevel.RenderScaling : 1;
        if (fallbackSurface is not null) fallbackSurface.RenderScaling = renderScaling;
        if (usingFallback) InvalidateArrange();
        else InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        fallbackSurface?.Measure(availableSize);
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!usingFallback || fallbackSurface is null)
            return finalSize;

        if (finalSize.Width <= 0 || finalSize.Height <= 0)
        {
            fallbackSurface.Arrange(new Avalonia.Rect(0, 0, MinInitSurfaceDip, MinInitSurfaceDip));
            fallbackSurface.RenderTransform = null;
            return finalSize;
        }

        if (videoWidth <= 0 || videoHeight <= 0)
        {
            var w = Math.Min(finalSize.Width, MinInitSurfaceDip);
            var h = Math.Min(finalSize.Height, MinInitSurfaceDip);
            fallbackSurface.Arrange(new Avalonia.Rect(0, 0, w, h));
            fallbackSurface.RenderTransform = null;
            return finalSize;
        }

        var scaling = renderScaling > 0 ? renderScaling : 1;
        var dest = CalculateDestRect(finalSize, videoWidth * (double)pixelRatio, videoHeight, stretch);

        double targetPxW = Math.Clamp(Math.Min(videoWidth * (double)pixelRatio, dest.Width * scaling), 1, MaxFboDimensionPx);
        double targetPxH = Math.Clamp(Math.Min(videoHeight, dest.Height * scaling), 1, MaxFboDimensionPx);
        double surfaceDipW = Math.Max(1.0 / scaling, targetPxW / scaling);
        double surfaceDipH = Math.Max(1.0 / scaling, targetPxH / scaling);

        fallbackSurface.Measure(new Size(surfaceDipW, surfaceDipH));
        fallbackSurface.Arrange(new Avalonia.Rect(0, 0, surfaceDipW, surfaceDipH));

        double scaleX = dest.Width / surfaceDipW;
        double scaleY = dest.Height / surfaceDipH;
        fallbackSurface.RenderTransform = new MatrixTransform(
            Avalonia.Matrix.CreateScale(scaleX, scaleY) * Avalonia.Matrix.CreateTranslation(dest.X, dest.Y));

        return finalSize;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (usingFallback || stopped || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        context.Custom(new DirectOesDrawOperation(
            new Avalonia.Rect(Bounds.Size),
            directState,
            stretch));
    }

    private static Avalonia.Rect CalculateDestRect(Size hostSize, double sourceW, double sourceH, Stretch stretch)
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
        return new Avalonia.Rect((hostSize.Width - destW) / 2.0, (hostSize.Height - destH) / 2.0, destW, destH);
    }

    private static void DispatchToUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    private sealed class DirectOesState(AndroidVideoVisual host, AndroidVideoPlayer owner)
    {
        private static readonly object PendingDeleteSync = new();
        private static readonly Dictionary<long, List<OesResources>> PendingDeleteByContext = new();
        private static int pendingDeleteCount;
        private static long nextPendingSequence;
        private static readonly ConditionalWeakTable<Compositor, CompositionCustomVisual> CleanupDispatchers = new();

        private sealed class CleanupRequest(long contextHandle, WeakReference<IPlatformGraphicsContext?> graphicsContext)
        {
            public long ContextHandle { get; } = contextHandle;
            public WeakReference<IPlatformGraphicsContext?> GraphicsContext { get; } = graphicsContext;
        }

        private enum InitResult
        {
            Initialized,
            Cancelled,
            Failed,
        }

        private sealed class OesResources(
            SurfaceTexture texture,
            Surface surface,
            DirectFrameListener listener,
            int textureId,
            long ownerGlContextHandle,
            IPlatformGraphicsContext? ownerGraphicsContext)
        {
            private readonly WeakReference<IPlatformGraphicsContext?> ownerGraphicsContextRef = new(ownerGraphicsContext);
            private readonly object gate = new();
            private int activeUsers;
            private int pending;
            private int nativeReleased;
            private int glDeleted;
            private bool releaseRequested;
            private bool released;
            private Action<OesResources>? onRelease;

            public SurfaceTexture Texture { get; } = texture;
            public Surface Surface { get; } = surface;
            public DirectFrameListener Listener { get; } = listener;
            public int TextureId { get; } = textureId;
            public long OwnerGlContextHandle { get; } = ownerGlContextHandle;
            public bool HasTrackedGraphicsContext { get; } = ownerGraphicsContext is not null;
            public long PendingSequence { get; set; }
            public bool IsGlDeleted => Volatile.Read(ref glDeleted) != 0;

            public bool TryGetGraphicsContext(out IPlatformGraphicsContext? context)
                => ownerGraphicsContextRef.TryGetTarget(out context) && context is not null;

            public bool TryMarkPending() => Interlocked.Exchange(ref pending, 1) == 0;
            public bool ConsumePending() => Interlocked.Exchange(ref pending, 0) != 0;
            public void MarkGlDeleted() => Volatile.Write(ref glDeleted, 1);

            public bool TryEnterRender()
            {
                lock (gate)
                {
                    if (releaseRequested || released)
                        return false;
                    activeUsers++;
                    return true;
                }
            }

            public void ExitRender(Action? beforeRelease = null)
            {
                Action<OesResources>? callback = null;
                lock (gate)
                {
                    activeUsers--;
                    if (activeUsers == 0 && releaseRequested && !released)
                    {
                        released = true;
                        callback = onRelease;
                        onRelease = null;
                    }
                }
                if (callback is not null)
                {
                    beforeRelease?.Invoke();
                    callback(this);
                }
            }

            public void RequestRelease(Action<OesResources> releaseAction)
            {
                bool runNow = false;
                lock (gate)
                {
                    if (released)
                        return;
                    releaseRequested = true;
                    if (activeUsers == 0)
                    {
                        released = true;
                        runNow = true;
                    }
                    else
                    {
                        onRelease = releaseAction;
                    }
                }
                if (runNow)
                    releaseAction(this);
            }

            public void ReleaseNativeObjects()
            {
                if (Interlocked.Exchange(ref nativeReleased, 1) != 0)
                    return;
                try { Texture.SetOnFrameAvailableListener(null); } catch { }
                try { Surface.Release(); } catch { }
                try { Texture.Release(); } catch { }
                try { Surface.Dispose(); } catch { }
                try { Texture.Dispose(); } catch { }
                try { Listener.Dispose(); } catch { }
            }
        }

        private readonly AndroidVideoVisual host = host;
        private readonly object sync = new();
        private readonly float[] transform = new float[16];
        private Compositor? compositor;
        private WeakReference<TopLevel>? hostTopLevel;
        private OesResources? currentResources;
        private int active, generation, frameEpoch;
        private bool canInitialize, permanentlyStopped, hasFrame;
        private volatile bool failedOrFallback;
        private int videoWidth, videoHeight;
        private float pixelRatio = 1;

        public void OnAttached(Compositor? targetCompositor, TopLevel? topLevel)
        {
            lock (sync)
            {
                if (targetCompositor is not null)
                    compositor = targetCompositor;
                if (topLevel is not null)
                    hostTopLevel = new WeakReference<TopLevel>(topLevel);
                if (!permanentlyStopped)
                    canInitialize = true;
            }
        }

        public void SetVideoSize(int width, int height, float ratio)
        {
            lock (sync)
            {
                videoWidth = width;
                videoHeight = height;
                pixelRatio = ratio;
            }
        }

        public void ClearFrame() => ReleaseResources(stopInitialization: false, permanent: false);

        public void StopAndRelease(bool permanent) => ReleaseResources(stopInitialization: true, permanent: permanent);

        private void ReleaseResources(bool stopInitialization, bool permanent)
        {
            OesResources? oldResources;
            Compositor? targetCompositor;
            WeakReference<TopLevel>? targetTopLevel;
            int releaseGen;
            lock (sync)
            {
                if (permanent)
                    permanentlyStopped = true;
                if (stopInitialization)
                    canInitialize = false;
                Volatile.Write(ref active, 0);
                releaseGen = Interlocked.Increment(ref generation);
                frameEpoch++;
                oldResources = currentResources;
                targetCompositor = compositor;
                targetTopLevel = hostTopLevel;
                currentResources = null;
                hasFrame = false;
            }

            if (oldResources is null)
                return;

            DispatchToUi(() =>
            {
                if (Volatile.Read(ref generation) == releaseGen)
                    owner.SetSurface(null);
            });

            oldResources.RequestRelease(res =>
            {
                if (res.IsGlDeleted)
                    return;
                DispatchToUi(() => EnqueueAndScheduleGlDelete(res, targetCompositor, targetTopLevel));
            });
        }

        private static void EnqueueAndScheduleGlDelete(
            OesResources resources,
            Compositor? targetCompositor,
            WeakReference<TopLevel>? targetTopLevel)
        {
            PruneDeadContexts();

            var contextHandle = resources.OwnerGlContextHandle;
            resources.TryGetGraphicsContext(out var graphicsContext);
            if (resources.HasTrackedGraphicsContext && (graphicsContext is null || graphicsContext.IsLost))
            {
                RemovePendingContext(contextHandle);
                resources.ReleaseNativeObjects();
                return;
            }

            if (resources.TextureId == 0 || contextHandle == 0)
            {
                resources.ReleaseNativeObjects();
                return;
            }

            var sequence = EnqueuePendingDelete(resources);
            if (sequence == 0)
                return;

            // Primary path: dispatch GL texture deletion on Avalonia's compositor render thread using the
            // exact IPlatformGraphicsContext leased from Skia.
            // Fallback path: if the queue is still non-empty after commit, attach a transient 1x1 no-op
            // Control to the host TopLevel's OverlayLayer so the very next real Skia render pass drains it,
            // or bind the live IPlatformGraphicsContext directly on a worker thread if UI/Overlay cannot render.
            var comp = targetCompositor ?? Compositor.TryGetDefaultCompositor();
            if (comp is not null)
            {
                var dispatcher = CleanupDispatchers.GetValue(comp, c => c.CreateCustomVisual(new GlCleanupHandler()));
                dispatcher.SendHandlerMessage(new CleanupRequest(contextHandle, new WeakReference<IPlatformGraphicsContext?>(graphicsContext)));
                _ = CompleteCleanupViaOverlayIfNeededAsync(comp, contextHandle, targetTopLevel, sequence);
            }
            else
            {
                ScheduleOverlayCleanup(contextHandle, targetTopLevel, sequence);
            }
        }

        private static long EnqueuePendingDelete(OesResources resources)
        {
            if (resources.TextureId == 0 || resources.OwnerGlContextHandle == 0)
            {
                resources.ReleaseNativeObjects();
                return 0;
            }
            lock (PendingDeleteSync)
            {
                long seq = ++nextPendingSequence;
                resources.PendingSequence = seq;
                if (!PendingDeleteByContext.TryGetValue(resources.OwnerGlContextHandle, out var list))
                {
                    list = new List<OesResources>();
                    PendingDeleteByContext[resources.OwnerGlContextHandle] = list;
                }
                list.Add(resources);
                Volatile.Write(ref pendingDeleteCount, pendingDeleteCount + 1);
                return seq;
            }
        }

        private static void RemovePendingContext(long contextHandle)
        {
            List<OesResources>? removed;
            lock (PendingDeleteSync)
            {
                if (PendingDeleteByContext.Remove(contextHandle, out removed))
                    Volatile.Write(ref pendingDeleteCount, pendingDeleteCount - removed.Count);
            }
            if (removed is not null)
            {
                foreach (var res in removed)
                    res.ReleaseNativeObjects();
            }
        }

        private static void PruneDeadContexts()
        {
            if (Volatile.Read(ref pendingDeleteCount) == 0) return;
            List<OesResources>? toRelease = null;
            lock (PendingDeleteSync)
            {
                if (PendingDeleteByContext.Count == 0) return;
                List<long>? deadContexts = null;
                foreach (var pair in PendingDeleteByContext)
                {
                    var list = pair.Value;
                    bool anyTracked = false;
                    bool anyAlive = false;
                    for (int i = 0; i < list.Count; i++)
                    {
                        var res = list[i];
                        if (!res.HasTrackedGraphicsContext)
                            continue;
                        anyTracked = true;
                        if (res.TryGetGraphicsContext(out var gc) && gc is not null && !gc.IsLost)
                        {
                            anyAlive = true;
                            break;
                        }
                    }

                    if (anyTracked && !anyAlive)
                    {
                        deadContexts ??= new List<long>();
                        deadContexts.Add(pair.Key);
                    }
                }

                if (deadContexts is not null)
                {
                    foreach (var ctx in deadContexts)
                    {
                        if (PendingDeleteByContext.Remove(ctx, out var list))
                        {
                            Volatile.Write(ref pendingDeleteCount, pendingDeleteCount - list.Count);
                            toRelease ??= new List<OesResources>();
                            toRelease.AddRange(list);
                        }
                    }
                }
            }

            if (toRelease is not null)
            {
                foreach (var res in toRelease)
                    res.ReleaseNativeObjects();
            }
        }

        private static void DispatchBackgroundContextDrain(long contextHandle, long maxSequence)
        {
            if (!HasPendingUpTo(contextHandle, maxSequence))
                return;

            IPlatformGraphicsContext? graphicsContext = null;
            bool allTrackedDead = false;
            lock (PendingDeleteSync)
            {
                if (!PendingDeleteByContext.TryGetValue(contextHandle, out var list) || list.Count == 0)
                    return;

                bool anyTracked = false;
                for (int i = 0; i < list.Count; i++)
                {
                    var res = list[i];
                    if (!res.HasTrackedGraphicsContext)
                        continue;
                    anyTracked = true;
                    if (res.TryGetGraphicsContext(out var candidate) && candidate is not null && !candidate.IsLost)
                    {
                        graphicsContext = candidate;
                        break;
                    }
                }
                allTrackedDead = anyTracked && graphicsContext is null;
            }

            if (allTrackedDead)
            {
                RemovePendingContext(contextHandle);
                return;
            }

            if (graphicsContext is null)
                return;

            var targetContext = graphicsContext;
            _ = Task.Run(() => TryDrainOnGraphicsContext(contextHandle, targetContext));
        }

        private static void TryDrainOnGraphicsContext(long contextHandle, IPlatformGraphicsContext graphicsContext)
        {
            if (!HasPendingForContext(contextHandle))
                return;

            if (graphicsContext.IsLost)
            {
                RemovePendingContext(contextHandle);
                return;
            }

            try
            {
                using (graphicsContext.EnsureCurrent())
                {
                    if (GetCurrentEglContextHandle() == contextHandle)
                        DrainPendingDeleteTextures(null);
                }
            }
            catch
            {
                if (graphicsContext.IsLost)
                    RemovePendingContext(contextHandle);
            }
        }

        private static bool HasPendingForContext(long contextHandle)
        {
            if (Volatile.Read(ref pendingDeleteCount) == 0) return false;
            lock (PendingDeleteSync)
            {
                return PendingDeleteByContext.TryGetValue(contextHandle, out var list) && list.Count > 0;
            }
        }

        private static bool HasPendingUpTo(long contextHandle, long maxSequence)
        {
            if (Volatile.Read(ref pendingDeleteCount) == 0) return false;
            lock (PendingDeleteSync)
            {
                if (!PendingDeleteByContext.TryGetValue(contextHandle, out var list))
                    return false;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].PendingSequence <= maxSequence)
                        return true;
                }
                return false;
            }
        }

        private static async Task CompleteCleanupViaOverlayIfNeededAsync(
            Compositor comp,
            long contextHandle,
            WeakReference<TopLevel>? targetTopLevel,
            long maxSequence)
        {
            try
            {
                var commitTask = comp.RequestCommitAsync();
                var completed = await Task.WhenAny(commitTask, Task.Delay(TimeSpan.FromSeconds(2)));
                if (completed == commitTask)
                    await commitTask;
            }
            catch
            {
                // Compositor commit failed; fall through to OverlayLayer or direct EGL context drain.
            }

            if (HasPendingUpTo(contextHandle, maxSequence))
            {
                DispatchToUi(() => ScheduleOverlayCleanup(contextHandle, targetTopLevel, maxSequence));
            }
        }

        private static void ScheduleOverlayCleanup(long contextHandle, WeakReference<TopLevel>? targetTopLevel, long maxSequence)
        {
            PruneDeadContexts();
            if (!HasPendingUpTo(contextHandle, maxSequence))
                return;

            if (targetTopLevel is null || !targetTopLevel.TryGetTarget(out var topLevel))
            {
                DispatchBackgroundContextDrain(contextHandle, maxSequence);
                return;
            }

            var overlay = OverlayLayer.GetOverlayLayer(topLevel);
            if (overlay is null)
            {
                DispatchBackgroundContextDrain(contextHandle, maxSequence);
                return;
            }

            var existing = overlay.Children.OfType<GlCleanupControl>()
                .FirstOrDefault(c => c.ContextHandle == contextHandle && !c.HasStarted);
            if (existing is not null)
            {
                existing.ExtendSequence(maxSequence);
                existing.InvalidateVisual();
                return;
            }

            var control = new GlCleanupControl(contextHandle, maxSequence, finishedControl => DispatchToUi(() =>
            {
                overlay.Children.Remove(finishedControl);
                // If the Skia pass ran on a different EGL context or without a Skia lease, drain directly on the
                // owning EGL context (waiting for GPU finish and deleting GL textures) or prune if that context is lost.
                DispatchBackgroundContextDrain(finishedControl.ContextHandle, finishedControl.MaxSequence);
            }));
            overlay.Children.Add(control);
            control.InvalidateVisual();
            _ = ExpireOverlayCleanupIfNotRenderedAsync(overlay, control);
        }

        private static async Task ExpireOverlayCleanupIfNotRenderedAsync(OverlayLayer overlay, GlCleanupControl control)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2));
                if (!control.HasStarted)
                {
                    DispatchToUi(() =>
                    {
                        if (control.HasStarted) return;
                        overlay.Children.Remove(control);
                        DispatchBackgroundContextDrain(control.ContextHandle, control.MaxSequence);
                    });
                }
            }
            catch
            {
                // Ignore timer/shutdown failures.
            }
        }

        internal static void DrainPendingDeleteTextures(GRContext? grContext)
        {
            if (Volatile.Read(ref pendingDeleteCount) == 0) return;
            PruneDeadContexts();
            var currentCtx = GetCurrentEglContextHandle();
            if (currentCtx == 0) return;

            List<OesResources>? drained = null;
            lock (PendingDeleteSync)
            {
                if (PendingDeleteByContext.Remove(currentCtx, out var list))
                {
                    Volatile.Write(ref pendingDeleteCount, pendingDeleteCount - list.Count);
                    if (list.Count > 0)
                        drained = list;
                }
            }

            if (drained is null) return;

            // Wait for all previously submitted GPU work on this EGL context before releasing SurfaceTexture/GL textures.
            try
            {
                if (grContext is not null)
                    grContext.Flush(submit: true, synchronous: true);
                else
                    GLES20.GlFinish();
            }
            catch { }

            var textureIds = new int[drained.Count];
            int idCount = 0;
            foreach (var res in drained)
            {
                res.ReleaseNativeObjects();
                if (res.TextureId != 0)
                    textureIds[idCount++] = res.TextureId;
            }

            if (idCount > 0)
            {
                GLES20.GlDeleteTextures(idCount, textureIds, 0);
                grContext?.ResetContext();
            }
        }

        private static long GetCurrentEglContextHandle()
        {
            var ctx = EGL14.EglGetCurrentContext();
            if (ctx is null || ctx.Equals(EGL14.EglNoContext)) return 0;
            return ctx.NativeHandle;
        }

        private sealed class GlCleanupHandler : CompositionCustomVisualHandler
        {
            public override void OnMessage(object message)
            {
                if (message is not CleanupRequest request) return;
                if (!HasPendingForContext(request.ContextHandle)) return;

                try
                {
                    if (GetCurrentEglContextHandle() == request.ContextHandle)
                    {
                        DrainPendingDeleteTextures(null);
                        return;
                    }

                    if (!request.GraphicsContext.TryGetTarget(out var graphicsContext) || graphicsContext is null)
                        return;

                    if (graphicsContext.IsLost)
                    {
                        RemovePendingContext(request.ContextHandle);
                        return;
                    }

                    using (graphicsContext.EnsureCurrent())
                    {
                        DrainPendingDeleteTextures(null);
                    }
                }
                catch
                {
                    // Context may have been lost or unavailable; OverlayLayer fallback or next GL render handles recovery.
                }
            }
        }

        private sealed class GlCleanupControl : Control
        {
            private readonly long contextHandle;
            private readonly Action<GlCleanupControl> onFinished;
            private long maxSequence;
            private int started;
            private int finishPosted;

            public long ContextHandle => contextHandle;
            public bool HasStarted => Volatile.Read(ref started) != 0;
            public long MaxSequence => Volatile.Read(ref maxSequence);

            public GlCleanupControl(long contextHandle, long maxSequence, Action<GlCleanupControl> onFinished)
            {
                this.contextHandle = contextHandle;
                this.maxSequence = maxSequence;
                this.onFinished = onFinished;
                IsHitTestVisible = false;
                Focusable = false;
            }

            public void ExtendSequence(long sequence)
            {
                while (true)
                {
                    long current = Volatile.Read(ref maxSequence);
                    if (sequence <= current) return;
                    if (Interlocked.CompareExchange(ref maxSequence, sequence, current) == current) return;
                }
            }

            protected override Size MeasureOverride(Size availableSize) => new(1, 1);

            protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
            {
                base.OnDetachedFromVisualTree(e);
                if (!HasStarted)
                    DispatchBackgroundContextDrain(contextHandle, MaxSequence);
            }

            public override void Render(DrawingContext context)
            {
                if (HasStarted) return;
                context.Custom(new GlCleanupDrawOperation(
                    new Avalonia.Rect(0, 0, 1, 1),
                    () => { Interlocked.Exchange(ref started, 1); },
                    () =>
                    {
                        if (Interlocked.Exchange(ref finishPosted, 1) == 0)
                            onFinished(this);
                    }));
            }

            private sealed class GlCleanupDrawOperation(Avalonia.Rect bounds, Action markStarted, Action onRendered) : ICustomDrawOperation
            {
                public Avalonia.Rect Bounds { get; } = bounds;
                public bool Equals(ICustomDrawOperation? other) => false;
                public bool HitTest(Avalonia.Point p) => false;
                public void Dispose() { }

                public void Render(ImmediateDrawingContext context)
                {
                    markStarted();
                    try
                    {
                        var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                        if (leaseFeature is not null)
                        {
                            using var lease = leaseFeature.Lease();
                            DrainPendingDeleteTextures(lease.GrContext);
                        }
                    }
                    finally
                    {
                        onRendered();
                    }
                }
            }
        }

        public void RenderToSkia(ImmediateDrawingContext context, Avalonia.Rect bounds, Stretch stretch)
        {
            if (failedOrFallback) return;

            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null)
            {
                TriggerFallback();
                return;
            }

            using var lease = leaseFeature.Lease();
            var grContext = lease.GrContext;
            var canvas = lease.SkCanvas;
            if (grContext is null || canvas is null)
            {
                TriggerFallback();
                return;
            }

            DrainPendingDeleteTextures(grContext);

            bool needsInit;
            int initGen;
            lock (sync)
            {
                if (!canInitialize || permanentlyStopped || failedOrFallback)
                    return;
                needsInit = currentResources is null;
                initGen = generation;
            }

            if (needsInit)
            {
                var initResult = InitializeOnGlThread(lease, grContext, initGen);
                if (initResult == InitResult.Failed)
                {
                    TriggerFallback();
                    return;
                }
                if (initResult == InitResult.Cancelled)
                    return;
            }

            OesResources? res;
            int vw, vh;
            float ratio;
            int updateEpoch;
            bool shouldUpdate;
            lock (sync)
            {
                res = currentResources;
                if (res is null || !res.TryEnterRender())
                    return;
                vw = videoWidth;
                vh = videoHeight;
                ratio = pixelRatio;
                updateEpoch = frameEpoch;
                shouldUpdate = res.ConsumePending();
            }

            try
            {
                if (res.TextureId == 0) return;

                if (shouldUpdate)
                {
                    // Flush pending GPU commands that may still be sampling the previous OES buffer.
                    grContext.Flush(submit: true);
                    res.Texture.UpdateTexImage();
                    res.Texture.GetTransformMatrix(transform);
                    grContext.ResetContext();
                    lock (sync)
                    {
                        if (ReferenceEquals(currentResources, res) && frameEpoch == updateEpoch)
                            hasFrame = true;
                    }
                }

                bool readyToDraw;
                lock (sync)
                {
                    readyToDraw = hasFrame && ReferenceEquals(currentResources, res) && frameEpoch == updateEpoch;
                }
                if (!readyToDraw || vw <= 0 || vh <= 0) return;

                // Fall back to OpenGL shader path for rotated/sheared surface transforms.
                if (MathF.Abs(transform[1]) > 1e-4f || MathF.Abs(transform[4]) > 1e-4f)
                {
                    TriggerFallback();
                    return;
                }

                var origin = transform[5] <= 0 ? GRSurfaceOrigin.TopLeft : GRSurfaceOrigin.BottomLeft;
                var glInfo = new GRGlTextureInfo(ExternalTexture, (uint)res.TextureId, GlRgba8);
                using var backendTexture = new GRBackendTexture(vw, vh, false, glInfo);
                using var image = SKImage.FromTexture(grContext, backendTexture, origin, SKColorType.Rgba8888);
                if (image is null)
                {
                    TriggerFallback();
                    return;
                }

                // Compute axis-aligned source crop rect from SurfaceTexture transform matrix.
                float u0 = transform[12];
                float u1 = transform[12] + transform[0];
                float leftU = Math.Clamp(MathF.Min(u0, u1), 0f, 1f);
                float rightU = Math.Clamp(MathF.Max(u0, u1), 0f, 1f);

                float vBottom = transform[13];
                float vTop = transform[13] + transform[5];
                float topV, bottomV;
                if (origin == GRSurfaceOrigin.TopLeft)
                {
                    topV = Math.Clamp(MathF.Min(vTop, vBottom), 0f, 1f);
                    bottomV = Math.Clamp(MathF.Max(vTop, vBottom), 0f, 1f);
                }
                else
                {
                    topV = Math.Clamp(1f - MathF.Max(vTop, vBottom), 0f, 1f);
                    bottomV = Math.Clamp(1f - MathF.Min(vTop, vBottom), 0f, 1f);
                }

                var srcRect = new SKRect(leftU * vw, topV * vh, rightU * vw, bottomV * vh);
                if (srcRect.Width <= 0 || srcRect.Height <= 0)
                    srcRect = new SKRect(0, 0, vw, vh);

                var dest = CalculateDestRect(bounds.Size, vw * (double)ratio, vh, stretch);
                var dstRect = new SKRect((float)dest.X, (float)dest.Y, (float)(dest.X + dest.Width), (float)(dest.Y + dest.Height));

                using var paint = new SKPaint { IsAntialias = false, BlendMode = SKBlendMode.Src };
                canvas.Save();
                canvas.ClipRect(new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height));
                canvas.DrawImage(image, srcRect, dstRect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), paint);
                canvas.Restore();
                // Submit the draw while the borrowed OES texture and render lease are still active.
                grContext.Flush(submit: true);
            }
            finally
            {
                res.ExitRender(() =>
                {
                    try { grContext.Flush(submit: true, synchronous: true); } catch { }
                    if (res.TextureId != 0 && res.OwnerGlContextHandle != 0 &&
                        GetCurrentEglContextHandle() == res.OwnerGlContextHandle)
                    {
                        res.ReleaseNativeObjects();
                        try
                        {
                            GLES20.GlDeleteTextures(1, [res.TextureId], 0);
                            grContext.ResetContext();
                        }
                        catch { }
                        res.MarkGlDeleted();
                    }
                });
            }
        }

        private InitResult InitializeOnGlThread(ISkiaSharpApiLease lease, GRContext grContext, int expectedGeneration)
        {
            int generatedTextureId = 0;
            SurfaceTexture? st = null;
            DirectFrameListener? fl = null;
            Surface? s = null;
            try
            {
                DrainPendingDeleteTextures(grContext);
                var extensions = GLES20.GlGetString(GLES20.GlExtensions) ?? string.Empty;
                if (!extensions.Contains("GL_OES_EGL_image_external", StringComparison.Ordinal))
                    return InitResult.Failed;

                var glCtxHandle = GetCurrentEglContextHandle();
                IPlatformGraphicsContext? graphicsContext = null;
                using (var platformLease = lease.TryLeasePlatformGraphicsApi())
                    graphicsContext = platformLease?.Context;

                int[] ids = new int[1];
                GLES20.GlGenTextures(1, ids, 0);
                generatedTextureId = ids[0];
                if (generatedTextureId == 0) return InitResult.Failed;

                GLES20.GlBindTexture(ExternalTexture, generatedTextureId);
                GLES20.GlTexParameteri(ExternalTexture, GLES20.GlTextureMinFilter, GLES20.GlLinear);
                GLES20.GlTexParameteri(ExternalTexture, GLES20.GlTextureMagFilter, GLES20.GlLinear);
                GLES20.GlTexParameteri(ExternalTexture, GLES20.GlTextureWrapS, GLES20.GlClampToEdge);
                GLES20.GlTexParameteri(ExternalTexture, GLES20.GlTextureWrapT, GLES20.GlClampToEdge);
                GLES20.GlBindTexture(ExternalTexture, 0);
                grContext.ResetContext();

                st = new SurfaceTexture(generatedTextureId);
                fl = new DirectFrameListener(this);
                st.SetOnFrameAvailableListener(fl);
                s = new Surface(st);

                var created = new OesResources(st, s, fl, generatedTextureId, glCtxHandle, graphicsContext);
                int current = 0;
                bool committed = false;
                lock (sync)
                {
                    if (canInitialize && !permanentlyStopped && !failedOrFallback &&
                        currentResources is null && generation == expectedGeneration)
                    {
                        current = Interlocked.Increment(ref generation);
                        fl.Bind(created, current);
                        currentResources = created;
                        Volatile.Write(ref active, 1);
                        committed = true;
                    }
                }

                if (!committed)
                {
                    CleanupUncommittedInit(st, s, fl, generatedTextureId, grContext);
                    return InitResult.Cancelled;
                }

                var boundSurface = s;
                DispatchToUi(() =>
                {
                    if (Volatile.Read(ref active) != 0 && current == Volatile.Read(ref generation))
                        owner.SetSurface(boundSurface, "GPU (Skia OES direct)");
                });
                return InitResult.Initialized;
            }
            catch
            {
                CleanupUncommittedInit(st, s, fl, generatedTextureId, grContext);
                return InitResult.Failed;
            }
        }

        private static void CleanupUncommittedInit(
            SurfaceTexture? st,
            Surface? s,
            DirectFrameListener? fl,
            int generatedTextureId,
            GRContext grContext)
        {
            try { st?.SetOnFrameAvailableListener(null); } catch { }
            try { s?.Release(); } catch { }
            try { st?.Release(); } catch { }
            try { s?.Dispose(); } catch { }
            try { st?.Dispose(); } catch { }
            try { fl?.Dispose(); } catch { }
            if (generatedTextureId != 0)
            {
                try
                {
                    GLES20.GlDeleteTextures(1, [generatedTextureId], 0);
                    grContext.ResetContext();
                }
                catch { }
            }
        }

        private void TriggerFallback()
        {
            if (failedOrFallback) return;
            failedOrFallback = true;
            DispatchToUi(host.ActivateFallback);
        }

        private sealed class DirectFrameListener(DirectOesState state) : Java.Lang.Object, SurfaceTexture.IOnFrameAvailableListener
        {
            private OesResources? boundResources;
            private int boundGeneration;

            public void Bind(OesResources resources, int generation)
            {
                Volatile.Write(ref boundResources, resources);
                Volatile.Write(ref boundGeneration, generation);
            }

            public void OnFrameAvailable(SurfaceTexture? surfaceTexture)
            {
                int gen = Volatile.Read(ref boundGeneration);
                var resources = Volatile.Read(ref boundResources);
                if (gen == 0 || resources is null ||
                    Volatile.Read(ref state.active) == 0 ||
                    Volatile.Read(ref state.generation) != gen)
                {
                    return;
                }
                if (!resources.TryMarkPending()) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (Volatile.Read(ref state.active) != 0 && Volatile.Read(ref state.generation) == gen)
                        state.host.InvalidateVisual();
                }, DispatcherPriority.Render);
            }
        }
    }

    private sealed class DirectOesDrawOperation(Avalonia.Rect bounds, DirectOesState state, Stretch stretch) : ICustomDrawOperation
    {
        public Avalonia.Rect Bounds { get; } = bounds;
        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Avalonia.Point p) => Bounds.Contains(p);
        public void Render(ImmediateDrawingContext context) => state.RenderToSkia(context, Bounds, stretch);
        public void Dispose() { }
    }

    private sealed class AndroidVideoSurface(AndroidVideoPlayer owner) : OpenGlControlBase
    {
        private const int GlCullFaceCap = 0x0B44;
        private SurfaceTexture? texture;
        private Surface? surface;
        private FrameListener? listener;
        private FloatBuffer? vertices;
        private int textureId, program, position, texCoord, matrixUniform;
        private int active, generation, glInitialized, resetRequested, stopped;
        private bool hasFrame, hasVideoSize;
        private readonly float[] transform = new float[16];

        public double RenderScaling { get; set; } = 1;

        public void SetHasVideoSize(bool value)
        {
            if (Volatile.Read(ref hasVideoSize) == value) return;
            Volatile.Write(ref hasVideoSize, value);
            RequestNextFrameRendering();
        }

        public void ClearFrame()
        {
            int clearGen = Interlocked.Increment(ref generation);
            Volatile.Write(ref active, 0);
            Volatile.Write(ref hasFrame, false);
            if (Volatile.Read(ref glInitialized) != 0)
            {
                Volatile.Write(ref resetRequested, 1);
                DispatchToUi(() =>
                {
                    if (Volatile.Read(ref generation) == clearGen)
                        owner.SetSurface(null);
                });
            }
            RequestNextFrameRendering();
        }

        public void Stop()
        {
            Volatile.Write(ref stopped, 1);
            Interlocked.Increment(ref generation);
            Volatile.Write(ref active, 0);
        }

        protected override void OnOpenGlInit(GlInterface gl)
        {
            try
            {
                DirectOesState.DrainPendingDeleteTextures(null);
                if (Volatile.Read(ref stopped) != 0)
                    return;

                program = BuildProgram();
                position = GLES20.GlGetAttribLocation(program, "position");
                texCoord = GLES20.GlGetAttribLocation(program, "texCoord");
                matrixUniform = GLES20.GlGetUniformLocation(program, "transform");
                float[] data = [-1, -1, 0, 0, 1, -1, 1, 0, -1, 1, 0, 1, 1, 1, 1, 1];
                vertices = ByteBuffer.AllocateDirect(data.Length * 4)!.Order(ByteOrder.NativeOrder()!)!.AsFloatBuffer()!;
                vertices.Put(data);
                vertices.Position(0);
                Interlocked.Exchange(ref resetRequested, 0);
                CreateSurfaceOnGlThread();
                Volatile.Write(ref glInitialized, 1);
            }
            catch (Exception ex)
            {
                Cleanup(deleteGl: true);
                Dispatcher.UIThread.Post(() => owner.SurfaceFailed(ex));
            }
        }

        private void CreateSurfaceOnGlThread()
        {
            if (Volatile.Read(ref stopped) != 0)
                return;

            int[] ids = new int[1];
            GLES20.GlGenTextures(1, ids, 0);
            textureId = ids[0];
            if (textureId == 0)
                throw new InvalidOperationException("Could not allocate OpenGL ES external video texture.");

            GLES20.GlBindTexture(ExternalTexture, textureId);
            GLES20.GlTexParameteri(ExternalTexture, GLES20.GlTextureMinFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(ExternalTexture, GLES20.GlTextureMagFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(ExternalTexture, GLES20.GlTextureWrapS, GLES20.GlClampToEdge);
            GLES20.GlTexParameteri(ExternalTexture, GLES20.GlTextureWrapT, GLES20.GlClampToEdge);
            GLES20.GlBindTexture(ExternalTexture, 0);

            int current = Interlocked.Increment(ref generation);
            var st = new SurfaceTexture(textureId);
            var fl = new FrameListener(this, current);
            st.SetOnFrameAvailableListener(fl);
            var s = new Surface(st);

            if (Volatile.Read(ref stopped) != 0)
            {
                try { st.SetOnFrameAvailableListener(null); } catch { }
                try { s.Release(); } catch { }
                try { st.Release(); } catch { }
                try { s.Dispose(); } catch { }
                try { st.Dispose(); } catch { }
                try { fl.Dispose(); } catch { }
                GLES20.GlDeleteTextures(1, [textureId], 0);
                textureId = 0;
                return;
            }

            texture = st;
            listener = fl;
            surface = s;
            Volatile.Write(ref hasFrame, false);
            Volatile.Write(ref active, 1);
            var readySurface = surface;
            Dispatcher.UIThread.Post(() =>
            {
                if (Volatile.Read(ref active) != 0 && current == Volatile.Read(ref generation))
                    owner.SetSurface(readySurface, "GPU (OpenGL ES SurfaceTexture)");
            });
        }

        private void RecreateSurfaceOnGlThread()
        {
            try { GLES20.GlFinish(); } catch { }
            var oldSurface = surface;
            var oldTexture = texture;
            var oldListener = listener;
            var oldTextureId = textureId;
            surface = null;
            texture = null;
            listener = null;
            textureId = 0;
            Volatile.Write(ref hasFrame, false);

            try { oldTexture?.SetOnFrameAvailableListener(null); } catch { }
            try { oldSurface?.Release(); } catch { }
            try { oldTexture?.Release(); } catch { }
            try { oldSurface?.Dispose(); } catch { }
            try { oldTexture?.Dispose(); } catch { }
            try { oldListener?.Dispose(); } catch { }
            if (oldTextureId != 0)
                GLES20.GlDeleteTextures(1, [oldTextureId], 0);

            CreateSurfaceOnGlThread();
        }

        protected override void OnOpenGlRender(GlInterface gl, int fb)
        {
            if (vertices is null || program == 0) return;
            try
            {
                if (Interlocked.Exchange(ref resetRequested, 0) != 0)
                    RecreateSurfaceOnGlThread();

                GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, fb);
                var scaling = RenderScaling > 0 ? RenderScaling : 1;
                var width = Math.Max(1, (int)Math.Round(Bounds.Width * scaling));
                var height = Math.Max(1, (int)Math.Round(Bounds.Height * scaling));

                GLES20.GlViewport(0, 0, width, height);
                GLES20.GlDisable(GLES20.GlScissorTest);
                GLES20.GlDisable(GLES20.GlDepthTest);
                GLES20.GlDisable(GLES20.GlBlend);
                GLES20.GlDisable(GlCullFaceCap);
                GLES20.GlClearColor(0, 0, 0, 1);
                GLES20.GlClear(GLES20.GlColorBufferBit);

                if (texture is null || listener is null || textureId == 0) return;

                int renderGen = Volatile.Read(ref generation);
                if (listener.ConsumePending())
                {
                    texture.UpdateTexImage();
                    texture.GetTransformMatrix(transform);
                    if (Volatile.Read(ref generation) == renderGen)
                        Volatile.Write(ref hasFrame, true);
                }

                if (!Volatile.Read(ref hasFrame) || !Volatile.Read(ref hasVideoSize) || Volatile.Read(ref generation) != renderGen)
                    return;

                GLES20.GlUseProgram(program);
                GLES20.GlActiveTexture(GLES20.GlTexture0);
                GLES20.GlBindTexture(ExternalTexture, textureId);
                GLES20.GlUniformMatrix4fv(matrixUniform, 1, false, transform, 0);
                vertices.Position(0);
                GLES20.GlVertexAttribPointer(position, 2, GLES20.GlFloat, false, 16, vertices);
                vertices.Position(2);
                GLES20.GlVertexAttribPointer(texCoord, 2, GLES20.GlFloat, false, 16, vertices);
                GLES20.GlEnableVertexAttribArray(position);
                GLES20.GlEnableVertexAttribArray(texCoord);
                GLES20.GlDrawArrays(GLES20.GlTriangleStrip, 0, 4);
                GLES20.GlDisableVertexAttribArray(position);
                GLES20.GlDisableVertexAttribArray(texCoord);
                GLES20.GlBindTexture(ExternalTexture, 0);
                GLES20.GlUseProgram(0);
            }
            catch (Exception ex)
            {
                Stop();
                Dispatcher.UIThread.Post(() => owner.SurfaceFailed(ex));
            }
        }

        protected override void OnOpenGlDeinit(GlInterface gl) => Cleanup(deleteGl: true);

        protected override void OnOpenGlLost()
        {
            Cleanup(deleteGl: false);
            DispatchToUi(() => owner.SurfaceFailed(new InvalidOperationException("The OpenGL video context was lost.")));
        }

        private void Cleanup(bool deleteGl)
        {
            Stop();
            Volatile.Write(ref glInitialized, 0);
            int cleanupGen = Volatile.Read(ref generation);
            var oldSurface = surface;
            var oldTexture = texture;
            var oldListener = listener;
            var oldVertices = vertices;
            surface = null;
            texture = null;
            listener = null;
            vertices = null;
            Volatile.Write(ref hasFrame, false);
            if (deleteGl)
            {
                try { GLES20.GlFinish(); } catch { }
                if (program != 0) GLES20.GlDeleteProgram(program);
                if (textureId != 0) GLES20.GlDeleteTextures(1, [textureId], 0);
            }
            program = textureId = 0;

            DispatchToUi(() =>
            {
                if (Volatile.Read(ref generation) == cleanupGen)
                    owner.SetSurface(null);
                try { oldSurface?.Release(); } catch { }
                try { oldTexture?.Release(); } catch { }
                try { oldSurface?.Dispose(); } catch { }
                try { oldTexture?.Dispose(); } catch { }
                try { oldListener?.Dispose(); } catch { }
                try { oldVertices?.Dispose(); } catch { }
            });
        }

        private static int BuildProgram()
        {
            const string vertex = "attribute vec4 position; attribute vec4 texCoord; uniform mat4 transform; varying vec2 uv; void main(){ gl_Position=position; uv=(transform*texCoord).xy; }";
            const string fragment = "#extension GL_OES_EGL_image_external : require\nprecision mediump float; varying vec2 uv; uniform samplerExternalOES image; void main(){ gl_FragColor=texture2D(image,uv); }";
            static int Compile(int kind, string source)
            {
                int shader = GLES20.GlCreateShader(kind);
                GLES20.GlShaderSource(shader, source);
                GLES20.GlCompileShader(shader);
                int[] status = new int[1];
                GLES20.GlGetShaderiv(shader, GLES20.GlCompileStatus, status, 0);
                if (status[0] == 0)
                {
                    var message = GLES20.GlGetShaderInfoLog(shader);
                    GLES20.GlDeleteShader(shader);
                    throw new InvalidOperationException(message);
                }
                return shader;
            }
            int vs = Compile(GLES20.GlVertexShader, vertex);
            int fs = 0, result = 0;
            try
            {
                fs = Compile(GLES20.GlFragmentShader, fragment);
                result = GLES20.GlCreateProgram();
                GLES20.GlAttachShader(result, vs);
                GLES20.GlAttachShader(result, fs);
                GLES20.GlLinkProgram(result);
                int[] linked = new int[1];
                GLES20.GlGetProgramiv(result, GLES20.GlLinkStatus, linked, 0);
                if (linked[0] == 0) throw new InvalidOperationException(GLES20.GlGetProgramInfoLog(result));
                return result;
            }
            catch
            {
                if (result != 0) GLES20.GlDeleteProgram(result);
                throw;
            }
            finally
            {
                GLES20.GlDeleteShader(vs);
                if (fs != 0) GLES20.GlDeleteShader(fs);
            }
        }

        private sealed class FrameListener(AndroidVideoSurface owner, int boundGeneration) : Java.Lang.Object, SurfaceTexture.IOnFrameAvailableListener
        {
            private int pending;

            public bool ConsumePending() => Interlocked.Exchange(ref pending, 0) != 0;

            public void OnFrameAvailable(SurfaceTexture? surfaceTexture)
            {
                if (Volatile.Read(ref owner.active) == 0 || Volatile.Read(ref owner.generation) != boundGeneration)
                    return;
                if (Interlocked.Exchange(ref pending, 1) != 0) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (Volatile.Read(ref owner.active) != 0 && Volatile.Read(ref owner.generation) == boundGeneration)
                        owner.RequestNextFrameRendering();
                });
            }
        }
    }
}
