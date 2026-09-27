using Avalonia.Media;
using MediaIsland.Services.EasterEggs;
using Xunit;

namespace MediaIsland.Tests.EasterEggs;

public class SongPartMatcherTests
{
    private static readonly SongPartSinger UnitAlpha = new("a", SongPartSingerKind.Unit, ["Unit Alpha"], [], Color.Parse("#FF0000"));
    private static readonly SongPartSinger UnitBeta = new("b", SongPartSingerKind.Unit, ["Unit Beta"], [], Color.Parse("#00FF00"));
    private static readonly SongPartSinger MemberMu = new("m", SongPartSingerKind.Member, ["Member Mu"], [], Color.Parse("#0000FF"));
    private static readonly TimeSpan SongDuration = TimeSpan.FromMinutes(4);

    private static readonly SongPartSong TheSong = new(["Song Title"], SongDuration, [UnitAlpha, UnitBeta], []);

    private static readonly SongPartCatalog Catalog = new(["Group X"], [UnitAlpha, UnitBeta, MemberMu], [TheSong]);

    private static SongPartMatch Match(string? title, string? artist, TimeSpan? duration = null) =>
        SongPartMatcher.Match(title, artist, duration ?? SongDuration, Catalog);

    [Fact]
    public void ExactTitleWithGroupArtist_MatchesSongWithPartsEnabled()
    {
        var match = Assert.IsType<SongPartMatch.Song>(Match("Song Title", "Group X"));

        Assert.Same(TheSong, match.Value);
        Assert.True(match.PartsEnabled);
    }

    [Theory]
    [InlineData("Song Title (Ver.2)")]
    [InlineData("Song Title - Ver.2")]
    [InlineData("Song Title（Ver.2）")]
    [InlineData("Song Title~Ver.2~")]
    [InlineData("Song Title～Ver.2～")]
    public void TitleWithSeparatorSuffix_MatchesSong(string title)
    {
        Assert.IsType<SongPartMatch.Song>(Match(title, "Group X"));
    }

    [Theory]
    [InlineData("Song Titles")]
    [InlineData("Song Title2")]
    [InlineData("Another Song Title")]
    public void TitleSharingOnlyAPrefix_DoesNotMatch(string title)
    {
        Assert.IsNotType<SongPartMatch.Song>(Match(title, "Group X"));
    }

    [Theory]
    [InlineData("  song title  ", "group x")]
    [InlineData("ＳＯＮＧ　ＴＩＴＬＥ", "Ｇｒｏｕｐ Ｘ")]
    public void CaseWidthAndWhitespaceDifferences_StillMatch(string title, string artist)
    {
        Assert.IsType<SongPartMatch.Song>(Match(title, artist));
    }

    [Fact]
    public void ArtistReportedAsFirstUnitOnly_StillMatchesSong()
    {
        // Spotify 只向 SMTC 提供第一个艺人
        var match = Assert.IsType<SongPartMatch.Song>(Match("Song Title", "Unit Alpha"));

        Assert.Same(TheSong, match.Value);
    }

    [Fact]
    public void ArtistContainingMemberName_MatchesSong()
    {
        Assert.IsType<SongPartMatch.Song>(Match("Song Title", "Member Mu, Someone Else"));
    }

    [Fact]
    public void SameTitleByUnrelatedArtist_DoesNotMatch()
    {
        Assert.IsType<SongPartMatch.NoMatch>(Match("Song Title", "Unrelated Band"));
    }

    [Fact]
    public void OtherSongByUnit_MatchesUnit()
    {
        var match = Assert.IsType<SongPartMatch.Unit>(Match("Other Song", "Unit Beta"));

        Assert.Same(UnitBeta, match.Singer);
    }

    [Fact]
    public void OtherSongByMemberOnly_DoesNotMatch()
    {
        Assert.IsType<SongPartMatch.NoMatch>(Match("Other Song", "Member Mu"));
    }

