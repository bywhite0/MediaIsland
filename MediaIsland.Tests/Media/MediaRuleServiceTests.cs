using MediaIsland.Services.Media;
using MediaIsland.Tests.MediaLink;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MediaIsland.Tests.Media;

/// <summary>
/// 媒体规则只做两件事：把 SMTC 状态翻译成规则结果，并在状态真的变化时通知规则集。
/// 播放位置（Timeline）每秒都在上报，不属于「状态变化」，不应触发重算。
/// </summary>
public sealed class MediaRuleServiceTests
{
    [Fact]
    public async Task IsMediaSessionAvailable_FollowsCurrentMediaInfo()
    {
        var media = new FakeMediaService();
        var service = CreateService(media, out _);
        await service.StartAsync(CancellationToken.None);

        Assert.False(service.IsMediaSessionAvailable(null));

        media.CurrentMediaInfo = Info(MediaPlaybackState.Paused);

        Assert.True(service.IsMediaSessionAvailable(null));
    }

    [Theory]
    [InlineData(MediaPlaybackState.Playing, true)]
    [InlineData(MediaPlaybackState.Paused, false)]
    [InlineData(MediaPlaybackState.Stopped, false)]
    public async Task IsMediaPlaying_OnlyTrueWhilePlaying(MediaPlaybackState state, bool expected)
    {
        var media = new FakeMediaService { CurrentMediaInfo = Info(state) };
        var service = CreateService(media, out _);
        await service.StartAsync(CancellationToken.None);

        Assert.Equal(expected, service.IsMediaPlaying(null));
    }

    [Theory]
    [InlineData(MediaPlaybackState.Playing, false)]
    [InlineData(MediaPlaybackState.Paused, true)]
    [InlineData(MediaPlaybackState.Stopped, false)]
    [InlineData(MediaPlaybackState.Closed, false)]
    public async Task IsMediaPaused_OnlyTrueWhilePaused(MediaPlaybackState state, bool expected)
    {
        var media = new FakeMediaService { CurrentMediaInfo = Info(state) };
        var service = CreateService(media, out _);
        await service.StartAsync(CancellationToken.None);

        Assert.Equal(expected, service.IsMediaPaused(null));
    }

    [Theory]
    [InlineData(MediaPlaybackState.Playing, false)]
    [InlineData(MediaPlaybackState.Paused, false)]
    [InlineData(MediaPlaybackState.Stopped, true)]
    public async Task IsMediaStopped_OnlyTrueWhileStopped(MediaPlaybackState state, bool expected)
    {
        var media = new FakeMediaService { CurrentMediaInfo = Info(state) };
        var service = CreateService(media, out _);
        await service.StartAsync(CancellationToken.None);

        Assert.Equal(expected, service.IsMediaStopped(null));
    }

    [Fact]
    public async Task PlaybackStateRules_AllFalseWithoutSession()
    {
        var media = new FakeMediaService();
        var service = CreateService(media, out _);
        await service.StartAsync(CancellationToken.None);

        Assert.False(service.IsMediaPlaying(null));
        Assert.False(service.IsMediaPaused(null));
        Assert.False(service.IsMediaStopped(null));
    }

    [Theory]
    [InlineData("top.imsyy.splayer-next", false, true)]
    [InlineData("spotify", false, false)]
    [InlineData("", false, false)]
    [InlineData("splayer", true, true)]
    [InlineData("^splayer$", true, false)]
    [InlineData("(未闭合", true, false)]
    public async Task MatchesSourceApp_ExactByDefaultAndRegexWhenRequested(string text, bool useRegex, bool expected)
    {
        var media = new FakeMediaService { CurrentMediaInfo = Info(MediaPlaybackState.Playing) };
        var service = CreateService(media, out _);
        await service.StartAsync(CancellationToken.None);

        Assert.Equal(expected, service.MatchesSourceApp(text, useRegex));
    }

    [Theory]
    [InlineData("标题", false, true)]
    [InlineData("标题 ", false, false)]
    [InlineData("标.*", true, true)]
    public async Task MatchesTitle_ExactByDefaultAndRegexWhenRequested(string text, bool useRegex, bool expected)
    {
        var media = new FakeMediaService { CurrentMediaInfo = Info(MediaPlaybackState.Playing) };
        var service = CreateService(media, out _);
        await service.StartAsync(CancellationToken.None);

        Assert.Equal(expected, service.MatchesTitle(text, useRegex));
    }

    [Theory]
    [InlineData("歌手", false, true)]
    [InlineData("另一个歌手", false, false)]
    [InlineData("^歌手$", true, true)]
    public async Task MatchesArtist_ExactByDefaultAndRegexWhenRequested(string text, bool useRegex, bool expected)
    {
        var media = new FakeMediaService { CurrentMediaInfo = Info(MediaPlaybackState.Playing) };
        var service = CreateService(media, out _);
        await service.StartAsync(CancellationToken.None);

        Assert.Equal(expected, service.MatchesArtist(text, useRegex));
    }

    [Fact]
    public async Task StringRules_AllFalseWithoutSession()
    {
        var media = new FakeMediaService();
        var service = CreateService(media, out _);
        await service.StartAsync(CancellationToken.None);

        Assert.False(service.MatchesSourceApp("任何来源", false));
        Assert.False(service.MatchesTitle("任何曲目", false));
        Assert.False(service.MatchesArtist("任何歌手", false));
    }

    [Theory]
    [InlineData(MediaInfoChangeKind.CurrentSession)]
    [InlineData(MediaInfoChangeKind.MediaProperties)]
    [InlineData(MediaInfoChangeKind.Playback)]
    public async Task StatusChanged_IsRaisedForSessionMetadataAndPlayback(MediaInfoChangeKind kind)
    {
        var media = new FakeMediaService();
        var service = CreateService(media, out var notified);
        await service.StartAsync(CancellationToken.None);

        media.Raise(Info(MediaPlaybackState.Playing), kind);

        Assert.Equal(1, notified.Count);
    }

    [Fact]
    public async Task StatusChanged_IsNotRaisedForTimeline()
    {
        var media = new FakeMediaService();
        var service = CreateService(media, out var notified);
        await service.StartAsync(CancellationToken.None);

        media.Raise(Info(MediaPlaybackState.Playing), MediaInfoChangeKind.Timeline);

        Assert.Equal(0, notified.Count);
    }

    [Fact]
    public async Task StatusChanged_StopsAfterStopAsync()
    {
        var media = new FakeMediaService();
        var service = CreateService(media, out var notified);
        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        media.Raise(Info(MediaPlaybackState.Playing), MediaInfoChangeKind.Playback);

        Assert.Equal(0, notified.Count);
    }

    private static MediaRuleService CreateService(IMediaService media, out NotifyCounter notified)
    {
        notified = new NotifyCounter();
        return new MediaRuleService(media, notified.Notify, NullLogger<MediaRuleService>.Instance);
    }

    private static MediaInfo Info(MediaPlaybackState state) => new(
        "top.imsyy.splayer-next",
        "标题",
        "歌手",
        "专辑",
        TimeSpan.Zero,
        TimeSpan.FromMinutes(3),
        new MediaPlaybackInfo(state),
        null,
        null);

    private sealed class NotifyCounter
    {
        public int Count { get; private set; }

        public void Notify() => Count++;
    }
}
