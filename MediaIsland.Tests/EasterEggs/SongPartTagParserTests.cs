using MediaIsland.Services.EasterEggs;
using MediaIsland.Services.Lyrics.Models;
using Xunit;

namespace MediaIsland.Tests.EasterEggs;

public class SongPartTagParserTests
{
    private static readonly SongPartCatalog Catalog = SongPartCatalog.Parse("""
        { "groupAliases": ["Group X"],
          "singers": {
            "a": { "kind": "unit", "names": ["Unit Alpha"], "color": "#FF0000" },
            "m": { "kind": "member", "names": ["Member Mu"], "tagNames": ["Mu"], "color": "#FF0000" },
            "n": { "kind": "member", "names": ["Member Nu"], "tagNames": ["Nu"], "color": "#00FF00" },
            "r": { "kind": "member", "names": ["Member Rho"], "tagNames": ["Rho"], "color": "#0000FF" } } }
        """, out _);

    private static SongPartSinger Mu => Catalog.Singers[1];

    private static SongPartSinger Nu => Catalog.Singers[2];

    private static SongPartSinger Rho => Catalog.Singers[3];

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    // 每个字一个词、一秒
    private static LyricsLine Line(double start, string text, string? translation, bool background = false) =>
        new(
            S(start),
            S(start + text.Length),
            text,
            text.Select((ch, i) => new LyricsWord(S(start + i), S(start + i + 1), ch.ToString())).ToArray(),
            translation,
            IsBackground: background);

    private static SongPartTagMap Parse(params LyricsLine[] lines)
    {
        var map = SongPartTagParser.Parse(lines, Catalog);
        Assert.NotNull(map);
        return map;
    }

    [Fact]
    public void NoTags_ReturnsNull()
    {
        Assert.Null(SongPartTagParser.Parse([Line(0, "あいう", "plain")], Catalog));
    }

    [Fact]
    public void OnlyUnresolvedTags_ReturnsNull()
    {
        Assert.Null(SongPartTagParser.Parse([Line(0, "あいう", "【Zeta】x")], Catalog));
    }

    [Fact]
    public void LineStartTag_ColorsTheWholeLine()
    {
        var line = Line(10, "あいう", "【Mu】x");

        var segment = Assert.Single(Parse(line).SegmentsFor(line));

        Assert.Equal(S(10), segment.Start);
        Assert.Same(Mu, Assert.Single(segment.Singers));
    }

    [Fact]
    public void Tag_CarriesAcrossUntaggedLines_AndNothingBeforeTheFirstTagIsColored()
    {
        var before = Line(0, "あい", "plain");
        var tagged = Line(5, "かき", "【Nu】x");
        var carried = Line(10, "さし", null);

        var map = Parse(before, tagged, carried);

        Assert.Empty(map.SegmentsFor(before));
        var segment = Assert.Single(map.SegmentsFor(carried));
        Assert.Equal(S(10), segment.Start);
        Assert.Same(Nu, Assert.Single(segment.Singers));
    }

    [Fact]
    public void UnresolvedTag_ClearsTheCarry_AndIsReported()
    {
        var first = Line(0, "あい", "【Mu】x");
        var unknown = Line(5, "かき", "【Zeta】y");
        var after = Line(10, "さし", null);

        var map = Parse(first, unknown, after);

        Assert.Empty(Assert.Single(map.SegmentsFor(after)).Singers);
        Assert.Equal(["Zeta"], map.UnresolvedTags);
    }

    [Fact]
    public void MultiNameTag_KeepsTagOrder_AndSharesOneListInstance()
    {
        var first = Line(0, "あい", "【Nu/Mu】x");
        var second = Line(5, "かき", "【Nu/Mu】y");

        var map = Parse(first, second);

        var singers = Assert.Single(map.SegmentsFor(first)).Singers;
        Assert.Equal([Nu, Mu], singers);
        Assert.Same(singers, Assert.Single(map.SegmentsFor(second)).Singers);
    }

    [Fact]
    public void Chorus_IsTheUnionOfTaggedMembers_InCatalogOrder()
    {
        var chorus = Line(10, "さし", "【合】z");

        var map = Parse(Line(0, "あい", "【Rho】x"), Line(5, "かき", "【Nu】y"), chorus);

        Assert.Equal([Nu, Rho], Assert.Single(map.SegmentsFor(chorus)).Singers);
    }

    [Fact]
    public void ChorusWithoutAnyNamedTag_HasNoColors()
    {
        var chorus = Line(0, "あい", "【合】x");

        Assert.Empty(Assert.Single(Parse(chorus).SegmentsFor(chorus)).Singers);
    }

    [Fact]
    public void ChorusMixedWithNames_IsUnresolved()
    {
        var mixed = Line(5, "かき", "【合/Mu】y");

        var map = Parse(Line(0, "あい", "【Mu】x"), mixed);

        Assert.Empty(Assert.Single(map.SegmentsFor(mixed)).Singers);
        Assert.Equal(["合/Mu"], map.UnresolvedTags);
    }

