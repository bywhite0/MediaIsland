using System.Text;

namespace MediaIsland.Services.EasterEggs;

public abstract record SongPartMatch
{
    private SongPartMatch()
    {
    }

    public sealed record NoMatch : SongPartMatch
    {
        public static NoMatch Instance { get; } = new();
    }

    /// <param name="PartsEnabled">时长与数据一致时才按歌割り描边；版本不符时只保留进度条。</param>
    public sealed record Song(SongPartSong Value, bool PartsEnabled) : SongPartMatch;

    public sealed record Unit(SongPartSinger Singer) : SongPartMatch;
}

/// <summary>
/// 先判歌割り曲目，再判小队：部分播放器只报第一个艺人，
/// 全员曲会被报成某个小队的歌，所以曲目必须优先。
/// </summary>
public static class SongPartMatcher
{
    public static readonly TimeSpan DurationTolerance = TimeSpan.FromSeconds(2);

    // NFKC 之后全角（～ 已变成 ( ~
    private static readonly char[] TitleSeparators = ['(', '-', '~'];

    public static SongPartMatch Match(string? title, string? artist, TimeSpan duration, SongPartCatalog catalog)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist))
        {
            return SongPartMatch.NoMatch.Instance;
        }

        var normalizedTitle = Normalize(title);
        var normalizedArtist = Normalize(artist);
        if (ContainsGroupName(normalizedArtist, catalog))
        {
            foreach (var song in catalog.Songs)
            {
                if (song.Titles.Any(alias => TitleMatches(normalizedTitle, Normalize(alias))))
                {
                    var partsEnabled = duration > TimeSpan.Zero &&
                                       (duration - song.Duration).Duration() <= DurationTolerance;
                    return new SongPartMatch.Song(song, partsEnabled);
                }
            }
        }

        foreach (var singer in catalog.Singers)
        {
            if (singer.Kind == SongPartSingerKind.Unit && ContainsAny(normalizedArtist, singer.Names))
            {
                return new SongPartMatch.Unit(singer);
            }
        }

        return SongPartMatch.NoMatch.Instance;
    }

    /// <summary>
    /// 艺人是否属于本组：含团名别名或任一演唱者全名（不看标签名）。标签路径据此把关，
    /// 免得别的团体译文里恰好出现「泉」「慈」这类单字名被当成演唱者。
    /// </summary>
    internal static bool IsGroupArtist(string? artist, SongPartCatalog catalog) =>
        !string.IsNullOrWhiteSpace(artist) && ContainsGroupName(Normalize(artist), catalog);

    private static bool ContainsGroupName(string normalizedArtist, SongPartCatalog catalog) =>
        ContainsAny(normalizedArtist, catalog.GroupAliases.Concat(catalog.Singers.SelectMany(s => s.Names)));

    internal static string Normalize(string text)
    {
        string normalized;
        try
        {
            normalized = text.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            // 含孤立代理项的损坏文本无法做 Unicode 规范化；按原文继续，不让一个坏字挡住整条匹配。
            normalized = text;
        }

        return normalized.Trim().ToLowerInvariant();
    }

    private static bool TitleMatches(string title, string alias)
    {
        if (alias.Length == 0 || !title.StartsWith(alias, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = title[alias.Length..].TrimStart();
        return rest.Length == 0 || TitleSeparators.Contains(rest[0]);
    }

    private static bool ContainsAny(string normalizedArtist, IEnumerable<string> names) =>
        names.Select(Normalize).Any(name => name.Length > 0 && normalizedArtist.Contains(name, StringComparison.Ordinal));
}
