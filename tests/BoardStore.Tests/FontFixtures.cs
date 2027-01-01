using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

// Build webfont containers from the bundled font without adding binary fixtures
// or another test dependency.
internal static class FontFixtures
{
    /// <summary>指定位置の16ビット符号なし整数を読み取る。</summary>
    /// <param name="data">読み取り対象のデータ。</param>
    /// <param name="at">読み取り開始位置。</param>
    private static ushort U16(byte[] data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
    /// <summary>指定位置の32ビット符号なし整数を読み取る。</summary>
    /// <param name="data">読み取り対象のデータ。</param>
    /// <param name="at">読み取り開始位置。</param>
    private static uint U32(byte[] data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
    /// <summary>指定位置に16ビット符号なし整数を書き込む。</summary>
    /// <param name="data">書き込み先のデータ。</param>
    /// <param name="at">書き込み開始位置。</param>
    /// <param name="value">書き込む整数値。</param>
    private static void W16(byte[] data, int at, ushort value) => BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at), value);
    /// <summary>指定位置に32ビット符号なし整数を書き込む。</summary>
    /// <param name="data">書き込み先のデータ。</param>
    /// <param name="at">書き込み開始位置。</param>
    /// <param name="value">書き込む整数値。</param>
    private static void W32(byte[] data, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at), value);
    private sealed record Table(uint Tag, uint Checksum, byte[] Bytes);
    /// <summary>TTFからテーブル一覧を読み取る。</summary>
    /// <param name="ttf">TTFファイルのデータ。</param>
    private static Table[] ReadTables(byte[] ttf) => Enumerable.Range(0, U16(ttf, 4)).Select(i =>
    {
        int at = 12 + 16 * i;
        return new Table(U32(ttf, at), U32(ttf, at + 4),
            ttf.AsSpan((int)U32(ttf, at + 8), (int)U32(ttf, at + 12)).ToArray());
    }).ToArray();
    /// <summary>データ長を4バイト境界に切り上げる。</summary>
    /// <param name="length">元のデータ長（バイト）。</param>
    private static int Aligned(int length) => (length + 3) & ~3;

    /// <summary>検証用の空のSFNTデータを生成する。</summary>
    public static byte[] EmptySfnt()
    {
        byte[] data = new byte[92];
        W32(data, 0, 0x00010000);
        W16(data, 4, 5);
        string[] tags = ["head", "cmap", "name", "glyf", "maxp"];
        for (int i = 0; i < tags.Length; i++)
        {
            Encoding.ASCII.GetBytes(tags[i]).CopyTo(data, 12 + 16 * i);
            W32(data, 20 + 16 * i, 92);
        }
        return data;
    }

    /// <summary>TTFから検証用のWOFFデータを生成する。</summary>
    /// <param name="ttf">変換元のTTFデータ。</param>
    public static byte[] AsWoff(byte[] ttf)
    {
        var tables = ReadTables(ttf);
        var stored = tables.Select(t =>
        {
            using var output = new MemoryStream();
            using (var stream = new ZLibStream(output, CompressionLevel.Fastest, true)) stream.Write(t.Bytes);
            return output.Length < t.Bytes.Length ? output.ToArray() : t.Bytes;
        }).ToArray();
        int start = 44 + 20 * tables.Length;
        var data = new byte[start + stored.Sum(t => Aligned(t.Length))];
        W32(data, 0, 0x774F4646);
        W32(data, 4, U32(ttf, 0));
        W32(data, 8, (uint)data.Length);
        W16(data, 12, (ushort)tables.Length);
        W32(data, 16, (uint)(12 + 16 * tables.Length + tables.Sum(t => Aligned(t.Bytes.Length))));
        W16(data, 20, 1);
        int offset = start;
        for (int i = 0; i < tables.Length; i++)
        {
            int at = 44 + 20 * i;
            W32(data, at, tables[i].Tag);
            W32(data, at + 4, (uint)offset);
            W32(data, at + 8, (uint)stored[i].Length);
            W32(data, at + 12, (uint)tables[i].Bytes.Length);
            W32(data, at + 16, tables[i].Checksum);
            stored[i].CopyTo(data, offset);
            offset += Aligned(stored[i].Length);
        }
        return data;
    }

    /// <summary>TTFから検証用のWOFF2データを生成する。</summary>
    /// <param name="ttf">変換元のTTFデータ。</param>
    /// <param name="corruptPayload">不正な圧縮データを生成するかどうか。</param>
    public static byte[] AsWoff2(byte[] ttf, bool corruptPayload = false)
    {
        var tables = ReadTables(ttf);
        using var directory = new MemoryStream();
        using var raw = new MemoryStream();
        foreach (var table in tables)
        {
            // Explicit tags, with null transform (version 3 for glyf/loca).
            directory.WriteByte((byte)(table.Tag is 0x676C7966 or 0x6C6F6361 ? 255 : 63));
            var tag = new byte[4];
            W32(tag, 0, table.Tag);
            directory.Write(tag);
            WriteBase128(directory, (uint)table.Bytes.Length);
            raw.Write(table.Bytes);
        }
        using var compressed = new MemoryStream();
        using (var stream = new BrotliStream(compressed, CompressionLevel.Fastest, true)) raw.WriteTo(stream);
        var data = new byte[48 + directory.Length + compressed.Length];
        W32(data, 0, 0x774F4632);
        W32(data, 4, U32(ttf, 0));
        W32(data, 8, (uint)data.Length);
        W16(data, 12, (ushort)tables.Length);
        W32(data, 16, (uint)(12 + 16 * tables.Length + tables.Sum(t => Aligned(t.Bytes.Length))));
        W32(data, 20, (uint)compressed.Length);
        W16(data, 24, 1);
        directory.ToArray().CopyTo(data, 48);
        if (!corruptPayload) compressed.ToArray().CopyTo(data, 48 + directory.Length);
        return data;
    }

    /// <summary>整数をUIntBase128形式で書き込む。</summary>
    /// <param name="output">書き込み先のストリーム。</param>
    /// <param name="value">書き込む整数値。</param>
    private static void WriteBase128(Stream output, uint value)
    {
        var data = new byte[5];
        int at = data.Length;
        data[--at] = (byte)(value & 127);
        while ((value >>= 7) > 0) data[--at] = (byte)((value & 127) | 128);
        output.Write(data, at, data.Length - at);
    }
    /// <summary>名称取得の検証用nameテーブルを生成する。</summary>
    /// <param name="records">名称レコードの一覧。</param>
    public static byte[] NameTable(params (int Platform, int Encoding, int Language, int NameId, byte[] Value)[] records)
    {
        int storage = 6 + 12 * records.Length;
        byte[] table = new byte[storage + records.Sum(record => record.Value.Length)];
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(2), (ushort)records.Length);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(4), (ushort)storage);
        int offset = 0, position = 6;
        foreach (var record in records)
        {
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(position), (ushort)record.Platform);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(position + 2), (ushort)record.Encoding);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(position + 4), (ushort)record.Language);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(position + 6), (ushort)record.NameId);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(position + 8), (ushort)record.Value.Length);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(position + 10), (ushort)offset);
            record.Value.CopyTo(table, storage + offset);
            offset += record.Value.Length;
            position += 12;
        }
        return table;
    }

}
