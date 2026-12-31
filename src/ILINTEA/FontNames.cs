using System.Buffers.Binary;
using System.Text;

namespace ILINTEA;

internal static class FontNames
{
    private static readonly Encoding Utf16 = new UnicodeEncoding(true, false, true);
    private static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);

    // Name ID 16 is the typographic family; ID 1 is the legacy family,
    // which may include a weight even when the font is variable.
    public static string? ReadFamilyName(ReadOnlySpan<byte> table) => ReadName(table, 16, 1);

    public static string? ReadStyleName(ReadOnlySpan<byte> table) => ReadName(table, 17, 2);

    private static string? ReadName(ReadOnlySpan<byte> table, int preferredId, int legacyId)
    {
        if (table.Length < 6 || U16(table, 0) > 1) return null;
        int version = U16(table, 0), end = 6 + 12 * U16(table, 2), storage = U16(table, 4);
        if (end > storage || storage > table.Length) return null;

        string? best = null;
        int bestRank = int.MaxValue;
        for (int i = 6; i < end; i += 12)
        {
            int platform = U16(table, i), encoding = U16(table, i + 2), language = U16(table, i + 4);
            int nameId = U16(table, i + 6);
            if (nameId != preferredId && nameId != legacyId) continue;
            bool unicode = platform == 0 || platform == 3 && encoding is 0 or 1 or 10;
            bool macRoman = platform == 1 && encoding == 0;
            if (!unicode && !macRoman) continue;
            int rank = (nameId == preferredId ? 0 : 100) + 10 * LanguageRank(table, version, end, storage, platform, language)
                + (unicode ? 0 : 1);
            if (rank >= bestRank) continue;
            int length = U16(table, i + 8), offset = storage + U16(table, i + 10);
            if (length == 0 || length > 512 || offset + length > table.Length) continue;
            try
            {
                var decoder = unicode ? Utf16 : CodePagesEncodingProvider.Instance.GetEncoding(10000);
                var name = decoder?.GetString(table.Slice(offset, length)).Trim();
                if (string.IsNullOrEmpty(name) || name.Any(char.IsControl)) continue;
                best = name;
                bestRank = rank;
            }
            catch (DecoderFallbackException) { }
        }
        return best;
    }

    private static int LanguageRank(ReadOnlySpan<byte> table, int version, int end, int storage, int platform, int language)
    {
        if (language >= 0x8000)
        {
            if (version != 1 || end + 2 > storage) return 3;
            int count = U16(table, end), index = language - 0x8000;
            if (index >= count || end + 2 + 4 * count > storage) return 3;
            int record = end + 2 + 4 * index;
            int length = U16(table, record), offset = storage + U16(table, record + 2);
            if (length > 128 || offset + length > table.Length) return 3;
            try
            {
                var tag = Utf16.GetString(table.Slice(offset, length));
                if (tag.Equals("ja", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("ja-", StringComparison.OrdinalIgnoreCase)) return 0;
                if (tag.Equals("en", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("en-", StringComparison.OrdinalIgnoreCase)) return 1;
            }
            catch (DecoderFallbackException) { }
            return 3;
        }
        if (platform == 3) return (language & 0x3ff) switch { 0x11 => 0, 0x09 => 1, 0 => 2, _ => 3 };
        if (platform == 1) return language switch { 11 => 0, 0 => 1, _ => 3 };
        return language == 0 ? 2 : 3;
    }
}