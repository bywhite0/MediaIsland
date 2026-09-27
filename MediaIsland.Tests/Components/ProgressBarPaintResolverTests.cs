using Avalonia.Media;
using MediaIsland.Helpers;
using MediaIsland.Models;
using MediaIsland.Services.EasterEggs;
using Xunit;

namespace MediaIsland.Tests.Components;

public class ProgressBarPaintResolverTests
{
    private static readonly Color Red = Color.Parse("#FF0000");
    private static readonly Color Green = Color.Parse("#00FF00");
    private static readonly Color Cover = Color.Parse("#123456");
    private static readonly SongPartSinger A = new("a", SongPartSingerKind.Unit, ["Unit Alpha"], [], Red);
    private static readonly SongPartSinger B = new("b", SongPartSingerKind.Unit, ["Unit Beta"], [], Green);

    private static SongPartMatch Song(params SongPartSinger[] theme) =>
        new SongPartMatch.Song(new SongPartSong(["T"], TimeSpan.FromMinutes(4), theme, []), PartsEnabled: false);

    [Theory]
    [InlineData(ProgressBarColorMode.ClassIslandTheme)]
    [InlineData(ProgressBarColorMode.CoverTheme)]
    public void Song_UsesThemeColorsRegardlessOfMode(ProgressBarColorMode mode)
    {
        Assert.Equal([Red, Green], ProgressBarPaintResolver.Resolve(Song(A, B), mode, Cover));
    }

    [Fact]
    public void SongWithSingleThemeSinger_IsSolid()
    {
        Assert.Equal([Red], ProgressBarPaintResolver.Resolve(Song(A), ProgressBarColorMode.ClassIslandTheme, null));
    }

    [Theory]
    [InlineData(ProgressBarColorMode.ClassIslandTheme)]
    [InlineData(ProgressBarColorMode.CoverTheme)]
    public void Unit_UsesUnitColorRegardlessOfMode(ProgressBarColorMode mode)
    {
        Assert.Equal([Green], ProgressBarPaintResolver.Resolve(new SongPartMatch.Unit(B), mode, Cover));
    }

    [Fact]
    public void NoMatch_ThemeMode_ClearsLocalValue()
    {
        Assert.Null(ProgressBarPaintResolver.Resolve(SongPartMatch.NoMatch.Instance, ProgressBarColorMode.ClassIslandTheme, Cover));
    }

    [Fact]
    public void NoMatch_CoverMode_UsesCoverColor()
    {
        Assert.Equal([Cover], ProgressBarPaintResolver.Resolve(SongPartMatch.NoMatch.Instance, ProgressBarColorMode.CoverTheme, Cover));
    }

    [Fact]
    public void NoMatch_CoverModeWithoutCover_ClearsLocalValue()
    {
        Assert.Null(ProgressBarPaintResolver.Resolve(SongPartMatch.NoMatch.Instance, ProgressBarColorMode.CoverTheme, null));
    }
}
