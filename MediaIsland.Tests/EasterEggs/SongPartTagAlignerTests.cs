using MediaIsland.Services.EasterEggs;
using MediaIsland.Services.Lyrics.Models;
using Xunit;

namespace MediaIsland.Tests.EasterEggs;

public class SongPartTagAlignerTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    // 每个词 1 秒，首尾相接
    private static LyricsWord[] Uniform(params string[] texts) =>
        texts.Select((text, i) => new LyricsWord(S(i), S(i + 1), text)).ToArray();

    [Fact]
    public void SinglePiece_OwnsEveryWord()
    {
        Assert.Equal([0, 0, 0], SongPartTagAligner.AssignPieces(Uniform("あ", "い", "う"), [0], 5));
    }

    [Fact]
    public void NoWords_ReturnsEmpty()
    {
        Assert.Empty(SongPartTagAligner.AssignPieces([], [0, 2], 4));
    }

    [Fact]
    public void MidLineTag_SnapsToTheWordWhereKanjiFollowsHiragana()
    {
        // 按字符比例目标落在「は」附近，吸附到「青」（平假名接汉字的候选起点），不劈开词
        var words = Uniform("き", "ょ", "う", "は", "青", "空", "だ");

        Assert.Equal([0, 0, 0, 0, 1, 1, 1], SongPartTagAligner.AssignPieces(words, [0, 5], 13));
    }

    [Fact]
    public void MidLineTag_CanSnapToTheWordAfterPunctuation()
    {
        var words = Uniform("あ", "し", "た", "見", "え", "る", "…", "ま", "た", "ね");

        Assert.Equal([0, 0, 0, 1, 1, 1, 1, 2, 2, 2], SongPartTagAligner.AssignPieces(words, [0, 3, 8], 13));
    }

    [Fact]
    public void SpaceChunks_MapOneToOne_WhenTheTimeProportionAgrees()
    {
        // 前一段唱得快、后一段唱得慢：时间比例落在第二段的段起点上，佐证一一对应
        var fast = new[] { "全", "力", "疾", "走", "し", "続", "け", "て " }
            .Select((text, i) => new LyricsWord(S(i * 0.25), S(i * 0.25 + 0.25), text));
        var slow = new[] { "ま", "た", "明", "日", "ね", "ま", "で" }
            .Select((text, i) => new LyricsWord(S(2 + i * 0.5), S(2.5 + i * 0.5), text));
        var words = fast.Concat(slow).ToArray();

        Assert.Equal(
            [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1],
            SongPartTagAligner.AssignPieces(words, [0, 6], 16));
    }

    [Fact]
    public void SpaceChunks_SameWordsWithoutTimeEvidence_FallBackToCharacterProportion()
    {
        // 同一组词，但时长均匀：时间不再佐证段对应，改按字符比例吸附到「続」
        var words = Uniform("全", "力", "疾", "走", "し", "続", "け", "て ", "ま", "た", "明", "日", "ね", "ま", "で");

        Assert.Equal(
            [0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1],
            SongPartTagAligner.AssignPieces(words, [0, 6], 16));
    }

    [Fact]
    public void SpaceChunks_EqualCountButTimeDisagrees_UseCharacterProportion()
    {
        // 两段对两个片段，但后一个片段只对应末尾一小截：切在「行」而不是第二段段首
        var words = Uniform("ア", "イ", "ウ", "エ", "の", "森", "だ", "っ", "て ", "今", "日", "明", "さ", "行", "こ", "う");

        Assert.Equal(
            [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1],
            SongPartTagAligner.AssignPieces(words, [0, 12], 16));
    }

    [Fact]
    public void SpaceChunks_CountDiffers_SnapToTheNearestChunkStart()
    {
        var words = Uniform("空", "海 ", "見", "た", "も", "の", "だ", "か", "ら ", "道", "を", "行", "け", "ば", "い", "い");

        Assert.Equal(
            [0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1],
            SongPartTagAligner.AssignPieces(words, [0, 10], 18));
    }

    [Fact]
    public void LaterPieceWithTheSameStart_TakesOver()
    {
        // 「【甲】【乙】文字」：两个标签都在偏移 0，后一个覆盖前一个
        Assert.Equal([1, 1, 1], SongPartTagAligner.AssignPieces(Uniform("あ", "い", "う"), [0, 0], 3));
    }

    [Fact]
    public void CharacterProportion_TieGoesToTheEarlierCandidate()
    {
        // 目标 0.5 × 7 = 3.5，与候选「青」(2) 和「森」(5) 等距：取靠前的「青」
        var words = Uniform("あ", "い", "青", "う", "え", "森", "お");

        Assert.Equal([0, 0, 1, 1, 1, 1, 1], SongPartTagAligner.AssignPieces(words, [0, 5], 10));
    }

    [Fact]
    public void TagOnlyTranslation_DoesNotDivideByZero()
    {
        Assert.Equal([1, 1], SongPartTagAligner.AssignPieces(Uniform("あ", "い"), [0, 0], 0));
    }
}
