using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia.Platform;
using LuminaUI.Video.Android;
using Xunit;

namespace LuminaUI.Video.Android.Tests;

public sealed class AndroidGlCleanupCoordinatorTests
{
    private sealed class FakeGraphicsContext : IPlatformGraphicsContext
    {
        private readonly Action<bool> onBoundChanged;
        public bool IsLostValue { get; set; }
        public Exception? IsLostException { get; set; }
        public int EnsureCurrentFailuresRemaining { get; set; }
        public Exception? EnsureCurrentException { get; set; }
        public int EnsureCurrentCalls { get; private set; }

        public FakeGraphicsContext(Action<bool> onBoundChanged)
        {
            this.onBoundChanged = onBoundChanged;
        }

        public bool IsLost
        {
            get
            {
                if (IsLostException is not null)
                    throw IsLostException;
                return IsLostValue;
            }
        }

        public IDisposable EnsureCurrent()
        {
            EnsureCurrentCalls++;
            if (EnsureCurrentException is not null)
                throw EnsureCurrentException;
            if (EnsureCurrentFailuresRemaining > 0)
            {
                EnsureCurrentFailuresRemaining--;
                throw new InvalidOperationException("Transient EGL MakeCurrent failure.");
            }
            onBoundChanged(true);
            return new Scope(() => onBoundChanged(false));
        }

        public object? TryGetFeature(Type featureType) => null;

        public void Dispose()
        {
            IsLostException = new ObjectDisposedException(nameof(FakeGraphicsContext));
        }

        private sealed class Scope(Action onDispose) : IDisposable
        {
            public void Dispose() => onDispose();
        }
    }

    private sealed class FakeCleanupItem : IAndroidGlCleanupItem
    {
        private readonly WeakReference<IPlatformGraphicsContext?> contextRef;
        private int step1Done;
        private int step2Done;
        private int glDeleted;

        public FakeCleanupItem(int textureId, long contextHandle, IPlatformGraphicsContext? graphicsContext)
        {
            TextureId = textureId;
            OwnerGlContextHandle = contextHandle;
            HasTrackedGraphicsContext = graphicsContext is not null;
            contextRef = new WeakReference<IPlatformGraphicsContext?>(graphicsContext);
        }

        public int TextureId { get; }
        public long OwnerGlContextHandle { get; }
        public bool HasTrackedGraphicsContext { get; }
        public long PendingSequence { get; set; }
        public bool IsNativeReleased => Volatile.Read(ref step1Done) != 0 && Volatile.Read(ref step2Done) != 0;
        public bool IsGlDeleted => Volatile.Read(ref glDeleted) != 0;

        public int Step1FailCount { get; set; }
        public int Step2FailCount { get; set; }
        public int Step1Attempts { get; private set; }
        public int Step2Attempts { get; private set; }
        public List<string> Events { get; } = new();

        public bool TryGetGraphicsContext(out IPlatformGraphicsContext? context)
            => contextRef.TryGetTarget(out context) && context is not null;

        public bool TryReleaseNativeObjects(Action<string, Exception> reportError)
        {
            bool ok = true;
            if (Volatile.Read(ref step1Done) == 0)
            {
                Step1Attempts++;
                if (Step1FailCount > 0)
                {
                    Step1FailCount--;
                    reportError("step1 failed", new InvalidOperationException("step1 transient failure"));
                    ok = false;
                }
                else
                {
                    Volatile.Write(ref step1Done, 1);
                    Events.Add("native-step1");
                }
            }

            if (Volatile.Read(ref step2Done) == 0)
            {
                Step2Attempts++;
                if (Step2FailCount > 0)
                {
                    Step2FailCount--;
                    reportError("step2 failed", new InvalidOperationException("step2 transient failure"));
                    ok = false;
                }
                else
                {
                    Volatile.Write(ref step2Done, 1);
                    Events.Add("native-step2");
                }
            }

            return ok;
        }

        public void MarkGlDeleted()
        {
            Volatile.Write(ref glDeleted, 1);
            Events.Add("gl-deleted");
        }
    }

