using System.Diagnostics;
using Avalonia.Platform;

namespace LuminaUI.Video.Android;

internal enum GlCleanupOutcome
{
    Succeeded,
    Retryable,
    ContextDestroyed,
}

internal enum EglContextProbeState
{
    Alive,
    Destroyed,
    Unknown,
}

internal interface IAndroidGlCleanupItem
{
    int TextureId { get; }
    long OwnerGlContextHandle { get; }
    bool HasTrackedGraphicsContext { get; }
    long PendingSequence { get; set; }
    bool IsNativeReleased { get; }
    bool IsGlDeleted { get; }
    bool TryGetGraphicsContext(out IPlatformGraphicsContext? context);
    bool TryReleaseNativeObjects(Action<string, Exception> reportError);
    void MarkGlDeleted();
}

/// <summary>
/// Tracks the active visual attached to an Android player and validates delayed async callbacks
/// against both visual identity and attachment generation.
/// </summary>
internal sealed class AndroidVisualSessionGate<TVisual> where TVisual : class
{
    private TVisual? currentVisual;
    private int generation;
    private bool disposed;

    public TVisual? CurrentVisual => currentVisual;
    public int CurrentGeneration => generation;
    public bool IsDisposed => disposed;

    public int Attach(TVisual visual)
    {
        if (disposed)
            throw new ObjectDisposedException(nameof(AndroidVisualSessionGate<TVisual>));
        if (currentVisual is not null)
            throw new InvalidOperationException("The player already has a video visual.");
        currentVisual = visual;
        return ++generation;
    }

    public TVisual? Detach()
    {
        var old = currentVisual;
        currentVisual = null;
        generation++;
        return old;
    }

    public TVisual? DisposeAndDetach()
    {
        disposed = true;
        var old = currentVisual;
        currentVisual = null;
        generation++;
        return old;
    }

    public bool IsCurrent(TVisual? candidate, int candidateGeneration)
        => !disposed && candidate is not null && ReferenceEquals(currentVisual, candidate) && candidateGeneration == generation;
}

/// <summary>
/// Coordinates transactional cleanup of Android OES GL textures and their associated native objects
/// across EGL contexts, with explicit terminal states (<see cref="GlCleanupOutcome.Succeeded"/>,
/// <see cref="GlCleanupOutcome.Retryable"/>, <see cref="GlCleanupOutcome.ContextDestroyed"/>),
/// safe <see cref="IPlatformGraphicsContext"/> probing, and bounded background retries.
/// </summary>
internal sealed class AndroidGlCleanupCoordinator
{
    private static readonly TimeSpan[] DefaultRetryDelays =
    [
        TimeSpan.FromMilliseconds(100),
        TimeSpan.FromMilliseconds(250),
        TimeSpan.FromMilliseconds(500),
        TimeSpan.FromMilliseconds(1000),
        TimeSpan.FromMilliseconds(2000),
        TimeSpan.FromMilliseconds(2000),
    ];

    private readonly object sync = new();
    private readonly Dictionary<long, List<IAndroidGlCleanupItem>> pendingByContext = new();
    private readonly HashSet<long> activeRetryContexts = new();
    private readonly HashSet<long> retriggerRetryContexts = new();
    private readonly Func<long> getCurrentEglContextHandle;
    private readonly Action finishCurrentEglContext;
    private readonly Action<int[]> deleteGlTextures;
    private readonly Action<string, Exception?> logError;
    private readonly TimeSpan[] retryDelays;
    private readonly int maxBackgroundRetries;

    private int pendingCount;
    private long nextSequence;

    public AndroidGlCleanupCoordinator(
        Func<long> getCurrentEglContextHandle,
        Action finishCurrentEglContext,
        Action<int[]> deleteGlTextures,
        Action<string, Exception?>? logError = null,
        TimeSpan[]? retryDelays = null,
        int maxBackgroundRetries = 6)
    {
        this.getCurrentEglContextHandle = getCurrentEglContextHandle ?? throw new ArgumentNullException(nameof(getCurrentEglContextHandle));
        this.finishCurrentEglContext = finishCurrentEglContext ?? throw new ArgumentNullException(nameof(finishCurrentEglContext));
        this.deleteGlTextures = deleteGlTextures ?? throw new ArgumentNullException(nameof(deleteGlTextures));
        this.logError = logError ?? DefaultLogError;
        this.retryDelays = retryDelays is { Length: > 0 } ? retryDelays : DefaultRetryDelays;
        this.maxBackgroundRetries = Math.Max(0, maxBackgroundRetries);
    }

