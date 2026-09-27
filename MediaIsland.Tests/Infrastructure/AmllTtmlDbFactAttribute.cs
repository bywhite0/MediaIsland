using Xunit;

namespace MediaIsland.Tests.Infrastructure;

/// <summary>
/// 需要本地 AMLL TTML DB 克隆（https://github.com/Steve-xmh/amll-ttml-db）的测试。
/// 默认跳过；设 MEDIAISLAND_AMLL_TTML_DB=&lt;克隆根目录&gt; 后启用。
///
/// 变量值是路径而不是「1」，所以不走 <see cref="ExternalConditionGate"/>。
/// 随附数据不存在时同样跳过：没有数据就无从判断标签能否识别。
/// </summary>
public sealed class AmllTtmlDbFactAttribute : FactAttribute
{
    public const string Variable = "MEDIAISLAND_AMLL_TTML_DB";

    public AmllTtmlDbFactAttribute()
    {
        if (RawLyricsFolder is null)
        {
            Skip = $"未指向 AMLL TTML DB。设 {Variable}=<amll-ttml-db 根目录> 后重跑";
        }
        else if (!File.Exists(ShippedSongPartsFactAttribute.ShippedPath))
        {
            Skip = "尚未提供真实歌割り数据（MediaIsland/Assets/EasterEggs/song-parts.json）";
        }
    }

    public static string? RawLyricsFolder { get; } = Resolve(Environment.GetEnvironmentVariable(Variable));

    private static string? Resolve(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        var folder = Path.Combine(root.Trim(), "raw-lyrics");
        return Directory.Exists(folder) ? folder : null;
    }
}
