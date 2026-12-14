using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Playback;

namespace LuminaUI.Video.Windows;

// Ping-pong double-buffered shared D3D11 textures allow the player to prepare the next frame
// while the Avalonia compositor is still presenting the previous one, without unbounded queueing.
internal sealed class GpuVideoSurface(
    Visual host,
    Func<long, (ID3D11Device Device, ID3D11DeviceContext Context)?> acquireDeviceForLuid,
    Action ready,
    Action retryFrame,
    Action frameCompleted,
    Action<Exception> failed)
{
    private const string HandleType = KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureGlobalSharedHandle;
    private const int SlotCount = 2;

    private sealed class SharedSlot(ID3D11Texture2D shared, IDXGIKeyedMutex mutex, ICompositionImportedGpuImage imported)
    {
        public ID3D11Texture2D Shared { get; } = shared;
        public IDXGIKeyedMutex Mutex { get; } = mutex;
        public ICompositionImportedGpuImage Imported { get; } = imported;
        public Task InFlight { get; set; } = Task.CompletedTask;
        public bool Busy { get; set; }

        public async Task DisposeAsync()
        {
            try { await InFlight; }
            catch { }

            try { await Imported.DisposeAsync(); }
            finally
            {
                Mutex.Dispose();
                Shared.Dispose();
            }
        }
    }

    private ID3D11Device? device;
    private ID3D11DeviceContext? context;
    private Compositor? compositor;
    private ICompositionGpuInterop? interop;
    private CompositionSurfaceVisual? visual;
    private CompositionDrawingSurface? drawing;
    private ID3D11Texture2D? target;
    private IDirect3DSurface? surface;
    private readonly SharedSlot?[] slots = new SharedSlot?[SlotCount];
    private Task initOperation = Task.CompletedTask;
    private Task lifecycleOperation = Task.CompletedTask;
    private Size layout;
    private Stretch stretch = Stretch.Uniform;
    private uint width, height;
    private int generation;
    private int nextSlotIndex;
    private bool reallocating, resetPending, closed;

    public bool IsReady { get; private set; }
    public bool CanSubmit => IsReady && !closed && !reallocating && !resetPending && (target is null || HasIdleSlot());

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11SurfaceFromDXGISurface(IntPtr source, out IntPtr surface);

    private static unsafe int AcquireKeyedMutexSync(nint native, ulong key, uint milliseconds)
    {
        var vtable = *(nint**)native;
        return ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)vtable[8])(native, key, milliseconds);
    }

    private static unsafe int ReleaseKeyedMutexSync(nint native, ulong key)
    {
        var vtable = *(nint**)native;
        return ((delegate* unmanaged[Stdcall]<nint, ulong, int>)vtable[9])(native, key);
    }

    public void Initialize()
    {
        initOperation = InitializeCoreAsync();
    }

    private async Task InitializeCoreAsync()
    {
        try
        {
            var composition = ElementComposition.GetElementVisual(host)
                ?? throw new NotSupportedException("The video control has no composition visual.");
            var targetCompositor = composition.Compositor;
            var candidate = await targetCompositor.TryGetCompositionGpuInterop()
                ?? throw new NotSupportedException("The renderer does not support GPU interop.");
            if (closed) return;
            if (!candidate.SupportedImageHandleTypes.Contains(HandleType) ||
                !candidate.GetSynchronizationCapabilities(HandleType).HasFlag(CompositionGpuImportedImageSynchronizationCapabilities.KeyedMutex))
                throw new NotSupportedException("The renderer does not support D3D11 keyed-mutex shared textures.");
            if (candidate.DeviceLuid is not { Length: 8 } luid)
                throw new NotSupportedException("The compositor did not identify its graphics adapter.");

            var targetLuid = BitConverter.ToInt64(luid, 0);
            var matched = acquireDeviceForLuid(targetLuid)
                ?? throw new NotSupportedException("The player could not create a D3D11 device on the compositor's graphics adapter.");
            if (closed) return;

            device = matched.Device;
            context = matched.Context;
            compositor = targetCompositor;
            interop = candidate;
            visual = targetCompositor.CreateSurfaceVisual();
            ElementComposition.SetElementChildVisual(host, visual);
            IsReady = true;
            ready();
        }
        catch (Exception ex)
        {
            if (!closed) failed(ex);
        }
    }

    public void SetLayout(Size size, Stretch value)
    {
        layout = size;
        stretch = value;
        Resize();
    }

    private void Resize()
    {
        if (visual is null || width == 0 || height == 0) return;
        var size = stretch.CalculateSize(layout, new Size(width, height));
        visual.Size = new((float)size.Width, (float)size.Height);
        visual.Scale = new(1, -1, 1);
        visual.Offset = new((float)((layout.Width - size.Width) / 2),
            (float)((layout.Height - size.Height) / 2 + size.Height), 0);
    }

    public void Submit(MediaPlayer player, uint newWidth, uint newHeight)
    {
        if (!CanSubmit || newWidth == 0 || newHeight == 0) return;
        var current = generation;
        if (target is null || width != newWidth || height != newHeight)
        {
            reallocating = true;
            EnqueueLifecycle(() => ReallocateAndSubmitAsync(player, newWidth, newHeight, current));
            return;
        }

        try
        {
            SubmitIntoAvailableSlot(player, current);
        }
        catch (Exception ex)
        {
            if (!closed && current == generation)
            {
                IsReady = false;
                failed(ex);
                if (!closed)
                    EnqueueLifecycle(CleanupCoreAsync);
            }
        }
    }

    private async Task ReallocateAndSubmitAsync(MediaPlayer player, uint newWidth, uint newHeight, int current)
    {
        bool shouldNotifyRetry = false;
        reallocating = true;
        try
        {
            await ReleaseFramesAsync();
            if (closed || current != generation)
            {
                resetPending = false;
                shouldNotifyRetry = !closed && IsReady;
                return;
            }

            width = newWidth;
            height = newHeight;
            var desc = new Texture2DDescription
            {
                Width = width, Height = height, MipLevels = 1, ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
            };
            target = device!.CreateTexture2D(desc);
            using (var dxgi = target.QueryInterface<IDXGISurface>())
            {
                Marshal.ThrowExceptionForHR(CreateDirect3D11SurfaceFromDXGISurface(dxgi.NativePointer, out var ptr));
                try { surface = WinRT.MarshalInterface<IDirect3DSurface>.FromAbi(ptr); }
                finally { Marshal.Release(ptr); }
            }

            desc.MiscFlags = ResourceOptionFlags.SharedKeyedMutex;
            var imageProps = new PlatformGraphicsExternalImageProperties
            {
                Width = checked((int)width),
                Height = checked((int)height),
                Format = PlatformGraphicsExternalImageFormat.B8G8R8A8UNorm
            };

            var importTasks = new Task[SlotCount];
            for (int i = 0; i < SlotCount; i++)
            {
                var shared = device.CreateTexture2D(desc);
                IDXGIKeyedMutex? mutex = null;
                try
                {
                    mutex = shared.QueryInterface<IDXGIKeyedMutex>();
                    using var resource = shared.QueryInterface<IDXGIResource>();
                    var imported = interop!.ImportImage(new PlatformHandle(resource.SharedHandle, HandleType), imageProps);
                    slots[i] = new SharedSlot(shared, mutex, imported);
                    importTasks[i] = imported.ImportCompleted;
                }
                catch
                {
                    mutex?.Dispose();
                    shared.Dispose();
                    throw;
                }
            }

            await Task.WhenAll(importTasks);
            if (closed || current != generation)
            {
                await ReleaseFramesAsync();
                resetPending = false;
                shouldNotifyRetry = !closed && IsReady;
                return;
            }

            drawing = compositor!.CreateDrawingSurface();
            visual!.Surface = drawing;
            nextSlotIndex = 0;
            Resize();
            resetPending = false;
            reallocating = false;

            SubmitIntoAvailableSlot(player, current);
        }
        catch (Exception ex)
        {
            reallocating = true;
            if (!closed && current == generation)
            {
                IsReady = false;
                failed(ex);
            }
            try { await ReleaseFramesAsync(); }
            catch (Exception cleanupEx)
            {
                if (!closed) failed(cleanupEx);
                else System.Diagnostics.Trace.TraceError("GPU frame cleanup after reallocation failure failed: {0}", cleanupEx);
            }
        }
        finally
        {
            reallocating = false;
            if (closed) resetPending = false;
        }

        if (shouldNotifyRetry && !closed && !resetPending && IsReady)
            frameCompleted();
    }

    private void SubmitIntoAvailableSlot(MediaPlayer player, int current)
    {
        if (closed || current != generation || !IsReady || surface is null || target is null || drawing is null)
            return;

        SharedSlot? acquiredSlot = null;
        int acquiredIndex = -1;

        for (int attempt = 0; attempt < SlotCount; attempt++)
        {
            int idx = (nextSlotIndex + attempt) % SlotCount;
            var candidate = slots[idx];
            if (candidate is null || candidate.Busy) continue;

            var hr = AcquireKeyedMutexSync(candidate.Mutex.NativePointer, 0, 0);
            if (hr == 0)
            {
                acquiredSlot = candidate;
                acquiredIndex = idx;
                break;
            }
            if (hr != 0x102)
                throw new InvalidOperationException($"D3D11 AcquireSync failed: 0x{hr:X8}.");
        }

        if (acquiredSlot is null)
        {
            retryFrame();
            return;
        }

        var key = 0UL;
        Exception? innerError = null;
        try
        {
            player.CopyFrameToVideoSurface(surface);
            context!.CopyResource(acquiredSlot.Shared, target);
            context.Flush();
            key = 1;
        }
        catch (Exception ex)
        {
            innerError = ex;
            throw;
        }
        finally
        {
            var hr = ReleaseKeyedMutexSync(acquiredSlot.Mutex.NativePointer, key);
            if (hr != 0 && innerError is null)
                throw new InvalidOperationException($"D3D11 ReleaseSync failed: 0x{hr:X8}.");
        }

        acquiredSlot.Busy = true;
        nextSlotIndex = (acquiredIndex + 1) % SlotCount;
        var inFlight = HandOffSlotAsync(acquiredSlot, drawing, current);
        acquiredSlot.InFlight = inFlight.IsCompleted ? Task.CompletedTask : inFlight;
    }

    private async Task HandOffSlotAsync(SharedSlot slot, CompositionDrawingSurface targetDrawing, int current)
    {
        var completedNormally = false;
        try
        {
            await targetDrawing.UpdateWithKeyedMutexAsync(slot.Imported, 1, 0);
            completedNormally = true;
        }
        catch (Exception ex)
        {
            if (!closed && current == generation)
            {
                IsReady = false;
                failed(ex);
            }
        }
        finally
        {
            slot.Busy = false;
            // Clear InFlight before enqueuing cleanup so SharedSlot.DisposeAsync() can never await this task and self-deadlock.
            slot.InFlight = Task.CompletedTask;
            if (!closed && (resetPending || current != generation || !IsReady) && !AnySlotBusy() && !reallocating)
            {
                _ = EnqueueLifecycle(CleanupCoreAsync);
            }
        }

        if (completedNormally && !closed && !resetPending && current == generation && IsReady)
            frameCompleted();
    }

    private bool HasIdleSlot()
    {
        for (int i = 0; i < SlotCount; i++)
        {
            if (slots[i] is { Busy: false })
                return true;
        }
        return false;
    }

    private bool AnySlotBusy()
    {
        for (int i = 0; i < SlotCount; i++)
        {
            if (slots[i] is { Busy: true })
                return true;
        }
        return false;
    }

    public void Reset()
    {
        generation++;
        resetPending = true;
        if (visual is not null) visual.Surface = null;
        if (!closed && !reallocating && !AnySlotBusy())
            EnqueueLifecycle(CleanupCoreAsync);
    }

    public Task CloseAsync()
    {
        if (closed) return lifecycleOperation;
        closed = true;
        IsReady = false;
        resetPending = false;
        generation++;
        ElementComposition.SetElementChildVisual(host, null);
        if (visual is not null) visual.Surface = null;
        var pendingInit = initOperation;
        return EnqueueLifecycle(() => CloseAfterPendingAsync(pendingInit));
    }

    public void Close() => _ = CloseAsync();

    private Task EnqueueLifecycle(Func<Task> work)
    {
        var previous = lifecycleOperation;
        var next = RunAfterAsync(previous, work);
        lifecycleOperation = next;
        return next;
    }

    private static async Task RunAfterAsync(Task previous, Func<Task> work)
    {
        try { await previous; }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("Previous GPU lifecycle operation failed: {0}", ex); }
        await work();
    }

    private async Task CloseAfterPendingAsync(Task pendingInit)
    {
        try { await pendingInit; }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("GPU init during close failed: {0}", ex); }

        try { await ReleaseFramesAsync(); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("GPU frame release during close failed: {0}", ex); }
    }

    private async Task CleanupCoreAsync()
    {
        reallocating = true;
        try { await ReleaseFramesAsync(); }
        catch (Exception ex)
        {
            if (!closed) failed(ex);
            else System.Diagnostics.Trace.TraceError("GPU cleanup failed: {0}", ex);
        }
        finally
        {
            reallocating = false;
            resetPending = false;
        }

        if (!closed && IsReady)
            frameCompleted();
    }

    private async Task ReleaseFramesAsync()
    {
        if (visual is not null) visual.Surface = null;
        var oldDrawing = drawing;
        drawing = null;
        var oldSurface = surface;
        surface = null;
        var oldTarget = target;
        target = null;
        width = height = 0;

        var oldSlots = new SharedSlot?[SlotCount];
        for (int i = 0; i < SlotCount; i++)
        {
            oldSlots[i] = slots[i];
            slots[i] = null;
        }

        try
        {
            for (int i = 0; i < SlotCount; i++)
            {
                if (oldSlots[i] is { } slot)
                    await slot.DisposeAsync();
            }
        }
        finally
        {
            oldDrawing?.Dispose();
            oldSurface?.Dispose();
            oldTarget?.Dispose();
        }
    }
}
