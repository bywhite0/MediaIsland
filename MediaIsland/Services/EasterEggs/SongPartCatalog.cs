using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Media;

namespace MediaIsland.Services.EasterEggs;

public enum SongPartSingerKind
{
    Unit,
    Member
}

public sealed record SongPartSinger(
    string Id,
    SongPartSingerKind Kind,
    IReadOnlyList<string> Names,
    IReadOnlyList<string> TagNames,
    Color Color);

public sealed record SongPartSegment(TimeSpan Start, TimeSpan End, IReadOnlyList<SongPartSinger> Singers);

public sealed record SongPartSong(
    IReadOnlyList<string> Titles,
    TimeSpan Duration,
    IReadOnlyList<SongPartSinger> ThemeSingers,
    IReadOnlyList<SongPartSegment> Parts);

/// <summary>
/// 内置歌割り数据。数据由人手填，所以解析宽容：坏条目逐条跳过并记下原因，
/// 不因一处笔误让整份数据失效，也绝不抛异常影响插件加载。
/// </summary>
public sealed class SongPartCatalog
{
    // 只认 ASCII 数字：.NET 的 \d 也匹配全角数字，int.Parse 却不接受
    private static readonly Regex TimePattern = new(
        "^([0-9]+):([0-5][0-9])\\.([0-9]{3})$",
        RegexOptions.CultureInvariant);

    /// <summary>标签里的合唱标记；保留字，不能用作演唱者的标签名。</summary>
    internal const string ChorusTag = "合";

    public SongPartCatalog(
        IReadOnlyList<string> groupAliases,
        IReadOnlyList<SongPartSinger> singers,
        IReadOnlyList<SongPartSong> songs)
    {
        GroupAliases = groupAliases;
        Singers = singers;
        Songs = songs;
    }

    public static SongPartCatalog Empty { get; } = new([], [], []);

    public IReadOnlyList<string> GroupAliases { get; }

    public IReadOnlyList<SongPartSinger> Singers { get; }

    public IReadOnlyList<SongPartSong> Songs { get; }

