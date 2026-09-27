using Avalonia.Media;

namespace MediaIsland.Controls;

/// <summary>
/// 逐字歌词外环的颜色。多色时横向渐变；辉光是逐字位图，没法合理套渐变，所以只在单色时染色。
/// </summary>
public sealed record LyricsOutlineStyle(IReadOnlyList<Color> Colors)
{
    public Color? GlowTint => Colors.Count == 1 ? Colors[0] : null;
}
