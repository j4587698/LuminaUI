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

// A single in-flight update owns the imported texture until the compositor has released it.
internal sealed class GpuVideoSurface(Visual host, ID3D11Device device, ID3D11DeviceContext context,
    Action ready, Action retryFrame, Action<Exception> failed)
{
    private const string HandleType = KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureGlobalSharedHandle;
    private ICompositionGpuInterop? interop;
    private CompositionSurfaceVisual? visual;
    private CompositionDrawingSurface? drawing;
    private ICompositionImportedGpuImage? imported;
    private ID3D11Texture2D? target, shared;
    private IDXGIKeyedMutex? mutex;
    private IDirect3DSurface? surface;
    private Size layout;
    private Stretch stretch = Stretch.Uniform;
    private uint width, height;
    private int generation;
    private bool busy, closed;
    public bool IsReady { get; private set; }
    public bool CanSubmit => IsReady && !busy && !closed;

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11SurfaceFromDXGISurface(IntPtr source, out IntPtr surface);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int MutexMethod(IntPtr self, ulong key, uint milliseconds);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReleaseMethod(IntPtr self, ulong key);

    public async void Initialize()
    {
        try
        {
            var composition = ElementComposition.GetElementVisual(host)
                ?? throw new NotSupportedException("The video control has no composition visual.");
            var candidate = await composition.Compositor.TryGetCompositionGpuInterop()
                ?? throw new NotSupportedException("The renderer does not support GPU interop.");
            if (closed) return;
            if (!candidate.SupportedImageHandleTypes.Contains(HandleType) ||
                !candidate.GetSynchronizationCapabilities(HandleType).HasFlag(CompositionGpuImportedImageSynchronizationCapabilities.KeyedMutex))
                throw new NotSupportedException("The renderer does not support D3D11 keyed-mutex shared textures.");
            using (var dxgiDevice = device.QueryInterface<IDXGIDevice>())
            {
                dxgiDevice.GetAdapter(out var adapter).CheckError();
                using (adapter)
                {
                    if (candidate.DeviceLuid is not { Length: 8 } luid)
                        throw new NotSupportedException("The compositor did not identify its graphics adapter.");
                    if (BitConverter.ToInt64(luid, 0) != adapter.Description.Luid)
                        throw new NotSupportedException("The player and compositor use different graphics adapters.");
                }
            }
            interop = candidate;
            visual = composition.Compositor.CreateSurfaceVisual();
            ElementComposition.SetElementChildVisual(host, visual);
            IsReady = true;
            ready();
        }
        catch (Exception ex) { if (!closed) failed(ex); }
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

    public async void Submit(MediaPlayer player, uint newWidth, uint newHeight)
    {
        if (!CanSubmit || newWidth == 0 || newHeight == 0) return;
        busy = true;
        var current = generation;
        try
        {
            if (target is null || width != newWidth || height != newHeight)
            {
                await ReleaseFrames();
                if (closed || current != generation) return;
                width = newWidth;
                height = newHeight;
                var desc = new Texture2DDescription
                {
                    Width = width, Height = height, MipLevels = 1, ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
                };
                target = device.CreateTexture2D(desc);
                using (var dxgi = target.QueryInterface<IDXGISurface>())
                {
                    Marshal.ThrowExceptionForHR(CreateDirect3D11SurfaceFromDXGISurface(dxgi.NativePointer, out var ptr));
                    try { surface = WinRT.MarshalInterface<IDirect3DSurface>.FromAbi(ptr); }
                    finally { Marshal.Release(ptr); }
                }
                desc.MiscFlags = ResourceOptionFlags.SharedKeyedMutex;
                shared = device.CreateTexture2D(desc);
                mutex = shared.QueryInterface<IDXGIKeyedMutex>();
                using (var resource = shared.QueryInterface<IDXGIResource>())
                    imported = interop!.ImportImage(new PlatformHandle(resource.SharedHandle, HandleType),
                        new PlatformGraphicsExternalImageProperties
                        {
                            Width = checked((int)width), Height = checked((int)height),
                            Format = PlatformGraphicsExternalImageFormat.B8G8R8A8UNorm
                        });
                await imported.ImportCompleted;
                if (closed || current != generation) return;
                drawing = ElementComposition.GetElementVisual(host)!.Compositor.CreateDrawingSurface();
                visual!.Surface = drawing;
                Resize();
            }
            var native = mutex!.NativePointer;
            var table = Marshal.ReadIntPtr(native);
            var acquire = Marshal.GetDelegateForFunctionPointer<MutexMethod>(Marshal.ReadIntPtr(table, 8 * IntPtr.Size));
            var release = Marshal.GetDelegateForFunctionPointer<ReleaseMethod>(Marshal.ReadIntPtr(table, 9 * IntPtr.Size));
            var result = acquire(native, 0, 0);
            if (result == 0x102) { retryFrame(); return; }
            if (result != 0) throw new InvalidOperationException($"D3D11 AcquireSync failed: 0x{result:X8}.");
            var key = 0UL;
            try
            {
                player.CopyFrameToVideoSurface(surface!);
                context.CopyResource(shared!, target!);
                context.Flush();
                key = 1;
            }
            finally
            {
                var hr = release(native, key);
                if (hr != 0) throw new InvalidOperationException($"D3D11 ReleaseSync failed: 0x{hr:X8}.");
            }
            await drawing!.UpdateWithKeyedMutexAsync(imported!, 1, 0);
        }
        catch (Exception ex) { if (!closed && current == generation) { IsReady = false; failed(ex); } }
        finally
        {
            if (closed || current != generation || !IsReady)
            {
                try { await ReleaseFrames(); }
                catch (Exception ex) { failed(ex); }
            }
            busy = false;
        }
    }

    public void Reset()
    {
        generation++;
        if (visual is not null) visual.Surface = null;
        if (!busy) Cleanup();
    }

    public void Close()
    {
        if (closed) return;
        closed = true;
        IsReady = false;
        ElementComposition.SetElementChildVisual(host, null);
        Reset();
    }

    private async void Cleanup()
    {
        busy = true;
        try { await ReleaseFrames(); }
        catch (Exception ex) { failed(ex); }
        finally { busy = false; }
    }

    private async Task ReleaseFrames()
    {
        if (visual is not null) visual.Surface = null;
        drawing?.Dispose();
        drawing = null;
        try
        {
            if (imported is not null) await imported.DisposeAsync();
        }
        finally
        {
            imported = null;
            surface?.Dispose(); surface = null;
            mutex?.Dispose(); mutex = null;
            shared?.Dispose(); shared = null;
            target?.Dispose(); target = null;
            width = height = 0;
        }
    }
}
