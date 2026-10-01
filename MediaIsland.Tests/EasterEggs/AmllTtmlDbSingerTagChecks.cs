using System.Text;
using System.Text.RegularExpressions;
using MediaIsland.Services.EasterEggs;
using MediaIsland.Services.Lyrics.Models;
using MediaIsland.Services.Lyrics.Native;
using MediaIsland.Services.Lyrics.Parsers;
using MediaIsland.Tests.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace MediaIsland.Tests.EasterEggs;

/// <summary>
/// 用本地 AMLL TTML DB 的真实莲之空歌词，走一遍 native 解析 → 标签解析，核对随附数据能识别全部标签。
/// 行中切换的结果打印出来供人工核对：译文语序与原文相反的行只能靠人判断（设计 §9）。
/// </summary>
public class AmllTtmlDbSingerTagChecks(ITestOutputHelper output)
{
    private static readonly Regex ArtistMeta = new("<amll:meta key=\"artists\" value=\"([^\"]*)\"", RegexOptions.CultureInvariant);
    private static readonly Regex Tag = new("【[^】]*】", RegexOptions.CultureInvariant);

    [AmllTtmlDbFact]
    public async Task EveryHasunosoraTagInTheDb_Resolves()
    {
        var catalog = SongPartCatalog.Parse(await File.ReadAllTextAsync(ShippedSongPartsFactAttribute.ShippedPath), out _);
        var native = new TtmlNativeParser();
        Assert.True(native.IsAvailable, native.FailureReason);
        var parser = new TtmlLyricsPayloadParser(native);
        var failures = new List<string>();
        var checkedFiles = 0;

        foreach (var path in Directory.EnumerateFiles(AmllTtmlDbFactAttribute.RawLyricsFolder!, "*.ttml").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(path);
            var ttml = await File.ReadAllTextAsync(path);
            var artists = ArtistMeta.Matches(ttml).Select(match => match.Groups[1].Value).ToArray();
            if (!artists.Any(artist => SongPartMatcher.IsGroupArtist(artist, catalog)))
            {
                continue;
            }

            var payload = new LyricsPayload(
                LyricsFormat.Ttml,
                ttml,
                LyricsSourceId.AmllTtml,
                name,
                new LyricsMetadata(null, string.Join(" / ", artists), null, null));
            var document = await parser.ParseAsync(payload, CancellationToken.None);
            var tagged = document.Lines
                .Where(line => line.Words.Count > 0 && line.Translation is { } t && Tag.IsMatch(t))
                .ToList();
            if (tagged.Count == 0)
            {
                continue;
            }

            checkedFiles++;
            var map = SongPartTagParser.Parse(document.Lines, catalog);
            if (map is null)
            {
                failures.Add($"{name}：没有任何可识别的标签");
                continue;
            }

            failures.AddRange(map.UnresolvedTags.Select(tag => $"{name}：无法识别【{tag}】"));
            foreach (var line in tagged)
            {
                var segments = map.SegmentsFor(line);
                if (segments.Count == 0)
                {
                    failures.Add($"{name}：带标签的行没有分段：{line.Text}");
                }
                else if (segments.Count > 1)
                {
                    output.WriteLine($"{(line.IsBackground ? "（和声）" : string.Empty)}{Render(line, segments)} ｜ {line.Translation}");
                }
            }
        }

        output.WriteLine($"检查了 {checkedFiles} 个带标签的莲之空 TTML");
        Assert.True(checkedFiles > 0, "DB 中没有找到带标签的莲之空 TTML");
        Assert.Empty(failures);
    }

    // 在每个分段起点处插入 [id/id]，便于对照译文人工核对切换位置
    private static string Render(LyricsLine line, IReadOnlyList<SongPartTagSegment> segments)
    {
        var text = new StringBuilder();
        var next = 0;
        foreach (var word in line.Words)
        {
            while (next < segments.Count && segments[next].Start <= word.StartTime)
            {
                text.Append('[').Append(string.Join('/', segments[next].Singers.Select(s => s.Id))).Append(']');
                next++;
            }

            text.Append(word.Text);
        }

        return text.ToString();
    }
}
