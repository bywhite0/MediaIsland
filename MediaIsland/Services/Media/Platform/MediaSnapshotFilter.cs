namespace MediaIsland.Services.Media.Platform;

/// <summary>
/// 瞬时「空元数据」快照过滤。
/// SMTC 在播放器切歌/启动的 <c>Changing</c> 阶段会如实返回空曲名、空歌手、零时长，
/// 直接发布会让组件闪一下空白，并按空曲名触发一次无谓的歌词搜索。
/// 只在「同一来源、上一次发布里有元数据、且仍在抑制窗口内」时拦截；
/// 超出窗口或换了来源就照常发布——真的没有标签的曲目不会被上一首的标题永久顶住。
/// </summary>
public static class MediaSnapshotFilter
{
    /// <summary>抑制窗口。窗口内反复收到空快照都当作过渡态。</summary>
    public static TimeSpan DefaultWindow { get; } = TimeSpan.FromSeconds(2);

    /// <summary>三个元数据字段全为空即视为空快照。</summary>
    public static bool IsMetadataEmpty(MediaSessionSnapshot snapshot)
    {
        return string.IsNullOrWhiteSpace(snapshot.Title)
            && string.IsNullOrWhiteSpace(snapshot.Artist)
            && string.IsNullOrWhiteSpace(snapshot.AlbumTitle);
    }

    /// <summary>
    /// 判断这条快照是否应该被拦下。
    /// </summary>
    /// <param name="lastPublished">上一次真正发布出去的快照（被拦截的不算）。</param>
    /// <param name="lastPublishedAt">上一次真正发布的时刻。</param>
    /// <param name="incoming">本次准备发布的快照。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="window">抑制窗口。</param>
    public static bool ShouldSuppress(
        MediaSessionSnapshot? lastPublished,
        DateTimeOffset lastPublishedAt,
        MediaSessionSnapshot incoming,
        DateTimeOffset now,
        TimeSpan window)
    {
        if (lastPublished is null)
        {
            return false;
        }

        if (!IsMetadataEmpty(incoming) || IsMetadataEmpty(lastPublished))
        {
            return false;
        }

        if (!string.Equals(lastPublished.SourceApp, incoming.SourceApp, StringComparison.Ordinal))
        {
            return false;
        }

        return now - lastPublishedAt <= window;
    }
}
