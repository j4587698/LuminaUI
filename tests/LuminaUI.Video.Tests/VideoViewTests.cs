using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LuminaUI.Video;
using Xunit;

namespace LuminaUI.Video.Tests;

public class VideoViewTests
{
    [AvaloniaFact]
    public void ReplacingAndDetachingViewDisposesItsPlayers()
    {
        var first = new FakePlayer();
        var second = new FakePlayer();
        var view = new VideoView { Player = first };
        var window = new Window { Content = view };
        window.Show();
        view.Player = second;
        Assert.True(first.Disposed);
        window.Content = null;
        Assert.True(second.Disposed);
        Assert.Null(view.Player);
        window.Close();
    }

    [AvaloniaFact]
    public void VisualBackendFollowsStretchAndIsRemovedBeforeDisposal()
    {
        var first = new FakeVisualPlayer();
        var second = new FakeVisualPlayer();
        var view = new VideoView { Player = first, Stretch = Stretch.UniformToFill };
        var window = new Window { Content = view };
        window.Show();
        Assert.Same(first.Visual, view.Child);
        Assert.Equal(Stretch.UniformToFill, first.Stretch);
        view.Stretch = Stretch.Fill;
        Assert.Equal(Stretch.Fill, first.Stretch);
        view.Player = second;
        Assert.True(first.Disposed);
        Assert.Null(first.Visual.Parent);
        Assert.Same(second.Visual, view.Child);
        window.Content = null;
        Assert.True(second.Disposed);
        Assert.Null(second.Visual.Parent);
        window.Close();
    }

    [AvaloniaFact]
    public void AutoDisposeDisabledKeepsPlayerAliveAcrossDetachAndReattach()
    {
        var player = new FakeVisualPlayer();
        var view = new VideoView { AutoDisposePlayer = false, Player = player };
        var window = new Window { Content = view };
        window.Show();
        Assert.Same(player.Visual, view.Child);
        Assert.Equal(1, player.CreateCount);
        Assert.Equal(0, player.DetachCount);

        window.Content = null;
        Assert.False(player.Disposed);
        Assert.Same(player, view.Player);
        Assert.Null(view.Child);
        Assert.Equal(1, player.DetachCount);

        window.Content = view;
        Assert.False(player.Disposed);
        Assert.Same(player.Visual, view.Child);
        Assert.Equal(2, player.CreateCount);

        window.Close();
        Assert.False(player.Disposed);
        player.Dispose();
    }

    private class FakePlayer : IVideoPlayer
    {
        public bool Disposed { get; private set; }
        public Uri? Source { get; set; }
        public VideoPlaybackState State => VideoPlaybackState.Empty;
        public TimeSpan Position => TimeSpan.Zero;
        public TimeSpan? Duration => null;
        public double BufferingProgress => 0;
        public double Volume { get; set; }
        public bool IsMuted { get; set; }
        public Bitmap? Frame => null;
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
        public event EventHandler? FrameChanged { add { } remove { } }
        public event EventHandler? Opened { add { } remove { } }
        public event EventHandler? Ended { add { } remove { } }
        public event EventHandler<VideoErrorEventArgs>? Error { add { } remove { } }
        public void Play() { }
        public void Pause() { }
        public void Stop() { }
        public void Seek(TimeSpan position) { }
        public void Dispose() => Disposed = true;
    }

    private sealed class FakeVisualPlayer : FakePlayer, IVisualVideoPlayer
    {
        public Control Visual { get; } = new Border();
        public Stretch Stretch { get; private set; }
        public int CreateCount { get; private set; }
        public int DetachCount { get; private set; }
        public Control CreateVideoVisual() { CreateCount++; return Visual; }
        public void SetVideoStretch(Stretch stretch) => Stretch = stretch;
        public void DetachVideoVisual() => DetachCount++;
    }
}
