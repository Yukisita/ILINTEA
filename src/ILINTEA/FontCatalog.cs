using System.Globalization;
using System.Security.Cryptography;

namespace ILINTEA;

internal sealed class FontCatalog
{
    public const string DefaultId = "noto-sans-jp";
    private const string DefaultFile = "NotoSansJP-VariableFont_wght.ttf";
    private const int MaxFileBytes = 32 * 1024 * 1024;
    private const int MaxTotalBytes = 256 * 1024 * 1024;
    private record Entry(string Name, string? Style, string? Weight, string Mime, byte[] Data);
    private readonly Dictionary<string, Entry> entries = new();

    /// <summary>フォント識別子の書式を検証する。</summary>
    /// <param name="id">フォント識別子。</param>
    public static bool IsValidId(string id) => id == DefaultId ||
        (id.Length == 64 && id.All(char.IsAsciiHexDigitUpper));

    /// <summary>指定のフォントが登録されているか確認する。</summary>
    /// <param name="id">フォント識別子。</param>
    public bool Contains(string id) => entries.ContainsKey(id);

    /// <summary>フォントが指定の可変ウェイトに対応するか確認する。</summary>
    /// <param name="id">フォント識別子。</param>
    /// <param name="weight">指定ウェイト。</param>
    public bool SupportsWeight(string id, double weight) =>
        entries.TryGetValue(id, out var entry) && entry.Weight?.Split(' ') is [var min, var max] &&
        double.TryParse(min, CultureInfo.InvariantCulture, out var lower) &&
        double.TryParse(max, CultureInfo.InvariantCulture, out var upper) &&
        lower < upper && weight >= lower && weight <= upper;

    /// <summary>登録済みフォントの識別子、表示名、ウェイト範囲を返す。</summary>
    public object List()
    {
        var styledFamilies = entries.Values.GroupBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(entry => entry.Style).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
            .Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return entries.Select(pair => new
        {
            id = pair.Key,
            name = pair.Value.Style is { } style && styledFamilies.Contains(pair.Value.Name)
                ? $"{pair.Value.Name} {style}" : pair.Value.Name,
            weight = pair.Value.Weight
        });
    }
    /// <summary>登録済みフォントを配信する。</summary>
    /// <param name="id">フォント識別子。</param>
    public IResult Serve(string id) => entries.TryGetValue(id, out var entry)
        ? Results.Bytes(entry.Data, entry.Mime) : Results.NotFound();

    // 起動時に検証したデータのみを配信し、要求時にパスを解決しない。
    /// <summary>フォントフォルダから有効なファイルを読み込み、配信用一覧を作成する。</summary>
    /// <param name="directory">フォントフォルダのパス。</param>
    public static FontCatalog Load(string directory)
    {
        var catalog = new FontCatalog();
        var remaining = MaxTotalBytes;
        try
        {
            var root = new DirectoryInfo(directory);
            if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint)) return catalog;
            foreach (var file in root.EnumerateFiles().OrderByDescending(f => f.Name == DefaultFile)
                         .ThenBy(f => f.Name, StringComparer.Ordinal))
            {
                try
                {
                    var extension = file.Extension.ToLowerInvariant();
                    if (extension is not (".ttf" or ".otf" or ".woff" or ".woff2") ||
                        file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                        file.Length is < 12 or > MaxFileBytes || file.Length > remaining) continue;
                    using var stream = file.OpenRead();
                    if (stream.Length != file.Length) continue;
                    var data = new byte[(int)file.Length];
                    stream.ReadExactly(data);
                    if (!FontValidation.TryValidate(data, extension, MaxFileBytes, out var metadata)) continue;
                    bool standard = file.Name == DefaultFile;
                    var id = standard ? DefaultId : Convert.ToHexString(SHA256.HashData(data));
                    var name = metadata.Family ?? file.Name;
                    if (catalog.entries.TryAdd(id, new(name, metadata.Family is null ? null : metadata.Style, metadata.Weight, "font/" + extension[1..], data)))
                        remaining -= data.Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return catalog;
    }
}
