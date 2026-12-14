using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace LuminaUI.Video;

/// <summary>
/// Displays an <see cref="IVideoPlayer"/>. By default (<see cref="AutoDisposePlayer"/> = <see langword="true"/>),
/// the view owns its player and disposes it when replaced or detached from the visual tree.
/// Set <see cref="AutoDisposePlayer"/> to <see langword="false"/> to keep the player alive across visual detaches (e.g., tab switching or reparenting).
/// </summary>
public sealed class VideoView : Decorator
{
    private bool surfaceAttached;

    public VideoView() => ClipToBounds = true;

    public static readonly StyledProperty<IVideoPlayer?> PlayerProperty =
        AvaloniaProperty.Register<VideoView, IVideoPlayer?>(nameof(Player));

    public static readonly StyledProperty<Stretch> StretchProperty =
        AvaloniaProperty.Register<VideoView, Stretch>(nameof(Stretch), Stretch.Uniform);

    public static readonly StyledProperty<bool> AutoDisposePlayerProperty =
        AvaloniaProperty.Register<VideoView, bool>(nameof(AutoDisposePlayer), true);

    public IVideoPlayer? Player { get => GetValue(PlayerProperty); set => SetValue(PlayerProperty, value); }
    public Stretch Stretch { get => GetValue(StretchProperty); set => SetValue(StretchProperty, value); }
    public bool AutoDisposePlayer { get => GetValue(AutoDisposePlayerProperty); set => SetValue(AutoDisposePlayerProperty, value); }

    static VideoView()
    {
        AffectsRender<VideoView>(PlayerProperty, StretchProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PlayerProperty)
        {
            Exception? disposeError = null;
            if (change.OldValue is IVideoPlayer old)
            {
                DetachSurface(old);
                if (AutoDisposePlayer)
                {
                    try { old.Dispose(); }
                    catch (Exception ex) { disposeError = ex; }
                }
            }
            if (change.NewValue is IVideoPlayer current && this.IsAttachedToVisualTree())
            {
                AttachSurface(current);
            }
            if (disposeError is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(disposeError).Throw();
        }
        else if (change.Property == BoundsProperty || change.Property == StretchProperty)
        {
            if (surfaceAttached)
            {
                (Player as ICompositionVideoPlayer)?.UpdateVideoSurfaceLayout(Bounds.Size, Stretch);
                (Player as IVisualVideoPlayer)?.SetVideoStretch(Stretch);
            }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Player is not null)
            AttachSurface(Player);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (AutoDisposePlayer)
        {
            SetCurrentValue(PlayerProperty, null);
        }
        else if (Player is { } current)
        {
            DetachSurface(current);
        }
        base.OnDetachedFromVisualTree(e);
    }

    private void OnFrameChanged(object? sender, EventArgs e) => InvalidateVisual();

    private void AttachSurface(IVideoPlayer player)
    {
        if (surfaceAttached) return;
        bool visualAttached = false;
        bool compositionAttached = false;
        try
        {
            if (player is IVisualVideoPlayer visual)
            {
                Child = visual.CreateVideoVisual();
                visualAttached = true;
                visual.SetVideoStretch(Stretch);
            }
            if (player is ICompositionVideoPlayer composition)
            {
                composition.AttachVideoSurface(this);
                compositionAttached = true;
                composition.UpdateVideoSurfaceLayout(Bounds.Size, Stretch);
            }
            player.FrameChanged += OnFrameChanged;
            surfaceAttached = true;
        }
        catch
        {
            if (compositionAttached)
                (player as ICompositionVideoPlayer)?.DetachVideoSurface();
            if (visualAttached)
            {
                Child = null;
                (player as IVisualVideoPlayer)?.DetachVideoVisual();
            }
            throw;
        }
    }

    private void DetachSurface(IVideoPlayer player)
    {
        if (!surfaceAttached) return;
        surfaceAttached = false;
        player.FrameChanged -= OnFrameChanged;
        (player as ICompositionVideoPlayer)?.DetachVideoSurface();
        Child = null;
        (player as IVisualVideoPlayer)?.DetachVideoVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        // Fill transparent hit-test surface so clicks/double-clicks work across GPU backends and letterbox regions.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Player?.Frame is not { } frame) return;
        var source = new Rect(frame.Size);
        var scale = Stretch.CalculateSize(Bounds.Size, frame.Size);
        var destination = new Rect((Bounds.Width - scale.Width) / 2, (Bounds.Height - scale.Height) / 2, scale.Width, scale.Height);
        context.DrawImage(frame, source, destination);
    }
}
