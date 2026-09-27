using Avalonia.Media;
using MediaIsland.Services.EasterEggs;
using Xunit;

namespace MediaIsland.Tests.EasterEggs;

public class SongPartCatalogTests
{
    private const string SingersJson = """
        "singers": {
          "a": { "kind": "unit", "names": ["Unit Alpha"], "color": "#FF0000" },
          "b": { "kind": "unit", "names": ["Unit Beta"], "color": "#00FF00" },
          "m": { "kind": "member", "names": ["Member Mu"], "color": "#0000FF" }
        }
        """;

    private static string Doc(string songs) => $$"""
        { "groupAliases": ["Group X"], {{SingersJson}}, "songs": [ {{songs}} ] }
        """;

    private const string ValidSong = """
        { "titles": ["Song Title"], "duration": "4:00.000", "themeSingers": ["a", "b"],
          "parts": [ { "start": "0:10.000", "end": "0:20.000", "singers": ["m"] },
                     { "start": "0:20.000", "end": "0:30.500", "singers": ["a", "b"] } ] }
        """;

    // 分钟段位数不限，这个值超出 int
    private const string OverflowingTime = "99999999999:00.000";

    [Fact]
    public void ValidFile_ReadsEverything()
    {
        var catalog = SongPartCatalog.Parse(Doc(ValidSong), out var errors);

        Assert.Empty(errors);
        Assert.Equal(["Group X"], catalog.GroupAliases);
        Assert.Equal(["a", "b", "m"], catalog.Singers.Select(s => s.Id));
        Assert.Equal(SongPartSingerKind.Member, catalog.Singers[2].Kind);
        Assert.Equal(Color.Parse("#0000FF"), catalog.Singers[2].Color);
        var song = Assert.Single(catalog.Songs);
        Assert.Equal(TimeSpan.FromMinutes(4), song.Duration);
        Assert.Equal(["a", "b"], song.ThemeSingers.Select(s => s.Id));
        Assert.Equal(2, song.Parts.Count);
        Assert.Equal(TimeSpan.FromMilliseconds(30_500), song.Parts[1].End);
        Assert.Equal(["a", "b"], song.Parts[1].Singers.Select(s => s.Id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyText_ReturnsEmptyCatalogWithoutErrors(string json)
    {
        var catalog = SongPartCatalog.Parse(json, out var errors);

        Assert.Empty(errors);
        Assert.Empty(catalog.Songs);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[1, 2]")]
    public void MalformedDocument_ReturnsEmptyCatalogWithOneError(string json)
    {
        var catalog = SongPartCatalog.Parse(json, out var errors);

        Assert.Single(errors);
        Assert.Empty(catalog.Songs);
        Assert.Empty(catalog.Singers);
    }

    // 属性名是结构性的键，含孤立代理即按整份损坏处理；读名时才抛，所以前面已读的演唱者也要一并丢弃
    [Fact]
    public void UnpairedSurrogateSingerKey_ReturnsEmptyCatalogWithOneError()
    {
        var json = """
            { "singers": { "a": { "kind": "unit", "names": ["Unit Alpha"], "color": "#FF0000" },
                           "\uD800": { "kind": "unit", "names": ["X"], "color": "#FF0000" } } }
            """;

        var catalog = SongPartCatalog.Parse(json, out var errors);

        Assert.Single(errors);
        Assert.Empty(catalog.Singers);
    }

    // 坏键比 "songs" 长才会在查找 songs 时被反转义而抛出；此前空别名已记过一条错误，损坏后只留一条
    [Fact]
    public void UnpairedSurrogateRootKey_ReturnsEmptyCatalogWithOneError()
    {
        var json = $$"""{ "groupAliases": ["", "Group X"], {{SingersJson}}, "\uD800": 1 }""";

        var catalog = SongPartCatalog.Parse(json, out var errors);

        Assert.Single(errors);
        Assert.Empty(catalog.GroupAliases);
        Assert.Empty(catalog.Singers);
        Assert.Empty(catalog.Songs);
    }

    [Theory]
    [InlineData("""{ "kind": "unit", "names": ["X"], "color": "#RRGGBB" }""")]
    [InlineData("""{ "kind": "unit", "names": ["X"] }""")]
    [InlineData("""{ "kind": "leader", "names": ["X"], "color": "#FF0000" }""")]
    [InlineData("""{ "kind": "unit", "names": [], "color": "#FF0000" }""")]
    [InlineData("""{ "kind": "unit", "names": ["  "], "color": "#FF0000" }""")]
    public void InvalidSinger_IsSkippedWithError(string singer)
    {
        var json = $$"""{ "singers": { "bad": {{singer}}, "ok": { "kind": "unit", "names": ["Ok"], "color": "#FF0000" } } }""";

        var catalog = SongPartCatalog.Parse(json, out var errors);

        Assert.NotEmpty(errors);
        Assert.Equal(["ok"], catalog.Singers.Select(s => s.Id));
    }

    [Fact]
    public void BlankNameInsideList_IsDroppedButSingerKept()
    {
        var json = """{ "singers": { "a": { "kind": "unit", "names": ["", "Unit Alpha"], "color": "#FF0000" } } }""";

        var catalog = SongPartCatalog.Parse(json, out var errors);

        Assert.Single(errors);
        Assert.Equal(["Unit Alpha"], Assert.Single(catalog.Singers).Names);
    }

    // 孤立代理转义能通过 JsonDocument.Parse，但 JsonElement.GetString 会抛
    [Fact]
    public void UnpairedSurrogateName_IsDroppedButSingerKept()
    {
        var json = """{ "singers": { "a": { "kind": "unit", "names": ["\uD800", "Unit Alpha"], "color": "#FF0000" } } }""";

        var catalog = SongPartCatalog.Parse(json, out var errors);

        Assert.Single(errors);
        Assert.Equal(["Unit Alpha"], Assert.Single(catalog.Singers).Names);
    }

    [Fact]
    public void UnpairedSurrogateKind_SkipsOnlyThatSinger()
    {
        var json = """
            { "singers": { "bad": { "kind": "\uDC00", "names": ["X"], "color": "#FF0000" },
                           "ok": { "kind": "unit", "names": ["Ok"], "color": "#FF0000" } } }
            """;

        var catalog = SongPartCatalog.Parse(json, out var errors);

        Assert.Single(errors);
        Assert.Equal(["ok"], catalog.Singers.Select(s => s.Id));
    }

    [Fact]
    public void BlankGroupAlias_IsDropped()
    {
        var catalog = SongPartCatalog.Parse("""{ "groupAliases": ["", "Group X"] }""", out var errors);

        Assert.Single(errors);
        Assert.Equal(["Group X"], catalog.GroupAliases);
    }

    // 缺席是正常状态不报错；写了却不是数组多半是漏了方括号，要报出来
    [Fact]
    public void NonArrayGroupAliases_RecordsOneErrorAndParsesTheRest()
    {
        var json = $$"""{ "groupAliases": "Group X", {{SingersJson}}, "songs": [ {{ValidSong}} ] }""";

        var catalog = SongPartCatalog.Parse(json, out var errors);

        Assert.Single(errors);
        Assert.Empty(catalog.GroupAliases);
        Assert.Equal(["a", "b", "m"], catalog.Singers.Select(s => s.Id));
        Assert.Equal(2, Assert.Single(catalog.Songs).Parts.Count);
    }

    [Fact]
    public void DuplicateSingerId_KeepsFirst()
    {
        var json = """
            { "singers": { "a": { "kind": "unit", "names": ["First"], "color": "#FF0000" },
                           "a": { "kind": "unit", "names": ["Second"], "color": "#00FF00" } } }
            """;

        var catalog = SongPartCatalog.Parse(json, out var errors);

        Assert.Single(errors);
        Assert.Equal(["First"], Assert.Single(catalog.Singers).Names);
    }

    [Fact]
    public void UnknownSingerInPart_SkipsOnlyThatPart()
    {
        var song = """
            { "titles": ["T"], "duration": "4:00.000", "themeSingers": ["a"],
              "parts": [ { "start": "0:01.000", "end": "0:02.000", "singers": ["zz"] },
                         { "start": "0:03.000", "end": "0:04.000", "singers": ["a"] } ] }
            """;

        var catalog = SongPartCatalog.Parse(Doc(song), out var errors);

        Assert.Single(errors);
        Assert.Equal(TimeSpan.FromSeconds(3), Assert.Single(Assert.Single(catalog.Songs).Parts).Start);
    }

    [Fact]
    public void UnpairedSurrogateSingerId_SkipsOnlyThatPart()
    {
        var song = """
            { "titles": ["T"], "duration": "4:00.000", "themeSingers": ["a"],
              "parts": [ { "start": "0:01.000", "end": "0:02.000", "singers": ["\uD800"] },
                         { "start": "0:03.000", "end": "0:04.000", "singers": ["a"] } ] }
            """;

        var catalog = SongPartCatalog.Parse(Doc(song), out var errors);

        Assert.Single(errors);
        Assert.Equal(TimeSpan.FromSeconds(3), Assert.Single(Assert.Single(catalog.Songs).Parts).Start);
    }

    [Theory]
    [InlineData("""["zz"]""")]
    [InlineData("[]")]
    public void InvalidThemeSingers_SkipsSong(string theme)
    {
        var song = $$"""{ "titles": ["T"], "duration": "4:00.000", "themeSingers": {{theme}}, "parts": [] }""";

        var catalog = SongPartCatalog.Parse(Doc(song), out var errors);

        Assert.Single(errors);
        Assert.Empty(catalog.Songs);
    }

    [Theory]
    [InlineData("\"4:00\"")]
    [InlineData("\"four\"")]
    [InlineData("240")]
    public void BadDuration_SkipsSong(string duration)
    {
        var song = $$"""{ "titles": ["T"], "duration": {{duration}}, "themeSingers": ["a"], "parts": [] }""";

        var catalog = SongPartCatalog.Parse(Doc(song), out var errors);

        Assert.Single(errors);
        Assert.Empty(catalog.Songs);
    }

    [Fact]
    public void EmptyTitles_SkipsSong()
    {
        var song = """{ "titles": [], "duration": "4:00.000", "themeSingers": ["a"], "parts": [] }""";

        var catalog = SongPartCatalog.Parse(Doc(song), out var errors);

        Assert.Single(errors);
        Assert.Empty(catalog.Songs);
    }

    [Theory]
    [InlineData("0:02.000", "0:02.000")]
    [InlineData("0:02.000", "0:01.000")]
    public void EndNotAfterStart_SkipsPart(string start, string end)
    {
        var song = $$"""
            { "titles": ["T"], "duration": "4:00.000", "themeSingers": ["a"],
              "parts": [ { "start": "{{start}}", "end": "{{end}}", "singers": ["a"] } ] }
            """;

        var catalog = SongPartCatalog.Parse(Doc(song), out var errors);

        Assert.Single(errors);
        Assert.Empty(Assert.Single(catalog.Songs).Parts);
    }

    [Theory]
    [InlineData("0:15.000", "0:25.000")] // 与前一段重叠
    [InlineData("0:01.000", "0:05.000")] // 早于前一段（乱序）
    public void OverlappingOrUnsortedPart_IsSkipped(string start, string end)
    {
        var song = $$"""
            { "titles": ["T"], "duration": "4:00.000", "themeSingers": ["a"],
              "parts": [ { "start": "0:10.000", "end": "0:20.000", "singers": ["a"] },
                         { "start": "{{start}}", "end": "{{end}}", "singers": ["b"] } ] }
            """;

        var catalog = SongPartCatalog.Parse(Doc(song), out var errors);

        Assert.Single(errors);
        Assert.Equal(TimeSpan.FromSeconds(10), Assert.Single(Assert.Single(catalog.Songs).Parts).Start);
    }

    [Fact]
    public void OverflowingMinutesInDuration_SkipsOnlySongWithoutThrowing()
    {
        var songs = $$"""
            { "titles": ["Bad"], "duration": "{{OverflowingTime}}", "themeSingers": ["a"], "parts": [] },
            {{ValidSong}}
            """;

        var catalog = SongPartCatalog.Parse(Doc(songs), out var errors);

        Assert.Single(errors);
        Assert.Equal(["Song Title"], Assert.Single(catalog.Songs).Titles);
    }

    [Fact]
    public void OverflowingMinutesInPart_SkipsOnlyPartWithoutThrowing()
    {
        var song = $$"""
            { "titles": ["T"], "duration": "4:00.000", "themeSingers": ["a"],
              "parts": [ { "start": "0:01.000", "end": "{{OverflowingTime}}", "singers": ["a"] },
                         { "start": "0:03.000", "end": "0:04.000", "singers": ["a"] } ] }
            """;

        var catalog = SongPartCatalog.Parse(Doc(song), out var errors);

        Assert.Single(errors);
        Assert.Equal(TimeSpan.FromSeconds(3), Assert.Single(Assert.Single(catalog.Songs).Parts).Start);
    }

    [Theory]
    [InlineData("1:05.250", 65_250)]
    [InlineData("0:00.000", 0)]
    [InlineData("12:59.999", 779_999)]
    public void TryParseTime_AcceptsMinuteSecondMillisecond(string text, int expectedMs)
    {
        Assert.True(SongPartCatalog.TryParseTime(text, out var time));
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), time);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1:05")]
    [InlineData("1:5.000")]
    [InlineData("1:60.000")]
    [InlineData("1:05.25")]
    [InlineData("１:05.000")] // 全角数字
    [InlineData(" 1:05.000")]
    [InlineData(OverflowingTime)]
    public void TryParseTime_RejectsOtherFormats(string? text)
    {
        Assert.False(SongPartCatalog.TryParseTime(text, out _));
    }

    private static string SingersOnly(string singers) => $$"""{ "singers": { {{singers}} } }""";

    [Fact]
    public void TagNames_AreReadTrimmedAndOptional()
    {
        var catalog = SongPartCatalog.Parse(SingersOnly("""
            "m": { "kind": "member", "names": ["Member Mu"], "tagNames": [" Mu ", "Mu-chan"], "color": "#0000FF" },
            "a": { "kind": "unit", "names": ["Unit Alpha"], "color": "#FF0000" }
            """), out var errors);

        Assert.Empty(errors);
        Assert.Equal(["Mu", "Mu-chan"], catalog.Singers[0].TagNames);
        Assert.Empty(catalog.Singers[1].TagNames);
    }

    [Fact]
    public void TagNames_BlankEntries_AreDroppedWithOneErrorEach()
    {
        var catalog = SongPartCatalog.Parse(SingersOnly("""
            "m": { "kind": "member", "names": ["Member Mu"], "tagNames": ["", "Mu", " "], "color": "#0000FF" }
            """), out var errors);

        Assert.Equal(2, errors.Count);
        Assert.Equal(["Mu"], Assert.Single(catalog.Singers).TagNames);
    }

    [Fact]
    public void TagNames_AlreadyUsedByAnotherSinger_StayWithTheFirst()
    {
        // 比对前做 NFKC 并忽略大小写：全角的「ｒｈｏ」与「Rho」是同一个标签名
        var catalog = SongPartCatalog.Parse(SingersOnly("""
            "a": { "kind": "unit", "names": ["Unit Alpha"], "tagNames": ["Rho"], "color": "#FF0000" },
            "m": { "kind": "member", "names": ["Member Mu"], "tagNames": ["ｒｈｏ", "Mu"], "color": "#0000FF" }
            """), out var errors);

        Assert.Single(errors);
        Assert.Equal(["Rho"], catalog.Singers[0].TagNames);
        Assert.Equal(["Mu"], catalog.Singers[1].TagNames);
    }

    [Fact]
    public void TagNames_ChorusMarker_IsRejected()
    {
        var catalog = SongPartCatalog.Parse(SingersOnly("""
            "m": { "kind": "member", "names": ["Member Mu"], "tagNames": ["合", "Mu"], "color": "#0000FF" }
            """), out var errors);

        Assert.Single(errors);
        Assert.Equal(["Mu"], Assert.Single(catalog.Singers).TagNames);
    }

    [Fact]
    public void TagNames_NotAnArray_IsIgnoredButTheSingerIsKept()
    {
        var catalog = SongPartCatalog.Parse(SingersOnly("""
            "m": { "kind": "member", "names": ["Member Mu"], "tagNames": "Mu", "color": "#0000FF" }
            """), out var errors);

        Assert.Single(errors);
        Assert.Empty(Assert.Single(catalog.Singers).TagNames);
    }
}
