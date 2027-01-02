using System.Text.Json.Serialization;

namespace ILINTEA;

public record PaddingSettings([property: JsonRequired] int Top, [property: JsonRequired] int Bottom,
    [property: JsonRequired] int Left, [property: JsonRequired] int Right)
{
    internal bool IsValid() => Top >= 0 && Bottom >= 0 && Left >= 0 && Right >= 0;
}

public record BorderSettings([property: JsonRequired] bool Enabled, [property: JsonRequired] string Color,
    [property: JsonRequired] int Width)
{
    internal static BorderSettings ForElement(string kind) =>
        kind == "alarm" ? new(true, "#ffc107", 6) : new(false, "#ffffff", 3);

    internal bool IsValid() => Color is not null && PatchValidation.IsColorValid(Color) && Width is >= 1 and <= 100;
}

public record Element(Guid Id, string Kind, double X, double Y, double Width, double Height,
    string Text = "", int FontSize = 96, string Color = "#ffffff", string Align = "left", bool Visible = true,
    ScriptPlayback? Playback = null, DisplaySchedule? DisplaySchedule = null, string CountdownText = "",
    long ImageRevision = 0, AlarmSchedule? AlarmSchedule = null,
    int ClockHourFormat = 24, bool ClockShowSeconds = true, bool AutoFit = false, RaffleSnapshot? Raffle = null,
    RaffleButtonLayout? RaffleButton = null, string? RafflePresentation = null, string BackgroundColor = "transparent",
    int? RaffleDurationSeconds = null)
{
    public bool ShowOnEntry { get; init; }
    public string FontId { get; init; } = FontCatalog.DefaultId;
    // 0は従来の文字種別ごとの太さを維持する。
    public double FontWeight { get; init; }
    public PaddingSettings Padding { get; init; } = new(0, 0, 0, 0);
    public BorderSettings Border { get; init; } = BorderSettings.ForElement(Kind);
    public string? ImageUrl => Kind == "image" ? $"/api/images/{Id}?v={ImageRevision}" : null;
}

public record RaffleButtonLayout(double X, double Y, double Width, double Height, string BackgroundColor = "transparent")
{
    public PaddingSettings Padding { get; init; } = new(0, 0, 0, 0);
    public BorderSettings Border { get; init; } = new(true, "#ffffff", 1);

    internal static RaffleButtonLayout Default { get; } = new(1500, 375, 348, 168) { Border = new(true, "#ffffff", 2) };

    internal RaffleButtonLayout Scale(double scaleX, double scaleY) =>
        this with { X = X * scaleX, Y = Y * scaleY, Width = Width * scaleX, Height = Height * scaleY };

    internal RaffleButtonLayout Clamp(CanvasSettings canvas)
    {
        var bounds = canvas.ClampBounds(X, Y, Width, Height);
        return this with { X = bounds.X, Y = bounds.Y, Width = bounds.Width, Height = bounds.Height };
    }
}

public record ScriptPlayback(double Speed = 45, double Offset = 0, DateTimeOffset? StartedAt = null)
{
    public double PositionAt(DateTimeOffset now) => Offset +
        (StartedAt is { } start ? Math.Max(0, (now - start).TotalSeconds) * Speed : 0);
}

public record DisplaySchedule(Guid Id, DateTimeOffset At, bool Pending = true);
public record AlarmSchedule(Guid Id, DateTimeOffset At, DateTimeOffset? CreatedAt = null);
public record ScreenHighlight(Guid Id, DateTimeOffset Until);

public record CanvasSettings
{
    internal const int BaseWidth = 1920;
    internal const int BaseHeight = BaseWidth * 9 / 16;
    internal const int MinWidth = 120;
    internal const int MinHeight = 72;

    public string AspectRatio { get; }
    public string BackgroundColor { get; }
    public double Width { get; }
    public double Height { get; }

    public CanvasSettings(string aspectRatio = "16:9", string backgroundColor = "#000000")
    {
        (Width, Height) = GetSize(aspectRatio) ?? throw new ArgumentException(nameof(aspectRatio));
        AspectRatio = aspectRatio;
        BackgroundColor = backgroundColor;
    }

    private static double Pixel(double value) => Math.Round(value, MidpointRounding.AwayFromZero);

    internal (double X, double Y, double Width, double Height) ClampBounds(double x, double y, double width, double height)
    {
        // 丸めた寸法を基準に、右端と下端でのはみ出しを防ぐ。
        width = Math.Clamp(Pixel(width), MinWidth, Width);
        height = Math.Clamp(Pixel(height), MinHeight, Height);
        return (Math.Clamp(Pixel(x), 0, Width - width), Math.Clamp(Pixel(y), 0, Height - height), width, height);
    }

    internal static (double Width, double Height)? GetSize(string ratio)
    {
        if (ratio.Length is < 3 or > 9 || ratio.Split(':') is not [var horizontal, var vertical])
            return null;

        static int Parse(string value) => value.Length is >= 1 and <= 4 && value.All(char.IsAsciiDigit)
            ? int.Parse(value) : 0;

        int x = Parse(horizontal), y = Parse(vertical);
        if (x == 0 || y == 0) return null;
        var longest = Math.Max(x, y);
        var width = (double)BaseWidth * x / longest;
        var height = (double)BaseWidth * y / longest;
        return width >= MinWidth && height >= MinHeight ? (Pixel(width), Pixel(height)) : null;
    }
}

public record BoardSnapshot(long Revision, long ServerTime, Element[] Elements, CanvasSettings Canvas,
    ScreenHighlight? Highlight = null, SceneProgress? Scenes = null);

public record RaffleSnapshot(Guid Id, string Phase, int CandidateCount, int WinnerCount,
    string[]? Characters = null, string[]? Labels = null, long? StartsAt = null, long? StopsAt = null,
    RaffleHintRange[]? HintRanges = null, Guid RosterId = default, Guid? DrawId = null, bool IsCountdown = false,
    bool IsFullShuffle = false)
{
    public int EffectiveWinnerCount => Math.Min(WinnerCount, CandidateCount);
}

public readonly record struct RaffleHintRange(int Start, int Length);
