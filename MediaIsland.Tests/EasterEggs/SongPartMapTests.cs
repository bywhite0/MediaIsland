using Avalonia.Media;
using MediaIsland.Services.EasterEggs;
using Xunit;

namespace MediaIsland.Tests.EasterEggs;

public class SongPartMapTests
{
    private static readonly Color Red = Color.Parse("#FF0000");
    private static readonly Color Green = Color.Parse("#00FF00");
    private static readonly Color Blue = Color.Parse("#0000FF");
    private static readonly SongPartSinger A = new("a", SongPartSingerKind.Unit, ["Unit Alpha"], [], Red);
    private static readonly SongPartSinger B = new("b", SongPartSingerKind.Unit, ["Unit Beta"], [], Green);
    private static readonly SongPartSinger M = new("m", SongPartSingerKind.Member, ["Member Mu"], [], Blue);

    private static readonly SongPartSong Song = new(
        ["Song Title"],
        TimeSpan.FromMinutes(4),
        [A, B],
        [
            new SongPartSegment(S(10), S(20), [A]),
            new SongPartSegment(S(20), S(30), [A, B]),
            new SongPartSegment(S(40), S(50), [M])
        ]);

    private static readonly SongPartMap Map = new(Song);

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void StartIsInclusive_EndIsExclusive()
    {
        Assert.Equal([A], Map.SingersAt(S(10)));
        Assert.Equal([A], Map.SingersAt(S(19.999)));
        Assert.Equal([A, B], Map.SingersAt(S(20)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(9.999)]
    [InlineData(30)]
    [InlineData(35)]
    [InlineData(50)]
    [InlineData(600)]
    public void OutsideAnyPart_ReturnsEmptyList(double seconds)
    {
        var singers = Map.SingersAt(S(seconds));

        Assert.NotNull(singers);
        Assert.Empty(singers);
    }

    [Fact]
    public void MultiSingerPart_ReturnsAllSingersInOrder()
    {
        Assert.Equal([A, B], Map.SingersAt(S(25)));
    }

    [Fact]
    public void InsidePart_ReturnsThatSegmentsOwnList()
    {
        Assert.Same(Song.Parts[0].Singers, Map.SingersAt(S(11)));
        Assert.Same(Song.Parts[0].Singers, Map.SingersAt(S(18)));
    }

    [Fact]
    public void SongWithoutParts_AlwaysReturnsEmptyList()
    {
        var map = new SongPartMap(new SongPartSong(["T"], TimeSpan.FromMinutes(4), [A], []));

        Assert.Empty(map.SingersAt(S(10)));
    }
}
