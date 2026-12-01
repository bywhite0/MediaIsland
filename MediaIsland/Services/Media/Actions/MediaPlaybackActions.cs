using ClassIsland.Core.Abstractions.Automation;
using ClassIsland.Core.Attributes;
using MediaIsland.Services.Media.Platform;
using MediaIsland.Services.Media.Playback;

namespace MediaIsland.Services.Media.Actions;

// 播放控制行动。平台差异由 IMediaPlaybackControl 收敛：
// 这里只把「行动」翻译成一条命令，失败由服务记日志，不抛异常——
// 抛出去会让宿主的行动组中断，后面的行动不再执行。
// 图标码位取自 ClassIsland 的 FluentSystemIcons 映射表（play/pause/next/previous_20_filled）。

[ActionInfo("mediaisland.playback.play", "播放媒体", "\uEDB8", defaultGroupToMenu: "MediaIsland 媒体控制")]
public sealed class PlayMediaAction(IMediaPlaybackControl control) : ActionBase
{
    protected override async Task OnInvoke()
    {
        await base.OnInvoke();
        await control.ExecuteAsync(MediaPlaybackCommand.Play, InterruptCancellationToken);
    }
}

[ActionInfo("mediaisland.playback.pause", "暂停媒体", "\uEC90", defaultGroupToMenu: "MediaIsland 媒体控制")]
public sealed class PauseMediaAction(IMediaPlaybackControl control) : ActionBase
{
    protected override async Task OnInvoke()
    {
        await base.OnInvoke();
        await control.ExecuteAsync(MediaPlaybackCommand.Pause, InterruptCancellationToken);
    }
}

[ActionInfo("mediaisland.playback.toggle", "播放/暂停媒体", "\uE15E", defaultGroupToMenu: "MediaIsland 媒体控制")]
public sealed class TogglePlayPauseAction(IMediaPlaybackControl control) : ActionBase
{
    protected override async Task OnInvoke()
    {
        await base.OnInvoke();
        await control.TogglePlayPauseAsync(InterruptCancellationToken);
    }
}

[ActionInfo("mediaisland.playback.next", "下一首", "\uEBE5", defaultGroupToMenu: "MediaIsland 媒体控制")]
public sealed class NextTrackAction(IMediaPlaybackControl control) : ActionBase
{
    protected override async Task OnInvoke()
    {
        await base.OnInvoke();
        await control.ExecuteAsync(MediaPlaybackCommand.Next, InterruptCancellationToken);
    }
}

[ActionInfo("mediaisland.playback.previous", "上一首", "\uEE02", defaultGroupToMenu: "MediaIsland 媒体控制")]
public sealed class PreviousTrackAction(IMediaPlaybackControl control) : ActionBase
{
    protected override async Task OnInvoke()
    {
        await base.OnInvoke();
        await control.ExecuteAsync(MediaPlaybackCommand.Previous, InterruptCancellationToken);
    }
}