    [Fact]
    public void DisposedContextThrowingObjectDisposedOnIsLost_IsTreatedAsDestroyed_AndDoesNotBreakOtherContexts()
    {
        long currentCtx = 0;
        var deletedTextures = new List<int>();
        var errors = new ConcurrentBag<string>();

        var disposedCtx = new FakeGraphicsContext(_ => { });
        var aliveCtx = new FakeGraphicsContext(bound => currentCtx = bound ? 0x200 : 0);

        var coordinator = new AndroidGlCleanupCoordinator(
            () => Volatile.Read(ref currentCtx),
            () => { },
            ids => deletedTextures.AddRange(ids),
            (msg, _) => errors.Add(msg),
            retryDelays: [TimeSpan.FromMilliseconds(5)],
            maxBackgroundRetries: 3);

        var itemOnDisposed = new FakeCleanupItem(101, 0x100, disposedCtx);
        var itemOnAlive = new FakeCleanupItem(202, 0x200, aliveCtx);

        Assert.Equal(GlCleanupOutcome.Retryable, coordinator.Enqueue(itemOnDisposed).Outcome);
        Assert.Equal(GlCleanupOutcome.Retryable, coordinator.Enqueue(itemOnAlive).Outcome);
        Assert.Equal(2, coordinator.PendingCount);

        // Simulate Avalonia EglContext.Dispose() causing IsLost to throw ObjectDisposedException.
        disposedCtx.Dispose();

        // PruneDeadContexts must not throw, must release itemOnDisposed, and must preserve itemOnAlive.
        coordinator.PruneDeadContexts();

        Assert.True(itemOnDisposed.IsNativeReleased);
        Assert.True(itemOnDisposed.IsGlDeleted);
        Assert.False(coordinator.HasPendingForContext(0x100));

        Assert.False(itemOnAlive.IsNativeReleased);
        Assert.True(coordinator.HasPendingForContext(0x200));
        Assert.Equal(1, coordinator.PendingCount);

        // Alive context still drains cleanly afterward.
        var drainOutcome = coordinator.TryDrainOnContext(0x200, aliveCtx);
        Assert.Equal(GlCleanupOutcome.Succeeded, drainOutcome);
        Assert.True(itemOnAlive.IsNativeReleased);
        Assert.Equal([202], deletedTextures);
        Assert.Equal(0, coordinator.PendingCount);
    }

    [Fact]
    public void UnexpectedExceptionFromIsLost_IsLoggedAndDoesNotInterruptOtherContextPruning()
    {
        var errors = new ConcurrentBag<string>();
        var flakyCtx = new FakeGraphicsContext(_ => { });
        var lostCtx = new FakeGraphicsContext(_ => { });

        var coordinator = new AndroidGlCleanupCoordinator(
            () => 0,
            () => { },
            _ => { },
            (msg, _) => errors.Add(msg),
            maxBackgroundRetries: 0);

        var flakyItem = new FakeCleanupItem(11, 0x111, flakyCtx);
        var lostItem = new FakeCleanupItem(22, 0x222, lostCtx);

        coordinator.Enqueue(flakyItem);
        coordinator.Enqueue(lostItem);

        flakyCtx.IsLostException = new InvalidOperationException("Unexpected EGL probe error");
        lostCtx.IsLostValue = true;

        coordinator.PruneDeadContexts();

        Assert.NotEmpty(errors);
        Assert.True(lostItem.IsNativeReleased);
        Assert.False(coordinator.HasPendingForContext(0x222));

        // Unknown probe state must NOT drop or prematurely release flakyItem.
        Assert.False(flakyItem.IsNativeReleased);
        Assert.True(coordinator.HasPendingForContext(0x111));
    }