    public int PendingCount => Volatile.Read(ref pendingCount);

    public void ReportError(string message, Exception? exception) => logError(message, exception);

    public EglContextProbeState ProbeContextState(IPlatformGraphicsContext? context, bool wasTracked)
    {
        if (!wasTracked)
            return EglContextProbeState.Unknown;
        if (context is null)
            return EglContextProbeState.Destroyed;
        try
        {
            return context.IsLost ? EglContextProbeState.Destroyed : EglContextProbeState.Alive;
        }
        catch (ObjectDisposedException)
        {
            return EglContextProbeState.Destroyed;
        }
        catch (Exception ex)
        {
            ReportError("Failed to inspect Android EGL graphics context state", ex);
            return EglContextProbeState.Unknown;
        }
    }

    public (long Sequence, GlCleanupOutcome Outcome) Enqueue(IAndroidGlCleanupItem item)
    {
        PruneDeadContexts();

        var contextHandle = item.OwnerGlContextHandle;
        item.TryGetGraphicsContext(out var graphicsContext);
        var state = ProbeContextState(graphicsContext, item.HasTrackedGraphicsContext);
        if (state == EglContextProbeState.Destroyed)
        {
            RemoveContextAsDestroyed(contextHandle);
            item.TryReleaseNativeObjects(ReportError);
            item.MarkGlDeleted();
            return (0, GlCleanupOutcome.ContextDestroyed);
        }

        if (item.TextureId == 0 || contextHandle == 0)
        {
            item.TryReleaseNativeObjects(ReportError);
            item.MarkGlDeleted();
            return (0, GlCleanupOutcome.Succeeded);
        }

        lock (sync)
        {
            long seq = ++nextSequence;
            item.PendingSequence = seq;
            if (!pendingByContext.TryGetValue(contextHandle, out var list))
            {
                list = new List<IAndroidGlCleanupItem>();
                pendingByContext[contextHandle] = list;
            }
            list.Add(item);
            Volatile.Write(ref pendingCount, pendingCount + 1);
            return (seq, GlCleanupOutcome.Retryable);
        }
    }

    public bool HasPendingForContext(long contextHandle)
    {
        if (Volatile.Read(ref pendingCount) == 0) return false;
        lock (sync)
        {
            return pendingByContext.TryGetValue(contextHandle, out var list) && list.Count > 0;
        }
    }

