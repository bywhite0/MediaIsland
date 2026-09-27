using Avalonia.Media;
using MediaIsland.Controls;
using MediaIsland.Services.EasterEggs;
using MediaIsland.Services.Media;
using MediaIsland.Tests.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace MediaIsland.Tests.EasterEggs;

public class SongPartServiceTests
{
    private const string ValidJson = """
        { "groupAliases": ["Group X"],
          "singers": { "a": { "kind": "unit", "names": ["Unit Alpha"], "color": "#FF0000" },
                       "b": { "kind": "unit", "names": ["Unit Beta"], "color": "#00FF00" } },
          "songs": [ { "titles": ["Song Title"], "duration": "4:00.000", "themeSingers": ["a"],
                       "parts": [ { "start": "0:10.000", "end": "0:20.000", "singers": ["a"] },
                                  { "start": "0:30.000", "end": "0:40.000", "singers": ["a", "b"] } ] } ] }
        """;

    private static readonly Color Red = Color.Parse("#FF0000");
    private static readonly Color Green = Color.Parse("#00FF00");

    private static MediaInfo Media(string title, string artist, TimeSpan duration) => new(
        "test.exe", title, artist, null, TimeSpan.Zero, duration,
        new MediaPlaybackInfo(MediaPlaybackState.Playing), null, null);

    private static Func<TimeSpan, LyricsOutlineStyle?> MatchedResolver()
    {
        var service = new SongPartService(() => ValidJson, null);
        var resolver = service.OutlineResolverFor(service.Match(Media("Song Title", "Group X", TimeSpan.FromMinutes(4))));

        Assert.NotNull(resolver);
        return resolver;
    }

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void MissingResource_IsANormalStateWithoutWarnings()
    {
        var logger = new ListLogger();

        var service = new SongPartService(() => null, logger);

        Assert.Empty(service.Catalog.Songs);
        Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Warning);
        Assert.IsType<SongPartMatch.NoMatch>(service.Match(Media("Song Title", "Group X", TimeSpan.FromMinutes(4))));
    }

    [Fact]
    public void ThrowingReader_FallsBackToEmptyAndWarns()
    {
        var logger = new ListLogger();

        var service = new SongPartService(() => throw new IOException("boom"), logger);

        Assert.Empty(service.Catalog.Songs);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Exception is IOException);
    }

    // 普通字符串字面量里的 \uD800 是真正的孤立代理码元（不是 JSON 转义）：
    // JsonDocument 转码为 UTF-8 时抛 ArgumentException，不在 Parse 自己接住的异常之列
    [Fact]
    public void UnexpectedParseFailure_FallsBackToEmptyAndWarnsOnce()
    {
        var logger = new ListLogger();

        var service = new SongPartService(() => "{ \"groupAliases\": [\"\uD800\"] }", logger);

        Assert.Same(SongPartCatalog.Empty, service.Catalog);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.StartsWith("[歌词:彩蛋] ", entry.Message);
        Assert.IsAssignableFrom<ArgumentException>(entry.Exception);
    }

    [Fact]
    public void DataErrors_AreEachLoggedAsWarnings()
    {
        var logger = new ListLogger();

        _ = new SongPartService(() => """{ "groupAliases": ["", " "] }""", logger);

        Assert.Equal(2, logger.Entries.Count(e => e.Level == LogLevel.Warning));
        Assert.All(logger.Entries, e => Assert.StartsWith("[歌词:彩蛋] ", e.Message));
    }

    [Fact]
    public void NullMedia_DoesNotMatch()
    {
        var service = new SongPartService(() => ValidJson, null);

        Assert.IsType<SongPartMatch.NoMatch>(service.Match(null));
    }

    [Fact]
    public void Resolver_IsStablePerSongAndResolvesParts()
    {
        var service = new SongPartService(() => ValidJson, null);
        var media = Media("Song Title", "Group X", TimeSpan.FromMinutes(4));

        var first = service.OutlineResolverFor(service.Match(media));
        var second = service.OutlineResolverFor(service.Match(media));

        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.NotNull(first(TimeSpan.FromSeconds(15)));
        Assert.Null(first(TimeSpan.FromSeconds(25)));
    }

    [Fact]
    public void Resolver_AppearsOnceDurationArrives()
    {
        // SMTC 常先推属性、后推时间线，首次拿到的时长是 0
        var service = new SongPartService(() => ValidJson, null);

        Assert.Null(service.OutlineResolverFor(service.Match(Media("Song Title", "Group X", TimeSpan.Zero))));
        Assert.NotNull(service.OutlineResolverFor(service.Match(Media("Song Title", "Group X", TimeSpan.FromMinutes(4)))));
    }

    [Fact]
    public void Resolver_IsNullForMismatchedDurationUnitAndNoMatch()
    {
        var service = new SongPartService(() => ValidJson, null);

        Assert.Null(service.OutlineResolverFor(service.Match(Media("Song Title", "Group X", TimeSpan.FromMinutes(2)))));
        Assert.Null(service.OutlineResolverFor(service.Match(Media("Other", "Unit Alpha", TimeSpan.FromMinutes(4)))));
        Assert.Null(service.OutlineResolverFor(SongPartMatch.NoMatch.Instance));
    }

    [Fact]
    public void Resolver_SingleSingerPart_UsesThatColorAndTintsGlow()
    {
        var style = MatchedResolver()(S(15));

        Assert.NotNull(style);
        Assert.Equal([Red], style.Colors);
        Assert.Equal(Red, style.GlowTint);
    }

    [Fact]
    public void Resolver_MultiSingerPart_KeepsSingerOrderAndLeavesGlowUntinted()
    {
        var style = MatchedResolver()(S(35));

        Assert.NotNull(style);
        Assert.Equal([Red, Green], style.Colors);
        Assert.Null(style.GlowTint);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(25)]
    [InlineData(40)]
    public void Resolver_Gap_ReturnsNull(double seconds)
    {
        Assert.Null(MatchedResolver()(S(seconds)));
    }

    [Fact]
    public void Resolver_SamePart_ReturnsSameStyleInstance()
    {
        // 渲染器按引用缓存画刷，同一区间内换了实例就会每帧重建
        var resolve = MatchedResolver();
        var solo = resolve(S(11));
        var chorus = resolve(S(31));

        Assert.NotNull(solo);
        Assert.NotNull(chorus);
        Assert.Same(solo, resolve(S(18)));
        Assert.Same(chorus, resolve(S(39)));
    }

    [ShippedSongPartsFact]
    public void ShippedData_ParsesWithoutErrors()
    {
        var catalog = SongPartCatalog.Parse(File.ReadAllText(ShippedSongPartsFactAttribute.ShippedPath), out var errors);

        Assert.Empty(errors);
        Assert.NotEmpty(catalog.Songs);
        Assert.All(catalog.Songs, song => Assert.NotEmpty(song.Parts));
    }

    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception), exception));
    }
}
