using Avalonia.Platform;
using MediaIsland.Controls;
using MediaIsland.Services.Lyrics.Models;
using MediaIsland.Services.Media;
using Microsoft.Extensions.Logging;

namespace MediaIsland.Services.EasterEggs;

/// <summary>
/// 莲之空歌割り彩蛋的入口：启动时加载一次内置数据，供组件在各自的媒体刷新路径里匹配。
/// 不订阅媒体事件——组件已经拿到生效媒体（本机与 MediaLink 上游都覆盖），在那里调用即可。
/// 数据文件缺席是正常状态（真实数据尚未提供），此时彩蛋整体不生效。
/// </summary>
public sealed class SongPartService
{
    public static readonly Uri ResourceUri = new("avares://MediaIsland/Assets/EasterEggs/song-parts.json");

    private readonly Dictionary<SongPartSong, Func<TimeSpan, LyricsOutlineStyle?>> _resolvers =
        new(ReferenceEqualityComparer.Instance);

    // 以下字段都只在 _outlineGate 内读写
    private readonly object _outlineGate = new();
    private IReadOnlyList<LyricsLine>? _tagLines;
    private Dictionary<LyricsLine, Func<TimeSpan, LyricsOutlineStyle?>>? _tagResolvers;
    private bool _hasLastOutlines;
    private MediaInfo? _lastOutlineMedia;
    private IReadOnlyList<LyricsLine>? _lastOutlineLines;
    private Func<LyricsLine, Func<TimeSpan, LyricsOutlineStyle?>?>? _lastOutlines;

    public SongPartService(ILogger<SongPartService>? logger = null)
        : this(ReadResource, logger)
    {
    }

    internal SongPartService(Func<string?> readJson, ILogger? logger)
    {
        string? json;
        try
        {
            json = readJson();
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[歌词:彩蛋] 读取歌割り数据失败，彩蛋不生效");
            json = null;
        }

        if (json is null)
        {
            Catalog = SongPartCatalog.Empty;
            return;
        }

        IReadOnlyList<string> errors;
        try
        {
            Catalog = SongPartCatalog.Parse(json, out errors);
        }
        catch (Exception ex)
        {
            // Parse 只接住已知的 JSON 错误；两个组件都靠构造注入拿到本服务，意外异常不能连带它们创建失败
            logger?.LogWarning(ex, "[歌词:彩蛋] 解析歌割り数据失败，彩蛋不生效");
            Catalog = SongPartCatalog.Empty;
            return;
        }

        foreach (var error in errors)
        {
            logger?.LogWarning("[歌词:彩蛋] 歌割り数据有误：{Error}", error);
        }
    }

    public SongPartCatalog Catalog { get; }

    public SongPartMatch Match(MediaInfo? info) =>
        info is null
            ? SongPartMatch.NoMatch.Instance
            : SongPartMatcher.Match(info.Title, info.Artist, info.Duration, Catalog);

    /// <summary>
    /// 只有歌割り曲目时长一致、且带有歌割り片段时才有解析函数；没有片段的条目只给进度条用，不挡住标签描边。
    /// 同一首歌总是返回同一实例，组件每帧赋值给渲染器时不会触发属性变化与排版重建。
    /// </summary>
    public Func<TimeSpan, LyricsOutlineStyle?>? OutlineResolverFor(SongPartMatch match)
    {
        if (match is not SongPartMatch.Song { PartsEnabled: true } song || song.Value.Parts.Count == 0)
        {
            return null;
        }

        lock (_resolvers)
        {
            if (!_resolvers.TryGetValue(song.Value, out var resolver))
            {
                resolver = CreateResolver(song.Value);
                _resolvers[song.Value] = resolver;
            }

            return resolver;
        }
    }

    /// <summary>
    /// 按行给出描边解析函数：内置歌割り表优先（整首同一个解析函数，和声行除外），否则取歌词译文里的【】演唱者标签。
    /// 组件每帧调用：按两个参数的引用缓存，同一媒体与同一份歌词只算一次；标签按歌词引用只解析一次，
    /// 时间线事件带来新的媒体实例时不会重扫全曲。
    /// </summary>
    public Func<LyricsLine, Func<TimeSpan, LyricsOutlineStyle?>?>? OutlineResolversFor(
        MediaInfo? info,
        IReadOnlyList<LyricsLine>? lines)
    {
        lock (_outlineGate)
        {
            if (!_hasLastOutlines ||
                !ReferenceEquals(info, _lastOutlineMedia) ||
                !ReferenceEquals(lines, _lastOutlineLines))
            {
                _lastOutlines = ComputeOutlines(info, lines);
                _lastOutlineMedia = info;
                _lastOutlineLines = lines;
                _hasLastOutlines = true;
            }

            return _lastOutlines;
        }
    }

