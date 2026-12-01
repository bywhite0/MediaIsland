using MediaIsland.Services.Media.Platform;
using Microsoft.Extensions.Logging;

namespace MediaIsland.Services.Media.Playback;

/// <summary>
/// <see cref="IMediaPlaybackControl"/> 的默认实现。
/// 平台差异全部收敛在 <see cref="IMediaPlatformProvider.PlaybackController"/>：
/// 这里只负责解析控制器、按能力位拦截、把结果归类并写一条日志。
/// </summary>
public sealed class MediaPlaybackControl(
    MediaPlatformProviderResolver providerResolver,
    IMediaService mediaService,
    ILogger<MediaPlaybackControl> logger) : IMediaPlaybackControl
{
    private const string NoControllerMessage = "当前平台没有可用的播放控制器";

    public MediaPlaybackCapabilities Capabilities => ResolveController()?.Capabilities ?? MediaPlaybackCapabilities.None;

    public async Task<MediaPlaybackCommandResult> ExecuteAsync(
        MediaPlaybackCommand command,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var controller = ResolveController();
        if (controller is null)
        {
            return NotSupported(NoControllerMessage);
        }

        if (!controller.Capabilities.HasFlag(ToCapability(command)))
        {
            return NotSupported($"当前播放器不支持{Describe(command)}");
        }

        MediaPlaybackCommandResult result;
        try
        {
            result = await controller.ExecuteAsync(command, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // 行动被中断属于正常流程，交给宿主处理，不吞掉。
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[媒体] 播放控制执行失败：{Command}", command);
            return new MediaPlaybackCommandResult(MediaPlaybackCommandStatus.Failed, ex.Message);
        }

        LogResult(command, result);
        return result;
    }

    public Task<MediaPlaybackCommandResult> TogglePlayPauseAsync(CancellationToken cancellationToken = default)
    {
        var state = mediaService.CurrentMediaInfo?.PlaybackInfo.PlaybackState;
        if (state is null)
        {
            return Task.FromResult(new MediaPlaybackCommandResult(
                MediaPlaybackCommandStatus.NoSession,
                "当前没有媒体会话"));
        }

        return ExecuteAsync(
            state == MediaPlaybackState.Playing ? MediaPlaybackCommand.Pause : MediaPlaybackCommand.Play,
            cancellationToken);
    }

    /// <summary>
    /// 解析平台控制器。宿主尚未选出提供程序时 <see cref="MediaPlatformProviderResolver.Resolve"/>
    /// 会抛 <see cref="InvalidOperationException"/>，这里一律当作「没有控制器」处理。
    /// </summary>
    private IMediaPlaybackController? ResolveController()
    {
        try
        {
            return providerResolver.Resolve().PlaybackController;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "[媒体] 解析播放控制器失败");
            return null;
        }
    }

    private void LogResult(MediaPlaybackCommand command, MediaPlaybackCommandResult result)
    {
        if (result.Status == MediaPlaybackCommandStatus.Succeeded)
        {
            logger.LogInformation("[媒体] 已执行播放控制：{Command}", command);
            return;
        }

        logger.LogWarning(
            "[媒体] 播放控制未生效：{Command}，理由：{Status}（{Message}）",
            command,
            result.Status,
            result.Message ?? "无");
    }

    private MediaPlaybackCommandResult NotSupported(string message)
    {
        logger.LogWarning("[媒体] 播放控制不可用：{Message}", message);
        return new MediaPlaybackCommandResult(MediaPlaybackCommandStatus.NotSupported, message);
    }

    private static MediaPlaybackCapabilities ToCapability(MediaPlaybackCommand command) => command switch
    {
        MediaPlaybackCommand.Play => MediaPlaybackCapabilities.Play,
        MediaPlaybackCommand.Pause => MediaPlaybackCapabilities.Pause,
        MediaPlaybackCommand.Next => MediaPlaybackCapabilities.Next,
        MediaPlaybackCommand.Previous => MediaPlaybackCapabilities.Previous,
        _ => MediaPlaybackCapabilities.None
    };

    private static string Describe(MediaPlaybackCommand command) => command switch
    {
        MediaPlaybackCommand.Play => "播放",
        MediaPlaybackCommand.Pause => "暂停",
        MediaPlaybackCommand.Next => "下一首",
        MediaPlaybackCommand.Previous => "上一首",
        _ => "该操作"
    };
}
