using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ILINTEA;

// The file contract is independent of live API snapshots and playback state.
internal sealed record BoardConfiguration(string Format, int Version, SavedCanvas Canvas, SavedElement[] Elements,
    SavedScene[]? Scenes = null);
internal sealed record SavedScene(Guid Id, string Name, Guid[] ElementIds, string Mode,
    [property: JsonRequired] int Seconds, string Effect, [property: JsonRequired] int FadeMs);
internal sealed record SavedCanvas(string AspectRatio = "16:9", string BackgroundColor = "#000000");
internal sealed record SavedElement(Guid Id, string Kind, double X, double Y, double Width, double Height,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Text = "",
    int FontSize = 64, string Color = "#ffffff", string Align = "left", bool Visible = false,
    string CountdownText = "", double ScriptSpeed = 30,
    int ClockHourFormat = 24, bool ClockShowSeconds = true,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ScriptFile = null,
    bool AutoFit = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RaffleButtonLayout? RaffleButton = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RafflePresentation = null,
    string? BackgroundColor = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RaffleDurationSeconds = null,
    BorderSettings? Border = null, PaddingSettings? Padding = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FontId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? FontWeight = null);
internal sealed record BoardBackupState(CanvasSettings Canvas, Element[] Elements, Dictionary<Guid, ImageData> Images, Scene[] Scenes);

public sealed class BoardArchiveException(string errorKey) : Exception(errorKey)
{
    public string ErrorKey { get; } = errorKey;
}

