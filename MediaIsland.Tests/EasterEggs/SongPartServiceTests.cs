using Avalonia.Media;
using MediaIsland.Controls;
using MediaIsland.Services.EasterEggs;
using MediaIsland.Services.Lyrics.Models;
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

    private const string TaggedJson = """
        { "groupAliases": ["Group X"],
          "singers": { "m": { "kind": "member", "names": ["Member Mu"], "tagNames": ["Mu"], "color": "#FF0000" },
                       "n": { "kind": "member", "names": ["Member Nu"], "tagNames": ["Nu"], "color": "#00FF00" } },
          "songs": [ { "titles": ["Song Title"], "duration": "4:00.000", "themeSingers": ["m"],
                       "parts": [ { "start": "0:10.000", "end": "0:20.000", "singers": ["m"] } ] } ] }
        """;

    // 每个字一个词、一秒
    private static LyricsLine TaggedLine(double start, string text, string? translation, bool background = false) =>
        new(
            S(start),
            S(start + text.Length),
            text,
            text.Select((ch, i) => new LyricsWord(S(start + i), S(start + i + 1), ch.ToString())).ToArray(),
            translation,
            IsBackground: background);

    private static MediaInfo OtherSong(string artist = "Group X") => Media("Other Song", artist, TimeSpan.FromMinutes(3));

    [Fact]
    public void Outlines_TagPath_ColorsEachLineFromItsTags()
    {
        var service = new SongPartService(() => TaggedJson, null);
        var before = TaggedLine(0, "あい", "plain");
        var solo = TaggedLine(10, "かき", "【Mu】x");
        var duo = TaggedLine(20, "さし", "【Mu/Nu】y");
        var carried = TaggedLine(30, "たち", null);
        var background = TaggedLine(32, "なに", "【Nu】z", background: true);
        var untaggedBackground = TaggedLine(35, "はひ", "w", background: true);

        var resolvers = service.OutlineResolversFor(OtherSong(), [before, solo, duo, carried, background, untaggedBackground]);

        Assert.NotNull(resolvers);
        Assert.Null(resolvers(before));
        Assert.Equal([Green], resolvers(background)?.Invoke(S(32))?.Colors);
        Assert.Null(resolvers(untaggedBackground));
        var soloStyle = resolvers(solo)?.Invoke(S(10));
        Assert.NotNull(soloStyle);
        Assert.Equal([Red], soloStyle.Colors);
        Assert.Equal(Red, soloStyle.GlowTint);
        var duoStyle = resolvers(duo)?.Invoke(S(20));
        Assert.NotNull(duoStyle);
        Assert.Equal([Red, Green], duoStyle.Colors);
        Assert.Null(duoStyle.GlowTint);
        Assert.Same(duoStyle, resolvers(carried)?.Invoke(S(30)));
    }

    [Fact]
    public void Outlines_MidLineSwitch_ResolvesByTime()
    {
        var service = new SongPartService(() => TaggedJson, null);
        var mixed = TaggedLine(10, "あいう漢字", "xx【Nu】yy");

        var resolve = service.OutlineResolversFor(OtherSong(), [TaggedLine(0, "かき", "【Mu】"), mixed])?.Invoke(mixed);

        Assert.NotNull(resolve);
        Assert.Equal([Red], resolve(S(9))?.Colors); // 早于第一段时取第一段
        Assert.Equal([Red], resolve(S(12.5))?.Colors);
        Assert.Equal([Green], resolve(S(13))?.Colors);
    }

    [Fact]
    public void Outlines_TagPath_NeedsAGroupArtist()
    {
        var service = new SongPartService(() => TaggedJson, null);

        Assert.Null(service.OutlineResolversFor(OtherSong("Someone Else"), [TaggedLine(0, "かき", "【Mu】x")]));
    }

    [Fact]
    public void Outlines_BuiltInTableWinsOverTags()
    {
        var service = new SongPartService(() => TaggedJson, null);
        var media = Media("Song Title", "Group X", TimeSpan.FromMinutes(4));
        var line = TaggedLine(0, "かき", "【Nu】x");

        var resolvers = service.OutlineResolversFor(media, [line]);

        Assert.NotNull(resolvers);
        Assert.Same(service.OutlineResolverFor(service.Match(media)), resolvers(line));
    }

    [Fact]
    public void Outlines_BuiltInTable_LeavesBackgroundLinesUncolored()
    {
        // 内置表按时间查到的是主唱，拿来给和声行上色会错；和声行自带的标签也不越过内置表
        var service = new SongPartService(() => TaggedJson, null);
        var media = Media("Song Title", "Group X", TimeSpan.FromMinutes(4));
        var background = TaggedLine(12, "かき", "【Nu】x", background: true);

        var resolvers = service.OutlineResolversFor(media, [TaggedLine(10, "あい", null), background]);

        Assert.NotNull(resolvers);
        Assert.Null(resolvers(background));
    }

    [Fact]
    public void Outlines_SameInputs_ReturnTheSameInstance()
    {
        var service = new SongPartService(() => TaggedJson, null);
        var media = OtherSong();
        IReadOnlyList<LyricsLine> lines = [TaggedLine(0, "かき", "【Mu】x")];

        Assert.Same(service.OutlineResolversFor(media, lines), service.OutlineResolversFor(media, lines));
    }

    [Fact]
    public void Outlines_NewMediaInstanceForTheSameLyrics_ReusesParsedTags()
    {
        // 每次时间线事件都会带来新的 MediaInfo 实例，不能因此每秒重扫全曲
        var service = new SongPartService(() => TaggedJson, null);
        var line = TaggedLine(0, "かき", "【Mu】x");
        IReadOnlyList<LyricsLine> lines = [line];

        var first = service.OutlineResolversFor(OtherSong(), lines);
        var second = service.OutlineResolversFor(OtherSong(), lines);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Same(first(line), second(line));
    }

    [Fact]
    public void Outlines_NewLyricsForTheSameMedia_AreRecomputed()
    {
        var service = new SongPartService(() => TaggedJson, null);
        var media = OtherSong();
        var nuLine = TaggedLine(0, "かき", "【Nu】x");

        _ = service.OutlineResolversFor(media, [TaggedLine(0, "かき", "【Mu】x")]);
        var resolvers = service.OutlineResolversFor(media, [nuLine]);

        Assert.Equal([Green], resolvers?.Invoke(nuLine)?.Invoke(S(0))?.Colors);
    }

    [Fact]
    public void Outlines_SameLyricsNewMedia_ReevaluatesTheArtistGate()
    {
        // MediaLink 接收端与外部注入先送到歌词、后送到媒体，同一份歌词换了媒体要重新判定艺人
        var service = new SongPartService(() => TaggedJson, null);
        IReadOnlyList<LyricsLine> lines = [TaggedLine(0, "かき", "【Mu】x")];

        Assert.Null(service.OutlineResolversFor(OtherSong("Someone Else"), lines));
        Assert.NotNull(service.OutlineResolversFor(OtherSong(), lines));
    }

    [Fact]
    public void Outlines_NothingToColor_ReturnsNull()
    {
        var service = new SongPartService(() => TaggedJson, null);

        Assert.Null(service.OutlineResolversFor(OtherSong(), [TaggedLine(0, "かき", "plain")]));
        Assert.Null(service.OutlineResolversFor(OtherSong(), null));
        Assert.Null(service.OutlineResolversFor(null, [TaggedLine(0, "かき", "【Mu】x")]));
    }

    [Fact]
    public void Outlines_EmptySegment_ResolvesToNull()
    {
        // 前面没有可延续的标签，标签前那一段不描边
        var service = new SongPartService(() => TaggedJson, null);
        var line = TaggedLine(10, "あいう漢字", "xx【Mu】yy");

        var resolve = service.OutlineResolversFor(OtherSong(), [line])?.Invoke(line);

        Assert.NotNull(resolve);
        Assert.Null(resolve(S(10)));
        Assert.Equal([Red], resolve(S(13))?.Colors);
    }

    [Fact]
    public void Outlines_ChorusWithNoNamedMembers_ReturnsNull()
    {
        // 全曲没有具名标签时合唱成员为空，没有可描边的行
        var service = new SongPartService(() => TaggedJson, null);

        Assert.Null(service.OutlineResolversFor(OtherSong(), [TaggedLine(0, "かき", "【合】x")]));
    }

    [Fact]
    public void Outlines_SongEntryWithoutParts_DoesNotShadowTags()
    {
        // 没有 parts 的条目只给进度条用，描边仍取标签
        const string json = """
            { "groupAliases": ["Group X"],
              "singers": { "m": { "kind": "member", "names": ["Member Mu"], "tagNames": ["Mu"], "color": "#FF0000" },
                           "n": { "kind": "member", "names": ["Member Nu"], "tagNames": ["Nu"], "color": "#00FF00" } },
              "songs": [ { "titles": ["Song Title"], "duration": "4:00.000", "themeSingers": ["m"], "parts": [] } ] }
            """;
        var service = new SongPartService(() => json, null);
        var media = Media("Song Title", "Group X", TimeSpan.FromMinutes(4));
        var line = TaggedLine(0, "かき", "【Nu】x");

        Assert.Null(service.OutlineResolverFor(service.Match(media)));
        Assert.Equal([Green], service.OutlineResolversFor(media, [line])?.Invoke(line)?.Invoke(S(0))?.Colors);
    }

    // 只断言数量与种类，不照抄真实名字与颜色：数据文件本身是唯一来源
    [ShippedSongPartsFact]
    public void ShippedData_ParsesWithoutErrors()
    {
        var catalog = SongPartCatalog.Parse(File.ReadAllText(ShippedSongPartsFactAttribute.ShippedPath), out var errors);

        Assert.Empty(errors);
        Assert.Equal(6, catalog.GroupAliases.Count);
        Assert.Equal(4, catalog.Singers.Count(s => s.Kind == SongPartSingerKind.Unit));
        var members = catalog.Singers.Where(s => s.Kind == SongPartSingerKind.Member).ToList();
        Assert.Equal(11, members.Count);
        Assert.All(members, member => Assert.NotEmpty(member.TagNames));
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
