namespace MediaIsland.Services.EasterEggs;

/// <summary>
/// 时间 → 演唱者列表。区间内返回该片段自己的 Singers 实例（同一区间总是同一实例，
/// 调用方可据此按引用缓存派生物）；空列表表示空隙，从不返回 null。
/// </summary>
public sealed class SongPartMap
{
    private static readonly SongPartSinger[] None = [];

    private readonly SongPartSegment[] _parts;

    public SongPartMap(SongPartSong song)
    {
        _parts = song.Parts.ToArray();
    }

    public IReadOnlyList<SongPartSinger> SingersAt(TimeSpan time)
    {
        // 目录保证区间有序且不重叠：找最后一个 Start <= time 的区间
        var low = 0;
        var high = _parts.Length - 1;
        var found = -1;
        while (low <= high)
        {
            var mid = low + ((high - low) / 2);
            if (_parts[mid].Start <= time)
            {
                found = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return found >= 0 && time < _parts[found].End ? _parts[found].Singers : None;
    }
}