public static class BoardArchive
{
    public const int CurrentVersion = 2;
    // Allows room for file entries and JSON metadata in an uploaded settings ZIP.
    public const long MaxArchiveBytes = BoardStore.MaxElements * UploadLimits.MaxRequestBodyBytes;
    // Applies only to the uncompressed settings.json, not to image or script entries.
    public const long MaxManifestBytes = 512L * 1024 * 1024;
    private const string Format = "ILINTEA";
    private const string ManifestName = "settings.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        AllowDuplicateProperties = false
    };
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // 既存の設定ファイルで許可されていた最小寸法も受け付ける。
    private static bool FitsCanvas(double x, double y, double width, double height, CanvasSettings canvas) =>
        width >= 80 && height >= 48 && x >= 0 && y >= 0 && x <= canvas.Width - width && y <= canvas.Height - height;

    private static RaffleButtonLayout? ReadRaffleButton(SavedElement element, CanvasSettings canvas)
    {
        if (element.RaffleButton is not { } button)
            return element.Kind == "raffle"
                ? RaffleButtonLayout.Default.Scale(canvas.Width / CanvasSettings.BaseWidth, canvas.Height / CanvasSettings.BaseHeight) : null;
        if (element.Kind != "raffle" || !FitsCanvas(button.X, button.Y, button.Width, button.Height, canvas) ||
            button.Padding is null || !button.Padding.IsValid() ||
            button.Border is null || !button.Border.IsValid() ||
            button.BackgroundColor is null || !PatchValidation.IsBackgroundColorValid(button.BackgroundColor))
            throw new BoardArchiveException("errors.settingsFileFormat");
        return button;
    }

    public static async Task WriteAsync(Stream destination, BoardStore board, CancellationToken cancellationToken = default)
    {
        var backup = board.CaptureBackup();
        var configuration = new BoardConfiguration(Format, CurrentVersion,
            new(backup.Canvas.AspectRatio, backup.Canvas.BackgroundColor),
            backup.Elements.Select(element => new SavedElement(element.Id, element.Kind,
                element.X, element.Y, element.Width, element.Height, element.Kind == "script" ? null : element.Text, element.FontSize,
                element.Color, element.Align, element.Visible,
                element.CountdownText, element.Playback?.Speed ?? 45,
                element.ClockHourFormat, element.ClockShowSeconds,
                element.Kind == "script" ? ScriptName(element.Id) : null, element.AutoFit, element.RaffleButton,
                element.RafflePresentation, element.BackgroundColor, element.RaffleDurationSeconds, element.Border, element.Padding,
                element.Kind == "image" ? null : element.FontId,
                element.Kind == "image" || element.FontWeight == 0 ? null : element.FontWeight)).ToArray(),
            backup.Scenes.Select(scene => new SavedScene(scene.Id, scene.Name, scene.Elements,
                scene.Mode, scene.Seconds, scene.FadeMs == 0 ? "Cut" : "Fade", scene.FadeMs)).ToArray());
        using var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        await using (var manifest = archive.CreateEntry(ManifestName, CompressionLevel.Optimal).Open())
            await JsonSerializer.SerializeAsync(manifest, configuration, Json, cancellationToken);
        foreach (var element in backup.Elements.Where(element => element.Kind == "image"))
        {
            await using var entry = archive.CreateEntry(ImageName(element.Id), CompressionLevel.NoCompression).Open();
            await entry.WriteAsync(backup.Images[element.Id].Bytes, cancellationToken);
        }
        foreach (var element in backup.Elements.Where(element => element.Kind == "script"))
        {
            // Encode directly into the ZIP instead of allocating a second copy of the entire script.
            await using var entry = archive.CreateEntry(ScriptName(element.Id), CompressionLevel.Optimal).Open();
            await using var writer = new StreamWriter(entry, Utf8, bufferSize: 16 * 1024, leaveOpen: true);
            await writer.WriteAsync(element.Text.AsMemory(), cancellationToken);
            await writer.FlushAsync(cancellationToken);
        }
    }

    public static async Task<BoardSnapshot> RestoreAsync(Stream source, BoardStore board, CancellationToken cancellationToken = default)
    {
        BoardBackupState backup;
        try
        {
            using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
            var manifest = SingleEntry(archive, ManifestName);
            if (manifest.Length > MaxManifestBytes) throw new BoardArchiveException("errors.settingsFileSize");
            // Check the count before the serializer allocates the element array or its strings.
            await ValidateManifestAsync(manifest, cancellationToken);
            await using var manifestStream = manifest.Open();
            var configuration = await JsonSerializer.DeserializeAsync<BoardConfiguration>(manifestStream, Json, cancellationToken)
                ?? throw new BoardArchiveException("errors.settingsFileFormat");
            if (configuration.Format != Format) throw new BoardArchiveException("errors.settingsFileFormat");
            if (configuration.Version is not (1 or CurrentVersion)) throw new BoardArchiveException("errors.settingsFileVersion");
            backup = await ReadConfigurationAsync(archive, configuration, cancellationToken);
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException or EndOfStreamException or DecoderFallbackException)
        {
            throw new BoardArchiveException("errors.settingsFileFormat");
        }
        cancellationToken.ThrowIfCancellationRequested();
        return board.RestoreBackup(backup);
    }

    private static async Task ValidateManifestAsync(ZipArchiveEntry manifest, CancellationToken cancellationToken)
    {
        await using var stream = new EntryReadStream(manifest);
        var buffer = new byte[(int)Math.Min(16 * 1024, manifest.Length + 1)];
        var buffered = 0;
        var firstBlock = true;
        var validator = new ManifestValidator();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (buffered == buffer.Length)
                Array.Resize(ref buffer, (int)Math.Min(buffer.LongLength * 2, manifest.Length + 1));
            var read = await stream.ReadAsync(buffer.AsMemory(buffered), cancellationToken);
            buffered += read;
            if (firstBlock)
            {
                // Match JsonSerializer's support for an optional UTF-8 BOM, including split reads.
                if (buffered < 3 && read != 0) continue;
                if (buffer.AsSpan(0, buffered).StartsWith("\uFEFF"u8))
                {
                    buffer.AsSpan(3, buffered - 3).CopyTo(buffer);
                    buffered -= 3;
                }
                firstBlock = false;
            }
            var consumed = validator.Consume(buffer.AsSpan(0, buffered), read == 0);
            buffered -= consumed;
            buffer.AsSpan(consumed, buffered).CopyTo(buffer);
            if (read == 0) return;
        }
    }

    private sealed class ManifestValidator
    {
        private JsonReaderState state;
        private enum Collection { None, Elements, Scenes, Members }
        private Collection pending;
        private Collection root;
        private int rootCount;
        private bool readingMembers;
        private int memberCount;

        public int Consume(ReadOnlySpan<byte> bytes, bool isFinalBlock)
        {
            var reader = new Utf8JsonReader(bytes, isFinalBlock, state);
            while (reader.Read())
            {
                var depth = reader.CurrentDepth;
                if (reader.TokenType is not (JsonTokenType.EndObject or JsonTokenType.EndArray or JsonTokenType.PropertyName))
                {
                    var limit = root == Collection.Scenes ? BoardStore.MaxScenes : BoardStore.MaxElements;
                    if ((root != Collection.None && depth == 2 && ++rootCount > limit) ||
                        (readingMembers && depth == 4 && ++memberCount > BoardStore.MaxElements))
                        throw new BoardArchiveException("errors.settingsFileFormat");
                }
                if (reader.TokenType == JsonTokenType.EndArray)
                {
                    if (depth == 1) root = Collection.None;
                    if (depth == 3) readingMembers = false;
                }
                if (pending != Collection.None)
                {
                    if (reader.TokenType != JsonTokenType.StartArray)
                        throw new BoardArchiveException("errors.settingsFileFormat");
                    if (pending == Collection.Members) readingMembers = true;
                    else
                    {
                        root = pending;
                        rootCount = 0;
                    }
                    pending = Collection.None;
                }
                if (reader.TokenType == JsonTokenType.PropertyName &&
                    (depth == 1 || depth == 3 && root == Collection.Scenes))
                {
                    // Bound property-name allocations and preserve web JSON's case/escape handling.
                    try
                    {
                        if (reader.ValueSpan.Length > 6 * "elementIds".Length) continue;
                        var name = reader.GetString();
                        if (depth == 1 && string.Equals(name, "scenes", StringComparison.OrdinalIgnoreCase))
                            pending = Collection.Scenes;
                        else if (string.Equals(name, depth == 1 ? "elements" : "elementIds", StringComparison.OrdinalIgnoreCase))
                            pending = depth == 1 ? Collection.Elements : Collection.Members;
                    }
                    catch (InvalidOperationException exception)
                    {
                        throw new JsonException("Invalid JSON property name encoding.", exception);
                    }
                }
            }
            state = reader.CurrentState;
            return checked((int)reader.BytesConsumed);
        }
    }

    // ZIP の申告サイズで読み取りが打ち切られても、途中までのデータで復元しない。
    private sealed class EntryReadStream(ZipArchiveEntry entry) : Stream
    {
        private static readonly uint[] CrcTable = CreateCrcTable();
        private readonly Stream inner = entry.Open();
        private long remaining = entry.Length;
        private uint crc = uint.MaxValue;

        private static uint[] CreateCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < table.Length; i++)
            {
                var value = i;
                for (int bit = 0; bit < 8; bit++)
                    value = (value >> 1) ^ ((value & 1) != 0 ? 0xEDB88320u : 0);
                table[i] = value;
            }
            return table;
        }

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer) =>
            CheckRead(buffer, inner.Read(buffer[..ReadLength(buffer.Length)]));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await inner.ReadAsync(buffer[..ReadLength(buffer.Length)], cancellationToken);
            return CheckRead(buffer.Span, count);
        }
        private int ReadLength(int requested) => (int)Math.Min(requested, remaining + 1);
        private int CheckRead(ReadOnlySpan<byte> buffer, int count)
        {
            if (count > remaining) throw new BoardArchiveException("errors.settingsFileSize");
            if (count == 0 && !buffer.IsEmpty && remaining > 0) throw new EndOfStreamException();
            foreach (var value in buffer[..count])
                crc = CrcTable[(byte)(crc ^ value)] ^ (crc >> 8);
            remaining -= count;
            if (remaining == 0 && ~crc != entry.Crc32)
            {
                if (inner is not DeflateStream && entry.CompressedLength > entry.Length)
                    throw new BoardArchiveException("errors.settingsFileSize");
                throw new BoardArchiveException("errors.settingsFileFormat");
            }
            return count;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static Scene[] ReadScenes(BoardConfiguration configuration)
    {
        var unassigned = new HashSet<Guid>();
        foreach (var element in configuration.Elements)
            if (element is null || element.Id == Guid.Empty || !unassigned.Add(element.Id))
                throw new BoardArchiveException("errors.settingsFileFormat");

        if (configuration.Version == 1 && configuration.Scenes is null)
            return [new(Guid.NewGuid(), "", configuration.Elements.Select(element => element.Id).ToArray())];

        if (configuration.Scenes is not { Length: > 0 and <= BoardStore.MaxScenes } savedScenes)
            throw new BoardArchiveException("errors.settingsFileFormat");

        var ids = new HashSet<Guid>();
        var scenes = new List<Scene>();
        foreach (var scene in savedScenes)
        {
            if (scene is null || scene.Id == Guid.Empty || !ids.Add(scene.Id) ||
                !BoardStore.ValidSettings(scene.Name, scene.Mode, scene.Seconds, scene.FadeMs) ||
                scene.Effect != (scene.FadeMs == 0 ? "Cut" : "Fade") || scene.ElementIds is null)
                throw new BoardArchiveException("errors.settingsFileFormat");
            foreach (var id in scene.ElementIds)
                if (!unassigned.Remove(id)) throw new BoardArchiveException("errors.settingsFileFormat");
            scenes.Add(new(scene.Id, scene.Name, scene.ElementIds, scene.Mode, scene.Seconds, scene.FadeMs));
        }
        if (unassigned.Count != 0) throw new BoardArchiveException("errors.settingsFileFormat");
        return scenes.ToArray();
    }

    private static async Task<BoardBackupState> ReadConfigurationAsync(ZipArchive archive, BoardConfiguration configuration,
        CancellationToken cancellationToken)
    {
        if (configuration.Canvas is not { AspectRatio: not null, BackgroundColor: not null } savedCanvas
            || !new CanvasPatch(savedCanvas.AspectRatio, savedCanvas.BackgroundColor).IsValid()
            || configuration.Elements is null || configuration.Elements.Length > BoardStore.MaxElements)
            throw new BoardArchiveException("errors.settingsFileFormat");
        var canvas = new CanvasSettings(savedCanvas.AspectRatio, savedCanvas.BackgroundColor);
        var elements = new List<Element>();
        var images = new Dictionary<Guid, ImageData>();
        var scenes = ReadScenes(configuration);
        foreach (var saved in configuration.Elements)
        {
            if (saved.Kind is not ("text" or "clock" or "image" or "script" or "alarm" or "raffle")
                || (saved.RafflePresentation is not null &&
                    (saved.Kind != "raffle" || saved.RafflePresentation is not (Raffle.Countdown or Raffle.FullShuffle)))
                || (saved.RaffleDurationSeconds is { } seconds &&
                    (saved.Kind != "raffle" || !Raffle.IsDurationValid(seconds)))
                || saved.CountdownText is null || saved.Color is null || saved.Align is null
                || (saved.Kind == "script"
                    ? saved.ScriptFile != ScriptName(saved.Id) || !string.IsNullOrEmpty(saved.Text)
                    : saved.ScriptFile is not null || saved.Text is null)
                || !new ElementPatch(saved.X, saved.Y, saved.Width, saved.Height, saved.Text,
                    saved.FontSize, saved.Color, saved.Align, saved.Visible, saved.CountdownText,
                    saved.ClockHourFormat, saved.ClockShowSeconds, BackgroundColor: saved.BackgroundColor,
                    Border: saved.Border, Padding: saved.Padding, FontId: saved.FontId, FontWeight: saved.FontWeight).IsValid()
                || !FitsCanvas(saved.X, saved.Y, saved.Width, saved.Height, canvas)
                || !double.IsFinite(saved.ScriptSpeed) || saved.ScriptSpeed is < 5 or > 300)
                throw new BoardArchiveException("errors.settingsFileFormat");
            var text = saved.ScriptFile is not null
                ? await ReadScriptAsync(archive, saved.ScriptFile, cancellationToken) : saved.Text!;
            elements.Add(new(saved.Id, saved.Kind, saved.X, saved.Y, saved.Width, saved.Height,
                text, saved.FontSize, saved.Color, saved.Align, saved.Kind != "alarm" && saved.Visible,
                saved.Kind == "script" ? new(Speed: saved.ScriptSpeed) : null,
                CountdownText: saved.CountdownText,
                ClockHourFormat: saved.ClockHourFormat, ClockShowSeconds: saved.ClockShowSeconds,
                AutoFit: saved.Kind is "text" or "clock" or "alarm" or "raffle" && saved.AutoFit,
                RaffleButton: ReadRaffleButton(saved, canvas),
                RafflePresentation: saved.RafflePresentation,
                BackgroundColor: saved.BackgroundColor ?? "transparent",
                RaffleDurationSeconds: saved.RaffleDurationSeconds)
                {
                    FontId = saved.FontId ?? FontCatalog.DefaultId,
                    FontWeight = saved.Kind == "image" ? 0 : saved.FontWeight ?? 0,
                    Border = saved.Border ?? BorderSettings.ForElement(saved.Kind),
                    Padding = saved.Padding ?? new(0, 0, 0, 0)
                });
            if (saved.Kind != "image") continue;
            var entry = SingleEntry(archive, ImageName(saved.Id));
            if (entry.Length is <= 0 or > UploadLimits.MaxFileBytes)
                throw new BoardArchiveException("errors.settingsFileSize");
            var bytes = new byte[checked((int)entry.Length)];
            await using var stream = new EntryReadStream(entry);
            await stream.ReadExactlyAsync(bytes, cancellationToken);
            var contentType = ImageData.DetectContentType(bytes)
                ?? throw new BoardArchiveException("errors.settingsFileFormat");
            images.Add(saved.Id, new(bytes, contentType));
        }
        return new(canvas, elements.ToArray(), images, scenes);
    }

    private static async Task<string> ReadScriptAsync(ZipArchive archive, string name, CancellationToken cancellationToken)
    {
        var entry = SingleEntry(archive, name);
        if (entry.Length > UploadLimits.MaxFileBytes)
            throw new BoardArchiveException("errors.settingsFileSize");
        await using var stream = new EntryReadStream(entry);
        // Keep every character, including an edited leading U+FEFF, and reject invalid UTF-8.
        using var reader = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: false, bufferSize: 16 * 1024);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    private static string ImageName(Guid id) => $"images/{id:N}";
    private static string ScriptName(Guid id) => $"scripts/{id:N}.txt";

    private static ZipArchiveEntry SingleEntry(ZipArchive archive, string name)
    {
        var entries = archive.Entries.Where(entry => entry.FullName == name).Take(2).ToArray();
        return entries.Length == 1 ? entries[0] : throw new BoardArchiveException("errors.settingsFileFormat");
    }
}