    public bool HasPendingUpTo(long contextHandle, long maxSequence)
    {
        if (Volatile.Read(ref pendingCount) == 0) return false;
        lock (sync)
        {
            if (!pendingByContext.TryGetValue(contextHandle, out var list))
                return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].PendingSequence <= maxSequence)
                    return true;
            }
            return false;
        }
    }

    public void PruneDeadContexts()
    {
        if (Volatile.Read(ref pendingCount) == 0) return;

        List<(long ContextHandle, List<(bool HasTracked, IPlatformGraphicsContext? Context)> Probes)>? snapshot = null;
        lock (sync)
        {
            if (pendingByContext.Count == 0) return;
            snapshot = new List<(long, List<(bool, IPlatformGraphicsContext?)>)>(pendingByContext.Count);
            foreach (var pair in pendingByContext)
            {
                var probes = new List<(bool, IPlatformGraphicsContext?)>(pair.Value.Count);
                for (int i = 0; i < pair.Value.Count; i++)
                {
                    var item = pair.Value[i];
                    item.TryGetGraphicsContext(out var gc);
                    probes.Add((item.HasTrackedGraphicsContext, gc));
                }
                snapshot.Add((pair.Key, probes));
            }
        }

        for (int s = 0; s < snapshot.Count; s++)
        {
            var (contextHandle, probes) = snapshot[s];
            bool anyTracked = false;
            bool allTrackedDestroyed = true;
            for (int i = 0; i < probes.Count; i++)
            {
                var (hasTracked, gc) = probes[i];
                if (!hasTracked)
                    continue;
                anyTracked = true;
                if (ProbeContextState(gc, wasTracked: true) != EglContextProbeState.Destroyed)
                {
                    allTrackedDestroyed = false;
                    break;
                }
            }

            if (anyTracked && allTrackedDestroyed)
                RemoveContextAsDestroyed(contextHandle);
        }
    }

    public GlCleanupOutcome DrainCurrentContext(Action? customFinishGpu = null, Action? afterGlDelete = null)
    {
        if (Volatile.Read(ref pendingCount) == 0) return GlCleanupOutcome.Succeeded;
        PruneDeadContexts();

        var currentCtx = getCurrentEglContextHandle();
        if (currentCtx == 0)
            return GlCleanupOutcome.Retryable;

        List<IAndroidGlCleanupItem>? claimed;
        lock (sync)
        {
            if (!pendingByContext.Remove(currentCtx, out claimed) || claimed.Count == 0)
                return GlCleanupOutcome.Succeeded;
            Volatile.Write(ref pendingCount, pendingCount - claimed.Count);
        }

        // Phase 1: Confirm GPU completion on this EGL context before releasing SurfaceTexture or deleting GL textures.
        try
        {
            if (customFinishGpu is not null)
                customFinishGpu();
            else
                finishCurrentEglContext();
        }
        catch (Exception ex)
        {
            ReportError($"GPU synchronization failed on EGL context 0x{currentCtx:X}", ex);
            if (IsBatchContextDestroyed(claimed))
            {
                ReleaseBatchAsDestroyed(claimed);
                return GlCleanupOutcome.ContextDestroyed;
            }

            ReenqueueItems(currentCtx, claimed);
            ScheduleBackgroundRetry(currentCtx);
            return GlCleanupOutcome.Retryable;
        }

        // Phase 2: Release native objects (each sub-step tracked individually; failures are logged and retained for retry).
        var glDeleteItems = new List<IAndroidGlCleanupItem>(claimed.Count);
        var glTextureIds = new List<int>(claimed.Count);
        for (int i = 0; i < claimed.Count; i++)
        {
            var item = claimed[i];
            if (!item.IsNativeReleased)
                item.TryReleaseNativeObjects(ReportError);

            if (item.TextureId != 0 && !item.IsGlDeleted)
            {
                glDeleteItems.Add(item);
                glTextureIds.Add(item.TextureId);
            }
        }

        // Phase 3: Delete GL textures on the owning EGL context.
        if (glTextureIds.Count > 0)
        {
            try
            {
                deleteGlTextures(glTextureIds.ToArray());
                afterGlDelete?.Invoke();
                for (int i = 0; i < glDeleteItems.Count; i++)
                    glDeleteItems[i].MarkGlDeleted();
            }
            catch (Exception ex)
            {
                ReportError($"GL texture deletion failed on EGL context 0x{currentCtx:X}", ex);
                if (IsBatchContextDestroyed(claimed))
                {
                    for (int i = 0; i < glDeleteItems.Count; i++)
                        glDeleteItems[i].MarkGlDeleted();
                }
            }
        }

        // Re-enqueue any items that still have unfinished native release or GL deletion.
        List<IAndroidGlCleanupItem>? remaining = null;
        for (int i = 0; i < claimed.Count; i++)
        {
            var item = claimed[i];
            if (!item.IsNativeReleased || (item.TextureId != 0 && !item.IsGlDeleted))
            {
                remaining ??= new List<IAndroidGlCleanupItem>();
                remaining.Add(item);
            }
        }

        if (remaining is null)
            return GlCleanupOutcome.Succeeded;

        if (IsBatchContextDestroyed(remaining))
        {
            ReleaseBatchAsDestroyed(remaining);
            return GlCleanupOutcome.ContextDestroyed;
        }

        ReenqueueItems(currentCtx, remaining);
        ScheduleBackgroundRetry(currentCtx);
        return GlCleanupOutcome.Retryable;
    }

    public GlCleanupOutcome TryDrainOnContext(long contextHandle, IPlatformGraphicsContext? hintContext = null)
    {
        if (!HasPendingForContext(contextHandle))
            return GlCleanupOutcome.Succeeded;

        if (getCurrentEglContextHandle() == contextHandle)
            return DrainCurrentContext();

        IPlatformGraphicsContext? graphicsContext = null;

        if (hintContext is not null)
        {
            var hintState = ProbeContextState(hintContext, wasTracked: true);
            if (hintState == EglContextProbeState.Destroyed)
            {
                RemoveContextAsDestroyed(contextHandle);
                return GlCleanupOutcome.ContextDestroyed;
            }
            if (hintState == EglContextProbeState.Alive)
                graphicsContext = hintContext;
        }

        if (graphicsContext is null)
        {
            var (probeState, candidate) = FindContextState(contextHandle);
            if (probeState == EglContextProbeState.Alive && candidate is not null)
            {
                graphicsContext = candidate;
            }
            else if (probeState == EglContextProbeState.Destroyed)
            {
                RemoveContextAsDestroyed(contextHandle);
                return GlCleanupOutcome.ContextDestroyed;
            }
            else
            {
                return GlCleanupOutcome.Retryable;
            }
        }

        try
        {
            using (graphicsContext.EnsureCurrent())
            {
                if (getCurrentEglContextHandle() == contextHandle)
                    return DrainCurrentContext();

                ReportError($"EnsureCurrent did not bind expected EGL context 0x{contextHandle:X}.", null);
                return GlCleanupOutcome.Retryable;
            }
        }
        catch (ObjectDisposedException)
        {
            RemoveContextAsDestroyed(contextHandle);
            return GlCleanupOutcome.ContextDestroyed;
        }
        catch (Exception ex)
        {
            ReportError($"Failed to bind EGL context 0x{contextHandle:X} for cleanup", ex);
            if (ProbeContextState(graphicsContext, wasTracked: true) == EglContextProbeState.Destroyed)
            {
                RemoveContextAsDestroyed(contextHandle);
                return GlCleanupOutcome.ContextDestroyed;
            }
            return GlCleanupOutcome.Retryable;
        }
    }

    public void DispatchBackgroundDrain(long contextHandle, long maxSequence)
    {
        PruneDeadContexts();
        if (!HasPendingUpTo(contextHandle, maxSequence))
            return;

        var (probeState, candidate) = FindContextState(contextHandle);
        if (probeState == EglContextProbeState.Destroyed)
        {
            RemoveContextAsDestroyed(contextHandle);
            return;
        }

        if (probeState != EglContextProbeState.Alive || candidate is null)
            return;

        _ = Task.Run(() =>
        {
            var outcome = TryDrainOnContext(contextHandle, candidate);
            if (outcome == GlCleanupOutcome.Retryable)
                ScheduleBackgroundRetry(contextHandle);
        });
    }

    public void ScheduleBackgroundRetry(long contextHandle)
    {
        if (maxBackgroundRetries <= 0 || !HasPendingForContext(contextHandle))
            return;

        var (probeState, _) = FindContextState(contextHandle);
        if (probeState == EglContextProbeState.Destroyed)
        {
            RemoveContextAsDestroyed(contextHandle);
            return;
        }
        if (probeState != EglContextProbeState.Alive)
            return;

        bool startLoop = false;
        lock (sync)
        {
            if (!pendingByContext.TryGetValue(contextHandle, out var list) || list.Count == 0)
                return;

            if (activeRetryContexts.Add(contextHandle))
                startLoop = true;
            else
                retriggerRetryContexts.Add(contextHandle);
        }

        if (startLoop)
            _ = Task.Run(() => RunBackgroundRetryLoopAsync(contextHandle));
    }

    private async Task RunBackgroundRetryLoopAsync(long contextHandle)
    {
        try
        {
            for (int attempt = 0; attempt < maxBackgroundRetries; attempt++)
            {
                var delay = retryDelays[Math.Min(attempt, retryDelays.Length - 1)];
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay).ConfigureAwait(false);

                PruneDeadContexts();
                if (!HasPendingForContext(contextHandle))
                    return;

                var outcome = TryDrainOnContext(contextHandle);
                if (outcome is GlCleanupOutcome.Succeeded or GlCleanupOutcome.ContextDestroyed)
                    return;
            }

            if (HasPendingForContext(contextHandle))
            {
                ReportError(
                    $"Android OES cleanup for EGL context 0x{contextHandle:X} remained retryable after {maxBackgroundRetries} background retries; items stay queued for the next GL pass or context disposal.",
                    null);
            }
        }
        catch (Exception ex)
        {
            ReportError($"Unexpected failure in Android OES cleanup retry loop for EGL context 0x{contextHandle:X}", ex);
        }
        finally
        {
            bool reschedule = false;
            lock (sync)
            {
                activeRetryContexts.Remove(contextHandle);
                if (retriggerRetryContexts.Remove(contextHandle) &&
                    pendingByContext.TryGetValue(contextHandle, out var list) && list.Count > 0)
                {
                    activeRetryContexts.Add(contextHandle);
                    reschedule = true;
                }
            }

            if (reschedule)
                _ = Task.Run(() => RunBackgroundRetryLoopAsync(contextHandle));
        }
    }

    public void RemoveContextAsDestroyed(long contextHandle)
    {
        List<IAndroidGlCleanupItem>? removed;
        lock (sync)
        {
            retriggerRetryContexts.Remove(contextHandle);
            if (!pendingByContext.Remove(contextHandle, out removed) || removed.Count == 0)
                return;
            Volatile.Write(ref pendingCount, pendingCount - removed.Count);
        }

        ReleaseBatchAsDestroyed(removed);
    }

    private void ReleaseBatchAsDestroyed(List<IAndroidGlCleanupItem> items)
    {
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (!item.IsNativeReleased)
                item.TryReleaseNativeObjects(ReportError);
            item.MarkGlDeleted();
        }
    }

    private void ReenqueueItems(long contextHandle, List<IAndroidGlCleanupItem> items)
    {
        if (items.Count == 0) return;
        lock (sync)
        {
            if (pendingByContext.TryGetValue(contextHandle, out var existing))
            {
                existing.InsertRange(0, items);
            }
            else
            {
                pendingByContext[contextHandle] = new List<IAndroidGlCleanupItem>(items);
            }
            Volatile.Write(ref pendingCount, pendingCount + items.Count);
        }
    }

    private (EglContextProbeState State, IPlatformGraphicsContext? AliveContext) FindContextState(long contextHandle)
    {
        List<(bool HasTracked, IPlatformGraphicsContext? Context)>? probes = null;
        lock (sync)
        {
            if (!pendingByContext.TryGetValue(contextHandle, out var list) || list.Count == 0)
                return (EglContextProbeState.Unknown, null);

            probes = new List<(bool, IPlatformGraphicsContext?)>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                list[i].TryGetGraphicsContext(out var gc);
                probes.Add((list[i].HasTrackedGraphicsContext, gc));
            }
        }

        bool anyTracked = false;
        bool allTrackedDestroyed = true;
        for (int i = 0; i < probes.Count; i++)
        {
            var (hasTracked, gc) = probes[i];
            if (!hasTracked)
                continue;
            anyTracked = true;
            var state = ProbeContextState(gc, wasTracked: true);
            if (state == EglContextProbeState.Alive)
                return (EglContextProbeState.Alive, gc);
            if (state != EglContextProbeState.Destroyed)
                allTrackedDestroyed = false;
        }

        return (anyTracked && allTrackedDestroyed ? EglContextProbeState.Destroyed : EglContextProbeState.Unknown, null);
    }

    private bool IsBatchContextDestroyed(List<IAndroidGlCleanupItem> items)
    {
        bool anyTracked = false;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (!item.HasTrackedGraphicsContext)
                continue;
            anyTracked = true;
            item.TryGetGraphicsContext(out var gc);
            if (ProbeContextState(gc, wasTracked: true) != EglContextProbeState.Destroyed)
                return false;
        }
        return anyTracked;
    }

    private static void DefaultLogError(string message, Exception? exception)
    {
        Debug.WriteLine(exception is null
            ? $"[LuminaUI.Video.Android] {message}"
            : $"[LuminaUI.Video.Android] {message}: {exception}");
    }
}