    private Func<LyricsLine, Func<TimeSpan, LyricsOutlineStyle?>?>? ComputeOutlines(
        MediaInfo? info,
        IReadOnlyList<LyricsLine>? lines)
    {
        var table = OutlineResolverFor(Match(info));
        if (table is not null)
        {
            // 内置表按时间查到的是主唱，拿来给和声行上色会错
            return line => line.IsBackground ? null : table;
        }

        if (lines is null || lines.Count == 0 || !SongPartMatcher.IsGroupArtist(info?.Artist, Catalog))
        {
            return null;
        }

        if (!ReferenceEquals(lines, _tagLines))
        {
            _tagResolvers = CreateTagResolvers(lines, Catalog);
            _tagLines = lines;
        }

        var resolvers = _tagResolvers;
        return resolvers is null ? null : line => resolvers.GetValueOrDefault(line);
    }

    // 同一组演唱者（解析器保证是同一列表实例）共用一个样式；每行只存很短的分段数组，按时间顺序查，调用不分配
    private static Dictionary<LyricsLine, Func<TimeSpan, LyricsOutlineStyle?>>? CreateTagResolvers(
        IReadOnlyList<LyricsLine> lines,
        SongPartCatalog catalog)
    {
        var map = SongPartTagParser.Parse(lines, catalog);
        if (map is null)
        {
            return null;
        }

        var styles = new Dictionary<IReadOnlyList<SongPartSinger>, LyricsOutlineStyle>(ReferenceEqualityComparer.Instance);
        var resolvers = new Dictionary<LyricsLine, Func<TimeSpan, LyricsOutlineStyle?>>(ReferenceEqualityComparer.Instance);
        foreach (var line in lines)
        {
            var segments = map.SegmentsFor(line);
            var starts = new TimeSpan[segments.Count];
            var lineStyles = new LyricsOutlineStyle?[segments.Count];
            var anyStyle = false;
            for (var i = 0; i < segments.Count; i++)
            {
                starts[i] = segments[i].Start;
                var singers = segments[i].Singers;
                if (singers.Count == 0)
                {
                    continue;
                }

                if (!styles.TryGetValue(singers, out var style))
                {
                    style = new LyricsOutlineStyle(singers.Select(s => s.Color).ToArray());
                    styles[singers] = style;
                }

                lineStyles[i] = style;
                anyStyle = true;
            }

            if (!anyStyle)
            {
                continue;
            }

            // 早于第一段时取第一段
            resolvers[line] = time =>
            {
                var index = 0;
                while (index + 1 < starts.Length && starts[index + 1] <= time)
                {
                    index++;
                }

                return lineStyles[index];
            };
        }

        return resolvers.Count == 0 ? null : resolvers;
    }

    // 样式按片段预先建好、按演唱者列表的引用取用：同一区间总是同一实例（渲染器按引用缓存画刷），每次调用也不分配
    private static Func<TimeSpan, LyricsOutlineStyle?> CreateResolver(SongPartSong song)
    {
        var map = new SongPartMap(song);
        var styles = new Dictionary<IReadOnlyList<SongPartSinger>, LyricsOutlineStyle>(ReferenceEqualityComparer.Instance);
        foreach (var part in song.Parts)
        {
            // 两段共用同一列表实例时演唱者必然相同，共用一个样式即可
            styles.TryAdd(part.Singers, new LyricsOutlineStyle(part.Singers.Select(s => s.Color).ToArray()));
        }

        return time =>
        {
            var singers = map.SingersAt(time);
            return singers.Count == 0 ? null : styles[singers];
        };
    }

    private static string? ReadResource()
    {
        if (!AssetLoader.Exists(ResourceUri))
        {
            return null;
        }

        using var reader = new StreamReader(AssetLoader.Open(ResourceUri));
        return reader.ReadToEnd();
    }
}
