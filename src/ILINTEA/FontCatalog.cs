using System.Security.Cryptography;

namespace ILINTEA;

internal sealed class FontCatalog
{
    public const string DefaultId = "noto-sans-jp";
    private const string DefaultFile = "NotoSansJP-VariableFont_wght.ttf";
    private const int MaxFileBytes = 32 * 1024 * 1024;
    private const int MaxTotalBytes = 256 * 1024 * 1024;
    private record Entry(string Name, string Mime, byte[] Data);
    private readonly Dictionary<string, Entry> entries = new();

    public static bool IsValidId(string id) => id == DefaultId ||
        (id.Length == 64 && id.All(char.IsAsciiHexDigitUpper));

    public bool Contains(string id) => entries.ContainsKey(id);
    public object List() => entries.Select(pair => new { id = pair.Key, name = pair.Value.Name });
    public IResult Serve(string id) => entries.TryGetValue(id, out var entry)
        ? Results.Bytes(entry.Data, entry.Mime) : Results.NotFound();

    // Serve only the verified startup snapshot. A request never resolves a path on disk.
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
                    if (!FontValidation.IsValid(data, extension, MaxFileBytes)) continue;
                    bool standard = file.Name == DefaultFile;
                    var id = standard ? DefaultId : Convert.ToHexString(SHA256.HashData(data));
                    var name = standard ? "Noto Sans JP" : file.Name;
                    if (catalog.entries.TryAdd(id, new(name, "font/" + extension[1..], data)))
                        remaining -= data.Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return catalog;
    }
}
