using Avalonia.Media;
using MediaIsland.Models;
using MediaIsland.Services.EasterEggs;

namespace MediaIsland.Helpers;

/// <summary>
/// 进度条取色：彩蛋优先于用户的颜色模式。返回颜色而非画刷，测试里便不必构造画刷。
/// null 表示清除本地值，沿用 ClassIsland 主题强调色。
/// </summary>
public static class ProgressBarPaintResolver
{
    public static IReadOnlyList<Color>? Resolve(SongPartMatch match, ProgressBarColorMode mode, Color? coverColor) =>
        match switch
        {
            SongPartMatch.Song song => song.Value.ThemeSingers.Select(s => s.Color).ToArray(),
            SongPartMatch.Unit unit => new[] { unit.Singer.Color },
            _ => mode == ProgressBarColorMode.CoverTheme && coverColor is { } cover ? new[] { cover } : null
        };
}
