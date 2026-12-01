using MediaIsland.Services.Media.Platform;

namespace MediaIsland.Services.Media.Playback;

/// <summary>
/// 播放控制的插件级入口：把「解析平台控制器 → 检查能力 → 执行 → 归类结果」收在一处。
/// 平台差异只体现在 <see cref="IMediaPlatformProvider.PlaybackController"/> 的实现上，
/// 新增平台（如 Linux MPRIS）只需提供自己的 <see cref="IMediaPlaybackController"/>，
/// 行动与规则侧不需要任何改动。
/// </summary>
public interface IMediaPlaybackControl
{
    /// <summary>当前平台支持的命令集合；没有控制器时为 <see cref="MediaPlaybackCapabilities.None"/>。</summary>
    MediaPlaybackCapabilities Capabilities { get; }

    /// <summary>执行一条播放命令。任何失败都以结果状态返回，不抛异常（取消除外）。</summary>
    Task<MediaPlaybackCommandResult> ExecuteAsync(
        MediaPlaybackCommand command,
        CancellationToken cancellationToken = default);

    /// <summary>按当前播放状态在播放/暂停之间切换。</summary>
    Task<MediaPlaybackCommandResult> TogglePlayPauseAsync(CancellationToken cancellationToken = default);
}
