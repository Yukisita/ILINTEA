using System.Buffers.Binary;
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
                    if (!ValidContainer(data, extension)) continue;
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

    // Check container bounds here. The browser decodes the font before registering it.
    private static bool ValidContainer(byte[] data, string extension)
    {
        ushort U16(int offset) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset));
        uint U32(int offset) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
        if (data.Length < 12) return false;
        bool woff = extension == ".woff";
        bool woff2 = extension == ".woff2";
        if (woff || woff2)
        {
            if (data.Length < (woff2 ? 48 : 44) || U32(0) != (woff2 ? 0x774F4632u : 0x774F4646u)
                || U32(4) is not (0x00010000 or 0x4F54544F) || U32(8) != data.Length
                || U16(14) != 0 || U32(16) is < 12 or > MaxFileBytes) return false;
            if (woff2) return U16(12) >= 5 && U32(20) > 0 && U32(20) <= data.Length - 48 - U16(12);
        }
        else if (U32(0) != 0x00010000 && !(extension == ".otf" && U32(0) == 0x4F54544F)) return false;

        int count = U16(woff ? 12 : 4), start = woff ? 44 : 12, stride = woff ? 20 : 16;
        int end = start + count * stride;
        if (count < 5 || end > data.Length) return false;
        var tags = new HashSet<uint>();
        for (int i = start; i < end; i += stride)
        {
            uint offset = U32(i + (woff ? 4 : 8)), length = U32(i + (woff ? 8 : 12));
            if (!tags.Add(U32(i)) || offset < end || offset > data.Length || length > data.Length - offset
                || (woff && length > U32(i + 12))) return false;
        }
        return tags.Contains(0x68656164) && tags.Contains(0x636D6170) && tags.Contains(0x6E616D65); // head, cmap, name
    }
}
