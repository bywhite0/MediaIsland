using MediaIsland.Services.Media;
using MediaIsland.Services.Media.Platform;
using Xunit;

namespace MediaIsland.Tests.Media;

/// <summary>
/// 空快照过滤只在「同一来源 + 上一次有元数据 + 窗口内」三条件同时成立时生效，
/// 其余情况必须放行，否则真的没有标签的曲目会被上一首的标题永久顶住。
/// </summary>
public sealed class MediaSnapshotFilterTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 3, 55, 33, TimeSpan.Zero);

    [Fact]
    public void EmptySnapshot_WithinWindow_AfterGoodOne_IsSuppressed()
    {
        var last = Snapshot("player", "曲目", "歌手");
        var incoming = Snapshot("player", null, null);

        Assert.True(MediaSnapshotFilter.ShouldSuppress(
            last, Now.AddSeconds(-1), incoming, Now, MediaSnapshotFilter.DefaultWindow));
    }

    [Fact]
    public void EmptySnapshot_OutsideWindow_IsPublished()
    {
        var last = Snapshot("player", "曲目", "歌手");
        var incoming = Snapshot("player", null, null);

        Assert.False(MediaSnapshotFilter.ShouldSuppress(
            last, Now.AddSeconds(-5), incoming, Now, MediaSnapshotFilter.DefaultWindow));
    }

    [Fact]
    public void EmptySnapshot_AfterEmptyOne_IsPublished()
    {
        var last = Snapshot("player", null, null);
        var incoming = Snapshot("player", " ", "");

        Assert.False(MediaSnapshotFilter.ShouldSuppress(
            last, Now, incoming, Now, MediaSnapshotFilter.DefaultWindow));
    }

    [Fact]
    public void SnapshotWithMetadata_IsAlwaysPublished()
    {
        var last = Snapshot("player", "曲目", "歌手");
        var incoming = Snapshot("player", "新曲目", null);

        Assert.False(MediaSnapshotFilter.ShouldSuppress(
            last, Now, incoming, Now, MediaSnapshotFilter.DefaultWindow));
    }

    [Fact]
    public void EmptySnapshot_FromAnotherSource_IsPublished()
    {
        var last = Snapshot("player-a", "曲目", "歌手");
        var incoming = Snapshot("player-b", null, null);

        Assert.False(MediaSnapshotFilter.ShouldSuppress(
            last, Now, incoming, Now, MediaSnapshotFilter.DefaultWindow));
    }

    [Fact]
    public void EmptySnapshot_WithoutPreviousPublish_IsPublished()
    {
        var incoming = Snapshot("player", null, null);

        Assert.False(MediaSnapshotFilter.ShouldSuppress(
            null, Now, incoming, Now, MediaSnapshotFilter.DefaultWindow));
    }

    [Theory]
    [InlineData(null, null, null, true)]
    [InlineData("", "  ", null, true)]
    [InlineData("曲目", null, null, false)]
    [InlineData(null, "歌手", null, false)]
    [InlineData(null, null, "专辑", false)]
    public void IsMetadataEmpty_ChecksAllThreeFields(string? title, string? artist, string? album, bool expected)
    {
        Assert.Equal(expected, MediaSnapshotFilter.IsMetadataEmpty(Snapshot("player", title, artist, album)));
    }

    private static MediaSessionSnapshot Snapshot(
        string sourceApp,
        string? title,
        string? artist,
        string? album = null) => new(
        sourceApp,
        title,
        artist,
        album,
        TimeSpan.Zero,
        TimeSpan.FromMinutes(3),
        new MediaPlaybackInfo(MediaPlaybackState.Playing),
        null);
}