    [Fact]
    public async Task BackgroundDrain_RetriesAfterTransientEnsureCurrentFailure_AndCompletesWithoutNewRenders()
    {
        long currentCtx = 0;
        var deletedTextures = new ConcurrentBag<int>();
        var errors = new ConcurrentBag<string>();
        var allDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var ctx = new FakeGraphicsContext(bound => Volatile.Write(ref currentCtx, bound ? 0x300 : 0))
        {
            EnsureCurrentFailuresRemaining = 2,
        };

        var coordinator = new AndroidGlCleanupCoordinator(
            () => Volatile.Read(ref currentCtx),
            () => { },
            ids =>
            {
                foreach (var id in ids) deletedTextures.Add(id);
                allDone.TrySetResult();
            },
            (msg, _) => errors.Add(msg),
            retryDelays: [TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(15), TimeSpan.FromMilliseconds(20)],
            maxBackgroundRetries: 5);

        var item = new FakeCleanupItem(303, 0x300, ctx);
        var (seq, _) = coordinator.Enqueue(item);

        coordinator.DispatchBackgroundDrain(0x300, seq);

        var ct = TestContext.Current.CancellationToken;
        var completed = await Task.WhenAny(allDone.Task, Task.Delay(TimeSpan.FromSeconds(5), ct));
        Assert.Same(allDone.Task, completed);

        // Wait briefly for post-delete cleanup bookkeeping to finish.
        for (int i = 0; i < 50 && coordinator.PendingCount > 0; i++)
            await Task.Delay(10, ct);

        Assert.Equal(0, coordinator.PendingCount);
        Assert.True(item.IsNativeReleased);
        Assert.True(item.IsGlDeleted);
        Assert.Contains(303, deletedTextures);
        Assert.True(ctx.EnsureCurrentCalls >= 3);
        Assert.True(errors.Count >= 2);
    }

    [Fact]
    public async Task BackgroundRetry_StopsAndReleasesNativeObjects_WhenContextBecomesDisposedDuringRetries()
    {
        long currentCtx = 0;
        var ctx = new FakeGraphicsContext(bound => Volatile.Write(ref currentCtx, bound ? 0x400 : 0))
        {
            EnsureCurrentFailuresRemaining = 10,
        };

        var coordinator = new AndroidGlCleanupCoordinator(
            () => Volatile.Read(ref currentCtx),
            () => { },
            _ => { },
            (_, _) => { },
            retryDelays: [TimeSpan.FromMilliseconds(15)],
            maxBackgroundRetries: 10);

        var item = new FakeCleanupItem(404, 0x400, ctx);
        var (seq, _) = coordinator.Enqueue(item);

        var ct = TestContext.Current.CancellationToken;
        coordinator.DispatchBackgroundDrain(0x400, seq);
        await Task.Delay(25, ct);
        ctx.Dispose();

        for (int i = 0; i < 100 && coordinator.PendingCount > 0; i++)
            await Task.Delay(10, ct);

        Assert.Equal(0, coordinator.PendingCount);
        Assert.True(item.IsNativeReleased);
        Assert.True(item.IsGlDeleted);
    }

    [Fact]
    public void InjectedGpuFinishFailure_RetainsQueueWithoutReleasingNativeOrGl_AndSucceedsOnRetry()
    {
        long currentCtx = 0x500;
        var timeline = new List<string>();
        var deletedTextures = new List<int>();
        var errors = new List<string>();
        int finishFailuresRemaining = 1;

        var ctx = new FakeGraphicsContext(_ => { });
        var coordinator = new AndroidGlCleanupCoordinator(
            () => currentCtx,
            () =>
            {
                if (finishFailuresRemaining > 0)
                {
                    finishFailuresRemaining--;
                    throw new InvalidOperationException("Injected glFinish failure");
                }
                timeline.Add("gpu-finish");
            },
            ids =>
            {
                timeline.Add($"gl-delete:{string.Join(',', ids)}");
                deletedTextures.AddRange(ids);
            },
            (msg, _) => errors.Add(msg),
            maxBackgroundRetries: 0);

        var item = new FakeCleanupItem(505, 0x500, ctx);
        coordinator.Enqueue(item);

        // Attempt 1: GPU finish fails -> must NOT release native objects or delete GL textures.
        var first = coordinator.DrainCurrentContext();
        Assert.Equal(GlCleanupOutcome.Retryable, first);
        Assert.Equal(1, coordinator.PendingCount);
        Assert.False(item.IsNativeReleased);
        Assert.False(item.IsGlDeleted);
        Assert.Empty(deletedTextures);
        Assert.Single(errors);

        // Attempt 2: GPU finish succeeds -> releases native objects, then deletes GL textures.
        var second = coordinator.DrainCurrentContext();
        Assert.Equal(GlCleanupOutcome.Succeeded, second);
        Assert.Equal(0, coordinator.PendingCount);
        Assert.True(item.IsNativeReleased);
        Assert.True(item.IsGlDeleted);
        Assert.Equal([505], deletedTextures);
        Assert.Equal(["gpu-finish", "gl-delete:505"], timeline);
    }

