using MediaIsland.Services.Lyrics.Models;

namespace MediaIsland.Services.EasterEggs;

/// <summary>
/// 把译文里的行中标签对到原文的词上。译文与原文语序不一定一致，只能靠两种弱信号近似：
/// 原文空格分出的段与译文片段一一对应（须有时间比例佐证），否则按字符比例吸附到最近的
/// 候选起点（段起点、平假名接汉字/片假名/字母数字、标点之后）。规则与实测依据见设计 §4.3。
/// </summary>
internal static class SongPartTagAligner
{
    private enum CharClass
    {
        Hiragana,
        Katakana,
        Kanji,
        LetterOrDigit,
        Whitespace,
        Punctuation
    }

    public static int[] AssignPieces(IReadOnlyList<LyricsWord> words, IReadOnlyList<int> pieceOffsets, int translationLength)
    {
        var owners = new int[words.Count];
        if (words.Count == 0 || pieceOffsets.Count == 0)
        {
            return owners;
        }

        // 重建原文：各词去掉首尾空白后拼接，每个段起点（词 0 除外）前补一个空格；两侧都数空白
        var chunkStarts = new List<int>();
        var candidates = new List<int>();
        var offsets = new int[words.Count];
        var position = 0;
        for (var i = 0; i < words.Count; i++)
        {
            var isChunkStart = i == 0 || IsChunkStart(words[i - 1].Text, words[i].Text);
            if (isChunkStart)
            {
                chunkStarts.Add(i);
                if (i > 0)
                {
                    position++;
                }
            }

            if (isChunkStart || IsPhraseStart(words[i - 1].Text, words[i].Text))
            {
                candidates.Add(i);
            }

            offsets[i] = position;
            position += words[i].Text.Trim().Length;
        }

        var total = position;
        var firstTicks = (double)words[0].StartTime.Ticks;
        var spanTicks = words[^1].EndTime.Ticks - firstTicks;

        double Fraction(int piece) =>
            translationLength <= 0 ? 0 : (double)pieceOffsets[piece] / translationLength;

        int NearestByChars(double fraction) =>
            Nearest(candidates, i => offsets[i], fraction * total);

        int NearestByTime(double fraction) =>
            Nearest(candidates, i => words[i].StartTime.Ticks, firstTicks + (fraction * spanTicks));

        var pieces = pieceOffsets.Count;
        var useChunks = chunkStarts.Count >= 2 && chunkStarts.Count == pieces;
        for (var k = 1; useChunks && k < pieces; k++)
        {
            useChunks = NearestByTime(Fraction(k)) == chunkStarts[k];
        }

        var starts = new int[pieces];
        for (var k = 1; k < pieces; k++)
        {
            starts[k] = pieceOffsets[k] == 0 ? 0 : useChunks ? chunkStarts[k] : NearestByChars(Fraction(k));
        }

        // 每个片段延续到下一个更晚的起点；起点不晚于前者的后一个片段覆盖前者
        for (var k = 0; k < pieces; k++)
        {
            var end = words.Count;
            for (var later = k + 1; later < pieces; later++)
            {
                if (starts[later] > starts[k])
                {
                    end = starts[later];
                    break;
                }
            }

            for (var w = starts[k]; w < end; w++)
            {
                owners[w] = k;
            }
        }

        return owners;
    }

    // 距离相等时取靠前的候选
    private static int Nearest(List<int> candidates, Func<int, double> positionOf, double target)
    {
        var best = candidates[0];
        var bestDistance = Math.Abs(positionOf(best) - target);
        for (var c = 1; c < candidates.Count; c++)
        {
            var distance = Math.Abs(positionOf(candidates[c]) - target);
            if (distance < bestDistance)
            {
                best = candidates[c];
                bestDistance = distance;
            }
        }

        return best;
    }

    // native 解析器把词间空格附在前一词末尾；两种位置都认
    private static bool IsChunkStart(string previous, string current) =>
        (previous.Length > 0 && char.IsWhiteSpace(previous[^1])) ||
        (current.Length > 0 && char.IsWhiteSpace(current[0]));

    private static bool IsPhraseStart(string previous, string current)
    {
        var before = previous.TrimEnd();
        var after = current.TrimStart();
        if (before.Length == 0 || after.Length == 0)
        {
            return false;
        }

        var beforeClass = Classify(before[^1]);
        if (beforeClass == CharClass.Punctuation)
        {
            return true;
        }

        return beforeClass == CharClass.Hiragana &&
               Classify(after[0]) is CharClass.Kanji or CharClass.Katakana or CharClass.LetterOrDigit;
    }

    private static CharClass Classify(char ch)
    {
        if (ch is >= '\u3040' and <= '\u309F')
        {
            return CharClass.Hiragana;
        }

        if (ch is (>= '\u30A0' and <= '\u30FF') or (>= '\u31F0' and <= '\u31FF') or (>= '\uFF66' and <= '\uFF9F'))
        {
            return CharClass.Katakana;
        }

        if (ch is (>= '\u4E00' and <= '\u9FFF') or (>= '\u3400' and <= '\u4DBF') or '々' or '〆')
        {
            return CharClass.Kanji;
        }

        if (char.IsLetterOrDigit(ch))
        {
            return CharClass.LetterOrDigit;
        }

        return char.IsWhiteSpace(ch) ? CharClass.Whitespace : CharClass.Punctuation;
    }
}
