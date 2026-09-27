using Xunit;

namespace MediaIsland.Tests.Infrastructure;

/// <summary>
/// 校验随插件发布的歌割り数据。数据只以用户提供的真实版本入库，入库前文件不存在，
/// 此时跳过而不是报绿——「没有数据」与「数据正确」不是一回事。
/// 文件由测试项目链接到输出目录，路径不依赖仓库布局。
/// </summary>
public sealed class ShippedSongPartsFactAttribute : FactAttribute
{
    public static readonly string ShippedPath =
        Path.Combine(AppContext.BaseDirectory, "EasterEggs", "song-parts.json");

    public ShippedSongPartsFactAttribute()
    {
        if (!File.Exists(ShippedPath))
        {
            Skip = "尚未提供真实歌割り数据（MediaIsland/Assets/EasterEggs/song-parts.json）";
        }
    }
}