    [Fact]
    public void InjectedPartialNativeFailure_AndGlDeleteFailure_RetryOnlyIncompleteSteps()
    {
        long currentCtx = 0x600;
        var deletedTextures = new List<int>();
        var errors = new List<string>();
        int glDeleteFailuresRemaining = 1;

        var ctx = new FakeGraphicsContext(_ => { });
        var coordinator = new AndroidGlCleanupCoordinator(
            () => currentCtx,
            () => { },
            ids =>
            {
                if (glDeleteFailuresRemaining > 0)
                {
                    glDeleteFailuresRemaining--;
                    throw new InvalidOperationException("Injected glDeleteTextures failure");
                }
                deletedTextures.AddRange(ids);
            },
            (msg, _) => errors.Add(msg),
            maxBackgroundRetries: 0);

        var item = new FakeCleanupItem(606, 0x600, ctx)
        {
            Step1FailCount = 1,
        };
        coordinator.Enqueue(item);

        // Attempt 1: step1 fails, step2 succeeds, glDelete fails -> item stays queued for retry.
        var first = coordinator.DrainCurrentContext();
        Assert.Equal(GlCleanupOutcome.Retryable, first);
        Assert.Equal(1, coordinator.PendingCount);
        Assert.Equal(1, item.Step1Attempts);
        Assert.Equal(1, item.Step2Attempts);
        Assert.False(item.IsNativeReleased);
        Assert.False(item.IsGlDeleted);
        Assert.Equal(2, errors.Count);

        // Attempt 2: only step1 runs (step2 is NOT repeated), and glDelete succeeds.
        var second = coordinator.DrainCurrentContext();
        Assert.Equal(GlCleanupOutcome.Succeeded, second);
        Assert.Equal(0, coordinator.PendingCount);
        Assert.Equal(2, item.Step1Attempts);
        Assert.Equal(1, item.Step2Attempts);
        Assert.True(item.IsNativeReleased);
        Assert.True(item.IsGlDeleted);
        Assert.Equal([606], deletedTextures);
    }

    [Fact]
    public void VisualSessionGate_RejectsDelayedCallbacksFromDetachedOrReplacedVisuals()
    {
        var gate = new AndroidVisualSessionGate<object>();
        var visual1 = new object();
        var visual2 = new object();

        int gen1 = gate.Attach(visual1);
        Assert.True(gate.IsCurrent(visual1, gen1));
        Assert.False(gate.IsCurrent(visual1, gen1 + 1));

        // Detach visual1 and reattach visual2 (reusing the same player).
        Assert.Same(visual1, gate.Detach());
        Assert.False(gate.IsCurrent(visual1, gen1));

        int gen2 = gate.Attach(visual2);
        Assert.True(gen2 > gen1);
        Assert.True(gate.IsCurrent(visual2, gen2));
        Assert.False(gate.IsCurrent(visual1, gen1));
        Assert.False(gate.IsCurrent(visual1, gen2));

        // Disposing player rejects callbacks from all visuals.
        Assert.Same(visual2, gate.DisposeAndDetach());
        Assert.False(gate.IsCurrent(visual2, gen2));
        Assert.Throws<ObjectDisposedException>(() => gate.Attach(new object()));
    }

    [Fact]
    public void EnsureCurrentThrowingObjectDisposed_TransitionsToContextDestroyedAndReleasesAllPendingForContext()
    {
        var ctx = new FakeGraphicsContext(_ => { })
        {
            EnsureCurrentException = new ObjectDisposedException("EglContext"),
        };
        var deletedTextures = new List<int>();
        var coordinator = new AndroidGlCleanupCoordinator(
            () => 0,
            () => { },
            ids => deletedTextures.AddRange(ids),
            maxBackgroundRetries: 0);

        var item1 = new FakeCleanupItem(701, 0x700, ctx);
        var item2 = new FakeCleanupItem(702, 0x700, ctx);
        coordinator.Enqueue(item1);
        coordinator.Enqueue(item2);

        var outcome = coordinator.TryDrainOnContext(0x700, ctx);

        Assert.Equal(GlCleanupOutcome.ContextDestroyed, outcome);
        Assert.Equal(0, coordinator.PendingCount);
        Assert.True(item1.IsNativeReleased);
        Assert.True(item2.IsNativeReleased);
        Assert.Empty(deletedTextures);
    }

