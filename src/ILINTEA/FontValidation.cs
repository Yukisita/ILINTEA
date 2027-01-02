using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace ILINTEA;

// Validate the SFNT tables and compressed payloads without depending on OS font
// installation or a native decoder that may not understand WOFF/WOFF2.
internal static class FontValidation
{
    private const uint TrueType = 0x00010000, OpenType = 0x4F54544F;
    private const uint Woff = 0x774F4646, Woff2 = 0x774F4632;
    private static readonly string[] KnownTags = [
        "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post",
        "cvt ", "fpgm", "glyf", "loca", "prep", "CFF ", "VORG", "EBDT",
        "EBLC", "gasp", "hdmx", "kern", "LTSH", "PCLT", "VDMX", "vhea",
        "vmtx", "BASE", "GDEF", "GPOS", "GSUB", "EBSC", "JSTF", "MATH",
        "CBDT", "CBLC", "COLR", "CPAL", "SVG ", "sbix", "acnt", "avar",
        "bdat", "bloc", "bsln", "cvar", "fdsc", "feat", "fmtx", "fvar",
        "gvar", "hsty", "just", "lcar", "mort", "morx", "opbd", "prop",
        "trak", "Zapf", "Silf", "Glat", "Gloc", "Feat", "Sill"
    ];
    private sealed record Table(int OriginalLength, ReadOnlyMemory<byte> Data, bool Transformed = false);
    private readonly record struct DirectoryEntry(string Tag, int OriginalLength, int StoredLength, bool Transformed);
    /// <summary>指定位置の16ビット符号なし整数を読み取る（ビッグエンディアン）。</summary>
    /// <param name="data">読み取り対象のデータ。</param>
    /// <param name="offset">読み取り開始位置。</param>
    private static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
    /// <summary>指定位置の32ビット符号なし整数を読み取る（ビッグエンディアン）。</summary>
    /// <param name="data">読み取り対象のデータ。</param>
    /// <param name="offset">読み取り開始位置。</param>
    private static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);

    /// <summary>フォントファイルを検証し、名称やウェイト範囲を取得する。</summary>
    /// <param name="data">フォントファイルのデータ。</param>
    /// <param name="extension">ファイルの拡張子。</param>
    /// <param name="maxBytes">読み込み・展開サイズの上限（バイト）。</param>
    /// <param name="metadata">取得したフォントのメタデータ。</param>
    public static bool TryValidate(byte[] data, string extension, int maxBytes, out (string? Family, string? Style, string? Weight) metadata)
    {
        metadata = default;
        if (data.Length < 12 || data.Length > maxBytes) return false;
        try
        {
            uint signature = U32(data, 0);
            if (extension == ".woff" || extension == ".woff2")
            {
                if (signature != (extension == ".woff" ? Woff : Woff2)
                    || data.Length < (signature == Woff ? 44 : 48)
                    || U32(data, 4) is not (TrueType or OpenType)
                    || U32(data, 8) != data.Length || U16(data, 14) != 0
                    || U32(data, 16) is < 12 || U32(data, 16) > maxBytes) return false;
                return signature == Woff2
                    ? ValidateWoff2(data, maxBytes, out metadata)
                    : ValidateSfnt(data, true, maxBytes, out metadata);
            }
            return (signature == TrueType || (extension == ".otf" && signature == OpenType))
                && ValidateSfnt(data, false, maxBytes, out metadata);
        }
        catch (InvalidDataException) { return false; }
        catch (IOException) { return false; } // Truncated compressed data.
    }

    /// <summary>SFNTまたはWOFFのテーブルを検証し、メタデータを取得する。</summary>
    /// <param name="data">フォントファイルのデータ。</param>
    /// <param name="woff">WOFF形式かどうか。</param>
    /// <param name="maxBytes">読み込み・展開サイズの上限（バイト）。</param>
    /// <param name="metadata">取得したフォントのメタデータ。</param>
    private static bool ValidateSfnt(byte[] data, bool woff, int maxBytes, out (string? Family, string? Style, string? Weight) metadata)
    {
        metadata = default;
        int count = U16(data, woff ? 12 : 4), start = woff ? 44 : 12, stride = woff ? 20 : 16;
        int end = start + count * stride;
        if (count < 5 || end > data.Length) return false;
        var tables = new Dictionary<string, Table>(StringComparer.Ordinal);
        var ranges = new List<(int Start, int End)>();
        long total = 12 + 16L * count;
        for (int i = start; i < end; i += stride)
        {
            string tag = Encoding.ASCII.GetString(data, i, 4);
            uint offset = U32(data, i + (woff ? 4 : 8));
            uint length = U32(data, i + (woff ? 8 : 12));
            uint original = woff ? U32(data, i + 12) : length;
            if (offset < end || offset > data.Length || length > data.Length - offset
                || length > original || original > maxBytes) return false;
            total += (original + 3L) & ~3L;
            if (total > maxBytes) return false;

            ReadOnlyMemory<byte> table = data.AsMemory((int)offset, (int)length);
            if (woff && original > length)
            {
                var decoded = new byte[(int)original];
                using var stream = new ZLibStream(new MemoryStream(data, (int)offset, (int)length, false), CompressionMode.Decompress);
                stream.ReadExactly(decoded);
                if (stream.ReadByte() != -1) return false;
                table = decoded;
            }
            // A table's checksum treats the head.checkSumAdjustment as zero.
            if (Checksum(table.Span, tag == "head") != U32(data, i + (woff ? 16 : 4))
                || !tables.TryAdd(tag, new((int)original, table))) return false;
            if (length > 0) ranges.Add(((int)offset, (int)(offset + length)));
        }
        int previousEnd = end;
        foreach (var range in ranges.OrderBy(r => r.Start))
        {
            if (range.Start < previousEnd) return false;
            previousEnd = range.End;
        }
        return (!woff || total == U32(data, 16)) && ValidateAndReadMetadata(tables, U32(data, woff ? 4 : 0), out metadata);
    }

    /// <summary>フォントテーブルのチェックサムを計算する。</summary>
    /// <param name="data">テーブルのデータ。</param>
    /// <param name="head">headテーブルかどうか（調整値は0として扱う）。</param>
    private static uint Checksum(ReadOnlySpan<byte> data, bool head)
    {
        uint sum = 0;
        for (int i = 0; i < data.Length; i += 4)
        {
            if (head && i == 8) continue;
            uint word = 0;
            for (int j = 0; j < 4 && i + j < data.Length; j++)
                word |= (uint)data[i + j] << (24 - j * 8);
            sum = unchecked(sum + word);
        }
        return sum;
    }

    // 変換済みの字形・メトリクスの詳細はブラウザ側で検証する。
    /// <summary>WOFF2のテーブル構造と展開データを検証する。</summary>
    /// <param name="data">フォントファイルのデータ。</param>
    /// <param name="maxBytes">展開サイズの上限（バイト）。</param>
    /// <param name="metadata">取得したフォントのメタデータ。</param>
    private static bool ValidateWoff2(byte[] data, int maxBytes, out (string? Family, string? Style, string? Weight) metadata)
    {
        metadata = default;
        int count = U16(data, 12), position = 48;
        uint compressed = U32(data, 20);
        if (count < 5 || compressed == 0 || compressed > data.Length - position) return false;
        var entries = new List<DirectoryEntry>();
        var tags = new HashSet<string>(StringComparer.Ordinal);
        long total = 0, sfntSize = 12 + 16L * count;
        for (int i = 0; i < count; i++)
        {
            if (position >= data.Length) return false;
            int flags = data[position++], index = flags & 63, version = flags >> 6;
            string tag;
            if (index == 63)
            {
                if (position > data.Length - 4) return false;
                tag = Encoding.ASCII.GetString(data, position, 4);
                position += 4;
            }
            else tag = KnownTags[index];
            bool outline = tag is "glyf" or "loca";
            bool transformed = outline ? version == 0 : version != 0;
            if (!tags.Add(tag) || (outline ? version is not (0 or 3) : version != 0 && !(tag == "hmtx" && version == 1))
                || !ReadBase128(data, ref position, out uint original) || original > maxBytes) return false;
            uint length = original;
            if (transformed && (!ReadBase128(data, ref position, out length) || length > maxBytes
                || (tag == "loca" ? length != 0 : length == 0))) return false;
            total += length;
            sfntSize += (original + 3L) & ~3L;
            if (total > maxBytes || sfntSize > maxBytes) return false;
            entries.Add(new(tag, (int)original, (int)length, transformed));
        }
        if (compressed > data.Length - position || total == 0) return false;
        // The spec permits reconstructed outlines to differ in size, so do
        // not require totalSfntSize to match the reconstructed sfnt exactly.
        byte[] decoded = new byte[(int)total + 1];
        using var decoder = new BrotliDecoder();
        if (decoder.Decompress(data.AsSpan(position, (int)compressed), decoded, out int consumed, out int written) != OperationStatus.Done
            || consumed != compressed || written != total) return false;
        var tables = new Dictionary<string, Table>(StringComparer.Ordinal);
        int offset = 0;
        foreach (var entry in entries)
        {
            tables.Add(entry.Tag, new(entry.OriginalLength, decoded.AsMemory(offset, entry.StoredLength), entry.Transformed));
            offset += entry.StoredLength;
        }
        return ValidateAndReadMetadata(tables, U32(data, 4), out metadata);
    }

    /// <summary>可変長のUIntBase128整数を読み取る。</summary>
    /// <param name="data">読み取り対象のデータ。</param>
    /// <param name="offset">読み取り位置。読み取りに応じて更新する。</param>
    /// <param name="value">読み取った整数値。</param>
    private static bool ReadBase128(byte[] data, ref int offset, out uint value)
    {
        value = 0;
        for (int i = 0; i < 5 && offset < data.Length; i++)
        {
            byte next = data[offset++];
            if ((i == 0 && next == 0x80) || (value & 0xFE000000) != 0) return false;
            value = (value << 7) | (uint)(next & 127);
            if ((next & 128) == 0) return true;
        }
        return false;
    }

    /// <summary>テーブルを検証し、フォントのメタデータを取得する。</summary>
    /// <param name="tables">展開済みのフォントテーブル一覧。</param>
    /// <param name="flavor">SFNT形式の識別値。</param>
    /// <param name="metadata">取得したフォントのメタデータ。</param>
    private static bool ValidateAndReadMetadata(Dictionary<string, Table> tables, uint flavor, out (string? Family, string? Style, string? Weight) metadata)
    {
        metadata = default;
        if (!ValidateTables(tables, flavor)) return false;
        var nameTable = tables["name"].Data.Span;
        bool variable = tables.TryGetValue("fvar", out var fvar);
        metadata = (FontNames.ReadFamilyName(nameTable),
            variable ? null : FontNames.ReadStyleName(nameTable),
            fvar is null ? null : ReadWeightRange(fvar.Data.Span));
        return true;
    }

    // wght軸は符号付き16.16固定小数点で、CSSのfont-weightに対応する。
    /// <summary>fvarテーブルからCSS用のウェイト範囲を取得する。有効なwght軸がなければnullを返す。</summary>
    /// <param name="table">fvarテーブルのデータ。</param>
    internal static string? ReadWeightRange(ReadOnlySpan<byte> table)
    {
        if (table.Length < 16 || U16(table, 0) != 1 || U16(table, 2) != 0
            || U16(table, 6) != 2) return null;
        int offset = U16(table, 4), count = U16(table, 8), stride = U16(table, 10);
        if (offset < 16 || offset > table.Length || stride != 20
            || count > (table.Length - offset) / stride) return null;

        string? weight = null;
        for (int i = 0; i < count; i++)
        {
            var axis = table.Slice(offset + i * stride, stride);
            if (!axis[..4].SequenceEqual("wght"u8)) continue;

            int min = BinaryPrimitives.ReadInt32BigEndian(axis[4..]);
            int standard = BinaryPrimitives.ReadInt32BigEndian(axis[8..]);
            int max = BinaryPrimitives.ReadInt32BigEndian(axis[12..]);
            if (weight is not null || min < 65536 || max > 1000 * 65536
                || standard < min || standard > max) return null;

            weight = FormattableString.Invariant($"{min / 65536d} {max / 65536d}");
        }
        return weight;
    }

    /// <summary>必須テーブルと主要な内部構造を検証する。</summary>
    /// <param name="tables">展開済みのフォントテーブル一覧。</param>
    /// <param name="flavor">SFNT形式の識別値。</param>
    private static bool ValidateTables(Dictionary<string, Table> tables, uint flavor)
    {
        if (!tables.TryGetValue("head", out var head) || head.Data.Length < 54
            || !tables.TryGetValue("maxp", out var maxp) || maxp.Data.Length < 6
            || !tables.TryGetValue("hhea", out var hhea) || hhea.Data.Length < 36
            || !tables.TryGetValue("hmtx", out var hmtx)
            || !tables.TryGetValue("name", out var name) || name.Data.Length < 6
            || !tables.TryGetValue("cmap", out var cmap) || cmap.Data.Length < 4
            || U32(head.Data.Span, 12) != 0x5F0F3CF5
            || U16(head.Data.Span, 18) is < 16 or > 16384) return false;
        int glyphs = U16(maxp.Data.Span, 4), metrics = U16(hhea.Data.Span, 34);
        if (glyphs == 0 || metrics == 0 || metrics > glyphs
            || hmtx.OriginalLength < 4 * metrics + 2 * (glyphs - metrics)) return false;
        if (hmtx.Transformed)
        {
            if (hmtx.Data.IsEmpty) return false;
            int flags = hmtx.Data.Span[0];
            if (flags is < 1 or > 3) return false;
            int expected = 1 + 2 * metrics + ((flags & 1) == 0 ? 2 * metrics : 0)
                + ((flags & 2) == 0 ? 2 * (glyphs - metrics) : 0);
            if (hmtx.Data.Length != expected) return false;
        }

        int nameEnd = 6 + 12 * U16(name.Data.Span, 2), strings = U16(name.Data.Span, 4);
        if (nameEnd > strings || strings > name.Data.Length) return false;
        for (int i = 6; i < nameEnd; i += 12)
            if (strings + U16(name.Data.Span, i + 10) + U16(name.Data.Span, i + 8) > name.Data.Length) return false;

        int encodings = U16(cmap.Data.Span, 2), cmapEnd = 4 + 8 * encodings;
        if (U16(cmap.Data.Span, 0) != 0 || encodings == 0 || cmapEnd > cmap.Data.Length) return false;
        for (int i = 4; i < cmapEnd; i += 8)
        {
            uint location = U32(cmap.Data.Span, i + 4);
            if (location < cmapEnd || location > cmap.Data.Length - 2) return false;
        }
        if (flavor == OpenType)
            return (tables.TryGetValue("CFF ", out var cff) && cff.Data.Length >= 4
                || tables.TryGetValue("CFF2", out var cff2) && cff2.Data.Length >= 5);
        if (!tables.TryGetValue("glyf", out var glyf) || !tables.TryGetValue("loca", out var loca)
            || glyf.Transformed != loca.Transformed) return false;
        int format = U16(head.Data.Span, 50);
        if (format is not (0 or 1) || loca.OriginalLength != (glyphs + 1) * (format == 0 ? 2 : 4)) return false;
        if (glyf.Transformed)
        {
            var data = glyf.Data.Span;
            if (data.Length < 36 || U16(data, 0) != 0 || U16(data, 2) > 1
                || U16(data, 4) != glyphs || U16(data, 6) != format
                || U32(data, 8) != 2 * glyphs
                || U32(data, 28) < 4 * ((glyphs + 31) / 32)) return false;
            long expected = 36;
            for (int i = 8; i < 36; i += 4) expected += U32(data, i);
            if (U16(data, 2) == 1) expected += (glyphs + 7) / 8;
            return expected == data.Length;
        }
        uint last = 0;
        for (int i = 0; i <= glyphs; i++)
        {
            uint location = format == 0 ? 2u * U16(loca.Data.Span, i * 2) : U32(loca.Data.Span, i * 4);
            if (location < last || location > glyf.Data.Length) return false;
            last = location;
        }
        return true;
    }
}
