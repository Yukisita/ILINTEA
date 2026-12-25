using System.Globalization;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace ILINTEA;

internal sealed record RaffleEntry(string Name, RaffleCharacter[] Characters);
internal readonly record struct RaffleCharacter(string Text, int Start);

internal sealed record RaffleCsv(RaffleEntry[] Entries, string[] Characters, string? FileName = null)
{
    public const int MaxBytes = 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly Encoding Cp932 = CodePagesEncodingProvider.Instance.GetEncoding(
        932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

    public static async Task<RaffleCsv> ReadAsync(IFormFile file, CancellationToken cancellationToken)
    {
        if (file.Length == 0) throw new RaffleCsvException("raffle.csvEmpty");
        if (file.Length > MaxBytes) throw new RaffleCsvException("raffle.csvSize");
        var bytes = new byte[(int)file.Length];
        using var stream = file.OpenReadStream();
        await stream.ReadExactlyAsync(bytes, cancellationToken);
        var fileName = Path.GetFileName(file.FileName.Replace('\\', '/'));
        return Parse(Decode(bytes)) with { FileName = fileName };
    }

    private static string Decode(byte[] bytes)
    {
        try
        {
            if (bytes.AsSpan().StartsWith("\uFEFF"u8))
                return StrictUtf8.GetString(bytes, 3, bytes.Length - 3);
            try { return StrictUtf8.GetString(bytes); }
            catch (DecoderFallbackException) { return Cp932.GetString(bytes); }
        }
        catch (DecoderFallbackException)
        {
            throw new RaffleCsvException("raffle.csvEncoding");
        }
    }

    private static RaffleCsv Parse(string csv)
    {
        if (csv.Any(character => char.IsControl(character) && character is not ('\t' or '\r' or '\n')))
            throw new RaffleCsvException("raffle.csvEncoding");

        using var parser = new TextFieldParser(new StringReader(csv));
        parser.SetDelimiters(",");
        parser.TrimWhiteSpace = false;
        var entries = new List<RaffleEntry>();
        while (!parser.EndOfData)
        {
            var line = parser.LineNumber;
            if (ReadFields(parser) is not [var name, ..] || string.IsNullOrWhiteSpace(name))
                throw new RaffleCsvException("raffle.csvRow", line);
            entries.Add(new(name, GetCharacters(name)));
        }
        if (entries.Count == 0) throw new RaffleCsvException("raffle.csvEmpty");

        return new(entries.ToArray(), entries.SelectMany(entry => entry.Characters).Select(character => character.Text)
            .Distinct(StringComparer.Ordinal).Where(CanAnimate).Order(StringComparer.Ordinal).ToArray());
    }

    private static bool CanAnimate(string text)
    {
        var first = Rune.GetRuneAt(text, 0);
        if (first == Rune.ReplacementChar || first.Value is >= 0x1F3FB and <= 0x1F3FF ||
            (first.Value is >= 0x1F1E6 and <= 0x1F1FF && text.Length == first.Utf16SequenceLength))
            return false;

        return Rune.GetUnicodeCategory(first) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.EnclosingMark or UnicodeCategory.Format or UnicodeCategory.Control
            or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned);
    }

    private static string[]? ReadFields(TextFieldParser parser)
    {
        try { return parser.ReadFields(); }
        catch (MalformedLineException exception)
        {
            throw new RaffleCsvException("raffle.csvRow", exception.LineNumber);
        }
    }

    private static RaffleCharacter[] GetCharacters(string name)
    {
        var characters = new List<RaffleCharacter>();
        var enumerator = StringInfo.GetTextElementEnumerator(name);
        while (enumerator.MoveNext())
        {
            var character = enumerator.GetTextElement();
            if (!string.IsNullOrWhiteSpace(character)) characters.Add(new(character, enumerator.ElementIndex));
        }
        return characters.ToArray();
    }
}

internal sealed class RaffleCsvException(string errorKey, long? line = null) : Exception(errorKey)
{
    public string ErrorKey { get; } = errorKey;
    public long? Line { get; } = line;
}