    [Fact]
    public void RapidSourceSwitches_DrainAllQueuedTexturesInOrderOnceContextIsCurrent()
    {
        long currentCtx = 0;
        var deletedTextures = new List<int>();
        var ctx = new FakeGraphicsContext(bound => currentCtx = bound ? 0x800 : 0);
        var coordinator = new AndroidGlCleanupCoordinator(
            () => currentCtx,
            () => { },
            ids => deletedTextures.AddRange(ids),
            maxBackgroundRetries: 0);

        var items = new[]
        {
            new FakeCleanupItem(801, 0x800, ctx),
            new FakeCleanupItem(802, 0x800, ctx),
            new FakeCleanupItem(803, 0x800, ctx),
        };
        foreach (var item in items)
            Assert.Equal(GlCleanupOutcome.Retryable, coordinator.Enqueue(item).Outcome);

        Assert.Equal(3, coordinator.PendingCount);
        Assert.Equal(GlCleanupOutcome.Succeeded, coordinator.TryDrainOnContext(0x800, ctx));
        Assert.Equal(0, coordinator.PendingCount);
        Assert.Equal([801, 802, 803], deletedTextures);
        Assert.All(items, i => Assert.True(i.IsNativeReleased && i.IsGlDeleted));
    }

    [Fact]
    public async Task RetryLoop_StrictlyHonorsMaxBackgroundRetries_WhenGpuFinishKeepsFailing()
    {
        var ct = TestContext.Current.CancellationToken;
        long currentCtx = 0;
        int finishAttempts = 0;
        var ctx = new FakeGraphicsContext(bound => Volatile.Write(ref currentCtx, bound ? 0x900 : 0));

        var coordinator = new AndroidGlCleanupCoordinator(
            () => Volatile.Read(ref currentCtx),
            () =>
            {
                Interlocked.Increment(ref finishAttempts);
                throw new InvalidOperationException("Persistent glFinish failure");
            },
            _ => { },
            (_, _) => { },
            retryDelays: [TimeSpan.FromMilliseconds(5)],
            maxBackgroundRetries: 2,
            contextWatchInterval: TimeSpan.FromSeconds(10));

        var item = new FakeCleanupItem(901, 0x900, ctx);
        var (seq, _) = coordinator.Enqueue(item);

        // 1 initial background drain + at most 2 background retries = 3 total attempts.
        coordinator.DispatchBackgroundDrain(0x900, seq);
        await Task.Delay(150, ct);

        Assert.Equal(3, Volatile.Read(ref finishAttempts));
        Assert.Equal(1, coordinator.PendingCount);
        Assert.False(item.IsNativeReleased);
        Assert.False(item.IsGlDeleted);

        // Clean up the watcher by disposing the fake context.
        ctx.Dispose();
        coordinator.PruneDeadContexts();
    }

    [Fact]
    public async Task AfterRetriesExhausted_DisposalWatcherCleansUpWhenContextIsLaterDisposedWithoutNewRenders()
    {
        var ct = TestContext.Current.CancellationToken;
        long currentCtx = 0;
        var ctx = new FakeGraphicsContext(bound => Volatile.Write(ref currentCtx, bound ? 0xA00 : 0))
        {
            EnsureCurrentFailuresRemaining = 100,
        };

        var coordinator = new AndroidGlCleanupCoordinator(
            () => Volatile.Read(ref currentCtx),
            () => { },
            _ => { },
            (_, _) => { },
            retryDelays: [TimeSpan.FromMilliseconds(5)],
            maxBackgroundRetries: 2,
            contextWatchInterval: TimeSpan.FromMilliseconds(15));

        var item = new FakeCleanupItem(1001, 0xA00, ctx);
        var (seq, _) = coordinator.Enqueue(item);

        coordinator.DispatchBackgroundDrain(0xA00, seq);
        await Task.Delay(80, ct);

        // Active EnsureCurrent retries must have stopped at 1 initial + 2 retries = 3.
        Assert.Equal(3, ctx.EnsureCurrentCalls);
        Assert.Equal(1, coordinator.PendingCount);
        Assert.False(item.IsNativeReleased);

        // Now dispose the EGL context with NO further renders or enqueue calls.
        ctx.Dispose();

        for (int i = 0; i < 100 && coordinator.PendingCount > 0; i++)
            await Task.Delay(10, ct);

        Assert.Equal(0, coordinator.PendingCount);
        Assert.True(item.IsNativeReleased);
        Assert.True(item.IsGlDeleted);
        Assert.Equal(3, ctx.EnsureCurrentCalls);
    }

