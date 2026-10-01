using System.Text.RegularExpressions;
using MediaIsland.Services.Lyrics.Models;

namespace MediaIsland.Services.EasterEggs;

/// <param name="Singers">空列表表示这一段不描边。同一组演唱者在同一份映射里共用一个列表实例。</param>
public sealed record SongPartTagSegment(TimeSpan Start, IReadOnlyList<SongPartSinger> Singers);

/// <summary>标签解析结果：每行按时间排序的分段，按行的引用查找。</summary>
public sealed class SongPartTagMap
{
    private readonly Dictionary<LyricsLine, IReadOnlyList<SongPartTagSegment>> _segments;

    internal SongPartTagMap(
        Dictionary<LyricsLine, IReadOnlyList<SongPartTagSegment>> segments,
        IReadOnlyList<string> unresolvedTags)
    {
        _segments = segments;
        UnresolvedTags = unresolvedTags;
    }

    /// <summary>扫描范围内识别不了的标签原文（去重），供诊断。</summary>
    public IReadOnlyList<string> UnresolvedTags { get; }

    public IReadOnlyList<SongPartTagSegment> SegmentsFor(LyricsLine line) =>
        _segments.TryGetValue(line, out var segments) ? segments : [];
}

/// <summary>
/// 从歌词译文里的【】演唱者标签推出「谁在唱」（AMLL TTML 的莲之空歌词带这种标签）。
/// 标签从出现处生效直到下一个标签，可跨行；和声行的标签只作用于本行。行中标签由 <see cref="SongPartTagAligner"/> 对到原文的词。
/// 纯函数，不抛异常。规则见设计 §4。
/// </summary>
public static class SongPartTagParser
{
    private static readonly Regex TagPattern = new("【([^】]*)】", RegexOptions.CultureInvariant);

    public static SongPartTagMap? Parse(IReadOnlyList<LyricsLine> lines, SongPartCatalog catalog)
    {
        var byTagName = new Dictionary<string, SongPartSinger>(StringComparer.Ordinal);
        foreach (var singer in catalog.Singers)
        {
            foreach (var name in singer.TagNames)
            {
                byTagName.TryAdd(SongPartMatcher.Normalize(name), singer);
            }
        }

        var groups = new Dictionary<string, IReadOnlyList<SongPartSinger>>(StringComparer.Ordinal);
        var named = new HashSet<SongPartSinger>(ReferenceEqualityComparer.Instance);
        var unresolved = new List<string>();
        var pending = new List<(LyricsLine Line, List<(TimeSpan Start, Tag Tag)> Runs)>();
        var anyValid = false;
        Tag? carried = null;

        foreach (var line in lines)
        {
            if (line.Words.Count == 0)
            {
                continue;
            }

            // 和声行是并行声部：只认本行自己的标签，既不沿用也不改变主行的延续状态，
            // 因此也不会流到别的和声行
            var inherited = line.IsBackground ? null : carried;
            var translation = line.Translation ?? string.Empty;
            var matches = TagPattern.Matches(translation);
            if (matches.Count == 0)
            {
                if (inherited is not null)
                {
                    pending.Add((line, [(line.Words[0].StartTime, inherited)]));
                }

                continue;
            }

            var pieces = new List<(int Offset, Tag Tag)>();
            if (!string.IsNullOrWhiteSpace(translation[..matches[0].Index]))
            {
                pieces.Add((0, inherited ?? Tag.None));
            }

            var removed = 0;
            foreach (Match match in matches)
            {
                var tag = Resolve(match.Groups[1].Value, byTagName, groups, unresolved);
                anyValid |= tag.IsValid;
                if (!tag.IsChorus)
                {
                    named.UnionWith(tag.Members);
                }

                pieces.Add((match.Index - removed, tag));
                removed += match.Length;
            }

            var owners = SongPartTagAligner.AssignPieces(
                line.Words,
                pieces.Select(piece => piece.Offset).ToArray(),
                translation.Length - removed);
            var runs = new List<(TimeSpan Start, Tag Tag)>();
            for (var i = 0; i < owners.Length; i++)
            {
                if (i == 0 || owners[i] != owners[i - 1])
                {
                    runs.Add((line.Words[i].StartTime, pieces[owners[i]].Tag));
                }
            }

            pending.Add((line, runs));
            if (!line.IsBackground)
            {
                carried = pieces[^1].Tag;
            }
        }

        if (!anyValid)
        {
            return null;
        }

        // 合唱：本曲所有有效标签里出现过的成员，按目录声明顺序
        var chorus = Intern(catalog.Singers.Where(named.Contains).ToList(), groups);
        var segments = new Dictionary<LyricsLine, IReadOnlyList<SongPartTagSegment>>(ReferenceEqualityComparer.Instance);
        foreach (var (line, runs) in pending)
        {
            segments[line] = runs
                .Select(run => new SongPartTagSegment(run.Start, run.Tag.IsChorus ? chorus : run.Tag.Members))
                .ToArray();
        }

        return new SongPartTagMap(segments, unresolved);
    }

    // 每一项都能识别才算有效；「合」只在整个标签就是它时算合唱，与名字混写视为无效
    private static Tag Resolve(
        string content,
        Dictionary<string, SongPartSinger> byTagName,
        Dictionary<string, IReadOnlyList<SongPartSinger>> groups,
        List<string> unresolved)
    {
        var members = new List<SongPartSinger>();
        var chorus = false;
        foreach (var part in SongPartMatcher.Normalize(content).Split('/'))
        {
            var key = part.Trim();
            if (key == SongPartCatalog.ChorusTag)
            {
                chorus = true;
            }
            else if (key.Length > 0 && byTagName.TryGetValue(key, out var singer))
            {
                if (!members.Contains(singer))
                {
                    members.Add(singer);
                }
            }
            else
            {
                return Unresolved(content, unresolved);
            }
        }

        if (chorus)
        {
            return members.Count == 0 ? Tag.Chorus : Unresolved(content, unresolved);
        }

        return new Tag(false, Intern(members, groups));
    }

    private static Tag Unresolved(string content, List<string> unresolved)
    {
        if (!unresolved.Contains(content))
        {
            unresolved.Add(content);
        }

        return Tag.None;
    }

    // 同一组演唱者共用一个列表实例：服务层据此按引用共用样式，渲染器按引用缓存画刷
    private static IReadOnlyList<SongPartSinger> Intern(
        List<SongPartSinger> members,
        Dictionary<string, IReadOnlyList<SongPartSinger>> groups)
    {
        if (members.Count == 0)
        {
            return Array.Empty<SongPartSinger>();
        }

        var key = string.Join('\u001f', members.Select(member => member.Id));
        if (!groups.TryGetValue(key, out var shared))
        {
            shared = members.ToArray();
            groups[key] = shared;
        }

        return shared;
    }

    private sealed record Tag(bool IsChorus, IReadOnlyList<SongPartSinger> Members)
    {
        public static readonly Tag None = new(false, Array.Empty<SongPartSinger>());

        public static readonly Tag Chorus = new(true, Array.Empty<SongPartSinger>());

        public bool IsValid => IsChorus || Members.Count > 0;
    }
}
