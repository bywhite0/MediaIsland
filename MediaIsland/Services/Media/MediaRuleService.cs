using System.Text.RegularExpressions;
using ClassIsland.Core.Abstractions.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaIsland.Services.Media;

/// <summary>
/// 媒体规则服务，将 MediaService 的状态变化桥接到 ClassIsland 的规则系统。
/// </summary>
public sealed class MediaRuleService : IHostedService
{
    private readonly IMediaService _mediaService;
    private readonly Action _notifyStatusChanged;
    private readonly ILogger<MediaRuleService> _logger;

    public MediaRuleService(
        IMediaService mediaService,
        IRulesetService rulesetService,
        ILogger<MediaRuleService> logger)
        : this(mediaService, rulesetService.NotifyStatusChanged, logger)
    {
    }

    /// <summary>
    /// 供测试使用：把「通知规则集」收成一个委托，被测类不必依赖宿主程序集。
    /// </summary>
    internal MediaRuleService(
        IMediaService mediaService,
        Action notifyStatusChanged,
        ILogger<MediaRuleService> logger)
    {
        _mediaService = mediaService;
        _notifyStatusChanged = notifyStatusChanged;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _mediaService.MediaInfoChanged += OnMediaInfoChanged;
        _logger.LogDebug("[媒体] 已订阅媒体规则的状态变化");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _mediaService.MediaInfoChanged -= OnMediaInfoChanged;
        return Task.CompletedTask;
    }

    private void OnMediaInfoChanged(object? sender, MediaInfoChangedEventArgs e)
    {
        // 规则只关心会话、元数据与播放状态。播放位置（Timeline）每秒都在上报，
        // 规则判定不依赖它，跟着重算只会让规则集空转。
        if (e.ChangeKind == MediaInfoChangeKind.Timeline)
        {
            return;
        }

        _notifyStatusChanged();
    }

    /// <summary>
    /// 判断是否有可用的媒体会话（无论播放状态）。
    /// </summary>
    public bool IsMediaSessionAvailable(object? settings)
    {
        return _mediaService.CurrentMediaInfo != null;
    }

    /// <summary>
    /// 判断媒体是否正在播放。
    /// </summary>
    public bool IsMediaPlaying(object? settings)
    {
        return PlaybackState == MediaPlaybackState.Playing;
    }

    /// <summary>
    /// 判断媒体是否已暂停。
    /// </summary>
    public bool IsMediaPaused(object? settings)
    {
        return PlaybackState == MediaPlaybackState.Paused;
    }

    /// <summary>
    /// 判断媒体是否已停止。
    /// </summary>
    public bool IsMediaStopped(object? settings)
    {
        return PlaybackState == MediaPlaybackState.Stopped;
    }

    /// <summary>
    /// 判断当前媒体会话来自哪个程序（对应 SMTC 的焦点会话）。
    /// </summary>
    public bool MatchesSourceApp(string? text, bool useRegex)
    {
        return Matches(static info => info.SourceApp, text, useRegex);
    }

    /// <summary>
    /// 判断当前曲目名是否匹配（对应 SMTC 的媒体属性）。
    /// </summary>
    public bool MatchesTitle(string? text, bool useRegex)
    {
        return Matches(static info => info.Title, text, useRegex);
    }

    /// <summary>
    /// 判断当前歌手是否匹配（对应 SMTC 的媒体属性）。
    /// </summary>
    public bool MatchesArtist(string? text, bool useRegex)
    {
        return Matches(static info => info.Artist, text, useRegex);
    }

    private MediaPlaybackState? PlaybackState => _mediaService.CurrentMediaInfo?.PlaybackInfo.PlaybackState;

    /// <summary>
    /// 与宿主的 <c>StringMatchingSettings</c> 同一套语义：默认全等，勾选正则时按正则匹配。
    /// 没有会话、字段为空、表达式非法时一律判否，不抛异常。
    /// </summary>
    private bool Matches(Func<MediaInfo, string?> selector, string? text, bool useRegex)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var info = _mediaService.CurrentMediaInfo;
        var value = info is null ? null : selector(info);
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        if (!useRegex)
        {
            return string.Equals(value, text, StringComparison.Ordinal);
        }

        try
        {
            return Regex.IsMatch(value, text);
        }
        catch (ArgumentException)
        {
            // 规则表达式写坏了：判否，让规则集继续工作，不把异常抛进宿主。
            return false;
        }
    }
}