    [Fact]
    public async Task DestroyedContext_WithFailingNativeRelease_RetainsTaskAndRetriesUntilNativeReleaseSucceeds()
    {
        var ct = TestContext.Current.CancellationToken;
        var ctx = new FakeGraphicsContext(_ => { })
        {
            IsLostValue = true,
        };
        var deletedTextures = new List<int>();
        var errors = new ConcurrentBag<string>();

        var coordinator = new AndroidGlCleanupCoordinator(
            () => 0,
            () => { },
            ids => deletedTextures.AddRange(ids),
            (msg, _) => errors.Add(msg),
            retryDelays: [TimeSpan.FromMilliseconds(10)],
            maxBackgroundRetries: 3);

        var item = new FakeCleanupItem(1101, 0xB00, ctx)
        {
            Step1FailCount = 1,
        };

        // Enqueue against an already-lost context when native release fails once.
        var (_, immediateOutcome) = coordinator.Enqueue(item);

        Assert.Equal(GlCleanupOutcome.Retryable, immediateOutcome);
        Assert.True(item.IsGlDeleted);
        Assert.Empty(deletedTextures);
        Assert.NotEmpty(errors);

        // Native-only retry loop completes the remaining native release step.
        for (int i = 0; i < 100 && coordinator.PendingCount > 0; i++)
            await Task.Delay(10, ct);

        Assert.Equal(0, coordinator.PendingCount);
        Assert.True(item.IsNativeReleased);
        Assert.Equal(2, item.Step1Attempts);
        Assert.Equal(1, item.Step2Attempts);
    }

    [Fact]
    public void AfterGlDeleteException_DoesNotCauseDuplicateGlDeleteTextures()
    {
        long currentCtx = 0xC00;
        var deletedTextures = new List<int>();
        var errors = new List<string>();
        var ctx = new FakeGraphicsContext(_ => { });

        var coordinator = new AndroidGlCleanupCoordinator(
            () => currentCtx,
            () => { },
            ids => deletedTextures.AddRange(ids),
            (msg, _) => errors.Add(msg),
            maxBackgroundRetries: 0);

        var item = new FakeCleanupItem(1201, 0xC00, ctx);
        coordinator.Enqueue(item);

        var outcome = coordinator.DrainCurrentContext(
            afterGlDelete: () => throw new InvalidOperationException("Simulated ResetContext failure"));

        Assert.Equal(GlCleanupOutcome.Succeeded, outcome);
        Assert.Equal(0, coordinator.PendingCount);
        Assert.True(item.IsNativeReleased);
        Assert.True(item.IsGlDeleted);
        Assert.Equal([1201], deletedTextures);
        Assert.Single(errors);

        // A subsequent drain must never delete texture ID 1201 a second time.
        Assert.Equal(GlCleanupOutcome.Succeeded, coordinator.DrainCurrentContext());
        Assert.Equal([1201], deletedTextures);
    }

