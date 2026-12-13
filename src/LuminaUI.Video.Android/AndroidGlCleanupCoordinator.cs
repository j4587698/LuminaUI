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

    private static readonly TimeSpan DefaultContextWatchInterval = TimeSpan.FromSeconds(5);

    private readonly object sync = new();
    private readonly Dictionary<long, List<IAndroidGlCleanupItem>> pendingByContext = new();
    private readonly List<IAndroidGlCleanupItem> pendingNativeOnlyItems = new();
    private readonly HashSet<long> activeRetryContexts = new();
    private readonly HashSet<long> activeWatchContexts = new();
    private readonly Dictionary<long, long> latestSequenceByContext = new();
    private readonly Func<long> getCurrentEglContextHandle;
    private readonly Action finishCurrentEglContext;
    private readonly Action<int[]> deleteGlTextures;
    private readonly Action<string, Exception?> logError;
    private readonly TimeSpan[] retryDelays;
    private readonly TimeSpan contextWatchInterval;
    private readonly int maxBackgroundRetries;

    private bool nativeRetryActive;
    private bool nativeRetryRetrigger;
    private int pendingCount;
    private long nextSequence;

    public AndroidGlCleanupCoordinator(
        Func<long> getCurrentEglContextHandle,
        Action finishCurrentEglContext,
        Action<int[]> deleteGlTextures,
        Action<string, Exception?>? logError = null,
        TimeSpan[]? retryDelays = null,
        int maxBackgroundRetries = 6,
        TimeSpan? contextWatchInterval = null)
    {
        this.getCurrentEglContextHandle = getCurrentEglContextHandle ?? throw new ArgumentNullException(nameof(getCurrentEglContextHandle));
        this.finishCurrentEglContext = finishCurrentEglContext ?? throw new ArgumentNullException(nameof(finishCurrentEglContext));
        this.deleteGlTextures = deleteGlTextures ?? throw new ArgumentNullException(nameof(deleteGlTextures));
        this.logError = logError ?? DefaultLogError;
        this.retryDelays = retryDelays is { Length: > 0 } ? retryDelays : DefaultRetryDelays;
        this.maxBackgroundRetries = Math.Max(0, maxBackgroundRetries);
        this.contextWatchInterval = contextWatchInterval ?? DefaultContextWatchInterval;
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
            lock (sync)
            {
                Volatile.Write(ref pendingCount, pendingCount + 1);
            }
            var outcome = FinalizeDestroyedBatch([item], scheduleNativeRetry: true);
            return (0, outcome);
        }

        if (item.IsNativeReleased && (item.TextureId == 0 || item.IsGlDeleted))
            return (0, GlCleanupOutcome.Succeeded);

        if (item.TextureId == 0 || item.IsGlDeleted || contextHandle == 0)
        {
            lock (sync)
            {
                Volatile.Write(ref pendingCount, pendingCount + 1);
            }
            var outcome = FinalizeDestroyedBatch([item], scheduleNativeRetry: true);
            return (0, outcome == GlCleanupOutcome.ContextDestroyed ? GlCleanupOutcome.Succeeded : outcome);
        }

        lock (sync)
        {
            long seq = ++nextSequence;
            item.PendingSequence = seq;
            latestSequenceByContext[contextHandle] = seq;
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

        DrainPendingNativeReleasesCore(scheduleRetryOnFailure: false);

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
        => DrainCurrentContextCore(customFinishGpu, afterGlDelete, scheduleRetryOnFailure: true);

    private GlCleanupOutcome DrainCurrentContextCore(
        Action? customFinishGpu,
        Action? afterGlDelete,
        bool scheduleRetryOnFailure)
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
            if (!activeRetryContexts.Contains(currentCtx))
                latestSequenceByContext.Remove(currentCtx);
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
                return FinalizeDestroyedBatch(claimed, scheduleNativeRetry: true);

            ReenqueueClaimedItems(currentCtx, claimed);
            if (scheduleRetryOnFailure)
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
        // Mark GL deleted immediately after deleteGlTextures succeeds so a ResetContext failure can never cause double deletion.
        if (glTextureIds.Count > 0)
        {
            bool glDeleted = false;
            try
            {
                deleteGlTextures(glTextureIds.ToArray());
                glDeleted = true;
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

            if (glDeleted && afterGlDelete is not null)
            {
                try
                {
                    afterGlDelete();
                }
                catch (Exception ex)
                {
                    ReportError($"Post-delete GL context reset failed on EGL context 0x{currentCtx:X}", ex);
                }
            }
        }

        // Separate remaining items: those still needing GL delete vs those that only have unfinished native release.
        int completedCount = 0;
        List<IAndroidGlCleanupItem>? remainingGl = null;
        List<IAndroidGlCleanupItem>? remainingNativeOnly = null;
        for (int i = 0; i < claimed.Count; i++)
        {
            var item = claimed[i];
            bool needsGl = item.TextureId != 0 && !item.IsGlDeleted;
            if (needsGl)
            {
                remainingGl ??= new List<IAndroidGlCleanupItem>();
                remainingGl.Add(item);
            }
            else if (!item.IsNativeReleased)
            {
                remainingNativeOnly ??= new List<IAndroidGlCleanupItem>();
                remainingNativeOnly.Add(item);
            }
            else
            {
                completedCount++;
            }
        }

        if (remainingNativeOnly is not null)
            ReenqueueClaimedNativeOnly(remainingNativeOnly, completedDelta: completedCount, scheduleNativeRetry: true);
        else if (completedCount > 0)
            DecrementPendingCount(completedCount);

        if (remainingGl is null)
            return remainingNativeOnly is null ? GlCleanupOutcome.Succeeded : GlCleanupOutcome.Retryable;

        if (IsBatchContextDestroyed(remainingGl))
            return FinalizeDestroyedBatch(remainingGl, scheduleNativeRetry: true);

        ReenqueueClaimedItems(currentCtx, remainingGl);
        if (scheduleRetryOnFailure)
            ScheduleBackgroundRetry(currentCtx);
        return GlCleanupOutcome.Retryable;
    }

    public GlCleanupOutcome TryDrainOnContext(long contextHandle, IPlatformGraphicsContext? hintContext = null)
        => TryDrainOnContextCore(contextHandle, hintContext, scheduleRetryOnFailure: true);

    private GlCleanupOutcome TryDrainOnContextCore(
        long contextHandle,
        IPlatformGraphicsContext? hintContext,
        bool scheduleRetryOnFailure)
    {
        if (!HasPendingForContext(contextHandle))
            return GlCleanupOutcome.Succeeded;

        if (getCurrentEglContextHandle() == contextHandle)
            return DrainCurrentContextCore(null, null, scheduleRetryOnFailure);

        IPlatformGraphicsContext? graphicsContext = null;

        if (hintContext is not null)
        {
            var hintState = ProbeContextState(hintContext, wasTracked: true);
            if (hintState == EglContextProbeState.Destroyed)
                return RemoveContextAsDestroyedCore(contextHandle, scheduleNativeRetry: true);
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
                return RemoveContextAsDestroyedCore(contextHandle, scheduleNativeRetry: true);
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
                    return DrainCurrentContextCore(null, null, scheduleRetryOnFailure);

                ReportError($"EnsureCurrent did not bind expected EGL context 0x{contextHandle:X}.", null);
                return GlCleanupOutcome.Retryable;
            }
        }
        catch (ObjectDisposedException)
        {
            return RemoveContextAsDestroyedCore(contextHandle, scheduleNativeRetry: true);
        }
        catch (Exception ex)
        {
            ReportError($"Failed to bind EGL context 0x{contextHandle:X} for cleanup", ex);
            if (ProbeContextState(graphicsContext, wasTracked: true) == EglContextProbeState.Destroyed)
                return RemoveContextAsDestroyedCore(contextHandle, scheduleNativeRetry: true);
            return GlCleanupOutcome.Retryable;
        }
    }

    public GlCleanupOutcome DrainPendingNativeReleases()
        => DrainPendingNativeReleasesCore(scheduleRetryOnFailure: true);

    private GlCleanupOutcome DrainPendingNativeReleasesCore(bool scheduleRetryOnFailure)
    {
        List<IAndroidGlCleanupItem>? claimed;
        lock (sync)
        {
            if (pendingNativeOnlyItems.Count == 0)
                return GlCleanupOutcome.Succeeded;
            claimed = new List<IAndroidGlCleanupItem>(pendingNativeOnlyItems);
            pendingNativeOnlyItems.Clear();
        }

        int completedCount = 0;
        List<IAndroidGlCleanupItem>? stillUnfinished = null;
        for (int i = 0; i < claimed.Count; i++)
        {
            var item = claimed[i];
            if (!item.IsNativeReleased && !item.TryReleaseNativeObjects(ReportError) && !item.IsNativeReleased)
            {
                stillUnfinished ??= new List<IAndroidGlCleanupItem>();
                stillUnfinished.Add(item);
            }
            else
            {
                completedCount++;
            }
        }

        if (stillUnfinished is null)
        {
            DecrementPendingCount(completedCount);
            return GlCleanupOutcome.Succeeded;
        }

        ReenqueueClaimedNativeOnly(stillUnfinished, completedDelta: completedCount, scheduleNativeRetry: scheduleRetryOnFailure);
        return GlCleanupOutcome.Retryable;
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
            var outcome = TryDrainOnContextCore(contextHandle, candidate, scheduleRetryOnFailure: false);
            if (outcome == GlCleanupOutcome.Retryable)
                ScheduleBackgroundRetry(contextHandle);
        });
    }

    public void ScheduleBackgroundRetry(long contextHandle)
    {
        if (!HasPendingForContext(contextHandle))
            return;

        var (probeState, _) = FindContextState(contextHandle);
        if (probeState == EglContextProbeState.Destroyed)
        {
            RemoveContextAsDestroyed(contextHandle);
            return;
        }
        if (probeState != EglContextProbeState.Alive)
            return;

        if (maxBackgroundRetries <= 0)
        {
            StartContextDisposalWatchIfNeeded(contextHandle);
            return;
        }

        bool startLoop = false;
        long targetSequence = 0;
        lock (sync)
        {
            if (!pendingByContext.TryGetValue(contextHandle, out var list) || list.Count == 0)
                return;

            latestSequenceByContext.TryGetValue(contextHandle, out targetSequence);
            if (activeRetryContexts.Add(contextHandle))
                startLoop = true;
        }

        if (startLoop)
            _ = Task.Run(() => RunBackgroundRetryLoopAsync(contextHandle, targetSequence));
    }

    private async Task RunBackgroundRetryLoopAsync(long contextHandle, long startedForSequence)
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

                var outcome = TryDrainOnContextCore(contextHandle, hintContext: null, scheduleRetryOnFailure: false);
                if (outcome is GlCleanupOutcome.Succeeded or GlCleanupOutcome.ContextDestroyed)
                    return;
            }

            if (HasPendingForContext(contextHandle))
            {
                ReportError(
                    $"Android OES cleanup for EGL context 0x{contextHandle:X} remained retryable after {maxBackgroundRetries} background retries; monitoring context disposal while waiting for next GL pass.",
                    null);
            }
        }
        catch (Exception ex)
        {
            ReportError($"Unexpected failure in Android OES cleanup retry loop for EGL context 0x{contextHandle:X}", ex);
        }
        finally
        {
            bool rescheduleForNewWork = false;
            bool startDisposalWatch = false;
            long nextTargetSequence = 0;
            lock (sync)
            {
                activeRetryContexts.Remove(contextHandle);
                if (pendingByContext.TryGetValue(contextHandle, out var list) && list.Count > 0)
                {
                    latestSequenceByContext.TryGetValue(contextHandle, out nextTargetSequence);
                    if (nextTargetSequence > startedForSequence)
                    {
                        activeRetryContexts.Add(contextHandle);
                        rescheduleForNewWork = true;
                    }
                    else if (contextWatchInterval >= TimeSpan.Zero && activeWatchContexts.Add(contextHandle))
                    {
                        startDisposalWatch = true;
                    }
                }
                else
                {
                    latestSequenceByContext.Remove(contextHandle);
                }
            }

            if (rescheduleForNewWork)
                _ = Task.Run(() => RunBackgroundRetryLoopAsync(contextHandle, nextTargetSequence));
            else if (startDisposalWatch)
                _ = Task.Run(() => RunContextDisposalWatchAsync(contextHandle));
        }
    }

    private void StartContextDisposalWatchIfNeeded(long contextHandle)
    {
        if (contextWatchInterval < TimeSpan.Zero)
            return;

        bool startWatch = false;
        lock (sync)
        {
            if (pendingByContext.TryGetValue(contextHandle, out var list) && list.Count > 0 &&
                !activeRetryContexts.Contains(contextHandle) &&
                activeWatchContexts.Add(contextHandle))
            {
                startWatch = true;
            }
        }

        if (startWatch)
            _ = Task.Run(() => RunContextDisposalWatchAsync(contextHandle));
    }

    private async Task RunContextDisposalWatchAsync(long contextHandle)
    {
        try
        {
            while (HasPendingForContext(contextHandle))
            {
                if (contextWatchInterval > TimeSpan.Zero)
                    await Task.Delay(contextWatchInterval).ConfigureAwait(false);
                else
                    await Task.Yield();

                var (probeState, _) = FindContextState(contextHandle);
                if (probeState == EglContextProbeState.Destroyed)
                {
                    RemoveContextAsDestroyed(contextHandle);
                    return;
                }

                if (probeState == EglContextProbeState.Unknown && !HasAnyTrackedGraphicsContext(contextHandle))
                    return;
            }
        }
        catch (Exception ex)
        {
            ReportError($"Unexpected failure in Android EGL context disposal watcher for context 0x{contextHandle:X}", ex);
        }
        finally
        {
            lock (sync)
            {
                activeWatchContexts.Remove(contextHandle);
            }
        }
    }

    private bool HasAnyTrackedGraphicsContext(long contextHandle)
    {
        lock (sync)
        {
            if (!pendingByContext.TryGetValue(contextHandle, out var list))
                return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].HasTrackedGraphicsContext)
                    return true;
            }
            return false;
        }
    }

    public GlCleanupOutcome RemoveContextAsDestroyed(long contextHandle)
        => RemoveContextAsDestroyedCore(contextHandle, scheduleNativeRetry: true);

    private GlCleanupOutcome RemoveContextAsDestroyedCore(long contextHandle, bool scheduleNativeRetry)
    {
        List<IAndroidGlCleanupItem>? removed;
        lock (sync)
        {
            if (!pendingByContext.Remove(contextHandle, out removed) || removed.Count == 0)
            {
                if (!activeRetryContexts.Contains(contextHandle))
                    latestSequenceByContext.Remove(contextHandle);
                return GlCleanupOutcome.ContextDestroyed;
            }
            if (!activeRetryContexts.Contains(contextHandle))
                latestSequenceByContext.Remove(contextHandle);
        }

        return FinalizeDestroyedBatch(removed, scheduleNativeRetry);
    }

    private GlCleanupOutcome FinalizeDestroyedBatch(List<IAndroidGlCleanupItem> items, bool scheduleNativeRetry)
    {
        int completedCount = 0;
        List<IAndroidGlCleanupItem>? unfinishedNative = null;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            item.MarkGlDeleted();
            if (!item.IsNativeReleased && !item.TryReleaseNativeObjects(ReportError) && !item.IsNativeReleased)
            {
                unfinishedNative ??= new List<IAndroidGlCleanupItem>();
                unfinishedNative.Add(item);
            }
            else
            {
                completedCount++;
            }
        }

        if (unfinishedNative is null)
        {
            DecrementPendingCount(completedCount);
            return GlCleanupOutcome.ContextDestroyed;
        }

        ReenqueueClaimedNativeOnly(unfinishedNative, completedDelta: completedCount, scheduleNativeRetry: scheduleNativeRetry);
        return GlCleanupOutcome.Retryable;
    }

    private void DecrementPendingCount(int delta)
    {
        if (delta <= 0) return;
        lock (sync)
        {
            Volatile.Write(ref pendingCount, pendingCount - delta);
        }
    }

    private void ReenqueueClaimedNativeOnly(List<IAndroidGlCleanupItem> items, int completedDelta, bool scheduleNativeRetry)
    {
        bool startNativeLoop = false;
        lock (sync)
        {
            if (completedDelta > 0)
                Volatile.Write(ref pendingCount, pendingCount - completedDelta);
            pendingNativeOnlyItems.AddRange(items);
            if (scheduleNativeRetry && maxBackgroundRetries > 0)
            {
                if (!nativeRetryActive)
                {
                    nativeRetryActive = true;
                    startNativeLoop = true;
                }
                else
                {
                    nativeRetryRetrigger = true;
                }
            }
        }

        if (startNativeLoop)
            _ = Task.Run(RunNativeReleaseRetryLoopAsync);
    }

    private async Task RunNativeReleaseRetryLoopAsync()
    {
        try
        {
            for (int attempt = 0; attempt < maxBackgroundRetries; attempt++)
            {
                var delay = retryDelays[Math.Min(attempt, retryDelays.Length - 1)];
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay).ConfigureAwait(false);

                var outcome = DrainPendingNativeReleasesCore(scheduleRetryOnFailure: false);
                if (outcome == GlCleanupOutcome.Succeeded)
                    return;
            }

            bool stillPending;
            lock (sync)
            {
                stillPending = pendingNativeOnlyItems.Count > 0;
            }
            if (stillPending)
            {
                ReportError(
                    $"Android OES native object release remained incomplete after {maxBackgroundRetries} retries; items remain queued for retry.",
                    null);
            }
        }
        catch (Exception ex)
        {
            ReportError("Unexpected failure in Android OES native release retry loop", ex);
        }
        finally
        {
            bool reschedule = false;
            lock (sync)
            {
                nativeRetryActive = false;
                if (nativeRetryRetrigger && pendingNativeOnlyItems.Count > 0)
                {
                    nativeRetryRetrigger = false;
                    nativeRetryActive = true;
                    reschedule = true;
                }
                else
                {
                    nativeRetryRetrigger = false;
                }
            }

            if (reschedule)
                _ = Task.Run(RunNativeReleaseRetryLoopAsync);
        }
    }

    private void ReenqueueClaimedItems(long contextHandle, List<IAndroidGlCleanupItem> items)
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
        var formatted = exception is null
            ? $"[LuminaUI.Video.Android] {message}"
            : $"[LuminaUI.Video.Android] {message}: {exception}";
        Trace.TraceError(formatted);
    }
}