    [Fact]
    public void BackgroundLineTag_ColorsThatLine_AndDoesNotBreakTheCarry()
    {
        var background = Line(3, "かき", "【Nu】y", background: true);
        var after = Line(10, "さし", null);

        var map = Parse(Line(0, "あい", "【Mu】x"), background, after);

        var segment = Assert.Single(map.SegmentsFor(background));
        Assert.Equal(S(3), segment.Start);
        Assert.Same(Nu, Assert.Single(segment.Singers));
        Assert.Same(Mu, Assert.Single(Assert.Single(map.SegmentsFor(after)).Singers));
    }

    [Fact]
    public void UntaggedBackgroundLine_TakesNeitherTheCarryNorAnotherBackgroundTag()
    {
        var tagged = Line(3, "かき", "【Nu】y", background: true);
        var untagged = Line(6, "さし", "z", background: true);

        var map = Parse(Line(0, "あい", "【Mu】x"), tagged, untagged);

        Assert.Empty(map.SegmentsFor(untagged));
    }

    [Fact]
    public void BackgroundTextBeforeItsFirstTag_IsNotColored_AndMidLineTagSwitches()
    {
        var background = Line(10, "あいう漢字", "xx【Nu】yy", background: true);

        var map = Parse(Line(0, "かき", "【Mu】"), background);

        var segments = map.SegmentsFor(background);
        Assert.Equal(2, segments.Count);
        Assert.Equal(S(10), segments[0].Start);
        Assert.Empty(segments[0].Singers);
        Assert.Equal(S(13), segments[1].Start);
        Assert.Same(Nu, Assert.Single(segments[1].Singers));
    }

    [Fact]
    public void TagsOnlyOnBackgroundLines_StillProduceAMap()
    {
        var background = Line(3, "かき", "【Nu】y", background: true);

        var map = Parse(Line(0, "あい", null), background);

        Assert.Same(Nu, Assert.Single(Assert.Single(map.SegmentsFor(background)).Singers));
    }

    [Fact]
    public void UnresolvedBackgroundTag_IsReported_AndLeavesTheCarry()
    {
        var background = Line(3, "かき", "【Zeta】y", background: true);
        var after = Line(10, "さし", null);

        var map = Parse(Line(0, "あい", "【Mu】x"), background, after);

        Assert.Empty(Assert.Single(map.SegmentsFor(background)).Singers);
        Assert.Same(Mu, Assert.Single(Assert.Single(map.SegmentsFor(after)).Singers));
        Assert.Equal(["Zeta"], map.UnresolvedTags);
    }

    [Fact]
    public void Chorus_IncludesMembersNamedOnlyOnBackgroundLines()
    {
        var chorus = Line(10, "さし", "【合】z");

        var map = Parse(Line(0, "あい", "【Rho】x"), Line(3, "かき", "【Mu】y", background: true), chorus);

        Assert.Equal([Mu, Rho], Assert.Single(map.SegmentsFor(chorus)).Singers);
    }

    [Fact]
    public void LinesWithoutWords_AreIgnored()
    {
        var wordless = new LyricsLine(S(0), S(1), "あ", [], "【Mu】x");

        Assert.Null(SongPartTagParser.Parse([wordless, Line(5, "かき", null)], Catalog));
    }

    [Fact]
    public void FullWidthSlashCaseAndSpaces_AreTolerated()
    {
        var line = Line(0, "あい", "【 mu ／ ＮＵ 】x");

        Assert.Equal([Mu, Nu], Assert.Single(Parse(line).SegmentsFor(line)).Singers);
    }

    [Fact]
    public void MidLineTag_SwitchesAtTheAlignedWord_AndCarriesOn()
    {
        var mixed = Line(10, "あいう漢字", "xx【Nu】yy");
        var after = Line(20, "さし", null);

        var map = Parse(Line(0, "かき", "【Mu】"), mixed, after);

        var segments = map.SegmentsFor(mixed);
        Assert.Equal(2, segments.Count);
        Assert.Equal(S(10), segments[0].Start);
        Assert.Same(Mu, Assert.Single(segments[0].Singers));
        Assert.Equal(S(13), segments[1].Start);
        Assert.Same(Nu, Assert.Single(segments[1].Singers));
        Assert.Same(Nu, Assert.Single(Assert.Single(map.SegmentsFor(after)).Singers));
    }

    [Fact]
    public void TagOnlyTranslation_ColorsTheWholeLine()
    {
        var line = Line(0, "あいう", "【Mu】");

        Assert.Same(Mu, Assert.Single(Assert.Single(Parse(line).SegmentsFor(line)).Singers));
    }

    [Fact]
    public void LoneSurrogateInTranslation_DoesNotThrow()
    {
        Assert.Null(SongPartTagParser.Parse([Line(0, "あい", "【Mu\uD800】x")], Catalog));
    }
}
