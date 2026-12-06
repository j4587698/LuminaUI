using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace LuminaUI.Video;

/// <summary>Owns its player and disposes it when replaced or detached from the visual tree.</summary>
public sealed class VideoView : Decorator
{
    public VideoView() => ClipToBounds = true;

    public static readonly StyledProperty<IVideoPlayer?> PlayerProperty =
        AvaloniaProperty.Register<VideoView, IVideoPlayer?>(nameof(Player));

    public static readonly StyledProperty<Stretch> StretchProperty =
        AvaloniaProperty.Register<VideoView, Stretch>(nameof(Stretch), Stretch.Uniform);

    public IVideoPlayer? Player { get => GetValue(PlayerProperty); set => SetValue(PlayerProperty, value); }
    public Stretch Stretch { get => GetValue(StretchProperty); set => SetValue(StretchProperty, value); }

    static VideoView()
    {
        AffectsRender<VideoView>(PlayerProperty, StretchProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PlayerProperty)
        {
            if (change.OldValue is IVideoPlayer old)
            {
                old.FrameChanged -= OnFrameChanged;
                (old as ICompositionVideoPlayer)?.DetachVideoSurface();
                Child = null;
                old.Dispose();
            }
            if (change.NewValue is IVideoPlayer current && this.IsAttachedToVisualTree())
            {
                current.FrameChanged += OnFrameChanged;
                AttachSurface(current);
            }
        }
        else if (change.Property == BoundsProperty || change.Property == StretchProperty)
        {
            (Player as ICompositionVideoPlayer)?.UpdateVideoSurfaceLayout(Bounds.Size, Stretch);
            (Player as IVisualVideoPlayer)?.SetVideoStretch(Stretch);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Player is not null)
        {
            Player.FrameChanged += OnFrameChanged;
            AttachSurface(Player);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Player = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnFrameChanged(object? sender, EventArgs e) => InvalidateVisual();

    private void AttachSurface(IVideoPlayer player)
    {
        if (player is IVisualVideoPlayer visual)
        {
            Child = visual.CreateVideoVisual();
            visual.SetVideoStretch(Stretch);
        }
        if (player is not ICompositionVideoPlayer composition) return;
        composition.AttachVideoSurface(this);
        composition.UpdateVideoSurfaceLayout(Bounds.Size, Stretch);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Player?.Frame is not { } frame || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var source = new Rect(frame.Size);
        var scale = Stretch.CalculateSize(Bounds.Size, frame.Size);
        var destination = new Rect((Bounds.Width - scale.Width) / 2, (Bounds.Height - scale.Height) / 2, scale.Width, scale.Height);
        using (context.PushClip(new Rect(Bounds.Size)))
            context.DrawImage(frame, source, destination);
    }
}
