using Avalonia.Media.Imaging;

namespace MediaIsland.Services.Media;

public enum MediaPlaybackState
{
    Unknown,
    Closed,
    Opened,
    Changing,
    Stopped,
    Playing,
    Paused
}

public enum MediaInfoChangeKind
{
    CurrentSession,
    MediaProperties,
    Playback,
    Timeline
}

public sealed record MediaPlaybackInfo(
    MediaPlaybackState PlaybackState,
    double? PlaybackRate = null);

public sealed record MediaThumbnail(
    Func<bool, CancellationToken, Task<Bitmap?>> LoadBitmapAsync);

/// <summary>
/// 本机提供程序的时间轴观测。位置的更新时间独立于播放状态的变化。
/// 不经过 MediaLink 传输，外部媒体继续使用其已换算的位置。
/// </summary>
public readonly record struct MediaTimelineTiming(
    DateTimeOffset PositionUpdatedAt,
    TimeSpan StartPosition,
    bool IsSingleTrackRepeat,
    long SessionInstanceId);

public sealed record MediaSessionSnapshot(
    string SourceApp,
    string? Title,
    string? Artist,
    string? AlbumTitle,
    TimeSpan Position,
    TimeSpan Duration,
    MediaPlaybackInfo PlaybackInfo,
    MediaThumbnail? Thumbnail)
{
    public MediaTimelineTiming? TimelineTiming { get; init; }
}

public sealed record MediaInfo(
    string SourceApp,
    string? Title,
    string? Artist,
    string? AlbumTitle,
    TimeSpan Position,
    TimeSpan Duration,
    MediaPlaybackInfo PlaybackInfo,
    Bitmap? Thumbnail,
    MediaThumbnail? ThumbnailSource)
{
    public MediaTimelineTiming? TimelineTiming { get; init; }
}

public sealed class MediaInfoChangedEventArgs(MediaInfo? mediaInfo, MediaInfoChangeKind changeKind) : EventArgs
{
    public MediaInfo? MediaInfo { get; } = mediaInfo;

    public MediaInfoChangeKind ChangeKind { get; } = changeKind;
}
