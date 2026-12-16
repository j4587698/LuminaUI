using System.ComponentModel;
using Avalonia.Media.Imaging;

namespace LuminaUI.Video;

public enum VideoPlaybackState { Empty, Opening, Playing, Paused, Stopped, Ended, Failed }

public enum VideoErrorCode
{
    Unknown,
    BackendUnavailable,
    InvalidSource,
    SourceNotFound,
    NetworkOrLoadFailed,
    UnsupportedFormat,
    DecodeFailed,
    RenderFailed,
}

/// <summary>All members and notifications are confined to the Avalonia UI thread.</summary>
public interface IVideoPlayer : INotifyPropertyChanged, IDisposable
{
    Uri? Source { get; set; }
    VideoPlaybackState State { get; }
    TimeSpan Position { get; }
    TimeSpan? Duration { get; }
    double BufferingProgress { get; }
    double Volume { get; set; }
    bool IsMuted { get; set; }
    double PlaybackRate { get => 1.0; set { } }
    bool IsLooping { get => false; set { } }
    Bitmap? Frame { get; }
    string? RenderingMode => null;
    bool CanPause => true;
    /// <summary>Whether Opening represents active playback that may be paused.</summary>
    bool CanPauseWhileOpening => false;
    bool CanSeek => true;
    event EventHandler? FrameChanged;
    event EventHandler? Opened;
    event EventHandler? Ended;
    event EventHandler<VideoErrorEventArgs>? Error;
    void Play();
    void Pause();
    void Stop();
    void Seek(TimeSpan position);
}

public sealed class VideoErrorEventArgs(
    string message,
    Exception? exception = null,
    VideoErrorCode code = VideoErrorCode.Unknown) : EventArgs
{
    public string Message { get; } = message;
    public Exception? Exception { get; } = exception;
    public VideoErrorCode Code { get; } = code;
}