    [Fact]
    public void OtherSongByGroupOnly_DoesNotMatch()
    {
        Assert.IsType<SongPartMatch.NoMatch>(Match("Other Song", "Group X"));
    }

    [Theory]
    [InlineData(2000, true)]
    [InlineData(-2000, true)]
    [InlineData(2001, false)]
    [InlineData(-2001, false)]
    public void DurationTolerance_IsTwoSecondsInclusive(int deltaMs, bool expected)
    {
        var match = Assert.IsType<SongPartMatch.Song>(
            Match("Song Title", "Group X", SongDuration + TimeSpan.FromMilliseconds(deltaMs)));

        Assert.Equal(expected, match.PartsEnabled);
    }

    [Fact]
    public void UnknownDuration_DisablesParts()
    {
        var match = Assert.IsType<SongPartMatch.Song>(Match("Song Title", "Group X", TimeSpan.Zero));

        Assert.False(match.PartsEnabled);
    }

    [Theory]
    [InlineData(null, "Group X")]
    [InlineData("Song Title", null)]
    [InlineData("", "Group X")]
    [InlineData("Song Title", " ")]
    public void MissingTitleOrArtist_DoesNotMatch(string? title, string? artist)
    {
        Assert.IsType<SongPartMatch.NoMatch>(Match(title, artist));
    }

    [Fact]
    public void LoneSurrogateInArtist_StillMatchesSong()
    {
        Assert.IsType<SongPartMatch.Song>(Match("Song Title", "Group X\uD800"));
    }

    [Fact]
    public void LoneSurrogateInTitle_DoesNotThrow()
    {
        // 网页播放器截断 emoji 标题时会留下半个代理对
        Assert.Null(Record.Exception(() => Match("Song Title \uD83D", "Group X")));
    }

    [Fact]
    public void BlankNamesInCatalog_NeverMatchEverything()
    {
        // 目录本身会丢弃空名；这里防的是直接构造的目录
        var blankUnit = new SongPartSinger("x", SongPartSingerKind.Unit, [" "], [], Color.Parse("#FF0000"));
        var catalog = new SongPartCatalog([""], [blankUnit], [TheSong]);

        Assert.IsType<SongPartMatch.NoMatch>(
            SongPartMatcher.Match("Song Title", "Unrelated Band", SongDuration, catalog));
    }

    [Fact]
    public void EmptyCatalog_NeverMatches()
    {
        Assert.IsType<SongPartMatch.NoMatch>(
            SongPartMatcher.Match("Song Title", "Group X", SongDuration, SongPartCatalog.Empty));
    }

    private static readonly SongPartCatalog TaggedCatalog = SongPartCatalog.Parse("""
        { "groupAliases": ["Group X"],
          "singers": { "a": { "kind": "unit", "names": ["Unit Alpha"], "color": "#FF0000" },
                       "m": { "kind": "member", "names": ["Member Mu"], "tagNames": ["Mu"], "color": "#0000FF" } } }
        """, out _);

    [Theory]
    [InlineData("Group X", true)]
    [InlineData("ｇｒｏｕｐ ｘ feat. Someone", true)]
    [InlineData("Member Mu", true)]
    [InlineData("Unit Alpha", true)] // 播放器只报了小队名
    [InlineData("Mu", false)] // 标签名不参与艺人匹配
    [InlineData("Someone Else", false)]
    [InlineData(" ", false)]
    [InlineData(null, false)]
    public void IsGroupArtist_UsesAliasesAndFullNamesButNotTagNames(string? artist, bool expected)
    {
        Assert.Equal(expected, SongPartMatcher.IsGroupArtist(artist, TaggedCatalog));
    }

    [Fact]
    public void IsGroupArtist_EmptyCatalog_MatchesNothing()
    {
        Assert.False(SongPartMatcher.IsGroupArtist("Group X", SongPartCatalog.Empty));
    }
}