    [Fact]
    public void DefaultLogger_EmitsTraceErrorInBothDebugAndReleaseBuilds()
    {
        var messages = new ConcurrentBag<string>();
        using var listener = new CapturingTraceListener(messages);
        Trace.Listeners.Add(listener);
        try
        {
            var coordinator = new AndroidGlCleanupCoordinator(
                () => 0,
                () => { },
                _ => { },
                logError: null,
                maxBackgroundRetries: 0);

            coordinator.ReportError("Release visibility check", new InvalidOperationException("boom"));
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }

        Assert.Contains(messages, m => m.Contains("Release visibility check", StringComparison.Ordinal) && m.Contains("boom", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EnqueueItemWithGlAlreadyDeleted_RoutesDirectlyToNativeOnlyRetryWithoutNeedingEglContext()
    {
        var ct = TestContext.Current.CancellationToken;
        var ctx = new FakeGraphicsContext(_ => { });
        var deletedTextures = new List<int>();
        var coordinator = new AndroidGlCleanupCoordinator(
            () => 0,
            () => { },
            ids => deletedTextures.AddRange(ids),
            (_, _) => { },
            retryDelays: [TimeSpan.FromMilliseconds(10)],
            maxBackgroundRetries: 3);

        var item = new FakeCleanupItem(1301, 0xD00, ctx)
        {
            Step1FailCount = 1,
        };
        item.MarkGlDeleted(); // Simulates inline GL delete succeeded while a native release step failed.

        var (_, outcome) = coordinator.Enqueue(item);
        Assert.Equal(GlCleanupOutcome.Retryable, outcome);
        Assert.False(coordinator.HasPendingForContext(0xD00));

        for (int i = 0; i < 100 && coordinator.PendingCount > 0; i++)
            await Task.Delay(10, ct);

        Assert.Equal(0, coordinator.PendingCount);
        Assert.True(item.IsNativeReleased);
        Assert.Empty(deletedTextures);
        Assert.Equal(0, ctx.EnsureCurrentCalls);
    }

    [Fact]
    public async Task BackgroundRetryLoop_WhenGlDeletesButNativeFails_StartsNativeOnlyRetryInsteadOfStrandingItem()
    {
        var ct = TestContext.Current.CancellationToken;
        long currentCtx = 0;
        var deletedTextures = new ConcurrentBag<int>();
        var ctx = new FakeGraphicsContext(bound => Volatile.Write(ref currentCtx, bound ? 0xE00 : 0))
        {
            EnsureCurrentFailuresRemaining = 1,
        };

        var coordinator = new AndroidGlCleanupCoordinator(
            () => Volatile.Read(ref currentCtx),
            () => { },
            ids => { foreach (var id in ids) deletedTextures.Add(id); },
            (_, _) => { },
            retryDelays: [TimeSpan.FromMilliseconds(10)],
            maxBackgroundRetries: 3);

        var item = new FakeCleanupItem(1401, 0xE00, ctx)
        {
            Step1FailCount = 1,
        };
        var (seq, _) = coordinator.Enqueue(item);

        // Initial background drain fails EnsureCurrent; retry #1 binds EGL, deletes GL texture,
        // fails native step1 once, and must hand off to native-only retry loop without stranding.
        coordinator.DispatchBackgroundDrain(0xE00, seq);

        for (int i = 0; i < 150 && coordinator.PendingCount > 0; i++)
            await Task.Delay(10, ct);

        Assert.Equal(0, coordinator.PendingCount);
        Assert.True(item.IsNativeReleased);
        Assert.True(item.IsGlDeleted);
        Assert.Single(deletedTextures, 1401);
    }

    [Fact]
    public async Task DisposalWatcher_SurvivesTransientIsLostExceptionAndCleansUpOnceContextIsDisposed()
    {
        var ct = TestContext.Current.CancellationToken;
        var ctx = new FakeGraphicsContext(_ => { })
        {
            EnsureCurrentFailuresRemaining = 100,
        };

        var coordinator = new AndroidGlCleanupCoordinator(
            () => 0,
            () => { },
            _ => { },
            (_, _) => { },
            retryDelays: [TimeSpan.FromMilliseconds(5)],
            maxBackgroundRetries: 1,
            contextWatchInterval: TimeSpan.FromMilliseconds(15));

        var item = new FakeCleanupItem(1501, 0xF00, ctx);
        var (seq, _) = coordinator.Enqueue(item);

        coordinator.DispatchBackgroundDrain(0xF00, seq);
        await Task.Delay(50, ct);

        // Inject a transient non-ObjectDisposedException while the disposal watcher is active.
        ctx.IsLostException = new InvalidOperationException("Transient probe error");
        await Task.Delay(45, ct);
        Assert.Equal(1, coordinator.PendingCount);
        Assert.False(item.IsNativeReleased);

        // Now dispose the context; watcher must still be alive and clean up the item.
        ctx.Dispose();

        for (int i = 0; i < 100 && coordinator.PendingCount > 0; i++)
            await Task.Delay(10, ct);

        Assert.Equal(0, coordinator.PendingCount);
        Assert.True(item.IsNativeReleased);
        Assert.True(item.IsGlDeleted);
    }

    private sealed class CapturingTraceListener(ConcurrentBag<string> messages) : TraceListener
    {
        public override void Write(string? message)
        {
            if (message is not null)
                messages.Add(message);
        }

        public override void WriteLine(string? message)
        {
            if (message is not null)
                messages.Add(message);
        }
    }
}