    public static SongPartCatalog Parse(string json, out IReadOnlyList<string> errors)
    {
        var errorList = new List<string>();
        errors = errorList;
        if (string.IsNullOrWhiteSpace(json))
        {
            return Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errorList.Add("根节点必须是对象");
                return Empty;
            }

            // 缺席是正常状态；写了却不是数组才报错，ReadNames 对两者一律当作没有
            if (root.TryGetProperty("groupAliases", out var aliasesValue) &&
                aliasesValue.ValueKind != JsonValueKind.Array)
            {
                errorList.Add("groupAliases：必须是数组，已忽略");
            }

            var aliases = ReadNames(root, "groupAliases", "groupAliases", errorList);
            var singers = ReadSingers(root, errorList);
            var songs = ReadSongs(root, singers, errorList);
            return new SongPartCatalog(aliases, singers, songs);
        }
        // 属性名含孤立代理时，JsonDocument.Parse 照收，要到读名或按名查找才抛 InvalidOperationException；
        // 属性名是结构，坏了按整份损坏处理，此前记的条目级错误随目录一起作废
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            errorList.Clear();
            errorList.Add($"JSON 无法解析：{ex.Message}");
            return Empty;
        }
    }

    internal static bool TryParseTime(string? text, out TimeSpan time)
    {
        time = default;
        if (text is null)
        {
            return false;
        }

        var match = TimePattern.Match(text);
        if (!match.Success)
        {
            return false;
        }

        // 分钟段不限位数，超出 int 的按格式错误处理；秒和毫秒已被正则限住位数
        if (!int.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out var minutes))
        {
            return false;
        }

        time = TimeSpan.FromMinutes(minutes)
               + TimeSpan.FromSeconds(int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture))
               + TimeSpan.FromMilliseconds(int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture));
        return true;
    }

    private static List<string> ReadNames(JsonElement owner, string property, string where, List<string> errors)
    {
        var names = new List<string>();
        if (!owner.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return names;
        }

        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            // 空名必须丢弃：匹配用子串包含，空串会命中任何艺人
            var name = ReadString(item);
            if (string.IsNullOrWhiteSpace(name))
            {
                errors.Add($"{where}[{index}]：名称为空，已忽略");
            }
            else
            {
                names.Add(name.Trim());
            }

            index++;
        }

        return names;
    }

    private static List<SongPartSinger> ReadSingers(JsonElement root, List<string> errors)
    {
        var singers = new List<SongPartSinger>();
        if (!root.TryGetProperty("singers", out var map) || map.ValueKind != JsonValueKind.Object)
        {
            return singers;
        }

        // 标签名 → 占用它的演唱者 id；键按 SongPartMatcher.Normalize 归一化
        var claimedTagNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in map.EnumerateObject())
        {
            var where = $"singers.{property.Name}";
            var entry = property.Value;
            if (singers.Any(s => s.Id == property.Name))
            {
                errors.Add($"{where}：id 重复，已跳过");
                continue;
            }

            if (entry.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"{where}：必须是对象，已跳过");
                continue;
            }

            SongPartSingerKind kind;
            switch (GetString(entry, "kind"))
            {
                case "unit":
                    kind = SongPartSingerKind.Unit;
                    break;
                case "member":
                    kind = SongPartSingerKind.Member;
                    break;
                default:
                    errors.Add($"{where}：kind 必须是 unit 或 member，已跳过");
                    continue;
            }

            if (!Color.TryParse(GetString(entry, "color") ?? string.Empty, out var color))
            {
                errors.Add($"{where}：颜色无法解析，已跳过");
                continue;
            }

            var names = ReadNames(entry, "names", $"{where}.names", errors);
            if (names.Count == 0)
            {
                errors.Add($"{where}：names 为空，已跳过");
                continue;
            }

            var tagNames = ReadTagNames(entry, where, property.Name, claimedTagNames, errors);
            singers.Add(new SongPartSinger(property.Name, kind, names, tagNames, color));
        }

        return singers;
    }

    // 标签名单独成表：「梢」「泉」这类单字名若参与艺人子串匹配会误中别的艺人，只在【】里按全等识别
    private static List<string> ReadTagNames(
        JsonElement entry,
        string where,
        string owner,
        Dictionary<string, string> claimed,
        List<string> errors)
    {
        if (entry.TryGetProperty("tagNames", out var value) && value.ValueKind != JsonValueKind.Array)
        {
            errors.Add($"{where}.tagNames：必须是数组，已忽略");
            return [];
        }

        var tagNames = new List<string>();
        foreach (var name in ReadNames(entry, "tagNames", $"{where}.tagNames", errors))
        {
            var key = SongPartMatcher.Normalize(name);
            if (key == ChorusTag)
            {
                errors.Add($"{where}.tagNames：「{ChorusTag}」是合唱标记，不能用作名字，已忽略");
                continue;
            }

            if (claimed.TryGetValue(key, out var other))
            {
                errors.Add($"{where}.tagNames：「{name}」已被 {other} 使用，已忽略");
                continue;
            }

            claimed[key] = owner;
            tagNames.Add(name);
        }

        return tagNames;
    }

    private static List<SongPartSong> ReadSongs(JsonElement root, List<SongPartSinger> singers, List<string> errors)
    {
        var songs = new List<SongPartSong>();
        if (!root.TryGetProperty("songs", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return songs;
        }

        var byId = singers.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var index = 0;
        foreach (var entry in array.EnumerateArray())
        {
            var where = $"songs[{index++}]";
            if (entry.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"{where}：必须是对象，已跳过");
                continue;
            }

            var titles = ReadNames(entry, "titles", $"{where}.titles", errors);
            if (titles.Count == 0)
            {
                errors.Add($"{where}：titles 为空，已跳过");
                continue;
            }

            if (!TryParseTime(GetString(entry, "duration"), out var duration))
            {
                errors.Add($"{where}：duration 格式应为 m:ss.fff，已跳过");
                continue;
            }

            if (!TryResolveSingers(entry, "themeSingers", byId, out var theme))
            {
                errors.Add($"{where}：themeSingers 为空或引用了未知演唱者，已跳过");
                continue;
            }

            songs.Add(new SongPartSong(titles, duration, theme, ReadParts(entry, where, byId, errors)));
        }

        return songs;
    }

    private static List<SongPartSegment> ReadParts(
        JsonElement song,
        string songWhere,
        Dictionary<string, SongPartSinger> byId,
        List<string> errors)
    {
        var parts = new List<SongPartSegment>();
        if (!song.TryGetProperty("parts", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return parts;
        }

        var index = 0;
        foreach (var entry in array.EnumerateArray())
        {
            var where = $"{songWhere}.parts[{index++}]";
            if (entry.ValueKind != JsonValueKind.Object ||
                !TryParseTime(GetString(entry, "start"), out var start) ||
                !TryParseTime(GetString(entry, "end"), out var end))
            {
                errors.Add($"{where}：start/end 格式应为 m:ss.fff，已跳过");
                continue;
            }

            if (end <= start)
            {
                errors.Add($"{where}：end 必须晚于 start，已跳过");
                continue;
            }

            if (!TryResolveSingers(entry, "singers", byId, out var singers))
            {
                errors.Add($"{where}：singers 为空或引用了未知演唱者，已跳过");
                continue;
            }

            // 查表用二分，要求区间有序且不重叠
            if (parts.Count > 0 && start < parts[^1].End)
            {
                errors.Add($"{where}：与前一段乱序或重叠，已跳过");
                continue;
            }

            parts.Add(new SongPartSegment(start, end, singers));
        }

        return parts;
    }

    private static bool TryResolveSingers(
        JsonElement owner,
        string property,
        Dictionary<string, SongPartSinger> byId,
        out List<SongPartSinger> resolved)
    {
        resolved = [];
        if (!owner.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var item in array.EnumerateArray())
        {
            var id = ReadString(item);
            if (id is null || !byId.TryGetValue(id, out var singer))
            {
                return false;
            }

            resolved.Add(singer);
        }

        return resolved.Count > 0;
    }

    private static string? GetString(JsonElement owner, string property) =>
        owner.TryGetProperty(property, out var value) ? ReadString(value) : null;

    // 孤立代理转义（如 "\uD800"）能通过 JsonDocument.Parse，GetString 却会抛；
    // 当作缺失值，由调用方按条目跳过并记错，而不是让整份数据失效
    private static string? ReadString(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
