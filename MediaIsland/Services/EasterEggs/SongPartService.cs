using Avalonia.Platform;
using MediaIsland.Controls;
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
    /// 只有歌割り曲目且时长一致时才有解析函数。同一首歌总是返回同一实例，
    /// 组件每帧赋值给渲染器时不会触发属性变化与排版重建。
    /// </summary>
    public Func<TimeSpan, LyricsOutlineStyle?>? OutlineResolverFor(SongPartMatch match)
    {
        if (match is not SongPartMatch.Song { PartsEnabled: true } song)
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
